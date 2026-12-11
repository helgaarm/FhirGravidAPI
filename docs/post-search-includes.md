# Lokal test av POST-søk og mor–foster-relasjoner

Dette beskriver den lokale endringen. Den publiseres ikke til Azure som del av lokal testing.

## Start API-et

Behold eksisterende DHG Test-/HelseID-konfigurasjon i user-secrets. Lokal `DevelopmentTestMode` krever at testfødselsnummeret finnes under `PatientContext:TestAliases`; aliasnavnet brukes bare i konfigurasjonen. Se [lokalt oppsett](patient-context-testing.md).

Fra repositoryroten:

```powershell
dotnet build
dotnet test
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DevelopmentTestMode__Enabled = 'true'
dotnet run --no-build --no-launch-profile --project src/PopulationDataFacade.Api -- --urls http://localhost:5184
```

Åpne [lokal Swagger](http://localhost:5184/swagger/index.html). `GET /fhir/metadata` heter **Get server CapabilityStatement**. De øvrige fire FHIR-operasjonene er POST `_search`. Kliniske GET-ruter og `/test/patient-context/{alias}` er fjernet i alle tilgangsmoduser. De samme POST-skjemaene finnes i begge Azure-instansene. Innbyggerverten krever et eksternt Helsenorge-token og pasientidentifikator lik `sub`. [Velg Swagger](azure-test-deployment.md)

## Test mor og foster

1. Velg `POST /fhir/Observation/_search` og **Try it out**.
2. Oppgi godkjent syntetisk fødselsnummer for mor i `patient.identifier`.
3. Legg til tre separate verdier i `_include`: `Observation:subject`, `Observation:focus` og `Observation:encounter`.
4. La kode-, kategori- og datofiltre være tomme første gang, og utfør kallet.
5. Kontroller at `Observation.subject` peker på mor og at hver kjent `Observation.focus` peker på riktig foster i samme Bundle. `Observation.encounter` skal peke på den inkluderte konsultasjonen.

Alternativt, i et annet PowerShell-vindu:

```powershell
$bundle = ./scripts/Invoke-FhirTestApi.ps1 -BaseUrl http://localhost:5184 `
  -Resource Observation `
  -Include 'Observation:subject','Observation:focus','Observation:encounter'
```

Hjelperen spør skjult etter testfødselsnummer. Behold svaret i variabelen; ikke logg kliniske svar eller identifikatorer. Det gjøres ekte DHG Test-kall når du søker. Lokale automatiserte tester bruker egne syntetiske testdatasett og kontakter ikke DHG.

Den tilsvarende skjemakroppen er:

```text
patient.identifier=<godkjent-syntetisk-nin>&_include=Observation%3Asubject&_include=Observation%3Afocus&_include=Observation%3Aencounter
```

`_include` gjentas som eget felt; en kommaseparert streng er ikke støttet.

## Kontrakt for inkludering

| Søk | Tillatte `_include`-verdier |
| --- | --- |
| Observation | `Observation:subject`, `Observation:focus`, `Observation:encounter` |
| Encounter | `Encounter:patient` |
| CareTeam | `CareTeam:patient` |
| Patient | Ingen |

- Treff merkes `entry.search.mode=match`. Refererte tilleggsressurser merkes `include`.
- `Bundle.total` teller bare treff. Inkluderte ressurser dedupliseres og har konsistente `fullUrl`-verdier.
- `_include` er valgfritt. Uten feltet eller med tom verdi (`_include=`) returneres bare treff. Tomme verdier ignoreres også når feltet gjentas sammen med gyldige inkluderinger. Be om alle tre Observation-inkluderingene for å få mor, refererte fostre og konsultasjoner i samme svar.
- Alle ressurser kommer fra samme aktive DHG-øyeblikksbilde. Inkludering gir ingen ekstra DHG-lesing eller mellomlagring.
- Ett `code`-felt kan inneholde kommaseparerte `system|code`-par med OR-semantikk. `_include` gjelder da referanser fra alle treffene i kodeutvalget. Se [kodefilteret](api-contract.md#kodefilter-for-observation).
- Ugyldige verdier, jokertegn, `_include:iterate` og `_revinclude` gir `400` før kildelesing. Identifikator, `code`, `category` og `date` kan fortsatt ikke gjentas.
- Et filter uten treff gir `total=0` uten inkluderte ressurser. Et filtrert søk er ingen fullstendig oversikt over fostrene i svangerskapet.
- Uten positiv DHG-fosteridentitet opprettes verken foster-Patient eller `focus`. Manglende identitet fylles ikke inn fra fritekst eller antall fostre.
- En forespurt referanse som finnes i treffene, men ikke kan løses fra samme øyeblikksbilde, gir kontrollert `503 OperationOutcome` fremfor en ufullstendig inkludering.

## Slå opp referanser uten GET

En relativ referanse som `Patient/fetus-…` løses mot FHIR-basen i treffets `fullUrl`. Finn deretter nøyaktig én Bundle-entry med denne absolutte `fullUrl`-verdien. Ikke gjør et HTTP-kall til denne adressen; ressursen finnes allerede i Bundle.

FHIR beskriver [referanseoppløsning i Bundle](https://hl7.org/fhir/R4/bundle.html#references), [søkeinkluderinger](https://hl7.org/fhir/R4/search.html#include) og [foster som Observation.focus i mors journal](https://hl7.org/fhir/R4/observation-definitions.html#Observation.focus).

## Automatiske kontroller

Testene dekker tvillinger, gjentatte funn, filtrering, manglende fosteridentitet, referanser utenfor øyeblikksbildet, deduplisering, totalantall og referanseoppløsning. Eksisterende mappingtester kontrollerer at foster-ID-er skilles mellom mødre og svangerskap. HTTP-testene kontrollerer gjentatte inkluderingsfelt, én kildelesing, ukjente parametere, fjernede ruter og Swagger/OpenAPI-kontrakten. Autentiserings- og scope-testene kjøres fortsatt.
