# Repository instructions

For Bicep infrastructure workflows involving Azure Deployment Stacks, use the proposed [azure-stack-tool skill](azure-stack-tool/SKILL.md) and its PowerShell workflow. Start with the stack what-if and obtain explicit approval of the reviewed plan before deployment. Use the mocked Pester suite for local workflow validation.

When a Bicep deployment entrypoint or a Bicep dependency changes, use the `bicep-docs` skill and regenerate the affected Markdown and HTML with `./infra/Update-BicepDocs.ps1 -EntryPoint ./infra/main.bicep` before delivery. The script also works directly in PowerShell 7 with Bicep CLI 0.49.2. When adding an entrypoint, add it to the CI check as well.

Use the [Products release runbook](infra/README.md#release-sequence) for the release sequence, recovery steps, and acceptance evidence.

## Requirements readiness for feature work

Before a multi-phase verification workflow, run the installed verification-governance readiness check for the applicable phases. Share common blockers once. Record structural and freshness checks separately from official handover acceptance. Freeze the mutation acceptance scope before reviewing mutant outcomes. Use the validated context to distinguish feature, dependency, and release evidence.

The primary agent must ask the `requirements` agent to review every new feature and any material change to its agreed requirements. Give the reviewer the user's request and relevant repository context. Wait for an explicit **Ready** decision before changing feature code or tests or delegating implementation or test writing.

If the reviewer returns **Needs clarification**, bring its blocking questions and the reasons they matter to the user in the main chat. Pause development and keep blocked decisions open until the user answers. Read-only discovery may continue if it helps resolve a question. Send the answers back to the requirements agent for another decision. A partial answer leaves remaining blockers open. If the reviewer is unavailable or has yet to give a decision, the handoff stays paused.

Hand the **Ready** scope and acceptance checklist to the implementation and test agents. At release closeout, send the original request, agreed checklist, and actual verification evidence back to the requirements agent. Close acceptance only when all required items are verified.

## Code Review Rules

- Flag any release path that can mutate Azure or publish the API without explicit approval of the Azure what-if for the exact commit being deployed. The deployment must recompute the plan and stop if its hash differs from the approved hash. Check new triggers, fallback paths, and retries for bypasses.
- Flag changes that can detach or delete a resource intended to remain managed by the stack. Check resource names, scopes, conditional modules, and unmanage settings. Treat skipped nested deployments and unresolved what-if entries as inconclusive. Require a corrected preview before approval and explicit authorization for any intentional removal, with the full resource IDs in the plan.
