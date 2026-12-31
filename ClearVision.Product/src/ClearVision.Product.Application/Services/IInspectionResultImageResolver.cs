using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Application.Services;

public sealed record ResolvedInspectionResultImage(
    byte[] Bytes,
    string ContentType,
    string FileName,
    string? SourcePath = null);

public interface IInspectionResultImageResolver
{
    Task<ResolvedInspectionResultImage?> ResolveAsync(
        InspectionResult result,
        CancellationToken cancellationToken = default);
}
