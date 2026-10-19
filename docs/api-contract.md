# API-kontrakt og generert dokumentasjon

## Spesifikasjon for konsumenter

Bruk `/swagger/v1/swagger.json` som primær generert spesifikasjon for forespørsler og Swagger UI på `/swagger/index.html` for interaktiv testing. Les også identifikatorreglene og feilkontrakten nedenfor før klientimplementering.

`/openapi/v1.json` genereres separat av ASP.NET Core. Begge generatorene bruker `FhirSearchOperationFilter` for POST-skjemaer, identifikatorformat og gjentatte `_include`-felt. Noen feilsvar, blant annet `503`, mangler fortsatt i generert responsmetadata; feiltabellen nedenfor supplerer spesifikasjonene.

## Forespørsler og identifikatorer

- POST `_search` bruker `application/x-www-form-urlencoded`, maksimalt 4096 byte og ingen `X-Patient-Context`.
- `Patient/_search` krever `identifier`. `Observation/_search`, `Encounter/_search` og `CareTeam/_search` krever `patient.identifier`.
- Identifikatoren må forekomme nøyaktig én gang og bestå av elleve ASCII-sifre. Ingen identifikatorsystemer, `system|value`, kontrollsifferkontroll eller validering av identifikatortype er implementert.
- `GET /fhir/metadata` er eneste FHIR GET-operasjon og returnerer CapabilityStatement. Kliniske GET-ruter og aliasendepunktet er fjernet.
- POST Observation støtter gjentatt `_include` med `Observation:subject`, `Observation:focus` og `Observation:encounter`. Encounter og CareTeam støtter henholdsvis `Encounter:patient` og `CareTeam:patient`. Se [inkluderinger](post-search-includes.md).
- Lokal utvikling og publisert Azure Test tillater anonyme konsumentkall. Ordinær autentisert drift krever HelseID/DPoP og konfigurert scope, som standard `nhn:population-data-facade/read`.

Se [pasient-ID og lokal testing](patient-context-testing.md), [Azure-bruk](azure-test-deployment.md) og [FHIR-spørringer](../examples/fhir-queries.md). NIN returneres ikke i `Patient.identifier`; morens Patient kan inneholde navn og adresse fra DHG.

## Svar og feil

Vellykkede søk gir `200` med FHIR `Bundle`. Feil fra fasadens kontrollerte feilhåndtering gir `OperationOutcome` med `application/fhir+json` og `Cache-Control: no-store`. Statusene avhenger av operasjon og tilgangsmodus:

| HTTP | Betydning |
| --- | --- |
| 400 | Ugyldig inkludering, identifikatorformat, skjema eller søkefilter |
| 401 | Ugyldig innkommende autentisering i autentisert modus, eller avvist utgående DHG-autorisasjon |
| 403 | Manglende scope, avvist DHG-tilgang eller samtykke |
| 404 | Ukjent testidentifikator eller pasient, eller manglende aktivt helsekort |
| 429 | DHG-begrensning etter klientens eventuelle nye forsøk |
| 500 | Konfigurasjonsfeil eller uventet intern feil |
| 503 | DHG-/HelseID-avhengighet utilgjengelig, tidsavbrudd eller ugyldig DHG-kontrakt |

Gatewayen kan i tillegg returnere `405` for metode, `413` for sin kroppsgrense og `502` når API-et ikke svarer. Azure-ingress og andre nettverksledd kan gi egne feil; klienter må håndtere både HTTP-status og innholdstype, uten å forutsette at alle svar er FHIR JSON.

En `401` fra anonym Azure Test betyr ikke automatisk at konsumenten skal logge inn: utgående DHG-autorisasjon kan også være årsaken. Bruk `X-Correlation-ID`, status og kontrollert feilmelding i feilsøking. Se [driftsveiledningen](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler).
