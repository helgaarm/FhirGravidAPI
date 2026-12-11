# Eksempler på FHIR-spørringer

I Azure har helsepersonelltesten og innbyggertesten hvert sitt vertsnavn. POST-feltene er like. For innbyggertesten bruker du `Authorization: Bearer <eksternt innbyggertoken>` og fødselsnummeret fra `sub`. [Swagger-adresser og valg av testmåte](../docs/azure-test-deployment.md)

Eksemplene bruker plassholdere. Ikke legg fødselsnummer, tilgangstoken, DPoP-bevis eller private nøkler i kildekontroll eller skallhistorikk. I autentisert modus brukes HTTPS-adressen foran `auth-gateway`.

```powershell
$facadeBase = "https://facade.example.test"
$accessToken = "<short-lived-access-token>"
$dpopProof = "<request-specific-dpop-proof>"
```

Hvert DPoP-bevis gjelder én forespørsel. `htu` er den eksterne URL-en uten spørringsstreng og fragment; `htm` er HTTP-metoden. I autentisert modus må vertsnavnet samsvare med `AUTH_GATEWAY_EXTERNAL_HOST`.

I lokal `DevelopmentTestMode` settes `$facadeBase` til API-adressen, normalt `https://localhost:7184`, og headerne `Authorization` og `DPoP` utelates.

Den publiserte [Azure-testinstansen](../docs/azure-test-deployment.md) tillater også anonyme kall. Sett `$facadeBase` til Azure-adressen, utelat autentiseringsheaderne og bruk POST-søk. Endringer i lokal kode krever separat publisering før de er tilgjengelige i Azure.

Lokale POST-søk krever et konfigurert syntetisk testfødselsnummer. Se [lokalt oppsett](../docs/patient-context-testing.md).

## POST-søk med fødselsnummer

Les den godkjente syntetiske identifikatoren interaktivt og send den i skjemaet, ikke i URL-en. Den må bestå av elleve ASCII-sifre; identifikatorsystem og `system|value` støttes ikke. Se [identifikatorreglene](../docs/patient-context-testing.md#identifikatorformat-og-id-er). Disse fire POST-søkene bruker ikke `X-Patient-Context`. Behold svarene i variabler uten å skrive kliniske data til konsollen:

```powershell
$secureNin = Read-Host "Godkjent syntetisk DHG Test-identifikator" -AsSecureString
try { $patientNin = [Net.NetworkCredential]::new('', $secureNin).Password }
finally { $secureNin.Dispose() }

$response = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Patient/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{ identifier = $patientNin }

$response = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Observation/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{
    "patient.identifier" = $patientNin
    category = "vital-signs"
    date = "ge2026-01-01"
  }

$response = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Encounter/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{ "patient.identifier" = $patientNin }

$response = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/CareTeam/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{ "patient.identifier" = $patientNin }
```

I lokal `DevelopmentTestMode` utelates autentiseringsheaderne. Fødselsnummeret må samsvare med ett konfigurert alias, og returnerte ressurser bruker aliasets logiske ID.

I autentisert drift må hvert kall ha HelseID-headerne nedenfor. `$dpopProof` opprettes for den aktuelle POST-URL-en og kan ikke gjenbrukes:

```powershell
$authenticatedSearchHeaders = @{
  Authorization = "DPoP $accessToken"
  DPoP = $dpopProof
  Accept = "application/fhir+json"
}

$response = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Patient/_search" `
  -Headers $authenticatedSearchHeaders `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{ identifier = $patientNin }
```

Tokenet må inneholde tilgangsomfanget fra `HelseId:FacadeScope`, som standard `nhn:population-data-facade/read`. `population.read` er den interne autorisasjonspolicyen. Utenfor lokal aliasmodus bruker svaret en pseudonym pasient-ID som er stabil for samme identifikator og HMAC-nøkkel. Fødselsnummeret returneres ikke og skal ikke legges i en GET-spørring. Sett `$patientNin = $null` når POST-søkene er ferdige.

## Flere observasjonskoder i ett søk

Bruk ett `code`-felt med komma mellom komplette `system|code`-par. Dette gir OR: svangerskapsalder, blodtrykk eller kroppsvekt. Les `$patientNin` interaktivt som vist ovenfor før kallet. Eksemplet gjelder lokal eller anonym testdrift; i autentisert drift må `-Headers $authenticatedSearchHeaders` også angis med et nytt DPoP-bevis for dette kallet.

```powershell
$observations = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Observation/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{
    "patient.identifier" = $patientNin
    code = "http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7"
  }
$patientNin = $null
```

PowerShell skjemakoder feltverdiene. Det eksisterende testskriptet kan også brukes lokalt og spør skjult etter syntetisk identifikator:

```powershell
$observations = ./scripts/Invoke-FhirTestApi.ps1 `
  -BaseUrl http://localhost:5184 `
  -Resource Observation `
  -Code 'http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7'
```

Treffene ligger i samme `searchset`-Bundle. Dupliserte kodepar lager ikke doble treff, men flere målinger av samme type beholdes. Hvert par må ha sitt eget system. `category` og `date` kan avgrense hele kodeutvalget; `category=vital-signs` vil utelate svangerskapsalder, som er mappet til `survey`. Uten `code` returneres alle tilgjengelige observasjoner som oppfyller øvrige filtre. Se [full kontrakt, escaping og feilhåndtering](../docs/api-contract.md#kodefilter-for-observation).

Ett søk gir normalt én DHG-statuslesing og én lesing av aktivt helsekort, uansett antall koder. Endringen må publiseres separat før eksemplet kan brukes mot en eksisterende Azure-instans.

## CapabilityStatement

Direkte kall til API-et er anonymt:

```powershell
$response = Invoke-RestMethod -Uri "$facadeBase/fhir/metadata" -Headers @{ Accept = "application/fhir+json" }
```

Gjennom gatewayen i `authenticate`-modus kreves HelseID-token og DPoP-bevis også for metadata:

```powershell
$metadataHeaders = @{
  Authorization = "DPoP $accessToken"
  DPoP = $dpopProof
  Accept = "application/fhir+json"
}
$response = Invoke-RestMethod -Uri "$facadeBase/fhir/metadata" -Headers $metadataHeaders
```

## Mor, foster og konsultasjon i samme svar

Bruk [lokalguiden for POST med inkluderinger](../docs/post-search-includes.md). Den viser gjentatte `_include`-felt og hvordan `Observation.subject`, `Observation.focus` og `Observation.encounter` slås opp i samme Bundle. Kliniske GET-ruter og aliasendepunktet er fjernet.

`Observation:subject` inkluderer mor, `Observation:focus` inkluderer refererte fostre og `Observation:encounter` inkluderer refererte konsultasjoner. `Encounter:patient` og `CareTeam:patient` inkluderer mor i sine respektive søk. Uten `_include` returneres bare treff.

Høyde, vekt og BMI før svangerskapet mangler `effective[x]` når DHG ikke leverer tidspunkt og inngår derfor ikke i et datofiltrert søk. Historikk for svangerskapsalder kan søkes med `code=http://loinc.org|18185-9`; klienten velger nyeste daterte treff.

Jordmor og helsestasjon returneres bare når de finnes i det aktive DHG-kortet. `Practitioner`, `PractitionerRole` og `Organization` ligger som inneholdte ressurser i `CareTeam`; fasaden gjør ingen katalogoppslag.

Et søk uten treff returnerer en `searchset`-Bundle med `total=0` uten inkluderte ressurser. Feil returneres som `OperationOutcome`.
