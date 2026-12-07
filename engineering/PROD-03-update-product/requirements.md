# PROD-03 — Update Product

Readiness recorded at migration: ready.

The statements and acceptance criteria below are the authoritative feature requirements.

## PROD-03-ISOLATION

If credentials fail AUTH-01-ACCESS on a matched PUT, then Products API shall prevent all protected update effects.

**EARS pattern** unwanted-behavior

**Risk** critical. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** credentials fail AUTH-01-ACCESS on a matched PUT
- **Observable outcomes** Return the inherited challenge before binding and leave handler access, reads, rows and sequence unchanged
- **Prohibited outcomes** A denied PUT reaches protected behavior
- **EARS unwantedCondition** credentials fail AUTH-01-ACCESS on a matched PUT
- **EARS response** prevent all protected update effects

### Acceptance criteria

- **PROD-03-ISOLATION-AC1** Given credentials fail AUTH-01-ACCESS on a matched PUT. When Products API caller exercises the applicable operation. Then Return the inherited challenge before binding and leave handler access, reads, rows and sequence unchanged. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-ISOLATION-PI1** (safety) Denied requests cannot enter update admission or change durable state

## PROD-03-VALIDATION

If an authenticated update has invalid product data, then Products API shall reject it.

**EARS pattern** unwanted-behavior

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** an authenticated update has invalid product data
- **Observable outcomes** Return HTTP 400 for malformed JSON, missing fields, null, blank, or NUL-containing name, raw name longer than 200 characters, or price outside the inclusive decimal range starting at zero. Preserve the stored snapshot
- **Prohibited outcomes** Invalid data becomes durable
- **EARS unwantedCondition** an authenticated update has invalid product data
- **EARS response** reject it

### Acceptance criteria

- **PROD-03-VALIDATION-AC1** Given an authenticated update has invalid product data. When Products API caller exercises the applicable operation. Then Return HTTP 400 for malformed JSON, missing fields, null, blank, or NUL-containing name, raw name longer than 200 characters, or price outside the inclusive decimal range starting at zero. Preserve the stored snapshot. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-VALIDATION-PI1** (safety) Rejected input cannot become durable

## PROD-03-NOTFOUND

If a validated authenticated PUT targets a missing product, then Products API shall return HTTP 404.

**EARS pattern** unwanted-behavior

**Risk** medium. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** a validated authenticated PUT targets a missing product
- **Observable outcomes** Return HTTP 404 and preserve row count and sequence
- **Prohibited outcomes** Recreate a missing product
- **EARS unwantedCondition** a validated authenticated PUT targets a missing product
- **EARS response** return HTTP 404

### Acceptance criteria

- **PROD-03-NOTFOUND-AC1** Given a validated authenticated PUT targets a missing product. When Products API caller exercises the applicable operation. Then Return HTTP 404 and preserve row count and sequence. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** not-selected. Use direct acceptance and regression evidence for this contract.


## PROD-03-VERSION

When GET returns an existing product, Products API shall expose the current version via a strong ETag.

**EARS pattern** event-driven

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** GET returns an existing product
- **Observable outcomes** Return representation and version from the same snapshot for migrated and new rows. Each successful PUT changes the tag and rejected PUTs preserve it
- **Prohibited outcomes** Expose a valid validator for inconsistent data
- **EARS trigger** GET returns an existing product
- **EARS response** expose the current version via a strong ETag

### Acceptance criteria

- **PROD-03-VERSION-AC1** Given GET returns an existing product. When Products API caller exercises the applicable operation. Then Return representation and version from the same snapshot for migrated and new rows. Each successful PUT changes the tag and rejected PUTs preserve it. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-VERSION-PI1** (safety) At most one successful commit consumes a product version

## PROD-03-PRECONDITION

If a validated update of an existing product omits a usable version precondition, then Products API shall reject it without mutation.

**EARS pattern** unwanted-behavior

**Risk** high. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** a validated update of an existing product omits a usable version precondition
- **Observable outcomes** Return 428 for absent If-Match and 400 for malformed conditions or wildcard. Accept a valid list only when a case-sensitive strong tag matches
- **Prohibited outcomes** Accept an update without a version precondition
- **EARS unwantedCondition** a validated update of an existing product omits a usable version precondition
- **EARS response** reject it without mutation

### Acceptance criteria

