using System;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace ClearVision.Product.Desktop.Endpoints;

internal static class ApiErrorResults
{
    public static IResult BadRequest(string code, string message, object? details = null) =>
        Create(StatusCodes.Status400BadRequest, code, message, details);

    public static IResult Conflict(string code, string message, object? details = null) =>
        Create(StatusCodes.Status409Conflict, code, message, details);

    public static IResult Unprocessable(string code, string message, object? details = null) =>
        Create(StatusCodes.Status422UnprocessableEntity, code, message, details);

    public static IResult NotFound(string code, string message, object? details = null) =>
        Create(StatusCodes.Status404NotFound, code, message, details);

    public static IResult ServiceUnavailable(string code, string message, object? details = null) =>
        Create(StatusCodes.Status503ServiceUnavailable, code, message, details);

    public static IResult InternalServerError(string code, string message, object? details = null) =>
        Create(StatusCodes.Status500InternalServerError, code, message, details);

    public static object BuildPayload(string code, string message, object? details = null) =>
        details == null
            ? new { code, message }
            : new { code, message, details };

    public static bool TryGetExpectedRevision(JsonElement request, out long expectedRevision)
    {
        expectedRevision = default;
        if (request.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var propertyName in new[] { "expectedPersistenceRevision", "expectedRevision" })
        {
            if (TryGetJsonProperty(request, propertyName, out var revisionElement) &&
                revisionElement.ValueKind == JsonValueKind.Number &&
                revisionElement.TryGetInt64(out expectedRevision) &&
                expectedRevision >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static IResult Create(int statusCode, string code, string message, object? details) =>
        Results.Json(BuildPayload(code, message, details), statusCode: statusCode);

    private static bool TryGetJsonProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
