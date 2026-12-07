using System.Diagnostics;
using Assembly = System.Reflection.Assembly;
using System.Runtime.Loader;
using System.Xml.Linq;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using Microsoft.Extensions.Hosting;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace Products.Architecture.Tests;

internal sealed record ArchitectureComponent(IType Type, SourceComponent Source, string Project)
{
    public string Location => $"{Project}: {Source.Path} ({Source.TypeName})";
    public string Slice => $"{Project}/{Source.Owner}";
}

internal sealed record ProjectSources(string Name, Assembly Assembly, IReadOnlyList<SourceComponent> Sources);

internal sealed class ArchitectureModel
{
    private ArchitectureModel(IReadOnlyList<ArchitectureComponent> components) => Components = components;

    public IReadOnlyList<ArchitectureComponent> Components { get; }

    internal static ArchitectureModel ForRepository()
    {
        var root = RepositoryRoot();
        var paths = RepositoryFiles(root);
        var projects = paths.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        var solution = XDocument.Load(Path.Combine(root, "Products.slnx"));
        var solutionProjects = solution.Descendants("Project")
            .Select(project => Normalize((string?)project.Attribute("Path") ?? ""))
            .ToHashSet(StringComparer.Ordinal);

        RequireSame("solution projects", projects, solutionProjects);
        var production = projects.Where(path => IsProductionProject(root, path)).ToArray();
        Require(production.Length > 0, "No production projects discovered.");

        var manifest = Path.Combine(AppContext.BaseDirectory, "architecture-projects.txt");
        Require(File.Exists(manifest), "Build the architecture test project to regenerate architecture-projects.txt.");
        var outputs = File.ReadAllLines(manifest).Where(line => line.Length != 0)
            .Select(line => line.Split('|'))
            .ToDictionary(fields => Normalize(Path.GetRelativePath(root, fields[0])), fields => fields[1]);
        RequireSame("built production assemblies", production, outputs.Keys);
        Require(outputs.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == outputs.Count,
            $"Production assemblies need unique output names. Outputs: {string.Join(", ", outputs.Values)}.");

        var projectDirectories = projects.Select(path => (Project: path, Directory: Path.GetDirectoryName(Path.Combine(root, path))!))
            .OrderByDescending(entry => entry.Directory.Length).ToArray();
        var sourcePaths = paths.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.Combine(root, path))
            .ToLookup(path => projectDirectories.FirstOrDefault(project =>
                Path.GetRelativePath(project.Directory, path) is var relative &&
                relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative)).Project);

        var inputs = production.Select(project =>
        {
            var output = Path.Combine(AppContext.BaseDirectory, outputs[project]);
            Require(File.Exists(output), $"Missing assembly {output} for {project}. Rebuild the architecture tests.");
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(output);
            var projectRoot = Path.GetDirectoryName(Path.Combine(root, project))!;
            return new ProjectSources(project, assembly, ArchitectureSources.Read(projectRoot, sourcePaths[project]).ToArray());
        }).ToArray();

        return Build(inputs);
    }

    internal static ArchitectureModel ForFixtures()
    {
        var root = Path.Combine(RepositoryRoot(), "Products.Architecture.Tests", "Fixtures");
        var sources = ArchitectureSources.Read(root, Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)).ToArray();
        return Build([new("Intentional fixture", typeof(ArchitectureModel).Assembly, sources)], fixtureOnly: true);
    }

    internal static ArchitectureModel Build(ProjectSources[] projects, bool fixtureOnly = false)
    {
        var architecture = new ArchLoader().LoadAssemblies(projects.Select(project => project.Assembly).ToArray()).Build();
        var components = new List<ArchitectureComponent>();
        foreach (var project in projects)
        {
            var types = Types().That().ResideInAssembly(project.Assembly.FullName!)
                .GetObjects(architecture)
                .ToDictionary(type => type.FullName.Replace('/', '+'));
            var sources = project.Sources.GroupBy(source => source.TypeName).ToArray();
            Require(sources.Length > 0, $"{project.Name} contains no discovered source declarations.");
            var unexpected = fixtureOnly ? [] : types.Keys.Where(name =>
                !name.Contains('<') && !name.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal) &&
                !name.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal)).ToArray();
            RequireSame($"types in {project.Name}", sources.Select(group => group.Key), fixtureOnly
                ? types.Keys.Intersect(sources.Select(group => group.Key)) : unexpected);
            foreach (var group in sources)
            {
                Require(group.Select(source => (source.Owner, source.Role, source.IsPublication)).Distinct().Count() == 1,
                    $"{group.Key} in {project.Name} has declarations in multiple architectural roles or owners.");
                var type = types[group.Key];
                var source = group.OrderByDescending(source => source.IsEndpoint).First();
                var runtimeType = project.Assembly.GetType(group.Key, throwOnError: true)!;
                var publication = source.IsPublication || typeof(IHostedService).IsAssignableFrom(runtimeType);
                var routing = type.Dependencies.Select(dependency => dependency.Target).OfType<IType>().Any(IsRoutingType);
                var role = source.Role == ComponentRole.Composition && source.Owner.Length != 0 && !routing
                    ? ComponentRole.FeatureShared : source.Role;
                var endpoint = source.Owner.Length != 0 && !publication &&
                    (source.IsEndpoint || routing);
                components.Add(new(type, source with { Role = role, IsPublication = publication, IsEndpoint = endpoint }, project.Name));
            }
        }

        Require(components.Any(component => component.Source.IsEndpoint), "No product HTTP entry points discovered.");
        Require(components.Any(component => component.Source.IsPublication), "No publication components discovered.");
        Require(components.Any(component => component.Source.Role == ComponentRole.FeatureShared), "No feature Shared components discovered.");
        Require(components.Where(component => component.Source.Role is ComponentRole.UseCase or ComponentRole.Publication)
            .Select(component => component.Slice).Distinct().Skip(1).Any(), "Fewer than two slice owners discovered. Cycle verification would be vacuous.");
        return new(components);
    }

    private static bool IsRoutingType(IType type) => type.FullName is
        "Microsoft.AspNetCore.Routing.RouteGroupBuilder" or
        "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder" or
        "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions" or
        "Microsoft.AspNetCore.Builder.WebApplication" or
        "Microsoft.AspNetCore.Mvc.ControllerBase";

    private static bool IsProductionProject(string root, string project)
    {
        var xml = XDocument.Load(Path.Combine(root, project));
        var testProject = xml.Descendants("IsTestProject").Any(flag => flag.Value == "true") ||
            xml.Descendants("PackageReference").Any(reference => (string?)reference.Attribute("Include") == "Microsoft.NET.Test.Sdk");
        Require(testProject == project.EndsWith(".Tests.csproj", StringComparison.Ordinal),
            $"{project} does not follow the *.Tests.csproj convention for xUnit/VSTest test projects. Production projects must use a non-test project name.");
        return !testProject;
    }

    private static string[] RepositoryFiles(string root)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "*.csproj", "*.cs" })
            startInfo.ArgumentList.Add(arg);
        using var git = Process.Start(startInfo)!;
        var errors = git.StandardError.ReadToEndAsync();
        var files = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Require(git.ExitCode == 0, $"Git could not enumerate architecture inputs: {errors.GetAwaiter().GetResult()}");
        return files.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct()
            .Where(path => File.Exists(Path.Combine(root, path))).ToArray();
    }

    private static string RepositoryRoot()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName, "Products.slnx")))
            path = path.Parent;
        return path?.FullName ?? throw new InvalidOperationException("ARCH-DISCOVERY: Products.slnx was not found above the test output. Run in a repository checkout.");
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static void RequireSame(string scope, IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var missing = expected.Except(actual).Order().ToArray();
        var unexpected = actual.Except(expected).Order().ToArray();
        Require(missing.Length == 0 && unexpected.Length == 0,
            $"Mismatch in {scope}. Missing: {string.Join(", ", missing)}. Unexpected: {string.Join(", ", unexpected)}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"ARCH-DISCOVERY: {message}");
    }
}
