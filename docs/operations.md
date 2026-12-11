# Drift og feilhåndtering

## API-konfigurasjon

<table>
  <thead>
    <tr><th width="50%" scope="col">Område</th><th width="50%" scope="col">Nøkler</th></tr>
  </thead>
  <tbody>
    <tr><td><code>Dhg</code></td><td><code>Environment</code>, <code>BaseUrl</code>, <code>SourceSystem</code>, tidsgrenser og antall nye forsøk</td></tr>
    <tr><td><code>HelseId</code></td><td><code>Authority</code>, målgrupper, tilgangsomfang, klient-ID og private JWK-er</td></tr>
    <tr><td><code>HelseIdTestToken</code></td><td>Autentiseringsnøkkel og syntetisk HPR-, rolle- og organisasjonskontekst for DHG Test</td></tr>
    <tr><td><code>AuthGateway</code></td><td><code>SharedSecret</code>, minst 32 byte og lik <code>AUTH_GATEWAY_SHARED_SECRET</code></td></tr>
    <tr><td><code>PatientContext</code></td><td><code>PatientIdHmacKey</code> og lokale testaliaser</td></tr>
    <tr><td><code>DevelopmentTestMode</code></td><td>Lokal anonym testmodus og fast testsubjekt</td></tr>
    <tr><td><code>Swagger</code></td><td><code>EnabledInProduction</code> og <code>PublicTestDocumentation</code>; begge er <code>false</code> som standard</td></tr>
    <tr><td><code>ReverseProxy</code></td><td><code>ForwardedHeadersEnabled</code></td></tr>
    <tr><td>OpenTelemetry</td><td>Standardvariabler med prefikset <code>OTEL_</code></td></tr>
  </tbody>
</table>

Oppstart avvises ved manglende sikkerhetskonfigurasjon, ukjent `Dhg:Environment` eller blanding av test- og produksjonsendepunkter. Gyldige DHG-miljøer er `Test` og `Production`.

Utenfor `DevelopmentTestMode` kreves en Base64-kodet `PatientContext:PatientIdHmacKey` på minst 32 byte. `DevelopmentTestMode:Enabled=true` krever `Development`, DHG Test, en loopback-lytter og en kjent loopback-motpart. `HelseIdTestToken:Enabled=true` krever i tillegg en `.test.nhn.no`-URL, autentiseringsnøkkel, klient-ID og en fullstendig syntetisk testidentitet.

`HelseIdTestToken:AllowAuthenticatedHosting=true` tillater TEST-tokenverktøyet i `Staging` mot DHG Test med `DevelopmentTestMode:Enabled=false`. FHIR krever fortsatt gatewayvalidert HelseID. Swagger/OpenAPI krever også autentisering med mindre `Swagger:PublicTestDocumentation=true` er eksplisitt aktivert sammen med gatewayens testdokumentasjonsflagg. Oppstart avvises i produksjon eller ved blanding med anonym utviklingsmodus. Se [Azure-testpublisering og Swagger](azure-test-deployment.md).

## Auth-gateway

Den publiserte Azure-testinstansen bruker `HelseIdTestToken:AllowAnonymousHosting=true`,
`AllowAuthenticatedHosting=false` og gatewaymodus `anonymous-test`. Swagger og FHIR
kan brukes uten konsumentlegitimasjon. API-et krever `Staging`, DHG Test og aktivert
TEST-tokenverktøy; modusen avvises i produksjon og ved blanding med lokal utviklingsmodus.
Gatewayen krever HelseID Test og ekstern HTTPS. Utgående DHG-kall beholder HelseID/DPoP.

Gatewayen konfigureres med miljøvariabler:

