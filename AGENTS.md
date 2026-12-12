# Repository instructions

For Azure Deployment Stacks, use the [azure-stack-tool skill](azure-stack-tool/SKILL.md) and its PowerShell workflow. Start with a stack what-if and apply the authorization rules below. Use the mocked Pester suite for local workflow validation.

When a Bicep deployment entrypoint or dependency changes, use the `bicep-docs` skill and regenerate the Markdown and HTML with `./infra/Update-BicepDocs.ps1`. The script uses PowerShell 7 and Bicep CLI 0.49.2. Add new entrypoints to the script's default list so generation and CI use the same inputs.

Use the [Products release runbook](infra/README.md#release-sequence) for the release sequence, recovery steps, and acceptance evidence.

## Application layout

The Products application uses the shared vertical-slice conventions. Put operations under `Products/<UseCase>/`, cross-slice product code under `Products/Shared/`, and application capabilities under `Shared/<Capability>/`. Keep DbContext and migrations under `Shared/Persistence/`.

Follow the [repository policy](governance/repository-policy.json) for test project ownership and layout. Start with `GOV-004-PROJECTS`. Use the `Execution=PostgreSql` trait for every case that needs PostgreSQL, including property tests. Preserve test and obligation identities when moving cases referenced by verification plans.

## PostgreSQL integration tests

Reuse `Products.Api.Tests/Support/Persistence/PostgreSqlAssemblyFixture.cs` through `ProductEndpointTest` for new product integration tests. One lazily started Testcontainer serves a test assembly execution. Each case owns a fresh database and all hosts within that case share its connection string. Keep normal parallel test collections enabled. Dispose case hosts and connections before dropping the case database.

Let application startup apply EF Core migrations. Seed empty databases to the intended historical state for upgrade tests. A dedicated container is appropriate for a server-wide fault such as stopping PostgreSQL for the version endpoint test, for server configuration changes, or for proofs requiring separate instances. Document the reason next to the exception.

### EF Core model mutations

Leave `PRODUCTS_TEST_ISOLATE_EF_MODEL_CACHE` unset for ordinary tests. In the simplified local verification plan, set it to `1` on the single stock Stryker command when the affected scope mutates EF model configuration. Each execution of a selected test must create and dispose its own application host through `ProductEndpointTest.CreateFactory`. The host-scoped cache key allows model reuse within that host. Cases may still share the assembly PostgreSQL container.

Use the combined affected-code campaign for EF model-cache isolation. Reserve a targeted fresh-worker invocation for cases where a test host crosses mutation activations, the affected state outlives the host for another reason, or the combined result remains ambiguous. Follow the existing testing skill and verification guidance for evidence admission. The approved coverage policy remains authoritative during local qualification. [EF Core cache-key API](https://learn.microsoft.com/en-us/ef/core/modeling/dynamic-model)

## Time ownership

Use the shared .NET `TimeProvider` convention for application timers. PostgreSQL owns the durable outbox clock for timestamps, claim eligibility, leases and retry scheduling across hosts. Advance the application clock only after the relevant timer is registered, and use an independent real-time watchdog for hosted test schedules.

## Local verification and review

Keep each feature's living specification in `engineering/<feature>/requirements.md` and `verification.md`. The latter links the model inputs, invariants, requirement mappings, commands, and known limitations. Keep formal source and model tooling under the feature's `models/` directory. Store shared guidance under `engineering/verification/`.

Use the approved root coverage policy and each feature's requirements and verification specification. For new features or material requirement changes, obtain a Ready assessment from the requirements specialist before changing application code or tests. Keep inherited obligations under their owning requirements and hosted and external acceptance separate.

Use the [shared PR review template](https://github.com/SoucianceEqdamRashti/codex-local-config/blob/main/skills/pr-review/SKILL.md) for the description and put detailed specialist findings in the PR review. Include mutation scope, threshold, score, counts, and critical outcomes. Attribute each survivor's changed behavior, significance, and disposition. If mutation is inapplicable or covered by an owning feature, record that decision in the PR and link the applicable run.

Open application feature PRs as drafts. Main CI builds, tests, and verifies the API and PostgreSQL in GitHub Actions containers. Merge qualification is blocked in draft runs. Mark the PR ready when the fast checks and independent review are complete to run required mutation qualification. Link the hosted evidence for the exact tested head and base. Follow the [hosted feature acceptance runbook](infra/README.md#hosted-feature-acceptance).

Use native verification commands with the frozen plan and check their results against the plan. Use .NET or PowerShell for repository verification scripts on workstations and in GitHub Actions. Keep local native results in the ignored `TestResults/v/` directory during qualification and publish CI execution reports as run artifacts. Remove scratch inputs and tool processes. Use repository-relative links to checked-in inputs and link execution evidence from the PR. Prefer stock tools and review. A new custom script or persistent output needs a demonstrated assurance use. Share one troubleshooting clock and stop at ten minutes or two supported attempts. Third-party implementation investigations require explicit approval.

Record one current delivery checkpoint under **Acceptance decision** in the PR body. Include head, base, last passing run, remaining job and elapsed time, and the next authorized action. Update it when the active phase changes or exceeds its usual duration. For infrastructure or runner failures, rerun only the affected jobs for the same revision and retain both attempts. A focused reproduction investigates ambiguous evidence and the combined gate remains authoritative.

[Local verification workflow](engineering/verification/README.md)

## Code Review Rules

- Verify PRs against run-owned Docker containers and synthetic data in GitHub Actions. Reserve Azure deployments for live releases from `main`.
- Merging an application PR to `main` authorizes publishing its tested API package to the existing live App Service, including startup database migrations. Require successful Main CI for the exact merged commit and reject direct pushes and superseded commits. Live infrastructure and configuration changes require a separate reviewed plan and explicit authorization.
- Agents open PRs and record independent review. The maintainer performs the merge or explicitly delegates it for a specified PR after required checks pass. Before a delegated merge, verify the approved PR, exact head, current base, and required checks. A second GitHub account is unnecessary.
- Recompute the what-if before applying and stop if its hash differs from the sealed live plan. Check scopes, conditional modules and unmanage settings. Record full IDs for planned deletes and detaches. Skipped nested deployments and unresolved entries require a corrected plan before applying.

## Architecture diagrams

The LikeC4 model in `docs/architecture/*.c4` is the source of truth. The architecture workflow generates `docs/architecture/README.md` on the `architecture-docs` branch. Do not edit the generated README or add Node.js manifests, lockfiles, or `node_modules` to this repository.

Before finishing a code change, check whether it adds, removes, or renames a project, project reference, database, queue, cache, external API, call between services, or deployable unit. If so, update the model in the same pull request. Give each project element exactly one `csproj` metadata entry with its repository-relative path, such as `metadata { csproj 'Products.Api/Products.Api.csproj' }`. Base elements and relationships on code or configuration. Fix any failures reported by `architecture-check`. For changes with no architecture impact, use “No architecture change” in the pull request description.

### Preview before pushing

When changing any file in `docs/architecture`, validate and preview from the repository root using Docker and the LikeC4 version pinned in the architecture workflow. Downloading the matching image is allowed. Report an unavailable image tag, unavailable Docker engine, or failed preview and hold the push.

On Windows with Docker in WSL 2 Ubuntu, start the distribution and open the current checkout from PowerShell. Run Docker commands in WSL using Linux paths for bind mounts.

```powershell
wsl.exe --distribution Ubuntu --exec docker version
$repoRoot = (git rev-parse --show-toplevel).Trim()
$wslRepo = (wsl.exe --distribution Ubuntu --exec wslpath -a $repoRoot).Trim()
wsl.exe --distribution Ubuntu --cd $wslRepo
```

```bash
docker run --rm -v "${PWD}/docs/architecture:/data" likec4/likec4:1.61.1 validate --max-warnings 0
docker run -d --rm --init --name likec4-preview -p 127.0.0.1:5173:5173 -e CHOKIDAR_USEPOLLING=1 -v "${PWD}/docs/architecture:/data" likec4/likec4:1.61.1 start --listen 0.0.0.0
```

Use the polling option on a Windows drive. Keep the WSL shell open while the preview is running. When invoking Docker directly with `wsl.exe`, omit `-d` and keep that command running so WSL stays up. Confirm that http://localhost:5173 loads from Windows. Share the link and list the changed views and the reason for each change, then wait for approval before pushing or updating a pull request. Revalidate requested changes and wait for approval again. Ask before stopping an existing process or container if the preview port or name is in use. After approval, run `docker stop likec4-preview` in WSL and push the working branch.

### Database schema

Generate the SchemaSpy report from an empty PostgreSQL database using the API's startup migrations. The generator creates and removes its own Docker containers and network. Run these commands from the repository root in WSL to generate and serve the report.

```bash
mkdir -p artifacts
schema_preview="$(mktemp -d "$PWD/artifacts/schema-preview.XXXXXX")"
bash docs/architecture/Generate-DatabaseSchema.sh "$schema_preview/database"
docker run --rm --name products-schema-preview -p 127.0.0.1:5174:80 \
  -v "$schema_preview:/usr/share/nginx/html:ro" nginx:1.28-alpine
```

Open http://localhost:5174/database/. Stop the preview when finished with Ctrl+C or run `docker stop products-schema-preview` from a second WSL shell. The architecture workflow publishes the generated report under `/database/` on the same GitHub Pages site and saves it in `database/` on the `architecture-docs` branch.
