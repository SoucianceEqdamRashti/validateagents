using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed class ProductUpdateTests(ITestOutputHelper output) : ProductAuthenticationTest
{
    [Fact]
    [Trait("Obligation", "UPD-MISSING")]
    public async Task Given_missing_target_When_put_is_valid_Then_no_product_is_created()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);

        foreach (var tags in new[] { Array.Empty<string>(), ["\"stale\""] })
        {
            using var response = await SendUpdateAsync(client, 1, ValidProduct, tags, cancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var missing = await client.GetAsync("/api/products/1", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl?.NoStore);
        Assert.Null(missing.Headers.ETag);
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
    }

    [Fact]
    [Trait("Obligation", "UPD-AUTH")]
    public async Task Given_denied_credentials_When_put_is_malformed_Then_challenge_precedes_protected_effects()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure);
        using var client = factory.CreateClient();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);

        foreach (var credentials in new[] { Array.Empty<string>(), [Token("non-hex64")], [OtherKey], [ApiKey, ApiKey] })
        {
            observer.StartRequest();
            using var response = await SendUpdateAsync(client, seeded.Id, """{"name":"""u8.ToArray(),
                ["invalid"], cancellationToken, credentials);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).ToString());
            Assert.Null(response.Content.Headers.ContentType);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            Assert.Equal(0, observer.Commands);
        }

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
    }

    [Fact]
    [Trait("Obligation", "UPD-VALID")]
    public async Task Given_data_at_the_bounds_When_put_runs_Then_only_valid_data_is_stored()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var tag = (await ReadAsync(client, seeded.Id, cancellationToken)).Tag;
        byte[][] malformed =
        [
            """{"price":0}"""u8.ToArray(),
            """{"name":null,"price":0}"""u8.ToArray(),
            """{"name":"  ","price":0}"""u8.ToArray(),
            ProductBody("\0", 0m),
            ProductBody(new string('a', 201), 0m),
            ProductBody($" {new string('a', 200)}", 0m),
            """{"name":"x"}"""u8.ToArray(),
            """{"name":"x","price":null}"""u8.ToArray(),
            ProductBody("x", -0.01m),
            """{"name":"x","price":79228162514264337593543950336}"""u8.ToArray(),
            """{"name":"""u8.ToArray()
        ];

        foreach (var body in malformed)
        {
            observer.StartRequest();
            using var response = await SendUpdateAsync(client, seeded.Id, body, [tag], cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, observer.Commands);
        }

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
        Assert.Equal(tag, (await ReadAsync(client, seeded.Id, cancellationToken)).Tag);

        foreach (var (name, price) in new[] { ("x", 0m), (new string('a', 200), decimal.MaxValue), (" x ", 1.20m) })
        {
            using var response = await SendUpdateAsync(
                client, seeded.Id, ProductBody(name, price), [tag], cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            var updated = await ReadAsync(client, seeded.Id, cancellationToken);
            Assert.Equal(new Product(seeded.Id, name.Trim(), price), updated.Product);
            Assert.NotEqual(tag, updated.Tag);
            tag = updated.Tag;
        }
    }

    [Fact]
    [Trait("Obligation", "UPD-TOKEN")]
    public async Task Given_conditional_headers_When_put_runs_Then_only_an_exact_strong_match_is_accepted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var foreign = await SeedProductAsync(connection, cancellationToken);
        var tag = (await ReadAsync(client, target.Id, cancellationToken)).Tag;
        var foreignTag = (await ReadAsync(client, foreign.Id, cancellationToken)).Tag;
        var before = await ReadProductStateAsync(connection, cancellationToken);
        (string[] Tags, int Status)[] rejected =
        [
            ([], 428),
            ([""], 400),
            ([", ,"], 400),
            (["invalid"], 400),
            (["*"], 400),
            ([$"*, {tag}"], 400),
            (["W/"], 400),
            ([$"W/{tag}"], 412),
            ([foreignTag], 412),
            ([$"{tag}, invalid"], 400),
            ([$"{tag}{foreignTag}"], 400),
            ([$"{tag}junk"], 400),
            ([$"w/{tag}, {tag}"], 400),
            ([$"W/ {tag}, {tag}"], 400),
            ([$"\"space inside\", {tag}"], 400),
            ([tag.ToUpperInvariant()], 412)
        ];
        Assert.NotEqual(tag.ToUpperInvariant(), tag);
        Assert.NotEqual(tag, foreignTag);

        using (var missingCondition = await SendUpdateAsync(client, target.Id, ValidProduct, [], cancellationToken))
        {
            Assert.Equal(428, (int)missingCondition.StatusCode);
            Assert.Equal("application/problem+json", missingCondition.Content.Headers.ContentType?.MediaType);
            var problem = await missingCondition.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            Assert.Contains("If-Match", problem.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        using (var wildcard = await SendUpdateAsync(client, target.Id, ValidProduct, ["*"], cancellationToken))
        {
            await AssertValidationProblemAsync(wildcard, "If-Match", "wildcard", cancellationToken);
        }

        using (var nulName = await SendUpdateAsync(client, target.Id, ProductBody("NUL\0name", 10m), [tag], cancellationToken))
        {
            await AssertValidationProblemAsync(nulName, "Name", "NUL", cancellationToken);
        }

        // HttpClient normalizes known header syntax. Exercise the exact values at the parsed HTTP boundary.
        foreach (var (tags, status) in rejected)
        {
            var actual = await SendParsedConditionAsync(factory.Server, target.Id, tags, cancellationToken);
            Assert.True(status == actual,
                $"If-Match [{string.Join("; ", tags)}]: expected {status}, received {actual}.");
        }

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
        Assert.Equal(tag, (await ReadAsync(client, target.Id, cancellationToken)).Tag);

        using (var response = await SendUpdateAsync(
                   client, target.Id, ValidProduct, [$"W/{tag}, {foreignTag}, \"quoted,comma\"", tag], cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        var updated = await ReadAsync(client, target.Id, cancellationToken);
        using var staleResponse = await SendUpdateAsync(client, target.Id, ValidProduct, [tag], cancellationToken);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleResponse.StatusCode);
        Assert.Equal(updated, await ReadAsync(client, target.Id, cancellationToken));

        var exactListStatus = await SendParsedConditionAsync(factory.Server, target.Id,
            [$"\t, , \"\", \"#~\u0080\u00ff\",\t{updated.Tag}\t,{updated.Tag}, ,"], cancellationToken);
        Assert.Equal(StatusCodes.Status204NoContent, exactListStatus);
        var afterExactList = await ReadAsync(client, target.Id, cancellationToken);
        Assert.Equal(updated.Product, afterExactList.Product);
        Assert.NotEqual(updated.Tag, afterExactList.Tag);
    }

    [Fact]
    [Trait("Obligation", "UPD-COMMIT")]
    public async Task Given_new_values_and_body_id_When_put_matches_Then_only_the_route_row_advances()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var other = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var initial = await ReadAsync(client, target.Id, cancellationToken);
        var otherSnapshot = await ReadAsync(client, other.Id, cancellationToken);
        var version = await VersionAsync(connection, target.Id, cancellationToken);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = other.Id,
            version = 5000,
            name = "  Updated Lamp  ",
            price = 42.125m
        });

        var tag = initial.Tag;
        for (var advance = 1; advance <= 2; advance++)
        {
            using var response = await SendUpdateAsync(client, target.Id, payload, [tag], cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(response.Headers.ETag);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(cancellationToken));

            var current = await ReadAsync(client, target.Id, cancellationToken);
            Assert.Equal(new Product(target.Id, "Updated Lamp", 42.125m), current.Product);
            Assert.NotEqual(tag, current.Tag);
            Assert.Equal(version + advance, await VersionAsync(connection, target.Id, cancellationToken));
            tag = current.Tag;
        }

        Assert.Equal(otherSnapshot, await ReadAsync(client, other.Id, cancellationToken));
        var after = await ReadProductStateAsync(connection, cancellationToken);
        Assert.Equal([new Product(target.Id, "Updated Lamp", 42.125m), other], after.Products);
        Assert.Equal((before.Sequence, before.SequenceCalled), (after.Sequence, after.SequenceCalled));
    }

    [Fact]
    [Trait("Obligation", "UPD-FAILURE")]
    public async Task Given_postgres_aborts_update_When_put_fails_Then_the_snapshot_and_version_remain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var initial = await ReadAsync(client, target.Id, cancellationToken);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION deny_test_update() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'test-write-abort';
            END;
            $$;
            CREATE TRIGGER deny_test_update AFTER UPDATE ON "Products"
                FOR EACH ROW EXECUTE FUNCTION deny_test_update();
            """, cancellationToken);

        using (var response = await SendUpdateAsync(client, target.Id, ValidProduct, [initial.Tag], cancellationToken))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.DoesNotContain("test-write-abort", await response.Content.ReadAsStringAsync(cancellationToken));
        }
        Assert.Equal(initial, await ReadAsync(client, target.Id, cancellationToken));
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);

        await ExecuteAsync(connection, """DROP TRIGGER deny_test_update ON "Products";""", cancellationToken);
        using var retry = await SendUpdateAsync(client, target.Id, ValidProduct, [initial.Tag], cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
    }

    [Fact]
    [Trait("Obligation", "UPD-MIGRATION")]
    public async Task Given_a_row_from_the_initial_schema_When_startup_migrates_Then_it_can_be_updated()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        await ExecuteAsync(connection,
            """
            CREATE TABLE "__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL PRIMARY KEY,
                "ProductVersion" character varying(32) NOT NULL
            );
            CREATE TABLE "Products" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Name" text NOT NULL,
                "Price" numeric NOT NULL
            );
            INSERT INTO "__EFMigrationsHistory" VALUES ('20261118221710_InitialProducts', '10.0.15');
            """, cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        var migrated = await ReadAsync(client, seeded.Id, cancellationToken);
        Assert.Equal(seeded, migrated.Product);
        Assert.Equal(1L, await VersionAsync(connection, seeded.Id, cancellationToken));

        using var response = await SendUpdateAsync(client, seeded.Id, ValidProduct, [migrated.Tag], cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var updated = await ReadAsync(client, seeded.Id, cancellationToken);
        Assert.Equal(new Product(seeded.Id, "Reading Lamp", 19.95m), updated.Product);
        Assert.NotEqual(migrated.Tag, updated.Tag);
        Assert.Equal(2L, await VersionAsync(connection, seeded.Id, cancellationToken));
    }

    [Fact]
    [Trait("Obligation", "UPD-RACE")]
    [Trait("Obligation", "UPD-REPLAY-CAS")]
    public async Task Given_two_writers_at_one_version_When_postgres_unblocks_Then_one_wins()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var other = await SeedProductAsync(connection, cancellationToken);
        var initial = await ReadAsync(client, target.Id, cancellationToken);
        var otherInitial = await ReadAsync(client, other.Id, cancellationToken);
        var version = await VersionAsync(connection, target.Id, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var writeA = new Product(target.Id, "first", 11.125m);
        var writeB = new Product(target.Id, "second", 22.250m);

        await ExecuteAsync(connection,
            """
            CREATE FUNCTION pause_first_test_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."Name" = 'first' THEN
                    PERFORM pg_advisory_xact_lock(3218765);
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER pause_first_test_writer BEFORE UPDATE ON "Products"
                FOR EACH ROW EXECUTE FUNCTION pause_first_test_writer();
            """, cancellationToken);
        var outcomes = await RunBlockedWritesAsync(client, writeA, initial.Tag, writeB, initial.Tag,
            cancellationToken, ordered: true);

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.PreconditionFailed], outcomes);
        var after = await ReadAsync(client, target.Id, cancellationToken);
        Assert.Equal(writeA, after.Product);
        Assert.NotEqual(initial.Tag, after.Tag);
        Assert.Equal(version + 1, await VersionAsync(connection, target.Id, cancellationToken));
        Assert.Equal(otherInitial, await ReadAsync(client, other.Id, cancellationToken));
        var storage = await ReadProductStateAsync(connection, cancellationToken);
        Assert.Equal([writeA, other], storage.Products);
        Assert.Equal((before.Sequence, before.SequenceCalled), (storage.Sequence, storage.SequenceCalled));
    }

    [Fact]
    [Trait("Obligation", "UPD-INDEPENDENT")]
    [Trait("Obligation", "P4-CAS-INDEPENDENT")]
    public async Task Given_two_products_at_the_same_version_When_writers_overlap_Then_both_commit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var targetA = await SeedProductAsync(connection, cancellationToken);
        var targetB = await SeedProductAsync(connection, cancellationToken);
        var initialA = await ReadAsync(client, targetA.Id, cancellationToken);
        var initialB = await ReadAsync(client, targetB.Id, cancellationToken);
        var version = await VersionAsync(connection, targetA.Id, cancellationToken);
        Assert.Equal(version, await VersionAsync(connection, targetB.Id, cancellationToken));
        Assert.NotEqual(initialA.Tag, initialB.Tag);
        var writeA = new Product(targetA.Id, "first", 11.125m);
        var writeB = new Product(targetB.Id, "second", 22.250m);

        var outcomes = await RunBlockedWritesAsync(client, writeA, initialA.Tag, writeB, initialB.Tag,
            cancellationToken);

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], outcomes);
        var afterA = await ReadAsync(client, targetA.Id, cancellationToken);
        var afterB = await ReadAsync(client, targetB.Id, cancellationToken);
        Assert.Equal(writeA, afterA.Product);
        Assert.Equal(writeB, afterB.Product);
        Assert.NotEqual(initialA.Tag, afterA.Tag);
        Assert.NotEqual(initialB.Tag, afterB.Tag);
        Assert.NotEqual(afterA.Tag, afterB.Tag);
        Assert.Equal(version + 1, await VersionAsync(connection, targetA.Id, cancellationToken));
        Assert.Equal(version + 1, await VersionAsync(connection, targetB.Id, cancellationToken));
        var events = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Equal(2, events.Count);
        Assert.All(events, updateEvent => Assert.NotEqual(Guid.Empty, updateEvent.EventId));
        Assert.NotEqual(events[0].EventId, events[1].EventId);
        var expectedEvents = new[] { writeA, writeB }.OrderBy(product => product.Id)
            .Select(product => (product.Id, version + 1, product.Name, product.Price));
        Assert.Equal(expectedEvents, events.Select(updateEvent =>
            (updateEvent.ProductId, updateEvent.ProductVersion, updateEvent.Name, updateEvent.Price)));
    }

    [Fact]
    [Trait("Obligation", "UPD-MATRIX")]
    [Trait("Obligation", "P4-MATRIX")]
    public async Task Given_all_four_factor_interactions_When_put_runs_Then_precedence_and_storage_match()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure);
        using var authenticated = CreateAuthenticatedClient(factory);
        using var anonymous = factory.CreateClient();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var other = await SeedProductAsync(connection, cancellationToken);
        var originalTag = (await ReadAsync(authenticated, target.Id, cancellationToken)).Tag;
        var foreignTag = (await ReadAsync(authenticated, other.Id, cancellationToken)).Tag;
        using (var step = await SendUpdateAsync(authenticated, target.Id, ValidProduct, [originalTag], cancellationToken))
            Assert.Equal(HttpStatusCode.NoContent, step.StatusCode);
        var currentVersion = await VersionAsync(connection, target.Id, cancellationToken);
        var previousOutbox = await ReadOutboxAsync(connection, cancellationToken);
        var seededEvent = Assert.Single(previousOutbox);
        Assert.Equal((target.Id, currentVersion, "Reading Lamp", 19.95m),
            (seededEvent.ProductId, seededEvent.ProductVersion, seededEvent.Name, seededEvent.Price));
        var eventIds = new HashSet<Guid> { seededEvent.EventId };

        var combinations = new HashSet<(bool Admitted, bool Valid, bool Exists, string TagKind)>();
        foreach (var admitted in new[] { false, true })
            foreach (var valid in new[] { false, true })
                foreach (var exists in new[] { false, true })
                {
                    var tagKinds = new[] { "current", "absent", "malformed", "wildcard", "weak", "stale", "foreign", "mixed" };
                    foreach (var kind in tagKinds)
                    {
                        var previous = await ReadAsync(authenticated, target.Id, cancellationToken);
                        var before = await ReadProductStateAsync(connection, cancellationToken);
                        var targetId = exists ? target.Id : 0;
                        string[] tags = kind switch
                        {
                            "current" => [previous.Tag],
                            "absent" => [],
                            "malformed" => ["invalid"],
                            "wildcard" => ["*"],
                            "weak" => [$"W/{previous.Tag}"],
                            "stale" => [originalTag],
                            "foreign" => [foreignTag],
                            "mixed" => [foreignTag, previous.Tag],
                            _ => throw new InvalidOperationException(kind)
                        };
                        int expected = (admitted, valid, exists, kind) switch
                        {
                            (false, _, _, _) => 401,
                            (_, false, _, _) => 400,
                            (_, _, false, _) => 404,
                            (_, _, _, "absent") => 428,
                            (_, _, _, "malformed" or "wildcard") => 400,
                            (_, _, _, "weak" or "stale" or "foreign") => 412,
                            _ => 204
                        };
                        var body = valid ? ProductBody($"matrix-{kind}", 42.375m) : InvalidProduct;

                        observer.StartRequest();
                        using var response = await SendUpdateAsync(admitted ? authenticated : anonymous, targetId, body, tags,
                            cancellationToken);

                        Assert.True(expected == (int)response.StatusCode,
                            $"admitted={admitted}, valid={valid}, exists={exists}, tag kind={kind}: expected {expected}, received {(int)response.StatusCode}.");
                        if (!admitted)
                        {
                            Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).ToString());
                            Assert.Null(response.Content.Headers.ContentType);
                            Assert.Empty(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                            Assert.Equal(0, observer.Commands);
                        }

                        var after = await ReadAsync(authenticated, target.Id, cancellationToken);
                        var storage = await ReadProductStateAsync(connection, cancellationToken);
                        var outbox = await ReadOutboxAsync(connection, cancellationToken);
                        if (expected == 204)
                        {
                            Assert.Equal(new Product(target.Id, $"matrix-{kind}", 42.375m), after.Product);
                            Assert.NotEqual(previous.Tag, after.Tag);
                            Assert.Equal([after.Product, other], storage.Products);
                            Assert.Equal((before.Sequence, before.SequenceCalled), (storage.Sequence, storage.SequenceCalled));
                            currentVersion++;
                            Assert.Equal(previousOutbox.Count + 1, outbox.Count);
                            Assert.Equal<OutboxRow>(previousOutbox, outbox.Take(previousOutbox.Count));
                            var updateEvent = outbox[^1];
                            Assert.NotEqual(Guid.Empty, updateEvent.EventId);
                            Assert.True(eventIds.Add(updateEvent.EventId));
                            Assert.Equal((target.Id, currentVersion, $"matrix-{kind}", 42.375m),
                                (updateEvent.ProductId, updateEvent.ProductVersion, updateEvent.Name, updateEvent.Price));
                        }
                        else
                        {
                            Assert.Equal(previous, after);
                            AssertStorage(before, storage, [], sequenceDelta: 0);
                            Assert.Equal<OutboxRow>(previousOutbox, outbox);
                        }

                        Assert.Equal(currentVersion, await VersionAsync(connection, target.Id, cancellationToken));
                        previousOutbox = outbox;
                        Assert.True(combinations.Add((admitted, valid, exists, kind)));
                    }
                }

        Assert.Equal(64, combinations.Count);
        output.WriteLine($"UPD-MATRIX: {combinations.Count}/64 feasible four-way interactions executed.");
    }

    [Fact]
    [Trait("Obligation", "UPD-PROPERTIES")]
    [Trait("Obligation", "P4-PROPERTIES")]
    public async Task Given_generated_tag_lists_When_put_runs_Then_the_semantic_oracle_holds()
    {
        const int evaluations = 20_000;
        const ulong seed = 48551;
        const ulong gamma = 17221;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var tag = (await ReadAsync(client, target.Id, cancellationToken)).Tag;
        var startingVersion = await VersionAsync(connection, target.Id, cancellationToken);
        var counts = new int[Enum.GetValues<TagShape>().Length];
        var commits = 0;
        var generator =
            from shape in Gen.Elements(Enum.GetValues<TagShape>())
            from variant in Gen.Choose(0, 1000)
            from count in Gen.Choose(1, 5)
            from position in Gen.Choose(0, count - 1)
            from fold in Gen.Elements(true, false)
            select new GeneratedTags(shape, variant, count, position, fold);
        var property = Prop.ForAll(Arb.From(generator, Shrink), async (GeneratedTags generated) =>
        {
            var tags = Materialize(generated, tag);
            var expected = generated.Shape switch
            {
                TagShape.Absent => 428,
                TagShape.Wildcard or TagShape.Malformed => 400,
                TagShape.Strong => 204,
                _ => 412
            };

            using var response = await SendUpdateAsync(client, target.Id, ValidProduct, tags, cancellationToken);
            Assert.Equal(expected, (int)response.StatusCode);
            if (expected == 204)
            {
                var next = await ReadAsync(client, target.Id, cancellationToken);
                Assert.NotEqual(tag, next.Tag);
                tag = next.Tag;
                commits++;
            }
            counts[(int)generated.Shape]++;
            return true;
        });

        Check.One(Config.QuickThrowOnFailure.WithMaxTest(evaluations).WithReplay(seed, gamma), property);

        Assert.Equal(evaluations, counts.Sum());
        Assert.All(counts, count => Assert.True(count > 0));
        Assert.Equal(startingVersion + commits, await VersionAsync(connection, target.Id, cancellationToken));
        var persisted = await ReadAsync(client, target.Id, cancellationToken);
        Assert.Equal(new Product(target.Id, "Reading Lamp", 19.95m), persisted.Product);
        Assert.Equal(tag, persisted.Tag);
        var persistedEvents = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Equal(commits, persistedEvents.Count);
        var eventIds = new HashSet<Guid>();
        for (var index = 0; index < persistedEvents.Count; index++)
        {
            var updateEvent = persistedEvents[index];
            Assert.NotEqual(Guid.Empty, updateEvent.EventId);
            Assert.True(eventIds.Add(updateEvent.EventId));
            Assert.Equal((target.Id, startingVersion + index + 1, "Reading Lamp", 19.95m),
                (updateEvent.ProductId, updateEvent.ProductVersion, updateEvent.Name, updateEvent.Price));
            Assert.Equal(0L, updateEvent.AttemptCount);
            Assert.Null(updateEvent.PublishedAt);
        }

        output.WriteLine($"UPD-ETAG-ELIGIBILITY FsCheck 3.6.0 seed {seed}/{gamma}: {counts.Sum()} evaluations, 0 discards.");
        output.WriteLine($"P4-PROPERTIES verified {eventIds.Count} distinct durable events over committed versions.");
        foreach (var shape in Enum.GetValues<TagShape>())
            output.WriteLine($"{shape}: {counts[(int)shape]}");
    }

    [Fact]
    [Trait("Obligation", "UPD-OPENAPI")]
    public async Task Given_development_openapi_When_read_Then_put_declares_api_key_and_condition()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/products/{id}", out var path),
            "OpenAPI must declare the /api/products/{id} path.");
        Assert.True(paths.TryGetProperty("/api/products", out var collectionPath),
            "OpenAPI must declare the /api/products path.");
        Assert.True(collectionPath.TryGetProperty("post", out var create),
            "OpenAPI must declare POST /api/products.");
        Assert.True(path.TryGetProperty("get", out var lookup),
            "OpenAPI must declare GET /api/products/{id}.");
        Assert.True(path.TryGetProperty("put", out var update),
            "OpenAPI must declare PUT /api/products/{id}.");
        Assert.All(new[] { create, lookup, update }, operation =>
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString())));
        Assert.Equal(0, Assert.Single(update.GetProperty("security").EnumerateArray())
            .GetProperty("ApiKey").GetArrayLength());
        var ifMatch = Assert.Single(update.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match" &&
                         parameter.GetProperty("in").GetString() == "header");
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        var id = Assert.Single(update.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "id" &&
                         parameter.GetProperty("in").GetString() == "path");
        Assert.True(id.GetProperty("required").GetBoolean());
        Assert.Equal("string", ifMatch.GetProperty("schema").GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(ifMatch.GetProperty("description").GetString()));
        var statuses = update.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "404", "412", "428" })
            Assert.True(statuses.TryGetProperty(status, out _), $"PUT must declare {status}.");
        var etag = lookup.GetProperty("responses").GetProperty("200").GetProperty("headers")
            .GetProperty("ETag");
        Assert.Equal("string", etag.GetProperty("schema").GetProperty("type").GetString());
        Assert.Contains("strong", etag.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertValidationProblemAsync(
        HttpResponseMessage response, string field, string diagnostic, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var errors = problem.GetProperty("errors").GetProperty(field).EnumerateArray();
        Assert.Contains(errors, error => error.GetString()?.Contains(diagnostic, StringComparison.OrdinalIgnoreCase) == true);
    }

    private static byte[] ProductBody(string name, decimal price) =>
        JsonSerializer.SerializeToUtf8Bytes(new { name, price });

    private enum TagShape { Absent, Strong, Weak, Nonmatching, Malformed, Wildcard }

    private sealed class JsonBodyFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed record GeneratedTags(TagShape Shape, int Variant, int Count, int Position, bool Fold);

    private static IEnumerable<GeneratedTags> Shrink(GeneratedTags input)
    {
        if (input.Variant > 0)
            yield return input with { Variant = input.Variant / 2 };
        if (input.Count > 1)
            yield return input with { Count = 1, Position = 0 };
        if (input.Fold)
            yield return input with { Fold = false };
    }

    private static string[] Materialize(GeneratedTags input, string currentTag)
    {
        if (input.Shape == TagShape.Absent)
            return [];

        var headers = Enumerable.Range(0, input.Count)
            .Select(index => $"\"absent-{input.Variant}-{index}\"")
            .ToArray();
        headers[input.Position] = input.Shape switch
        {
            TagShape.Strong => currentTag,
            TagShape.Weak => $"W/{currentTag}",
            TagShape.Malformed => $"\"unterminated-{input.Variant}",
            TagShape.Wildcard => "*",
            _ => currentTag.ToUpperInvariant()
        };
        return input.Fold ? [string.Join(", ", headers)] : headers;
    }

    private async Task<HttpStatusCode[]> RunBlockedWritesAsync(HttpClient client,
        Product writeA, string tagA, Product writeB, string tagB, CancellationToken cancellationToken,
        bool ordered = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await using var locker = await OpenDatabaseAsync(timeout.Token);
        await using var reservations = await locker.BeginTransactionAsync(timeout.Token);
        await using var inspector = await OpenDatabaseAsync(timeout.Token);
        var lockSql = ordered
            ? "SELECT pg_advisory_xact_lock(3218765);"
            : """SELECT "Id" FROM "Products" WHERE "Id" = ANY (@ids) ORDER BY "Id" FOR UPDATE;""";
        await using (var locked = new NpgsqlCommand(lockSql, locker, reservations))
        {
            if (!ordered)
                locked.Parameters.AddWithValue("ids", new[] { writeA.Id, writeB.Id });
            await locked.ExecuteNonQueryAsync(timeout.Token);
        }

        var writers = new List<Task<HttpStatusCode>>(2);
        try
        {
            writers.Add(SendStatusAsync(client, writeA, tagA, timeout.Token));
            if (ordered)
                await WaitForWritersAsync(inspector, 1, timeout.Token);
            writers.Add(SendStatusAsync(client, writeB, tagB, timeout.Token));
            await WaitForWritersAsync(inspector, 2, timeout.Token);
            await reservations.RollbackAsync(timeout.Token);
            var outcomes = await Task.WhenAll(writers);
            output.WriteLine($"Both real PostgreSQL UPDATE commands waited at the write boundary: {outcomes[0]}, {outcomes[1]}.");
            return outcomes;
        }
        finally
        {
            await timeout.CancelAsync();
            await reservations.DisposeAsync();
            try
            {
                await Task.WhenAll(writers);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                // Release the database lock and join the writers after timeout.
            }
        }
    }

    private static async Task<HttpStatusCode> SendStatusAsync(
        HttpClient client, Product product, string tag, CancellationToken cancellationToken)
    {
        using var response = await SendUpdateAsync(
            client, product.Id, ProductBody(product.Name, product.Price), [tag], cancellationToken);
        return response.StatusCode;
    }

    private static async Task WaitForWritersAsync(
        NpgsqlConnection inspector, int expected, CancellationToken cancellationToken)
    {
        await using var waiters = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
                AND position('UPDATE "Products"' in query) > 0;
            """, inspector);
        while (Assert.IsType<long>(await waiters.ExecuteScalarAsync(cancellationToken)) < expected)
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
    }

    private static async Task<(Product Product, string Tag)> ReadAsync(
        HttpClient client, int id, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync($"/api/products/{id}", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var tag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(response.Headers.ETag);
        Assert.False(tag.IsWeak);
        Assert.NotEqual("*", tag.Tag);
        return (Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken)),
            tag.ToString());
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> VersionAsync(NpgsqlConnection connection, int id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""SELECT "Version" FROM "Products" WHERE "Id" = @id;""", connection);
        command.Parameters.AddWithValue("id", id);
        return Assert.IsType<long>(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<HttpResponseMessage> SendUpdateAsync(
        HttpClient client, int id, byte[] body, string[] tags, CancellationToken cancellationToken,
        string[]? credentials = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/json");
        if (tags.Length > 0)
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tags));
        if (credentials is { Length: > 0 })
            Assert.True(request.Headers.TryAddWithoutValidation("X-API-Key", credentials));
        return await client.SendAsync(request, cancellationToken);
    }

    private async Task<int> SendParsedConditionAsync(
        TestServer server, int id, string[] tags, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(ValidProduct, writable: false);
        var result = await server.SendAsync(context =>
        {
            var request = context.Request;
            request.Method = HttpMethods.Put;
            request.Path = $"/api/products/{id}";
            request.Protocol = "HTTP/1.1";
            request.Headers["X-API-Key"] = ApiKey;
            if (tags.Length > 0)
                request.Headers.IfMatch = new StringValues(tags);
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Body = body;
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new JsonBodyFeature());
        }, cancellationToken);
        using var responseBody = result.Response.Body;
        return result.Response.StatusCode;
    }
}
