# Helsenorge STS i innbyggerkontekst

`src/PopulationDataFacade.CitizenApi` er en egen kjørbar vert på `http://127.0.0.1:5384`. Eksisterende `PopulationDataFacade.Api`, portene 5184/7184, Go-gatewayen, Dockerfile og Azure-instansen beholder sine startkommandoer. Innbyggerverten deler FHIR-endepunkter og DHG-mapping, men har egen `appsettings.json`, egen UserSecretsId og egne publiserte filer. Ingen kjørende instans må stoppes for å bygge denne i Release.

## Implementert og verifiserbart lokalt

- Innkommende Bearer-JWT: RS256, eksplisitt issuer, nøyaktig én audience, signatur, `kid`, `JWT`-type, `exp`, `nbf`, `iat` og tre sekunders klokketoleranse.
- `sub` og `act_sub` må være elleve ASCII-sifre. Hvert søk autoriseres mot `sub` før DHG kalles. Aktør og representert innbygger holdes atskilt. `scp` er kommaseparert og må inneholde `digitalthelsekortgravide`.
- Bare `segselv` er tillatt som standard. `AllowedRepresentationTypes` kan eksplisitt erstatte standarden med dokumenterte verdier; dette er ikke bekreftelse på DHGs støtte for fullmakt eller foreldrerepresentasjon.
- Nøkler hentes fra én konfigurert HTTPS JWKS-adresse i NHN Test. Tokenets egne URL-er brukes aldri. Bare offentlige RSA-nøkler på minst 2048 bit aksepteres, med unike `kid`. HTTP-redirect og cookies er deaktivert. Nøkkeldokumentet begrenses til 64 KiB.
- IdentityModels konfigurasjonsforvalter henter nøkler ved første behov, oppdaterer normalt hvert 15. minutt, og ber om oppdatering ved ukjent `kid`, begrenset til én gang per minutt. Første kall etter rotasjon kan få 401 og må gjentas. Historiske «last known good»-konfigurasjoner er deaktivert. Gjeldende nøkkelsett kan fortsatt brukes under en midlertidig JWKS-feil; dette er bibliotekets cacheoppførsel, ikke en garanti om umiddelbar nøkkeltilbakekalling.
- Samme validerte eksterne innbyggertoken brukes som Bearer til DHG. `HelsenorgeSts:Audience` konfigurerer både innkommende og utgående validering. Ingen HelseID-tokenutveksling eller helsepersonellidentitet erstatter innbyggeren. Tokenets audience og utløp kontrolleres på nytt før hvert kall, også ved gjentakelse.
- Bearer-kall sender ikke DPoP, NIN-header, kilde-/helsepersonell- eller arbeidsstedsheadere. Pasientkonteksten ligger i tokenet. `nhn-event-id` er en generert korrelasjons-ID. Token videresendes bare til GET `status/` og GET `record/{uuid}` under konfigurert DHG-baseadresse; redirects følges ikke. Skråstreken i `Dhg:StatusPath` følger HN-Gravid-eksemplet. Eksisterende HelseID-vert beholder `status` som standard.
- Den eksisterende DHG-kjeden krever samtykke, aktivt helsekort og samsvarende journal-ID/status. Ingen kliniske data eller token lagres i en varig cache. HTTP-klientlogging for innbyggerkall er deaktivert, og denne verten aktiverer ikke automatisk HTTP-sporing med journal-ID i URL.

## Grunnlag fra HN-Gravid og Helsenorge

Brukerens `HN-Gravid.zip`, undersøkt 2026-11-27, inneholder følgende referanseimplementasjon:

