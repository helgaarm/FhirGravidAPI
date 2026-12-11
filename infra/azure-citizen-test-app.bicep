param environmentName string
param registryName string
param pullIdentityName string
param location string = resourceGroup().location
param citizenTag string
param gatewayTag string
@secure()
param patientIdHmacKey string

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}
resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: registryName
}
resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: pullIdentityName
}

var appName = 'fhir-gravid-sts-test'
var publicHost = '${appName}.${environment.properties.defaultDomain}'
var resources = { cpu: json('0.25'), memory: '0.5Gi' }
var probes = [
  {
    type: 'Startup'
    httpGet: { path: '/health/ready', port: 8080 }
    periodSeconds: 5
    failureThreshold: 30
  }
  {
    type: 'Readiness'
    httpGet: { path: '/health/ready', port: 8080 }
    periodSeconds: 10
    failureThreshold: 3
  }
]

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: appName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'http', allowInsecure: false }
      registries: [{ server: registry.properties.loginServer, identity: identity.id }]
      secrets: [{ name: 'patient-id-hmac-key', value: patientIdHmacKey }]
    }
    template: {
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [
        {
          name: 'citizen-proxy'
          image: '${registry.properties.loginServer}/fhir-gravid-auth-gateway:${gatewayTag}'
          resources: resources
          // Only relay the request. CitizenApi authenticates the Bearer token.
          env: [
            { name: 'AUTH_GATEWAY_MODE', value: 'passthrough' }
            { name: 'AUTH_GATEWAY_UPSTREAM_URL', value: 'http://127.0.0.1:8081' }
          ]
          probes: probes
        }
        {
          name: 'citizen-api'
          image: '${registry.properties.loginServer}/fhir-gravid-citizen-api:${citizenTag}'
          resources: resources
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
            { name: 'ASPNETCORE_URLS', value: 'http://127.0.0.1:8081' }
            { name: 'ASPNETCORE_HTTP_PORTS', value: '' }
            { name: 'AllowedHosts', value: '${publicHost};127.0.0.1' }
            { name: 'Swagger__PublicTestDocumentation', value: 'true' }
            { name: 'PatientContext__PatientIdHmacKey', secretRef: 'patient-id-hmac-key' }
          ]
          probes: probes
        }
      ]
    }
  }
}

output swaggerUrl string = 'https://${app.properties.configuration.ingress.fqdn}/swagger/index.html'
