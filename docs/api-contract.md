# API-kontrakt og generert dokumentasjon

## Spesifikasjon for konsumenter

Bruk `/swagger/v1/swagger.json` som primær generert spesifikasjon for forespørsler og Swagger UI på `/swagger/index.html` for interaktiv testing. Les også identifikatorreglene og feilkontrakten nedenfor før klientimplementering.

Hent spesifikasjonen fra verten klienten skal kalle. CitizenApi beskriver `HelsenorgeSts` som HTTP Bearer på hvert POST-søk. Metadata er åpent. HelseID-verten tilbyr i tillegg `/openapi/v1.json` via ASP.NET Core. Generatorene bruker `FhirSearchOperationFilter` for skjemaer og gjentatte `_include`-felt. Feiltabellen nedenfor supplerer spesifikasjonene.

## Forespørsler og identifikatorer

- POST `_search` bruker `application/x-www-form-urlencoded`, maksimalt 4096 byte og ingen `X-Patient-Context`.
- `Patient/_search` krever `identifier`. `Observation/_search`, `Encounter/_search` og `CareTeam/_search` krever `patient.identifier`.
- Identifikatoren må forekomme nøyaktig én gang og bestå av elleve ASCII-sifre. Ingen identifikatorsystemer, `system|value`, kontrollsifferkontroll eller validering av identifikatortype er implementert.
- `GET /fhir/metadata` er eneste FHIR GET-operasjon og returnerer CapabilityStatement. Kliniske GET-ruter og aliasendepunktet er fjernet.
- POST Observation støtter gjentatt `_include` med `Observation:subject`, `Observation:focus` og `Observation:encounter`. Encounter og CareTeam støtter henholdsvis `Encounter:patient` og `CareTeam:patient`. Se [inkluderinger](post-search-includes.md).
- Helsepersonelltesten i Azure tillater anonyme konsumentkall. Innbyggertesten krever et eksternt innbyggertoken og en identifikator lik tokenets `sub`. Ordinær autentisert HelseID-drift krever HelseID/DPoP og konfigurert scope, som standard `nhn:population-data-facade/read`. [Velg testinstans](azure-test-deployment.md)

Se [pasient-ID og lokal testing](patient-context-testing.md), [Azure-bruk](azure-test-deployment.md) og [FHIR-spørringer](../examples/fhir-queries.md). NIN returneres ikke i `Patient.identifier`; morens Patient kan inneholde navn og adresse fra DHG.

## Kodefilter for Observation

`POST /fhir/Observation/_search` støtter ett valgfritt `code`-felt med ett eller flere `system|code`-par. Komma mellom parene gir OR-semantikk: observasjonen må matche minst ett par. Hvert par må angi både system og kode; et system arves ikke fra forrige par. Dette følger [FHIR R4s regler for OR-søk](https://hl7.org/fhir/R4/search.html#combining).

Eksempel på feltets verdi før skjemakoding:

```text
http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7
```

- Ett kodepar virker som før. Utelatt, tomt eller bare blanktegn i hele `code`-feltet betyr ingen kodefiltrering.
- Match skjer mot hele paret, inkludert supplerende standardkodinger. For eksempel matcher LOINC `29463-7` mors vekt selv om den primære kodingen er SNOMED CT.
- Dupliserte kodepar eller flere kodinger som matcher samme observasjon gir ikke doble Bundle-entries. Ulike målinger med samme kode beholdes.
- `category` og `date` kombineres med AND mot hele kodeutvalget. Svar inneholder bare tilgjengelige treff fra aktivt helsekort; alle etterspurte typer trenger ikke finnes.
- Ukjente, syntaktisk gyldige kodepar gir ingen treff for det paret. Bare ukjente par gir `200` med `Bundle.type=searchset` og `total=0`.
- Tomme listeelementer, manglende system eller kode, ekstra `|` uten escaping og ugyldig escaping gir `400 OperationOutcome` før DHG-lesing. Kode uten system, `|code` og `system|` støttes ikke.
- `code` kan bare forekomme én gang. Gjentatt `code` ville bety AND i FHIR og støttes fortsatt ikke; slike forespørsler gir `400`. Bruk komma i ett felt for OR.
- Bokstavelige spesialtegn i system eller kode escapes etter FHIR-reglene: `\,`, `\|`, `\$` og `\\`. Deretter skjemakodes hele feltet. For eksempel betyr `urn:example|a\,b` én kode med verdien `a,b`; et vanlig komma skiller alternativer. Prosentkoding alene erstatter ikke FHIR-escaping. Se [FHIR R4 escaping](https://hl7.org/fhir/R4/search.html#escaping).

Fasaden henter DHG-status og det aktive helsekortet én gang per vellykket søk og filtrerer lokalt. Kodefilteret sendes ikke til DHG. Normalt gjøres derfor to DHG-datakall uavhengig av antall koder; tokenkall og eventuelle nye forsøk kommer i tillegg. `_include` bruker samme øyeblikksbilde uten ekstra kildelesing eller mellomlagring.

Swagger/OpenAPI og `CapabilityStatement.rest.resource.searchParam.documentation` beskriver støtten. [Søkeeksemplene](../examples/fhir-queries.md#flere-observasjonskoder-i-ett-søk) viser hvordan tre observasjonstyper hentes i én Bundle. Funksjonen må publiseres separat før den er tilgjengelig i en allerede kjørende instans.

## Svar og feil

Vellykkede søk gir `200` med FHIR `Bundle`. Feil fra fasadens kontrollerte feilhåndtering gir `OperationOutcome` med `application/fhir+json` og `Cache-Control: no-store`. Statusene avhenger av operasjon og tilgangsmodus:

| HTTP | Betydning |
| --- | --- |
| 400 | Ugyldig inkludering, identifikatorformat, skjema eller søkefilter |
| 401 | Ugyldig innkommende autentisering i autentisert modus, eller avvist utgående DHG-autorisasjon |
| 403 | Manglende scope, avvist representasjon, søkepasient ulik `sub`, avvist DHG-tilgang eller samtykke |
| 404 | Ukjent testidentifikator eller pasient, eller manglende aktivt helsekort |
| 429 | DHG-begrensning etter klientens eventuelle nye forsøk |
| 500 | Konfigurasjonsfeil eller uventet intern feil |
| 503 | DHG-/HelseID-avhengighet utilgjengelig, tidsavbrudd eller ugyldig DHG-kontrakt |

Gatewayen kan i tillegg returnere `405` for metode, `413` for sin kroppsgrense og `502` når API-et ikke svarer. Azure-ingress og andre nettverksledd kan gi egne feil; klienter må håndtere både HTTP-status og innholdstype, uten å forutsette at alle svar er FHIR JSON.

En `401` fra anonym Azure Test betyr ikke automatisk at konsumenten skal logge inn: utgående DHG-autorisasjon kan også være årsaken. Bruk `X-Correlation-ID`, status og kontrollert feilmelding i feilsøking. Se [driftsveiledningen](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler).