- `Source/Logic/Helpers/DhgApiHelper.cs`, `ExchangeTokenAsync`: Helsenorge bruker Breeze `ITokenExchangeManager.FromCitizenWsSyncInternalToCitizenWsSyncExternalAsync` med `digitalthelsekortgravide`, sitt interne innbyggertoken og en tom audience-argumentliste. Kallet returnerer et eksternt tilgangstoken. Den tomme listen fastslår ikke hvilken audience STS setter i tokenet.
- `Source/Gateway/DigitaltHelsekortForGravide/DhgBaseHttpClient.cs`, `GetBaseRequest`: sender det eksterne tokenet med `WithAuthBearer` og en `nhn-event-id`.
- `StatusHttpClient.cs` og `HentSvangerskapsjournalHttpClient.cs` i samme mappe bruker denne kjeden for status og journal. `Source/InternalApi/Config/InternalApi.Config.json` angir `api/maternity-record/v1/status/` og `api/maternity-record/v1/record/`.
- `Source/InternalApi/Config/InternalAPI.Config.test1.json` bruker `https://hn.maternity-record.hit.test.nhn.no/`. Ifølge [NHNs miljøoversikt](https://utviklerportal.nhn.no/informasjonstjenester/digitalt-helsekort-for-gravide/digitalt-helsekort-for-gravide-api/hit-maternity-record-api/docs/environmentsmd) er dette Helsenett-adressen til samme Test-miljø som Internet-adressen uten `hn.`.

Dette er kildegrunnlaget for å bruke status-/journalkjeden uten det tidligere `CitizenStatusAccessConfirmed`-flagget. ZIP-en inneholder ikke Breeze-implementasjonen, de effektive STS-innstillingene eller en konkret audience; Helm-oppsettet bruker felles Configuration API. Ingen mock-, cache- eller andre datakildeimplementasjoner fra ZIP-en er tatt inn i fasaden.

Den offentlige [Helsenorge-profilen](https://helsenorge.atlassian.net/wiki/spaces/HELSENORGE/pages/726302764) angir issuer `sikkerhet.helsenorge.no` og JWKS-adresser for Test-02. Disse brukes som standard. [DHGs autorisasjonsdokumentasjon](https://utviklerportal.nhn.no/informasjonstjenester/digitalt-helsekort-for-gravide/digitalt-helsekort-for-gravide-api/hit-maternity-record-api/docs/authorizationmd) angir Bearer og `digitalthelsekortgravide`.

Flyten er: Helsenorge henter et eksternt innbyggertoken → CitizenApi validerer token og søkepasient → DHG mottar det samme tokenet uendret. Helsenorges interne tokenutveksling skjer før kallet til fasaden. Fasaden mottar ikke interne Helsenorge-token eller ID-token og implementerer ikke Breeze-tokenutveksling.

Før en reell test må den registrerte audience-verdien settes og tokenet komme fra STS-miljøet som den konfigurerte JWKS-adressen tilhører. Bare `segselv` er aktivert; eventuell fullmakt og ytterligere krav til sikkerhetsnivå må avklares separat. Ingen reell STS/DHG ende-til-ende-verifikasjon er utført. Innlogging, utstedelse og fornyelse av token ligger hos Helsenorge/konsumenten; fasaden har ikke innloggingsside, callback, tokenutsteder eller refresh-token-lager.

## Oppstart ved siden av eksisterende API

Bruk en egen terminal og konfigurasjon for dette prosjektet. UserSecretsId er `PopulationDataFacade.CitizenApi-12bcf220-1443-49e3-9045-fce3c9fc9a7f`; innstillingene til eksisterende API skal ikke kopieres. Tilfør hemmeligheten `PatientContext:PatientIdHmacKey` fra et godkjent hemmelighetslager som Base64-kodede tilfeldige data på minst 32 byte. Stabil nøkkel gir stabile pseudonyme FHIR-ID-er.

```powershell
# Sett den faktiske registrerte verdien; ikke utled den fra token eller URL.
$env:HelsenorgeSts__Audience = '<avtalt audience>'
dotnet run --project src/PopulationDataFacade.CitizenApi -c Release --launch-profile citizen
```

Standardprofilen bruker Internet-adressene for DHG Test og Helsenorge Test-02 JWKS. På en maskin med Helsenett-tilgang kan `--launch-profile citizen-helsenett` brukes; den bytter begge nettverksadressene og beholder port 5384. Profilene er alternative oppsett for innbyggerverten.

| Innstilling | Standard / betydning |
|---|---|
| `HelsenorgeSts:Issuer` | `sikkerhet.helsenorge.no` fra den offentlige eksterne tokenprofilen |
| `HelsenorgeSts:Audience` | Påkrevd registrert audience, felles for fasaden og DHG; ingen gjettet standard |
| `HelsenorgeSts:JwksUri` | `https://eksternapi.hn2.test.nhn.no/sts/oidcprov/v3/jwk` |
| `HelsenorgeSts:Dhg:ForwardIncomingToken` | `true`; kan settes til `false` for innkommende validering uten DHG-kall |
| `Dhg:BaseUrl` | `https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/` |
| `Dhg:StatusPath` | `status/` |

Helsenett-profilen bruker `https://hn.maternity-record.hit.test.nhn.no/api/maternity-record/v1/` og `https://eksternapi-helsenett.hn2.test.nhn.no/sts/oidcprov/v3/jwk`. Andre DHG-baseadresser avvises av CitizenApi. JWKS-adressen kan overstyres med en eksplisitt NHN Test-adresse hvis et annet STS-testmiljø er avtalt.

Mangler audience eller HMAC-nøkkel, avvises oppstart. `HelsenorgeSts:Dhg:Audience` trengs ikke lenger; hvis en gammel konfigurasjon fortsatt setter verdien, må den være identisk med `HelsenorgeSts:Audience`. `CitizenStatusAccessConfirmed` er fjernet. Når videresending er aktivert, kan alle fire POST-søk hente reelle DHG Test-data for pasienten tokenet autoriserer. Ikke legg token i URL, kommandohistorikk eller dokumentasjon. Lokal Swagger på `/swagger` tilbyr Bearer-inntasting uten varig lagring.

`/health/live` gir 200. `/health/ready` gir 200 med `status=configured` når videresending er aktivert; det utfører ingen STS-/DHG-kall og bekrefter derfor ikke integrasjon eller tilgjengelighet. Med `ForwardIncomingToken=false` gir både klarhetsendepunktet og autoriserte pasientsøk 503, uten utgående DHG-kall.

For tester med egne signeringsnøkler i Development kan `JwksUri` utelates og `PublicJwks` settes til et rent offentlig JWKS-dokument. Bare én nøkkelkilde er tillatt. Staging krever fjern-JWKS og eksponerer ikke Swagger. Verken Production-vert eller DHG Production støttes av denne første innbyggerintegrasjonen.

## Bygg, tester og separat publisering

```powershell
dotnet build -c Release -m:1 -nr:false
dotnet test -c Release --no-build -m:1 -nr:false
dotnet publish src/PopulationDataFacade.CitizenApi -c Release --no-build --no-restore -m:1 -nr:false -o artifacts/citizen-publish
```

Integrasjonstestene bruker ekte JWT-validering og den virkelige DHG HTTP-/mappingkjeden med syntetiske HTTP-svar kun i testprosjektet. Alle eksterne HTTP-kall fanges opp av testhandleren. Testene bruker vertens standard issuer, JWKS, videresending og stier, og setter bare én audience for begge ledd. De dekker Internet-/Helsenett-adresser, tilgangsgrenser, consent/aktiv journal, DHG-feil, nøkkelrotasjon, ukjent signatur, feil konfigurasjon og samtidig kjøring med den gamle lokale STS-verten. De eksisterende HelseID-, gateway- og anonyme API-testene kjøres i samme regresjonssuite.

Publiseringsmappen inneholder innbyggervertens konfigurasjon, ikke eksisterende API-konfigurasjon. En senere Staging-instans må ha egne ressurser, eget tjenestenavn, hemmelighetslager og TLS reverse proxy på samme maskin/nettverksnavnerom. Verten binder bare loopback, ignorerer forwarded headers og avviser andre direkte forbindelser. Konfigurer `AllowedHosts` for avtalt ingressnavn og la proxyen bevare det. Eksisterende Go-gateway er laget for HelseID DPoP og skal ikke plasseres foran denne Bearer-verten. Azure-deployskriptet for eksisterende API er ikke et deployskript for CitizenApi.
