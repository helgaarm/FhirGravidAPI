# Avgrensning mot SDC og Questionnaire

Dette repositoriet implementerer ikke SDC-forhåndsutfylling, `Questionnaire`, `QuestionnaireResponse`, `$populate`, `StructureDefinition`-oppslag eller en utfyllingsmotor.

FHIR-fasaden kjenner ikke spørreskjema-ID-er, `linkId` eller `Questionnaire.item.definition`. API-et har ingen `definition`-søkeparameter og ingen mapping fra spørreskjema til DHG.

Den implementerte flaten består av FHIR-operasjonene for `Patient`, `Observation`, `Encounter` og `CareTeam`. Støttede søkeparametere står i [CapabilityStatement og README](../README.md#løsningen), og kjøreklare kall står i [FHIR-eksemplene](../examples/fhir-queries.md).

En konsument kan hente flere observasjonstyper i ett POST-søk ved å sende én kommaseparert `code`-verdi med OR-semantikk. For svangerskapsalder, blodtrykk og kroppsvekt brukes `http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7`. Se [eksemplet](../examples/fhir-queries.md#flere-observasjonskoder-i-ett-søk) og [kodefilterets kontrakt](api-contract.md#kodefilter-for-observation).

I en ekstern utfyllingsmotor kan ett felles Bundle-resultat gjenbrukes av flere FHIRPath-uttrykk, som velger observasjoner etter `code.coding.system` og `code.coding.code`. Motoren eller integrasjonslaget må utføre `POST /fhir/Observation/_search` med `patient.identifier` i skjemakroppen. Et `application/x-fhir-query`-uttrykk som bruker `Observation?patient=...` kan ikke sendes direkte til denne fasaden uten tilpasning. Fasaden utfører ikke uttrykkene eller velger nyeste måling på vegne av skjemaet.

Et søk uten treff returnerer en `searchset`-`Bundle` med `total=0`. Dette betyr at den aktive DHG-posten ikke inneholder et treff; det betyr ikke `false`. En eksplisitt `valueBoolean=false` beholdes. Feil returneres som `OperationOutcome`.
