using System;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Desktop.Services;

public static class DesktopAutoRunExtensions
{
    public static IServiceCollection AddDesktopAutoRun(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHostedService<AutoRunHostedService>();
        return services;
    }
}
