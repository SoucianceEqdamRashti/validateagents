# PROD-02 shared review

[Requirements](requirements.md) · [Decision](pr-summary.md)

The implemented endpoint inherits AUTH-01. Review inherited authentication and durable effects alongside the relevant product tests. The inherited regression and mutation checks are described in the owning combined review.

## Implementation

The Get slice owns the read projection, cache directive, ETag response header and OpenAPI metadata. Add shares the response shape and the existing named route. Update shares the strong ETag calculation, while If-Match parsing stays inside Update.

## Mutation verification

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical results | Acceptance |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| Shared ETag candidate in the [combined scope](../PROD-04-reliable-product-update-event-publication/pr-review.md#mutation-verification) | 95% combined | 100% subset | 1 | 0 | 0 | 0 | Required CAS detected at combined scope | Combined gate passed at 96.45%. |
