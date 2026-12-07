using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

internal sealed class ProductOperationLogObserver : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<ProductOperationLog> entries = new();

    public IReadOnlyCollection<ProductOperationLog> Snapshot => entries.ToArray();

    public void Configure(ILoggingBuilder logging)
    {
        logging.AddProvider(this);
        logging.AddFilter<ProductOperationLogObserver>("Products.Api.Products", LogLevel.Trace);
    }

    public Task<ProductOperationLog> WaitForAsync(Guid eventId, long attempt, CancellationToken cancellationToken,
        params string[] names) =>
        WaitForAsync(entry => entry.Matches(eventId, attempt) && names.Contains(entry.Name), cancellationToken);

    public async Task<ProductOperationLog> WaitForAsync(Func<ProductOperationLog, bool> condition, CancellationToken cancellationToken)
    {
        using var polls = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (true)
        {
            var match = entries.FirstOrDefault(condition);
            if (match is not null)
            {
                return match;
            }

            await polls.WaitForNextTickAsync(cancellationToken);
        }
    }

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith("Products.Api.Products.", StringComparison.Ordinal)
            ? this
            : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public bool IsEnabled(LogLevel logLevel) => true;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Dispose() { }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var fields = state is IReadOnlyList<KeyValuePair<string, object?>> properties
            ? properties.ToDictionary()
            : new Dictionary<string, object?>();
        var activity = Activity.Current;
        entries.Enqueue(new ProductOperationLog(eventId.Name ?? "", fields, formatter(state, exception), exception,
            activity?.Context ?? default, activity?.ParentSpanId ?? default));
    }
}

internal sealed record ProductOperationLog(string Name, IReadOnlyDictionary<string, object?> Fields, string Message,
    Exception? Exception, ActivityContext Context, ActivitySpanId ParentSpan)
{
    public bool Matches(Guid eventId, long attempt) =>
        Fields.TryGetValue("EventId", out var id) && id is Guid observedId && observedId == eventId &&
        Fields.TryGetValue("Attempt", out var number) && number is long observedAttempt && observedAttempt == attempt;
}
