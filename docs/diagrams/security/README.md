# Security architecture — meeting diagrams

The two diagrams show the Azure Test entry points for the same FHIR searches.

| Diagram | Meeting image | Vector image | Editable Mermaid |
| --- | --- | --- | --- |
| Anonymous façade with HelseID towards DHG | [PNG](current-security.png) | [SVG](current-security.svg) | [Mermaid](current-security.mmd) |
| Citizen façade with Helsenorge STS towards DHG | [PNG](proposed-citizen-sts.png) | [SVG](proposed-citizen-sts.svg) | [Mermaid](proposed-citizen-sts.mmd) |

PNG files are 3840 × 2160 (16:9), suitable for inserting directly into a presentation. SVG files retain vector text and shapes. Mermaid files contain the editable architecture drawing; titles and explanatory panels are added in the exported images.

## Anonymous healthcare professional test

This depicts the documented **published Azure Test configuration**, not the repository's ordinary authenticated mode or a production security design. Anonymous means the consumer is not authenticated; it does not mean returned data is anonymized.

The gateway removes incoming Authorization and DPoP headers. The private façade obtains outgoing credentials from the HelseID TEST token utility. Status requests use machine-to-machine credentials; record requests use a configured synthetic practitioner identity. The consumer's identity is not delegated to DHG. DHG remains the only runtime data source.

## Citizen token test

Helsenorge obtains an **external citizen access token** from Innbygger STS before calling the façade. The token is forwarded unchanged through the dedicated TLS ingress and CitizenApi to DHG. Both APIs validate the token and authorize access in citizen context; the scope is `digitalthelsekortgravide`, and the initial citizen implementation permits `segselv` only. The searched patient must match `sub`.

The shared audience is `nhn:maternity-record`. Azure terminates TLS and a dedicated proxy in passthrough mode relays the Bearer header to CitizenApi on loopback. The browser submits the test citizen's identifier in the POST form. DHG receives the citizen identity in the token.

Swagger and metadata are public. A successful Patient search with a valid external test token verifies the path through DHG status and record. For JWKS, consent and representation checks, see the [security architecture](../../security-architecture.md).

## Evidence

- [Current Azure test configuration](../../azure-test-deployment.md) and [architecture](../../architecture.md).
- [Citizen Swagger and integration](../../helsenorge-sts-citizen.md).
- [HelseID TEST authorization provider](../../../src/PopulationDataFacade.Infrastructure/HelseId/HelseIdTestTokenAuthorizationProvider.cs).
- [Citizen host](../../../src/PopulationDataFacade.CitizenApi/CitizenProgram.cs), [citizen authorization](../../../src/PopulationDataFacade.Api/Security/StsCitizenAuthorization.cs) and [same-token forwarding](../../../src/PopulationDataFacade.Infrastructure/Dhg/StsDhgAuthorizationProvider.cs).
- [DHG authorization specification](https://utviklerportal.nhn.no/informasjonstjenester/digitalt-helsekort-for-gravide/digitalt-helsekort-for-gravide-api/hit-maternity-record-api/docs/authorizationmd): Helsenorge Bearer token, citizen claims and required scope.
- [Helsenorge external citizen token profile](https://helsenorge.atlassian.net/wiki/spaces/HELSENORGE/pages/726302764): token issuer, signature verification, citizen/patient context and agreed audience validation.
