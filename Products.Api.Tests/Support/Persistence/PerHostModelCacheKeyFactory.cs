using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

public sealed class PerHostModelCacheKeyFactory : IModelCacheKeyFactory
{
    private sealed class HostModelKey { }

    public object Create(DbContext context, bool designTime)
    {
        var applicationServices = context.GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider
            ?? throw new InvalidOperationException("Per-host EF model caching requires a test host service provider.");

        return (context.GetType(), applicationServices.GetRequiredService<HostModelKey>(), designTime);
    }

    internal static void ConfigureTestHost(IServiceCollection services)
    {
        services.AddSingleton(_ => new HostModelKey());

        // The application DbContext is internal. Keep access within the test host.
        var context = typeof(Program).Assembly.GetType("Products.Api.Products.ProductsDbContext",
            throwOnError: true)!;
        typeof(PerHostModelCacheKeyFactory)
            .GetMethod(nameof(ConfigureContext), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(context)
            .Invoke(null, [services]);
    }

    private static void ConfigureContext<TContext>(IServiceCollection services) where TContext : DbContext
    {
        services.ConfigureDbContext<TContext>(options =>
            options.ReplaceService<IModelCacheKeyFactory, PerHostModelCacheKeyFactory>());
    }
}
