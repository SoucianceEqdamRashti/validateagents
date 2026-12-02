# PROD-03 Update Product

## Executive summary

PROD-03 lets authenticated clients update an existing product without overwriting a competing write. A GET returns a strong ETag. A PUT supplies the current tag, replaces name and price, and advances the stored version atomically. Isolation, conflict handling and atomic commit are critical risks. Validation, versioning and preconditions are high risk. [Requirements](requirements.json)

The official result applies to base revision `d9dfe0c8bdcfd3eb86a82d1f21348743a5e1fdb1` and the frozen application and test files. Its policy SHA-256 is `12dcf373c854a345802fcb134394a2fd9d8c2d7b273688a50d891e8e6250fe11`. The active policy SHA-256 is now `4e0c3077c2198e0002d529de120bacee6870cf985ec86455a9f36a4ca689d7dd`. A fresh acceptance decision is pending compatible evidence. [Frozen snapshot](official/final-source-snapshot.json) · [Historical policy](../../reports/stryker-pr-review/coverage-policy-v2-pre-native-detection.approved.yaml) · [Current activation](../../reports/stryker-pr-review/native-detection-activation.json)

| Decision | Result |
| --- | --- |
| Feature-local acceptance | **Passed.** All 14 consumer requirements, 48 runtime cases, two 20,000-evaluation property runs, and the 95/100 mutation gate passed. All five critical mutation obligations were detected. |
| Dependency acceptance | **Pending.** AUTH owns live key provisioning, deployed configuration and an operational probe. |
| System release | **Pending.** Release owns hosted checkout reporting and trace retention. The AUTH dependency remains open. |
| Human PR approval | **Pending.** Review the conditional write, tag semantics, and the four unresolved mutation candidates plus one survivor. |

The feature registry still marks the implementation lifecycle as in progress. This review uses the explicit scoped closeout for verification and leaves operational release pending. [Feature manifest](feature.json) · [Official evaluation](official/evaluation.md) · [Independent closeout](official/mutation/compiler-reconciliation/result.json) · [Scoped requirements](official/scoped-requirements-acceptance.json)

## Verification dashboard

