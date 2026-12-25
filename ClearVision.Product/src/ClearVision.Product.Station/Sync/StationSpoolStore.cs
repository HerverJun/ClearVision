using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Station.Sync;

public sealed class StationSpoolStore
{
    private const int MinStaleRecordsBeforeCompaction = 128;
    private const int MaxStaleRecordsBeforeCompaction = 1000;

    private readonly object _syncRoot = new();
    private readonly string _directoryPath;
    private readonly string _spoolFilePath;
    private readonly string _stateFilePath;
    private readonly int _maxBufferedResults;
    private readonly int _staleRecordCompactionThreshold;
    private readonly long _maxSpoolBytes;
    private readonly TimeSpan _maxSpoolAge;
    private readonly ILogger<StationSpoolStore> _logger;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    private readonly List<StationResultSummaryDto> _pendingResults = [];
    private readonly Dictionary<long, long> _estimatedBytesBySequence = [];
    private StationSpoolState _state = new();
    private bool _stateCorruptedOnLoad;
    private int _staleSpoolRecords;
    private long _estimatedPendingBytes;
    private long _cachedSpoolBytes = -1;
    private DateTime _lastSpoolBytesTime = DateTime.MinValue;

    public StationSpoolStore(
        IOptions<StationSyncOptions> options,
        ILogger<StationSpoolStore> logger)
    {
        _logger = logger;
        _maxBufferedResults = Math.Max(1, options.Value.MaxBufferedResults);
        _staleRecordCompactionThreshold = Math.Clamp(
            _maxBufferedResults / 10,
            MinStaleRecordsBeforeCompaction,
            MaxStaleRecordsBeforeCompaction);
        _maxSpoolBytes = Math.Max(1, options.Value.MaxSpoolMb) * 1024L * 1024L;
        _maxSpoolAge = TimeSpan.FromDays(Math.Max(1, options.Value.MaxSpoolDays));
        _directoryPath = string.IsNullOrWhiteSpace(options.Value.ResolvedSpoolDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearVisionStation",
                "spool")
            : options.Value.ResolvedSpoolDirectory;
        _spoolFilePath = Path.Combine(_directoryPath, "station-results.jsonl");
        _stateFilePath = Path.Combine(_directoryPath, "station-sync-state.json");

        Directory.CreateDirectory(_directoryPath);
        Load();
    }

    public long AckedSequenceId
    {
        get
        {
            lock (_syncRoot)
            {
                return _state.AckedSequenceId;
            }
        }
    }