<table>
  <thead>
    <tr><th width="50%" scope="col">Variabel</th><th width="50%" scope="col">Implementert betydning</th></tr>
  </thead>
  <tbody>
    <tr><td><code>AUTH_GATEWAY_LISTEN_ADDR</code></td><td>HTTP-lytter; standard <code>:8080</code></td></tr>
    <tr><td><code>AUTH_GATEWAY_UPSTREAM_URL</code></td><td>HTTP-loopback uten sti, spørring eller legitimasjon; standard <code>http:/<wbr>/<wbr>127.<wbr>0.<wbr>0.<wbr>1:8081</code></td></tr>
    <tr><td><code>AUTH_GATEWAY_MODE</code></td><td><code>authenticate</code> validerer HelseID og DPoP. <code>anonymous-test</code> tillater anonyme testkall og krever HelseID Test/HTTPS. <code>passthrough</code> videresender uten autentisering og har ingen miljøsperre</td></tr>
    <tr><td><code>AUTH_GATEWAY_PUBLIC_TEST_SWAGGER</code></td><td>Standard <code>false</code>. Åpner lesing av Swagger/OpenAPI-filer i autentisert testmodus; krever HelseID Test</td></tr>
    <tr><td><code>AUTH_GATEWAY_EXTERNAL_SCHEME</code></td><td>Må være <code>https</code> i autentisert modus; aktiverer ikke TLS</td></tr>
    <tr><td><code>AUTH_GATEWAY_EXTERNAL_HOST</code></td><td>Offentlig vertsnavn; gatewayens kontroll mot innkommende <code>Host</code> utføres i autentisert modus</td></tr>
    <tr><td><code>AUTH_GATEWAY_SHARED_SECRET</code></td><td>Intern hemmelighet på minst 32 byte</td></tr>
    <tr><td><code>AUTH_GATEWAY_REPLAY_STORE</code></td><td><code>memory</code> i det dokumenterte enkeltprosessoppsettet</td></tr>
    <tr><td><code>AUTH_GATEWAY_SINGLE_REPLICA</code></td><td><code>true</code> i det dokumenterte enkeltprosessoppsettet</td></tr>
    <tr><td><code>HELSEID_AUTHORITY</code></td><td>HelseID-URL med HTTPS uten sti, spørring eller legitimasjon</td></tr>
    <tr><td><code>HELSEID_AUDIENCE</code> / <code>HELSEID_SCOPE</code></td><td>Fasadens målgruppe og påkrevde lesetilgang</td></tr>
  </tbody>
</table>

Gatewayen terminerer ikke TLS. Den konfigurerte oppstrømsadressen må være loopback. Klientstyrte proxyheadere og den interne gatewayheaderen fjernes før videresending.

Anonym Azure Test bruker i tillegg API-ets konfigurerte `AllowedHosts` og loopback-binding. Innkommende JWT-/DPoP-validering og API-ets kontroll av gatewayhemmeligheten gjelder autentisert modus. `HelseId:FacadeScope` og gatewayens `HELSEID_SCOPE` må samsvare der; standard scope er `nhn:population-data-facade/read`. `population.read` er API-ets interne policynavn.

Bare `GET`, `HEAD` og `POST` godtas. Forespørselskroppen er begrenset til 1 MiB. Lese- og skrivetidsgrensene er henholdsvis 15 og 60 sekunder.

## Endepunkttilgang

