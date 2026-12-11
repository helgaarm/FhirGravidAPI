# Arkitektur

## Forespørselsflyt

Diagrammet viser ordinær autentisert HelseID-drift. Azure-testene har to egne tillitskjeder for helsepersonell og innbygger. [Diagram over begge testinstansene](security-architecture.md#to-tillitskjeder-i-azure-test)

```mermaid
flowchart LR
    Client["FHIR-klient"]
    Gateway["auth-gateway"]
    Api["PopulationDataFacade.Api"]
    Infrastructure["PopulationDataFacade.Infrastructure"]
    HelseID["HelseID"]
    DHG["DHG API"]
    Snapshot["PopulationSnapshot"]
    Mapper["FHIR R4-mapping"]
    Resources["Patient / Observation / Encounter / CareTeam / Bundle"]

    Client -->|"HelseID-token og DPoP-bevis"| Gateway
    Gateway -->|"Validert forespørsel og intern hemmelighet"| Api
    Api --> Infrastructure
    Infrastructure -->|"Tokenutveksling og DPoP"| HelseID
    Infrastructure -->|"GET /status og GET /record/{latestRecordId}"| DHG
    Infrastructure --> Snapshot
    Snapshot --> Mapper
    Mapper --> Resources
```

I autentisert modus validerer gatewayen HelseID-token, DPoP-bevis og påkrevd tilgangsomfang. Helsesjekker og eksplisitt offentlig testdokumentasjon er unntatt. Det private API-et validerer tokenet på nytt og krever gatewayens interne hemmelighet. OAuth-tilgangsomfanget konfigureres med `HelseId:FacadeScope` og er som standard `nhn:population-data-facade/read`; `population.read` er navnet på den interne autorisasjonspolicyen.

`POST /fhir/*/_search` mottar en identifikator på elleve ASCII-sifre i en `application/x-www-form-urlencoded`-kropp. Autentisert drift krever det konfigurerte OAuth-tilgangsomfanget. Utenfor lokal `DevelopmentTestMode` lager API-et en pseudonym FHIR-ID med `HMAC-SHA-256`. I lokal `DevelopmentTestMode` godtas bare identifikatorer fra konfigurerte syntetiske aliaser. Fødselsnummer i URL støttes ikke. Se [identifikatorformat og ID-er](patient-context-testing.md#identifikatorformat-og-id-er).

I lokal `DevelopmentTestMode` er API-ets Swagger- og FHIR-ruter anonyme. Modusen godtas bare i `Development` mot DHG Test og med en loopback-lytter. Utgående DHG-kall bruker fortsatt HelseID og DPoP.

Helsepersonelltesten i Azure bruker `HelseIdTestToken:AllowAnonymousHosting=true` i `Staging` og gatewaymodus `anonymous-test`. Swagger og FHIR krever ingen konsumentinnlogging. Gatewayen fjerner innkommende `Authorization` og `DPoP`. Utgående DHG-kall bruker TEST-tokenverktøyet med konfigurert syntetisk helsepersonellidentitet, uten delegering av konsumentens identitet. Denne instansen bruker ikke innkommende STS. Se [Azure-oppsettet](azure-test-deployment.md).

Innbyggertesten bruker en egen Container App, Swagger og `PopulationDataFacade.CitizenApi`. Proxyen videresender Bearer-headeren over loopback. CitizenApi validerer Helsenorge-tokenet og søkepasienten og sender samme token til DHG for status og journal. Felles audience er `nhn:maternity-record`. Begge testmåtene gjenbruker FHIR/DHG-mappingen. Se [STS-innbyggerintegrasjon](helsenorge-sts-citizen.md) og [sikkerhetsarkitektur](security-architecture.md).

Det separate `AllowAuthenticatedHosting`-oppsettet beholder innkommende HelseID/DPoP, men bruker samme TEST-tokenverktøy for utgående DHG-kall. De to hostede testmodusene krever DHG Test og kan ikke kombineres med hverandre eller med lokal `DevelopmentTestMode`.

API-laget arbeider bare med `PopulationSnapshot`. DHG JSON-stier, headernavn og transportkontrakter finnes i Infrastructure.

Fasaden implementerer ikke `Questionnaire`, `QuestionnaireResponse`, `$populate`, `item.definition` eller `linkId`. Det finnes ingen spørreskjemaspesifikk mapping i kildekoden.

## Prosjekter og ansvar

<table>
  <thead>
    <tr><th width="50%" scope="col">Prosjekt</th><th width="50%" scope="col">Ansvar</th></tr>
  </thead>
  <tbody>
    <tr><td><code>auth-gateway</code></td><td>Videresender til privat API; validerer HelseID, DPoP, tilgangsomfang og gjenbruk av bevis i autentisert modus</td></tr>
    <tr><td>Core</td><td>Kildeuavhengige kliniske verdityper, koder og FHIR-mapping</td></tr>
    <tr><td>Infrastructure</td><td>DHG-kontrakt, valg av aktivt helsekort, HelseID, DPoP, HTTP-feilhåndtering og kildemapping</td></tr>
    <tr><td>Api</td><td>Modusavhengig autorisasjon og JWT-/gatewayvalidering, pasientidentitet, FHIR-endepunkter og feilformat</td></tr>
    <tr><td>CitizenApi</td><td>Innbygger-Swagger, JWKS og validering av Helsenorge STS. Deler FHIR-søkene med Api.</td></tr>
    <tr><td>Tests</td><td>Transportkontrakt, mappingregler og HTTP-kontrakt</td></tr>
  </tbody>
</table>

## Konsistens og feilhåndtering

Hver forespørsel leser `/status` og deretter posten angitt av `latestRecordId`. Post-ID-en og statusen `ACTIVE` kontrolleres før mapping. Fasaden mellomlagrer ikke pasient- eller tokendata mellom forespørsler. Avvik gir en kontrollert feil og aldri et delvis datasett.

DHG GET-kall prøves på nytt ved nettverksfeil, tidsavbrudd, 408, 429, 502, 503 og 504. Ventetiden har jitter og følger `Retry-After`. Ordinær HelseID-autorisasjon støtter ett nytt forsøk ved en DHG `DPoP-Nonce`-utfordring. TEST-tokenverktøyet kan ikke besvare denne utfordringen og gir en kontrollert feil. Andre 401- og 403-svar prøves ikke på nytt. Autorisasjon utføres for hvert DHG-kall.

## FHIR-valg

- Morens `Patient` kan inneholde navn og adresse når DHG leverer dem. Fødselsnummer utelates fra både `Patient.id` og `Patient.identifier`; pseudonym ID gjør ikke resten av ressursen anonym.
- Fosterets `Patient` er minimal og inneholder ikke navn, adresse, fødselsnummer, kjønn eller fødselsdato.
- Eksplisitte DHG-opplysninger mappes til `Observation` når betydningen er entydig.
- Kontrollbesøk mappes til `Encounter`.
- `null` utelates, mens eksplisitt `false` beholdes.
- Kildens `lastUpdated` mappes til `meta.lastUpdated`; måledato mappes til `effective[x]`.
- Kliniske koder kommer fra SNOMED CT, NLK, Volven eller LOINC. Måleenheter bruker UCUM.
- Ukjente kodesystemer, enumverdier og fritekst eksponeres ikke automatisk.
