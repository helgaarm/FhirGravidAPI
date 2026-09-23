[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SubscriptionId,
    [Parameter(Mandatory)][string]$ResourceGroup,
    [Parameter(Mandatory)][string]$EnvironmentName,
    [Parameter(Mandatory)][string]$RegistryName,
    [Parameter(Mandatory)][string]$PullIdentityName,
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9-]{0,30}[a-z0-9]$')][string]$ImageTag,
    [ValidatePattern('^[a-z][a-z0-9-]{0,29}[a-z0-9]$')][string]$AppName = 'fhir-gravid-test',
    [ValidateSet('Validate', 'WhatIf', 'Deploy')][string]$Mode = 'Validate',
    [string]$UserSecretsFile = (Join-Path $env:APPDATA 'Microsoft/UserSecrets/PopulationDataFacade.Api-2ef8f39a-5bd2-4a31-8abc-8921706566a7/secrets.json')
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$templatePath = Join-Path $repositoryRoot 'infra/azure-test-app.bicep'
$configuration = Get-Content -LiteralPath $UserSecretsFile -Raw | ConvertFrom-Json
function Read-RequiredSetting([string]$Name) {
    $value = [string]$configuration.$Name
    if ([string]::IsNullOrWhiteSpace($value)) { throw "Missing secure configuration: $Name" }
    return $value
}
function New-RandomSecret {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($bytes)
}

# Existing app identities must remain stable across deployments. Never rotate them implicitly.
$existingNames = az containerapp list --resource-group $ResourceGroup --subscription $SubscriptionId --query '[].name' --output json --only-show-errors | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Unable to inspect existing container apps.' }
if ($existingNames -contains $AppName) {
    $existingSecrets = az containerapp secret list --name $AppName --resource-group $ResourceGroup --subscription $SubscriptionId --show-values --output json --only-show-errors | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'Unable to preserve the existing app secrets.' }
    $gatewaySecret = [string]($existingSecrets | Where-Object name -eq 'gateway-shared-secret').value
    $hmacKey = [string]($existingSecrets | Where-Object name -eq 'patient-id-hmac-key').value
    if ([string]::IsNullOrWhiteSpace($gatewaySecret) -or [string]::IsNullOrWhiteSpace($hmacKey)) {
        throw 'Existing gateway/HMAC secrets are missing; refusing implicit rotation.'
    }
} else {
    $gatewaySecret = New-RandomSecret
    $hmacKey = New-RandomSecret
}

$identity = @{
    clientId = Read-RequiredSetting 'HelseId:ClientId'
    orgnrParent = Read-RequiredSetting 'HelseIdTestToken:OrgnrParent'
    orgnrChild = Read-RequiredSetting 'HelseIdTestToken:OrgnrChild'
    practitionerNin = Read-RequiredSetting 'HelseIdTestToken:PractitionerNationalIdentityNumber'
    practitionerHpr = Read-RequiredSetting 'HelseIdTestToken:PractitionerHprNumber'
    practitionerName = Read-RequiredSetting 'HelseIdTestToken:PractitionerName'
    facilityName = Read-RequiredSetting 'HelseIdTestToken:TreatmentFacilityName'
    userRoleCode = Read-RequiredSetting 'HelseIdTestToken:UserRoleCode'
    clientTenancyType = [int](Read-RequiredSetting 'HelseIdTestToken:ClientTenancyType')
}
$parameters = @{
    '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
    contentVersion = '1.0.0.0'
    parameters = @{
        environmentName = @{ value = $EnvironmentName }
        registryName = @{ value = $RegistryName }
        pullIdentityName = @{ value = $PullIdentityName }
        appName = @{ value = $AppName }
        imageTag = @{ value = $ImageTag }
        testTokenAuthKey = @{ value = (Read-RequiredSetting 'HelseIdTestToken:AuthKey') }
        gatewaySharedSecret = @{ value = $gatewaySecret }
        patientIdHmacKey = @{ value = $hmacKey }
        testIdentity = @{ value = $identity }
    }
}

# Only a short-lived file in the current user's temporary directory holds parameter values.
# CLI arguments and outputs never contain secrets, tokens or synthetic person identifiers.
$parameterPath = Join-Path ([IO.Path]::GetTempPath()) ('fhir-azure-parameters-' + [Guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($parameterPath, ($parameters | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    $common = @('--subscription', $SubscriptionId, '--resource-group', $ResourceGroup,
        '--name', "$AppName-$ImageTag", '--template-file', $templatePath,
        '--parameters', "@$parameterPath", '--only-show-errors')
    switch ($Mode) {
        'Validate' { az deployment group validate @common --output none }
        'WhatIf' { az deployment group what-if @common --result-format ResourceIdOnly }
        'Deploy' { az deployment group create @common --query properties.outputs --output json }
    }
    if ($LASTEXITCODE -ne 0) { throw "Azure $Mode failed." }
} finally {
    if (Test-Path -LiteralPath $parameterPath) { Remove-Item -LiteralPath $parameterPath -Force }
    $parameters = $null
    $configuration = $null
    $existingSecrets = $null
}
