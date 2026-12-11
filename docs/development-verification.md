# Lokal verifikasjon og CI

[Verify-workflowen](../.github/workflows/verify.yml) er fasiten for sjekkene som kjøres ved push til `main` og pull requests. Kjør kommandoene fra repositoryroten og stopp ved feil. Eksemplene bruker PowerShell; Go-kommandoene kjøres i `auth-gateway`.

Du trenger kompatibel .NET SDK fra [global.json](../global.json), Go (CI bruker 1.27.4), Node.js med innebygd testkjører, PowerShell og Docker. Go race-testen trenger CGO og en støttet C-kompilator. Pakke-, verktøy- og sårbarhetskontroller trenger nettverkstilgang. Testene bruker syntetiske testdobler og eksempler; de verifiserer ikke live DHG-tilgang.

## Restore, bygg og tester

```powershell
dotnet restore PopulationDataFacade.slnx --locked-mode
dotnet build PopulationDataFacade.slnx --configuration Release --no-restore
dotnet test PopulationDataFacade.slnx --configuration Release --no-build --no-restore
node --test tests/swagger-dpop.test.mjs
```

Bruk samme konfigurasjon i build og test. En kjørende lokal API-prosess kan låse Debug-DLL-er på Windows og gi `MSB3021`/`MSB3027`. Bygg og test i Release for å beholde en kjørende Debug-instans, eller stopp den aktuelle prosessen før bygging i samme konfigurasjon. Ikke bruk `--no-build` som erstatning for et mislykket eller utdatert bygg.

## Avhengigheter og lisenser

```powershell
./scripts/check-nuget-vulnerabilities.ps1
./scripts/check-nuget-deprecations.ps1
./scripts/check-licenses.ps1
./scripts/check-go-licenses.ps1
```

## FHIR R4-validering

```powershell
dotnet tool restore
./scripts/validate-fhir-r4.ps1
```

Dette validerer de syntetiske eksemplene i `validation/examples` mot den pinnede FHIR R4-basen. Det kontrollerer ikke tilgjengelighet i DHG, produksjonskonfigurasjon eller samsvar med en nasjonal profil utover den valgte basen.

## Gateway

```powershell
Push-Location auth-gateway
try {
    go mod verify
    go test -race ./...
    go vet ./...
    go run golang.org/x/vuln/cmd/govulncheck@v1.6.0 ./...
} finally {
    Pop-Location
}
```

## Containerbygg og arbeidskopi

```powershell
docker build --tag fhir-gravid-api:verify .
docker build --target citizen --tag fhir-gravid-citizen-api:verify .
docker build --file auth-gateway/Dockerfile --tag fhir-gravid-auth-gateway:verify .
git diff --check
git status --short
```

Disse kommandoene publiserer ikke bilder eller endrer Azure. Kontroller hvilke filer som inkluderes i en commit; hemmeligheter, lokale logger og kliniske svar skal holdes utenfor kildekontroll. Rapporter hvilke sjekker som faktisk ble kjørt og hvilke som eventuelt var blokkert.

Live DHG-verifikasjon er et separat steg med godkjent syntetisk testpasient. Følg [Azure-publisering](azure-test-deployment.md#publisering) og [DHG-feilsøking](operations.md#feilsøking-når-metadata-virker-men-pasientsøk-feiler).
