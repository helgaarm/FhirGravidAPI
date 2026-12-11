# Pasient-ID og lokal POST-testing

Fasaden skiller FHIR-pasient-ID fra fødselsnummer. Fødselsnummer returneres ikke som `Patient.id` eller `Patient.identifier`.

<table>
  <thead>
    <tr><th width="50%" scope="col">Verdi</th><th width="50%" scope="col">Bruk</th></tr>
  </thead>
  <tbody>
    <tr><td>Alias, for eksempel <code>synthetic_1</code></td><td>Lokalt navn på en konfigurert syntetisk testpasient</td></tr>
    <tr><td><code>LogicalId</code>, for eksempel <code>patient-test-1</code></td><td>FHIR <code>Patient.<wbr>id</code> i lokal testmodus</td></tr>
    <tr><td>Fødselsnummer</td><td>Angis i POST-kroppen. HelseID-fasaden setter DHGs pasientheader. CitizenApi sjekker samsvar med <code>sub</code> og videresender innbyggertokenet.</td></tr>
    <tr><td>Pseudonym pasient-ID</td><td>FHIR <code>Patient.<wbr>id</code> fra HMAC ved POST <code>_search</code> utenfor lokal aliasmodus, inkludert anonym Azure Test</td></tr>
    <tr><td>Foster-ID</td><td>Pseudonym FHIR-ID fra morens logiske ID, aktiv DHG-post og positiv <code>fosterId</code></td></tr>
  </tbody>
</table>

## Identifikatorformat og ID-er

`identifier` og `patient.identifier` må inneholde nøyaktig elleve ASCII-sifre (`[0-9]{11}`), uten mellomrom eller skilletegn. Verdien må forekomme nøyaktig én gang i skjemaet. Det finnes ikke noe felt for identifikatorsystem, og `system|value` godtas ikke for pasientidentifikatoren. Syntaksen `system|code` gjelder bare kodefiltrene for observasjoner.

Fasaden validerer formatet, men kontrollerer ikke kontrollsifre eller om verdien er PNR, D-nummer eller en annen identifikatortype. At en verdi består av elleve sifre, dokumenterer ikke at DHG støtter den. Bruk godkjente syntetiske DHG Test-pasienter i testmiljøet. Støtte for andre identifikatorsystemer må avklares mot DHG og implementeres eksplisitt.

Utenfor lokal aliasmodus beregnes `Patient.id` som `patient-` etterfulgt av en kodet HMAC-SHA-256 av identifikatorverdien med `PatientContext:PatientIdHmacKey`. Identifikatorsystem inngår ikke i beregningen. Samme verdi og samme nøkkel gir samme ID; ny nøkkel eller en annen verdi gir en annen ID. Nøkkelen må bevares ved omstart og publisering for å beholde ID-ene. Lokal `DevelopmentTestMode` bruker i stedet aliasets konfigurerte `LogicalId`.

`Patient.id` er selve ressurs-ID-en. `Patient/<id>` er en FHIR-referanse. `Patient.identifier` er et separat felt for identifikatorer og fylles ikke med NIN i denne fasaden. En pseudonym ressurs-ID gjør ikke svaret anonymt: morens Patient kan inneholde navn og adresse fra DHG.

Ved eventuell fremtidig støtte for flere identifikatorsystemer må både system og verdi skilles fra hverandre. Dette er en fremtidig kontraktsendring og finnes ikke i dagens API.

## Lokal test med alias

Konfigurer en godkjent syntetisk DHG Test-pasient utenfor kildekoden:

```powershell
$project = "src/PopulationDataFacade.Api"
dotnet user-secrets set "PatientContext:TestAliases:synthetic_1:LogicalId" "patient-test-1" --project $project
dotnet user-secrets set "PatientContext:TestAliases:synthetic_1:NationalIdentityNumber" "<syntetisk-testfødselsnummer>" --project $project
```

`LogicalId` må følge FHIR-formatet `[A-Za-z0-9.-]{1,64}`, være unikt ved sammenligning som skiller mellom store og små bokstaver, og være forskjellig fra alle konfigurerte fødselsnumre.

Kjør API-et med `DevelopmentTestMode:Enabled=true` og bruk fødselsnummeret fra et konfigurert alias i POST-skjemaet. Aliasnavnet sendes ikke til API-et.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DevelopmentTestMode__Enabled = 'true'
dotnet run --project src/PopulationDataFacade.Api
```

`GET /fhir/metadata` returnerer CapabilityStatement. Kliniske GET-ruter og `POST /test/patient-context/{alias}` er fjernet. `X-Patient-Context` brukes ikke lenger. Innstillingene `HeaderName` og `Lifetime` har ingen funksjon. Konfigurasjonsnavnet `PatientContext` beholdes for HMAC-nøkkel og lokale testaliaser.

For mor og foster i samme svar brukes POST Observation-søk med gjentatte `_include`-felt. Se [lokal test og referanseoppløsning](post-search-includes.md).

## POST-søk og tilgangsmoduser

Disse operasjonene mottar fødselsnummer i en `application/x-www-form-urlencoded`-kropp og bruker ikke `X-Patient-Context`:

```text
POST /fhir/Patient/_search
  identifier=<fødselsnummer>

