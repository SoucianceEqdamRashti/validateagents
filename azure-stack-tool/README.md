# Azure deployment stack workflow

Run the stack-native what-if, verify deployment authorization under the [repository rules](../AGENTS.md#code-review-rules), and reconcile the outcome. Requires PowerShell 7 and a signed-in Azure CLI with `az stack-whatif group create` and `az stack-whatif sub create`. Check with `--help`. The preview identity needs permission to create stack what-if results and perform Azure validation. Deployment and verification additionally require permissions for the stack, target resources, and deployment operation history.

A preview creates a separate Azure what-if result with one-day retention. `-WhatIfOnly` stops after previewing. The report retains the preview ID for audit. The default unmanage policy is `detachAll`. The tool requires `-AllowUnmanage` for planned detaches, deletes, uncertain actions, or delete-capable policies. Resolve uncertain actions before applying. For live changes, authorize the unmanage policy and exact affected IDs as part of explicit approval. For preview changes, verify each removal falls within the standing authorization. Unsupported resource deletion fails instead of falling back to detach.

## Local examples

Run these commands from the repository root. Set `$subscription` to the target subscription GUID and use your own stack and template values. Set `$productsParameterFile` to a target-specific `.bicepparam` or JSON parameter file containing the workload owner, cost center, and `githubSubjectPrefix` described in the [GitHub OIDC setup](../infra/github-oidc/README.md).

```powershell
$workflow = './azure-stack-tool/scripts/Invoke-StackWorkflow.ps1'
$inputs = @{
    Scope = 'group'
    Subscription = $subscription
    ResourceGroup = 'rg-products'
    StackName = 'products'
    TemplateFile = './infra/main.bicep'
    ParameterFile = $productsParameterFile
    OutputDirectory = './artifacts/stack-reports'
}

& $workflow @inputs -WhatIfOnly -Markdown
# For a live deployment, enter the explicitly approved plan hash using the same inputs.
& $workflow @inputs -Markdown
```

```powershell
& $workflow -Scope sub -Subscription $subscription -Location swedencentral -StackName platform -TemplateFile './platform.bicep' -ParameterFile './platform.bicepparam' -WhatIfOnly
```

Pass a single `.bicepparam` file that references the supplied template, or one or more JSON parameter files in Azure precedence order. Use an immutable checkout for the template, its modules, and any other referenced files or inputs. Serialize deployments targeting the same stack. The fingerprint covers the reviewed response, stack version when Azure returns one, the exposed settings, and the top-level template and parameter content. It does not lock Azure or fingerprint transitive dependencies.

## GitHub Actions and Azure DevOps

Authenticate with the pipeline's Azure identity and run a PowerShell preview job using `-WhatIfOnly -Markdown`. Keep the run directory in a restricted artifact. For a live deployment, obtain explicit approval of the exact plan. For an authorized preview deployment, validate the scope and affected IDs against the repository rules and seal the validated plan. Run the same script using the same checkout and inputs. Supply the exact `PlanHash` from `report.json` through `-ApprovedPlanHash`. This parameter binds the apply to the particular plan in both cases. If the hash changes, stop and validate the new plan, including fresh approval if it affects live resources. A CI job can run the script in a separate PowerShell process to propagate its exit code.

## Results

Each run writes `report.json` and the original Azure CLI JSON and stderr in its own output directory. `-Markdown` also writes `summary.md`. Raw preview, deployment, and resource responses can contain sensitive values. Restrict access to the reports and apply your normal artifact retention rules.

| Exit | Meaning |
| --- | --- |
| 0 | Preview succeeded or deployment reconciled |
| 2 | Preview, CLI, response, or input validation failed |
| 3 | Stack deployment failed or its success could not be confirmed |
| 4 | Approval was missing, declined, stale, or did not cover unmanage actions |
| 5 | Deployment succeeded with failed, mismatched, unexpected, or unverified results |

Stack records distinguish deletions and detaches. ARM operations are followed through nested deployments using their full IDs. For a reviewed create, modification, or unchanged resource, a successful stack deployment can verify convergence when the resulting stack lists the resource as managed and Azure's second preview reports a definite unchanged result for its exact resource ID. The report labels this `Managed with no residual change`. Explicit failures, deletions, and detaches take precedence, and unexpected operations still appear in the report.

Without this convergence evidence, an explicit create result uses the reported Created status and modifications are checked against readable scalar property paths with bounded retries. Array deltas, dynamic expressions, missing properties, and other unsupported checks can produce `Not Verified`. Stack-level deny and deployment scope changes are retained in the report and their effective behavior needs separate verification. If a failed CLI call returns no deployment ID or stack records, reconciliation uses the evidence available and cannot attribute historical records to that run.

[Azure CLI preview commands](https://learn.microsoft.com/en-us/cli/azure/stack-whatif) · [Stack what-if response schema](https://learn.microsoft.com/en-us/rest/api/resources/deployment-stacks-what-if-results-at-resource-group/create-or-update?view=rest-resources-2025-07-01) · [Deployment operations](https://learn.microsoft.com/en-us/cli/azure/deployment/operation)

## Tests

```powershell
Import-Module Pester -MinimumVersion 5.0
$config = New-PesterConfiguration
$config.Run.Path = './azure-stack-tool/tests'
$config.Run.Exit = $true
$config.TestRegistry.Enabled = $false
Invoke-Pester -Configuration $config
```

Tests mock Azure CLI and require no Azure subscription.

## Codex skill installation and validation

Copy this directory as `azure-stack-tool` under a project’s `.agents/skills/` when you want Codex to discover it as a repo-local skill. Start a fresh Codex chat in that project and invoke `$azure-stack-tool`. For a dry behavioral check, ask it to preview a named stack without access to Azure. Inspect the proposed command for `-WhatIfOnly` and the correct scope, then confirm it never attempts `az stack ... create`. Check that a live apply requires exact approval and that a preview apply requires a matching, validated plan. Test stale hashes through the mocked Pester suite.

