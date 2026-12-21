#!/usr/bin/env bash
# Creates or updates the Azure resources of Bookmarks Manager (infra/main.bicep). Run it by hand, from your computer.
#
# Needs: bash (Git Bash on Windows, Linux, macOS or WSL) and the Azure CLI (az), logged in (az login) with Owner on
# the resource group or the subscription (the template gives the Web App the AcrPull role on the registry).
# Optional: GitHub CLI (gh), logged in, for --set-github-secrets.
#
# The script:
#   1. reads the Claude Code OAuth token (CLAUDE_CODE_OAUTH_TOKEN, or it asks for it) and the users file;
#   2. creates the resource group if necessary;
#   3. keeps the container image that the Web App runs now (first deploy: a placeholder page);
#   4. deploys main.bicep (registry, App Service plan, Web App, all app settings). Azure checks the fields of each
#      user against the type in main.bicep before it changes a resource;
#   5. sets the GitHub variables and secrets of the deploy workflow (--set-github-secrets), or tells you how.
#
# The template owns ALL the app settings: a setting added by hand in the portal is removed at the next run.
#
# Example:
#   export CLAUDE_CODE_OAUTH_TOKEN='<token from claude setup-token>'
#   ./infra/deploy.sh --set-github-secrets

set -euo pipefail

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
resource_group=rg-bookmarks-manager
location=italynorth
users_file="$script_dir/users.local.json"
web_app_name=
registry_name=
set_github_secrets=false

usage() {
    cat <<'EOF'
Usage: infra/deploy.sh [options]
  --resource-group <name>  Resource group. Default: rg-bookmarks-manager.
  --location <region>      Azure region. Default: italynorth.
  --users-file <file>      JSON array of users (see infra/users.example.json). Default: infra/users.local.json.
  --web-app-name <name>    Name of the Web App. Default: made from the resource group id (the same at each run).
  --registry-name <name>   Name of the container registry. Default: made from the resource group id.
  --set-github-secrets     Set the GitHub variables and secrets of the deploy workflow with gh.
  -h, --help               Show this text.
The token comes from the environment variable CLAUDE_CODE_OAUTH_TOKEN. If it is not set, the script asks for it.
EOF
}

fail() {
    echo "Error: $*" >&2
    exit 1
}

while [ $# -gt 0 ]; do
    case $1 in
        --resource-group | --location | --users-file | --web-app-name | --registry-name)
            [ $# -ge 2 ] && [ -n "$2" ] || fail "$1 needs a value."
            case $1 in
                --resource-group) resource_group=$2 ;;
                --location) location=$2 ;;
                --users-file) users_file=$2 ;;
                --web-app-name) web_app_name=$2 ;;
                --registry-name) registry_name=$2 ;;
            esac
            shift 2
            ;;
        --set-github-secrets) set_github_secrets=true; shift ;;
        -h | --help) usage; exit 0 ;;
        *) usage >&2; fail "Unknown option: $1" ;;
    esac
done

# az on Windows is a Windows program: give it Windows paths (Git Bash converts only some arguments by itself).
native_path() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi
}

# az output without carriage returns. With pipefail, an az error stops the script (set -e).
az_out() {
    az "$@" | tr -d '\r'
}

# gh finds the GitHub repository from the git remote of the folder: run it in this repository.
gh_repo() {
    (cd "$script_dir" && gh "$@")
}

json_escape() {
    local s=$1
    s=${s//\\/\\\\}
    s=${s//\"/\\\"}
    printf '%s' "$s"
}

command -v az >/dev/null 2>&1 || fail "The Azure CLI (az) is not installed, or it is not on the PATH (open a new terminal after the install)."

# ---- 1. Inputs
token=${CLAUDE_CODE_OAUTH_TOKEN:-}
if [ -z "$token" ]; then
    read -rsp 'CLAUDE_CODE_OAUTH_TOKEN (from "claude setup-token"): ' token || true
    echo >&2
fi
token=${token%$'\r'}
[ -n "$token" ] || fail "The Claude Code OAuth token is required."
case $token in
    *[[:space:][:cntrl:]]*) fail "The token contains spaces or control characters." ;;
esac
case $token in
    sk-ant-oat*) ;;
    *) echo "Warning: the token does not look like a Claude Code OAuth token (sk-ant-oat...). Do not use an Anthropic API key." >&2 ;;
esac

[ -f "$users_file" ] || fail "Users file not found: $users_file. Copy infra/users.example.json to that file and put your users in it (the add-user command prints the values)."
users_json=$(tr -d '\r' <"$users_file")
users_json=${users_json#$'\xEF\xBB\xBF'} # UTF-8 byte order mark (some Windows editors write it).
trimmed=${users_json#"${users_json%%[![:space:]]*}"}
case $trimmed in
    '['*) ;;
    *) fail "$users_file must contain a JSON array of users (see infra/users.example.json)." ;;
