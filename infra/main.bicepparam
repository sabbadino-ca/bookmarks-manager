// Parameters of main.bicep. infra/deploy.sh deploys with this file: change the values here, not in the script.
using 'main.bicep'

// Azure region of all the resources. The script also creates the resource group in this region.
param location = 'italynorth'

// App Service plan size: B2, B3, S2, S3, P0v3 or P1v3.
param planSku = 'B2'

// Names (unique in all of Azure). Leave them out to use names made from the resource group id: the same at each run.
// If you set them, do not change them later: a new name makes a new Web App or a new registry.
// param webAppName = 'bookmarks-<your name>'
// param registryName = 'bookmarks<yourname>'

// ---- Values that are not in git

// The Claude Code OAuth token (claude setup-token). deploy.sh sets this environment variable for the deploy only:
// from your environment, or from a prompt.
param claudeOauthToken = readEnvironmentVariable('CLAUDE_CODE_OAUTH_TOKEN')

// The users: infra/users.local.json (not in git; template: infra/users.example.json).
param users = loadJsonContent('users.local.json')

// The image that the Web App runs now. deploy.sh finds it and sets this environment variable, so a deploy of this
// file does not replace the app. First deploy: a placeholder page, until GitHub deploys the app.
param containerImage = readEnvironmentVariable('BOOKMARKS_CONTAINER_IMAGE', 'mcr.microsoft.com/appsvc/staticsite:latest')
