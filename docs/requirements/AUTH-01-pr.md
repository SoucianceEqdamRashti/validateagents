# PR verification summary

Implement [AUTH-01](AUTH-01.md) as [approved on November 25, 2026](AUTH-01.md#approval). Both Products operations now require a valid `X-API-Key`. Missing, unknown, malformed, and repeated credentials receive the same empty `401` challenge. Health, version, and development OpenAPI remain public. The Azure stack carries only key digests, and the existing gated release uses a dedicated secret for the authenticated telemetry probe. [Provisioning and rotation](../../infra/README.md)

## Verification

The approved 16-scenario fixture still regenerates byte for byte from TLC. The bounded model explored 22,000 distinct states and detected all 13 controlled model mutations. PostgreSQL-backed tests check the uniform denial response, middleware ordering, EF commands, persisted rows and identity sequences. [TLA+ model](../../engineering/features/AUTH-01-api-key-authentication/models/auth-01/Auth01.tla) · [Integration tests](../../Products.Api.Tests/Shared/Authentication/ProductAuthenticationTests.cs)

The verification branch records 2,332 xUnit and Pester case executions through the Stryker MTP rerun. It also records 45 TLC runs, 240,003 FsCheck trials, 73,667 deterministic matrix requests, and 109 direct mutation candidate builds. The matrix and FsCheck run inside xUnit. See the full breakdown and counting boundaries in the [README test summary](../../README.md#auth-01-test-summary) and [count audit](../../engineering/features/AUTH-01-api-key-authentication/pr-summary.md).

Stryker.NET 5.2.0 used the xUnit v3 Microsoft Testing Platform host. All 34 runnable mutants reported 36 terminal xUnit cases each, for 1,224 executions in the full campaign. The approved policy score was 96.875%. [Per-mutant results](../../engineering/features/AUTH-01-api-key-authentication/pr-summary.md) · [Verification and acceptance](../../engineering/features/AUTH-01-api-key-authentication/pr-summary.md)

Deployment awaits explicit approval. [Main CI](../../.github/workflows/ci.yml) · [Verification branch runs](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Acodex%2Fauth-01-verification-20261129)
