# AUTH-01 shared review

[Requirements](requirements.md) · [Decision](pr-summary.md)

## Architecture and security

- **ASP.NET Core HTTP stack** Deliver parsed header list. Transport normalization precedes app security.
- **API key scheme and authorization group policy** Use an immutable digest snapshot for one model request. Authentication is independent of PostgreSQL; denial precedes binding and emits uniform challenge.
- **Products endpoint** Binding/validation and then read or save. A denied request performs neither.
- **PostgreSQL** Persist authorized creates; observe rows and sequence separately. Exclude startup migration, health checks and observer queries from request effects.
- **Deployment and operators** Provision digests through managed settings; overlap and restart/revocation span host snapshots.

## Formal and behavioral evidence

The bounded model exercises admission, protected effects and response completion with fairness. Review credential shape, challenge, PostgreSQL effects, rotation and the absence of sensitive values. The verification commands regenerate and compare the fixture consumed by the Shared/Authentication tests. The Products route group retains authorization before binding for all three HTTP slices.

[Model and bounds](models/auth-01/manifest.json) · [Deterministic design](test-design/test-plan.json) · [Existing AUTH verification commands](verification/README.md)

## Acceptance boundaries

Local authentication and the shared route-group regression passed. Live provisioning and hosted trace retention remain pending with AUTH and release, respectively.

## Mutation verification

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical results | Acceptance |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| Paired source mutation of registration, handler and OpenAPI configuration | 95% | 97.14% | 34 | 1 | 0 | 0 | Wrong challenge status and nonempty challenge both detected in separate controls | Local score passed. Full acceptance pending. |
| Route-group subset in the [combined scope](../PROD-04-reliable-product-update-event-publication/pr-review.md#mutation-verification) | 95% combined | 100% subset | 5 | 0 | 0 | 0 | Required CAS detected at combined scope | Combined gate passed at 96.45%. |

| Measured file, line and ID | Original → mutated behavior | Assessment and significance | Disposition |
| --- | --- | --- | --- |
| `ApiKeyAuthenticationHandler.cs:26`, 40 | Explicitly clear plaintext buffer after hashing → leave it uncleared | Genuine source-control weakness if introduced. The HTTP oracle cannot observe memory clearance. The source review confirmed the control remains present. | Retain, medium. Keep the explicit zeroing source review and avoid memory-internals tests solely to alter the score. |
