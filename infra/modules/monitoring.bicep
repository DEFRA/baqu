// Log Analytics workspace (receives the console logs of the Container Apps environment) and
// Application Insights (optional export of the BAQU.Run span). Local authentication is disabled
// on Application Insights, so the job's identity gets Monitoring Metrics Publisher to send telemetry.

@description('Location for the resources.')
param location string

@description('Name of the Log Analytics workspace.')
param logAnalyticsWorkspaceName string

@description('Name of the Application Insights component.')
param applicationInsightsName string

@description('Days Log Analytics keeps data. Required: the retention period is an owner decision.')
@minValue(0)
@maxValue(730)
param logRetentionInDays int

@description('Principal ID of the identity that gets Monitoring Metrics Publisher on Application Insights. Empty skips the assignment.')
param telemetryIdentityPrincipalId string = ''

@description('Tags to apply.')
param tags object = {}

var monitoringMetricsPublisherRoleId = '3913510d-42f4-4e42-8a64-420c390055eb'

module logAnalyticsWorkspace 'br/public:avm/res/operational-insights/workspace:0.16.2' = {
  name: 'baqu-law'
  params: {
    name: logAnalyticsWorkspaceName
    location: location
    tags: tags
    dataRetention: logRetentionInDays
    skuName: 'PerGB2018'
    enableTelemetry: false
  }
}

module applicationInsights 'br/public:avm/res/insights/component:0.8.0' = {
  name: 'baqu-appi'
  params: {
    name: applicationInsightsName
    location: location
    tags: tags
    kind: 'other'
    applicationType: 'other'
    workspaceResourceId: logAnalyticsWorkspace.outputs.resourceId
    disableLocalAuth: true
    enableTelemetry: false
    roleAssignments: empty(telemetryIdentityPrincipalId) ? [] : [
      {
        principalId: telemetryIdentityPrincipalId
        principalType: 'ServicePrincipal'
        roleDefinitionIdOrName: monitoringMetricsPublisherRoleId
      }
    ]
  }
}

output logAnalyticsWorkspaceResourceId string = logAnalyticsWorkspace.outputs.resourceId
output applicationInsightsConnectionString string = applicationInsights.outputs.connectionString
