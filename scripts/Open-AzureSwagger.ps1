<#
.SYNOPSIS
Opens the Azure DHG Test Swagger page. No credentials or local settings required.
#>
[CmdletBinding()]
param()

Start-Process 'https://fhir-gravid-test.blackbay-1cf2ad3e.norwayeast.azurecontainerapps.io/swagger/index.html'
