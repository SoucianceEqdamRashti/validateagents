using Microsoft.Extensions.Options;
using Products.Api.Shared.Configuration;

namespace Products.Api.Products;

internal sealed class ApprovalEligibility
{
    public const string SectionName = "Products:Approval";

    public int[] ProductIds { get; set; } = [];
    public string[] NamePrefixes { get; set; } = [];

    public static void Configure(ApprovalEligibility policy, IConfiguration configuration)
    {
        var section = ProductApprovalConfiguration.GetSection(configuration, SectionName, "Eligibility");
        if (section.Value is not null || section[nameof(ProductIds)] is not null || section[nameof(NamePrefixes)] is not null)
        {
            throw InvalidConfiguration();
        }

        try
        {
            section.Bind(policy, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException)
        {
            throw InvalidConfiguration();
        }
    }

    private static OptionsValidationException InvalidConfiguration() =>
        new(Options.DefaultName, typeof(ApprovalEligibility),
            ["Approval eligibility requires indexed collections for product IDs and name prefixes."]);

    public bool RequiresApproval(Product product, string proposedName) =>
        product.LatestApprovalId.HasValue || ProductIds.Contains(product.Id) ||
        RequiresApproval(product.Name) || RequiresApproval(proposedName);

    public bool RequiresApproval(string name) =>
        NamePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