<table>
  <thead>
    <tr><th width="25%" scope="col">Tilgangsvei</th><th width="25%" scope="col">Metadata</th><th width="25%" scope="col">FHIR-data</th><th width="25%" scope="col">Swagger/OpenAPI</th></tr>
  </thead>
  <tbody>
    <tr><td>Gateway i <code>authenticate</code>-modus</td><td>HelseID og DPoP</td><td>HelseID og DPoP</td><td>HelseID og DPoP</td></tr>
    <tr><td>Separat autentisert testmodus med offentlig dokumentasjon</td><td>HelseID og DPoP</td><td>HelseID og DPoP</td><td>Anonym lesing; Try it out bruker kortlivet testtoken og DPoP</td></tr>
    <tr><td>Publisert Azure Test med <code>AllowAnonymousHosting</code></td><td>Anonym</td><td>Anonym; syntetiske DHG Test-pasienter</td><td>Anonym, inkludert Try it out</td></tr>
    <tr><td>Azure Test med CitizenApi</td><td>Anonym</td><td>Eksternt Helsenorge Bearer-token for søkepasienten</td><td>Offentlig Swagger med Authorize når dokumentasjon er aktivert i Staging</td></tr>
    <tr><td>Direkte API i lokal <code>DevelopmentTestMode</code></td><td>Anonym</td><td>Anonym</td><td>Anonym</td></tr>
    <tr><td>Direkte API i ordinær autentisert drift</td><td>Anonym</td><td>Krever gatewayvalidert HelseID-token</td><td>Anonymt utenfor produksjon; deaktivert som standard i produksjon</td></tr>
  </tbody>
</table>

Gatewayens `/health/live` og `/health/ready` er anonyme. `/health/live` kontrollerer bare gatewayprosessen. `/health/ready` videresender API-ets readiness-sjekk. API-ets readiness-sjekk kontrollerer prosessen, men ikke HelseID eller DHG.

## Telemetri

Egne spor omfatter HelseID-tokenutveksling, HelseID TEST-tokenkall og DHG-kall. DHG-spor bruker den normaliserte verdien `dhg.operation=status|record`. Målingene er `dhg.request.duration` og `dhg.request.errors`.

Token, DPoP-bevis, autentiseringsnøkkel og DHG-svar legges ikke i egendefinerte spor. Generisk HTTP-sporing mot DHG er filtrert bort for å unngå dynamisk post-ID i URL-attributter.

## Feiloversettelse

<table>
  <thead>
    <tr><th width="33.33%" scope="col">Hendelse</th><th width="33.33%" scope="col">HTTP</th><th width="33.33%" scope="col">FHIR <code>issue.<wbr>code</code></th></tr>
  </thead>
  <tbody>
    <tr><td>Ugyldig skjema, pasientidentifikator eller inkludering</td><td>400</td><td><code>invalid</code></td></tr>
    <tr><td>Ugyldig POST-skjema eller fødselsnummerformat</td><td>400</td><td><code>invalid</code></td></tr>
    <tr><td>Manglende eller ugyldig token</td><td>401</td><td><code>security</code></td></tr>
    <tr><td>Manglende samtykke eller forbudt tilgang</td><td>403</td><td><code>forbidden</code></td></tr>
    <tr><td>Ukjent pasient eller manglende aktivt helsekort</td><td>404</td><td><code>not-found</code></td></tr>
    <tr><td>DHG-begrensning</td><td>429</td><td><code>throttled</code></td></tr>
    <tr><td>Metode utenfor <code>GET</code>, <code>HEAD</code> og <code>POST</code></td><td>405</td><td><code>not-supported</code></td></tr>
    <tr><td>Forespørselskropp over 1 MiB</td><td>413</td><td><code>too-costly</code></td></tr>
    <tr><td>Gatewayen får ikke kontakt med API-et</td><td>502</td><td><code>exception</code></td></tr>
    <tr><td>Konfigurasjonsfeil</td><td>500</td><td><code>exception</code></td></tr>
    <tr><td>HelseID/DHG er utilgjengelig, tidsavbrudd eller ugyldig DHG-kontrakt</td><td>503</td><td><code>transient</code></td></tr>
  </tbody>
</table>

Rå feildetaljer fra HelseID og DHG returneres ikke. En uventet 500-feil inneholder en korrelasjons-ID.

Den genererte responsmetadataen er ufullstendig i begge OpenAPI-dokumentene. «Undocumented» i Swagger betyr derfor ikke at feilen er ukjent for implementasjonen. Se [API-kontrakt og feil](api-contract.md).

## Feilsøking når metadata virker, men pasientsøk feiler

