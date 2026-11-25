# AUTH-01 — API-key authentication for Products

**Status:** Approved on November 25, 2026.

## Approval

> I approve AUTH-01 and the decision table as proposed. Proceed with Stage 2, including the TLA+ model, generated fixture, PostgreSQL integration tests, CI verification, and draft PR description.

[Codex conversation with the original approval](codex://threads/01a21229-ce85-7a71-9a11-d34c7174084c)

## Routes and access policy

| Method and route | Proposed policy | Existing behavior to preserve |
| --- | --- | --- |
| `POST /api/products` | Require a valid API key. | Return `201 Created`, the product, and its `Location` after inserting one product. Invalid input returns `400 Bad Request`. |
| `GET /api/products/{id:int}` | Require a valid API key. | Return `200 OK` with the stored product or `404 Not Found` for a missing product. This endpoint only reads product data. |
| `GET /health` | Intentionally anonymous in every environment. | Check PostgreSQL readiness and return `200` or `503`. App Service and release readiness depend on this route. |
| `GET /version` | Intentionally anonymous in every environment. | Report only `commitSha`, independent of PostgreSQL. Release verification depends on this route. |
| `GET /openapi/{documentName}.json` | Intentionally anonymous in Development, where `GET /openapi/v1.json` serves the document. | Keep the development-only mapping. Document the API-key requirement on the two Products operations. |

## Credential and challenge

- Send one `X-API-Key` header over HTTPS in deployed environments. The header name is case-insensitive. The value is case-sensitive and consists of exactly 64 lowercase hexadecimal characters (`0-9a-f`), representing 32 cryptographically random bytes. That rule applies to the value delivered to the app after ordinary HTTP header parsing.
- A single well-formed value is valid only if the SHA-256 digest of its exact ASCII text matches an allowlisted digest. Use fixed-time digest comparison. An empty or whitespace-only value, a value in the wrong format, multiple header values, and a single comma-joined value are all denied. Duplicate and comma-joined values are denied even when they contain a configured key.
- Each denial on a matched Products route returns `401 Unauthorized` with `WWW-Authenticate: ApiKey`, an empty body, and no `Content-Type`. The response and application telemetry omit the credential and the reason it failed. The ASP.NET Core authentication and authorization pipeline challenges before endpoint binding or execution. Denied GETs do not query Products, and denied POSTs leave application data untouched, including existing rows and the product ID sequence. [ASP.NET Core Minimal API authentication and authorization](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/security?view=aspnetcore-10.0)

## Provisioning and rotation

- Operators generate random keys outside the application and deliver the plaintext through a secret store to authorized HTTPS callers. The application receives only SHA-256 digests, represented as lowercase hex in the `Authentication:ApiKey:KeyHashes` configuration array. Local development can supply the array through environment settings. Tests inject digests for ephemeral, test-only keys through the existing factory configuration. An empty allowlist denies all Products requests and preserves public route access.
- In Azure, supply the digest list through the existing stack-managed App Service configuration. Carry it through preview and approved deployment so later stack reconciliations preserve the configured allowlist. The release telemetry verifier currently probes `GET /api/products/-1` without credentials and expects `200` or `404`. The approved release job will use a dedicated caller key from a GitHub environment secret for that probe, with its digest in the App Service allowlist. Pull-request CI uses only ephemeral test keys. Plaintext keys stay out of source, deployment parameters and outputs, logs, and artifacts. [Azure App Service application settings](https://learn.microsoft.com/en-us/azure/app-service/web-sites-configure)
- All configured keys grant the same access to both Products operations. Keys have no automatic expiry. Rotation can overlap old and new digests. Revocation takes effect after the old digest is removed from configuration and the app restarts with the updated allowlist.

## Decision table

The valid POST scenario sends a valid product body. The valid GET scenario targets a seeded product. Authorized requests with invalid product input or a missing product keep the behavior listed above. A denied POST sends a valid product body so it would write if authorization were bypassed. A denied GET targets a seeded product so it would return data if authorization were bypassed.

Every `401` in the table has the challenge header and empty body specified above. The stable scenario ID is `AUTH-01/<endpoint>/<credential-case>`, using `create-product` and `get-product` as the endpoint IDs.

| Credential case ID | Request header as seen by the app | `POST /api/products` (`create-product`) | `GET /api/products/{id:int}` (`get-product`) |
| --- | --- | --- | --- |
| `valid` | One configured key | `201`. Reaches the handler and inserts one product. | `200`. Reaches the handler and returns the seeded product. |
| `missing` | Header absent | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `unrecognized` | One well-formed key absent from the allowlist | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `empty` | One empty value | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `whitespace` | One whitespace-only value | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `malformed` | One nonempty value outside the token format | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `duplicate` | Two separate header values, one configured and one unrecognized | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |
| `comma-joined` | One value joining a configured key and an unrecognized key with a comma | `401`. No handler execution or data change. | `401`. No handler execution or product data returned. |

## Verification after approval

1. Model the 16 endpoint and credential combinations in TLA+. TLC checks that every non-valid credential is denied without handler access or a protected write effect, that valid credentials reach the handler, and that a protected write effect occurs only for an authorized create with the table's valid input. The model represents the authorization decision and abstract effect. The integration tests verify the HTTP contract and PostgreSQL effects.
2. Export deterministic scenario IDs and expected outcomes from the model. Check the generated fixture against the checked-in copy in CI. The exporter must validate that the scenario set contains exactly one outcome for each approved endpoint and credential pair. Document the export command. Expected results originate in the model.
3. Reuse `ProductEndpointTest`, `WebApplicationFactory<Program>`, and the existing PostgreSQL 17 Testcontainers setup. Send each fixture scenario through the actual authentication pipeline. Verify the response and existing success behavior and compare persisted product rows and product ID sequence state before and after each denied POST. Keep the existing validation, lookup, persistence, and public-route coverage.
4. Extend Main CI's application verification to run TLC, check fixture regeneration, and verify that the .NET report contains an executed passing result for every expected scenario ID. The PR check summary uses the tested checkout SHA and actual TLC and .NET results, including invariant names and each scenario outcome. Retain the available TLC log and .NET report on failure and surface missing evidence in the check.
5. Prepare a draft PR description linking the approved spec and approval, model and TLC config, exporter and fixture, C# integration tests, and verification check. Record any check that could not run. Return any proposed change to the approved rule or expected outcomes for review.