POST /fhir/Observation/_search
  patient.identifier=<fødselsnummer>
  code=<system|kode>
  category=<kategori>
  date=<prefiks><yyyy-MM-dd>

POST /fhir/Encounter/_search
  patient.identifier=<fødselsnummer>

POST /fhir/CareTeam/_search
  patient.identifier=<fødselsnummer>
```

I autentisert drift kreves HelseID-token, DPoP-bevis og tilgangsomfanget fra `HelseId:FacadeScope`, som standard `nhn:population-data-facade/read`. `population.read` er API-ets interne policynavn. Utenfor lokal `DevelopmentTestMode` må `PatientContext:PatientIdHmacKey` være en Base64-kodet hemmelighet på minst 32 byte. Fasaden bruker nøkkelen til en pseudonym `Patient.id`; fødselsnummeret returneres ikke.

I autentisert modus må DPoP-beviset være nytt for hvert kall. `htm` er HTTP-metoden, og `htu` er den eksterne URL-en uten spørringsstreng og fragment.

I lokal `DevelopmentTestMode` er POST-søkene anonyme, men fødselsnummeret må samsvare med ett konfigurert testalias. Returnerte ressurser bruker aliasets `LogicalId`.

Helsepersonelltesten i Azure bruker `AllowAnonymousHosting` i `Staging`: POST-søk krever ingen innkommende token, DPoP-bevis eller pasientkontekst. Identifikatoren trenger ikke et lokalt alias. Azure håndterer utgående DHG-autorisasjon med en konfigurert syntetisk testidentitet. Azure-oppsettet har ingen pasientaliaser. Nye lokale API-endringer er ikke publisert automatisk. Bruk POST-søk som beskrevet i [Azure-guiden](azure-test-deployment.md).


```powershell
$secureNin = Read-Host "Godkjent syntetisk DHG Test-identifikator" -AsSecureString
try { $approvedSyntheticNin = [Net.NetworkCredential]::new('', $secureNin).Password }
finally { $secureNin.Dispose() }
$observations = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/fhir/Observation/_search" `
  -ContentType "application/x-www-form-urlencoded" `
  -Body @{ "patient.identifier" = $approvedSyntheticNin }
$approvedSyntheticNin = $null
```

Fødselsnummer skal ikke legges i en GET-URL.

Eksemplet over er for anonym testmodus. I autentisert modus legges forespørselsspesifikke HelseID-/DPoP-headere til. Behold svar i variabler fremfor å skrive kliniske data til konsollen.

## Vanlige svar

<table>
  <thead>
    <tr><th width="50%" scope="col">Respons</th><th width="50%" scope="col">Betydning</th></tr>
  </thead>
  <tbody>
    <tr><td><code>400</code></td><td>Skjemaet, inkluderingene eller fødselsnummerformatet er ugyldig</td></tr>
    <tr><td><code>401</code></td><td>Ugyldig HelseID/DPoP, ugyldig innbyggertoken eller avvist utgående DHG-autorisasjon</td></tr>
    <tr><td><code>403</code></td><td>Tilgangsomfang, DHG-tilgang eller DHG-samtykke avvises</td></tr>
    <tr><td><code>404</code></td><td>Konfigurert testidentifikator, pasient, aktivt helsekort eller samsvarende pasient-ID finnes ikke</td></tr>
    <tr><td><code>429</code></td><td>DHG har begrenset forespørselsraten</td></tr>
    <tr><td><code>500</code></td><td>Konfigurasjonsfeil eller uventet intern feil</td></tr>
    <tr><td><code>503</code></td><td>HelseID eller DHG er utilgjengelig, eller DHG-kontrakten brytes</td></tr>
  </tbody>
</table>


Se [API-kontrakt og OpenAPI-begrensninger](api-contract.md) for gjeldende spesifikasjon og [drift](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler) for feilsøking av DHG-avhengighetene.

## Implementert avgrensning

FHIR-grensesnittet er begrenset til POST-søk og GET metadata. Ingen identitetskobling eller kliniske data mellomlagres for senere GET-kall. [STS i innbyggerkontekst](helsenorge-sts-citizen.md) har en separat vert og binder alltid søkepasienten til tokenets `sub`; aktøridentiteten beholdes separat.
