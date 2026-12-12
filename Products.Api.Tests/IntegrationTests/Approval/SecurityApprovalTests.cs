using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed class SecurityApprovalTests : ProductAuthenticationTest
{
    private const string Products = "/api/products";
    private const string ProposalName = "Controlled unpublished product 67492";
    private const string PrincipalsSection = "Authentication:ApiKey:Principals";
    private readonly string approverKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task Denied_approval_operations_leave_submission_and_catalogue_unchanged()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateApprovalFactory(
            [new("maker", false, ApiKey), new("other-editor", null, KeyB), new("reviewer", true, approverKey)], [Digest(OtherKey)]);
        using var maker = Client(factory, ApiKey);
        using var otherEditor = Client(factory, KeyB);
        using var legacy = Client(factory, OtherKey);
        using var reviewer = Client(factory, approverKey);
        using var anonymous = factory.CreateClient();
        var proposal = await SubmitAsync(maker, cancellationToken);

        using var anonymousJson = new StringContent("{", Encoding.UTF8, "application/json");
        using var anonymousDecision = await anonymous.PostAsync($"{proposal.Path}/reject", anonymousJson, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDecision.StatusCode);
        Assert.Equal("ApiKey", Assert.Single(anonymousDecision.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(await anonymousDecision.Content.ReadAsStringAsync(cancellationToken));

        using var unauthorizedJson = new StringContent("{", Encoding.UTF8, "application/json");
        using var wrongRoleDecision = await otherEditor.PostAsync($"{proposal.Path}/reject", unauthorizedJson, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRoleDecision.StatusCode);
        using var wrongRoleApproval = await otherEditor.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRoleApproval.StatusCode);

        using var legacyDecision = await legacy.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyDecision.StatusCode);
        using var legacySubmission = await legacy.PostAsJsonAsync(Products, new { name = ProposalName, price = 3.75m }, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacySubmission.StatusCode);
        using var legacyOrdinaryCreation = await legacy.PostAsJsonAsync(Products, new { name = "Ordinary item", price = 3.75m }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, legacyOrdinaryCreation.StatusCode);

        using var legacyStatus = await legacy.GetAsync(proposal.Path, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyStatus.StatusCode);
        using var otherStatus = await otherEditor.GetAsync(proposal.Path, cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, otherStatus.StatusCode);
        Assert.DoesNotContain(ProposalName, await otherStatus.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        using var unrelatedRevision = await otherEditor.PostAsJsonAsync($"{proposal.Path}/revisions",
            new { name = "Replacement", price = 3.75m }, cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unrelatedRevision.StatusCode);

        using var hiddenProduct = await otherEditor.GetAsync($"{Products}/{proposal.ProductId}", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, hiddenProduct.StatusCode);
        using var hiddenBulkTarget = await legacy.PutAsJsonAsync($"{Products}/bulk", new
        {
            updates = new[] { new { id = proposal.ProductId, name = "Replacement", price = 3.75m, expectedVersion = "\"unrelated\"" } }
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, hiddenBulkTarget.StatusCode);
        Assert.DoesNotContain(ProposalName, await hiddenBulkTarget.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

        using var ownerStatus = await maker.GetAsync(proposal.Path, cancellationToken);
        using var reviewerStatus = await reviewer.GetAsync(proposal.Path, cancellationToken);
        foreach (var response in new[] { ownerStatus, reviewerStatus })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            var status = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            Assert.Equal(ProposalName, status.GetProperty("name").GetString());
            Assert.Equal(3.75m, status.GetProperty("price").GetDecimal());
            Assert.Equal("Pending", status.GetProperty("status").GetString(), ignoreCase: true);
        }
        await AssertNoUpdateEventsAsync(cancellationToken);
    }

    [Fact]
    public async Task Rotating_a_makers_key_preserves_the_self_approval_restriction()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Submission proposal;
        await using (var original = CreateApprovalFactory([new("maker", true, ApiKey)], []))
        {
            using var maker = Client(original, ApiKey);
            proposal = await SubmitAsync(maker, cancellationToken);
        }

        await using var rotated = CreateApprovalFactory([new("Maker", true, KeyB), new("independent-reviewer", true, approverKey)], []);
        using var retiredCredential = Client(rotated, ApiKey);
        using var rotatedCredential = Client(rotated, KeyB);
        using var independentApprover = Client(rotated, approverKey);
        using var retired = await retiredCredential.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, retired.StatusCode);
        using var ownerStatus = await rotatedCredential.GetAsync(proposal.Path, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, ownerStatus.StatusCode);
        using var selfApproval = await rotatedCredential.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, selfApproval.StatusCode);
        await AssertNoUpdateEventsAsync(cancellationToken);

        using var approved = await independentApprover.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        using var active = await rotatedCredential.GetAsync($"{Products}/{proposal.ProductId}", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, active.StatusCode);
    }

    [Fact]
    public async Task Decision_diagnostics_exclude_proposed_payload_rejection_reason_and_credentials()
    {
        const string reason = "Private exception details 10592";
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver(captureMessages: true);
        await using var factory = CreateApprovalFactory([new("maker", false, ApiKey), new("reviewer", true, approverKey)], [],
            observer.Configure);
        using var maker = Client(factory, ApiKey);
        using var reviewer = Client(factory, approverKey);
        var proposal = await SubmitAsync(maker, cancellationToken);

        using var rejection = await reviewer.PostAsJsonAsync($"{proposal.Path}/reject", new { reason }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, rejection.StatusCode);
        using var ownerStatus = await maker.GetAsync(proposal.Path, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, ownerStatus.StatusCode);
        Assert.Contains(reason, await ownerStatus.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

        Assert.Contains(observer.Messages, message => message.Equals($"SubmissionId={proposal.SubmissionId}", StringComparison.OrdinalIgnoreCase));
        foreach (var sensitive in new[] { ProposalName, reason, ApiKey, approverKey, Digest(ApiKey), Digest(approverKey) })
        {
            Assert.DoesNotContain(observer.Messages, message => message.Contains(sensitive, StringComparison.Ordinal));
        }
        await AssertNoUpdateEventsAsync(cancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assigning_one_key_to_multiple_identities_fails_closed_at_startup(bool includeLegacyKey)
    {
        Principal[] principals = includeLegacyKey ? [new("reviewer", true, ApiKey)]
            : [new("maker", false, ApiKey), new("reviewer", true, ApiKey)];
        string[] legacyHashes = includeLegacyKey ? [Digest(ApiKey)] : [];
        await using var factory = CreateApprovalFactory(principals, legacyHashes);

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Equal("ApiKey", error.OptionsName);
        Assert.DoesNotContain(ApiKey, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Digest(ApiKey), error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_named_key_hash_fails_closed_at_startup()
    {
        const string malformedHash = "invalid-named-credential-format";
        await using var factory = CreateApprovalFactory([new("maker", false, ApiKey, malformedHash)], []);

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Equal("ApiKey", error.OptionsName);
        Assert.DoesNotContain(malformedHash, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Products:Approval", "Controlled")]
    [InlineData("Products:Approval:NamePrefixes", "Controlled")]
    [InlineData("Products:Approval:ProductIds", "1511")]
    [InlineData("Products:Approval:ProductId:0", "unrecognized-selector")]
    [InlineData("Products:Approval:ProductIds:0", "invalid-indexed-product-id")]
    [InlineData("Products:Approval:ProductIds:0", "-42626")]
    [InlineData("Products:Approval:NamePrefixes:0", " untrimmed-prefix ")]
    public Task Malformed_local_approval_policy_fails_closed_at_startup(string setting, string value) =>
        AssertInvalidLocalPolicyAsync(new Dictionary<string, string?> { [setting] = value }, value);

    [Theory]
    [InlineData("ProductIds", "1511")]
    [InlineData("NamePrefixes", "Controlled")]
    public Task Scalar_selector_overrides_are_rejected_even_when_valid_indexed_values_exist(string selector, string child)
    {
        var setting = $"Products:Approval:{selector}";
        const string invalidOverride = "private-malformed-override";
        return AssertInvalidLocalPolicyAsync(new Dictionary<string, string?>
        {
            [setting] = invalidOverride,
            [$"{setting}:0"] = child
        }, invalidOverride);
    }

    private async Task AssertInvalidLocalPolicyAsync(Dictionary<string, string?> settings, string value)
    {
        await using var factory = CreateFactory([], customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(settings)));

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Equal("ApprovalEligibility", error.OptionsType.Name);
        Assert.DoesNotContain(value, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Id", ".invalid-leading-actor", "actor identifiers")]
    [InlineData("Id", "actor with spaces", "actor identifiers")]
    [InlineData("CanApprove", "unrecognized-role", "Boolean")]
    public Task Malformed_local_principal_configuration_fails_closed_at_startup(string field, string value, string detail) =>
        AssertInvalidPrincipalFieldAsync(field, value, detail);

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public Task Actor_identifiers_outside_length_bounds_are_rejected(int length) =>
        AssertInvalidPrincipalFieldAsync("Id", new string('x', length), "actor identifiers");

    private Task AssertInvalidPrincipalFieldAsync(string field, string value, string detail) =>
        AssertInvalidPrincipalConfigurationAsync(new Dictionary<string, string?>
        {
            [$"{PrincipalsSection}:0:Id"] = "maker",
            [$"{PrincipalsSection}:0:KeyHashes:0"] = Digest(ApiKey),
            [$"{PrincipalsSection}:0:{field}"] = value
        }, detail, value);

    [Theory]
    [InlineData("", true, true, "principals as a collection")]
    [InlineData(":0:KeyHashes", true, true, "at least one key hash")]
    [InlineData(":0:KeyHashes", false, false, "at least one key hash")]
    public Task Malformed_principal_collections_fail_closed_at_startup(string suffix, bool scalar, bool indexedHash, string detail)
    {
        const string invalidOverride = "private-malformed-credential-override";
        var settings = new Dictionary<string, string?>
        {
            [$"{PrincipalsSection}:0:Id"] = "maker",
            [$"{PrincipalsSection}:0:CanApprove"] = "true"
        };
        if (scalar)
        {
            settings[PrincipalsSection + suffix] = invalidOverride;
        }
        if (indexedHash)
        {
            settings[$"{PrincipalsSection}:0:KeyHashes:0"] = Digest(ApiKey);
        }
        return AssertInvalidPrincipalConfigurationAsync(settings, detail, invalidOverride);
    }

    private async Task AssertInvalidPrincipalConfigurationAsync(Dictionary<string, string?> settings, string detail, string value)
    {
        await using var factory = CreateFactory([], customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings)));

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Equal("ApiKey", error.OptionsName);
        Assert.Contains(detail, Assert.Single(error.Failures), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Digest(ApiKey), error.ToString(), StringComparison.Ordinal);
        if (value.Length != 0)
        {
            Assert.DoesNotContain(value, error.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Hosted_configuration_replaces_local_policy_and_principals_but_preserves_legacy_access()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var hosted = JsonSerializer.Serialize(new
        {
            Eligibility = new { NamePrefixes = new[] { "Controlled" } },
            Principals = new object[]
            {
                new { Id = "maker", KeyHashes = new[] { Digest(ApiKey) } },
                new { Id = "reviewer", KeyHashes = new[] { Digest(approverKey) }, CanApprove = true }
            }
        });
        await using var factory = CreateFactory([Digest(OtherKey)], customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:ProductApproval"] = hosted,
                    ["Products:Approval:NamePrefixes:0"] = "Development",
                    ["Authentication:ApiKey:Principals:0:Id"] = "local-editor",
                    ["Authentication:ApiKey:Principals:0:KeyHashes:0"] = Digest(KeyB)
                })));
        using var maker = Client(factory, ApiKey);
        using var reviewer = Client(factory, approverKey);
        using var obsoleteLocalPrincipal = Client(factory, KeyB);
        using var legacy = Client(factory, OtherKey);

        var proposal = await SubmitAsync(maker, cancellationToken);
        using var localPrincipalStatus = await obsoleteLocalPrincipal.GetAsync(proposal.Path, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, localPrincipalStatus.StatusCode);
        using var legacyOrdinaryCreation = await legacy.PostAsJsonAsync(Products,
            new { name = "Development sample", price = 3.75m }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, legacyOrdinaryCreation.StatusCode);
        using var decision = await reviewer.PostAsync($"{proposal.Path}/approve", null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("null", false)]
    [InlineData("[]", false)]
    [InlineData("{\"ProductIds\":null}", false)]
    [InlineData("{\"ProductIds\":[\"private-selector-value\"]}", false)]
    [InlineData("{\"NamePrefixes\":[10]}", false)]
    [InlineData("{\"ProductId\":[\"private-selector-value\"]}", false)]
    [InlineData("{}", true)]
    public async Task Malformed_hosted_configuration_fails_closed_without_logging_configured_credentials(string? eligibility,
        bool includeUnknownRootMember)
    {
        var secret = Digest(ApiKey);
        var principals = $$"""{"Id":"maker","KeyHashes":["{{secret}}"]}""";
        var extraSetting = includeUnknownRootMember ? ",\"Unexpected\":\"private-selector-value\"" : "";
        var malformed = eligibility is null
            ? $$"""{"Principals":[{{principals}}"""
            : $$"""{"Eligibility":{{eligibility}},"Principals":[{{principals}}]{{extraSetting}}}""";
        var observer = new RequestObserver(captureMessages: true);
        await using var factory = CreateFactory([], observer.Configure, customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:ProductApproval"] = malformed })));

        var failure = Record.Exception(() => factory.CreateClient());
        Assert.NotNull(failure);
        IReadOnlyList<Exception> errors = failure is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions
            : [failure];
        Assert.NotEmpty(errors);
        Assert.All(errors, error =>
        {
            var validation = Assert.IsType<OptionsValidationException>(error);
            Assert.Equal("ProductApprovalConfiguration", validation.OptionsType.Name);
            Assert.Contains("hosted product approval configuration", Assert.Single(validation.Failures), StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain(secret, failure.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(observer.Messages, message => message.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain("private-selector-value", failure.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(observer.Messages, message => message.Contains("private-selector-value", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hosted_product_id_selection_keeps_existing_values_active_until_approval()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Product seeded;
        await using (var original = CreateFactory())
        {
            _ = original.Server;
            await using var connection = await OpenDatabaseAsync(cancellationToken);
            seeded = await SeedProductAsync(connection, cancellationToken);
        }

        var maximumLengthActorId = "9.Editor_Desk-West@Catalogue".PadRight(100, 'x');
        var hosted = JsonSerializer.Serialize(new
        {
            Eligibility = new { ProductIds = new[] { seeded.Id } },
            Principals = new[] { new { Id = maximumLengthActorId, KeyHashes = new[] { Digest(ApiKey) } } }
        });
        await using var factory = CreateFactory([Digest(OtherKey)], customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:ProductApproval"] = hosted })));
        using var maker = Client(factory, ApiKey);
        using var legacy = Client(factory, OtherKey);
        var url = $"{Products}/{seeded.Id}";
        using var before = await legacy.GetAsync(url, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var activeTag = before.Headers.ETag;
        Assert.NotNull(activeTag);
        var replacement = new { name = "Replacement", price = 3.75m };
        using var unnamedUpdate = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(replacement) };
        unnamedUpdate.Headers.IfMatch.Add(activeTag);
        using var forbidden = await legacy.SendAsync(unnamedUpdate, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var namedUpdate = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(replacement) };
        namedUpdate.Headers.IfMatch.Add(activeTag);
        using var pending = await maker.SendAsync(namedUpdate, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
        var submission = await pending.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Assert.Equal("pending", submission.GetProperty("status").GetString());
        Assert.Equal(seeded.Id, submission.GetProperty("productId").GetInt32());
        Assert.Equal(maximumLengthActorId.ToLowerInvariant(), submission.GetProperty("submittedBy").GetString());

        using var after = await legacy.GetAsync(url, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal(activeTag, after.Headers.ETag);
        Assert.Equal(seeded, await after.Content.ReadFromJsonAsync<Product>(cancellationToken));
        await AssertNoUpdateEventsAsync(cancellationToken);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"ProductIds\":[],\"NamePrefixes\":[]}")]
    public async Task Empty_hosted_selectors_and_principals_keep_legacy_creation_available(string eligibility)
    {
        var hosted = $$"""{"Eligibility":{{eligibility}},"Principals":[]}""";
        await using var factory = CreateFactory([Digest(ApiKey)], customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:ProductApproval"] = hosted })));
        using var legacy = CreateAuthenticatedClient(factory);
        using var created = await legacy.PostAsJsonAsync(Products, new { name = ProposalName, price = 3.75m },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    private WebApplicationFactory<Program> CreateApprovalFactory(Principal[] principals, string[] legacyHashes,
        Action<ILoggingBuilder>? configureLogging = null)
    {
        var settings = new Dictionary<string, string?> { ["Products:Approval:NamePrefixes:0"] = "Controlled" };
        for (var index = 0; index < principals.Length; index++)
        {
            var principal = principals[index];
            var section = $"{PrincipalsSection}:{index}";
            settings[$"{section}:Id"] = principal.Id;
            if (principal.CanApprove.HasValue)
            {
                settings[$"{section}:CanApprove"] = principal.CanApprove.Value.ToString();
            }
            settings[$"{section}:KeyHashes:0"] = principal.HashOverride ?? Digest(principal.Key);
        }

        return CreateFactory(legacyHashes, configureLogging, customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings)));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, string key)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", key);
        return client;
    }

    private static async Task<Submission> SubmitAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var accepted = await client.PostAsJsonAsync(Products, new { name = ProposalName, price = 3.75m }, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var body = await accepted.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return new Submission(body.GetProperty("productId").GetInt32(), body.GetProperty("submissionId").ToString());
    }

    private async Task AssertNoUpdateEventsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT count(*) FROM "ProductUpdateOutbox" """;
        Assert.Equal(0L, await command.ExecuteScalarAsync(cancellationToken));
    }

    private sealed record Principal(string Id, bool? CanApprove, string Key, string? HashOverride = null);

    private sealed record Submission(int ProductId, string SubmissionId)
    {
        public string Path => $"{Products}/{ProductId}/approvals/{SubmissionId}";
    }
}
