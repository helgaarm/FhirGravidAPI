# API-kontrakt og generert dokumentasjon

## Spesifikasjon for konsumenter

Bruk `/swagger/v1/swagger.json` som primær generert spesifikasjon for forespørsler og Swagger UI på `/swagger/index.html` for interaktiv testing. Les også identifikatorreglene og feilkontrakten nedenfor før klientimplementering.

`/openapi/v1.json` genereres separat av ASP.NET Core. Dokumentet mangler for tiden POST `_search`-kroppene og den påkrevde `X-Patient-Context`-headeren for GET-operasjoner med pasientdata. Det bør derfor ikke brukes som grunnlag for klientgenerering. Den komplette beskrivelsen av disse forespørslene finnes i Swagger-spesifikasjonen, gjennom `PatientContextHeaderOperationFilter`.

Også Swagger-spesifikasjonen har begrensninger: den angir identifikatorfeltet som en streng uten det komplette formatkravet, og lister ikke alle feilstatusene. For eksempel kan en `503` vises som «Undocumented» selv om API-et returnerer en kontrollert `OperationOutcome`. Feiltabellen nedenfor supplerer begge genererte dokumentene. Lik kontrakt i de to generatorene og komplett responsmetadata gjenstår som implementasjonsarbeid.

## Forespørsler og identifikatorer

- POST `_search` bruker `application/x-www-form-urlencoded`, maksimalt 4096 byte og ingen `X-Patient-Context`.
- `Patient/_search` krever `identifier`. `Observation/_search`, `Encounter/_search` og `CareTeam/_search` krever `patient.identifier`.
- Identifikatoren må forekomme nøyaktig én gang og bestå av elleve ASCII-sifre. Ingen identifikatorsystemer, `system|value`, kontrollsifferkontroll eller validering av identifikatortype er implementert.
- GET-operasjoner med pasientdata krever beskyttet pasientkontekst, normalt i `X-Patient-Context`. Headernavnet kan konfigureres med `PatientContext:HeaderName`.
- Lokal utvikling og publisert Azure Test tillater anonyme konsumentkall. Ordinær autentisert drift krever HelseID/DPoP og konfigurert scope, som standard `nhn:population-data-facade/read`.

Se [pasient-ID og kontekst](patient-context-testing.md), [Azure-bruk](azure-test-deployment.md) og [FHIR-spørringer](../examples/fhir-queries.md). NIN returneres ikke i `Patient.identifier`; morens Patient kan inneholde navn og adresse fra DHG.

## Svar og feil

Vellykkede søk gir `200` med FHIR `Bundle`. Feil fra fasadens kontrollerte feilhåndtering gir `OperationOutcome` med `application/fhir+json` og `Cache-Control: no-store`. Statusene avhenger av operasjon og tilgangsmodus:

| HTTP | Betydning |
| --- | --- |
| 400 | Ugyldig pasientkontekst, identifikatorformat, skjema eller søkefilter |
| 401 | Ugyldig innkommende autentisering i autentisert modus, eller avvist utgående DHG-autorisasjon |
| 403 | Manglende scope, avvist pasientkontekst, DHG-tilgang eller samtykke |
| 404 | Ukjent alias eller pasient, eller manglende aktivt helsekort |
| 429 | DHG-begrensning etter klientens eventuelle nye forsøk |
| 500 | Konfigurasjonsfeil eller uventet intern feil |
| 503 | DHG-/HelseID-avhengighet utilgjengelig, tidsavbrudd eller ugyldig DHG-kontrakt |

Gatewayen kan i tillegg returnere `405` for metode, `413` for sin kroppsgrense og `502` når API-et ikke svarer. Azure-ingress og andre nettverksledd kan gi egne feil; klienter må håndtere både HTTP-status og innholdstype, uten å forutsette at alle svar er FHIR JSON.

En `401` fra anonym Azure Test betyr ikke automatisk at konsumenten skal logge inn: utgående DHG-autorisasjon kan også være årsaken. Bruk `X-Correlation-ID`, status og kontrollert feilmelding i feilsøking. Se [driftsveiledningen](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler).
