# AUTH-01 — API key authentication

Readiness recorded at migration: ready.

The statements and acceptance criteria below are the authoritative feature requirements.

## AUTH-01-ACCESS

When matched protected route with parsed header list and configured digest snapshot applies, Products API shall admit exactly the allowlisted credential format.

**EARS pattern** event-driven

**Risk** critical. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** matched protected route with parsed header list and configured digest snapshot applies
- **Observable outcomes** Exactly one exact 64-character lowercase ASCII hexadecimal value authenticates only when its digest is allowlisted. The header name is case-insensitive.
- **Prohibited outcomes** All other header lists, including empty allowlist, must grant no access.
- **Temporal expectations** Each matched request eventually completes its authentication decision in the bounded model.
- **Assumptions** Hash membership is symbolic in the model. · The contract applies to header values after ordinary HTTP parsing. · Live deployment is a separate evidence boundary.
- **EARS trigger** matched protected route with parsed header list and configured digest snapshot applies
- **EARS response** admit exactly the allowlisted credential format

### Acceptance criteria

- **AUTH-01-ACCESS-AC1** Given matched protected route with parsed header list and configured digest snapshot applies. When Products API caller exercises the applicable operation. Then Exactly one exact 64-character lowercase ASCII hexadecimal value authenticates only when its digest is allowlisted. The header name is case-insensitive.. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **AUTH-01-ACCESS-PI1** (safety) Admission matches the configured credential contract.

## AUTH-01-CHALLENGE

When matched protected route fails authentication applies, Products API shall issue the specified authentication challenge.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Denied caller
- **Preconditions** matched protected route fails authentication applies
- **Observable outcomes** 401, one bare ApiKey challenge, empty body and absent Content-Type
- **Prohibited outcomes** Credential or denial reason in response or telemetry
- **EARS trigger** matched protected route fails authentication applies
- **EARS response** issue the specified authentication challenge

### Acceptance criteria

- **AUTH-01-CHALLENGE-AC1** Given matched protected route fails authentication applies. When Denied caller exercises the applicable operation. Then 401, one bare ApiKey challenge, empty body and absent Content-Type. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **AUTH-01-CHALLENGE-PI1** (safety) Denial emits the specified challenge.

## AUTH-01-ISOLATION

When matched protected route fails authentication applies, Products API shall run authorization before protected binding and effects.

**EARS pattern** event-driven

**Risk** critical. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Denied caller
- **Preconditions** matched protected route fails authentication applies
- **Observable outcomes** Authorization precedes binding and execution
- **Prohibited outcomes** Handler access, Products read for GET, or any row or sequence change for POST
- **Failure semantics** Deny before protected binding or effects and issue the specified challenge.
- **EARS trigger** matched protected route fails authentication applies
- **EARS response** run authorization before protected binding and effects

### Acceptance criteria

- **AUTH-01-ISOLATION-AC1** Given matched protected route fails authentication applies. When Denied caller exercises the applicable operation. Then Authorization precedes binding and execution. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **AUTH-01-ISOLATION-PI1** (safety) Denied requests have no protected effects.

## AUTH-01-CREATE

When matched create route applies, Products API shall apply the create contract.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Authenticated caller
- **Preconditions** matched create route applies
- **Observable outcomes** Valid body yields 201, one new row, the product and Location. Invalid input yields 400.
- **Prohibited outcomes** Product write on invalid input
- **EARS trigger** matched create route applies
- **EARS response** apply the create contract

### Acceptance criteria

- **AUTH-01-CREATE-AC1** Given matched create route applies. When Authenticated caller exercises the applicable operation. Then Valid body yields 201, one new row, the product and Location. Invalid input yields 400.. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **AUTH-01-CREATE-PI1** (safety) Protected create effects match the approved contract.

## AUTH-01-LOOKUP

When matched lookup route applies, Products API shall apply the lookup contract.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Authenticated caller
- **Preconditions** matched lookup route applies
- **Observable outcomes** 200 with stored product or 404 for missing product
- **Prohibited outcomes** Any change to product data
- **EARS trigger** matched lookup route applies
- **EARS response** apply the lookup contract

### Acceptance criteria

