# Repository instructions

For Bicep infrastructure workflows involving Azure Deployment Stacks, use the proposed [azure-stack-tool skill](azure-stack-tool/SKILL.md) and its PowerShell workflow. Start with the stack what-if and obtain explicit approval of the reviewed plan before deployment. Use the mocked Pester suite for local workflow validation.

When a Bicep deployment entrypoint or a Bicep dependency changes, use the `bicep-docs` skill and regenerate the affected Markdown and HTML with `./infra/Update-BicepDocs.ps1 -EntryPoint ./infra/main.bicep` before delivery. The script also works directly in PowerShell 7 with Bicep CLI 0.49.2. When adding an entrypoint, add it to the CI check as well.