- **PROD-03-PRECONDITION-AC1** Given a validated update of an existing product omits a usable version precondition. When Products API caller exercises the applicable operation. Then Return 428 for absent If-Match and 400 for malformed conditions or wildcard. Accept a valid list only when a case-sensitive strong tag matches. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-PRECONDITION-PI1** (safety) A commit requires an eligible version precondition

## PROD-03-CONFLICT

If an update precondition fails against the current product at the mutation boundary, then Products API shall return HTTP 412.

**EARS pattern** unwanted-behavior

**Risk** critical. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** an update precondition fails against the current product at the mutation boundary
- **Observable outcomes** Return 412 for weak-only, stale or foreign tags. When two requests begin with the same tag, one succeeds and the other returns 412. Persist the winner snapshot
- **Prohibited outcomes** Overwrite a committed change using an obsolete version
- **EARS unwantedCondition** an update precondition fails against the current product at the mutation boundary
- **EARS response** return HTTP 412

### Acceptance criteria

- **PROD-03-CONFLICT-AC1** Given an update precondition fails against the current product at the mutation boundary. When Products API caller exercises the applicable operation. Then Return 412 for weak-only, stale or foreign tags. When two requests begin with the same tag, one succeeds and the other returns 412. Persist the winner snapshot. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-CONFLICT-PI1** (safety) No update commits from a stale or unrelated product version

## PROD-03-COMMIT

When a valid authenticated update of an existing product matches the current version at commit, Products API shall atomically replace its name and price and acquire a new version while retaining its identity.

**EARS pattern** event-driven

**Risk** critical. Failure affects the applicable operation contract and integrity guarantees.

- **System** Products API
- **Actors** Products API caller
- **Preconditions** a valid authenticated update of an existing product matches the current version at commit
- **Observable outcomes** Return 204 after commit. Persist trimmed name and exact price and advance the version even for identical payloads. Preserve identity, other rows, row count and sequence. A failed write leaves values and version unchanged
- **Prohibited outcomes** A partial update or identity change becomes durable
- **EARS trigger** a valid authenticated update of an existing product matches the current version at commit
- **EARS response** atomically replace its name and price and acquire a new version while retaining its identity

### Acceptance criteria

- **PROD-03-COMMIT-AC1** Given a valid authenticated update of an existing product matches the current version at commit. When Products API caller exercises the applicable operation. Then Return 204 after commit. Persist trimmed name and exact price and advance the version even for identical payloads. Preserve identity, other rows, row count and sequence. A failed write leaves values and version unchanged. Evidence: Observable HTTP response, durable state, or existing verification evidence as applicable.

**Formal applicability** candidate. Check reachable intermediate states at the operation boundary.

- **PROD-03-COMMIT-PI1** (safety) Durable changes preserve identity and replace mutable fields and version together

## Original source references

- Update Product workflow intent supplied by requester

## Dependencies

- [PROD-02](../PROD-02-get-product/requirements.md)

## Inherited obligations

- [AUTH-01-ACCESS](../AUTH-01-api-key-authentication/requirements.md#auth-01-access) · consumer. Verify credential admission at the application boundary.
- [AUTH-01-CHALLENGE](../AUTH-01-api-key-authentication/requirements.md#auth-01-challenge) · consumer. Verify the protected operation's uniform authentication challenge.
- [AUTH-01-ISOLATION](../AUTH-01-api-key-authentication/requirements.md#auth-01-isolation) · consumer. Verify that denied requests leave protected storage and its sequence intact.
- [AUTH-01-CREATE](../AUTH-01-api-key-authentication/requirements.md#auth-01-create) · consumer. Retain authenticated create regression coverage.
- [AUTH-01-LOOKUP](../AUTH-01-api-key-authentication/requirements.md#auth-01-lookup) · consumer. Retain protected lookup and response coverage.
- [AUTH-01-PUBLIC](../AUTH-01-api-key-authentication/requirements.md#auth-01-public) · consumer. Retain public route regression coverage.
- [AUTH-01-ROTATION](../AUTH-01-api-key-authentication/requirements.md#auth-01-rotation) · consumer. Retain application credential rotation coverage.
- [AUTH-01-PROVISION](../AUTH-01-api-key-authentication/requirements.md#auth-01-provision) · owner. AUTH verifies live credential provisioning and its operational probe.
- [AUTH-01-TRACE](../AUTH-01-api-key-authentication/requirements.md#auth-01-trace) · system. Release verifies hosted trace retention. The local AUTH trace fixture remains an executable check.
