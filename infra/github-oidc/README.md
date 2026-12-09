# GitHub OIDC bootstrap

This resource-group deployment creates a dedicated managed identity for the Products release workflow. Its federated credential combines the target repository's default OIDC subject prefix with the `azure-products` GitHub environment name. The bootstrap workflow reads that prefix from GitHub using the repository that runs it. Restrict `azure-products` to `main`.

The identity receives Contributor in the target resource group for deployment stack previews and updates, resource creation, and App Service publishing. A separate conditional Role Based Access Control Administrator assignment permits creating and removing Monitoring Metrics Publisher assignments for service principals in the group. The release stack uses that permission to give the App Service identity access to send telemetry. Contributor can manage existing resources throughout the target resource group.

The [bootstrap workflow](../../.github/workflows/github-oidc-bootstrap.yml) uses a pre-existing Azure operator identity with permission to manage managed identities and create both role assignments. Federate that operator identity with the protected `azure-oidc-bootstrap` GitHub environment and set `AZURE_BOOTSTRAP_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, and `AZURE_RESOURCE_GROUP` for the target installation. Set `AZURE_LOCATION` to override the resource group's location. Dispatch first with a blank plan hash, review the summary, then dispatch from the same commit with the approved hash.

For a parameter file targeting another repository, use the subject prefix GitHub reports for that repository.

```powershell
./infra/github-oidc/Get-GitHubSubjectPrefix.ps1 -Repository 'your-org/your-products-repo'
```

After the approved bootstrap deployment, configure the workflow's GitHub environment variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, and `AZURE_SUBSCRIPTION_ID` with the `clientId`, `tenantId`, and `subscriptionId` outputs. Use the target resource group for `AZURE_RESOURCE_GROUP` and configure the remaining release variables in the [Products infrastructure guide](../README.md).
