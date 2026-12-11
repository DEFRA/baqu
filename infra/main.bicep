// BAQU infrastructure: the resources the job needs, in a new resource group.
//
//   az deployment sub create --location <region> --template-file infra/main.bicep --parameters infra/main.parameters.json
//
// It never creates or changes a VNet, subnet, firewall or SQL database, and it assigns no role
// on the People API or in SQL (see docs/operator-guide.md). Deploy it in two steps: first with
// containerImage empty (identity, monitoring, registry and environment, no job), then push the
// image to the registry and deploy again with containerImage set, which creates the job.

targetScope = 'subscription'

import { JobTrigger } from 'modules/contracts.bicep'

@description('Name of this deployment environment. It is used in resource names (shortened to fit their limits).')
@minLength(1)
@maxLength(64)
param environmentName string

@description('Azure region. UK West has no availability zones, so zoneRedundant must be false there.')
param location string = 'uksouth'

@description('Resource group name. Defaults to rg-baqu-<environmentName>.')
param resourceGroupName string = ''

@description('Immutable image reference (a digest or a specific tag, never latest). Leave empty for the first deployment: no job is created until it is set.')
param containerImage string = ''

@description('Container CPU in cores. Pair with containerMemory according to the Container Apps allowed combinations.')
param containerCpu string = '0.25'

@description('Container memory.')
param containerMemory string = '0.5Gi'

@description('Seconds one execution may run before the platform cancels it. Required: the real duration is not known yet.')
@minValue(60)
@maxValue(86400)
param replicaTimeoutSeconds int

@description('Manual start, {mode:"Manual"}, or a schedule, {mode:"Schedule", cronExpression:"<cron>"}. The cron expression is evaluated in UTC.')
param jobTrigger JobTrigger

@description('Options:TimeZoneId, the business time zone whose local dates match the SQL timestamps, for example Europe/London.')
param workerTimeZoneId string

@description('Options:ExcludeList, modifiers whose changes are ignored.')
param workerExcludeList array = []

@description('PeopleApi:BaseUrl, an absolute HTTPS URL.')
param peopleApiBaseUrl string

@description('PeopleApi:Scope, the People API application ID URI scope ending in /.default.')
param peopleApiScope string

@description('Azure SQL server name for DAX, for example dax-server.database.windows.net.')
@minLength(1)
param daxSqlServerFqdn string

@description('DAX database name.')
@minLength(1)
param daxSqlDatabaseName string

@description('Azure SQL server name for QC.')
@minLength(1)
param qcSqlServerFqdn string

@description('QC database name.')
@minLength(1)
param qcSqlDatabaseName string

@description('Send the BAQU.Run span to Application Insights. The workspace and component are created either way.')
param appInsightsExport bool = true

@description('Days Log Analytics keeps data. Required: the retention period is an owner decision.')
@minValue(0)
@maxValue(730)
param logRetentionInDays int

@description('Resource ID of an existing, approved subnet delegated for Container Apps workload profiles.')
@minLength(10)
param infrastructureSubnetResourceId string

@description('Spread the Container Apps environment across availability zones.')
param zoneRedundant bool = true

@description('Container registry SKU.')
@allowed([
  'Basic'
  'Standard'
  'Premium'
])
param acrSku string = 'Basic'

@description('Extra tags.')
param extraTags object = {}

var resolvedResourceGroupName = !empty(resourceGroupName) ? resourceGroupName : 'rg-baqu-${environmentName}'
var resourceToken = uniqueString(subscription().subscriptionId, resolvedResourceGroupName, environmentName)
// Container Apps names are limited to 32 characters.
var envToken = take(toLower(environmentName), 20)
var tags = union({
  workload: 'baqu'
  environment: environmentName
}, extraTags)

resource rg 'Microsoft.Resources/resourceGroups@2024-11-01' = {
  name: resolvedResourceGroupName
  location: location
  tags: tags
}

module identity 'modules/identity.bicep' = {
  name: 'identity'
  scope: rg
  params: {
    location: location
    name: 'id-baqu-${envToken}'
    tags: tags
  }
}

module monitoring 'modules/monitoring.bicep' = {
  name: 'monitoring'
  scope: rg
  params: {
    location: location
    logAnalyticsWorkspaceName: 'log-baqu-${envToken}'
    applicationInsightsName: 'appi-baqu-${envToken}'
    logRetentionInDays: logRetentionInDays
    telemetryIdentityPrincipalId: appInsightsExport ? identity.outputs.principalId : ''
    tags: tags
  }
}

module registry 'modules/registry.bicep' = {
  name: 'registry'
  scope: rg
  params: {
    location: location
    name: 'acrbaqu${resourceToken}'
    acrSku: acrSku
    pullIdentityPrincipalId: identity.outputs.principalId
    tags: tags
  }
}

module environment 'modules/environment.bicep' = {
  name: 'environment'
  scope: rg
  params: {
    location: location
    name: 'cae-baqu-${envToken}'
    logAnalyticsWorkspaceResourceId: monitoring.outputs.logAnalyticsWorkspaceResourceId
    infrastructureSubnetResourceId: infrastructureSubnetResourceId
    zoneRedundant: zoneRedundant
    tags: tags
  }
}

module job 'modules/job.bicep' = if (!empty(containerImage)) {
  name: 'job'
  scope: rg
  params: {
    location: location
    name: 'job-baqu-${envToken}'
    environmentResourceId: environment.outputs.resourceId
    containerImage: containerImage
    registryLoginServer: registry.outputs.loginServer
    identityResourceId: identity.outputs.resourceId
    identityClientId: identity.outputs.clientId
    containerCpu: containerCpu
    containerMemory: containerMemory
    replicaTimeoutSeconds: replicaTimeoutSeconds
    jobTrigger: jobTrigger
    workerTimeZoneId: workerTimeZoneId
    workerExcludeList: workerExcludeList
    peopleApiBaseUrl: peopleApiBaseUrl
    peopleApiScope: peopleApiScope
    daxSqlServerFqdn: daxSqlServerFqdn
    daxSqlDatabaseName: daxSqlDatabaseName
    qcSqlServerFqdn: qcSqlServerFqdn
    qcSqlDatabaseName: qcSqlDatabaseName
    appInsightsExport: appInsightsExport
    applicationInsightsConnectionString: appInsightsExport ? monitoring.outputs.applicationInsightsConnectionString : ''
    tags: tags
  }
}

output resourceGroupName string = rg.name
output registryName string = registry.outputs.name
output registryLoginServer string = registry.outputs.loginServer
output identityName string = identity.outputs.name
output identityClientId string = identity.outputs.clientId
output identityPrincipalId string = identity.outputs.principalId
output jobName string = job.?outputs.name ?? ''
