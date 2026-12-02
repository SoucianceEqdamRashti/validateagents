# Coverage policy promotion review

The existing candidate retains all 51 prior settings. The critical risk profile remains four-way combinations, 20,000 successful property evaluations, and a 95% mutation target. No keys are removed, renamed, or moved. The schema version changes from 1 to 2, and the candidate resets approval to pending.

Candidate SHA-256 `f693c91c9062316f7f5034dcc41da0f1f526c9bf65911683bee878eda5e3f599`. The original v1 policy and all 16 previously pinned inputs matched their recorded hashes before migration.

## Added settings requiring approval

### requirementsQuality

- `requirementsQuality.preferredNotation = "EARS"`
- `requirementsQuality.requireStableIds = true`
- `requirementsQuality.requireObservableResponses = true`
- `requirementsQuality.requireStructuredEarsClauses = true`
- `requirementsQuality.requireRiskClassification = true`
- `requirementsQuality.requireAcceptanceCriteria = true`
- `requirementsQuality.requireResolvedCriticalAmbiguities = true`
- `requirementsQuality.requireSchemaValidation = true`
- `requirementsQuality.requireSemanticValidation = true`
- `requirementsQuality.requireUniqueIdentifiers = true`
- `requirementsQuality.requireValidCrossReferences = true`
- `requirementsQuality.requireFormalVerificationApplicabilityAssessment = true`
- `requirementsQuality.requirePropertyIntentForModelCandidates = true`
- `requirementsQuality.requireRequirementsChangeTracking = true`
- `requirementsQuality.requireDownstreamImpactAssessment = true`

### formalModeling

- `formalModeling.preferredLanguage = "quint"`
- `formalModeling.supportedLanguages = ["quint", "tla"]`
- `formalModeling.allowNativeTla = true`
- `formalModeling.requireLiterateSpecification = true`
- `formalModeling.requireRequirementTraceability = true`
- `formalModeling.requireDocumentedStateOwnership = true`
- `formalModeling.requireDocumentedAtomicity = true`
- `formalModeling.requireDocumentedBounds = true`
- `formalModeling.requireDocumentedAssumptions = true`
- `formalModeling.requireDocumentedAbstractions = true`
- `formalModeling.requireDocumentedFailureSemantics = true`
- `formalModeling.requireIndependentProperties = true`
- `formalModeling.requireDeterministicExtraction = true`
- `formalModeling.requireModelManifest = true`
- `formalModeling.requireGeneratedArtifactConsistency = true`

### formalVerification

- `formalVerification.requireDocumentedVerificationBackend = true`
- `formalVerification.requireModelTypeCheckingWhenSupported = true`
- `formalVerification.requireModelChecking = true`
- `formalVerification.allowSimulationAsSubstituteForModelChecking = false`
- `formalVerification.requireModelMutationBaselineIsolation = true`
- `formalVerification.requireSurvivingModelMutationClassification = true`
- `formalVerification.requireDocumentedVerificationLimitations = true`
- `formalVerification.requireReproducibleVerificationCommands = true`

### testDesign

- `testDesign.requireTestSelectionRationale = true`
- `testDesign.requireRiskBasedTestSelection = true`
- `testDesign.requireRequirementTraceability = true`
- `testDesign.requirePropertyGeneratorDefinitions = true`
- `testDesign.requireMutationTestingObligations = true`
- `testDesign.requireDeterministicCoverageMeasurement = true`
- `testDesign.allowArbitraryTestCountTargets = false`

### modelBasedTesting

- `modelBasedTesting.applicability = "risk-based"`
- `modelBasedTesting.requireTraceability = true`
- `modelBasedTesting.requireDocumentedActionMappings = true`
- `modelBasedTesting.requireDocumentedStateMappings = true`
- `modelBasedTesting.requireReproducibleTraces = true`
- `modelBasedTesting.requireIndependentAssertions = true`
- `modelBasedTesting.requireApplicableCounterexampleReplay = true`
- `modelBasedTesting.requireTraceReplayFeasibilityAssessment = true`
- `modelBasedTesting.requireDocumentedUnmappedActions = true`
- `modelBasedTesting.requireDocumentedUnobservableState = true`
- `modelBasedTesting.requireTraceSourceRevision = true`
- `modelBasedTesting.preferPortableTraceFormats = true`
- `modelBasedTesting.allowUnverifiedTraceReplayClaims = false`

### concurrencyTesting

- `concurrencyTesting.applicability = "risk-based"`
- `concurrencyTesting.requireSharedStateAnalysis = true`
- `concurrencyTesting.requireAtomicityAssessment = true`
- `concurrencyTesting.requireCriticalRaceCoverage = true`
- `concurrencyTesting.requireRelevantInterleavingCoverage = true`
- `concurrencyTesting.requireDeterministicRegressionSchedules = true`
- `concurrencyTesting.preferDeterministicScheduling = true`
- `concurrencyTesting.requireReproducibleRandomizedSchedules = true`
- `concurrencyTesting.allowTimingOnlySynchronization = false`
- `concurrencyTesting.requireConcurrencyFailureEvidence = true`
- `concurrencyTesting.requireProtectedSideEffectAssertions = true`

### implementationVerification

- `implementationVerification.requirePropertyIterationEvidence = true`
- `implementationVerification.requireExecutableTestTraceability = true`
- `implementationVerification.requireApplicableModelTraceReplay = true`
- `implementationVerification.requireSurvivingMutationClassification = true`

### evidence

- `evidence.requireSchemaValidation = true`
- `evidence.requireArtifactRevision = true`
- `evidence.requireProducerIdentification = true`
- `evidence.requireInputArtifactHashes = true`
- `evidence.requireCoveragePolicyHash = true`
- `evidence.requireToolVersions = true`
- `evidence.requireExecutionCommands = true`
- `evidence.requireExecutionResults = true`
- `evidence.requireExecutionEvidence = true`
- `evidence.requireMandatoryInputDependencies = true`
- `evidence.requireDocumentedAssumptions = true`
- `evidence.requireDocumentedLimitations = true`
- `evidence.requireDocumentedExclusions = true`
- `evidence.rejectStaleEvidence = true`
- `evidence.rejectUnresolvedInputReferences = true`
- `evidence.rejectMissingMandatoryDependencies = true`
- `evidence.allowUnexecutedVerificationClaims = false`
- `evidence.hashAlgorithm = "SHA-256"`
- `evidence.pathFormat = "project-relative"`

### execution

- `execution.allowSilentRequirementWeakening = false`
- `execution.allowSilentInvariantWeakening = false`
- `execution.allowSilentAssertionWeakening = false`
- `execution.staleEvidenceStatus = "pending"`
- `execution.unapprovedPolicyStatus = "pending"`
- `execution.exhaustedBudgetStatus = "blocked"`
- `execution.requireValidatedHandovers = true`
- `execution.requireApprovedPolicyForGateCompliance = true`

