[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SubscriptionId,
    [Parameter(Mandatory)][string]$ResourceGroup,
    [Parameter(Mandatory)][string]$EnvironmentName,
    [Parameter(Mandatory)][string]$RegistryName,
    [Parameter(Mandatory)][string]$PullIdentityName,
    [Parameter(Mandatory)][string]$CitizenTag,
    [Parameter(Mandatory)][string]$GatewayTag,
    [ValidateSet('Validate','WhatIf','Deploy')][string]$Mode = 'Validate'
)

$ErrorActionPreference = 'Stop'
$appName = 'fhir-gravid-sts-test'
$template = Join-Path $PSScriptRoot '../infra/azure-citizen-test-app.bicep'
$scope = @('--subscription', $SubscriptionId, '--resource-group', $ResourceGroup, '--only-show-errors')
$apps = az containerapp list @scope --query '[].name' -o tsv
if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the target resource group.' }

if ($apps -contains $appName) {
    $key = az containerapp secret list @scope --name $appName --show-values --query "[?name=='patient-id-hmac-key'].value | [0]" -o tsv
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($key)) {
        throw 'Could not preserve the existing citizen HMAC key.'
    }
} else {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    $key = [Convert]::ToBase64String($bytes)
}

# The secure ARM parameter stays out of command-line arguments and deployment output.
$parameterPath = [IO.Path]::GetTempFileName()
try {
    $parameters = @{ patientIdHmacKey = @{ value = $key } }
    $document = @{
        '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters = $parameters
    }
    [IO.File]::WriteAllText($parameterPath, ($document | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    $common = @('--template-file', $template, '--name', $appName, '--parameters', "@$parameterPath",
        "citizenTag=$CitizenTag", "gatewayTag=$GatewayTag", "environmentName=$EnvironmentName",
        "registryName=$RegistryName", "pullIdentityName=$PullIdentityName")
    switch ($Mode) {
        'Validate' { az deployment group validate @scope @common -o none }
        'WhatIf'   { az deployment group what-if @scope @common --result-format ResourceIdOnly }
        'Deploy'   { az deployment group create @scope @common --query properties.outputs.swaggerUrl.value -o tsv }
    }
    if ($LASTEXITCODE -ne 0) { throw "CitizenApi deployment step $Mode failed." }
} finally {
    Remove-Item -LiteralPath $parameterPath -Force
}
