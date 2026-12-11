# Sikkerhetsarkitektur

## To tillitskjeder i Azure Test

| | Helsepersonelltest | Innbyggertest med Helsenorge STS |
| --- | --- | --- |
| HTTPS-ingress | `fhir-gravid-test` | `fhir-gravid-sts-test` |
| Pasientsøk fra Swagger | Anonymt søk på godkjent syntetisk fødselsnummer | Eksternt innbyggertoken. Søkepasienten må være tokenets `sub`. |
| Proxy til privat API | Gateway i `anonymous-test` fjerner Authorization og DPoP | Egen proxy i `passthrough` sender Bearer-tokenet over loopback til CitizenApi |
| Fasade til DHG Test | Maskintoken til status og syntetisk helsepersonelltoken til journal. Begge kall bruker DPoP og pasientheader. | Samme Bearer-token til `status/` og aktiv `record/{uuid}`. DHG mottar pasientkonteksten i tokenet. |

```mermaid
flowchart LR
    Client["Swagger for helsepersonelltest"] -->|"Anonym HTTPS"| A["Gateway · anonymous-test"]
    A -->|"Loopback"| H["Privat HelseID-fasade"]
    H <-->|"Testtoken og DPoP-bevis"| T["HelseID TEST-tokenverktøy"]
    H -->|"HelseID, DPoP og pasientheader"| DHG["DHG Test API"]
    STS["Helsenorge Test-02"] -->|"Eksternt token via Helsenorge"| Citizen["Swagger for innbygger"]
    Citizen -->|"HTTPS og Bearer"| Proxy["Egen ingress og proxy"]
    Proxy -->|"Bearer over loopback"| API["CitizenApi"]
    API -->|"Hent offentlige signeringsnøkler"| STS
    API -->|"Samme Bearer-token"| DHG
```

Hver vert har egen HMAC-nøkkel for pasient-ID. Bundle-referanser hører derfor til verten som utstedte dem. Begge vertene kontrollerer samtykke og aktiv journal før de returnerer data gjennom samme FHIR-mapping. [Swagger-adresser og testveiledning](azure-test-deployment.md) · [Diagrammer for presentasjoner](diagrams/security/README.md)

### Hvem får søke som innbygger?

Helsenorge skaffer det eksterne tokenet før klienten kaller fasaden. CitizenApi validerer signaturen med nøkler fra fast konfigurert JWKS, samt utsteder, levetid og felles audience `nhn:maternity-record`. Den kontrollerer scope `digitalthelsekortgravide`, representasjon `segselv` og pasientidentifikatoren i POST-kroppen før DHG kalles. Tokenet videresendes bare til de konfigurerte status- og journalrutene under DHG Test. Redirects er deaktivert.

Azure terminerer TLS ved ingressen. CitizenApi lytter på loopback og godtar konfigurert Host. Swagger og metadata kan leses anonymt. Swagger holder autorisasjonen i minnet og begrenser nettverkskall fra siden til samme opphav. Svar sendes med `Cache-Control: no-store`. [Tokenvalidering og nøkkelrotasjon](helsenorge-sts-citizen.md)

## Ordinær autentisert HelseID-drift

Diagrammet gjelder ordinær autentisert drift uten TEST-tokenverktøyet. Det beskriver ikke innkommende autentisering i den publiserte anonyme Azure-testinstansen.

```mermaid
flowchart LR
    subgraph Caller [Klientstyrt sone]
        Client["FHIR-klient"]
    end

    subgraph Facade [Fasade]
        Gateway["auth-gateway"]
        Api["Privat FHIR-API"]
        Infrastructure["DHG- og HelseID-integrasjon"]
    end

    subgraph External [Eksterne tjenester]
        HelseID["HelseID"]
        DHG["DHG API"]
        Telemetry["Telemetrimottaker"]
    end

    Client -->|"HelseID-token og DPoP-bevis"| Gateway
    Gateway -->|"Validert forespørsel og intern hemmelighet"| Api
    Gateway -->|"Discovery og JWKS"| HelseID
    Api --> Infrastructure
    Infrastructure -->|"Tokenutveksling og DPoP"| HelseID
    Infrastructure -->|"Utvekslet token, DPoP-bevis og fødselsnummerheader"| DHG
    Api -->|"Redigerte signaler med lav kardinalitet"| Telemetry
```