På STS-verten krever første Patient-søk et gyldig eksternt testtoken. Ved `401` kontrollerer du utsteder, utløp, audience og tilgang til Test-02 JWKS. Ved `403` kontrollerer du `scp`, `act_type`, søkepasientens samsvar med `sub` og DHG-samtykke. Også DHG kan returnere `401` eller `403`. Klarhetsproben på innbyggerverten kontrollerer at videresending er konfigurert. [Testflyt med innbyggertoken](helsenorge-sts-citizen.md#test-med-innbyggertoken-i-swagger)

`/fhir/metadata` lager en CapabilityStatement uten DHG-kall. `/health/live` og `/health/ready` tester prosessene og forbindelsen fra gatewayen til API-et. Swagger, metadata og readiness kan derfor virke samtidig som utgående HelseID- eller DHG-kall feiler.

1. Registrer UTC-tid, HTTP-status, operasjon og responsens `X-Correlation-ID`. Finn samme korrelasjons-ID i API-loggen; kontrollerte feil logges med feilklasse. Del ikke NIN, token, pasientkontekst, nøkler, rå svar eller skjermbilder med kliniske data.
2. Kontroller aktiv og klar Azure-revisjon, image-tagger og tilgangsmodus. Sammenlign DHG-miljø/base-URL, HelseID-/TTT-endepunkt, audience, scope, tidsgrenser og referanser til hemmeligheter med oppsettet som virker. Ved sammenligning av hemmelige verdier rapporteres bare om de er like, aldri selve verdiene.
3. Kontroller DNS, TCP/HTTPS og sertifikatvalidering fra miljøet som feiler. For DHG Test kan `/api/maternity-record/ping` på den konfigurerte DHG-verten brukes uten pasientidentifikator. Behold TLS-validering og bruk korte tidsgrenser. Et ping-svar tester nettverk/tjeneste, ikke autorisasjon eller pasienttilgang. Ikke bytt til produksjon som feilsøkingstiltak.
4. Skill mellom feil ved HelseID TEST-tokenutstedelse, DHG-transport og DHG-avvisning. En nettverksfeil, et tidsavbrudd og et upstream HTTP-svar har ulike kontrollerte feilmeldinger. En `401` eller `403` kan komme fra DHG også når konsumentkallet er anonymt. `503` kan også skyldes kontraktbrudd; sjekk feilklasse og operasjon før årsaken konkluderes. TEST-tokenverktøyet kan ikke besvare en DHG DPoP-nonce-utfordring.
5. Gjør ett kontrollert POST-søk for en godkjent syntetisk DHG Test-pasient. Bruk om nødvendig samme testpasient lokalt og i Azure tett i tid. Behold responsen i minnet og noter bare status, ressursklasse og korrelasjons-ID. Et vellykket Patient-søk verifiserer både DHG-status, aktiv post og mapping. Et ugyldig identifikatorsøk med `400` tester bare inputvalidering.
6. Hvis forbindelsen avbrytes uten HTTP-svar eller feilen opptrer fra flere miljøer, samle sanert diagnostikk for DHG-/nettverksansvarlig. Nytt vellykket forsøk uten konfigurasjonsendring er forenlig med en midlertidig feil, men fastslår ikke den presise årsaken. Bekreft gjenopprettet datatilgang med et nytt kontrollert søk.

En utvikler med repositoryet kan teste anonym Azure-tilgang slik; hjelperen spør skjult etter den syntetiske identifikatoren:

```powershell
$metadata = ./scripts/Invoke-FhirTestApi.ps1 -Resource Metadata
$patientSearch = ./scripts/Invoke-FhirTestApi.ps1 -Resource Patient
$patientSearch.resourceType # Bundle ved vellykket søk; ikke skriv hele svaret
```

Oppgi ved publisering om bare Swagger/prosessjekker eller også DHG-datatilgang er verifisert.
