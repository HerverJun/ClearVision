using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClearVision.Product.Infrastructure.DependencyInjection;

public static class CommunicationProtectionServiceExtensions
{
    public static IServiceCollection AddCommunicationProtectionOutputWriter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IProtectionStopOutputWriter, PlcProtectionStopOutputWriter>());
        return services;
    }
}
