using System.Diagnostics;

namespace Products.Api.Shared.Observability;

internal sealed class RequestTracing(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (Activity.Current is { IdFormat: ActivityIdFormat.W3C, TraceId: var id } && id != default)
        {
            await next(context);
            return;
        }

        // Hosting may omit its Activity when neither tracing nor hosting diagnostics are enabled.
        using var activity = new Activity("Products.Api.HttpRequestFallback").SetIdFormat(ActivityIdFormat.W3C);
        if (context.Request.Headers["traceparent"] is [var traceParent] &&
            ActivityContext.TryParse(traceParent, traceState: null, isRemote: true, out var parent))
        {
            activity.SetParentId(parent.TraceId, parent.SpanId, parent.TraceFlags);
        }

        activity.Start();
        await next(context);
    }
}
