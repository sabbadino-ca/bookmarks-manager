#Requires -Version 7
<#
.SYNOPSIS
    Creates or updates the Azure resources of Bookmarks Manager (infra/main.bicep). Run it by hand, from your computer.

.DESCRIPTION
    Needs: Azure CLI (az), logged in (az login) with Owner on the resource group or the subscription (the template
    gives the Web App the AcrPull role on the registry). Optional: GitHub CLI (gh), logged in, for -SetGitHubSecrets.

    The script:
      1. reads the Claude Code OAuth token (CLAUDE_CODE_OAUTH_TOKEN, or it asks for it) and the users file;
      2. creates the resource group if necessary;
      3. keeps the container image that the Web App runs now (first deploy: a placeholder page);
      4. deploys main.bicep (registry, App Service plan, Web App, all app settings);
      5. sets the GitHub variables and secrets of the deploy workflow (-SetGitHubSecrets), or tells you how.

    The template owns ALL the app settings: a setting added by hand in the portal is removed at the next run.

.EXAMPLE
    $env:CLAUDE_CODE_OAUTH_TOKEN = '<token from claude setup-token>'
    ./infra/deploy.ps1 -SetGitHubSecrets
#>
[CmdletBinding()]
param(
    [string] $ResourceGroup = 'rg-bookmarks-manager',
    [string] $Location = 'italynorth',
    # JSON array: [{ "Id": "...", "KeyHash": "...", "MemoryStoreId": "..." }]. Not in git (see infra/users.example.json).
    [string] $UsersFile = (Join-Path $PSScriptRoot 'users.local.json'),
    # Optional names. Empty: names made from the resource group id (the same at each run).
    [string] $WebAppName,
    [string] $RegistryName,
    # Set the GitHub variables and secrets with the GitHub CLI (gh) in the current repository.
    [switch] $SetGitHubSecrets
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Az {
    $output = & az @args
    if ($LASTEXITCODE -ne 0) { throw "Command failed: az $($args[0..1] -join ' ') (exit code $LASTEXITCODE)." }
    return $output
}

# ---- 1. Inputs
$token = $env:CLAUDE_CODE_OAUTH_TOKEN
if (-not $token) {
    $secure = Read-Host 'CLAUDE_CODE_OAUTH_TOKEN (from "claude setup-token")' -AsSecureString
    $token = ConvertFrom-SecureString $secure -AsPlainText
}
if (-not $token) { throw 'The Claude Code OAuth token is required.' }
if (-not $token.StartsWith('sk-ant-oat')) { Write-Warning 'The token does not look like a Claude Code OAuth token (sk-ant-oat...). Do not use an Anthropic API key.' }

if (-not (Test-Path $UsersFile)) {
    throw "Users file not found: $UsersFile. Copy infra/users.example.json to that file and put your users in it (the add-user command prints the values)."
}
$users = @(Get-Content $UsersFile -Raw | ConvertFrom-Json)
foreach ($u in $users) {
    foreach ($field in 'Id', 'KeyHash', 'MemoryStoreId') {
        if (-not ($u.PSObject.Properties.Name -contains $field) -or -not $u.$field) { throw "A user in $UsersFile has no '$field'." }
    }
}
Write-Host "Users: $($users.Count) ($(($users | ForEach-Object Id) -join ', '))"

# ---- 2. Subscription and resource group
$account = Invoke-Az account show --query '{name:name, id:id}' -o json | ConvertFrom-Json
Write-Host "Subscription: $($account.name) ($($account.id))"
Invoke-Az group create --name $ResourceGroup --location $Location -o none
Write-Host "Resource group: $ResourceGroup ($Location)"

# ---- 3. Keep the image that runs now
$image = 'mcr.microsoft.com/appsvc/staticsite:latest'
$existing = if ($WebAppName) { $WebAppName } else { Invoke-Az webapp list --resource-group $ResourceGroup --query '[0].name' -o tsv }
if ($existing) {
    $fx = Invoke-Az webapp config show --resource-group $ResourceGroup --name $existing --query linuxFxVersion -o tsv 2>$null
    if ($fx -and $fx.StartsWith('DOCKER|')) { $image = $fx.Substring('DOCKER|'.Length) }
}
Write-Host "Container image: $image"

# ---- 4. Deploy the template. Parameters in a temporary file: the token is not on the command line.
$parameters = [ordered]@{
    location         = @{ value = $Location }
    containerImage   = @{ value = $image }
    claudeOauthToken = @{ value = $token }
    users            = @{ value = $users }
}
if ($WebAppName) { $parameters.webAppName = @{ value = $WebAppName } }
if ($RegistryName) { $parameters.registryName = @{ value = $RegistryName } }
$parametersFile = New-TemporaryFile
try {
    [ordered]@{
        '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters     = $parameters
    } | ConvertTo-Json -Depth 10 | Set-Content -Path $parametersFile -Encoding utf8

    Write-Host 'Deploying main.bicep (a few minutes)...'
    $outputs = Invoke-Az deployment group create `
        --resource-group $ResourceGroup `
        --name bookmarks-manager `
        --template-file (Join-Path $PSScriptRoot 'main.bicep') `
        --parameters "@$parametersFile" `
        --query properties.outputs -o json | ConvertFrom-Json
}
finally {
    Remove-Item $parametersFile -Force
}

$app = $outputs.webAppName.value
$registry = $outputs.registryName.value
$loginServer = $outputs.registryLoginServer.value
Write-Host ''
Write-Host "Web App:  $app  ($($outputs.webAppUrl.value))"
Write-Host "Registry: $loginServer"

# ---- 5. GitHub variables and secrets of the deploy workflow
if ($SetGitHubSecrets) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'The GitHub CLI (gh) is not installed. Run again without -SetGitHubSecrets and set the values by hand.' }
    function Invoke-Gh { & gh @args; if ($LASTEXITCODE -ne 0) { throw "Command failed: gh $($args[0..2] -join ' ')." } }
    Invoke-Gh variable set AZURE_WEBAPP_NAME --body $app
    Invoke-Gh variable set ACR_LOGIN_SERVER --body $loginServer
    $credentials = Invoke-Az acr credential show --name $registry -o json | ConvertFrom-Json
    Invoke-Gh secret set ACR_USERNAME --body $credentials.username
    $credentials.passwords[0].value | gh secret set ACR_PASSWORD
    if ($LASTEXITCODE -ne 0) { throw 'Command failed: gh secret set ACR_PASSWORD.' }
    (Invoke-Az webapp deployment list-publishing-profiles --resource-group $ResourceGroup --name $app --xml) -join "`n" | gh secret set AZURE_WEBAPP_PUBLISH_PROFILE
    if ($LASTEXITCODE -ne 0) { throw 'Command failed: gh secret set AZURE_WEBAPP_PUBLISH_PROFILE.' }
    Write-Host 'GitHub: variables AZURE_WEBAPP_NAME, ACR_LOGIN_SERVER and secrets ACR_USERNAME, ACR_PASSWORD, AZURE_WEBAPP_PUBLISH_PROFILE are set.'
}
else {
    Write-Host ''
    Write-Host 'Set these in GitHub (Settings > Secrets and variables > Actions), or run again with -SetGitHubSecrets:'
    Write-Host "  Variable AZURE_WEBAPP_NAME = $app"
    Write-Host "  Variable ACR_LOGIN_SERVER  = $loginServer"
    Write-Host "  Secret   ACR_USERNAME and ACR_PASSWORD: az acr credential show --name $registry"
    Write-Host "  Secret   AZURE_WEBAPP_PUBLISH_PROFILE:  az webapp deployment list-publishing-profiles --resource-group $ResourceGroup --name $app --xml"
}
Write-Host ''
Write-Host 'Next: start the workflow "Build, test and deploy" on main (or push to main). It builds the image, pushes it to the registry and deploys it.'
