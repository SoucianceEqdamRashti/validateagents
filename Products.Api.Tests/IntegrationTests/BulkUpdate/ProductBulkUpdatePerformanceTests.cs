using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed class ProductBulkUpdatePerformanceTests(ITestOutputHelper output) : ProductUpdateTest
{
    private const int ProductCount = 20;
    private const int PairCount = 15;
    private const int WarmupPairs = 5;

    public static bool PerformanceEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("PRODUCTS_RUN_BULK_BENCHMARK"), "1", StringComparison.Ordinal);

    [Fact(SkipUnless = nameof(PerformanceEnabled), Skip = "Run the paired benchmark in isolation.")]
    [Trait("Obligation", "PROD-07-PERFORMANCE")]
    public async Task Warm_bulk_updates_improve_on_equivalent_sequential_requests()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        factory.UseKestrel(0);
        using var client = CreateAuthenticatedClient(factory);
        await using var database = await OpenDatabaseAsync(ct);
        var bulkIds = new int[ProductCount];
        var sequentialIds = new int[ProductCount];
        for (var index = 0; index < ProductCount; index++)
        {
            bulkIds[index] = (await SeedProductAsync(database, ct)).Id;
            sequentialIds[index] = (await SeedProductAsync(database, ct)).Id;
        }

        var bulkTimes = new double[PairCount];
        var sequentialTimes = new double[PairCount];
        for (var pair = -WarmupPairs; pair < PairCount; pair++)
        {
            var name = $"Catalogue cycle {pair}";
            var price = 100m + pair;
            var bulk = await LoadAsync(bulkIds, name, price);
            var sequential = await LoadAsync(sequentialIds, name, price);
            double bulkTime;
            double sequentialTime;
            if (pair % 2 == 0)
            {
                bulkTime = await MeasureBulkAsync(bulk);
                sequentialTime = await MeasureSequentialAsync(sequential, name, price);
            }
            else
            {
                sequentialTime = await MeasureSequentialAsync(sequential, name, price);
                bulkTime = await MeasureBulkAsync(bulk);
            }

            if (pair >= 0)
            {
                bulkTimes[pair] = bulkTime;
                sequentialTimes[pair] = sequentialTime;
            }
        }

        Array.Sort(bulkTimes);
        Array.Sort(sequentialTimes);
        var bulkMedian = bulkTimes[PairCount / 2];
        var sequentialMedian = sequentialTimes[PairCount / 2];
        var p95Index = (int)Math.Ceiling(0.95 * PairCount) - 1;
        output.WriteLine(
            $"Pairs={PairCount} Items={ProductCount} Bulk median={bulkMedian:F2}ms p95={bulkTimes[p95Index]:F2}ms " +
            $"Sequential median={sequentialMedian:F2}ms p95={sequentialTimes[p95Index]:F2}ms " +
            $"Median ratio={bulkMedian / sequentialMedian:P1}");
        Assert.True(bulkMedian <= 0.8 * sequentialMedian,
            $"Bulk median {bulkMedian:F2}ms exceeded 80% of sequential median {sequentialMedian:F2}ms.");

        async Task<MeasurementItem[]> LoadAsync(int[] ids, string name, decimal price)
        {
            var items = new MeasurementItem[ids.Length];
            for (var index = 0; index < ids.Length; index++)
            {
                var (_, tag) = await ReadAsync(client, ids[index], ct);
                items[index] = new MeasurementItem(ids[index], tag, name, price);
            }

            return items;
        }

        async Task<double> MeasureBulkAsync(MeasurementItem[] updates)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await client.PutAsJsonAsync("/api/products/bulk", new { updates }, ct);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return elapsed;
        }

        async Task<double> MeasureSequentialAsync(MeasurementItem[] items, string name, decimal price)
        {
            var started = Stopwatch.GetTimestamp();
            var body = JsonSerializer.SerializeToUtf8Bytes(new { name, price });
            foreach (var item in items)
            {
                using var response = await SendUpdateAsync(client, item.Id, body, [item.ExpectedVersion], ct);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }

            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
    }

    private sealed record MeasurementItem(int Id, string ExpectedVersion, string Name, decimal Price);
}
