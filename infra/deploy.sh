#!/usr/bin/env bash
# Creates or updates the Azure resources of Bookmarks Manager. Run it by hand, from your computer.
#
# The values of the deploy are in infra/main.bicepparam (region, plan size, Web App name, optional registry name) and in
# infra/users.local.json (the users, not in git). This script has no options for them: change the files.
#
# Needs: bash (Git Bash on Windows, Linux, macOS or WSL) and the Azure CLI (az), logged in (az login) with Owner on
# the resource group or the subscription (the template gives the Web App the AcrPull role on the registry).
# Optional: GitHub CLI (gh), logged in, for --set-github-secrets.
#
# The script:
#   1. reads the Claude Code OAuth token (CLAUDE_CODE_OAUTH_TOKEN, or it asks for it) and checks main.bicepparam on
#      this computer (users file, types of the values) before it changes a resource;
#   2. creates the resource group if necessary, in the region of main.bicepparam;
#   3. keeps the container image that the Web App runs now (first deploy: a placeholder page);
#   4. deploys main.bicep with main.bicepparam. The token and the image go to main.bicepparam through environment
#      variables of the az process: they are not on a command line and not in a file;
#   5. sets the GitHub variables and secrets of the deploy workflow (--set-github-secrets), or tells you how.
#
# The template owns ALL the app settings: a setting added by hand in the portal is removed at the next run.
#
# Example:
#   ./infra/deploy.sh --set-github-secrets

set -euo pipefail

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
parameters_file="$script_dir/main.bicepparam"
users_file="$script_dir/users.local.json"
resource_group=rg-bookmarks-manager
set_github_secrets=false

usage() {
    cat <<'EOF'
Usage: infra/deploy.sh [--set-github-secrets] [--resource-group <name>]
  --set-github-secrets     Set the GitHub variables and secrets of the deploy workflow with gh.
  --resource-group <name>  Resource group. Default: rg-bookmarks-manager. Use the same name at each run.
  -h, --help               Show this text.
Values of the deploy: infra/main.bicepparam and infra/users.local.json.
The token comes from the environment variable CLAUDE_CODE_OAUTH_TOKEN. If it is not set, the script asks for it.
EOF
}

fail() {
    echo "Error: $*" >&2
    exit 1
}

while [ $# -gt 0 ]; do
    case $1 in
        --resource-group)
            [ $# -ge 2 ] && [ -n "$2" ] || fail "$1 needs a value."
            resource_group=$2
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

command -v az >/dev/null 2>&1 || fail "The Azure CLI (az) is not installed, or it is not on the PATH (open a new terminal after the install)."
bicepparam=$(native_path "$parameters_file")

# ---- 1. Inputs and check on this computer
[ -f "$users_file" ] || fail "Users file not found: $users_file. Copy infra/users.example.json to that file and put your users in it (the add-user command prints the values)."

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
# main.bicepparam reads these two variables. Only the az processes of this script get them.
export CLAUDE_CODE_OAUTH_TOKEN=$token
unset BOOKMARKS_CONTAINER_IMAGE

# Bicep checks the users (JSON array, fields, KeyHash length) and the other values. The output contains the token:
# it is not kept.
echo 'Checking main.bicepparam and the users file...'
az bicep build-params --file "$bicepparam" --stdout >/dev/null ||
    fail "main.bicepparam or $users_file is not correct (see the Bicep error above)."
user_ids=$(tr -d '\r' <"$users_file" | { grep -o '"Id"[[:space:]]*:[[:space:]]*"[^"]*"' || true; } | sed 's/.*"\([^"]*\)"$/\1/')
user_count=$(printf '%s' "$user_ids" | grep -c . || true)
echo "Users: $user_count ($(printf '%s' "$user_ids" | tr '\n' ',' | sed 's/,/, /g'))"

location=$(tr -d '\r' <"$parameters_file" | sed -n "s/^param location = '\([^']*\)'.*/\1/p" | head -n 1)
[ -n "$location" ] || fail "main.bicepparam has no line \"param location = '<region>'\"."
web_app_name=$(tr -d '\r' <"$parameters_file" | sed -n "s/^param webAppName = '\([^']*\)'.*/\1/p" | head -n 1)
[ -n "$web_app_name" ] || fail "main.bicepparam has no line \"param webAppName = '<name>'\". Set the name of the Web App there (it is required)."
[[ $web_app_name =~ ^[A-Za-z0-9-]{2,60}$ ]] || fail "webAppName '$web_app_name' in main.bicepparam is not valid: use letters, digits and '-', 2-60 characters."

# ---- 2. Subscription and resource group
subscription=$(az_out account show --query "join('', [name, ' (', id, ')'])" -o tsv)
echo "Subscription: $subscription"
az group create --name "$resource_group" --location "$location" -o none
echo "Resource group: $resource_group ($location)"

# ---- 3. Keep the image that the Web App of main.bicepparam runs now (no Web App with that name: first deploy)
existing=$(az_out webapp list --resource-group "$resource_group" --query "[?name=='$web_app_name'].name | [0]" -o tsv)
if [ -n "$existing" ]; then
    fx=$(az_out webapp config show --resource-group "$resource_group" --name "$web_app_name" --query linuxFxVersion -o tsv)
    case $fx in
        'DOCKER|'*) export BOOKMARKS_CONTAINER_IMAGE=${fx#"DOCKER|"} ;;
    esac
fi
echo "Container image: ${BOOKMARKS_CONTAINER_IMAGE:-placeholder page (first deploy)}"

# ---- 4. Deploy the template with main.bicepparam (it names main.bicep in its "using" line).
echo 'Deploying main.bicep (a few minutes)...'
outputs=$(az_out deployment group create \
    --resource-group "$resource_group" \
    --name bookmarks-manager \
    --parameters "$bicepparam" \
    --query '[properties.outputs.webAppName.value, properties.outputs.registryName.value, properties.outputs.registryLoginServer.value, properties.outputs.webAppUrl.value]' \
    -o tsv)
unset CLAUDE_CODE_OAUTH_TOKEN token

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
    # Get each value completely before gh starts: a failed or empty az result must not replace a secret that works.
    publish_profile=$(az_out webapp deployment list-publishing-profiles --resource-group "$resource_group" --name "$app" --xml)
    [ -n "$acr_username" ] && [ -n "$acr_password" ] || fail "az acr credential show gave no user name or password. The GitHub secrets did not change."
    [ -n "$publish_profile" ] || fail "az webapp deployment list-publishing-profiles gave no publish profile. The GitHub secrets did not change."
    gh_repo secret set ACR_USERNAME --body "$acr_username"
    # Secrets through stdin: not on the command line.
    printf '%s' "$acr_password" | gh_repo secret set ACR_PASSWORD
    printf '%s\n' "$publish_profile" | gh_repo secret set AZURE_WEBAPP_PUBLISH_PROFILE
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
