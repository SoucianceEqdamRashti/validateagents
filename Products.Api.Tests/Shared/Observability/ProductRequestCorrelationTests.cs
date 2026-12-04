using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class ProductRequestCorrelationTests : ProductEndpointTest
{
    private const string ParentTrace = "9c915872747c4bb4bf712e8a76778e14";
    private const string ParentSpan = "2eb23b8c39dd40d1";
    private const string ValidParent = "00-" + ParentTrace + "-" + ParentSpan + "-01";

    [Theory]
    [InlineData("valid")]
    [InlineData("absent")]
    [InlineData("malformed")]
    [InlineData("zero-trace")]
    [InlineData("zero-span")]
    [InlineData("ambiguous")]
    public async Task Given_no_hosting_activity_When_creating_a_product_Then_the_request_has_its_own_correlated_activity(
        string scenario)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var completed = Channel.CreateUnbounded<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.Length == 0,
            ActivityStopped = activity => completed.Writer.TryWrite(activity)
        };
        ActivitySource.AddActivityListener(listener);
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddSingleton<IStartupFilter, WithoutHostingActivity>()));
        using var client = CreateAuthenticatedClient(factory);
        string[] parents = scenario switch
        {
            "valid" => [ValidParent],
            "absent" => [],
            "malformed" => ["not-a-w3c-parent"],
            "zero-trace" => ["00-00000000000000000000000000000000-" + ParentSpan + "-01"],
            "zero-span" => ["00-" + ParentTrace + "-0000000000000000-01"],
            "ambiguous" => [ValidParent, "00-fb9b886158ee4ac1954330a344eb73ff-02cfbe8b67e04a23-01"],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        var first = await CreateAndObserveAsync();
        var second = await CreateAndObserveAsync();

        Assert.NotEqual(first.Context.SpanId, second.Context.SpanId);
        if (scenario == "valid")
        {
            Assert.All(new[] { first, second }, log =>
            {
                Assert.Equal(ParentTrace, log.Context.TraceId.ToHexString());
                Assert.Equal(ParentSpan, log.ParentSpan.ToHexString());
                Assert.True(log.Context.TraceFlags.HasFlag(ActivityTraceFlags.Recorded));
            });
        }
        else
        {
            Assert.NotEqual(first.Context.TraceId, second.Context.TraceId);
            Assert.All(new[] { first, second }, log =>
            {
                Assert.NotEqual(ParentTrace, log.Context.TraceId.ToHexString());
                Assert.Equal(default, log.ParentSpan);
            });
        }

        async Task<ProductOperationLog> CreateAndObserveAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/products")
            {
                Content = JsonContent.Create(new { name = "Desk lamp", price = 3m })
            };
            if (parents.Length > 0)
            {
                Assert.True(request.Headers.TryAddWithoutValidation("traceparent", parents));
            }

            using var response = await client.SendAsync(request, cancellationToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var product = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken));
            var record = Assert.Single(logs.Snapshot, log => log.Name == "ProductCreated" &&
                Equals(log.Fields["ProductId"], product.Id));
            Assert.NotEqual(default, record.Context.TraceId);
            Assert.NotEqual(default, record.Context.SpanId);
            Assert.Equal(record.Context.TraceId.ToHexString(), Assert.IsType<string>(record.Fields["TraceId"]));
            Assert.All(parents, parent => Assert.DoesNotContain(parent, record.Message, StringComparison.Ordinal));

            using var completion = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            completion.CancelAfter(TimeSpan.FromSeconds(10));
            Activity activity;
            do
            {
                activity = await completed.Reader.ReadAsync(completion.Token);
            }
            while (activity.TraceId != record.Context.TraceId || activity.SpanId != record.Context.SpanId);

            Assert.Equal("Products.Api.HttpRequestFallback", activity.OperationName);
            return record;
        }
    }

    // Model a host that did not supply an Activity at the application pipeline boundary.
    private sealed class WithoutHostingActivity : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (_, run) =>
            {
                var previous = Activity.Current;
                Activity.Current = null;
                try
                {
                    await run();
                }
                finally
                {
                    Activity.Current = previous;
                }
            });
            next(app);
        };
    }
}
