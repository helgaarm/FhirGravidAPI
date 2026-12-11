<#
.SYNOPSIS
Opens Swagger for the selected Azure DHG Test facade.
.EXAMPLE
./scripts/Open-AzureSwagger.ps1 -Mode Citizen
#>
[CmdletBinding()]
param(
    [ValidateSet('HealthcareProfessional', 'Citizen')]
    [string]$Mode = 'HealthcareProfessional'
)

$appName = if ($Mode -eq 'Citizen') { 'fhir-gravid-sts-test' } else { 'fhir-gravid-test' }
Start-Process "https://$appName.blackbay-1cf2ad3e.norwayeast.azurecontainerapps.io/swagger/index.html"
