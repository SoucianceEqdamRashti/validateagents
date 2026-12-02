# Candidate 136 parser progress review

The immutable parser input is `Products.Api/Products/ProductPreconditions.cs` at SHA-256 `d8610489d3d3f01556967e2c0f01419d9054942606cad79e21ed517f2b00b24a`. Historical candidate 136 replaces the entire body of `while (!remaining.IsEmpty)` with `{}`. The affected span is line 21 column 13 through line 49 column 14, with the end exclusive.

A continuing pristine iteration shortens `remaining` by consuming a delimiter or a complete tag. Invalid input returns. For any finite header field, the input length therefore supplies a strict decreasing integer bound for continuing iterations. The transformed loop preserves its nonempty input and cannot return. The architecture, requirements, security and test reviewers agreed that this is a genuine progress violation.

The HTTP integration boundary can observe a response, protected database commands and writes. It cannot observe parser dispatch or each iteration. The synchronous parser does not check request cancellation. An external watchdog can bound a diagnostic run, but elapsed time alone cannot establish the decreasing-length assertion. Exposing internal progress solely for mutation scoring would change the application under verification. The existing HTTP contract specifies no elapsed-time budget.

The historical literal run was interrupted by a 25-second watchdog after 28.481 seconds of observed wrapper time and produced no completed failure assertion. The disposition remains unresolved and counted in the unified denominator unless current native evidence establishes an admissible outcome. [Historical dispositions](../reverification/independent-dispositions-final.json)

## Isolated component test assessment

`TryMatchTags` is a synchronous parser that accepts header values and a current tag. Both the class and method are internal, with no friend access declared for the xUnit project. The existing conditional-header test reaches the parser through HTTP and starts PostgreSQL through Testcontainers. No existing component test calls this parser.

A standalone xUnit v3 fact could bind the actual method from the referenced production assembly using a typed delegate with the same `ReadOnlySpan<char>` and `out bool` signature. Resolve the delegate before invoking the parser, give it one well-formed strong tag equal to the current tag, and assert that parsing succeeds and reports a match. This boundary uses the production implementation and requires no application host, HTTP, database, container or external service. The test can use the existing MTP runner.

An ordinary passing result would verify the pristine assertions. Deadline admission also needs a predeclared, PID-linked entry observation at the synchronous call and observed pristine completion. Module load alone cannot locate the deadline. The existing supervisor can consume the required markers if a frozen case supplies them and their meaning is independently reviewed. The existing module probe and portable PDB checks can bind each run to the production assembly and exact source variant. Reproducibility still requires the same case, command, bound and pinned conditions across the passing control and both mutant attempts, consistent mutant assembly identity, verified cleanup and a reviewed progress argument scoped to that case. The archived HTTP control cannot serve as the control for this proposed case.

The initial read-only assessment took **323 ms** and stopped before adding or running a test. [Prior closeout](../../../reports/stryker-pr-review/regressions/candidate-136-pristine/closeout.json)

The standalone fact was subsequently implemented. The Release build with the MTP runner enabled took **2.23 s**, and the filtered pristine run with telemetry disabled passed **1/1**. The test process took **467 ms**, with **11 ms** recorded for the case in the verified TRX. The fact uses a test-local typed delegate, so a change to the internal type name or method signature requires updating its binding. The ordinary pass confirms the two parser assertions. The supervised entry and completion events, pinned assembly and source provenance, and paired mutant observations remain outstanding. Candidate 136 remains **unresolved**, with the official score at **95/100**. [Component test](../../../../Products.Api.Tests/ProductPreconditionsTests.cs) · [Official score](mutation/campaign-acceptance.json)

## Final native verification

The requester later authorized a WSL retry. The pinned Stryker.NET 5.2.0 runner selected the isolated parser fact and executed only candidate 136. It reported **Timeout** and a native **100%** score in **84.521 s**. The installed scorer admitted **one native detection** under the active policy. The separate campaign leaves historical PROD-03 acceptance at **95/100**. [Native retry and admission](../../../reports/stryker-pr-review/candidate-136-native-retry.json)

The preceding attempt stopped after a **1.235 s** preflight because the pinned runner was unavailable. [Prior preflight record](../../../reports/stryker-pr-review/candidate-136-final-native-verification.json)
