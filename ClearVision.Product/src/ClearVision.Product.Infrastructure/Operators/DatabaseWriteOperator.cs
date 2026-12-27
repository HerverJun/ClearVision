using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators.DatabaseWrite;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "数据库写入",
    Description = "将输入数据写入 SQLite / SQL Server / MySQL 表。",
    CategoryId = OperatorCategoryId.OutputAndAuxiliary,
    IconName = "database",
    Keywords = new[] { "数据库", "写入", "存储", "SQL", "SQLite", "SQLServer", "MySQL", "Upsert" },
    Version = "1.2.0")]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[AlgorithmInfo(
    Name = "受服务端数据库 Profile 管控的多方言自动建表与幂等 Upsert 持久化",
    CoreApi = "IExecutionResourceProfileResolver.ResolveDatabase + IDatabaseWriteProvider(SQLite/SQLServer/MySQL) + JsonSerializer",
    ImplementationStrategy = "通过服务端 ProfileId 与表名白名单解析权威连接字符串、数据库方言与合法标识符表名，将输入 Data 序列化为紧凑 JSON 并生成或校验不超过 128 字符的 RecordId；利用 SHA-256 键控的有界建表缓存（上限 512）与引用计数互斥锁按需初始化结果表，并以最多 3 次线性退避重试处理瞬态异常执行参数化 Upsert。",
    TimeComplexity = "O(L)，L 为输入对象 JSON 序列化字节长度，受数据库磁盘或网络事务 I/O 主导",
    TypicalLatency = "本地 SQLite 通常 1~10 ms；局域网 SQL Server / MySQL 通常 3~30 ms",
    SpaceComplexity = "O(L) 序列化缓冲 + 最多 512 条静态建表状态缓存",
    SuitableUseCases = new[] { "将每件产品的视觉检测汇总指标、条码与时间戳以主键幂等更新（Upsert）方式持久化至本地 SQLite 或工厂关系型数据库。", "利用外部传入的工件条码或流水号作为 RecordId 防止重检时产生重复脏记录。" },
    UnsuitableUseCases = new[] { "直接将未压缩原始大图（ImageWrapper/Mat）塞入 Data 写入关系表 JSON 字段（图像落盘应使用图像保存算子，数据库仅存路径）。", "需要自定义多列宽表 Schema 映射的复杂报表写入（本算子统一写入标准 RecordId/DataJson/Timestamp 结构表）。" },
    KnownLimitations = new[] { "运行时实际使用的连接字符串、数据库类型与授权表名均由服务端 ProfileId 解析决定，表名仅允许字母或下划线开头并由字母、数字、下划线组成。", "显式传入非 null 的 RecordId 时不得为空白字符串，且最大长度不能超过 128 个字符。" },
    Dependencies = new[] { "Microsoft.Data.Sqlite", "Microsoft.Data.SqlClient", "MySqlConnector" }
)]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = true, Description = "待持久化的必填检测结果对象或字典，写入前自动序列化为紧凑 JSON 文本。")]
[InputPort("RecordId", "记录ID", PortDataType.String, IsRequired = false, Description = "可选的业务唯一主键（最长 128 字符，如产品条码）；未连接或为 null 时自动生成 32 位无连字符 GUID。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "记录成功通过建表校验并完成数据库 Upsert 提交时输出 true。")]
[OutputPort("RecordId", "记录ID", PortDataType.String, Description = "本次实际写入数据库的记录主键值（透传外部传入的 RecordId 或回显自动生成的 GUID）。")]
[OperatorParam("ProfileId", "数据库Profile", "string", DefaultValue = "", Description = "服务端预授权的数据库连接 Profile 标识（必填，运行时以此解析连接凭据、数据库类型与表名白名单）。")]
[OperatorParam("ConnectionString", "连接字符串", "string", DefaultValue = "", Description = "兼容保留的连接配置项；受控执行环境下实际连接串由服务端 ProfileId 安全托管下发，避免流程明文泄露凭据。")]
[OperatorParam("TableName", "表名", "string", DefaultValue = "InspectionResults", Description = "请求写入的目标数据表名（仅限字母/下划线开头加字母数字下划线，且须通过服务端 Profile 授权；留空默认 InspectionResults）。")]
[OperatorParam("DbType", "数据库类型", "enum", DefaultValue = "SQLite", Options = new[] { "SQLite|SQLite轻量库", "SQLServer|SQL Server数据库", "MySQL|MySQL数据库" }, Description = "目标关系型数据库引擎方言类型（运行时与所选服务端数据库 Profile 配置保持一致）。")]
public sealed class DatabaseWriteOperator : OperatorBase
{
    private const int CommandTimeoutSeconds = 5;
    private const int RetryAttempts = 3;
    private const int MaxRecordIdLength = 128;
    private const int MaxTableExistsCacheEntries = 512;

    private static readonly Regex ValidTableNameRegex = new(
        @"^[a-zA-Z_][a-zA-Z0-9_]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, byte> TableExistsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> TableExistsCacheOrder = new();
    private static readonly object TableExistsCacheLock = new();
    private static readonly ConcurrentDictionary<string, RefCountedSemaphore> TableEnsureLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };
    private static readonly IReadOnlyDictionary<string, IDatabaseWriteProvider> ProviderByDbType =
        new Dictionary<string, IDatabaseWriteProvider>(StringComparer.OrdinalIgnoreCase)
        {
            ["SQLite"] = new SqliteDatabaseWriteProvider(),
            ["SQLServer"] = new SqlServerDatabaseWriteProvider(),
            ["MySQL"] = new MySqlDatabaseWriteProvider()
        };

    private readonly IExecutionResourceProfileResolver _resourceProfileResolver;
    private readonly Func<string, IDatabaseWriteProvider?> _providerResolver;

    public override OperatorType OperatorType => OperatorType.DatabaseWrite;

    public DatabaseWriteOperator(ILogger<DatabaseWriteOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, ResolveProvider)
    {
    }

    public DatabaseWriteOperator(
        ILogger<DatabaseWriteOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver)
        : this(logger, resourceProfileResolver, ResolveProvider)
    {
    }

    internal DatabaseWriteOperator(
        ILogger<DatabaseWriteOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver,
        Func<string, IDatabaseWriteProvider?> providerResolver)
        : base(logger)
    {
        _resourceProfileResolver = resourceProfileResolver ??
            throw new ArgumentNullException(nameof(resourceProfileResolver));
        _providerResolver = providerResolver ?? throw new ArgumentNullException(nameof(providerResolver));
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
        {
            return OperatorExecutionOutput.Failure(
                $"Duplicate case-insensitive parameter '{duplicateParam}' is not allowed.");
        }

        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, ["Data", "RecordId"], out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (inputs == null || !inputs.TryGetValue("Data", out var data) || data == null)
        {
            return OperatorExecutionOutput.Failure("Input 'Data' is required.");
        }

        var profileId = GetRawStringParameter(@operator, "ProfileId", string.Empty);
        var requestedTableName = GetRawStringParameter(@operator, "TableName", "InspectionResults");
        if (string.IsNullOrWhiteSpace(requestedTableName))
        {
            requestedTableName = "InspectionResults";
        }

        var resolution = _resourceProfileResolver.ResolveDatabase(profileId, requestedTableName);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return OperatorExecutionOutput.Failure($"{resolution.Code}: {resolution.Message}");
        }

        var resource = resolution.Resource;
        if (!TryGetProvider(resource.DbType, out var provider))
        {
            return OperatorExecutionOutput.Failure("DbType must be one of: SQLite, SQLServer, MySQL.");
        }

        if (string.IsNullOrWhiteSpace(resource.ConnectionString))
        {
            return OperatorExecutionOutput.Failure("RESOURCE_DATABASE_PROFILE_INVALID: The server database profile is incomplete.");
        }

        var connectionString = resource.ConnectionString;
        var tableName = resource.TableName;

        if (!IsValidTableName(tableName))
        {
            return OperatorExecutionOutput.Failure(
                $"TableName '{tableName}' is invalid. Only letters, digits and underscore are allowed, and it must start with a letter or underscore.");
        }

        var (recordIdSuccess, recordId, recordIdErrorMessage) = ResolveRecordId(inputs);
        if (!recordIdSuccess)
        {
            return OperatorExecutionOutput.Failure(recordIdErrorMessage ?? "Invalid RecordId.");
        }

        if (!TrySerializeDataJson(data, out var dataJson, out var serializeError))
        {
            return OperatorExecutionOutput.Failure(serializeError);
        }

        var timestampUtc = DateTime.UtcNow;

        var writeResult = await WriteToDatabaseAsync(
            provider,
            connectionString,
            tableName,
            recordId,
            dataJson,
            timestampUtc,
            cancellationToken);

        if (!writeResult.success)
        {
            return OperatorExecutionOutput.Failure($"Database write failed: {writeResult.errorMessage}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Status"] = true,
            ["RecordId"] = recordId,
            ["TableName"] = tableName,
            ["DbType"] = provider.DbType,
            ["Timestamp"] = timestampUtc
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
        {
            return ValidationResult.Invalid(
                $"Duplicate case-insensitive parameter '{duplicateParam}' is not allowed.");
        }

        var profileId = GetRawStringParameter(@operator, "ProfileId", string.Empty);
        var requestedTableName = GetRawStringParameter(@operator, "TableName", "InspectionResults");
        if (string.IsNullOrWhiteSpace(requestedTableName))
        {
            requestedTableName = "InspectionResults";
        }

        var resolution = _resourceProfileResolver.ResolveDatabase(profileId, requestedTableName);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");
        }

        var resource = resolution.Resource;
        if (!TryGetProvider(resource.DbType, out _))
        {
            return ValidationResult.Invalid("DbType must be one of: SQLite, SQLServer, MySQL.");
        }

        if (string.IsNullOrWhiteSpace(resource.ConnectionString))
        {
            return ValidationResult.Invalid(
                "RESOURCE_DATABASE_PROFILE_INVALID: The server database profile is incomplete.");
        }

        if (!IsValidTableName(resource.TableName))
        {
            return ValidationResult.Invalid(
                "The server-authorized TableName is invalid. Only letters, digits and underscore are allowed, and it must start with a letter or underscore.");
        }

        return ValidationResult.Valid();
    }

    private static bool IsValidTableName(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName))
        {
            return false;
        }

        return ValidTableNameRegex.IsMatch(tableName);
    }

    private bool TryGetProvider(string dbType, out IDatabaseWriteProvider provider)
    {
        var resolvedProvider = _providerResolver(dbType);
        if (resolvedProvider != null)
        {
            provider = resolvedProvider;
            return true;
        }

        provider = null!;
        return false;
    }

    private static IDatabaseWriteProvider? ResolveProvider(string dbType) =>
        ProviderByDbType.TryGetValue(dbType, out var provider) ? provider : null;

    private static bool HasDuplicateCaseInsensitiveParameter(Operator @operator, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seen.Add(param.Name))
            {
                duplicateName = param.Name;
                return true;
            }
        }

        duplicateName = string.Empty;
        return false;
    }

    private static bool TrySerializeDataJson(object data, out string dataJson, out string error)
    {
        if (data is double d && !double.IsFinite(d) || data is float f && !float.IsFinite(f))
        {
            dataJson = string.Empty;
            error = "DATABASE_PAYLOAD_NONFINITE: Input 'Data' contains non-finite floating-point values (NaN/Infinity), which cannot be serialized as RFC 8259 JSON.";
            return false;
        }

        try
        {
            dataJson = JsonSerializer.Serialize(data, SerializerOptions);
            error = string.Empty;
            return true;
        }
        catch (ArgumentException ex)
        {
            dataJson = string.Empty;
            error = $"DATABASE_PAYLOAD_NONFINITE: Input 'Data' contains non-finite floating-point values or unsupported JSON numbers: {ex.Message}";
            return false;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            dataJson = string.Empty;
            error = $"DATABASE_PAYLOAD_SERIALIZATION_FAILED: Failed to serialize input 'Data' to JSON: {ex.Message}";
            return false;
        }
    }

    private static string GetRawStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters
            .FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (parameter == null)
        {
            return defaultValue;
        }

        if (!string.IsNullOrWhiteSpace(parameter.ValueJson))
        {
            try
            {
                return JsonSerializer.Deserialize<string>(parameter.ValueJson) ?? defaultValue;
            }
            catch (JsonException)
            {
                // Fall through to generic object formatting below.
            }
        }

        return parameter.Value?.ToString()?.Trim() ?? defaultValue;
    }

    private static (bool success, string recordId, string? errorMessage) ResolveRecordId(Dictionary<string, object> inputs)
    {
        if (!inputs.TryGetValue("RecordId", out var recordIdValue) || recordIdValue == null)
        {
            return (true, Guid.NewGuid().ToString("N"), null);
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(recordIdValue);
        if (unwrapped == null)
        {
            return (true, Guid.NewGuid().ToString("N"), null);
        }

        string? candidate;
        switch (unwrapped)
        {
            case string text:
                candidate = text.Trim();
                break;
            case double d when !double.IsFinite(d):
            case float f when !float.IsFinite(f):
                return (false, string.Empty, "Input 'RecordId' must be a finite scalar value.");
            case JsonNode:
            case JsonElement:
                return (false, string.Empty, "Input 'RecordId' must be a scalar value.");
            case IFormattable formattable:
                candidate = formattable.ToString(null, CultureInfo.InvariantCulture)?.Trim();
                break;
            default:
                candidate = Convert.ToString(unwrapped, CultureInfo.InvariantCulture)?.Trim();
                break;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return (false, string.Empty, "Input 'RecordId' cannot be empty when provided.");
        }

        if (candidate.Length > MaxRecordIdLength)
        {
            return (false, string.Empty, $"Input 'RecordId' exceeds {MaxRecordIdLength} characters.");
        }

        return (true, candidate, null);
    }

    private async Task<(bool success, string? errorMessage)> WriteToDatabaseAsync(
        IDatabaseWriteProvider provider,
        string connectionString,
        string tableName,
        string recordId,
        string dataJson,
        DateTime timestampUtc,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await using var connection = provider.CreateConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await provider.InitializeConnectionAsync(connection, cancellationToken);

                await EnsureTableExistsAsync(provider, connection, connectionString, tableName, cancellationToken);
                await ExecuteUpsertAsync(provider, connection, tableName, recordId, dataJson, timestampUtc, cancellationToken);

                Logger.LogInformation(
                    "[DatabaseWrite] Record {RecordId} was persisted to {DbType}.{TableName}.",
                    recordId,
                    provider.DbType,
                    tableName);

                return (true, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < RetryAttempts && provider.IsTransient(ex))
            {
                var delay = TimeSpan.FromMilliseconds(200 * attempt);
                Logger.LogWarning(
                    ex,
                    "[DatabaseWrite] Transient {DbType} failure on attempt {Attempt}/{RetryAttempts}, retrying after {DelayMs} ms.",
                    provider.DbType,
                    attempt,
                    RetryAttempts,
                    delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken);
            }
            catch (Exception ex)
            {
                Logger.LogError(
                    ex,
                    "[DatabaseWrite] Failed to persist record {RecordId} into {DbType}.{TableName}.",
                    recordId,
                    provider.DbType,
                    tableName);
                return (false, ex.Message);
            }
        }

        return (false, "Database write failed after all retry attempts.");
    }

    private static async Task ExecuteUpsertAsync(
        IDatabaseWriteProvider provider,
        DbConnection connection,
        string tableName,
        string recordId,
        string dataJson,
        DateTime timestampUtc,
        CancellationToken cancellationToken)
    {
        await using var upsertCommand = provider.CreateUpsertCommand(connection, tableName, recordId, dataJson, timestampUtc);
        upsertCommand.CommandTimeout = CommandTimeoutSeconds;
        await upsertCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EnsureTableExistsAsync(
        IDatabaseWriteProvider provider,
        DbConnection connection,
        string connectionString,
        string tableName,
        CancellationToken cancellationToken)
    {
        var cacheKey = BuildTableCacheKey(provider.DbType, connectionString, tableName);
        if (IsTableKnown(cacheKey))
        {
            return;
        }

        var guard = AcquireTableEnsureLock(cacheKey);
        var hasGuard = false;

        try
        {
            await guard.Semaphore.WaitAsync(cancellationToken);
            hasGuard = true;

            if (IsTableKnown(cacheKey))
            {
                return;
            }

            await using var ensureTableCommand = provider.CreateEnsureTableCommand(connection, tableName);
            ensureTableCommand.CommandTimeout = CommandTimeoutSeconds;
            await ensureTableCommand.ExecuteNonQueryAsync(cancellationToken);
            MarkTableKnown(cacheKey);
        }
        finally
        {
            if (hasGuard)
            {
                guard.Semaphore.Release();
            }

            ReleaseTableEnsureLock(cacheKey, guard);
        }
    }

    private static bool IsTableKnown(string cacheKey)
    {
        lock (TableExistsCacheLock)
        {
            return TableExistsCache.ContainsKey(cacheKey);
        }
    }

    private static void MarkTableKnown(string cacheKey)
    {
        lock (TableExistsCacheLock)
        {
            if (TableExistsCache.ContainsKey(cacheKey))
            {
                return;
            }

            TableExistsCache[cacheKey] = 1;
            TableExistsCacheOrder.Enqueue(cacheKey);

            while (TableExistsCache.Count > MaxTableExistsCacheEntries &&
                   TableExistsCacheOrder.TryDequeue(out var oldestKey))
            {
                TableExistsCache.Remove(oldestKey);
            }
        }
    }

    private static RefCountedSemaphore AcquireTableEnsureLock(string cacheKey)
    {
        while (true)
        {
            var entry = TableEnsureLocks.GetOrAdd(cacheKey, static _ => new RefCountedSemaphore());
            lock (entry)
            {
                if (!entry.IsRetired)
                {
                    entry.RefCount++;
                    return entry;
                }
            }

            TableEnsureLocks.TryRemove(new KeyValuePair<string, RefCountedSemaphore>(cacheKey, entry));
        }
    }

    private static void ReleaseTableEnsureLock(string cacheKey, RefCountedSemaphore entry)
    {
        var shouldDispose = false;
        lock (entry)
        {
            entry.RefCount--;
            if (entry.RefCount == 0)
            {
                entry.IsRetired = true;
                shouldDispose = TableEnsureLocks.TryRemove(new KeyValuePair<string, RefCountedSemaphore>(cacheKey, entry));
            }
        }

        if (shouldDispose)
        {
            entry.Dispose();
        }
    }

    private static string BuildTableCacheKey(string dbType, string connectionString, string tableName)
    {
        var hash = ComputeConnectionHash(connectionString);
        return $"{dbType}|{hash}|{tableName}";
    }

    private static string ComputeConnectionHash(string connectionString)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(connectionString));
        return Convert.ToHexString(bytes);
    }

    private sealed class RefCountedSemaphore : IDisposable
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int RefCount { get; set; }

        public bool IsRetired { get; set; }

        public void Dispose()
        {
            Semaphore.Dispose();
        }
    }
}
