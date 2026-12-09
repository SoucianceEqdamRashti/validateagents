---
name: azure-stack-tool
description: Preview Azure Bicep deployment stack changes, enforce the repository's deployment authorization, and reconcile Azure deployment evidence.
---

Use [the workflow script](scripts/Invoke-StackWorkflow.ps1) with PowerShell 7 and Azure CLI. See [usage and exit codes](README.md).

1. Run the script with `-WhatIfOnly` and the requested subscription, scope, stack, template, parameters, and stack settings. This creates an expiring Azure what-if result. Surface the full IDs for planned deletes, detaches, and uncertain changes, the unmanage policy, and the path to the report.
2. Follow the [repository authorization rules](../AGENTS.md#code-review-rules). For live changes, obtain explicit user approval of the exact plan and settings. For authorized preview-only changes, validate the resource IDs, affected scopes, and any planned removals under standing authorization. Pass the exact plan hash as `-ApprovedPlanHash` with the same inputs in both cases. Pass `-AllowUnmanage` only if the applicable authorization covers the policy and each removal. The script refreshes the preview before deploying. If the hash changes, stop and validate the new plan. For live changes, obtain fresh approval.
3. Use `report.json` to report the deployment status, reconciliation result, and artifact directory. Report `Not Verified` wherever the evidence is inconclusive. A successful Azure deployment operation alone cannot establish a property change.

Use the mocked Pester suite to test the workflow. A live preview requires authorization to create Azure what-if result records.

