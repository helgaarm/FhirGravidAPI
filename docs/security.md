# Sikkerhet

## Tillitsgrenser

Denne delen beskriver ordinær autentisert drift uten TEST-tokenverktøyet. De to Azure-testflytene er beskrevet nedenfor.

FHIR-klienten sender et HelseID-tilgangstoken og et DPoP-bevis til `auth-gateway`. Gatewayen validerer utsteder, målgruppe, levetid, tilgangsomfang, DPoP-signatur, `htm`, `htu`, `ath`, `cnf.jkt` og unik `jti`. Gjenbruk av samme DPoP-bevis avvises. Nøkkelen i gjenbruksregisteret er en SHA-256-verdi og inneholder ikke token eller kliniske data.

Gatewayen fjerner innkommende kopier av den interne gatewayheaderen. Det private API-et validerer JWT-et på nytt og sammenligner gatewayens delte hemmelighet i konstant tid.

Påkrevd OAuth-tilgangsomfang kommer fra `HelseId:FacadeScope` og er som standard `nhn:population-data-facade/read`. Gatewayens `HELSEID_SCOPE` må samsvare. `population.read` er navnet på API-ets interne autorisasjonspolicy.

Det innkommende tilgangstokenet brukes som `subject_token` i HelseID-tokenutvekslingen. Det utvekslede, DPoP-bundne tokenet har DHG-målgruppen `nhn:maternity-record` og tilgangsomfanget `nhn:maternity-record/api`.

HelseID-kall med `private_key_jwt` bruker:

- `typ=client-authentication+jwt`
- klient-ID som `iss` og `sub`
- HelseID-utstederen som `aud`
- unik `jti`
- maksimalt åtte sekunders levetid
- en ny klientpåstand ved ny forespørsel etter DPoP-nonce

Nøkkelen for klientpåstanden og DPoP-nøkkelen er separate hemmeligheter.

## Lokal utviklingstest

`DevelopmentTestMode` gjør API-ets Swagger- og FHIR-ruter anonyme. Modusen godtas bare i `Development` mot DHG Test, med loopback-lytter og en kjent loopback-motpart.

`HelseIdTestToken:Enabled` henter et nytt token og DPoP-bevis for hvert DHG-kall. `/status` bruker et maskintoken. `/record` bruker et brukertoken med konfigurert syntetisk HPR- og organisasjonskontekst. Token og DPoP-bevis mellomlagres, lagres permanent eller logges ikke.

## Hostet DHG Test

Azure-instansen for helsepersonelltest tillater anonyme konsumentkall med `HelseIdTestToken:AllowAnonymousHosting=true` og gatewaymodus `anonymous-test`. Dette krever `Staging`, DHG Test og aktivert TEST-tokenverktøy. Lokal `DevelopmentTestMode` og `AllowAuthenticatedHosting` må være deaktivert. Ingen brukerinnlogging eller innkommende STS er aktivert.

Gatewayen fjerner innkommende `Authorization` og `DPoP`. API-et utfører ingen JWT-/gatewayhemmelighetsvalidering av konsumentkallet i denne modusen. HTTPS-ingress, loopback-lytter og `AllowedHosts` er konfigurert i Azure-oppsettet. Utgående DHG-kall bruker fortsatt HelseID Test og DPoP med serverens syntetiske testidentitet. Denne identiteten representerer ikke konsumenten.

Det separate `AllowAuthenticatedHosting`-oppsettet krever innkommende HelseID/DPoP og bruker TEST-tokenverktøyet for utgående DHG-kall. Se [Azure-testpublisering](azure-test-deployment.md) for gjeldende anonymt oppsett.

## Innbyggertest med Helsenorge STS

Den separate STS-verten har offentlig Swagger og metadata. Alle pasientsøk krever et eksternt Bearer-token. CitizenApi validerer signatur, utsteder, audience, levetid, scope og representasjon, og kontrollerer at søkepasienten er tokenets `sub`. DHG får det samme tokenet ved henting av status og journal. Hver vert har sin egen HMAC-nøkkel. [Sikkerhetsarkitektur for begge flytene](security-architecture.md)

## Pasientvalg



FHIR POST `_search` mottar fødselsnummeret i en `application/x-www-form-urlencoded`-kropp og bruker ikke `X-Patient-Context`. I autentisert drift kreves det konfigurerte OAuth-tilgangsomfanget, som standard `nhn:population-data-facade/read`. Lokal utvikling og anonym Azure Test krever ingen konsumentlegitimasjon. Fasaden lager en pseudonym FHIR-ID med `HMAC-SHA-256` utenfor lokal aliasmodus. I lokal `DevelopmentTestMode` må fødselsnummeret samsvare med et konfigurert syntetisk alias.

Fødselsnummer i URL støttes ikke. Fødselsnummeret returneres ikke i FHIR, og forespørselskroppen logges ikke av applikasjonen.

NIN-input er begrenset til elleve ASCII-sifre uten identifikatorsystem. Det utføres ingen kontrollsiffer- eller typevalidering. HMAC bruker bare verdien og serverens hemmelige nøkkel. Se [identifikatorformat og ID-er](patient-context-testing.md#identifikatorformat-og-id-er). Morens `Patient` kan inneholde navn og adresse fra DHG; responsen er ikke anonymisert.


## Hemmeligheter og logging

Følgende skal ikke ligge i kildekode, containerbilder eller logger:

- tilgangstoken, oppfriskningstoken og DPoP-bevis
- autentiseringsnøkkelen til HelseID TEST-tokenverktøyet
- private JWK-er
- `PatientContext:PatientIdHmacKey`
- fødselsnummer
- DHG-svar og kliniske FHIR-data

Egne DHG-spor inneholder feilklasse, status, vertsnavn, normalisert operasjon (`status` eller `record`), forsøksnummer og korrelasjons-ID. Generisk HTTP-sporing er deaktivert for DHG-verten. En innkommende korrelasjons-ID godtas bare når den er en GUID.

## Nettverk og svar

Konfigurerte eksterne URL-er må bruke HTTPS. Test- og produksjonsendepunkter kan ikke blandes. Gatewayens oppstrøms-API må være loopback-basert. Kontroll mot den offentlige `Host`-verdien utføres av gatewayens autentisering i `authenticate`-modus; anonym Azure Test bruker API-ets konfigurerte `AllowedHosts` og loopback-binding.

FHIR-svar bruker `Cache-Control: no-store`. Swagger og OpenAPI er deaktivert som standard når applikasjons- eller DHG-miljøet er produksjon. Når `Swagger:EnabledInProduction=true`, krever rutene det konfigurerte OAuth-tilgangsomfanget gjennom policyen `population.read`.

Kliniske GET-operasjoner, `X-Patient-Context` og aliasendepunktet er fjernet. `GET /fhir/metadata` beholdes. POST-søk kan inkludere refererte ressurser fra samme DHG-øyeblikksbilde; ingen ny mellomlagring eller endring av autentisert tilgang er innført. Se [POST og relasjoner](post-search-includes.md).
