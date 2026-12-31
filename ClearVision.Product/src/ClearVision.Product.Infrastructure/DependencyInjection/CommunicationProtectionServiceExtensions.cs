using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClearVision.Product.Infrastructure.DependencyInjection;

internal sealed class NoOpProtectionStopOutputWriter : IProtectionStopOutputWriter
{
    public Task<ProtectionStopOutputResult> TryWriteProtectionStopAsync(
        ProtectionStopOutputRequest request,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new ProtectionStopOutputResult(
            Attempted: false,
            Succeeded: true,
            Message: "Protection stop output writer is using NoOp placeholder."));
    }
}

public static class CommunicationProtectionServiceExtensions
{
    public static IServiceCollection AddCommunicationProtectionOutputWriter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProtectionStopOutputWriter, NoOpProtectionStopOutputWriter>();
        return services;
    }
}