- **AUTH-01-LOOKUP-AC1** Given matched lookup route applies. When Authenticated caller exercises the applicable operation. Then 200 with stored product or 404 for missing product. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **AUTH-01-LOOKUP-PI1** (safety) Protected lookup effects match the approved contract.

## AUTH-01-PUBLIC

When public route and applicable environment applies, Products API shall preserve anonymous access to the applicable public operations.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Anonymous caller
- **Preconditions** public route and applicable environment applies
- **Observable outcomes** Health reports readiness; version exposes only commitSha independent of the database; OpenAPI is Development-only and documents Products security. Empty allowlist preserves public access.
- **Prohibited outcomes** API key required for public operations
- **EARS trigger** public route and applicable environment applies
- **EARS response** preserve anonymous access to the applicable public operations

### Acceptance criteria

- **AUTH-01-PUBLIC-AC1** Given public route and applicable environment applies. When Anonymous caller exercises the applicable operation. Then Health reports readiness; version exposes only commitSha independent of the database; OpenAPI is Development-only and documents Products security. Empty allowlist preserves public access.. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** not-selected. Use direct acceptance and regression evidence for this contract.


## AUTH-01-PROVISION

When provisioning and release probe applies, Products API shall apply the credential provisioning contract.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Operator
- **Preconditions** provisioning and release probe applies
- **Observable outcomes** Managed settings contain digest array only, fixed-time digest comparison, HTTPS secret-store delivery, ephemeral CI keys and a dedicated release caller
- **Prohibited outcomes** Plaintext in configuration, repository, outputs, logs or artifacts
- **EARS trigger** provisioning and release probe applies
- **EARS response** apply the credential provisioning contract

### Acceptance criteria

- **AUTH-01-PROVISION-AC1** Given provisioning and release probe applies. When Operator exercises the applicable operation. Then Managed settings contain digest array only, fixed-time digest comparison, HTTPS secret-store delivery, ephemeral CI keys and a dedicated release caller. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** not-selected. Use direct acceptance and regression evidence for this contract.


## AUTH-01-ROTATION

When old and new digests overlap, then old digest is removed and application restarts applies, Products API shall apply the credential rotation contract.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Operator and key holder
- **Preconditions** old and new digests overlap, then old digest is removed and application restarts applies
- **Observable outcomes** Both keys have identical Products access during overlap and only the retained key works after restart
- **Prohibited outcomes** Automatic expiry or access with the removed digest after restart
- **Temporal expectations** A removed digest is revoked following restart.
- **EARS trigger** old and new digests overlap, then old digest is removed and application restarts applies
- **EARS response** apply the credential rotation contract

### Acceptance criteria

- **AUTH-01-ROTATION-AC1** Given old and new digests overlap, then old digest is removed and application restarts applies. When Operator and key holder exercises the applicable operation. Then Both keys have identical Products access during overlap and only the retained key works after restart. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** not-selected. Use direct acceptance and regression evidence for this contract.


## AUTH-01-TRACE

When verification of a checkout applies, Products API shall produce the required trace evidence.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** CI reviewer
- **Preconditions** verification of a checkout applies
- **Observable outcomes** 16 approved IDs and outcomes remain a model projection, fixture stays fresh, TRX has one passing result per ID, and CI reports checkout and retains evidence
- **Prohibited outcomes** Treat missing, skipped, duplicate or failed evidence as success
- **EARS trigger** verification of a checkout applies
- **EARS response** produce the required trace evidence

### Acceptance criteria

- **AUTH-01-TRACE-AC1** Given verification of a checkout applies. When CI reviewer exercises the applicable operation. Then 16 approved IDs and outcomes remain a model projection, fixture stays fresh, TRX has one passing result per ID, and CI reports checkout and retains evidence. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** not-selected. Use direct acceptance and regression evidence for this contract.


## Original source references

- docs/requirements/AUTH-01.md
- docs/requirements/AUTH-01-pr.md

## Acceptance ownership

- [AUTH-01-PROVISION](#auth-01-provision) · owner. AUTH owns live credential provisioning and its operational probe.
- [AUTH-01-TRACE](#auth-01-trace) · system. Release owns hosted checkout and trace evidence retention.
