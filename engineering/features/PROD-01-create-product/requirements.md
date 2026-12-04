# PROD-01 — Create Product

The existing create contract is documented by the Products API and the AUTH-owned requirement below.

- [AUTH-01-CREATE](../AUTH-01-api-key-authentication/requirements.md#auth-01-create)
- [Products API contract](../../../README.md)

## PROD-01-CREATE-DIAGNOSTICS

When creation commits, Products API shall record the product identifier and a request trace identifier in the structured success record. With valid incoming W3C context the trace identifier matches the incoming trace. With absent or malformed context the server supplies a nonzero trace identifier. The record excludes request headers, credentials and product payloads.

**Formal applicability** not-selected. Verify the committed response and structured record at the application boundary.

## Dependencies

- [AUTH-01](../AUTH-01-api-key-authentication/requirements.md)
