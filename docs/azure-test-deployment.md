# DHG Test i Azure uten konsumentinnlogging

## Swagger i nettleseren

Åpne [Swagger i Azure](https://fhir-gravid-test.blackbay-1cf2ad3e.norwayeast.azurecontainerapps.io/swagger/index.html).
Velg **GET /fhir/metadata → Try it out → Execute**. Svaret skal være `200` med en
FHIR `CapabilityStatement`. Ingen innlogging, token, skript eller repository kreves.

For pasientdata bruker du et godkjent syntetisk DHG Test-fødselsnummer i POST-kroppen:

| Operasjon | Felt |
| --- | --- |
| POST /fhir/Patient/_search | identifier |
| POST /fhir/Observation/_search | patient.identifier |
| POST /fhir/Encounter/_search | patient.identifier |
| POST /fhir/CareTeam/_search | patient.identifier |

POST-søk krever ingen `X-Patient-Context`. Azure-oppsettet trenger ingen pasientaliaser.
Kliniske GET-ruter er fjernet. POST-søk støtter valgfri `_include` for relaterte ressurser; utelatt eller tom verdi returnerer bare treffene. Se [inkluderinger og lokal testing](post-search-includes.md).

Identifikatoren må bestå av nøyaktig elleve ASCII-sifre. Det er ingen støtte for identifikatorsystem eller `system|value`; fasaden kontrollerer heller ikke kontrollsifre eller identifikatortype. Se [identifikatorformat og ID-er](patient-context-testing.md#identifikatorformat-og-id-er). Samme identifikator og samme servernøkkel gir samme pseudonyme `Patient.id`. Morens Patient kan inneholde navn og adresse fra DHG, men NIN utelates.

Bruk `/swagger/v1/swagger.json` som primær generert forespørselskontrakt. `/openapi/v1.json` bruker samme skjema- og inkluderingsbeskrivelse som Swagger. Begge spesifikasjonene mangler noen feilsvar, inkludert `503`. Se [API-kontrakt og feil](api-contract.md).

## Tilgang og utgående DHG-kall

Den publiserte testinstansen tillater anonyme Swagger- og FHIR-kall. Brukerinnlogging
og innkommende system-til-system STS er ikke en del av dette testoppsettet.
DHG API er fortsatt eneste runtime-datakilde; ingen kliniske data caches permanent.

`HelseIdTestToken:AllowAnonymousHosting=true` krever at vertsmiljøet er `Staging`,
`Dhg:Environment=Test`, `HelseIdTestToken:Enabled=true`,
`HelseIdTestToken:AllowAuthenticatedHosting=false` og `DevelopmentTestMode:Enabled=false`.
Oppstart avvises i produksjon, ved manglende TTT-konfigurasjon eller blandede moduser.
Gatewaymodus `anonymous-test` krever HelseID Test, ekstern HTTPS og en privat
loopback-oppstrøm. API-et lytter bare på `127.0.0.1:8081`.
`ReverseProxy:ForwardedHeadersEnabled=true` lar API-et bruke gatewayens videresendte HTTPS-skjema i metadata og Bundle-URL-er.

Utgående DHG-kall bruker serverens HelseID TEST-tokenverktøy og eksplisitt konfigurert
syntetisk helsepersonellidentitet. TTT-nøkkelen og syntetisk konfigurasjon ligger i
Azure Container App secrets. De sendes aldri til Swagger eller konsumentene.
Denne flyten delegerer ikke konsumentens identitet til DHG.

Autentisert drift er fortsatt standard når de eksplisitte testflaggene er slått av.
`AllowAuthenticatedHosting` er et separat, eksisterende testoppsett med innkommende
HelseID/DPoP. Dette brukes ikke av den nå publiserte Azure-testinstansen.

## Valgfri PowerShell-klient

Konsumentene kan bruke en vanlig HTTP-klient uten konsumentnøkler:

```powershell
$baseUrl = 'https://fhir-gravid-test.blackbay-1cf2ad3e.norwayeast.azurecontainerapps.io'
$metadata = Invoke-RestMethod "$baseUrl/fhir/metadata"
$metadata.resourceType # CapabilityStatement
```

For utviklere som har repositoryet, er `scripts/Invoke-FhirTestApi.ps1` en valgfri
hjelper. Den trenger ingen user-secrets og spør skjult etter syntetisk fødselsnummer
for pasientsøk. Tildel FHIR-svaret til en variabel fremfor å logge det.

```powershell
$metadata = ./scripts/Invoke-FhirTestApi.ps1 -Resource Metadata
$observations = ./scripts/Invoke-FhirTestApi.ps1 -Resource Observation
```

## Publisering

`infra/azure-test-app.bicep` oppdaterer en separat Container App i et eksisterende
miljø med eksisterende ACR og image-pull-identitet. Andre apper og delt infrastruktur
endres ikke.

1. Kjør `dotnet build`, `dotnet test` og gatewaytestene. Bygg begge containerne fra
   et kontrollert kildekodesnapshot og bruk en unik tagg.
2. Push bildene som `fhir-gravid-api:<tagg>` og `fhir-gravid-auth-gateway:<tagg>`.
3. Kjør `scripts/deploy-azure-test.ps1` med abonnement, ressursgruppe, miljø,
   registry, pull-identitet og tagg. Valider med `-Mode Validate`, kontroller
   `-Mode WhatIf`, og publiser med `-Mode Deploy`.
4. Kontroller at siste revisjon er klar, Swagger med alle ressurser og
   `/fhir/metadata` returnerer 200 uten Authorization/DPoP. Et POST-søk med ugyldig
   identifikator skal returnere 400 før DHG kontaktes.
5. Verifiser datatilgangen separat med ett kontrollert POST-søk mot en godkjent syntetisk DHG Test-pasient. Registrer HTTP-status, ressursklasse og korrelasjons-ID; ikke lagre pasientidentifikator eller klinisk svar i logger. Hvis dette ikke er utført, rapporteres DHG-datatilgang som ikke verifisert.

Publiseringsskriptet bruker eksisterende .NET user-secrets bare for serverens
DHG-konfigurasjon. Den midlertidige parameterfilen slettes i `finally`. Eksisterende
interne gateway- og pasient-ID-nøkler bevares ved oppdatering.

Appen har én replika. POST-flyten bruker ingen pasientkontekst-token eller identitetskobling i minnet.
Readiness bekrefter prosessene, ikke DHG-tilgang.

Hvis Swagger og metadata virker, men pasientsøk feiler, følg [DHG-feilsøkingen](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler). En grønn Container App-revisjon eller `200` fra `/fhir/metadata` er ikke en test av utgående DHG-autorisasjon eller pasientoppslag.
