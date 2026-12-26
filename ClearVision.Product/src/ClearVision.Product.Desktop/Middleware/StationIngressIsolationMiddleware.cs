using System.Net;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Desktop.Middleware;

public sealed class StationIngressIsolationMiddleware
{
    private static readonly string[] AllowedRemotePaths =
    [
        "/health",
        "/api/health"
    ];

    private readonly RequestDelegate _next;
    private readonly StationIngressOptions _options;

    public StationIngressIsolationMiddleware(
        RequestDelegate next,
        IOptions<StationIngressOptions> options)
    {
        _next = next;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsLoopbackOrUnknown(context.Connection.RemoteIpAddress))
        {
            await _next(context);
            return;
        }

        if (IsRemoteStationIngressOpen() && IsAllowedRemotePath(context.Request.Path))
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            Error = "RemoteAccessDisabled",
            Message = "Remote browser access is disabled for this Studio instance."
        });
    }

    private bool IsRemoteStationIngressOpen()
    {
        return _options.Enabled && _options.ListenMode == StationIngressListenMode.Lan;
    }

    private static bool IsLoopbackOrUnknown(IPAddress? address)
    {
        if (address == null)
        {
            return true;
        }

        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return IPAddress.IsLoopback(normalized);
    }

    private static bool IsAllowedRemotePath(PathString path)
    {
        var value = path.Value ?? string.Empty;
        if (AllowedRemotePaths.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.StartsWithSegments(StationSyncContractDefaults.HubPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.StartsWith("/api/station-ingest/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return value.StartsWith("/api/station-packages/", StringComparison.OrdinalIgnoreCase) &&
               value.EndsWith("/download", StringComparison.OrdinalIgnoreCase);
    }
}
