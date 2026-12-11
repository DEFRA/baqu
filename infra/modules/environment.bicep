// Container Apps environment for the job. It uses a Consumption workload profile and an
// existing, approved subnet: this template never creates or changes a VNet, subnet or firewall.
// The environment is internal, which is fine because the job has no ingress. Outbound access to
// SQL, the People API, Microsoft Entra ID and the registry depends on the subnet's network path,
// which the network team owns.

@description('Location for the environment.')
param location string

@description('Name of the environment.')
param name string

@description('Resource ID of the Log Analytics workspace that receives the console logs.')
param logAnalyticsWorkspaceResourceId string

@description('Resource ID of an existing, approved subnet delegated for Container Apps workload profiles.')
@minLength(10)
param infrastructureSubnetResourceId string

@description('Spread the environment across availability zones. UK West has no availability zones.')
param zoneRedundant bool

@description('Tags to apply.')
param tags object = {}

module managedEnvironment 'br/public:avm/res/app/managed-environment:0.17.1' = {
  name: 'baqu-cae'
  params: {
    name: name
    location: location
    tags: tags
    enableTelemetry: false
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceResourceId
    }
    publicNetworkAccess: 'Disabled'
    internal: true
    infrastructureSubnetResourceId: infrastructureSubnetResourceId
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
    zoneRedundant: zoneRedundant
  }
}

output resourceId string = managedEnvironment.outputs.resourceId
