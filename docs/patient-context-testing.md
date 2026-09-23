# Pasient-ID og beskyttet pasientkontekst

Fasaden skiller FHIR-pasient-ID fra fødselsnummer. Fødselsnummer returneres ikke som `Patient.id` eller `Patient.identifier`.

<table>
  <thead>
    <tr><th width="50%" scope="col">Verdi</th><th width="50%" scope="col">Bruk</th></tr>
  </thead>
  <tbody>
    <tr><td>Alias, for eksempel <code>synthetic_1</code></td><td>Lokalt navn på en konfigurert syntetisk testpasient</td></tr>
    <tr><td><code>LogicalId</code>, for eksempel <code>patient-test-1</code></td><td>FHIR <code>Patient.<wbr>id</code> i lokal testmodus</td></tr>
    <tr><td>Fødselsnummer</td><td>Sendes bare til DHG i påkrevd header eller mottas i POST <code>_search</code>-kroppen</td></tr>
    <tr><td><code>patientContext</code></td><td>Kortlivet, beskyttet binding mellom logisk ID, fødselsnummer, subjekt og utløp</td></tr>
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

I lokal `DevelopmentTestMode` utstedes pasientkonteksten slik:

```powershell
$facadeBase = "https://localhost:7184"
$selection = Invoke-RestMethod `
  -Method Post `
  -Uri "$facadeBase/test/patient-context/synthetic_1"

$headers = @{
  "X-Patient-Context" = $selection.patientContext
  Accept = "application/fhir+json"
}

$patient = Invoke-RestMethod `
  -Uri "$facadeBase/fhir/Patient/$($selection.patientId)" `
  -Headers $headers
```

Endepunktet returnerer:

```json
{
  "patientId": "patient-test-1",
  "patientContext": "<kortlivet-beskyttet-verdi>"
}
```

Standard levetid er ti minutter. Følgende GET-operasjoner krever samme `patientId` i ruten eller søket som i pasientkonteksten:

```text
GET /fhir/Patient/{id}
GET /fhir/Observation?patient={id}
GET /fhir/Encounter?patient={id}
GET /fhir/CareTeam?patient={id}
```

En foster-ID som er returnert i `Observation.focus`, leses med morens pasientkontekst. Bare fostre i det samme DHG-øyeblikksbildet godtas.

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

Den publiserte Azure-testinstansen bruker `AllowAnonymousHosting` i `Staging`: POST-søk krever ingen innkommende token, DPoP-bevis eller pasientkontekst. Identifikatoren trenger ikke et lokalt alias. Azure håndterer utgående DHG-autorisasjon med en konfigurert syntetisk testidentitet. Azure-oppsettet har ingen testaliaser og utsteder derfor ingen aliasbasert kontekst for GET-operasjonene. Bruk POST-søk som beskrevet i [Azure-guiden](azure-test-deployment.md).

GET-kontekst bindes til HelseID-subjektet i autentisert modus, til `DevelopmentTestMode:Subject` lokalt og til fast `hosted-dhg-test` i anonym hosting. De faste testsubjektene identifiserer ikke en bruker.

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
    <tr><td><code>400</code></td><td>Pasientkonteksten, skjemaet eller fødselsnummerformatet er ugyldig</td></tr>
    <tr><td><code>401</code></td><td>Innkommende HelseID/DPoP i autentisert modus, eller utgående DHG-autorisasjon, er ugyldig</td></tr>
    <tr><td><code>403</code></td><td>Tilgangsomfang, pasientkontekst, DHG-tilgang eller DHG-samtykke avvises</td></tr>
    <tr><td><code>404</code></td><td>Alias, pasient, aktivt helsekort eller samsvarende pasient-ID finnes ikke</td></tr>
    <tr><td><code>429</code></td><td>DHG har begrenset forespørselsraten</td></tr>
    <tr><td><code>500</code></td><td>Konfigurasjonsfeil eller uventet intern feil</td></tr>
    <tr><td><code>503</code></td><td>HelseID eller DHG er utilgjengelig, eller DHG-kontrakten brytes</td></tr>
  </tbody>
</table>

Pasientkonteksten skal behandles som sensitiv og ikke legges i kildekontroll, logger, saker eller chat.

Se [API-kontrakt og OpenAPI-begrensninger](api-contract.md) for gjeldende spesifikasjon og [drift](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler) for feilsøking av DHG-avhengighetene.

## Implementert avgrensning

Aliasendepunktet finnes ikke i produksjon. Repositoriet implementerer ingen produksjonsutsteder for `X-Patient-Context`, og de kontekstbaserte GET-operasjonene har derfor ingen komplett produksjonsflyt. Den HelseID-beskyttede POST `_search`-flyten er implementert separat.