| Verification | Observed outcome | Recorded duration | Evidence |
| --- | --- | --- | --- |
| PostgreSQL runtime | 48/48 test rows | 115.618 s by TRX | [Runtime results](official/runtime/full.trx) |
| Critical four-way cases | 64/64 feasible cases | 79.177 s for design measurement and validation | [Design and timing](official/evaluation.md#observed-time-and-comparison) |
| ETag property | 20,000 successful evaluations, zero discards | 86.977 s recorded for the test | [Property timings](official/evaluation.json) |
| AUTH HTTP property | 20,000 successful evaluations, zero discards | 41.261 s recorded for the test | [Property timings](official/evaluation.json) |
| Formal verification | Six mapped invariants, deadlock and weak-fair progress passed | 216.077 s for aggregate and handover | [Formal evidence](official/formal/README.md) · [Timing](official/evaluation.md#observed-time-and-comparison) |
| PROD-03 formal mutation | 9/9 detected | 594.255 s for the corrected campaign | [Campaign](official/formal/campaign/mutation-report.json) · [Timing](official/evaluation.md#observed-time-and-comparison) |
| Native mutation | 84 primary and 11 additional recovery detections | 694.477 s primary, 169.585 s recovery process time | [Evaluation timings](official/evaluation.json) |
| Unified implementation mutation | **95/100 official**, 5/5 critical obligations | 28.717 s for the official aggregate | [Aggregate](official/mutation/campaign-acceptance.json) · [Timing](official/mutation/compiler-reconciliation/aggregate-validation.json) |
| Candidate 136 targeted native validation | Native `Timeout` admitted as one detection in a separate campaign. Native score **100%**. | 84.521 s native campaign, 5.794 s evidence validation. | [Native retry and admission](../../reports/stryker-pr-review/candidate-136-native-retry.json) |

## Requirements

Each row summarizes the requirement and its `-AC1` acceptance criterion. The linked authority supplies the exact statement, criterion, and risk. Runtime evidence covers the feature-local and inherited consumer rows. [Resolved requirement view](resolved/requirements.json) · [Runtime requirement evidence](official/runtime/implementation-evidence.json)

| Requirement | Reader-facing criterion | Owner and verification |
| --- | --- | --- |
| PROD-03-ISOLATION | A denied PUT returns the inherited challenge before binding and leaves handler access, reads, rows and sequence unchanged. | [PROD-03](requirements.json) · Passed |
| PROD-03-VALIDATION | Reject invalid JSON, missing fields, null, blank or NUL-containing names, names over 200 characters and out-of-range prices with 400. Preserve the stored snapshot. | [PROD-03](requirements.json) · Passed |
| PROD-03-NOTFOUND | Return 404 for a validated PUT to a missing product and preserve count and sequence. | [PROD-03](requirements.json) · Passed |
| PROD-03-VERSION | Return the representation and strong tag from one snapshot. Success changes the tag and rejected PUTs preserve it. | [PROD-03](requirements.json) · Passed |
| PROD-03-PRECONDITION | Return 428 for absent If-Match, 400 for malformed conditions or wildcards, and accept a valid list only with a case-sensitive strong match. | [PROD-03](requirements.json) · Passed |
| PROD-03-CONFLICT | Return 412 for weak-only, stale or foreign tags. For two requests at the same version, persist the winner and reject the other request. | [PROD-03](requirements.json) · Passed |
| PROD-03-COMMIT | After commit, return 204. Store the trimmed name and exact price and advance the version, preserving identity, other rows, count and sequence. Failed writes leave the row unchanged. | [PROD-03](requirements.json) · Passed |
| AUTH-01-ACCESS | Accept exactly one allowlisted, lowercase 64-character hexadecimal credential. Treat the header name case-insensitively. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-CHALLENGE | Return 401 with one bare ApiKey challenge, an empty body and no Content-Type. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-ISOLATION | Apply authorization before protected binding and execution. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-CREATE | Return 201, create one row and emit Location for a valid create. Invalid input returns 400. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-LOOKUP | Return 200 with the stored product, or 404 for a missing product. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-PUBLIC | Preserve anonymous health and version access. Expose Development-only OpenAPI with Products security metadata. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-ROTATION | Both keys work during overlap. After removal and restart, only the retained key works. | [AUTH consumer](../AUTH-01-api-key-authentication/requirements.json) · Passed |
| AUTH-01-PROVISION | Verify digest-only configuration, credential delivery, ephemeral CI keys and a dedicated release caller in the live environment. | [AUTH owner](../AUTH-01-api-key-authentication/requirements.json) · Pending |
| AUTH-01-TRACE | Verify the projection and one passing TRX row per approved ID. Report checkout and retain evidence in hosted CI. | [Release obligation](../AUTH-01-api-key-authentication/requirements.json) · Local 16/16, hosted pending |

## Architecture and implementation

```mermaid
flowchart LR
    PUT["PUT with If-Match"] --> Auth["API key authorization"]
    Auth --> Validate["Bind and validate body"]
    Validate --> Read["Read route row and version"]
    Read --> Match["Evaluate strong If-Match"]
    Match --> Write["UPDATE WHERE ID and version match"]
    Write --> Result["204 if updated, 412 on conflict"]
```

PostgreSQL rechecks the ID and version predicate after a competing writer releases the lock. The conditional update sets both fields and increments version together. GET returns body and ETag from one read. A lost response after commit can be resolved with GET, which also supplies the new tag after normalization. The database default initializes existing rows and supports older inserts. [Architecture](architecture.md) · [Concurrency evidence](official/design/obligation-execution-validation.json)

| Changed file | Review focus |
| --- | --- |
| [ProductEndpoints.cs](../../../Products.Api/Products/ProductEndpoints.cs) | Authorization precedes binding, route ID selects the row, lookup and precondition precedence, and conditional update result mapping. |
| [ProductContracts.cs](../../../Products.Api/Products/ProductContracts.cs) | PUT contract contains the mutable fields and preserves the unchanged response representation. |
| [ProductPreconditions.cs](../../../Products.Api/Products/ProductPreconditions.cs) | Strong/weak comparison, list grammar and strict consumption on continuing iterations. |
| [ProductsDbContext.cs](../../../Products.Api/Products/ProductsDbContext.cs) | Version mapping and persistence defaults. |
| [AddProductVersion migration](../../../Products.Api/Products/Migrations/20261201093601_AddProductVersion.cs) · [Designer](../../../Products.Api/Products/Migrations/20261201093601_AddProductVersion.Designer.cs) · [Model snapshot](../../../Products.Api/Products/Migrations/ProductsDbContextModelSnapshot.cs) | Existing rows emerge with version 1 and model metadata matches the migration. |
| [Products.Api.http](../../../Products.Api/Products.Api.http) | Request examples show the versioned update workflow. |

## Formal modelling

The model follows two requests through admission and a conditional commit against two rows. Only the commit transition changes durable state. The bounded domains include one missing ID, versions 1 to 3, symbolic credential and payload outcomes, and effective precondition classes. Continuing work is assumed weakly fair. [Literate specification](models/update-product/specification.md) · [Executable Quint](models/update-product/generated/UpdateProduct.qnt)

| Requirement | Checked property | Result |
| --- | --- | --- |
| PROD-03-ISOLATION | DeniedIsolation | Passed |
| PROD-03-VALIDATION | InvalidIsolation | Passed |
| PROD-03-PRECONDITION | EligibleAdmission | Passed |
| PROD-03-CONFLICT | StaleProtection | Passed |
| PROD-03-VERSION | SingleConsumption | Passed |
| PROD-03-COMMIT | AtomicSnapshot | Passed |
| Response precedence, pending work and terminal progress | StatusContract, NoPendingDeadlock and EventuallyTerminal under weak fairness | Passed |

The checker exhausted 11,796 generated and 5,099 distinct states for each of the six mapped invariants. All nine reviewed model mutations produced counterexamples. A CAS witness drove deterministic implementation replay. Model bounds exclude concrete header parsing, credential representation, migration and PostgreSQL locking behavior. Runtime tests and independent security review cover those boundaries. [Formal results and limitations](official/formal/README.md) · [Counterexample dispositions](official/formal/counterexamples.json) · [Replay](official/design/replay-execution-validation.json)

## Test design and execution

Counts describe the unit named in each row. Runtime subsets overlap the full TRX. A dash means the evidence supplies no separate count. [Test design](official/design/test-plan.json) · [Design metrics](official/design/design-coverage.json) · [Runtime evidence](official/runtime/implementation-evidence.json)

| Category | Unit | Executed / passed | Failed / skipped / not executed | Gate and evidence |
| --- | --- | --- | --- | --- |
| Full PostgreSQL suite | xUnit MTP result rows | 48 / 48 | 0 / 0 / 0 | All required tests passed. [TRX](official/runtime/full.trx) |
| Standalone unit tests | Test methods | — | — | Separate unit-test total unavailable. |
| Authorization and security | Executed obligations and review | — | — | Independent review passed. AUTH control detected. [Security](official/security-review.json) · [Control](official/controlled-auth/obligation-measurement.json) |
| ETag property | Successful evaluations | 20,000 / 20,000 | 0 failures, 0 discards | Budget 20,000. [Property execution](official/runtime/implementation-evidence.json) |
| AUTH HTTP property | Successful evaluations | 20,000 / 20,000 | 0 failures, 0 discards | Budget 20,000. [Property execution](official/runtime/implementation-evidence.json) |
| Four-way combinations | Matrix cases | 64 / 64 | 0 / 0 / 0 | All 64 feasible planned cases passed. [Execution coverage](official/design/obligation-execution-validation.json) |
| Concurrent writes | Deterministic PostgreSQL schedules | 2 / 2 | 0 / 0 / 0 | Same row 204/412 and different rows 204/204. [Execution summary](official/evaluation.json) |
| Model-based replay | CAS trace replay | 1 / 1 | 0 / 0 / 0 | Replay execution validation passed. [Replay](official/design/replay-execution-validation.json) |
| AUTH local trace fixture | Fixture result rows | 16 / 16 | 0 / 0 / 0 | Hosted retention remains pending. [Execution coverage](official/design/obligation-execution-validation.json) |
| PROD-03 formal mutation | Model mutations | 9 / 9 detected | 0 survivors | [Campaign](official/formal/campaign/mutation-report.json) |
| AUTH formal mutation | Model mutations | 13 / 13 detected | 0 survivors | [AUTH campaign](official/formal/local-auth-mutation/mutations.json) |
| Implementation mutation | Scoped implementation candidates | 95 detections of 100 counted | 1 survivor, 4 unresolved, 11 exclusions | Threshold 95%. [Ledger](official/mutation/unified-measurement.json) |

The new test file adds 12 xUnit fact methods. Existing create, GET, AUTH, isolation and public route regressions supplied shared evidence. Counts of newly authored versus reused tests by verification category are unavailable. The observed denominator for executable design coverage is 84 obligations, including 82 consumer obligations. [New test source](../../../Products.Api.Tests/ProductUpdateTests.cs) · [Obligation reconciliation](official/design/obligation-execution-validation.json)

## Mutation verification

Stryker.NET 5.2.0 detected 84 of 85 native runnable candidates, or 98.82%. Two targeted runs recovered 11 distinct detections, six in outer blocks and five in inner blocks. The unified score counts the canonical primary inventory once and removes 11 independently recompiled and reviewed compiler-invalid candidates. There were zero admitted supplemental behavioral detections or equivalent exclusions. The native reports supply candidate and test attribution for the four mapped obligations, with insufficient detail to split general detections by assertion, application exception, or timeout. The separately executed AUTH control supplies the fifth obligation. [Execution notes](official/mutation/execution-notes.md) · [Aggregate](official/mutation/campaign-acceptance.json) · [Compiler exclusions](official/mutation/compiler-reconciliation/README.md)

The historical result remains **95/100**. In the separate component campaign, Stryker.NET 5.2.0 reported `Timeout` for candidate 136. The installed scorer admitted one detection for that candidate under the active policy. The run has different test and policy inputs from the historical campaign and supplies no fresh feature-wide acceptance decision. [Native retry and admission](../../reports/stryker-pr-review/candidate-136-native-retry.json) · [Campaign compatibility check](../../reports/stryker-pr-review/native-detection-readiness.json)

## Failed, missed and unresolved verification

No current runtime tests or verified formal properties failed. Executed obligation coverage passed, and the independent review reported no new in-scope security defect. AUTH live provisioning and hosted trace remain pending. The five counted mutation gaps below describe deliberate changes and establish no defect in the pristine application. Numeric IDs link to full canonical identities and transformations in the final ledger. [Final ledger](official/mutation/unified-measurement.json) · [Design coverage](official/design/obligation-execution-validation.json) · [Security findings](official/security-review.json)

| Candidate | Transformation and disposition | Mutation realism | Underlying risk relevance | Confirmed production defect status | Recommended reviewer action |
| --- | --- | --- | --- | --- | --- |
| 74 · [route registration](../../../Products.Api/Products/ProductEndpoints.cs#L12) | Group body removed. Native rollback prevented execution. Historical detail path check failed. **Unresolved**. | Full removal unlikely. | Lost registration disrupts authenticated product routes. | Unconfirmed. | Check group routing and authorization. |
| 80 · [GET registration](../../../Products.Api/Products/ProductEndpoints.cs#L24) | GET registration removed. Native rollback prevented execution. Historical GET operation check failed. **Unresolved**. | Plausible route omission. | Blocks ETag acquisition under PROD-03-VERSION. | Unconfirmed. | Check GET mapping and metadata. |
| 87 · [OpenAPI ETag headers](../../../Products.Api/Products/ProductEndpoints.cs#L33) | Assign headers unconditionally. Selected native test passed. Pipeline review supports equivalence and compatible exclusion evidence is pending. **Survived**. | Plausible assignment regression. | Could drop upstream headers if transformer order changes. | Unconfirmed. | Check transformer order and tag metadata. |
| 91 · [PUT registration](../../../Products.Api/Products/ProductEndpoints.cs#L44) | PUT registration removed. Native rollback prevented execution. Historical operation check failed. **Unresolved**. | Plausible route omission. | Removes the commit and precondition surface. | Unconfirmed. | Check PUT mapping and security metadata. |
| 136 · [conditional parser](../../../Products.Api/Products/ProductPreconditions.cs#L21) | Loop body removed. Static analysis establishes a mutant progress failure. Archived watchdog saw host abort with zero completed rows and an older VSTest control. **Unresolved**. | Full removal unlikely. A missed advancing branch is plausible. | Parser progress is relevant to request availability. | Unconfirmed. | Check that every continuing branch consumes input. |

The mandatory crosswalk detects the approved validation, precondition, compare-and-swap, atomicity and AUTH faults. The five open candidates are separate counted outcomes. [Critical obligation crosswalk](official/mutation/critical-crosswalk.json) · [Historical literal observations](reverification/independent-dispositions-final.json) · [Candidate 136 analysis](official/candidate-136-progress.md) · [Independent archive reconciliation](../../reports/stryker-pr-review/candidate-136-and-policy.json)


<details>
<summary>Exact original and replacement fragments for the five counted gaps</summary>


### Candidate 74

Canonical identity `3f19750d3909410f7420982c9fec26029e659ac9ca1cdcff86cd502ab886b729`. The UTF-16 span runs from line 12, column 5 through line 65, column 6 (exclusive).

Original

```csharp
{

        var products = app.MapGroup("/api/products")

            .WithTags("Products")

            .RequireAuthorization(ApiKeyAuthentication.Scheme)

            .AddOpenApiOperationTransformer(ApiKeyAuthentication.DocumentRequirement);



        products.MapPost("", CreateProduct)

            .WithName(nameof(CreateProduct))

            .WithSummary("Create a product")

            .Produces(StatusCodes.Status401Unauthorized)

            .ProducesValidationProblem();



        products.MapGet("/{id:int}", GetProductById)

            .WithName(nameof(GetProductById))

            .WithSummary("Get a product by ID")

            .Produces(StatusCodes.Status401Unauthorized)

            .ProducesProblem(StatusCodes.Status404NotFound)

            .AddOpenApiOperationTransformer((operation, _, _) =>

            {

                if (operation.Responses?["200"] is OpenApiResponse response)

                {

                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();

                    response.Headers[HeaderNames.ETag] = new OpenApiHeader

                    {

                        Description = "Strong validator for this product version.",

                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }

                    };

                }



                return Task.CompletedTask;

            });



        products.MapPut("/{id:int}", UpdateProduct)

            .WithName(nameof(UpdateProduct))

            .WithSummary("Update a product using its current ETag")

            .Produces(StatusCodes.Status401Unauthorized)

            .ProducesValidationProblem()

            .ProducesProblem(StatusCodes.Status404NotFound)

            .ProducesProblem(StatusCodes.Status412PreconditionFailed)

            .ProducesProblem(StatusCodes.Status428PreconditionRequired)

            .AddOpenApiOperationTransformer((operation, _, _) =>

            {

                operation.Parameters ??= [];

                operation.Parameters.Add(new OpenApiParameter

                {

                    Name = HeaderNames.IfMatch,

                    In = ParameterLocation.Header,

                    Required = true,

                    Description = "One or more entity tags. At least one strong tag must match the current product. Wildcards are rejected.",

                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }

                });

                return Task.CompletedTask;

            });

    }
```

Replacement

```csharp
{}
```

### Candidate 80

Canonical identity `8e4de301e12b5a135b7038e23cbebb9c04475e4e29664667c13311c1d88390fe`. The UTF-16 span runs from line 24, column 9 through line 42, column 16 (exclusive).

Original

```csharp
products.MapGet("/{id:int}", GetProductById)

            .WithName(nameof(GetProductById))

            .WithSummary("Get a product by ID")

            .Produces(StatusCodes.Status401Unauthorized)

            .ProducesProblem(StatusCodes.Status404NotFound)

            .AddOpenApiOperationTransformer((operation, _, _) =>

            {

                if (operation.Responses?["200"] is OpenApiResponse response)

                {

                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();

                    response.Headers[HeaderNames.ETag] = new OpenApiHeader

                    {

                        Description = "Strong validator for this product version.",

                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }

                    };

                }



                return Task.CompletedTask;

            });
```

Replacement

```csharp
;
```

### Candidate 87

Canonical identity `74b4900ba9231cd2651920643b9e00d7afdc817bd2b386bac74fa4e21dddb7ab`. The UTF-16 span runs from line 33, column 21 through line 33, column 82 (exclusive).

Original

```csharp
response.Headers ??= new Dictionary<string, IOpenApiHeader>()
```

Replacement

```csharp
response.Headers = new Dictionary<string, IOpenApiHeader>()
```

### Candidate 91

Canonical identity `b36ddddc037cf28efba0312ab609cb070e31df41396be5b0e72b9a77f7180751`. The UTF-16 span runs from line 44, column 9 through line 64, column 16 (exclusive).

Original

```csharp
products.MapPut("/{id:int}", UpdateProduct)

            .WithName(nameof(UpdateProduct))

            .WithSummary("Update a product using its current ETag")

            .Produces(StatusCodes.Status401Unauthorized)

            .ProducesValidationProblem()

            .ProducesProblem(StatusCodes.Status404NotFound)

            .ProducesProblem(StatusCodes.Status412PreconditionFailed)

            .ProducesProblem(StatusCodes.Status428PreconditionRequired)

            .AddOpenApiOperationTransformer((operation, _, _) =>

            {

                operation.Parameters ??= [];

                operation.Parameters.Add(new OpenApiParameter

                {

                    Name = HeaderNames.IfMatch,

                    In = ParameterLocation.Header,

                    Required = true,

                    Description = "One or more entity tags. At least one strong tag must match the current product. Wildcards are rejected.",

                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }

                });

                return Task.CompletedTask;

            });
```

Replacement

```csharp
;
```

### Candidate 136

Canonical identity `4299bd017f3a36d8d9eea5c55cbdadf1ca4bf841501c17f924e2a00984c723a8`. The UTF-16 span runs from line 21, column 13 through line 49, column 14 (exclusive).

Original

```csharp
{

                if (remaining[0] == ',')

                {

                    remaining = remaining[1..].TrimStart(optionalWhitespace);

                    continue;

                }



                var weak = remaining.StartsWith("W/", StringComparison.Ordinal);

                var tag = weak ? remaining[2..] : remaining;

                if (tag.IsEmpty || tag[0] != '"')

                {

                    return false;

                }



                var contentLength = tag[1..].IndexOf('"');

                if (contentLength < 0 || !IsOpaqueTagContent(tag.Slice(1, contentLength)))

                {

                    return false;

                }



                var tagLength = contentLength + 2;

                hasTag = true;

                matches |= !weak && tag[..tagLength].SequenceEqual(currentTag);

                remaining = tag[tagLength..].TrimStart(optionalWhitespace);

                if (!remaining.IsEmpty && remaining[0] != ',')

                {

                    return false;

                }

            }
```

Replacement

```csharp
{}
```

</details>

## Defects discovered and corrected

| Category | Finding and correction | Evidence |
| --- | --- | --- |
| Application defect | Protected GET lacked cache directives. Independent review identified conditional shared-cache exposure. The handler now sends `Cache-Control: no-store` on 200 and 404, and the PostgreSQL regression suite verified it. | [Original finding and disposition](verification/security-review.md) |
| Planned TDD development | The first missing-target check returned 405 before PUT was implemented. The focused GREEN returned the required 404. | [Development evaluation](evaluation.md#implementation-verification) |
| Test deficiencies | HttpClient normalized raw header edge cases. Tests switched to the raw parsed-header boundary, then expanded tag syntax, boundary, duplicate and missing-comma coverage. | [Development evaluation](evaluation.md#implementation-verification) · [Reverification](reverification/evaluation.md#application-verification) |
| Test deficiencies | Problem-details and OpenAPI assertions gained field-specific expectations, then explicit path and operation existence checks. The focus run and 48-row suite passed. | [Reverification](reverification/evaluation.md#application-verification) · [Source delta](official/source-snapshot-delta.json) · [Focused TRX](official/runtime/focused.trx) |
| Tooling limitations | Coverlet hit a locked instrumented DLL, and later runs encountered policy compatibility, formal staging, Stryker instrumentation, and interrupted supplemental execution. These affected evidence collection and were tracked through reruns or candidate dispositions. | [Original evaluation](evaluation.md) · [Formal execution history](official/formal/README.md) · [Compiler reconciliation](official/mutation/compiler-reconciliation/README.md) |

## Acceptance gates

| Gate | Required result | Observed status |
| --- | --- | --- |
| Approved coverage policy | Approved, valid v2 policy | Passed. [Policy](../../../coverage-policy.yaml) |
| Consumer requirements | All applicable decisions verified | Passed, 14/14. [Scoped requirements](official/scoped-requirements-acceptance.json) |
| Engineering handovers | Applicable handovers ready | Passed, six ready. [Evaluation](official/evaluation.json) |
| Formal safety | All mapped invariants pass | Passed, six mapped invariants. [Formal aggregate](official/formal/formal-verification.json) |
| Formal deadlock | No nonterminal deadlock | Passed. [Formal aggregate](official/formal/formal-verification.json) |
| Formal progress | Applicable weak-fair progress property passes | Passed. [Formal aggregate](official/formal/formal-verification.json) |
| Formal mutation | Reviewed critical model mutations detected | Passed, 9/9. [Campaign](official/formal/campaign/mutation-report.json) |
| AUTH model regression | Planned AUTH model mutations detected | Passed, 13/13. [Formal evidence](official/formal/README.md) |
| Requirement design coverage | All mapped requirements covered | Passed, 16/16. [Design coverage](official/design/design-coverage.json) |
| Acceptance-criterion design coverage | All acceptance criteria covered | Passed, 16/16. [Design coverage](official/design/design-coverage.json) |
| Invariant intent coverage | All applicable intents covered | Passed, 11/11. [Design coverage](official/design/design-coverage.json) |
| Boundary coverage | All declared concrete boundaries covered | Passed, 10/10. [Design coverage](official/design/design-coverage.json) |
| Transition coverage | All mapped model actions covered | Passed, 5/5. [Design coverage](official/design/design-coverage.json) |
| Counterexample mapping | All exported negative witnesses mapped | Passed, 9/9. [Design coverage](official/design/design-coverage.json) |
| Executable obligation coverage | 100% of applicable local obligations verified | Passed, 84 local obligations. [Execution coverage](official/design/obligation-execution-validation.json) |
| Critical combinations | Four-way feasible cases covered | Passed, 64/64. [Design coverage](official/design/design-coverage.json) |
| Release build | Required application and test projects build | Passed with zero warnings and errors. [Evaluation](official/evaluation.md#verified-application-gates) |
| PostgreSQL tests | All required tests pass | Passed, 48/48. [TRX](official/runtime/full.trx) |
| ETag property | 20,000 successful evaluations | Passed. [Implementation evidence](official/runtime/implementation-evidence.json) |
| AUTH HTTP property | 20,000 successful evaluations | Passed. [Implementation evidence](official/runtime/implementation-evidence.json) |
| Deterministic replay | Applicable CAS replay passes | Passed. [Replay](official/design/replay-execution-validation.json) |
| Independent security | Mandatory critical-change review passes | Passed. [Security review](official/security-review.json) |
| Unified mutation score | At least 95% | Passed at 95/100. [Aggregate](official/mutation/campaign-acceptance.json) |
| Critical mutation detection | Every mandatory obligation detected | Passed, 5/5. [Closeout](official/mutation/compiler-reconciliation/result.json) |
| AUTH dependency | Live provisioning, configuration and probe | Pending. [Scoped requirements](official/scoped-requirements-acceptance.json) |
| System release | Hosted checkout reporting and trace retention, plus dependency acceptance | Pending. [Scoped requirements](official/scoped-requirements-acceptance.json) |
| Human PR approval | Reviewer decision | Pending. |

## Reviewer focus

- Check the conditional update predicate and field/version changes together. Review authorization and binding order at the endpoint boundary.
- Confirm GET reads body and ETag together and that successful PUTs have the documented response and version semantics.
- Inspect parser progress on each continuing branch and the treatment of weak, stale, malformed and wildcard conditions.
- Review the migration default and real PostgreSQL same-row and different-row race evidence.
- Check the model’s bounds and fairness assumptions against runtime coverage. Keep the four unresolved candidates and survivor visible in the PR decision.
- Confirm live AUTH provisioning and hosted trace evidence through their owning release processes.
