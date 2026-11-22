---
name: azure-stack-tool
description: Preview Azure Bicep deployment stack changes at resource-group or subscription scope, obtain explicit approval, and reconcile Azure deployment evidence using the bundled PowerShell workflow.
---

Use [the workflow script](scripts/Invoke-StackWorkflow.ps1) with PowerShell 7 and Azure CLI. See [usage and exit codes](README.md).

1. Run the script with `-WhatIfOnly` and the requested subscription, scope, stack, template, parameters, and stack settings. This creates an expiring Azure what-if result. Surface the full IDs for planned deletes, detaches, and uncertain changes, the unmanage policy, and the path to the report.
2. For deployment, obtain explicit user approval of the reviewed plan and settings. Pass the plan hash as `-ApprovedPlanHash` with those same inputs. Pass `-AllowUnmanage` only when the user approved the relevant unmanage policy and possible removals. The script refreshes the preview before deploying. If the hash changes, show the new plan and obtain fresh approval.
3. Use `report.json` to report the deployment status, reconciliation result, and artifact directory. Report `Not Verified` wherever the evidence is inconclusive. A successful Azure deployment operation alone cannot establish a property change.

Use the mocked Pester suite to test the workflow. A live preview requires authorization to create Azure what-if result records.

