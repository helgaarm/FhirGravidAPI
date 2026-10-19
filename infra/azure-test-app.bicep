@description('Existing Azure Container Apps environment in this resource group.')
param environmentName string
@description('Existing ACR with managed-identity image pull already configured.')
param registryName string
param pullIdentityName string
param appName string = 'fhir-gravid-test'
param location string = resourceGroup().location
@description('Unique image tag identifying the tested source snapshot.')
param imageTag string
@secure()
param testTokenAuthKey string
@secure()
param gatewaySharedSecret string
@secure()
param patientIdHmacKey string
@description('Approved synthetic DHG Test client and practitioner configuration; contains identifiers.')
@secure()
param testIdentity object

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}
resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: registryName
}
resource pullIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: pullIdentityName
}

var publicHost = '${appName}.${environment.properties.defaultDomain}'
var authority = 'https://helseid-sts.test.nhn.no'
var audience = 'nhn:population-data-facade'
var scope = 'nhn:population-data-facade/read'
var readyProbe = {
  type: 'Readiness'
  httpGet: { path: '/health/ready', port: 8080, scheme: 'HTTP' }
  periodSeconds: 10
  timeoutSeconds: 5
  failureThreshold: 3
}
var startupProbe = {
  type: 'Startup'
  httpGet: { path: '/health/ready', port: 8080, scheme: 'HTTP' }
  periodSeconds: 5
  timeoutSeconds: 5
  failureThreshold: 30
}

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: appName
  location: location
  tags: { purpose: 'DHG Test FHIR facade', source: 'helgaarm/FhirGravidAPI', release: imageTag }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${pullIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
      }
      registries: [{ server: registry.properties.loginServer, identity: pullIdentity.id }]
      secrets: [
        { name: 'helseid-test-token-auth-key', value: testTokenAuthKey }
        { name: 'gateway-shared-secret', value: gatewaySharedSecret }
        { name: 'patient-id-hmac-key', value: patientIdHmacKey }
        { name: 'synthetic-client-id', value: testIdentity.clientId }
        { name: 'synthetic-org-parent', value: testIdentity.orgnrParent }
        { name: 'synthetic-org-child', value: testIdentity.orgnrChild }
        { name: 'synthetic-practitioner-nin', value: testIdentity.practitionerNin }
        { name: 'synthetic-practitioner-hpr', value: testIdentity.practitionerHpr }
        { name: 'synthetic-practitioner-name', value: testIdentity.practitionerName }
        { name: 'synthetic-facility-name', value: testIdentity.facilityName }
      ]
    }
    template: {
      revisionSuffix: imageTag
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [
        {
          name: 'auth-gateway'
          image: '${registry.properties.loginServer}/fhir-gravid-auth-gateway:${imageTag}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'AUTH_GATEWAY_LISTEN_ADDR', value: ':8080' }
            { name: 'AUTH_GATEWAY_UPSTREAM_URL', value: 'http://127.0.0.1:8081' }
            { name: 'AUTH_GATEWAY_MODE', value: 'anonymous-test' }
            { name: 'AUTH_GATEWAY_PUBLIC_TEST_SWAGGER', value: 'true' }
            { name: 'AUTH_GATEWAY_EXTERNAL_SCHEME', value: 'https' }
            { name: 'AUTH_GATEWAY_EXTERNAL_HOST', value: publicHost }
            { name: 'AUTH_GATEWAY_SHARED_SECRET', secretRef: 'gateway-shared-secret' }
            { name: 'AUTH_GATEWAY_REPLAY_STORE', value: 'memory' }
            { name: 'AUTH_GATEWAY_SINGLE_REPLICA', value: 'true' }
            { name: 'HELSEID_AUTHORITY', value: authority }
            { name: 'HELSEID_AUDIENCE', value: audience }
            { name: 'HELSEID_SCOPE', value: scope }
          ]
          probes: [
            startupProbe
            readyProbe
            {
              type: 'Liveness'
              httpGet: { path: '/health/live', port: 8080, scheme: 'HTTP' }
              periodSeconds: 10
              timeoutSeconds: 5
              failureThreshold: 3
            }
          ]
        }
        {
          name: 'api'
          image: '${registry.properties.loginServer}/fhir-gravid-api:${imageTag}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
            { name: 'ASPNETCORE_URLS', value: 'http://127.0.0.1:8081' }
            { name: 'ASPNETCORE_HTTP_PORTS', value: '' }
            { name: 'AllowedHosts', value: '${publicHost};localhost;127.0.0.1' }
            { name: 'ReverseProxy__ForwardedHeadersEnabled', value: 'true' }
            { name: 'DevelopmentTestMode__Enabled', value: 'false' }
            { name: 'Swagger__PublicTestDocumentation', value: 'true' }
            { name: 'Dhg__Environment', value: 'Test' }
            { name: 'Dhg__BaseUrl', value: 'https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/' }
            { name: 'HelseId__Authority', value: authority }
            { name: 'HelseId__FacadeAudience', value: audience }
            { name: 'HelseId__FacadeScope', value: scope }
            { name: 'HelseId__ClientId', secretRef: 'synthetic-client-id' }
            { name: 'HelseIdTestToken__Enabled', value: 'true' }
            { name: 'HelseIdTestToken__AllowAuthenticatedHosting', value: 'false' }
            { name: 'HelseIdTestToken__AllowAnonymousHosting', value: 'true' }
            { name: 'HelseIdTestToken__AuthKey', secretRef: 'helseid-test-token-auth-key' }
            { name: 'HelseIdTestToken__OrgnrParent', secretRef: 'synthetic-org-parent' }
            { name: 'HelseIdTestToken__OrgnrChild', secretRef: 'synthetic-org-child' }
            { name: 'HelseIdTestToken__ClientTenancyType', value: string(testIdentity.clientTenancyType) }
            { name: 'HelseIdTestToken__PractitionerNationalIdentityNumber', secretRef: 'synthetic-practitioner-nin' }
            { name: 'HelseIdTestToken__PractitionerHprNumber', secretRef: 'synthetic-practitioner-hpr' }
            { name: 'HelseIdTestToken__PractitionerName', secretRef: 'synthetic-practitioner-name' }
            { name: 'HelseIdTestToken__UserRoleCode', value: testIdentity.userRoleCode }
            { name: 'HelseIdTestToken__TreatmentFacilityName', secretRef: 'synthetic-facility-name' }
            { name: 'AuthGateway__SharedSecret', secretRef: 'gateway-shared-secret' }
            { name: 'PatientContext__PatientIdHmacKey', secretRef: 'patient-id-hmac-key' }
            { name: 'Logging__LogLevel__Default', value: 'Warning' }
          ]
          // The API listens only on loopback. Probe it through the gateway's readiness forwarding.
          probes: [
            startupProbe
            readyProbe
            {
              type: 'Liveness'
              httpGet: { path: '/health/ready', port: 8080, scheme: 'HTTP' }
              periodSeconds: 10
              timeoutSeconds: 5
              failureThreshold: 6
            }
          ]
        }
      ]
    }
  }
}

output url string = 'https://${app.properties.configuration.ingress.fqdn}'
output containerAppName string = app.name
