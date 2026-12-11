// Azure Container Registry for the BAQU image. The identity gets AcrPull only: there is no admin
// user and no shared pull credential. Zone redundancy is the platform default in regions that
// support zones, so the legacy zoneRedundancy property is left unset.

@description('Location for the registry.')
param location string

@description('Globally unique registry name (5-50 lowercase alphanumeric characters).')
param name string

@description('Registry SKU. Premium is only needed for geo-replication or private endpoints, which this template does not use.')
@allowed([
  'Basic'
  'Standard'
  'Premium'
])
param acrSku string = 'Basic'

@description('Principal ID of the identity that gets AcrPull.')
param pullIdentityPrincipalId string

@description('Tags to apply.')
param tags object = {}

var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

module registry 'br/public:avm/res/container-registry/registry:0.13.3' = {
  name: 'baqu-acr'
  params: {
    name: name
    location: location
    tags: tags
    acrSku: acrSku
    acrAdminUserEnabled: false
    enableTelemetry: false
    roleAssignments: [
      {
        principalId: pullIdentityPrincipalId
        principalType: 'ServicePrincipal'
        roleDefinitionIdOrName: acrPullRoleId
      }
    ]
  }
}

output name string = registry.outputs.name
output loginServer string = registry.outputs.loginServer
