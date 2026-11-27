# Local STS citizen experiment — step 1

The next development stage is now the separate [CitizenApi host](helsenorge-sts-citizen.md), with its own configuration, port, JWKS refresh and conditionally enabled outgoing Bearer support. This original local experiment remains an ingress-only regression harness; its intentional 503 behavior is unchanged.

This experiment prepares incoming citizen authorization while the internal Helsenorge STS contract is unavailable. It does not implement STS token acquisition, delegation to DHG, or an Azure deployment.

`FacadeAuthentication:Mode` defaults to `HelseId`, preserving the existing authenticated and development modes. Explicitly selecting `HelsenorgeStsLocal` starts the experiment. It requires a Development host, DHG Test, loopback listeners, disabled forwarded headers, and disabled `DevelopmentTestMode` and all `HelseIdTestToken` hosting flags. The Go gateway is unchanged and is not part of this local mode. Staging and Production startup are rejected.

## Run the experiment tests

From the repository root:

```powershell
dotnet build -c Release -m:1 -nr:false
dotnet test tests/PopulationDataFacade.IntegrationTests -c Release --no-build --filter FullyQualifiedName~StsLocal
```

Release output avoids overwriting files held by an existing Debug API on port 5184. The tests generate fresh RSA keys and signed synthetic tokens in memory, use the real JWT authentication handler, and block outbound HTTP. Successful FHIR responses use test-only population fixtures registered by the integration test host. There are no runtime DHG mocks or fallback data.

Coverage includes signature, issuer, audience, lifetime, token type, required identity claims, scope parsing, representation, NIN mismatches on all four searches, optional mother/fetus/encounter includes, startup isolation, and rejection before source access. A separate test keeps the real DHG service registration and verifies that an authorized search returns 503 without making an outbound request.

Run the complete regression suite with:

```powershell
dotnet test -c Release --no-build -m:1 -nr:false
```

## Provisional token profile

This experiment follows the publicly documented [Helsenorge citizen API token](https://helsenorge.atlassian.net/wiki/spaces/HELSENORGE/pages/726302764). It is not confirmation of the internal STS profile. The [DHG authorization documentation](https://utviklerportal.nhn.no/no/informasjonstjenester/digitalt-helsekort-for-gravide/digitalt-helsekort-for-gravide-api/hit-maternity-record-api/docs/authorizationmd) separately documents Helsenorge bearer authentication.

- One `Authorization: Bearer` header; signed `JWT` using RS256 and an explicitly trusted `kid`.
- Explicit issuer and exactly one matching audience; required `exp`, `nbf`, and `iat`, with three seconds of local clock tolerance.
- Exactly one `sub` for the patient and one `act_sub` for the actor, each eleven ASCII digits. This validates format, not national-identifier check digits.
- Exactly one `act_type`; optional, consistent `act_type_detail`.
- A comma-separated `scp` containing the configured scope, defaulting to `digitalthelsekortgravide`.

Only `segselv` is allowed by default, requiring actor and patient to match. Representation must be explicitly enabled through `StsLocal:AllowedRepresentationTypes`; the local parser recognizes `fullmakt` and `foreldrerepresentasjon`. Enabling these for tests does not establish that DHG permits them. Actor and patient must differ for those cases, and conflicting or unknown detail values are denied. No representation is inferred from fetus relationships.

POST `identifier` / `patient.identifier` must match the validated patient `sub`. Mismatches return 403 before population data is requested. The core request context retains actor, representation type, and optional detail separately. Existing pseudonymization, POST routes, and optional `_include` behavior are shared with the existing API.

## Optional manual host

The `sts-local` launch profile uses `http://127.0.0.1:5284` and does not launch a browser. It does not change the existing `https` profile or user-secrets. Before starting, supply explicit local trust configuration in a dedicated terminal:

```powershell
$env:StsLocal__Issuer = 'urn:local:sts-experiment'
$env:StsLocal__Audience = 'urn:local:fhir-experiment'
$env:StsLocal__PublicJwks = Get-Content -Raw '<path-to-local-public-jwks.json>'
# Supply PatientContext:PatientIdHmacKey through secure configuration if it is not already configured.
dotnet run --project src/PopulationDataFacade.Api -c Release --no-build --launch-profile sts-local
```

`PublicJwks` accepts only public RSA signing keys of at least 2048 bits, with unique key identifiers. The matching private key belongs only to the local token generator; never give it to the API. Keys are pinned for the process lifetime and changes require restart. Discovery and automatic key refresh are deliberately deferred until the internal contract is known. Synthetic tokens are issued only by the tests; the runtime API has no token-minting endpoint.

Swagger at `/swagger` exposes bearer authorization for searches without persisting credentials. `GET /fhir/metadata` remains public. Manual results are:

| Request | Expected result |
|---|---|
| Missing, invalid, or expired token | 401 FHIR OperationOutcome, Bearer challenge |
| Valid token without the required scope or an allowed representation | 403 |
| Valid token but a different patient NIN in the form | 403 before any DHG access |
| Valid and authorized patient search | 503: outgoing DHG authorization is not configured |

The 503 is intentional: no incoming token is forwarded to DHG, exchanged at HelseID, or replaced by a synthetic healthcare-professional token. This makes partial authentication impossible to mistake for a completed citizen integration. The API must never log tokens, NIN, keys, or clinical payloads.

## Remaining integration decisions

Confirm the internal token profile, trusted issuer and key-distribution mechanism, registered FHIR audience and scope, allowed representation/grunnlag and security level, and the approved way to obtain a DHG-targeted citizen token. Confirm citizen support for `/status` followed by `/record/{id}` and consent behavior. Then implement the outgoing provider, key rotation, gateway integration and isolated STS deployment, and run end-to-end tests with approved synthetic citizens.
