using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.ProjectVariables;

namespace ClearVision.Product.Infrastructure.Services;

public sealed class JsonFileProjectVariableStateStore : IProjectVariableStateStore
{
    private readonly string _basePath;
    private readonly string? _legacyBasePath;
    private readonly IProjectVariableStateFileSystem _fileSystem;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions RecoveryJournalJsonOptions = new(JsonSerializerDefaults.Web);

    public JsonFileProjectVariableStateStore()
        : this(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearVision",
                "ProjectVariableStates"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "ProjectVariableStates"),
            PhysicalProjectVariableStateFileSystem.Instance)
    {
    }

    public JsonFileProjectVariableStateStore(string basePath)
        : this(basePath, null, PhysicalProjectVariableStateFileSystem.Instance)
    {
    }

    public JsonFileProjectVariableStateStore(string basePath, string? legacyBasePath)
        : this(basePath, legacyBasePath, PhysicalProjectVariableStateFileSystem.Instance)
    {
    }

    public JsonFileProjectVariableStateStore(string basePath, IProjectVariableStateFileSystem fileSystem)
        : this(basePath, null, fileSystem)
    {
    }

    private JsonFileProjectVariableStateStore(
        string basePath,
        string? legacyBasePath,
        IProjectVariableStateFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            throw new ArgumentException("Base path cannot be empty.", nameof(basePath));
        }

        _basePath = basePath;
        _legacyBasePath = legacyBasePath;
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _fileSystem.CreateDirectory(_basePath);
    }

    public string BasePath => _basePath;

    public IReadOnlyList<ProjectVariableValueSnapshot> Load(string scopeId, ProjectGlobalVariableSchema schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentNullException.ThrowIfNull(schema);

        _gate.Wait();
        try
        {
            var filePath = GetFilePath(scopeId);
            var expectedSchemaHash = ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(schema);
            RecoverInterruptedSave(scopeId, filePath, expectedSchemaHash);
            if (!_fileSystem.FileExists(filePath))
            {
                return TryLoadLegacyState(scopeId, expectedSchemaHash, out var legacySnapshots)
                    ? legacySnapshots
                    : [];
            }

            var json = _fileSystem.ReadAllText(filePath, Encoding.UTF8);
            if (!TryDeserialize(json, out var state))
            {
                _fileSystem.Copy(filePath, GetCorruptPath(scopeId), overwrite: true);
                if (TryLoadMatchingLastGood(
                        scopeId,
                        expectedSchemaHash,
                        restoreCommittedFile: true,
                        "main-corrupt-restored-last-good",
                        out var lastGoodSnapshots))
                {
                    return lastGoodSnapshots;
                }

                if (TryLoadLegacyState(scopeId, expectedSchemaHash, out var legacySnapshots))
                {
                    return legacySnapshots;
                }

                throw new InvalidDataException($"Project variable state JSON is corrupt and no valid last-good copy exists. ScopeId={scopeId}");
            }

            if (!string.Equals(state.SchemaHash, expectedSchemaHash, StringComparison.Ordinal))
            {
                if (TryLoadMatchingLastGood(
                        scopeId,
                        expectedSchemaHash,
                        restoreCommittedFile: false,
                        "schema-hash-mismatch-used-last-good",
                        out var lastGoodSnapshots))
                {
                    return lastGoodSnapshots;
                }

                if (TryLoadLegacyState(scopeId, expectedSchemaHash, out var legacySnapshots))
                {
                    return legacySnapshots;
                }
            }

            try
            {
                ValidateOrComputeStateHash(state);
            }
            catch (InvalidOperationException ex) when (IsStateHashMismatch(ex))
            {
                _fileSystem.Copy(filePath, GetCorruptPath(scopeId), overwrite: true);
                if (TryLoadMatchingLastGood(
                        scopeId,
                        expectedSchemaHash,
                        restoreCommittedFile: true,
                        "main-hash-mismatch-restored-last-good",
                        out var lastGoodSnapshots))
                {
                    return lastGoodSnapshots;
                }

                if (TryLoadLegacyState(scopeId, expectedSchemaHash, out var legacySnapshots))
                {
                    return legacySnapshots;
                }

                throw;
            }

            if (TrySelectMatchingLegacyState(scopeId, expectedSchemaHash, out var legacyState, out var legacySourcePath) &&
                GetGeneration(legacyState) > GetGeneration(state))
            {
                MigrateLegacyState(scopeId, legacySourcePath, expectedSchemaHash);
                return ToSnapshots(legacyState);
            }

            return ToSnapshots(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Save(string scopeId, ProjectGlobalVariableSchema schema, IReadOnlyList<ProjectVariableValueSnapshot> snapshots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshots);

        _gate.Wait();
        try
        {
            var metadata = LoadMetadataForWriteNoLock(scopeId);
            SaveNoLock(scopeId, schema, snapshots, metadata?.PersistenceRevision ?? 0, metadata?.SaveId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Save(
        string scopeId,
        ProjectGlobalVariableSchema schema,
        IReadOnlyList<ProjectVariableValueSnapshot> snapshots,
        long persistenceRevision,
        Guid? saveId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentOutOfRangeException.ThrowIfNegative(persistenceRevision);

        _gate.Wait();
        try
        {
            SaveNoLock(scopeId, schema, snapshots, persistenceRevision, saveId);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SaveNoLock(
        string scopeId,
        ProjectGlobalVariableSchema schema,
        IReadOnlyList<ProjectVariableValueSnapshot> snapshots,
        long persistenceRevision,
        Guid? saveId)
    {
        _fileSystem.CreateDirectory(_basePath);
        var definitionsById = schema.Variables
            .Where(variable => variable.Id != Guid.Empty)
            .GroupBy(variable => variable.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var schemaHash = ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(schema);
        var entries = snapshots
            .OrderBy(snapshot => snapshot.VariableId)
            .Select(snapshot => new ProjectVariableStateFileEntry
            {
                VariableId = snapshot.VariableId,
                Value = SerializeSnapshotValue(snapshot, definitionsById),
                Version = snapshot.Version,
                UpdatedAtUtc = snapshot.UpdatedAtUtc,
                UpdatedBy = snapshot.UpdatedBy,
                RunId = snapshot.RunId,
                OperatorId = snapshot.OperatorId
            })
            .ToList();
        var state = new ProjectVariableStateFile
        {
            ScopeId = scopeId,
            SchemaHash = schemaHash,
            StateHash = ComputeStateHash(schemaHash, entries),
            PersistenceRevision = persistenceRevision,
            SaveId = saveId,
            Generation = ComputeGeneration(snapshots),
            SavedAtUtc = DateTimeOffset.UtcNow,
            Variables = entries
        };

        var json = JsonSerializer.Serialize(state, ProjectVariableJson.Options);
        using var _ = JsonDocument.Parse(json);

        var filePath = GetFilePath(scopeId);
        var tempPath = GetTempPath(scopeId);
        var lastGoodPath = GetLastGoodPath(scopeId);

        try
        {
            _fileSystem.WriteAllText(tempPath, json, new UTF8Encoding(false));
            if (_fileSystem.FileExists(filePath))
            {
                _fileSystem.Copy(filePath, lastGoodPath, overwrite: true);
            }

            _fileSystem.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private ProjectVariableStateMetadata? LoadMetadataForWriteNoLock(string scopeId)
    {
        var primary = TryReadMetadataNoLock(GetFilePath(scopeId));
        if (primary != null)
        {
            return primary;
        }

        return TryReadMetadataNoLock(GetLastGoodPath(scopeId));
    }

    private ProjectVariableStateMetadata? TryReadMetadataNoLock(string path)
    {
        if (!_fileSystem.FileExists(path))
        {
            return null;
        }

        try
        {
            var json = _fileSystem.ReadAllText(path, Encoding.UTF8);
            if (!TryDeserialize(json, out var state))
            {
                return null;
            }

            return ToMetadata(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public ProjectVariableStateMetadata? LoadMetadata(string scopeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);

        _gate.Wait();
        try
        {
            var filePath = GetFilePath(scopeId);
            if (!_fileSystem.FileExists(filePath))
            {
                return null;
            }

            var json = _fileSystem.ReadAllText(filePath, Encoding.UTF8);
            if (!TryDeserialize(json, out var state))
            {
                return null;
            }

            return ToMetadata(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Delete(string scopeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);

        _gate.Wait();
        try
        {
            _fileSystem.DeleteFile(GetFilePath(scopeId));
            _fileSystem.DeleteFile(GetLastGoodPath(scopeId));
            _fileSystem.DeleteFile(GetTempPath(scopeId));
            _fileSystem.DeleteFile(GetCorruptPath(scopeId));
            _fileSystem.DeleteFile(GetJournalPath(scopeId));
            var legacyFilePath = GetLegacyFilePath(scopeId);
            if (legacyFilePath != null)
            {
                _fileSystem.DeleteFile(legacyFilePath);
                var legacyLastGoodPath = GetLegacyLastGoodPath(scopeId);
                if (legacyLastGoodPath != null)
                {
                    _fileSystem.DeleteFile(legacyLastGoodPath);
                }

                var legacyTempPath = GetLegacyTempPath(scopeId);
                if (legacyTempPath != null)
                {
                    _fileSystem.DeleteFile(legacyTempPath);
                }

                var legacyCorruptPath = GetLegacyCorruptPath(scopeId);
                if (legacyCorruptPath != null)
                {
                    _fileSystem.DeleteFile(legacyCorruptPath);
                }

                var legacyJournalPath = GetLegacyJournalPath(scopeId);
                if (legacyJournalPath != null)
                {
                    _fileSystem.DeleteFile(legacyJournalPath);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private string GetFilePath(string scopeId) => Path.Combine(_basePath, $"{BuildStableFileName(scopeId)}.json");

    private string GetLastGoodPath(string scopeId) => Path.Combine(_basePath, $"{BuildStableFileName(scopeId)}.last-good.json");

    private string GetTempPath(string scopeId) => GetFilePath(scopeId) + ".tmp";

    private string GetCorruptPath(string scopeId) => GetFilePath(scopeId) + ".corrupt";

    private string GetJournalPath(string scopeId) => GetFilePath(scopeId) + ".journal";

    private string? GetLegacyFilePath(string scopeId) =>
        _legacyBasePath == null ? null : Path.Combine(_legacyBasePath, $"{BuildStableFileName(scopeId)}.json");

    private string? GetLegacyLastGoodPath(string scopeId) =>
        _legacyBasePath == null ? null : Path.Combine(_legacyBasePath, $"{BuildStableFileName(scopeId)}.last-good.json");

    private string? GetLegacyTempPath(string scopeId)
    {
        var legacyFilePath = GetLegacyFilePath(scopeId);
        return legacyFilePath == null ? null : legacyFilePath + ".tmp";
    }

    private string? GetLegacyCorruptPath(string scopeId)
    {
        var legacyFilePath = GetLegacyFilePath(scopeId);
        return legacyFilePath == null ? null : legacyFilePath + ".corrupt";
    }

    private string? GetLegacyJournalPath(string scopeId)
    {
        var legacyFilePath = GetLegacyFilePath(scopeId);
        return legacyFilePath == null ? null : legacyFilePath + ".journal";
    }

    private bool TryLoadMatchingLastGood(
        string scopeId,
        string expectedSchemaHash,
        bool restoreCommittedFile,
        string recoveryReason,
        out IReadOnlyList<ProjectVariableValueSnapshot> snapshots)
    {
        snapshots = [];
        var lastGoodPath = GetLastGoodPath(scopeId);
        if (!_fileSystem.FileExists(lastGoodPath))
        {
            return false;
        }

        var lastGoodJson = _fileSystem.ReadAllText(lastGoodPath, Encoding.UTF8);
        if (!TryDeserialize(lastGoodJson, out var lastGoodState) ||
            !string.Equals(lastGoodState.SchemaHash, expectedSchemaHash, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            ValidateOrComputeStateHash(lastGoodState);
        }
        catch (InvalidOperationException ex) when (IsStateHashMismatch(ex))
        {
            return false;
        }

        snapshots = ToSnapshots(lastGoodState);
        if (restoreCommittedFile)
        {
            _fileSystem.Copy(lastGoodPath, GetFilePath(scopeId), overwrite: true);
        }

        WriteRecoveryJournal(
            scopeId,
            recoveryReason,
            expectedSchemaHash,
            sourcePath: lastGoodPath,
            targetPath: restoreCommittedFile ? GetFilePath(scopeId) : null);
        return true;
    }

    private bool TryLoadLegacyState(
        string scopeId,
        string expectedSchemaHash,
        out IReadOnlyList<ProjectVariableValueSnapshot> snapshots)
    {
        snapshots = [];
        var legacyFilePath = GetLegacyFilePath(scopeId);
        var legacyLastGoodPath = GetLegacyLastGoodPath(scopeId);
        if (legacyFilePath == null && legacyLastGoodPath == null)
        {
            return false;
        }

        if (TrySelectMatchingLegacyState(
                scopeId,
                expectedSchemaHash,
                out var legacyState,
                out var legacySourcePath,
                throwIfOnlyHashInvalid: true))
        {
            MigrateLegacyState(scopeId, legacySourcePath, expectedSchemaHash);
            snapshots = ToSnapshots(legacyState);
            return true;
        }

        return false;
    }

    private bool TrySelectMatchingLegacyState(
        string scopeId,
        string expectedSchemaHash,
        out ProjectVariableStateFile state,
        out string sourcePath,
        bool throwIfOnlyHashInvalid = false)
    {
        state = new ProjectVariableStateFile();
        sourcePath = string.Empty;
        var legacyFilePath = GetLegacyFilePath(scopeId);
        var legacyLastGoodPath = GetLegacyLastGoodPath(scopeId);
        var candidates = new List<(ProjectVariableStateFile State, string SourcePath)>();
        var hashMismatchFound = false;
        if (legacyFilePath != null)
        {
            if (TryLoadMatchingStateFile(legacyFilePath, expectedSchemaHash, out var legacyState, out var legacyHashMismatch))
            {
                candidates.Add((legacyState, legacyFilePath));
            }
            else
            {
                hashMismatchFound |= legacyHashMismatch;
            }
        }

        if (legacyLastGoodPath != null)
        {
            if (TryLoadMatchingStateFile(legacyLastGoodPath, expectedSchemaHash, out var legacyLastGoodState, out var legacyLastGoodHashMismatch))
            {
                candidates.Add((legacyLastGoodState, legacyLastGoodPath));
            }
            else
            {
                hashMismatchFound |= legacyLastGoodHashMismatch;
            }
        }

        if (candidates.Count == 0)
        {
            if (throwIfOnlyHashInvalid && hashMismatchFound)
            {
                throw CreateStateHashMismatchException();
            }

            return false;
        }

        var selected = candidates
            .OrderByDescending(candidate => GetGeneration(candidate.State))
            .First();
        state = selected.State;
        sourcePath = selected.SourcePath;
        return true;
    }

    private bool TryLoadMatchingStateFile(
        string path,
        string expectedSchemaHash,
        out ProjectVariableStateFile state,
        out bool stateHashMismatch)
    {
        state = new ProjectVariableStateFile();
        stateHashMismatch = false;
        if (!_fileSystem.FileExists(path))
        {
            return false;
        }

        var json = _fileSystem.ReadAllText(path, Encoding.UTF8);
        if (!TryDeserialize(json, out state) ||
            !string.Equals(state.SchemaHash, expectedSchemaHash, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            ValidateOrComputeStateHash(state);
            return true;
        }
        catch (InvalidOperationException ex) when (IsStateHashMismatch(ex))
        {
            stateHashMismatch = true;
            return false;
        }
    }

    private void MigrateLegacyState(
        string scopeId,
        string sourcePath,
        string expectedSchemaHash)
    {
        _fileSystem.CreateDirectory(_basePath);
        _fileSystem.Copy(sourcePath, GetFilePath(scopeId), overwrite: true);
        TryCopyMatchingLegacyLastGood(scopeId, expectedSchemaHash);
        WriteRecoveryJournal(
            scopeId,
            "legacy-state-migrated",
            expectedSchemaHash,
            sourcePath,
            GetFilePath(scopeId));
    }

    private void TryCopyMatchingLegacyLastGood(string scopeId, string expectedSchemaHash)
    {
        var legacyLastGoodPath = GetLegacyLastGoodPath(scopeId);
        if (legacyLastGoodPath == null || !_fileSystem.FileExists(legacyLastGoodPath))
        {
            return;
        }

        var legacyLastGoodJson = _fileSystem.ReadAllText(legacyLastGoodPath, Encoding.UTF8);
        if (TryDeserialize(legacyLastGoodJson, out var legacyLastGoodState) &&
            string.Equals(legacyLastGoodState.SchemaHash, expectedSchemaHash, StringComparison.Ordinal))
        {
            try
            {
                ValidateOrComputeStateHash(legacyLastGoodState);
                _fileSystem.Copy(legacyLastGoodPath, GetLastGoodPath(scopeId), overwrite: true);
            }
            catch (InvalidOperationException ex) when (IsStateHashMismatch(ex))
            {
            }
        }
    }

    private void RecoverInterruptedSave(string scopeId, string filePath, string expectedSchemaHash)
    {
        var tempPath = GetTempPath(scopeId);
        if (!_fileSystem.FileExists(tempPath))
        {
            return;
        }

        if (_fileSystem.FileExists(filePath))
        {
            _fileSystem.DeleteFile(tempPath);
            WriteRecoveryJournal(
                scopeId,
                "interrupted-save-discarded-temp-main-present",
                expectedSchemaHash,
                sourcePath: tempPath,
                targetPath: filePath);
            return;
        }

        var tempJson = _fileSystem.ReadAllText(tempPath, Encoding.UTF8);
        if (!TryDeserialize(tempJson, out var tempState) ||
            !string.Equals(tempState.SchemaHash, expectedSchemaHash, StringComparison.Ordinal) ||
            !IsStateHashValid(tempState))
        {
            _fileSystem.DeleteFile(tempPath);
            WriteRecoveryJournal(
                scopeId,
                "interrupted-save-discarded-temp-invalid",
                expectedSchemaHash,
                sourcePath: tempPath,
                targetPath: null);
            return;
        }

        _fileSystem.Move(tempPath, filePath, overwrite: true);
        WriteRecoveryJournal(
            scopeId,
            "interrupted-save-promoted-temp",
            expectedSchemaHash,
            sourcePath: tempPath,
            targetPath: filePath);
    }

    private void WriteRecoveryJournal(
        string scopeId,
        string eventType,
        string schemaHash,
        string? sourcePath,
        string? targetPath)
    {
        try
        {
            var journalPath = GetJournalPath(scopeId);
            var existing = _fileSystem.FileExists(journalPath)
                ? _fileSystem.ReadAllText(journalPath, Encoding.UTF8).TrimEnd('\r', '\n')
                : string.Empty;
            var entry = new ProjectVariableStateRecoveryJournalEntry
            {
                EventType = eventType,
                ScopeId = scopeId,
                SchemaHash = schemaHash,
                SourcePath = sourcePath,
                TargetPath = targetPath,
                RecordedAtUtc = DateTimeOffset.UtcNow
            };
            var line = JsonSerializer.Serialize(entry, RecoveryJournalJsonOptions);
            var contents = string.IsNullOrWhiteSpace(existing)
                ? line + Environment.NewLine
                : existing + Environment.NewLine + line + Environment.NewLine;
            _fileSystem.WriteAllText(journalPath, contents, new UTF8Encoding(false));
        }
        catch
        {
            // Recovery must not fail because the recovery audit trail could not be written.
        }
    }

    private void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (_fileSystem.FileExists(tempPath))
            {
                _fileSystem.DeleteFile(tempPath);
            }
        }
        catch
        {
            // Preserve the original persistence error; a future Load can still recover any remaining temp file.
        }
    }

    private static string BuildStableFileName(string scopeId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(scopeId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool TryDeserialize(string json, out ProjectVariableStateFile state)
    {
        try
        {
            state = JsonSerializer.Deserialize<ProjectVariableStateFile>(json, ProjectVariableJson.Options)
                ?? new ProjectVariableStateFile();
            return state.SchemaVersion == 1;
        }
        catch (JsonException)
        {
            state = new ProjectVariableStateFile();
            return false;
        }
    }

    private static IReadOnlyList<ProjectVariableValueSnapshot> ToSnapshots(ProjectVariableStateFile state)
    {
        return state.Variables
            .Where(entry => entry.VariableId != Guid.Empty)
            .Select(entry => new ProjectVariableValueSnapshot(
                entry.VariableId,
                entry.Value.Clone(),
                entry.Version,
                entry.UpdatedAtUtc,
                entry.UpdatedBy,
                entry.RunId,
                entry.OperatorId))
            .ToList();
    }

    private static ProjectVariableStateMetadata ToMetadata(ProjectVariableStateFile state)
    {
        var actualStateHash = ValidateOrComputeStateHash(state);

        return new ProjectVariableStateMetadata(
            state.SchemaVersion,
            state.ScopeId,
            Math.Max(0, state.PersistenceRevision),
            state.SchemaHash,
            actualStateHash,
            state.SavedAtUtc,
            state.SaveId);
    }

    private static string ValidateOrComputeStateHash(ProjectVariableStateFile state)
    {
        var actualStateHash = ComputeStateHash(state.SchemaHash, state.Variables);
        if (!string.IsNullOrWhiteSpace(state.StateHash) &&
            !string.Equals(state.StateHash, actualStateHash, StringComparison.Ordinal))
        {
            throw CreateStateHashMismatchException();
        }

        return actualStateHash;
    }

    private static bool IsStateHashValid(ProjectVariableStateFile state)
    {
        try
        {
            ValidateOrComputeStateHash(state);
            return true;
        }
        catch (InvalidOperationException ex) when (IsStateHashMismatch(ex))
        {
            return false;
        }
    }

    private static InvalidOperationException CreateStateHashMismatchException() =>
        new("GV041: project global variable state hash does not match persisted content.");

    private static bool IsStateHashMismatch(InvalidOperationException ex) =>
        ex.Message.StartsWith("GV041:", StringComparison.Ordinal);

    private static string ComputeStateHash(string schemaHash, IReadOnlyList<ProjectVariableStateFileEntry> entries) =>
        ProjectVariableStateHash.Compute(
            schemaHash,
            entries
                .Where(entry => entry.VariableId != Guid.Empty)
                .Select(entry => new ProjectVariableValueSnapshot(
                    entry.VariableId,
                    entry.Value.Clone(),
                    entry.Version,
                    entry.UpdatedAtUtc,
                    entry.UpdatedBy,
                    entry.RunId,
                    entry.OperatorId))
                .ToList());

    private static long ComputeGeneration(IEnumerable<ProjectVariableValueSnapshot> snapshots)
    {
        return snapshots
            .Select(snapshot => Math.Max(0, snapshot.Version))
            .DefaultIfEmpty(0)
            .Max();
    }

    private static long GetGeneration(ProjectVariableStateFile state)
    {
        var variableGeneration = state.Variables
            .Select(entry => Math.Max(0, entry.Version))
            .DefaultIfEmpty(0)
            .Max();
        return Math.Max(Math.Max(0, state.Generation), variableGeneration);
    }

    private static JsonElement SerializeSnapshotValue(
        ProjectVariableValueSnapshot snapshot,
        IReadOnlyDictionary<Guid, ProjectGlobalVariableDefinition> definitionsById)
    {
        if (definitionsById.TryGetValue(snapshot.VariableId, out var definition) &&
            definition.ValueType == ProjectGlobalVariableValueType.Int64)
        {
            return snapshot.Value.ValueKind == JsonValueKind.String
                ? JsonSerializer.SerializeToElement(snapshot.Value.GetString() ?? string.Empty)
                : JsonSerializer.SerializeToElement(snapshot.Value.GetRawText());
        }

        return snapshot.Value.Clone();
    }

    private sealed class ProjectVariableStateFile
    {
        public int SchemaVersion { get; init; } = 1;

        public string ScopeId { get; init; } = string.Empty;

        public string SchemaHash { get; init; } = string.Empty;

        public string StateHash { get; init; } = string.Empty;

        public long PersistenceRevision { get; init; }

        public Guid? SaveId { get; init; }

        public long Generation { get; init; }

        public DateTimeOffset SavedAtUtc { get; init; }

        public List<ProjectVariableStateFileEntry> Variables { get; init; } = [];
    }

    private sealed class ProjectVariableStateFileEntry
    {
        public Guid VariableId { get; init; }

        public JsonElement Value { get; init; }

        public long Version { get; init; }

        public DateTimeOffset UpdatedAtUtc { get; init; }

        public ProjectVariableUpdatedBy UpdatedBy { get; init; }

        public Guid? RunId { get; init; }

        public Guid? OperatorId { get; init; }
    }

    private sealed class ProjectVariableStateRecoveryJournalEntry
    {
        public string EventType { get; init; } = string.Empty;

        public string ScopeId { get; init; } = string.Empty;

        public string SchemaHash { get; init; } = string.Empty;

        public string? SourcePath { get; init; }

        public string? TargetPath { get; init; }

        public DateTimeOffset RecordedAtUtc { get; init; }
    }
}

public interface IProjectVariableStateFileSystem
{
    void CreateDirectory(string path);

    bool FileExists(string path);

    string ReadAllText(string path, Encoding encoding);

    void WriteAllText(string path, string contents, Encoding encoding);

    void Copy(string sourceFileName, string destFileName, bool overwrite);

    void Move(string sourceFileName, string destFileName, bool overwrite);

    void DeleteFile(string path);
}

internal sealed class PhysicalProjectVariableStateFileSystem : IProjectVariableStateFileSystem
{
    public static PhysicalProjectVariableStateFileSystem Instance { get; } = new();

    private PhysicalProjectVariableStateFileSystem()
    {
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public bool FileExists(string path) => File.Exists(path);

    public string ReadAllText(string path, Encoding encoding) => File.ReadAllText(path, encoding);

    public void WriteAllText(string path, string contents, Encoding encoding)
    {
        var bytes = encoding.GetBytes(contents);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    public void Copy(string sourceFileName, string destFileName, bool overwrite) =>
        File.Copy(sourceFileName, destFileName, overwrite);

    public void Move(string sourceFileName, string destFileName, bool overwrite) =>
        File.Move(sourceFileName, destFileName, overwrite);

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
