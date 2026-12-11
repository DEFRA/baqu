// The BAQU Container Apps job: no ingress, one replica, no automatic retries. Settings mirror the
// README configuration table. The SQL connection strings are built here from the server and
// database names and the identity's client ID (Microsoft Entra authentication, no password) and
// are delivered as job secrets.

import { JobTrigger } from 'contracts.bicep'

@description('Location for the job.')
param location string

@description('Name of the job (2-32 characters).')
@minLength(2)
@maxLength(32)
param name string

@description('Resource ID of the Container Apps environment.')
param environmentResourceId string

@description('Immutable image reference (a digest or a specific tag, never latest).')
@minLength(1)
param containerImage string

@description('Login server of the registry the job pulls from.')
param registryLoginServer string

@description('Resource ID of the identity used for image pull, SQL, the People API and telemetry.')
param identityResourceId string

@description('Client ID of the same identity.')
param identityClientId string

@description('Container CPU in cores. Pair with containerMemory according to the Container Apps allowed combinations.')
param containerCpu string = '0.25'

@description('Container memory.')
param containerMemory string = '0.5Gi'

@description('Seconds one execution may run before the platform cancels it. Required: the real duration is not known yet.')
@minValue(60)
@maxValue(86400)
param replicaTimeoutSeconds int

@description('Manual start, or a schedule with a cron expression (evaluated in UTC).')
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

@description('Azure SQL server name for QC. All instances must use the same QC database, because the run lock lives there.')
@minLength(1)
param qcSqlServerFqdn string

@description('QC database name.')
@minLength(1)
param qcSqlDatabaseName string

@description('Send the BAQU.Run span to Application Insights.')
param appInsightsExport bool = true

@description('Application Insights connection string, used when appInsightsExport is true.')
@secure()
param applicationInsightsConnectionString string = ''

@description('Tags to apply.')
param tags object = {}

var excludeListEnv = [for (item, i) in workerExcludeList: {
  name: 'Options__ExcludeList__${i}'
  value: item
}]

var telemetryEnv = appInsightsExport ? [
  {
    name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
    value: applicationInsightsConnectionString
  }
  {
    name: 'Telemetry__ManagedIdentityClientId'
    value: identityClientId
  }
] : []

var baseEnv = [
  {
    name: 'ConnectionStrings__DAX'
    secretRef: 'dax-connection'
  }
  {
    name: 'ConnectionStrings__QC'
    secretRef: 'qc-connection'
  }
  {
    name: 'Options__TimeZoneId'
    value: workerTimeZoneId
  }
  {
    name: 'PeopleApi__BaseUrl'
    value: peopleApiBaseUrl
  }
  {
    name: 'PeopleApi__Scope'
    value: peopleApiScope
  }
  {
    name: 'PeopleApi__ManagedIdentityClientId'
    value: identityClientId
  }
]

var daxConnectionString = 'Server=tcp:${daxSqlServerFqdn},1433;Initial Catalog=${daxSqlDatabaseName};Authentication=Active Directory Managed Identity;User Id=${identityClientId};Encrypt=Mandatory;TrustServerCertificate=False;Connection Timeout=30;'
var qcConnectionString = 'Server=tcp:${qcSqlServerFqdn},1433;Initial Catalog=${qcSqlDatabaseName};Authentication=Active Directory Managed Identity;User Id=${identityClientId};Encrypt=Mandatory;TrustServerCertificate=False;Connection Timeout=30;'

module job 'br/public:avm/res/app/job:0.7.2' = {
  name: 'baqu-job'
  params: {
    name: name
    location: location
    tags: tags
    enableTelemetry: false
    environmentResourceId: environmentResourceId
    triggerType: jobTrigger.mode
    manualTriggerConfig: jobTrigger.mode == 'Manual' ? {
      parallelism: 1
      replicaCompletionCount: 1
    } : null
    scheduleTriggerConfig: jobTrigger.mode == 'Schedule' ? {
      cronExpression: jobTrigger.cronExpression
      parallelism: 1
      replicaCompletionCount: 1
    } : null
    replicaTimeout: replicaTimeoutSeconds
    // Retries stay off until the owner has accepted that a rerun is safe.
    replicaRetryLimit: 0
    managedIdentities: {
      userAssignedResourceIds: [
        identityResourceId
      ]
    }
    registries: [
      {
        server: registryLoginServer
        identity: identityResourceId
      }
    ]
    secrets: [
      {
        name: 'dax-connection'
        value: daxConnectionString
      }
      {
        name: 'qc-connection'
        value: qcConnectionString
      }
    ]
    containers: [
      {
        name: 'baqu'
        image: containerImage
        resources: {
          cpu: containerCpu
          memory: containerMemory
        }
        env: concat(baseEnv, excludeListEnv, telemetryEnv)
      }
    ]
  }
}

output name string = job.outputs.name