    public (long FromSequenceId, long ThroughSequenceId) GetPendingUnavailableRange()
    {
        lock (_syncRoot)
        {
            if (_state.UnavailableThroughSequenceId <= _state.ReportedUnavailableThroughSequenceId)
            {
                return (0, 0);
            }

            var fromSequenceId = _state.UnavailableFromSequenceId > 0
                ? _state.UnavailableFromSequenceId
                : _state.ReportedUnavailableThroughSequenceId + 1;
            fromSequenceId = Math.Max(fromSequenceId, _state.ReportedUnavailableThroughSequenceId + 1);
            fromSequenceId = Math.Min(fromSequenceId, _state.UnavailableThroughSequenceId);
            return (fromSequenceId, _state.UnavailableThroughSequenceId);
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _pendingResults.Count(result => result.SequenceId > _state.AckedSequenceId);
            }
        }
    }

    public long SpoolBytes
    {
        get
        {
            lock (_syncRoot)
            {
                var now = DateTime.Now;
                if (_cachedSpoolBytes < 0 || now - _lastSpoolBytesTime > TimeSpan.FromSeconds(5))
                {
                    _cachedSpoolBytes = ComputeDirectoryBytesSafe(_directoryPath);
                    _lastSpoolBytesTime = now;
                }
                return _cachedSpoolBytes;
            }
        }
    }

    private static long ComputeDirectoryBytesSafe(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(path).Length;
                }
                catch (FileNotFoundException)
                {
                }
                catch (IOException)
                {
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
        }

        return total;
    }

    public StationResultSummaryDto Enqueue(StationResultSummaryDto summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        lock (_syncRoot)
        {
            var nextSequenceId = Math.Max(_state.NextSequenceId + 1, _state.AckedSequenceId + 1);
            summary.SequenceId = nextSequenceId;
            if (string.IsNullOrWhiteSpace(summary.MessageId))
            {
                summary.MessageId = $"result_{summary.StationId}_{nextSequenceId}_{Guid.NewGuid():N}";
            }

            if (summary.CreatedAtUtc == default)
            {
                summary.CreatedAtUtc = DateTimeOffset.UtcNow;
            }

            _state.NextSequenceId = nextSequenceId;
            var cloned = Clone(summary);
            AddPendingResultLocked(cloned);

            var dropped = TrimOverflowLocked();
            var shouldPersistSummary = _pendingResults.Any(result => result.SequenceId == nextSequenceId);
            if (shouldPersistSummary)
            {
                AppendResultLocked(summary);
            }

            _staleSpoolRecords += dropped.Count(result => result.SequenceId != nextSequenceId);
            SaveStateLocked();
            CompactSpoolIfNeededLocked();

            return Clone(summary);
        }
    }

    public IReadOnlyList<StationResultSummaryDto> GetPendingBatch(int take)
    {
        lock (_syncRoot)
        {
            return _pendingResults
                .Where(result => result.SequenceId > _state.AckedSequenceId)
                .OrderBy(result => result.SequenceId)
                .Take(Math.Max(1, take))
                .Select(Clone)
                .ToList();
        }
    }

    public void Acknowledge(long ackedSequenceId)
    {
        lock (_syncRoot)
        {
            if (ackedSequenceId <= _state.AckedSequenceId)
            {
                return;
            }

            _state.AckedSequenceId = ackedSequenceId;
            if (_state.UnavailableThroughSequenceId > 0 &&
                ackedSequenceId >= _state.UnavailableThroughSequenceId)
            {
                _state.ReportedUnavailableThroughSequenceId = Math.Max(
                    _state.ReportedUnavailableThroughSequenceId,
                    _state.UnavailableThroughSequenceId);
                _state.UnavailableFromSequenceId = 0;
            }

            var removed = RemovePendingResultsWhereLocked(result => result.SequenceId <= ackedSequenceId);
            _staleSpoolRecords += removed;
            SaveStateLocked();
            CompactSpoolIfNeededLocked();
        }
    }

    public void AcknowledgeUnavailableThrough(long sequenceId)
    {
        if (sequenceId <= 0)
        {
            return;
        }

        lock (_syncRoot)
        {
            if (sequenceId <= _state.ReportedUnavailableThroughSequenceId)
            {
                return;
            }

            _state.ReportedUnavailableThroughSequenceId = sequenceId;
            if (_state.ReportedUnavailableThroughSequenceId >= _state.UnavailableThroughSequenceId)
            {
                _state.UnavailableFromSequenceId = 0;
            }

            SaveStateLocked();
        }
    }

    public void ReconcileServerCursor(long serverAckedSequenceId)
    {
        lock (_syncRoot)
        {
            var normalizedServerAck = Math.Max(0, serverAckedSequenceId);
            // 若 Studio 重建或更换数据库导致服务端游标回退到本机已确认清理的水位之前，
            // 将本机已不可重放的历史前缀登记为待上报缺口，由 ReportResultGap 对账后再续传新结果。
            if (_state.AckedSequenceId <= normalizedServerAck)
            {
                return;
            }

            var fromSequenceId = normalizedServerAck + 1;
            var throughSequenceId = _state.AckedSequenceId;
            if (_pendingResults.Any(result => result.SequenceId == fromSequenceId))
            {
                return;
            }

            _state.UnavailableFromSequenceId = _state.UnavailableFromSequenceId <= 0
                ? fromSequenceId
                : Math.Min(_state.UnavailableFromSequenceId, fromSequenceId);
            _state.UnavailableThroughSequenceId = Math.Max(_state.UnavailableThroughSequenceId, throughSequenceId);
            if (_state.ReportedUnavailableThroughSequenceId > normalizedServerAck)
            {
                _state.ReportedUnavailableThroughSequenceId = normalizedServerAck;
            }

            SaveStateLocked();
        }
    }

    private void Load()
    {
        lock (_syncRoot)
        {
            _state = LoadState();
            _pendingResults.Clear();
            _estimatedBytesBySequence.Clear();
            _estimatedPendingBytes = 0;

            if (File.Exists(_spoolFilePath))
            {
                var loadedSequences = new HashSet<long>();
                foreach (var line in File.ReadLines(_spoolFilePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        var summary = JsonSerializer.Deserialize<StationResultSummaryDto>(line, _jsonOptions);
                        if (summary == null || summary.SequenceId <= _state.AckedSequenceId)
                        {
                            continue;
                        }

                        if (!loadedSequences.Add(summary.SequenceId))
                        {
                            _logger.LogWarning(
                                "Skipped duplicate Station spool sequence while loading. SequenceId={SequenceId}",
                                summary.SequenceId);
                            continue;
                        }

                        AddPendingResultLocked(summary);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load Station spool line.");
                    }
                }
            }

            if (_pendingResults.Count > 0)
            {
                _pendingResults.Sort((left, right) => left.SequenceId.CompareTo(right.SequenceId));
                _state.NextSequenceId = Math.Max(
                    _state.NextSequenceId,
                    _pendingResults[^1].SequenceId);
            }
            else if (_stateCorruptedOnLoad)
            {
                // 状态文件损坏且无待重放条目时，使用毫秒时间戳高水位并记录不可用区间，防止序号回绕到 1 被 Studio 判重丢弃
                var highWatermark = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _state.NextSequenceId = Math.Max(_state.NextSequenceId, highWatermark);
                _state.AckedSequenceId = Math.Max(_state.AckedSequenceId, highWatermark);
                _state.UnavailableFromSequenceId = 1;
                _state.UnavailableThroughSequenceId = Math.Max(_state.UnavailableThroughSequenceId, highWatermark);
                _logger.LogError(
                    "Recovered corrupted Station spool state using monotonic high-watermark {HighWatermark} to prevent sequence collision.",
                    highWatermark);
            }

            TrimOverflowLocked();
            RewriteSpoolLocked();
            SaveStateLocked();
        }
    }

    private StationSpoolState LoadState()
    {
        if (!File.Exists(_stateFilePath))
        {
            return new StationSpoolState();
        }

        try
        {
            var json = File.ReadAllText(_stateFilePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<StationSpoolState>(json, _jsonOptions);
            if (parsed == null)
            {
                throw new InvalidDataException("Station spool state JSON deserialized to null.");
            }

            return parsed;
        }
        catch (Exception ex)
        {
            _stateCorruptedOnLoad = true;
            BackupCorruptStateFile();
            _logger.LogError(ex, "Failed to load Station spool state; corrupt file backed up.");
            return new StationSpoolState();
        }
    }

    private void BackupCorruptStateFile()
    {
        try
        {
            var backupPath = $"{_stateFilePath}.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}.{Guid.NewGuid():N}";
            File.Copy(_stateFilePath, backupPath, overwrite: false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to back up corrupted Station spool state file.");
        }
    }

    private void AppendResultLocked(StationResultSummaryDto summary)
    {
        var line = JsonSerializer.Serialize(summary, _jsonOptions);
        File.AppendAllText(_spoolFilePath, line + Environment.NewLine, Encoding.UTF8);
        InvalidateCachedSpoolBytesLocked();
    }

    private void RewriteSpoolLocked()
    {
        var tempPath = $"{_spoolFilePath}.{Guid.NewGuid():N}.tmp";
        using (var stream = File.Create(tempPath))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            foreach (var result in _pendingResults.OrderBy(result => result.SequenceId))
            {
                writer.WriteLine(JsonSerializer.Serialize(result, _jsonOptions));
            }
        }

        File.Move(tempPath, _spoolFilePath, overwrite: true);
        _staleSpoolRecords = 0;
        InvalidateCachedSpoolBytesLocked();
    }

    private void SaveStateLocked()
    {
        var tempPath = $"{_stateFilePath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(_state, _jsonOptions);
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, _stateFilePath, overwrite: true);
        InvalidateCachedSpoolBytesLocked();
    }

    private void CompactSpoolIfNeededLocked()
    {
        if (_staleSpoolRecords <= 0)
        {
            return;
        }

        if (_staleSpoolRecords < _staleRecordCompactionThreshold &&
            GetFileLength(_spoolFilePath) <= _maxSpoolBytes)
        {
            return;
        }

        RewriteSpoolLocked();
    }

    private void InvalidateCachedSpoolBytesLocked()
    {
        _cachedSpoolBytes = -1;
        _lastSpoolBytesTime = DateTime.MinValue;
    }

    private static long GetFileLength(string path)
    {
        return File.Exists(path)
            ? new FileInfo(path).Length
            : 0;
    }

    private List<StationResultSummaryDto> TrimOverflowLocked()
    {
        _pendingResults.Sort((left, right) => left.SequenceId.CompareTo(right.SequenceId));
        var dropped = new List<StationResultSummaryDto>();
        var cutoffUtc = DateTimeOffset.UtcNow - _maxSpoolAge;

        while (_pendingResults.Count > 0 &&
               _pendingResults[0].CreatedAtUtc != default &&
               _pendingResults[0].CreatedAtUtc < cutoffUtc)
        {
            dropped.Add(RemovePendingResultAtLocked(0));
        }

        if (_pendingResults.Count > _maxBufferedResults)
        {
            var overflowCount = _pendingResults.Count - _maxBufferedResults;
            for (var i = 0; i < overflowCount; i++)
            {
                dropped.Add(RemovePendingResultAtLocked(0));
            }
        }

        while (_pendingResults.Count > 0 && _estimatedPendingBytes > _maxSpoolBytes)
        {
            dropped.Add(RemovePendingResultAtLocked(0));
        }

        if (dropped.Count == 0)
        {
            return dropped;
        }

        var droppedFromId = dropped.Min(result => result.SequenceId);
        var cutoffSequenceId = dropped.Max(result => result.SequenceId);
        _state.AckedSequenceId = Math.Max(_state.AckedSequenceId, cutoffSequenceId);
        if (_state.UnavailableThroughSequenceId <= _state.ReportedUnavailableThroughSequenceId)
        {
            _state.UnavailableFromSequenceId = droppedFromId;
        }
        else if (_state.UnavailableFromSequenceId <= 0)
        {
            _state.UnavailableFromSequenceId = droppedFromId;
        }
        else
        {
            _state.UnavailableFromSequenceId = Math.Min(_state.UnavailableFromSequenceId, droppedFromId);
        }

        _state.UnavailableThroughSequenceId = Math.Max(_state.UnavailableThroughSequenceId, cutoffSequenceId);

        _logger.LogWarning(
            "Dropped Station spool records due to capacity limit. Range={FromSequenceId}-{ToSequenceId}",
            droppedFromId,
            cutoffSequenceId);

        return dropped;
    }

    private void AddPendingResultLocked(StationResultSummaryDto summary)
    {
        var lineBytes = EstimateSpoolLineBytes(summary);
        _pendingResults.Add(summary);
        _estimatedBytesBySequence[summary.SequenceId] = lineBytes;
        _estimatedPendingBytes += lineBytes;
    }

    private StationResultSummaryDto RemovePendingResultAtLocked(int index)
    {
        var removed = _pendingResults[index];
        _pendingResults.RemoveAt(index);
        if (_estimatedBytesBySequence.Remove(removed.SequenceId, out var lineBytes))
        {
            _estimatedPendingBytes = Math.Max(0, _estimatedPendingBytes - lineBytes);
        }

        return removed;
    }

    private int RemovePendingResultsWhereLocked(Predicate<StationResultSummaryDto> predicate)
    {
        var removedCount = 0;
        for (var i = _pendingResults.Count - 1; i >= 0; i--)
        {
            var item = _pendingResults[i];
            if (!predicate(item))
            {
                continue;
            }

            _pendingResults.RemoveAt(i);
            if (_estimatedBytesBySequence.Remove(item.SequenceId, out var lineBytes))
            {
                _estimatedPendingBytes = Math.Max(0, _estimatedPendingBytes - lineBytes);
            }

            removedCount++;
        }

        return removedCount;
    }

    private long EstimateSpoolLineBytes(StationResultSummaryDto result)
    {
        return Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, _jsonOptions)) + Environment.NewLine.Length;
    }

    private static StationResultSummaryDto Clone(StationResultSummaryDto summary)
    {
        return new StationResultSummaryDto
        {
            SchemaVersion = summary.SchemaVersion,
            StationId = summary.StationId,
            LineName = summary.LineName,
            SequenceId = summary.SequenceId,
            MessageId = summary.MessageId,
            RunId = summary.RunId,
            PackageId = summary.PackageId,
            PackageName = summary.PackageName,
            PackageVersion = summary.PackageVersion,
            PackageFlowHash = summary.PackageFlowHash,
            ExecutionFlowHash = summary.ExecutionFlowHash,
            FlowHash = summary.FlowHash,
            ProjectRevision = summary.ProjectRevision,
            DecisionConfigurationHash = summary.DecisionConfigurationHash,
            ExecutionSnapshotId = summary.ExecutionSnapshotId,
            ExecutionRunMode = summary.ExecutionRunMode,
            ImageId = summary.ImageId,
            Outcome = summary.Outcome,
            InspectionStatus = summary.InspectionStatus,
            ExecutionOutcome = summary.ExecutionOutcome,
            DecisionOutcome = summary.DecisionOutcome,
            HasJudgmentSignal = summary.HasJudgmentSignal,
            DecisionSource = summary.DecisionSource,
            ReasonCode = summary.ReasonCode,
            ExecutionTimeMs = summary.ExecutionTimeMs,
            DiagnosticCode = summary.DiagnosticCode,
            DiagnosticMessage = summary.DiagnosticMessage,
            PrimaryOutputsPreview = new Dictionary<string, string?>(summary.PrimaryOutputsPreview, StringComparer.OrdinalIgnoreCase),
            StartedAtUtc = summary.StartedAtUtc,
            CompletedAtUtc = summary.CompletedAtUtc,
            CreatedAtUtc = summary.CreatedAtUtc
        };
    }

    private sealed class StationSpoolState
    {
        public long NextSequenceId { get; set; }

        public long AckedSequenceId { get; set; }

        public long UnavailableFromSequenceId { get; set; }

        public long UnavailableThroughSequenceId { get; set; }

        public long ReportedUnavailableThroughSequenceId { get; set; }
    }
}
