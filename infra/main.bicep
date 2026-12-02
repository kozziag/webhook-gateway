targetScope = 'resourceGroup'

@description('Short environment name used in resource names. Use a different resource group for dev, test, and production.')
@allowed(['dev', 'test', 'prod'])
param environmentName string = 'dev'

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Idempotency table name.')
param idempotencyTableName string = 'WebhookIdempotency'

param calendlySigningSecretName string = 'webhooks--calendly--signing-key'
param gatewayKeySecretName string = 'webhooks--power-automate--gateway-key'
param endpointUrlSecretName string = 'webhooks--power-automate--endpoint-url'
param setupKeySecretName string = 'webhooks--setup--key'

@description('Seconds Calendly timestamps may be in the past. Calendly sample uses 180.')
param timestampToleranceSeconds int = 180

@description('Seconds a Calendly timestamp may be ahead of this function.')
param futureSkewSeconds int = 60

@description('HTTP timeout when calling Power Automate. Stay under Calendly 15 second read timeout.')
param powerAutomateTimeoutSeconds int = 12

var suffix = uniqueString(resourceGroup().id)
var storageName = 'st${suffix}'
var vaultName = 'kv-wh-${suffix}'
var planName = 'plan-webhooks-${environmentName}-${suffix}'
var functionAppName = 'func-webhooks-${environmentName}-${suffix}'
var appInsightsName = 'appi-webhooks-${environmentName}-${suffix}'
var keyVaultSecretsUser = '4633458b-17de-408a-b874-0445c86b69e6'
var keyVaultSecretsOfficer = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
var storageTableDataContributor = '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'
var websiteContributor = 'de139f84-1756-47ae-9be6-808fbbe84772'

resource storage 'Microsoft.Storage/storageAccounts@2023-01-01' = {
  name: storageName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
    allowSharedKeyAccess: true
  }
}

var deploymentContainerName = 'deploymentpackage'

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' = {
  parent: storage
  name: 'default'
}

resource deploymentContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: deploymentContainerName
  properties: {
    publicAccess: 'None'
  }
}

resource tableService 'Microsoft.Storage/storageAccounts/tableServices@2023-01-01' = {
  parent: storage
  name: 'default'
}

resource idempotencyTable 'Microsoft.Storage/storageAccounts/tableServices/tables@2023-01-01' = {
  parent: tableService
  name: idempotencyTableName
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    Request_Source: 'rest'
  }
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: planName
  location: location
  sku: {
    name: 'FC1'
    tier: 'FlexConsumption'
  }
  kind: 'functionapp'
  properties: {
    reserved: true
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    publicNetworkAccess: 'Enabled'
  }
}

var functionAppSettings = [
  {
    name: 'AzureWebJobsStorage'
    value: 'DefaultEndpointsProtocol=https;AccountName=${storage.name};EndpointSuffix=${environment().suffixes.storage};AccountKey=${storage.listKeys().keys[0].value}'
  }
  {
    name: 'FUNCTIONS_EXTENSION_VERSION'
    value: '~4'
  }
  {
    name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
    value: appInsights.properties.ConnectionString
  }
  {
    name: 'KeyVaultUri'
    value: vault.properties.vaultUri
  }
  {
    name: 'PowerAutomate__EndpointUrl'
    value: '@Microsoft.KeyVault(VaultName=${vault.name};SecretName=${endpointUrlSecretName})'
  }
  {
    name: 'PowerAutomate__GatewayKeySecretName'
    value: gatewayKeySecretName
  }
  {
    name: 'PowerAutomate__TimeoutSeconds'
    value: string(powerAutomateTimeoutSeconds)
  }
  {
    name: 'Webhook__Providers__calendly__SigningSecretName'
    value: calendlySigningSecretName
  }
  {
    name: 'Webhook__Providers__calendly__TimestampToleranceSeconds'
    value: string(timestampToleranceSeconds)
  }
  {
    name: 'Webhook__Providers__calendly__FutureSkewSeconds'
    value: string(futureSkewSeconds)
  }
  {
    name: 'Webhook__InFlightWindowSeconds'
    value: '30'
  }
  {
    name: 'Idempotency__TableName'
    value: idempotencyTableName
  }
  {
    name: 'Idempotency__TableEndpoint'
    value: 'https://${storage.name}.table.${environment().suffixes.storage}'
  }
  {
    name: 'Setup__SubscriptionId'
    value: subscription().subscriptionId
  }
  {
    name: 'Setup__ResourceGroup'
    value: resourceGroup().name
  }
  {
    name: 'Setup__KeySecretName'
    value: setupKeySecretName
  }
]

resource functionApp 'Microsoft.Web/sites@2024-04-01' = {
  name: functionAppName
  location: location
  kind: 'functionapp,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    reserved: true
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storage.properties.primaryEndpoints.blob}${deploymentContainerName}'
          authentication: {
            type: 'StorageAccountConnectionString'
            storageAccountConnectionStringName: 'AzureWebJobsStorage'
          }
        }
      }
      scaleAndConcurrency: {
        maximumInstanceCount: 100
        instanceMemoryMB: 2048
      }
      runtime: {
        name: 'dotnet-isolated'
        version: '10.0'
      }
    }
    siteConfig: {
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      appSettings: functionAppSettings
      cors: {
        allowedOrigins: []
      }
    }
  }
  dependsOn: [
    deploymentContainer
  ]
}

resource keyVaultRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, functionApp.id, keyVaultSecretsUser)
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUser)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource keyVaultOfficerRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, functionApp.id, keyVaultSecretsOfficer)
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsOfficer)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource tableRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, functionApp.id, storageTableDataContributor)
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource referenceRefreshRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(functionApp.id, functionApp.id, websiteContributor)
  scope: functionApp
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', websiteContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

output functionAppName string = functionApp.name
output webhookUrl string = 'https://${functionApp.name}.azurewebsites.net/api/webhooks/calendly'
output setupUrl string = 'https://${functionApp.name}.azurewebsites.net/setup'
output keyVaultName string = vault.name
output keyVaultUri string = vault.properties.vaultUri
output storageAccountName string = storage.name
output idempotencyTableName string = idempotencyTable.name
output functionPrincipalId string = functionApp.identity.principalId
output applicationInsightsName string = appInsights.name
