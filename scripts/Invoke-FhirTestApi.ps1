<#
.SYNOPSIS
Calls a local or deployed DHG Test facade without consumer credentials.
.DESCRIPTION
The hosted test API supplies its own HelseID credentials for outgoing DHG calls.
For patient searches, use an approved synthetic DHG Test patient. Omitting
PatientNin prompts without echoing it or adding it to shell history.
Assign the returned FHIR Bundle to a variable instead of logging it.
.EXAMPLE
$metadata = ./scripts/Invoke-FhirTestApi.ps1 -Resource Metadata
.EXAMPLE
$observations = ./scripts/Invoke-FhirTestApi.ps1 -Resource Observation
#>
[CmdletBinding()]
param(
    [ValidateSet('Metadata', 'OpenApi', 'Patient', 'Observation', 'Encounter', 'CareTeam')]
    [string]$Resource = 'Metadata',
    [string]$PatientNin,
    [string]$Code,
    [string]$Category,
    [string]$Date,
    [string[]]$Include = @(),
    [string]$BaseUrl = 'https://fhir-gravid-test.blackbay-1cf2ad3e.norwayeast.azurecontainerapps.io'
)

$ErrorActionPreference = 'Stop'
$BaseUrl = $BaseUrl.TrimEnd('/')

if ($Resource -ne 'Observation' -and ($Code -or $Category -or $Date)) {
    throw 'Code, Category and Date filters apply only to Observation searches.'
}
if ($Resource -in @('Metadata', 'OpenApi') -and $PatientNin) {
    throw 'Metadata and OpenApi requests do not accept a patient identifier.'
}
$supportedIncludes = switch ($Resource) {
    'Observation' { @('Observation:subject', 'Observation:focus', 'Observation:encounter') }
    'Encounter' { @('Encounter:patient') }
    'CareTeam' { @('CareTeam:patient') }
    default { @() }
}
foreach ($item in $Include) {
    if ($item -cnotin $supportedIncludes) { throw 'Unsupported inclusion for this resource.' }
}
$method = 'GET'
$path = '/fhir/metadata'
$form = $null
if ($Resource -eq 'OpenApi') {
    $path = '/openapi/v1.json'
} elseif ($Resource -ne 'Metadata') {
    if ([string]::IsNullOrWhiteSpace($PatientNin)) {
        $secureNin = Read-Host 'Approved synthetic DHG Test patient NIN (11 digits)' -AsSecureString
        try { $PatientNin = [Net.NetworkCredential]::new('', $secureNin).Password }
        finally { $secureNin.Dispose() }
    }
    if ($PatientNin -notmatch '^[0-9]{11}$') { throw 'The synthetic patient identifier must contain exactly 11 digits.' }
    $method = 'POST'
    $path = "/fhir/$Resource/_search"
    $identifierField = if ($Resource -eq 'Patient') { 'identifier' } else { 'patient.identifier' }
    $form = @{ $identifierField = $PatientNin }
    if ($Code) { $form.code = $Code }
    if ($Category) { $form.category = $Category }
    if ($Date) { $form.date = $Date }
}
$requestUrl = $baseUrl + $path
try {
    $requestArguments = @{
        Uri = $requestUrl
        Method = $method
        Headers = @{ Accept = 'application/fhir+json, application/json' }
        TimeoutSec = 120
        MaximumRedirection = 0
    }
    if ($form) {
        $requestArguments.ContentType = 'application/x-www-form-urlencoded'
        $pairs = @($form.GetEnumerator() | ForEach-Object {
            [Uri]::EscapeDataString([string]$_.Key) + '=' + [Uri]::EscapeDataString([string]$_.Value)
        })
        $pairs += @($Include | ForEach-Object { '_include=' + [Uri]::EscapeDataString($_) })
        $requestArguments.Body = $pairs -join '&'
    }
    try { Invoke-RestMethod @requestArguments }
    catch {
        $statusCode = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
        throw "FHIR request failed (HTTP $statusCode). Check the synthetic test patient and DHG availability. Sensitive error details have been suppressed."
    }
} finally {
    $requestArguments = $null; $PatientNin = $null; $form = $null; $pairs = $null
}
