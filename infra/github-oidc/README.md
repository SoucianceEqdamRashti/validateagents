# GitHub OIDC bootstrap

This resource-group deployment creates a dedicated managed identity for the Products release workflow. Its federated credential trusts the OIDC subject `repo:SoucianceEqdamRashti@6192200/validateagents@1467993735:environment:azure-products` presented by GitHub. Restrict the `azure-products` GitHub environment to `main` and enable required reviewers where the repository plan supports them.

The identity receives Contributor in the target resource group for deployment stack previews and updates, resource creation, and App Service publishing. A separate conditional Role Based Access Control Administrator assignment permits creating and removing Monitoring Metrics Publisher assignments for service principals in the group. The release stack uses that permission to give the App Service identity access to send telemetry. Contributor can manage existing resources throughout the target resource group.

The [bootstrap workflow](../../.github/workflows/github-oidc-bootstrap.yml) uses a pre-existing Azure operator identity with permission to manage managed identities and create both role assignments. Federate that operator identity with the protected `azure-oidc-bootstrap` GitHub environment and set `AZURE_BOOTSTRAP_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, and `AZURE_RESOURCE_GROUP` in that environment. Dispatch first with a blank plan hash, review the summary, then dispatch from the same commit with the approved hash.

An Azure operator can also preview the same stack from a signed-in PowerShell session. Use the same template and parameters for deployment so the stack workflow can validate the approved hash.

```powershell
$subscriptionId = az account show --subscription 'Forefront Labs' --query id --output tsv
./azure-stack-tool/scripts/Invoke-StackWorkflow.ps1 -Scope group -Subscription $subscriptionId `
    -ResourceGroup Souciance_Labs -StackName products-github-oidc `
    -TemplateFile ./infra/github-oidc/main.bicep -WhatIfOnly -Markdown
```

After the approved bootstrap deployment, configure the workflow's GitHub environment variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, and `AZURE_SUBSCRIPTION_ID` with the `clientId`, `tenantId`, and `subscriptionId` outputs. Set `AZURE_RESOURCE_GROUP` to `Souciance_Labs` and configure the remaining release variables in the [Products infrastructure guide](../README.md).