FHIR-laget mottar ikke DHG JSON-stier og bruker ingen alternativ datakilde. Fødselsnummer mottas bare i POST `_search`-kroppen og sendes videre i DHGs påkrevde header. Fødselsnummer brukes ikke som FHIR-identifikator og returneres ikke i svar.

Morens `Patient` kan likevel inneholde navn og adresse fra DHG. FHIR-svar skal behandles som kliniske data selv om ressurs-ID-en er pseudonym.

## Testmoduser og identitet

- Lokal `DevelopmentTestMode` tillater anonyme kall på loopback mot DHG Test og bruker konfigurerte syntetiske pasientaliaser.
- Azure Test bruker `Staging`, `AllowAnonymousHosting=true` og gatewaymodus `anonymous-test`. Innkommende token og DPoP-bevis fjernes. Utgående kall bruker TEST-tokenverktøyet og en konfigurert syntetisk helsepersonellidentitet; konsumentens identitet delegeres ikke.
- Det separate `AllowAuthenticatedHosting`-oppsettet beholder innkommende HelseID/DPoP og bruker TEST-tokenverktøyet bare for utgående DHG-kall.

JWT-, DPoP-, gjenbruks- og gatewayhemmelighetsvalidering av HelseID-kall gjelder autentisert modus. Den anonyme Azure-instansen har HTTPS-ingress, API-lytter på `127.0.0.1:8081` og eksplisitt `AllowedHosts`. Se [moduskrav og Azure-oppsett](azure-test-deployment.md).

## Kontroller i autentisert modus

- Validering av HelseID-token og DPoP-bevis i Go-gatewayen.
- Kontroll av tokenformat, utsteder, én målgruppe, levetid, tilgangsomfang, signatur, `htm`, `htu`, `ath`, `cnf.jkt` og unik `jti`.
- Ny JWT-validering og kontroll av intern gatewayhemmelighet i det private .NET-API-et.
- OAuth-tilgangsomfang fra `HelseId:FacadeScope`, som standard `nhn:population-data-facade/read`. `population.read` er det interne policynavnet.
- Separate nøkler for klientpåstand og DPoP i ordinær tokenutveksling. TEST-tokenverktøyet erstatter disse i de eksplisitte testmodusene.

## Felles kontroller og pasientidentitet

- Fjerning av klientstyrte proxyheadere og interne gatewayheadere før videresending.
- POST `_search` med fødselsnummer i forespørselskroppen og pseudonym `Patient.id` utenfor lokal aliasmodus. På innbyggerverten må fødselsnummeret samsvare med `sub`.
- Kontroll av samtykke, personstatus, aktivt helsekort, post-ID og statusen `ACTIVE` før mapping.
- Oppstartsvalidering som avviser blanding av test- og produksjonsendepunkter.
- Ingen varig klinisk mellomlagring, alternative datakilder eller reservedata.
- `Cache-Control: no-store` på FHIR-svar.
- HelseID-verten normaliserer DHG-spor. CitizenApi har HTTP-klientlogging og automatisk HTTP-sporing avslått.
- `OperationOutcome` uten rå feilsvar fra HelseID eller DHG.
- På HelseID-verten krever produksjonsdokumentasjon eksplisitt aktivering og HelseID. CitizenApi støtter bare DHG Test.


Se [sikkerhet](security.md) og [oppsett av HelseID](helseid-setup.md).

Kliniske GET-operasjoner, `X-Patient-Context` og aliasendepunktet er fjernet. `GET /fhir/metadata` beholdes. POST-søk kan inkludere refererte ressurser fra samme DHG-øyeblikksbilde; ingen ny mellomlagring eller endring av autentisert tilgang er innført. Se [POST og relasjoner](post-search-includes.md).
