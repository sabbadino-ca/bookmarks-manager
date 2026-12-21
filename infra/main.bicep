// Azure resources of Bookmarks Manager: container registry, App Service plan (Linux) and Web App for Containers.
// Deploy it manually with infra/deploy.sh (az login on your computer). The values are in main.bicepparam. GitHub only pushes images and deploys them
// with the publish profile (.github/workflows/deploy.yml).
//
// IMPORTANT: this file owns ALL the app settings of the Web App. A setting added by hand in the portal is removed
// at the next deploy of this file: add it here.

targetScope = 'resourceGroup'

@description('Azure region.')
param location string = 'italynorth'

@description('Name of the Web App (unique in all of Azure: <name>.azurewebsites.net).')
@minLength(2)
@maxLength(60)
param webAppName string = 'bookmarks-${uniqueString(resourceGroup().id)}'

@description('Name of the container registry (unique in all of Azure, letters and digits only).')
@minLength(5)
@maxLength(50)
param registryName string = 'bookmarks${uniqueString(resourceGroup().id)}'

@description('App Service plan size. B2 or higher: each Claude Code run is a separate process.')
@allowed(['B2', 'B3', 'S2', 'S3', 'P0v3', 'P1v3'])
param planSku string = 'B2'

@description('Container image to run, without "DOCKER|". deploy.sh keeps the image that runs now; the first deploy uses a placeholder until GitHub deploys the app.')
param containerImage string = 'mcr.microsoft.com/appsvc/staticsite:latest'

@description('Long-lived Claude Code OAuth token (claude setup-token). Never an Anthropic API key.')
@secure()
param claudeOauthToken string

@description('A user of the app. The add-user command prints these values. Azure checks each user against this type before the deploy.')
type user = {
  @minLength(1)
  Id: string

  @description('SHA-256 of the API key: 64 hexadecimal characters.')
  @minLength(64)
  @maxLength(64)
  KeyHash: string

  @description('Name of the store folder of the user.')
  @minLength(1)
  MemoryStoreId: string
}

@description('Users of the app: [{ "Id": "...", "KeyHash": "<sha-256 of the key>", "MemoryStoreId": "<store folder>" }].')
param users user[]

var registryLoginServer = '${registryName}.azurecr.io'
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d' // Built-in role "AcrPull".

var baseSettings = [
  // Persistent /home: the Claude workspace is /home/bookmarks, the store folders are in /home/bookmarks/data.
  { name: 'WEBSITES_ENABLE_APP_SERVICE_STORAGE', value: 'true' }
  { name: 'WEBSITES_PORT', value: '8080' }
  { name: 'WEBSITES_CONTAINER_START_TIME_LIMIT', value: '300' }
  { name: 'CLAUDE_CODE_OAUTH_TOKEN', value: claudeOauthToken }
]

// Users__0__Id, Users__0__KeyHash, Users__0__MemoryStoreId, Users__1__Id, ...
var userSettings = flatten(map(range(0, length(users)), i => [
  { name: 'Users__${i}__Id', value: users[i].Id }
  { name: 'Users__${i}__KeyHash', value: users[i].KeyHash }
  { name: 'Users__${i}__MemoryStoreId', value: users[i].MemoryStoreId }
]))

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: registryName
  location: location
  sku: { name: 'Basic' }
  properties: {
    // The GitHub workflow pushes with the admin user name and password (GitHub secrets ACR_USERNAME, ACR_PASSWORD).
    // The Web App pulls with its managed identity (no password).
    adminUserEnabled: true
  }
}

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: '${webAppName}-plan'
  location: location
  kind: 'linux'
  sku: {
    name: planSku
    capacity: 1 // ONE instance: the app keeps an in-memory cache and the data is on its disk.
  }
  properties: {
    reserved: true // Linux.
  }
}

resource site 'Microsoft.Web/sites@2023-12-01' = {
  name: webAppName
  location: location
  kind: 'app,linux,container'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    clientAffinityEnabled: false
    siteConfig: {
      linuxFxVersion: 'DOCKER|${containerImage}'
      acrUseManagedIdentityCreds: true
      alwaysOn: true // The recap worker runs in the background.
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      appSettings: concat(baseSettings, userSettings)
    }
  }
}

// The publish profile (GitHub secret AZURE_WEBAPP_PUBLISH_PROFILE) needs basic authentication on the deploy (SCM) site.
// New Web Apps have it off. FTP stays off.
resource scmBasicAuth 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = {
  parent: site
  name: 'scm'
  properties: { allow: true }
}

resource ftpBasicAuth 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = {
  parent: site
  name: 'ftp'
  properties: { allow: false }
}

// The Web App pulls images from the registry with its managed identity.
resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, site.id, acrPullRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: site.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

output webAppName string = site.name
output webAppUrl string = 'https://${site.properties.defaultHostName}'
output registryName string = registry.name
output registryLoginServer string = registryLoginServer
