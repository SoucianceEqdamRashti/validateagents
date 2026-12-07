using ArchUnitNET.Domain;

namespace Products.Architecture.Tests;

internal static class FitnessRules
{
    internal static string[] EndpointPublication(ArchitectureModel model)
    {
        var endpointSlices = model.Components.Where(component => component.Source.IsEndpoint)
            .Select(component => component.Slice).ToHashSet();
        return Dependencies(model)
            .Where(edge => edge.Target is not null &&
                (IsRequestCode(edge.Source, endpointSlices) && edge.Target.Source.IsPublication ||
                 edge.Source.Source.IsPublication && IsRequestCode(edge.Target, endpointSlices)))
            .Select(edge => Describe("ARCH-001", edge,
                "Keep publication in the worker. Use the shared durable record between the endpoint and the worker."))
            .Distinct().Order().ToArray();
    }

    internal static string[] SharedData(ArchitectureModel model)
    {
        var endpointSlices = model.Components.Where(component => component.Source.IsEndpoint)
            .Select(component => component.Slice).ToHashSet();
        return Dependencies(model)
            .Where(edge => edge.Source.Source.Role == ComponentRole.FeatureShared &&
                (edge.TargetType.FullName.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) ||
                 edge.Target is not null && (edge.Target.Source.IsPublication || edge.Target.Source.Role == ComponentRole.Composition ||
                     IsRequestCode(edge.Target, endpointSlices))))
            .Select(edge => Describe("ARCH-002", edge,
                "Keep feature Shared data independent of HTTP and publication. Map it at the boundary."))
            .Distinct().Order().ToArray();
    }

    internal static string[] Cycles(ArchitectureModel model) =>
    [
        .. FindCycles(model, "slices and shared components", component => component.Slice),
        .. FindCycles(model, "features and shared components", component =>
            component.Source.Role is ComponentRole.FeatureShared or ComponentRole.ApplicationShared
                ? component.Slice : $"{component.Project}/{component.Source.Owner.Split('/')[0]}")
    ];

    private static string[] FindCycles(ArchitectureModel model, string scope, Func<ArchitectureComponent, string> owner)
    {
        // Use the physical slice owner since several current slices share a CLR namespace.
        var graph = Dependencies(model)
            .Where(edge => edge.Target is not null && ParticipatesInCycle(edge.Source) && ParticipatesInCycle(edge.Target) &&
                owner(edge.Source) != owner(edge.Target))
            .OrderBy(edge => edge.Source.Location).ThenBy(edge => edge.Target!.Location)
            .ToLookup(edge => owner(edge.Source));

        var cycles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in graph)
        {
            var path = FindCycle(graph, group.Key, owner);
            if (path.Length == 0)
                continue;

            var key = string.Join('|', path.Select(step => $"{owner(step.Source)}->{owner(step.Target!)}").Order());
            cycles.TryAdd(key, $"ARCH-003: Circular dependency between {scope}. Remove an edge or use a shared contract.{Environment.NewLine}" +
                string.Join(Environment.NewLine, path.Select(step => $"  {step.Source.Location} -> {step.Target!.Location}")));
        }

        return cycles.Values.ToArray();
    }

    private static Dependency[] FindCycle(ILookup<string, Dependency> graph, string start, Func<ArchitectureComponent, string> owner)
    {
        var queue = new Queue<(string Slice, Dependency[] Path)>();
        var visited = new HashSet<string> { start };
        queue.Enqueue((start, []));
        while (queue.TryDequeue(out var current))
        {
            foreach (var edge in graph[current.Slice])
            {
                var target = owner(edge.Target!);
                if (target == start)
                    return [.. current.Path, edge];
                if (visited.Add(target))
                    queue.Enqueue((target, [.. current.Path, edge]));
            }
        }

        return [];
    }

    private static bool ParticipatesInCycle(ArchitectureComponent component) =>
        component.Source.Owner.Length > 0 && component.Source.Role != ComponentRole.Composition;

    private static bool IsRequestCode(ArchitectureComponent component, HashSet<string> endpointSlices) =>
        component.Source.IsEndpoint || component.Source.Role == ComponentRole.UseCase &&
        !component.Source.IsPublication && endpointSlices.Contains(component.Slice);

    private static IEnumerable<Dependency> Dependencies(ArchitectureModel model)
    {
        var byType = model.Components.ToDictionary(component => component.Type);
        foreach (var component in model.Components)
        {
            foreach (var target in component.Type.Dependencies.Select(dependency => dependency.Target).OfType<IType>().Distinct())
                yield return new(component, byType.GetValueOrDefault(target), target);
        }
    }

    private static string Describe(string id, Dependency edge, string action) =>
        $"{id}: {edge.Source.Location} -> {edge.Target?.Location ?? edge.TargetType.FullName}. {action}";

    private sealed record Dependency(ArchitectureComponent Source, ArchitectureComponent? Target, IType TargetType);
}