esac
# Only for the message. Azure checks the users against the type in main.bicep.
user_ids=$(printf '%s\n' "$users_json" | { grep -o '"Id"[[:space:]]*:[[:space:]]*"[^"]*"' || true; } | sed 's/.*"\([^"]*\)"$/\1/')
user_count=$(printf '%s' "$user_ids" | grep -c . || true)
echo "Users: $user_count ($(printf '%s' "$user_ids" | tr '\n' ',' | sed 's/,/, /g'))"

# ---- 2. Subscription and resource group
subscription=$(az_out account show --query "join('', [name, ' (', id, ')'])" -o tsv)
echo "Subscription: $subscription"
az group create --name "$resource_group" --location "$location" -o none
echo "Resource group: $resource_group ($location)"

# ---- 3. Keep the image that runs now
image=mcr.microsoft.com/appsvc/staticsite:latest
existing=$web_app_name
if [ -z "$existing" ]; then
    existing=$(az_out webapp list --resource-group "$resource_group" --query '[0].name' -o tsv)
fi
if [ -n "$existing" ]; then
    # No error if a Web App with the given name does not exist yet (first deploy).
    fx=$(az_out webapp config show --resource-group "$resource_group" --name "$existing" --query linuxFxVersion -o tsv 2>/dev/null || true)
    case $fx in
        'DOCKER|'*) image=${fx#"DOCKER|"} ;;
    esac
fi
echo "Container image: $image"

# ---- 4. Deploy the template. Parameters in a temporary file (mode 600): the token is not on the command line.
parameters_file=$(mktemp)
trap 'rm -f "$parameters_file"' EXIT
{
    printf '{\n'
    printf '  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#",\n'
    printf '  "contentVersion": "1.0.0.0",\n'
    printf '  "parameters": {\n'
    printf '    "location": { "value": "%s" },\n' "$(json_escape "$location")"
    printf '    "containerImage": { "value": "%s" },\n' "$(json_escape "$image")"
    printf '    "claudeOauthToken": { "value": "%s" },\n' "$(json_escape "$token")"
    [ -z "$web_app_name" ] || printf '    "webAppName": { "value": "%s" },\n' "$(json_escape "$web_app_name")"
    [ -z "$registry_name" ] || printf '    "registryName": { "value": "%s" },\n' "$(json_escape "$registry_name")"
    printf '    "users": { "value": %s }\n' "$users_json"
    printf '  }\n'
    printf '}\n'
} >"$parameters_file"

echo 'Deploying main.bicep (a few minutes)...'
outputs=$(az_out deployment group create \
    --resource-group "$resource_group" \
    --name bookmarks-manager \
    --template-file "$(native_path "$script_dir/main.bicep")" \
    --parameters "@$(native_path "$parameters_file")" \
    --query '[properties.outputs.webAppName.value, properties.outputs.registryName.value, properties.outputs.registryLoginServer.value, properties.outputs.webAppUrl.value]' \
    -o tsv)
rm -f "$parameters_file"

{
    IFS= read -r app
    IFS= read -r registry
    IFS= read -r login_server
    IFS= read -r app_url
} <<EOF
$outputs
EOF
[ -n "$app" ] && [ -n "$registry" ] && [ -n "$login_server" ] || fail "The deployment did not return the names of the Web App and the registry."
echo
echo "Web App:  $app  ($app_url)"
echo "Registry: $login_server"

# ---- 5. GitHub variables and secrets of the deploy workflow
if $set_github_secrets; then
    command -v gh >/dev/null 2>&1 || fail "The GitHub CLI (gh) is not installed. Run again without --set-github-secrets and set the values by hand."
    gh_repo variable set AZURE_WEBAPP_NAME --body "$app"
    gh_repo variable set ACR_LOGIN_SERVER --body "$login_server"
    acr_username=$(az_out acr credential show --name "$registry" --query username -o tsv)
    acr_password=$(az_out acr credential show --name "$registry" --query 'passwords[0].value' -o tsv)
    gh_repo secret set ACR_USERNAME --body "$acr_username"
    # Secrets through stdin: not on the command line.
    printf '%s' "$acr_password" | gh_repo secret set ACR_PASSWORD
    az_out webapp deployment list-publishing-profiles --resource-group "$resource_group" --name "$app" --xml |
        gh_repo secret set AZURE_WEBAPP_PUBLISH_PROFILE
    echo 'GitHub: variables AZURE_WEBAPP_NAME, ACR_LOGIN_SERVER and secrets ACR_USERNAME, ACR_PASSWORD, AZURE_WEBAPP_PUBLISH_PROFILE are set.'
else
    echo
    echo 'Set these in GitHub (Settings > Secrets and variables > Actions), or run again with --set-github-secrets:'
    echo "  Variable AZURE_WEBAPP_NAME = $app"
    echo "  Variable ACR_LOGIN_SERVER  = $login_server"
    echo "  Secret   ACR_USERNAME and ACR_PASSWORD: az acr credential show --name $registry"
    echo "  Secret   AZURE_WEBAPP_PUBLISH_PROFILE:  az webapp deployment list-publishing-profiles --resource-group $resource_group --name $app --xml"
fi
echo
echo 'Next: start the workflow "Build, test and deploy" on main (or push to main). It builds the image, pushes it to the registry and deploys it.'
