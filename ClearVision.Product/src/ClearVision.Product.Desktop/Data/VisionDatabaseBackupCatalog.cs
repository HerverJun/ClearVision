using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClearVision.Product.Desktop.Data;

public sealed record VisionDatabaseBackupEntry(
    string FileName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset CreatedAtUtc,
    string Format);

internal static class VisionDatabaseBackupCatalog
{
    public static IReadOnlyList<VisionDatabaseBackupEntry> ListBackups(string? backupRootDirectory = null)
    {
        var rootDirectory = string.IsNullOrWhiteSpace(backupRootDirectory)
            ? VisionDatabaseMaintenanceOptions.CreateDefault().BackupRootDirectory
            : Path.GetFullPath(backupRootDirectory.Trim());

        if (!Directory.Exists(rootDirectory))
        {
            return Array.Empty<VisionDatabaseBackupEntry>();
        }

        var entries = new List<VisionDatabaseBackupEntry>();
        foreach (var filePath in Directory.EnumerateFiles(rootDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var extension = Path.GetExtension(filePath);
            if (!string.Equals(extension, ".cvdbbak", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var fileInfo = new FileInfo(filePath);
                if (!fileInfo.Exists)
                {
                    continue;
                }

                entries.Add(new VisionDatabaseBackupEntry(
                    fileInfo.Name,
                    fileInfo.FullName,
                    fileInfo.Length,
                    new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero),
                    extension.TrimStart('.').ToLowerInvariant()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return entries
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
