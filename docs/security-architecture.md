# Sikkerhetsarkitektur

## Tillitsgrenser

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

JWT-, DPoP-, gjenbruks- og gatewayhemmelighetsvalidering av konsumentkall gjelder autentisert modus. Gatewayens kontroll av innkommende `Host` skjer også der. Den anonyme Azure-instansen har HTTPS-ingress, API-lytter på `127.0.0.1:8081` og eksplisitt `AllowedHosts`. Disse nettverksgrensene identifiserer ikke konsumenten. Innkommende STS er utsatt. Se [moduskrav og Azure-oppsett](azure-test-deployment.md).

## Kontroller i autentisert modus

- Validering av HelseID-token og DPoP-bevis i Go-gatewayen.
- Kontroll av tokenformat, utsteder, én målgruppe, levetid, tilgangsomfang, signatur, `htm`, `htu`, `ath`, `cnf.jkt` og unik `jti`.
- Ny JWT-validering og kontroll av intern gatewayhemmelighet i det private .NET-API-et.
- OAuth-tilgangsomfang fra `HelseId:FacadeScope`, som standard `nhn:population-data-facade/read`. `population.read` er det interne policynavnet.
- Separate nøkler for klientpåstand og DPoP i ordinær tokenutveksling. TEST-tokenverktøyet erstatter disse i de eksplisitte testmodusene.

## Felles kontroller og pasientidentitet

- Fjerning av klientstyrte proxyheadere og interne gatewayheadere før videresending.
- POST `_search` med fødselsnummer i forespørselskroppen og pseudonym `Patient.id` utenfor lokal aliasmodus. Kallene krever HelseID bare i autentisert modus.
- Kontroll av samtykke, personstatus, aktivt helsekort, post-ID og statusen `ACTIVE` før mapping.
- Oppstartsvalidering som avviser blanding av test- og produksjonsendepunkter.
- Ingen varig klinisk mellomlagring, alternative datakilder eller reservedata.
- `Cache-Control: no-store` på FHIR-svar.
- Normaliserte DHG-spor uten dynamisk post-ID i URL-attributter.
- `OperationOutcome` uten rå feilsvar fra HelseID eller DHG.
- Swagger og OpenAPI er deaktivert som standard i produksjon og krever HelseID når de aktiveres.


Se [sikkerhet](security.md) og [oppsett av HelseID](helseid-setup.md).

Kliniske GET-operasjoner, `X-Patient-Context` og aliasendepunktet er fjernet. `GET /fhir/metadata` beholdes. POST-søk kan inkludere refererte ressurser fra samme DHG-øyeblikksbilde; ingen ny mellomlagring eller endring av autentisert tilgang er innført. Se [POST og relasjoner](post-search-includes.md).
