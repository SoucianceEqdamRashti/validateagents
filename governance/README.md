# Repository governance policy

[repository-policy.json](repository-policy.json) is the declarative form of the nine GOV rules in the [architecture and governance catalogue](../docs/architecture-governance.md#2-declarative-repository-governance-policy). It uses [repository-policy.schema.json](repository-policy.schema.json), a JSON Schema Draft 2020-12 schema. `schemaVersion` versions the rule vocabulary and semantics. `policyVersion` versions this repository's selections, thresholds and exceptions. Review policy changes in the PR and keep existing rule IDs stable when their meaning stays the same. [JSON Schema specification](https://json-schema.org/draft/2020-12/json-schema-core)

The policy describes required outcomes and review criteria. The [.NET tool manifest](../.config/dotnet-tools.json) pins the validator. The [repository governance workflow](../.github/workflows/repository-governance.yml) runs it alongside Main CI. ArchUnitNET checks compiled dependencies and cycles under ARCH-001 through ARCH-003. The LikeC4 check owns architecture model parity.

The separate [AVM-first check](../infra/README.md#avm-first) is a blocking Bicep verification rule. Its [scope](avm-first.json) identifies the reviewed deployment entry points. The generic JSON policy does not need a Bicep-specific rule type.

## Run and interpret the check

From the repository root, restore the pinned tool from NuGet.org using the [tool restore configuration](../.config/nuget-tools.config). Stage the candidate files before validating the Git index. Run native MSBuild evaluation only for build definitions you trust. [Restore local .NET tools](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-restore)

```powershell
dotnet tool restore --configfile .config/nuget-tools.config
dotnet tool run dotnet-governance-validator -- validate --policy governance/repository-policy.json --snapshot index --base HEAD --trust-msbuild --console --output-file TestResults/governance/report.json
```

GitHub Actions uses the same manifest and public feed. The job compares the pull request head to its merge base and uploads `repository-governance` with the JSON report. To enforce the result at merge, make **Validate repository governance** a required check and require the PR branch to be up to date with `main`. [Pinned NuGet package](https://www.nuget.org/packages/DotnetGovernanceValidator/1.2.0)

`GOV-003-REVIEW` applies to newly added projects and changes to the evaluated project-reference targets of existing production projects. Existing `*.Tests.csproj` project references are outside the review scope. When review is required, record the owner, reason and coverage impact in the PR. The check requires one human approver with repository write access who is someone other than the PR author. That reviewer approves the current PR head with `GOV-003-REVIEW: approved` on its own line. The workflow rechecks when the review is submitted, edited or dismissed. If `main` is unprotected and the check is optional, an authorized maintainer can merge while this check is failing.

Exit code 0 means no blocking findings. Exit code 1 means an error-level violation or pending review. Exit code 2 means the validator could not complete its evaluation. The report lists each rule's outcome, including warnings and rules with no relevant changes.

## What the repository applies

| Catalogue rule | Policy coverage |
| --- | --- |
| GOV-001 | Production source placement and semantic placement of EF contexts, migrations and snapshots. |
| GOV-002 | Review the ownership reason for product Shared code. |
| GOV-003 | Solution entry point, membership and production-to-test project references. LikeC4 parity stays with VER-001. |
| GOV-004 | Test project roles and paths, API test-kind and support folders, executable xUnit case placement, and the contributor guidance link. |
| GOV-005 | Living specifications, feature IDs, model ownership and verification sections. The shared runbook directory is outside feature discovery. Requirements and formal semantics stay with the feature and its existing verification. |
| GOV-006 | Forbidden tracked PR records and disposable outputs. Maintained model, Bicep and visualization inputs stay in Git. |
| GOV-007 | Portable filesystem references in tracked inputs and documentation. |
| GOV-008 | Repository boundaries, tracked inputs, local Markdown targets, formal manifest paths and reproducible external tools. |
| GOV-009 | Review the provenance and portability of required agent skills and how their guidance interacts with repository policy. |

Use `GOV-004-PROJECTS` in the [policy](repository-policy.json) to choose the test project for a change. The validator checks the project path for every `*.Tests.csproj`. Reviewers check that tests, fixtures and runner configuration belong to the owning suite. Review any new test project and update the policy in the same PR. `GOV-004-GUIDANCE` checks that `AGENTS.md` directs contributors to this rule.

## Paths and scope

- Evaluate the Git tree that would be reviewed, typically the candidate commit or staged tree. Files include checked-in files and symlink entries. Directories are inferred from tracked descendants. Ignored output and unstaged scratch files are outside that inventory. The working-tree audit below included nonignored pending files to cover this change before commit.
- All scope and parameter paths are relative to the Git root. Use forward slashes, no trailing slash, and exact case on every platform. `.` selects the repository root. Reject empty, absolute, drive-qualified, backslash-separated or unnormalised policy paths. Relative references *inside content* may use `..` when resolution stays inside the repository.
- Globs match complete paths. `*` matches zero or more characters within one segment, `?` matches one character within one segment, and a segment consisting of `**` matches zero or more complete segments. For example, `engineering/*/verification.md` finds immediate feature specifications and `**/pr-review.md` includes the root filename. Dot-prefixed segments are ordinary names. Bracket classes, braces, negation, escapes, and `**` inside a segment are unsupported.
- A scope takes the union of `include`, subtracts `exclude`, filters to its `kind`, then applies any declaration selector. An exclusion applies only to its own rule. `declaration` selects a C# file when any declaration is transitively assignable to a listed type or carries a listed attribute, including derived attributes. These are resolved type identities. Unresolved declarations require an explicit evaluation error.
- `onEmpty` controls the result when no items match after filters. Use `error` for required coverage, `warning` for a scope worth investigating, and `ignore` for optional content. A nonempty scope with a missing required file or relation is a rule violation. An unresolved semantic model, unreadable input or unsupported reference extractor is an evaluation error. Such errors remain visible regardless of `onEmpty`. A `review` rule remains pending where no assessment has been recorded.

## Rule types

| Type | Meaning |
| --- | --- |
| `allowed-paths`, `forbidden-paths` | Each scoped path must match at least one allow pattern or none of the prohibit patterns, respectively. Allow patterns grant permission within that rule and do not require a matching path to exist. |
| `required-paths` | Require the named root-relative files and directories when the directory scope matches. Use `.` for a repository-wide presence check. |
| `required-children`, `required-siblings` | Require each named immediate file or directory under the scoped directory or beside the scoped file, respectively. Names are literal and kind matters. |
| `name-pattern` | Match the entry's entire basename against an ECMAScript regular expression. If specified, `uniqueCapture` is a one-based capture group that must be populated and distinct across the rule's matched entries. Comparisons are case-sensitive. |
| `parent-child` | Each scoped entry must have a direct parent or a strict ancestor matching at least one allowed parent glob. |
| `dependency-policy` | A project-reference edge runs from the referencing project to the referenced project. A solution-project edge runs from the solution to its member project. Select incoming or outgoing edges for each scoped file. `allow-only` permits only matching counterparts, `prohibit` forbids matching counterparts, and `require` requires at least one matching counterpart per item. These rules describe local project relationships. |
| `file-content` | Every required regex must match and every prohibited regex must be absent. Match against UTF-8 text with newline normalization, case sensitivity and ECMAScript multiline semantics. The default `full-text` region uses the whole file. `markdown-headings` uses each actual parsed heading as a line of hash markers followed by its visible title. Fenced examples are excluded. Completeness and accuracy of sections remain review obligations. |
| `reference-validation` | Local references extracted by the named profiles must resolve to exact-case repository targets. With `requireAnchors`, Markdown heading fragments must also exist. |
| `repository-boundary` | `portable-literal` disallows machine-specific absolute filesystem input literals, including drive, UNC, WSL mount, home and `file:` paths. `inside-root` requires a resolved local input and any symlink chain to remain under the checkout. `tracked-target` requires the canonical file or directory to exist in the Git inventory. |
| `review` | State criteria for a human review with the declared severity. Record the evidence in the PR. A tool can select relevant files and surface the criteria. It needs review evidence to conclude compliance. |

Unless a rule requires a dependency, having no edges for a matched file is valid. Reference rules apply only to the reference kinds their profiles extract. They do not turn every string or command argument into a dependency. Validate regex syntax and capture indices along with the schema before evaluating repository content.

### Reference profiles

| Profile | Local inputs and resolution base |
| --- | --- |
| `markdown-links` | Markdown link and image destinations, including defined reference links, relative to their document. An empty path with a fragment targets the document itself. Decode URI escapes before containment checks. Use GitHub heading anchors and their duplicate suffixes. HTTPS and other external URLs and repository-hosted generated-site URLs are outside local link checks. |
| `solution-entries` | Project entries relative to the containing solution. |
| `project-items` | Evaluated repository-owned project references, explicit local imports, and file input items relative to their effective project or import declaration. Respect MSBuild evaluation for globs and conditions. SDK, NuGet and runtime locations must be distinguishable from declared repository inputs. |
| `workflow-local-inputs` | Repository-local action paths and statically named checked-in inputs in workflow steps. Resolve from the declared working directory or workspace under the workflow's path semantics. Output destinations, generated inputs with a declared producer and runtime values are tracked separately from checked-in inputs. |
| `script-file-inputs` | Statically determinable local input operands in scripts, such as a script-relative import or a literal file joined to `$PSScriptRoot`. Use the source or declared working directory as appropriate. Paths supplied dynamically and external tools with declared setup are review items. |
| `structured-file-inputs` | Read fields selected by the rule's `bindings`. Use JSON Pointer escaping with a `*` segment for object members or array entries. The default `value` selects string values. `key` selects matched object keys. Selectors can be absent or point to a different shape when a scope covers more than one document format. Validate mandatory format fields through their own verification. Resolve from the Git root, containing file or the root-relative directory selected by `basePointer`. A matched input with an invalid or missing declared base is an error. |

Lexical path terms in explanatory prose, examples carrying an explicitly configured output root, URLs, and container-internal paths in mount declarations are distinct from required host filesystem inputs. The repository-boundary rule is about the input identified by its reference profile. Ambiguous static reference bases must be reported for review or as evaluation errors when the profile promises a determinate target.

## Precedence and exceptions

All applicable rules are evaluated independently. Rule order has no effect. If a positive requirement and a prohibition conflict, the allow rule grants no override. Report every applicable violation and resolve the contradictory policy. Severity controls the outcome of that rule and does not determine precedence.

An exception applies to one existing `ruleId` and one exact diagnostic `path`. When the diagnostic has a repository-relative counterpart such as a missing child or dependency destination, its `relatedPath` must also match exactly. An exception suppresses the matching rule and path tuple and retains its justification for review. Malformed policy, unknown scopes and empty required scopes cannot be waived. If `expiresOn` is present, the exception stops applying at 00:00 UTC on that date. Emit a warning for expired or unused exceptions and use the rule's original severity for an unwaived finding. Exceptions are separate from deliberate scope exclusions.

In addition to JSON Schema validation, reject duplicate rule or exception IDs, duplicate exception keys for the same rule and target, unknown exception rules, unsupported glob syntax, invalid regexes, invalid date values and incompatible profile bindings. Validate dates with format assertions enabled. JSON Schema `uniqueItems` checks whole values and does not enforce ID uniqueness across distinct objects. Pending or unsupported evaluations are visible outcomes, never proof of compliance.

## Examples

- [Compliant configuration](examples/compliant.json) is schema-valid. For the example inventory, assume `specs/billing/` contains both specification files, `tools/export/` contains `index.md` and `config.json`, and `apps/Store/Store.csproj` only references `libraries/Common/Common.csproj`. On 2026-12-07 the narrowly excepted `legacy/retained.trx` may exist. Removing `tools/export/config.json` or adding `other/run.trx` creates a repository violation without making the configuration schema-invalid.
- [Noncompliant configuration](examples/noncompliant.json) is intentionally schema-invalid. It uses a machine path for scope, a parent-relative child name, an unsupported parameter and an impossible expiration date.

## Baseline review

The baseline is `81ed329` plus the current architecture fitness changes. The audit found no structural violations in the three solution projects and two evaluated project references, five feature specifications, API and test paths, or tracked formal model inputs. All 29 declared manifest paths resolved. The pinned Lychee version reported 296 successful local link checks and zero errors. The checked-in visualization and Bicep documentation are intentional deliverables. Ignored local reports under `TestResults/` are outside the policy inventory.

- **GOV-008-EXTERNAL / GOV-009 warning.** The verification-governance tooling link uses mutable upstream `main`, and the local runbook does not pin a supported checkout or give acquisition steps. [Local verification](../engineering/verification/README.md)
- **GOV-009 warning.** The visualization runbook names a pinned `pstack-statechart` revision but gives no upstream link for obtaining that revision. The offline report is present in the checkout. [Visualization rebuild](../engineering/PROD-04-reliable-product-update-event-publication/models/visualization/README.md#rebuild)
- **GOV-009 review.** `bicep-docs` is named without an upstream link. The repository provides a pinned Bicep CLI version and a native generation command, so the documentation workflow has a direct repository entry point. [Agent instructions](../AGENTS.md)

The audit did not execute a policy engine. Semantic C# declarations were inspected for the existing cases. General script and workflow operand extraction, checkout-boundary enforcement and future review decisions remain unexecuted.
