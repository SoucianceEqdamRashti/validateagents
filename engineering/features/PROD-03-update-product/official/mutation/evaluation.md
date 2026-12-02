# PROD-03 official mutation evaluation

## Final reconciliation

The installed aggregate admitted all eleven compiler exclusions after the scoped approval for two verified temporary validator copies. The aggregate ran under the existing Windows RemoteSigned policy. The frozen inputs, reviewer dispositions and compatibility checks passed. [Compiler evidence and interruption](compiler-reconciliation/README.md) · [Review submission](review.json) · [Authorization and timing](compiler-reconciliation/aggregate-validation.json)

The official result is **95/100 (95.00%)**, meeting the **95%** threshold. The numerator is 84 primary and 11 targeted native detections. All five mandatory obligations are detected, including the separately measured AUTH control. Candidate 87 remains a survivor. Candidates 74, 80 and 91 retain their native instrumentation limitation, and candidate 136 retains its unresolved progress result. All five remain in the denominator. [Official aggregate](campaign-acceptance.json) · [Final mutation ledger](unified-measurement.json)

This closeout reused the frozen compiler and native evidence. It took **68.94 seconds** to rehash inputs, run the aggregate and validate six handovers. The aggregate itself took **28.72 seconds**. The remainder of this report preserves the prior native-only result.

**The implementation mutation gate failed.** The installed aggregate admitted the primary and both targeted Stryker runs. It credited 95 of 111 scoped candidates, or **85.59%** against the approved **95%** threshold. All four native critical obligations were detected. Independent controlled evidence detected `UPD-MUT-AUTH` as a separate mandatory obligation. [Official aggregate](campaign-acceptance-native-only.json) · [Candidate disposition ledger](targeted-measurement.json) · [Controlled authorization evidence](../controlled-auth/obligation-measurement.json)

| Execution | Result | Stryker duration |
| --- | --- | ---: |
| Official primary | 84 of 85 runnable mutations detected. Native score 98.82%. | 694.118 s |
| Outer-block recovery | Six native detections, including candidate 86. | 109.333 s |
| Inner-block recovery | Five native detections. | 59.463 s |
| Supplemental literal evidence | Zero detections admitted. | Unavailable |

The two recovery runs added 11 detections by canonical candidate identity and retained the primary denominator. All 111 primary identities matched the historical inventory. The policy ledger retains one native survivor, candidate 87, and 15 unresolved candidates. Independent analysis supports equivalence for 87 within the frozen OpenAPI pipeline. The review requires a compatible passing execution pair before the scorer can exclude it. Candidate 136 remains unresolved. [Primary inventory reconciliation](inventory-reconciliation.json) · [Candidate 136 progress analysis](../candidate-136-progress.md)

The unresolved set contains the three historical instrumentation limitations, the eleven historical compiler rejections, and candidate 136. A fresh approved-v2 record is required for compiler-invalid or equivalent exclusions. Automatic review interrupted the supplemental execution phase and reported possible cybersecurity risk. The historical results remain archived. The official scorer admitted zero supplemental kills and zero reviewed exclusions. [Primary execution](primary/execution.json) · [Outer-block execution](recover-outer-blocks/execution.json) · [Inner-block execution](recover-inner-blocks/execution.json)

Feature-local acceptance remains unachieved due to the mutation threshold. The next open evidence step is independent admission of compatible supplemental and exclusion records for the frozen campaign. AUTH retains live provisioning evidence and release retains hosted trace verification. [Scoped requirements decisions](../scoped-requirements-acceptance.json) · [Run setup and rework](execution-notes.md)
