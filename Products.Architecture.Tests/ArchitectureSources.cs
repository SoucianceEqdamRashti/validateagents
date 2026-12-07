using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Products.Architecture.Tests;

internal enum ComponentRole
{
    Composition,
    ApplicationShared,
    FeatureShared,
    UseCase,
    Publication
}

internal sealed record SourceComponent(string TypeName, string Path, string Owner, ComponentRole Role,
    bool IsEndpoint, bool IsPublication = false);

internal static class ArchitectureSources
{
    public static IEnumerable<SourceComponent> Read(string root, IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path), new(LanguageVersion.CSharp14), path: path);
            var error = tree.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            if (error is not null)
                throw new InvalidOperationException($"ARCH-DISCOVERY: Could not parse {relative}: {error.GetMessage()}.");
            var syntax = tree.GetCompilationUnitRoot();
            var declarations = syntax.DescendantNodes().OfType<MemberDeclarationSyntax>()
                .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax).ToArray();

            foreach (var declaration in declarations)
            {
                var owningType = declaration.Ancestors().OfType<BaseTypeDeclarationSyntax>().LastOrDefault() ?? declaration;
                yield return Describe(declaration, owningType, relative);
            }

            if (syntax.Members.OfType<GlobalStatementSyntax>().Any() &&
                !declarations.Any(node => FullName(node) == "Program"))
                yield return new("Program", relative, "", ComponentRole.Composition, false);
        }
    }

    private static SourceComponent Describe(MemberDeclarationSyntax declaration, MemberDeclarationSyntax owningType, string path)
    {
        var name = FullName(declaration);
        var ownerName = MetadataName(owningType);
        var parts = path.Split('/');
        var routeRegistration = owningType is TypeDeclarationSyntax type &&
            type.Members.OfType<MethodDeclarationSyntax>().Any(RegistersRoutes);
        if (path == "Program.cs" && ownerName == "Program")
            return new(name, path, "", ComponentRole.Composition, false);
        if (parts.Length < 3)
            throw new InvalidOperationException($"ARCH-DISCOVERY: {path} declares {name} without an owner. Place it under <Feature>/<UseCase>/ or Shared/<Capability>/.");

        var composition = routeRegistration && owningType is TypeDeclarationSyntax registrar &&
            registrar.Modifiers.Any(SyntaxKind.StaticKeyword) && registrar.Members.All(member =>
                member is MethodDeclarationSyntax method && RegistersRoutes(method));
        var owner = $"{parts[0]}/{parts[1]}";
        var role = parts switch
        {
            ["Shared", ..] => ComponentRole.ApplicationShared,
            [_, "Shared", ..] when composition => ComponentRole.Composition,
            [_, "Shared", ..] => ComponentRole.FeatureShared,
            [_, "Publish", ..] => ComponentRole.Publication,
            _ => ComponentRole.UseCase
        };
        var entryPoint = role == ComponentRole.UseCase &&
            (routeRegistration || ownerName.EndsWith("Endpoint", StringComparison.Ordinal) ||
             ownerName.EndsWith("Endpoints", StringComparison.Ordinal) || ownerName.EndsWith("Controller", StringComparison.Ordinal));
        var publication = role == ComponentRole.Publication || ownerName.EndsWith("Publisher", StringComparison.Ordinal);
        return new(name, path, owner, role, entryPoint, publication);
    }

    private static bool RegistersRoutes(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Any(parameter => parameter.Type is not null &&
            SimpleTypeName(parameter.Type) is "RouteGroupBuilder" or "IEndpointRouteBuilder" or "WebApplication");

    private static string SimpleTypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax qualified => qualified.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => ""
    };

    internal static string FullName(MemberDeclarationSyntax node)
    {
        var spaces = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(item => item.Name.ToString());
        var containingTypes = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(MetadataName);
        return string.Join('.', spaces.Append(string.Join('+', containingTypes.Append(MetadataName(node)))));
    }

    private static string MetadataName(MemberDeclarationSyntax node) => node switch
    {
        TypeDeclarationSyntax { Arity: > 0 } type => type.Identifier.ValueText + "`" + type.Arity,
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        DelegateDeclarationSyntax { Arity: > 0 } type => type.Identifier.ValueText + "`" + type.Arity,
        DelegateDeclarationSyntax type => type.Identifier.ValueText,
        _ => throw new ArgumentOutOfRangeException(nameof(node))
    };
}
