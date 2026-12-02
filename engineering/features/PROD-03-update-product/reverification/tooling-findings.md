# Reverification tooling findings

## Artifact path aliases on Windows

The installed Get-ArtifactHashes.ps1 accepted both `engineering\feature-index.json` and `engineering/feature-index.json` and returned two entries for the same file. The contract specifies project-relative forward-slash paths. Alias admission creates a portability and duplicate-identity problem. This run uses canonical paths and leaves the installed code as found.

## Direct model impact classification

In the isolated project with explicit model references, Get-FeatureImpact.ps1 classified a change to the PROD-03-owned `specification.md` as dependency impact. It still blocked reuse for PROD-03 and left the three unrelated feature contexts unaffected. The classification is inaccurate even though the conservative reuse outcome is safe.

## Stryker native labels and literal execution evidence

Literal Roslyn compilation of the exact 26 previously unresolved candidates contradicted three native CompileError labels. Those three edits remove route registration and compiled in isolation. Their PostgreSQL-backed OpenAPI regression then failed at the expected missing route or method. A separate heuristic-filtered case also compiled and was detected at the expected missing ETag. Report the two execution paths separately.

The installed mutation review schema accepts reviewed invalid/equivalent dispositions. It has no reviewed-kill classification for a native compiler or heuristic skip that was independently recompiled and executed. The native campaign and the supplemental behavioral results therefore retain separate denominators. No installed skills were changed during reverification.

## Project design supplement diagnostic compatibility

The historical design supplement recognized the old list of missing v2 schema sections. The hardened loader reports a version-specific admission error first. The legacy supplement requires a scratch diagnostic change to recognize that message. Its schema and exact hash checks then ran and the finite design measurements were reproduced. The official design and obligation-mapping gates correctly remained blocked.
