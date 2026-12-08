# PROD-03 — Verification

[Requirements](requirements.md) · [Hosted acceptance cases](acceptance.json)

## Formal models

- [Update Product specification](models/update-product/specification.md), [Quint model](models/update-product/generated/UpdateProduct.qnt), and [mutation plan](models/update-product/mutation-plan.json).
- [TLA+ temporal supplement](models/update-product/native-supplement/UpdateProductTemporal.tla) and [configuration](models/update-product/native-supplement/UpdateProductTemporal.cfg). The [deadlock](models/update-product/native-supplement/deadlock/UpdateProduct.cfg) and [retry](models/update-product/native-supplement/retry/UpdateProduct.cfg) configurations cover supplemental scenarios.
- [AUTH-01 verification](../AUTH-01-api-key-authentication/verification.md) owns the detailed authentication model.

## Invariants

- Admission requires authorization, valid input, an existing product, and a matching strong validator.
- At most one competing update consumes the same observed version. Rejected, stale, and aborted operations leave durable state unchanged.
- A successful update atomically replaces the mutable fields and consumes a version, including when the submitted values match the stored values.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [PROD-03-ISOLATION](requirements.md#prod-03-isolation), [PROD-03-VALIDATION](requirements.md#prod-03-validation), [PROD-03-NOTFOUND](requirements.md#prod-03-notfound) | Bounded admission and status properties, plus [HTTP and PostgreSQL integration cases](../../Products.Api.Tests/IntegrationTests/Update/ProductUpdateTests.cs) |
| [PROD-03-VERSION](requirements.md#prod-03-version), [PROD-03-PRECONDITION](requirements.md#prod-03-precondition) | Bounded stale protection, [parser unit test](../../Products.Api.Tests/UnitTests/Update/ProductPreconditionsTests.cs), and [generated ETag inputs](../../Products.Api.Tests/PropertyTests/Update/ProductUpdatePropertyTests.cs) |
| [PROD-03-CONFLICT](requirements.md#prod-03-conflict), [PROD-03-COMMIT](requirements.md#prod-03-commit) | Single-consumption and atomic-snapshot properties, real overlapping writes with PostgreSQL locks, and rollback and migration scenarios |

## Verification commands

From the repository root, use the installed Quint CLI and a Linux Docker engine for the .NET cases.

```powershell
quint typecheck engineering/PROD-03-update-product/models/update-product/generated/UpdateProduct.qnt
quint verify engineering/PROD-03-update-product/models/update-product/generated/UpdateProduct.qnt --backend=tlc --invariant=Safety
dotnet test Products.slnx --filter 'FullyQualifiedName~ProductUpdateTests|FullyQualifiedName~ProductUpdatePropertyTests|FullyQualifiedName~ProductPreconditionsTests'
```

Use the [combined mutation scope](../PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) for affected-code qualification. Hold the first write with a PostgreSQL lock, observe both writers at the write boundary, then release the lock and check the winning durable state.

## Known limitations

The model abstracts the HTTP parser, database engine, migrations, and response-loss behavior. Those boundaries use application tests or hosted release checks. Bounded progress provides no wall-clock guarantee.
