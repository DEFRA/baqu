// The user-assigned managed identity the job uses to pull its image, sign in to Azure SQL,
// call the People API and, when enabled, send telemetry. It is user-assigned so its client ID
// is known at deploy time and the People API role and the SQL database user can be granted
// to a stable identity.

@description('Location for the identity.')
param location string

@description('Name of the identity.')
param name string

@description('Tags to apply.')
param tags object = {}

module identity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  name: 'baqu-identity'
  params: {
    name: name
    location: location
    tags: tags
    enableTelemetry: false
  }
}

output resourceId string = identity.outputs.resourceId
output principalId string = identity.outputs.principalId
output clientId string = identity.outputs.clientId
output name string = identity.outputs.name
