# Draft PR description — Require API keys for Products

Implement [AUTH-01](AUTH-01.md) as [approved on November 25, 2026](AUTH-01.md#approval). Both Products operations now require a valid `X-API-Key`. Missing, unknown, malformed, and repeated credentials receive the same empty `401` challenge. Health, version, and development OpenAPI remain public. The Azure stack carries only key digests, and the existing gated release uses a dedicated secret for the authenticated telemetry probe. [Provisioning and rotation](../../infra/README.md)

## Verification

- [TLA+ model](../../verification/auth-01/Auth01.tla) and [TLC config](../../verification/auth-01/Auth01.cfg). TLC checked 32 reachable states for the 16 approved endpoint and credential pairs. It checked `NonValidCredentialsAreDenied`, `ValidCredentialsReachEndpoint`, `ProtectedWriteMatchesAuthorizedCreate`, and `EventuallyDecided`. These properties cover the modeled access decision, abstract write effect, and eventual decision.
- [Scenario exporter](../../verification/auth-01/Export-Scenarios.ps1), [export command](../../verification/auth-01/README.md), and [generated fixture](../../Products.Api.Tests/Fixtures/AUTH-01.json). The exporter takes outcomes from TLC's state dump and checks the approved scenario inventory.
- [C# PostgreSQL integration tests](../../Products.Api.Tests/ProductAuthenticationTests.cs). All 16 scenarios passed through the real ASP.NET Core pipeline and PostgreSQL 17 fixture. The tests observed the expected HTTP responses, successful product creation and lookup, and unchanged product rows and ID sequence for denied writes. The full suite passed 24 tests.
- [Main CI application check](../../.github/workflows/ci.yml). The check runs TLC and compares the generated fixture, runs the integration suite, checks the executed scenario inventory from TRX, and reports per-scenario results and the tested commit. It retains TLC and TRX evidence on failure when available.

The GitHub-hosted check and live Azure what-if and deployment have yet to run for this change. Local Bicep build, lint, snapshot validation, documentation freshness, and 24 mocked infrastructure tests passed.
