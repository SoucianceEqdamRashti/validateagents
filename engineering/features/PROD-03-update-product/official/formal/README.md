# PROD-03 formal verification

The existing Update Product model passed the six requirement-mapped invariants. Each TLC run exhausted the bounded state space of 11,796 generated and 5,099 distinct states at depth 7. A separate TLC run enabled deadlock detection and checked the aggregate safety invariant, including status precedence and continued work before terminal quiescence. The existing `EventuallyTerminal` corollary passed exhaustive temporal checking under weak fairness. The model covers two requests, two existing rows, one absent route ID, versions 1 to 3, and symbolic credential, payload and precondition classes. HTTP parsing, real database behavior, and runtime completion require implementation evidence.

[Baseline checker](campaign/baseline/governance.json) · [Native deadlock check](supplement/deadlock/run.json) · [Temporal check](supplement/retry/temporal.log)

The isolated Quint/TLC campaign detected all nine reviewed abstract mutations. The parser recovered ordered state and action sequences from each counterexample. The disposition record maps them to executable regressions. The fresh seed-321 CAS simulation reproduced all seven historical states and the model variables. The new trace metadata records its own run time.

[Campaign](campaign/mutation-report.json) · [Counterexample dispositions](counterexamples.json) · [Regression targets](regression-targets.json) · [CAS witness generation](replay/generation.json)

The v2 activation changed policy and feature-context provenance. The installed reuse validator rejected the v1 formal acceptance record with `EVIDENCE_STALE` for the policy file. The model's authoritative Markdown gained inline-code markers on six traceability rows. Deterministic extraction confirmed the generated Quint SHA-256 stayed `747aa23bbeaa986afdb32016ad6108e4f58b4511641d1ab791fb89d86c3ce1cf`. The current model inventory was regenerated and prior records remain archived.

[Preparation](preparation.json) · [Reuse check](reuse.json) · [Current model inventory](model-inventory.json)

Two runner issues required intervention. The default sandbox rejected Node's Java child launch with `spawn EPERM`. The approved local execution profile resolved startup. The first official mutation attempt then completed its baseline and failed during all nine staged mutation validations. The installed resolver reads the full registry, while staging copied only declared model inputs. The retry pinned the missing PROD-01 feature manifest as a tool input and kept PROD-03's requirement responsibilities intact. The blocked attempt lasted 115.389 seconds. The corrected campaign lasted 594.255 seconds. Quint's compile command returned the translated TLA+ on standard output and intermediate JSON at its `--out` path. The successful deadlock run used the translated bytes, which matched the prior translation.

[Staging reproduction](mutation/staging-reproduction.json) · [First official attempt](mutation-invocation.json) · [Corrected campaign invocation](campaign-invocation.json) · [Translation retry](supplement/retry/runs.json)

The local AUTH TLC check exhausted 22,000 distinct states and regenerated the checked-in fixture byte for byte in 31.337 seconds. The existing AUTH native model mutation runner detected 13 of 13 in 17.809 seconds with the active v2 policy pinned. AUTH retains live provisioning. Release retains hosted trace verification.

[AUTH local fixture](local-auth.json) · [AUTH native model mutations](local-auth-mutation/mutations.json)

The governance aggregates and validations record the current formal phase and formal mutation results.

[Formal verification](formal-verification.json) · [Formal mutation](formal-mutation.json) · [Handover](handover.json) · [Validation](validation.json)
