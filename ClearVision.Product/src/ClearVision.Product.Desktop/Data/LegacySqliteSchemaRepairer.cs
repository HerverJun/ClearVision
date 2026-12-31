using System.Data;
using ClearVision.Product.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ClearVision.Product.Desktop.Data;

internal static class LegacySqliteSchemaRepairer
{
    private static readonly HashSet<string> RepairableLegacySqliteSchemaItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "column:InspectionResults.AnalysisDataJson",
        "column:InspectionResults.ExecutionOutcome",
        "column:InspectionResults.DecisionOutcome",
        "column:InspectionResults.DecisionSource",
        "column:InspectionResults.ReasonCode",
        "column:InspectionResults.HasJudgmentSignal",
        "column:InspectionResults.ExecutionSnapshotId",
        "column:InspectionResults.ProjectPersistenceRevision",
        "column:InspectionResults.DecisionConfigurationHash",
        "column:InspectionResults.RuntimePackageId",
        "column:InspectionResults.ExecutionSource",
        "column:InspectionResults.ExecutionRunMode",
        "column:InspectionResults.ShadowRole",
        "column:InspectionResults.SavedImagePath",
        "column:Projects.Flow_DecisionConfiguration",
        "table:InstallationStates",
        "table:StationAlarmEvents",
        "table:StationAuditRecords",
        "table:StationCommandRecords",
        "table:StationConnectionEvents",
        "table:StationHealthSnapshots",
        "table:StationLogSummaries",
        "table:StationNodes",
        "column:StationNodes.PackageFlowHash",
        "column:StationNodes.ExecutionFlowHash",
        "column:StationNodes.FlowHash",
        "column:StationNodes.ExecutionSnapshotId",
        "column:StationNodes.ProjectRevision",
        "column:StationNodes.DecisionConfigurationHash",
        "column:StationNodes.ExecutionRunMode",
        "column:StationNodes.CurrentRunId",
        "table:StationPackageRecords",
        "column:StationPackageRecords.PackageKind",
        "table:StationResultSummaries",
        "table:StationSyncCursors",
        "column:StationResultSummaries.ExecutionOutcome",
        "column:StationResultSummaries.DecisionOutcome",
        "column:StationResultSummaries.HasJudgmentSignal",
        "column:StationResultSummaries.DecisionSource",
        "column:StationResultSummaries.ReasonCode",
        "column:StationResultSummaries.PackageFlowHash",
        "column:StationResultSummaries.ExecutionFlowHash",
        "column:StationResultSummaries.ExecutionSnapshotId",
        "column:StationResultSummaries.ProjectRevision",
        "column:StationResultSummaries.DecisionConfigurationHash",
        "column:StationResultSummaries.ExecutionRunMode",
        "index:IX_StationAlarmEvents_AlarmId",
        "index:IX_StationAlarmEvents_StationId_IsActive",
        "index:IX_StationAuditRecords_AuditId",
        "index:IX_StationAuditRecords_TargetStationId_CreatedAtUtc",
        "index:IX_StationCommandRecords_CommandId",
        "index:IX_StationCommandRecords_StationId_CreatedAtUtc",
        "index:IX_StationCommandRecords_StationId_Status",
        "index:IX_StationConnectionEvents_StationId_CreatedAtUtc",
        "index:IX_StationHealthSnapshots_StationId_CreatedAtUtc",
        "index:IX_StationHealthSnapshots_StationId_SequenceId",
        "index:IX_StationLogSummaries_StationId_SequenceId",
        "index:IX_StationLogSummaries_StationId_TimestampUtc",
        "index:IX_StationNodes_LastSeenAtUtc",
        "index:IX_StationNodes_StationId",
        "index:IX_StationPackageRecords_CreatedAtUtc",
        "index:IX_StationPackageRecords_PackageId",
        "index:IX_StationResultSummaries_MessageId",
        "index:IX_StationResultSummaries_StationId_CompletedAtUtc",
        "index:IX_StationResultSummaries_StationId_ExecutionOutcome_DecisionOutcome",
        "index:IX_StationResultSummaries_StationId_SequenceId",
        "index:IX_StationSyncCursors_StationId"
    };

    private static readonly (string Name, string ColumnType)[] LegacyInspectionResultColumns =
    [
        ("AnalysisDataJson", "TEXT NULL"),
        ("ExecutionOutcome", "INTEGER NULL"),
        ("DecisionOutcome", "INTEGER NULL"),
        ("DecisionSource", "TEXT NULL"),
        ("ReasonCode", "TEXT NULL"),
        ("HasJudgmentSignal", "INTEGER NULL"),
        ("ExecutionSnapshotId", "TEXT NULL"),
        ("ProjectPersistenceRevision", "INTEGER NULL"),
        ("DecisionConfigurationHash", "TEXT NULL"),
        ("RuntimePackageId", "TEXT NULL"),
        ("ExecutionSource", "TEXT NULL"),
        ("ExecutionRunMode", "TEXT NULL"),
        ("ShadowRole", "TEXT NULL"),
        ("SavedImagePath", "TEXT NULL")
    ];

    public static bool IsRepairableLegacySqliteSchemaGap(IReadOnlyCollection<string> missingSchemaItems)
    {
        return missingSchemaItems.All(item => RepairableLegacySqliteSchemaItems.Contains(item));
    }

    public static async Task RepairLegacySqliteSchemaAsync(
        VisionDbContext dbContext,
        CancellationToken cancellationToken)
    {
        foreach (var column in LegacyInspectionResultColumns)
        {
            await VisionDatabaseMaintenance.AddColumnIfMissingAsync(
                dbContext,
                "InspectionResults",
                column.Name,
                column.ColumnType,
                cancellationToken);
        }

        await VisionDatabaseMaintenance.AddColumnIfMissingAsync(
            dbContext,
            "Projects",
            "Flow_DecisionConfiguration",
            "TEXT NULL",
            cancellationToken);

        await VisionDatabaseMaintenance.RepairLegacyStationAndInstallationSchemaAsync(dbContext, cancellationToken);
    }

    public static async Task<List<string>> GetMissingBaselineSqliteSchemaItemsAsync(
        VisionDbContext dbContext,
        IDbConnection connection,
        CancellationToken cancellationToken,
        bool stopAfterFirstMissing = false)
    {
        var missingItems = new List<string>();
        var requirements = GetBaselineSchemaRequirements(dbContext);

        foreach (var (tableName, tableRequirement) in requirements.Tables.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!await VisionDatabaseMaintenance.TableExistsAsync(connection, tableName, cancellationToken))
            {
                missingItems.Add($"table:{tableName}");
                if (stopAfterFirstMissing)
                {
                    return missingItems;
                }

                continue;
            }

            foreach (var columnName in tableRequirement.Columns.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                if (!await VisionDatabaseMaintenance.ColumnExistsAsync(connection, tableName, columnName, cancellationToken))
                {
                    missingItems.Add($"column:{tableName}.{columnName}");
                    if (stopAfterFirstMissing)
                    {
                        return missingItems;
                    }
                }
            }
        }

        foreach (var indexName in requirements.Indexes.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
        {
            if (!await VisionDatabaseMaintenance.IndexExistsAsync(connection, indexName, cancellationToken))
            {
                missingItems.Add($"index:{indexName}");
                if (stopAfterFirstMissing)
                {
                    return missingItems;
                }
            }
        }

        return missingItems;
    }

    private static BaselineSchemaRequirements GetBaselineSchemaRequirements(VisionDbContext dbContext)
    {
        var requirements = new BaselineSchemaRequirements();

        foreach (var entityType in dbContext.Model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (string.IsNullOrWhiteSpace(tableName))
            {
                continue;
            }

            var storeObject = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
            var tableRequirement = requirements.GetOrAddTable(tableName);

            foreach (var property in entityType.GetProperties())
            {
                var columnName = property.GetColumnName(storeObject);
                if (!string.IsNullOrWhiteSpace(columnName))
                {
                    tableRequirement.Columns.Add(columnName);
                }
            }

            foreach (var index in entityType.GetIndexes())
            {
                var indexName = index.GetDatabaseName(storeObject);
                if (!string.IsNullOrWhiteSpace(indexName))
                {
                    requirements.Indexes.Add(indexName);
                }
            }
        }

        return requirements;
    }

    private sealed class BaselineSchemaRequirements
    {
        public Dictionary<string, TableSchemaRequirement> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public TableSchemaRequirement GetOrAddTable(string tableName)
        {
            if (!Tables.TryGetValue(tableName, out var requirement))
            {
                requirement = new TableSchemaRequirement();
                Tables.Add(tableName, requirement);
            }

            return requirement;
        }
    }

    private sealed class TableSchemaRequirement
    {
        public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
