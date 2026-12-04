# AUTH-01 shared review

[Requirements](requirements.md) · [Decision](pr-summary.md) · [Archive and local activation](../../verification/verification-architecture-review/migration-review.md)

## Architecture and security

- **ASP.NET Core HTTP stack** Deliver parsed header list. Transport normalization precedes app security.
- **API key scheme and authorization group policy** Use an immutable digest snapshot for one model request. Authentication is independent of PostgreSQL; denial precedes binding and emits uniform challenge.
- **Products endpoint** Binding/validation and then read or save. A denied request performs neither.
- **PostgreSQL** Persist authorized creates; observe rows and sequence separately. Exclude startup migration, health checks and observer queries from request effects.
- **Deployment and operators** Provision digests through managed settings; overlap and restart/revocation span host snapshots.

## Formal and behavioral evidence

The bounded model exercises admission, protected effects and response completion with fairness. Review credential shape, challenge, PostgreSQL effects, rotation and the absence of sensitive values. Authentication and its tests now live under Shared/Authentication. The updated verification commands read the moved fixture without changing its bytes or build-output name. The Products route group retains authorization before binding for all three HTTP slices.

[Model and bounds](models/auth-01/manifest.json) · [Deterministic design](test-design/test-plan.json) · [Existing AUTH verification commands](../../../verification/auth-01/README.md)

## Acceptance boundaries

Local authentication evidence is historical. AUTH owns live provisioning and the release process owns hosted trace retention. Both stay pending.

## Mutation verification

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical results | Acceptance |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| Historical paired source mutation of registration, handler and OpenAPI configuration | 95% | 97.14% | 34 | 1 | 0 | 0 | Wrong challenge status and nonempty challenge both detected in separate controls | Historical local score passed. Full acceptance pending. |
| Current path-only move of authentication implementation | Inapplicable | — | — | — | — | — | Application authorization regression and shared route-group verification | See [combined review](../PROD-04-reliable-product-update-event-publication/pr-review.md#mutation-verification). |

| Archived file, line and ID | Original → mutated behavior | Assessment and significance | Disposition |
| --- | --- | --- | --- |
| `ApiKeyAuthentication.cs:33`, 25 | Initialize security schemes only if absent → replace the dictionary unconditionally | Potential equivalence for this host. The archived full-document comparison confirmed equal output with the single configured transformer. A future cooperating transformer could lose its entries. | Retain, low. Reassess if OpenAPI composition changes. |
| `ApiKeyAuthentication.cs:46`, 28 | Initialize operation security only if absent → replace it unconditionally | Potential equivalence for the registered Products transformer. The archived comparison confirmed equal output. Additional operation security contributors would change the impact. | Retain, low. Reassess if a second contributor is added. |
| `ApiKeyAuthenticationHandler.cs:26`, 40 | Explicitly clear plaintext buffer after hashing → leave it uncleared | Genuine source-control weakness if introduced. The HTTP oracle cannot observe memory clearance. The source review confirmed the control remains present. | Retain, medium. Keep the explicit zeroing source review and avoid memory-internals tests solely to alter the score. |
