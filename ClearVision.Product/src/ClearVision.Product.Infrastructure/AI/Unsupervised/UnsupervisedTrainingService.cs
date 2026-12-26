using System.Collections.Concurrent;
using ClearVision.Product.Infrastructure.AI.Anomaly;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.AI.Unsupervised;

public sealed class UnsupervisedTrainRequest
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Scenario { get; set; } = UnsupervisedScenario.VariationModel;
    public List<string> OkImagePaths { get; set; } = [];
    public List<string>? ValidationOkImagePaths { get; set; }
    public List<string>? ValidationNgImagePaths { get; set; }
    public UnsupervisedRoiRect? Roi { get; set; }

    // VariationModel 参数
    public string EstimationMode { get; set; } = VariationModelBuildOptions.EstimationMedianMad;
    public int EdgeToleranceDilateRadius { get; set; } = 1;
    public bool UseColor { get; set; } = false;
    public bool EnablePhaseAlignment { get; set; } = true;
    public double AbsThreshold { get; set; } = 15.0;
    public double VarThreshold { get; set; } = 3.0;

    // PatchCore 参数
    public string FeatureExtractorId { get; set; } = AnomalyDetectionCore.FeatureExtractorLabGradientStats;
    public string? EmbeddingModelPath { get; set; }
    public string? EmbeddingManifestPath { get; set; }
    public int PatchSize { get; set; } = 32;
    public int PatchStride { get; set; } = 16;
    public double CoresetRatio { get; set; } = 0.2;

    // ColorAnomaly 参数
    public int ColorPatchSize { get; set; } = 16;
    public int ColorPatchStride { get; set; } = 8;
}

public sealed class UnsupervisedEvaluateRequest
{
    public List<string> OkImagePaths { get; set; } = [];
    public List<string> NgImagePaths { get; set; } = [];
    public double? Threshold { get; set; }
    public double? AbsThreshold { get; set; }
    public double? VarThreshold { get; set; }
    public int? MinDefectArea { get; set; }
    public double? MinAbnormalAreaRatio { get; set; }
    public bool IncludePreviews { get; set; } = true;
    public int MaxPreviewCount { get; set; } = 24;
    public bool PersistSummary { get; set; } = true;
}

public sealed record UnsupervisedSampleEvaluationItem(
    string FilePath,
    string FileName,
    string ExpectedLabel,
    double Score,
    bool PredictedAnomaly,
    int DefectCount,
    double? AbnormalAreaRatio,
    string? PreviewImageBase64,
    string? HeatmapImageBase64,
    string? Error);

public sealed record UnsupervisedEvaluateResponse(
    string ModelId,
    string Scenario,
    double ThresholdUsed,
    ThresholdRecommendation Recommendation,
    IReadOnlyList<UnsupervisedSampleEvaluationItem> Samples);

public sealed class UnsupervisedJobStatus
{
    public string JobId { get; init; } = string.Empty;
    public string Scenario { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Status { get; set; } = "queued"; // queued | running | completed | failed | cancelled
    public int ProgressPercent { get; set; }
    public string StageMessage { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public UnsupervisedModelRecord? Model { get; set; }
    public UnsupervisedEvaluateResponse? InitialEvaluation { get; set; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// 通用无监督训练、验证与样本上传编排服务：
/// 统一调度 VariationModel / PatchCore / ColorAnomaly 三大无监督场景建库，
/// 实施单机单任务并发门禁（避免抢占 CPU/内存），并复用对应推理算子内核进行 100% 同源验证。
/// </summary>
public sealed class UnsupervisedTrainingService
{
    private const int MaxJobHistory = 24;
    private const int MaxSamplesPerJob = 500;
    private const int MaxUploadBytes = 25 * 1024 * 1024;

    private readonly UnsupervisedModelStore _store;
    private readonly ILogger<UnsupervisedTrainingService> _logger;
    private readonly string _uploadRootDir;
    private readonly object _jobLock = new();
    private readonly ConcurrentDictionary<string, UnsupervisedJobStatus> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _jobTokens = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeJobId;

    public UnsupervisedTrainingService(
        UnsupervisedModelStore store,
        ILogger<UnsupervisedTrainingService> logger,
        string? uploadRootDir = null)
    {
        _store = store;
        _logger = logger;
        _uploadRootDir = Path.GetFullPath(
            string.IsNullOrWhiteSpace(uploadRootDir)
                ? Path.Combine(AppContext.BaseDirectory, "App_Data", "UnsupervisedUploads")
                : uploadRootDir);
        Directory.CreateDirectory(_uploadRootDir);
    }

    public UnsupervisedModelStore Store => _store;

    public IReadOnlyList<UnsupervisedJobStatus> ListJobs()
    {
        return _jobs.Values
            .OrderByDescending(j => j.CreatedAtUtc)
            .Take(MaxJobHistory)
            .ToList();
    }

    public UnsupervisedJobStatus? GetJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return null;
        return _jobs.TryGetValue(jobId.Trim(), out var status) ? status : null;
    }

    public bool CancelJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return false;
        if (_jobTokens.TryGetValue(jobId.Trim(), out var cts))
        {
            cts.Cancel();
            return true;
        }

        return false;
    }

    public async Task<ScannedSampleImage> SaveUploadedSampleAsync(
        byte[] bytes,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        if (bytes == null || bytes.Length == 0)
        {
            throw new ArgumentException("上传图像内容为空。");
        }

        if (bytes.Length > MaxUploadBytes)
        {
            throw new ArgumentException("单张样本图超过 25MB 上限。");
        }

        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tif" or ".tiff"))
        {
            ext = ".png";
        }

        var safeBase = new string((Path.GetFileNameWithoutExtension(fileName ?? "sample"))
            .Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            .Take(48)
            .ToArray());
        if (string.IsNullOrWhiteSpace(safeBase))
        {
            safeBase = "sample";
        }

        Directory.CreateDirectory(_uploadRootDir);
        var savedName = $"{safeBase}_{Guid.NewGuid():N}"[..Math.Min(safeBase.Length + 9, 58)] + ext;
        var fullPath = Path.Combine(_uploadRootDir, savedName);
        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

        return new ScannedSampleImage(fullPath, Path.GetFileName(fullPath), bytes.Length);
    }

    public byte[] RenderThumbnailJpeg(string imagePath, int maxSide = 240)
    {
        var resolved = UnsupervisedModelStore.ValidateLocalImageFilePath(imagePath);
        using var mat = Cv2.ImRead(resolved, ImreadModes.Color);
        if (mat.Empty())
        {
            throw new InvalidOperationException($"无法解码样本图：{resolved}");
        }

        return EncodeResizedJpeg(mat, Math.Clamp(maxSide, 64, 640));
    }

    public UnsupervisedJobStatus StartTrainingJob(UnsupervisedTrainRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scenario = UnsupervisedScenario.Normalize(request.Scenario);
        var modelName = string.IsNullOrWhiteSpace(request.Name)
            ? $"{ResolveScenarioDisplayPrefix(scenario)}_{DateTime.Now:yyyyMMdd_HHmmss}"
            : request.Name.Trim();

        if (request.OkImagePaths == null || request.OkImagePaths.Count == 0)
        {
            throw new ArgumentException("请至少导入合格品（OK）样本图像后再启动建库。");
        }

        var validatedOk = request.OkImagePaths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSamplesPerJob)
            .Select(UnsupervisedModelStore.ValidateLocalImageFilePath)
            .ToList();

        if (scenario == UnsupervisedScenario.VariationModel && validatedOk.Count < 2)
        {
            throw new ArgumentException("统计黄金模板（VariationModel）建库至少需要 2 张 OK 样本图。");
        }

        var validatedValOk = (request.ValidationOkImagePaths ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .Select(UnsupervisedModelStore.ValidateLocalImageFilePath)
            .ToList();
        var validatedValNg = (request.ValidationNgImagePaths ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .Select(UnsupervisedModelStore.ValidateLocalImageFilePath)
            .ToList();

        UnsupervisedJobStatus status;
        CancellationTokenSource cts;
        lock (_jobLock)
        {
            if (_activeJobId != null &&
                _jobs.TryGetValue(_activeJobId, out var running) &&
                running.Status is "queued" or "running")
            {
                throw new InvalidOperationException($"已有建库任务「{running.Name}」正在运行，请等待完成或取消后再启动新任务。");
            }

            var jobId = $"job_{Guid.NewGuid():N}"[..16];
            status = new UnsupervisedJobStatus
            {
                JobId = jobId,
                Scenario = scenario,
                Name = modelName,
                Status = "queued",
                ProgressPercent = 0,
                StageMessage = "已加入建库队列..."
            };
            cts = new CancellationTokenSource();
            _jobs[jobId] = status;
            _jobTokens[jobId] = cts;
            _activeJobId = jobId;
            PruneOldJobsUnsafe();
        }

        _ = Task.Run(() => RunJobAsync(status, request, scenario, modelName, validatedOk, validatedValOk, validatedValNg, cts.Token));
        return status;
    }

    public async Task<UnsupervisedEvaluateResponse> EvaluateModelAsync(
        string modelId,
        UnsupervisedEvaluateRequest request,
        CancellationToken cancellationToken = default)
    {
        var record = _store.GetById(modelId)
            ?? throw new KeyNotFoundException($"无监督模型不存在：{modelId}");
        if (!File.Exists(record.ArtifactPath))
        {
            throw new FileNotFoundException($"模型资产文件丢失：{record.ArtifactPath}", record.ArtifactPath);
        }

        var okPaths = (request.OkImagePaths ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(300)
            .Select(UnsupervisedModelStore.ValidateLocalImageFilePath)
            .ToList();
        var ngPaths = (request.NgImagePaths ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(300)
            .Select(UnsupervisedModelStore.ValidateLocalImageFilePath)
            .ToList();

        if (okPaths.Count == 0 && ngPaths.Count == 0)
        {
            throw new ArgumentException("请至少提供 1 张 OK 或 NG 验证图像。");
        }

        var thresholdUsed = Math.Clamp(request.Threshold ?? record.ActiveThreshold, 0.01, 1.0);
        var maxPreview = request.IncludePreviews ? Math.Clamp(request.MaxPreviewCount, 0, 48) : 0;

        return await Task.Run(() =>
        {
            var items = new List<UnsupervisedSampleEvaluationItem>(okPaths.Count + ngPaths.Count);
            var okScores = new List<double>(okPaths.Count);
            var ngScores = new List<double>(ngPaths.Count);

            var allInputs = okPaths.Select(p => (Path: p, Expected: "OK"))
                .Concat(ngPaths.Select(p => (Path: p, Expected: "NG")))
                .ToList();

            var previewCount = 0;

            if (record.Scenario == UnsupervisedScenario.VariationModel)
            {
                var asset = VariationModelCore.Load(record.ArtifactPath);
                var absT = request.AbsThreshold ?? ReadDoubleParam(record.Parameters, "AbsThreshold", asset.RecommendedAbsThreshold);
                var varT = request.VarThreshold ?? ReadDoubleParam(record.Parameters, "VarThreshold", asset.RecommendedVarThreshold);
                var minArea = request.MinDefectArea ?? 20;
                var align = ReadBoolParam(record.Parameters, "EnablePhaseAlignment", true);

                foreach (var entry in allInputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    items.Add(EvaluateSingleVariation(entry.Path, entry.Expected, asset, record.ArtifactPath, absT, varT, thresholdUsed, minArea, align, ref previewCount, maxPreview, okScores, ngScores));
                }
            }
            else if (record.Scenario == UnsupervisedScenario.PatchCore)
            {
                var bank = SimplePatchCoreDetector.Load(record.ArtifactPath);
                SimplePatchCoreOptions? overrideOpts = null;
                if (AnomalyDetectionCore.RequiresOnnxEmbedding(bank.FeatureExtractorId))
                {
                    var embPath = !string.IsNullOrWhiteSpace(record.CompanionModelPath) ? record.CompanionModelPath : bank.EmbeddingModelPath;
                    var manPath = !string.IsNullOrWhiteSpace(record.CompanionManifestPath) ? record.CompanionManifestPath : bank.EmbeddingManifestPath;
                    var identity = AnomalyEmbeddingManifest.LoadAndValidate(manPath, embPath);
                    overrideOpts = new SimplePatchCoreOptions
                    {
                        PatchSize = bank.PatchSize,
                        PatchStride = bank.PatchStride,
                        Backbone = bank.Backbone,
                        FeatureExtractorId = bank.FeatureExtractorId,
                        EmbeddingModelPath = embPath,
                        EmbeddingManifestPath = identity.ManifestPath,
                        EmbeddingModelSha256 = identity.ModelSha256,
                        PreprocessFingerprint = identity.PreprocessFingerprint,
                        EmbeddingPreprocess = identity.Preprocess
                    };
                }

                foreach (var entry in allInputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    items.Add(EvaluateSinglePatchCore(entry.Path, entry.Expected, bank, overrideOpts, thresholdUsed, ref previewCount, maxPreview, okScores, ngScores));
                }
            }
            else if (record.Scenario == UnsupervisedScenario.ColorAnomaly)
            {
                var asset = ColorAnomalyCore.Load(record.ArtifactPath);
                var minAreaRatio = request.MinAbnormalAreaRatio ?? asset.RecommendedAreaRatioThreshold;
                var minArea = request.MinDefectArea ?? 25;

                foreach (var entry in allInputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    items.Add(EvaluateSingleColorAnomaly(entry.Path, entry.Expected, asset, record.ArtifactPath, thresholdUsed, minAreaRatio, minArea, ref previewCount, maxPreview, okScores, ngScores));
                }
            }
            else
            {
                throw new InvalidOperationException($"Unsupported scenario: {record.Scenario}");
            }

            var rec = UnsupervisedThresholdAdvisor.Recommend(okScores, ngScores, fallbackThreshold: thresholdUsed);
            if (request.PersistSummary)
            {
                var summary = BuildValidationSummaryFromPredictions(items, rec);
                _store.UpdateMetadata(record.Id, validationSummary: summary);
            }

            return new UnsupervisedEvaluateResponse(record.Id, record.Scenario, thresholdUsed, rec, items);
        }, cancellationToken);
    }

    private async Task RunJobAsync(
        UnsupervisedJobStatus status,
        UnsupervisedTrainRequest request,
        string scenario,
        string modelName,
        List<string> okPaths,
        List<string> valOkPaths,
        List<string> valNgPaths,
        CancellationToken ct)
    {
        string? allocatedModelDir = null;
        var modelPublished = false;
        try
        {
            UpdateJob(status, "running", 5, $"准备读取 {okPaths.Count} 张正常品（OK）样本...");
            var modelId = $"unsup_{Guid.NewGuid():N}"[..16];
            var modelDir = _store.AllocateModelDirectory(modelId);
            allocatedModelDir = modelDir;

            UnsupervisedModelRecord record = scenario switch
            {
                UnsupervisedScenario.VariationModel => BuildVariationModel(status, modelId, modelDir, modelName, request, okPaths, ct),
                UnsupervisedScenario.PatchCore => BuildPatchCoreModel(status, modelId, modelDir, modelName, request, okPaths, ct),
                UnsupervisedScenario.ColorAnomaly => BuildColorAnomalyModel(status, modelId, modelDir, modelName, request, okPaths, ct),
                _ => throw new InvalidOperationException($"Unsupported scenario: {scenario}")
            };

            ct.ThrowIfCancellationRequested();
            _store.Upsert(record);
            modelPublished = true;

            UnsupervisedEvaluateResponse? evalResult = null;
            if (valOkPaths.Count > 0 || valNgPaths.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                UpdateJob(status, "running", 86, "正在验证集上抽测并自动校准阈值...");
                var initialEval = await EvaluateModelAsync(record.Id, new UnsupervisedEvaluateRequest
                {
                    OkImagePaths = valOkPaths,
                    NgImagePaths = valNgPaths,
                    IncludePreviews = false,
                    PersistSummary = false
                }, ct);

                ct.ThrowIfCancellationRequested();
                var calibratedThreshold = initialEval.Recommendation.RecommendedThreshold;
                record = _store.UpdateMetadata(record.Id, activeThreshold: calibratedThreshold) ?? record;

                UpdateJob(status, "running", 93, "正在以校准阈值复核验证指标与可视化结果...");
                evalResult = await EvaluateModelAsync(record.Id, new UnsupervisedEvaluateRequest
                {
                    OkImagePaths = valOkPaths,
                    NgImagePaths = valNgPaths,
                    Threshold = calibratedThreshold,
                    IncludePreviews = true,
                    MaxPreviewCount = 16,
                    PersistSummary = true
                }, ct);
                record = _store.GetById(record.Id) ?? record;
            }

            ct.ThrowIfCancellationRequested();
            status.Model = record;
            status.InitialEvaluation = evalResult;
            UpdateJob(status, "completed", 100, "无监督模型建库完成，已自动归档至全局模型库。");
        }
        catch (OperationCanceledException)
        {
            if (!modelPublished && !string.IsNullOrWhiteSpace(allocatedModelDir) && Directory.Exists(allocatedModelDir))
            {
                try { Directory.Delete(allocatedModelDir, recursive: true); } catch { /* ignore cleanup failure */ }
            }

            UpdateJob(status, "cancelled", status.ProgressPercent, "建库任务已取消。");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UnsupervisedTraining] Job {JobId} failed.", status.JobId);
            status.ErrorMessage = ex.Message;
            UpdateJob(status, "failed", status.ProgressPercent, $"建库失败：{ex.Message}");
        }
        finally
        {
            if (_jobTokens.TryRemove(status.JobId, out var cts))
            {
                cts.Dispose();
            }

            lock (_jobLock)
            {
                if (string.Equals(_activeJobId, status.JobId, StringComparison.OrdinalIgnoreCase))
                {
                    _activeJobId = null;
                }
            }
        }
    }

    private UnsupervisedModelRecord BuildVariationModel(
        UnsupervisedJobStatus status,
        string modelId,
        string modelDir,
        string modelName,
        UnsupervisedTrainRequest request,
        List<string> okPaths,
        CancellationToken ct)
    {
        var targetChannels = request.UseColor ? 3 : 1;
        var sampleBuffers = new List<byte[]>(okPaths.Count);
        int width = 0, height = 0;
        Mat? refGray = null;

        try
        {
            for (var i = 0; i < okPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var mat = LoadValidatedSampleMat(okPaths[i], UnsupervisedScenario.VariationModel);

                if (width == 0)
                {
                    var roi = request.Roi;
                    if (roi != null && roi.Width > 0 && roi.Height > 0)
                    {
                        var x = Math.Clamp(roi.X, 0, Math.Max(0, mat.Width - 1));
                        var y = Math.Clamp(roi.Y, 0, Math.Max(0, mat.Height - 1));
                        width = Math.Clamp(roi.Width, 1, mat.Width - x);
                        height = Math.Clamp(roi.Height, 1, mat.Height - y);
                    }
                    else
                    {
                        width = mat.Width;
                        height = mat.Height;
                    }

                    if (request.EnablePhaseAlignment)
                    {
                        refGray = VariationModelOperator.CreateReferenceGray32F(mat, width, height, request.Roi);
                    }
                }

                var bytes = VariationModelOperator.PrepareSampleBytes(mat, width, height, targetChannels, request.Roi, i == 0 ? null : refGray);
                sampleBuffers.Add(bytes);
                UpdateJob(status, "running", 10 + (int)(55.0 * (i + 1) / okPaths.Count), $"读取并对齐样本 ({i + 1}/{okPaths.Count})...");
            }
        }
        finally
        {
            refGray?.Dispose();
        }

        UpdateJob(status, "running", 70, "正在计算逐像素均值与稳健标准差容差包络...");
        ct.ThrowIfCancellationRequested();
        var asset = VariationModelCore.BuildFromSamples(width, height, targetChannels, sampleBuffers, new VariationModelBuildOptions
        {
            EstimationMode = request.EstimationMode,
            EdgeToleranceDilateRadius = request.EdgeToleranceDilateRadius,
            UseColor = request.UseColor,
            DefaultAbsThreshold = request.AbsThreshold,
            DefaultVarThreshold = request.VarThreshold,
            Roi = request.Roi
        });

        ct.ThrowIfCancellationRequested();
        var fileName = "variation_model.cvvar";
        var artifactPath = Path.Combine(modelDir, fileName);
        VariationModelCore.Save(artifactPath, asset);
        var info = new FileInfo(artifactPath);

        return new UnsupervisedModelRecord
        {
            Id = modelId,
            Name = modelName,
            Description = request.Description?.Trim() ?? string.Empty,
            Scenario = UnsupervisedScenario.VariationModel,
            OperatorType = UnsupervisedScenario.ResolveOperatorTypeName(UnsupervisedScenario.VariationModel),
            ArtifactFileName = fileName,
            ArtifactPath = artifactPath,
            ArtifactSha256 = VariationModelCore.ComputeFileSha256(artifactPath),
            ArtifactSizeBytes = info.Length,
            RecommendedThreshold = asset.RecommendedScoreThreshold,
            ActiveThreshold = asset.RecommendedScoreThreshold,
            TrainingSampleCount = asset.TrainingImageCount,
            Parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Width"] = asset.Width,
                ["Height"] = asset.Height,
                ["Channels"] = asset.Channels,
                ["EstimationMode"] = asset.EstimationMode,
                ["EdgeToleranceDilateRadius"] = asset.EdgeToleranceDilateRadius,
                ["AbsThreshold"] = asset.RecommendedAbsThreshold,
                ["VarThreshold"] = asset.RecommendedVarThreshold,
                ["EnablePhaseAlignment"] = request.EnablePhaseAlignment
            }
        };
    }

    private UnsupervisedModelRecord BuildPatchCoreModel(
        UnsupervisedJobStatus status,
        string modelId,
        string modelDir,
        string modelName,
        UnsupervisedTrainRequest request,
        List<string> okPaths,
        CancellationToken ct)
    {
        var extractorId = string.IsNullOrWhiteSpace(request.FeatureExtractorId)
            ? AnomalyDetectionCore.FeatureExtractorLabGradientStats
            : request.FeatureExtractorId.Trim().ToLowerInvariant();
        if (!AnomalyDetectionCore.IsSupportedFeatureExtractor(extractorId))
        {
            throw new ArgumentException($"不支持的特征提取器：{extractorId}");
        }

        string? companionModelPath = null;
        string? companionManifestPath = null;
        string modelSha = string.Empty;
        string preprocessFingerprint = string.Empty;
        AnomalyEmbeddingPreprocessSpec? preprocessSpec = null;

        if (AnomalyDetectionCore.RequiresOnnxEmbedding(extractorId))
        {
            if (string.IsNullOrWhiteSpace(request.EmbeddingModelPath) || string.IsNullOrWhiteSpace(request.EmbeddingManifestPath))
            {
                throw new ArgumentException($"使用 {extractorId} 特征提取器时必须同时指定 EmbeddingModelPath 与 EmbeddingManifestPath。");
            }

            companionModelPath = Path.GetFullPath(request.EmbeddingModelPath.Trim());
            var identity = AnomalyEmbeddingManifest.LoadAndValidate(request.EmbeddingManifestPath.Trim(), companionModelPath);
            companionManifestPath = identity.ManifestPath;
            modelSha = identity.ModelSha256;
            preprocessFingerprint = identity.PreprocessFingerprint;
            preprocessSpec = identity.Preprocess;
        }

        var mats = new List<Mat>(okPaths.Count);
        try
        {
            for (var i = 0; i < okPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var mat = LoadValidatedSampleMat(okPaths[i], UnsupervisedScenario.PatchCore);
                mats.Add(mat);

                UpdateJob(status, "running", 10 + (int)(35.0 * (i + 1) / okPaths.Count), $"加载正常样本 ({i + 1}/{okPaths.Count})...");
            }

            var options = new SimplePatchCoreOptions
            {
                PatchSize = Math.Clamp(request.PatchSize, AnomalyDetectionCore.MinPatchSize, AnomalyDetectionCore.MaxPatchSize),
                PatchStride = Math.Clamp(request.PatchStride, AnomalyDetectionCore.MinPatchStride, AnomalyDetectionCore.MaxPatchStride),
                CoresetRatio = Math.Clamp(request.CoresetRatio, AnomalyDetectionCore.MinCoresetRatio, AnomalyDetectionCore.MaxCoresetRatio),
                Backbone = AnomalyDetectionCore.BackboneSimplePatchCore,
                FeatureExtractorId = extractorId,
                EmbeddingModelPath = companionModelPath ?? string.Empty,
                EmbeddingManifestPath = companionManifestPath ?? string.Empty,
                EmbeddingModelSha256 = modelSha,
                PreprocessFingerprint = preprocessFingerprint,
                EmbeddingPreprocess = preprocessSpec,
                Roi = request.Roi
            };

            UpdateJob(status, "running", 55, $"正在提取 PatchCore 特征并执行 Coreset 子采样（{extractorId}）...");
            ct.ThrowIfCancellationRequested();
            var bank = SimplePatchCoreDetector.BuildFeatureBank(mats, options);

            ct.ThrowIfCancellationRequested();
            var fileName = "feature_bank.json";
            var artifactPath = Path.Combine(modelDir, fileName);
            SimplePatchCoreDetector.Save(artifactPath, bank);
            var info = new FileInfo(artifactPath);

            // 使用部分训练样本自检估算推荐阈值
            var probeCount = Math.Min(mats.Count, 12);
            var probeScores = new List<double>(probeCount);
            for (var i = 0; i < probeCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var res = SimplePatchCoreDetector.Analyze(mats[i], bank, 0.35, options);
                probeScores.Add(res.Score);
                res.Heatmap.Dispose();
                res.ScoreMap.Dispose();
                res.Mask.Dispose();
            }

            var rec = UnsupervisedThresholdAdvisor.Recommend(probeScores, null, fallbackThreshold: 0.35);

            return new UnsupervisedModelRecord
            {
                Id = modelId,
                Name = modelName,
                Description = request.Description?.Trim() ?? string.Empty,
                Scenario = UnsupervisedScenario.PatchCore,
                OperatorType = UnsupervisedScenario.ResolveOperatorTypeName(UnsupervisedScenario.PatchCore),
                ArtifactFileName = fileName,
                ArtifactPath = artifactPath,
                ArtifactSha256 = UnsupervisedModelStore.ComputeFileSha256(artifactPath),
                ArtifactSizeBytes = info.Length,
                CompanionModelPath = companionModelPath,
                CompanionManifestPath = companionManifestPath,
                FeatureExtractorId = bank.FeatureExtractorId,
                RecommendedThreshold = rec.RecommendedThreshold,
                ActiveThreshold = rec.RecommendedThreshold,
                TrainingSampleCount = bank.TrainingImageCount,
                Parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["FeatureExtractorId"] = bank.FeatureExtractorId,
                    ["PatchSize"] = bank.PatchSize,
                    ["PatchStride"] = bank.PatchStride,
                    ["CoresetRatio"] = options.CoresetRatio,
                    ["FeatureVectorCount"] = bank.Features.Count,
                    ["FeatureLength"] = bank.FeatureLength
                }
            };
        }
        finally
        {
            foreach (var mat in mats)
            {
                mat.Dispose();
            }
        }
    }

    private UnsupervisedModelRecord BuildColorAnomalyModel(
        UnsupervisedJobStatus status,
        string modelId,
        string modelDir,
        string modelName,
        UnsupervisedTrainRequest request,
        List<string> okPaths,
        CancellationToken ct)
    {
        var labSamples = new List<(int Width, int Height, byte[] LabBytes)>(okPaths.Count);
        for (var i = 0; i < okPaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var mat = LoadValidatedSampleMat(okPaths[i], UnsupervisedScenario.ColorAnomaly);

            labSamples.Add(ColorAnomalyOperator.ExtractSampleLab(mat, request.Roi));
            UpdateJob(status, "running", 10 + (int)(55.0 * (i + 1) / okPaths.Count), $"转换 CIE Lab 并提取色彩样本 ({i + 1}/{okPaths.Count})...");
        }

        UpdateJob(status, "running", 75, "正在拟合 6 维 Lab 色彩与纹理多元高斯正常包络...");
        ct.ThrowIfCancellationRequested();
        var asset = ColorAnomalyCore.BuildFromLabSamples(labSamples, new ColorAnomalyBuildOptions
        {
            PatchSize = request.ColorPatchSize,
            PatchStride = request.ColorPatchStride,
            Roi = request.Roi
        });

        ct.ThrowIfCancellationRequested();
        var fileName = "color_anomaly.cvcolor.json";
        var artifactPath = Path.Combine(modelDir, fileName);
        ColorAnomalyCore.Save(artifactPath, asset);
        var info = new FileInfo(artifactPath);

        return new UnsupervisedModelRecord
        {
            Id = modelId,
            Name = modelName,
            Description = request.Description?.Trim() ?? string.Empty,
            Scenario = UnsupervisedScenario.ColorAnomaly,
            OperatorType = UnsupervisedScenario.ResolveOperatorTypeName(UnsupervisedScenario.ColorAnomaly),
            ArtifactFileName = fileName,
            ArtifactPath = artifactPath,
            ArtifactSha256 = ColorAnomalyCore.ComputeFileSha256(artifactPath),
            ArtifactSizeBytes = info.Length,
            RecommendedThreshold = asset.RecommendedScoreThreshold,
            ActiveThreshold = asset.RecommendedScoreThreshold,
            TrainingSampleCount = asset.TrainingImageCount,
            Parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ColorSpace"] = asset.ColorSpace,
                ["PatchSize"] = asset.PatchSize,
                ["PatchStride"] = asset.PatchStride,
                ["TrainingPatchCount"] = asset.TrainingPatchCount,
                ["MinAbnormalAreaRatio"] = asset.RecommendedAreaRatioThreshold
            }
        };
    }

    private static UnsupervisedSampleEvaluationItem EvaluateSingleVariation(
        string filePath,
        string expected,
        VariationModelAsset asset,
        string modelPath,
        double absT,
        double varT,
        double scoreThreshold,
        int minArea,
        bool align,
        ref int previewCount,
        int maxPreview,
        List<double> okScores,
        List<double> ngScores)
    {
        try
        {
            using var mat = LoadValidatedSampleMat(filePath, UnsupervisedScenario.VariationModel);

            var output = VariationModelOperator.EvaluateMat(mat, asset, modelPath, absT, varT, scoreThreshold, minArea, 3, align, 24.0);
            if (!output.IsSuccess || output.OutputData == null)
            {
                return FailedEval(filePath, expected, output.ErrorMessage ?? "推理失败");
            }

            try
            {
                var score = Convert.ToDouble(output.OutputData["AnomalyScore"]);
                var isAnomaly = Convert.ToBoolean(output.OutputData["IsAnomaly"]);
                var defectCount = Convert.ToInt32(output.OutputData["DefectCount"]);
                RecordScore(expected, score, okScores, ngScores);

                string? visB64 = null;
                string? mapB64 = null;
                if (previewCount < maxPreview)
                {
                    visB64 = TryEncodeWrapper(output.OutputData["Image"]);
                    mapB64 = TryEncodeWrapper(output.OutputData["DiffMap"]);
                    previewCount++;
                }

                return new UnsupervisedSampleEvaluationItem(
                    filePath, Path.GetFileName(filePath), expected,
                    Math.Round(score, 4), isAnomaly, defectCount, null, visB64, mapB64, null);
            }
            finally
            {
                DisposeOutputWrappers(output.OutputData);
            }
        }
        catch (Exception ex)
        {
            return FailedEval(filePath, expected, ex.Message);
        }
    }

    private static UnsupervisedSampleEvaluationItem EvaluateSinglePatchCore(
        string filePath,
        string expected,
        SimplePatchCoreFeatureBank bank,
        SimplePatchCoreOptions? overrideOpts,
        double threshold,
        ref int previewCount,
        int maxPreview,
        List<double> okScores,
        List<double> ngScores)
    {
        try
        {
            using var mat = LoadValidatedSampleMat(filePath, UnsupervisedScenario.PatchCore);

            var res = SimplePatchCoreDetector.Analyze(mat, bank, threshold, overrideOpts);
            try
            {
                RecordScore(expected, res.Score, okScores, ngScores);
                string? visB64 = null;
                string? mapB64 = null;
                if (previewCount < maxPreview)
                {
                    using var roiVis = ApplyRoiForPreview(mat, bank.Roi);
                    using var overlay = new Mat();
                    Cv2.AddWeighted(roiVis, 0.55, res.Heatmap, 0.45, 0, overlay);
                    visB64 = Convert.ToBase64String(EncodeResizedJpeg(overlay, 480));
                    mapB64 = Convert.ToBase64String(EncodeResizedJpeg(res.Heatmap, 480));
                    previewCount++;
                }

                return new UnsupervisedSampleEvaluationItem(
                    filePath, Path.GetFileName(filePath), expected,
                    Math.Round(res.Score, 4), res.IsAnomaly, res.IsAnomaly ? 1 : 0, null, visB64, mapB64, null);
            }
            finally
            {
                res.Heatmap.Dispose();
                res.ScoreMap.Dispose();
                res.Mask.Dispose();
            }
        }
        catch (Exception ex)
        {
            return FailedEval(filePath, expected, ex.Message);
        }
    }

    private static UnsupervisedSampleEvaluationItem EvaluateSingleColorAnomaly(
        string filePath,
        string expected,
        ColorAnomalyModelAsset asset,
        string modelPath,
        double threshold,
        double minAreaRatio,
        int minArea,
        ref int previewCount,
        int maxPreview,
        List<double> okScores,
        List<double> ngScores)
    {
        try
        {
            using var mat = LoadValidatedSampleMat(filePath, UnsupervisedScenario.ColorAnomaly);

            var output = ColorAnomalyOperator.EvaluateMat(mat, asset, modelPath, threshold, minAreaRatio, minArea);
            if (!output.IsSuccess || output.OutputData == null)
            {
                return FailedEval(filePath, expected, output.ErrorMessage ?? "推理失败");
            }

            try
            {
                var score = Convert.ToDouble(output.OutputData["AnomalyScore"]);
                var areaRatio = Convert.ToDouble(output.OutputData["AbnormalAreaRatio"]);
                var isAnomaly = Convert.ToBoolean(output.OutputData["IsAnomaly"]);
                var defectCount = Convert.ToInt32(output.OutputData["DefectCount"]);
                RecordScore(expected, score, okScores, ngScores);

                string? visB64 = null;
                string? mapB64 = null;
                if (previewCount < maxPreview)
                {
                    visB64 = TryEncodeWrapper(output.OutputData["Image"]);
                    mapB64 = TryEncodeWrapper(output.OutputData["AnomalyMap"]);
                    previewCount++;
                }

                return new UnsupervisedSampleEvaluationItem(
                    filePath, Path.GetFileName(filePath), expected,
                    Math.Round(score, 4), isAnomaly, defectCount, Math.Round(areaRatio, 5), visB64, mapB64, null);
            }
            finally
            {
                DisposeOutputWrappers(output.OutputData);
            }
        }
        catch (Exception ex)
        {
            return FailedEval(filePath, expected, ex.Message);
        }
    }

    private static void RecordScore(string expected, double score, List<double> okScores, List<double> ngScores)
    {
        if (string.Equals(expected, "NG", StringComparison.OrdinalIgnoreCase))
        {
            ngScores.Add(score);
        }
        else
        {
            okScores.Add(score);
        }
    }

    internal static UnsupervisedValidationSummary BuildValidationSummaryFromPredictions(
        IReadOnlyList<UnsupervisedSampleEvaluationItem> items,
        ThresholdRecommendation recommendation)
    {
        var validOk = items
            .Where(x => string.IsNullOrEmpty(x.Error) && !string.Equals(x.ExpectedLabel, "NG", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var validNg = items
            .Where(x => string.IsNullOrEmpty(x.Error) && string.Equals(x.ExpectedLabel, "NG", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var actualOkPassRate = validOk.Count == 0
            ? 1.0
            : Math.Round(validOk.Count(x => !x.PredictedAnomaly) / (double)validOk.Count, 4);
        double? actualNgDetectRate = validNg.Count == 0
            ? null
            : Math.Round(validNg.Count(x => x.PredictedAnomaly) / (double)validNg.Count, 4);

        return new UnsupervisedValidationSummary
        {
            OkCount = validOk.Count,
            NgCount = validNg.Count,
            OkPassRate = actualOkPassRate,
            NgDetectionRate = actualNgDetectRate,
            OkMaxScore = recommendation.OkMaxScore,
            NgMinScore = recommendation.NgMinScore,
            RecommendedThreshold = recommendation.RecommendedThreshold,
            Strategy = recommendation.Strategy,
            EvaluatedAtUtc = DateTime.UtcNow
        };
    }

    private static Mat LoadValidatedSampleMat(string filePath, string scenario)
    {
        var mat = Cv2.ImRead(filePath, ImreadModes.Unchanged);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidOperationException($"无法解码图像：{filePath}");
        }

        try
        {
            var depth = mat.Depth();
            var channels = mat.Channels();
            if (depth != MatType.CV_8U)
            {
                throw new InvalidOperationException(
                    $"图像「{Path.GetFileName(filePath)}」位深不支持（仅支持 8 位无符号图像 CV_8U，与部署态算子输入契约保持一致）。");
            }

            if (scenario == UnsupervisedScenario.VariationModel)
            {
                if (channels is not (1 or 3))
                {
                    throw new InvalidOperationException(
                        $"图像「{Path.GetFileName(filePath)}」通道数不支持（VariationModel 仅支持 1 通道灰度或 3 通道 BGR 图像，当前为 {channels} 通道）。");
                }
            }
            else if (channels != 3)
            {
                throw new InvalidOperationException(
                    $"图像「{Path.GetFileName(filePath)}」为 {channels} 通道，当前场景与部署态推理契约要求 8 位 3 通道 BGR 彩色图像（灰度图请改用统计黄金模板或先转换色彩空间）。");
            }

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static Mat ApplyRoiForPreview(Mat mat, UnsupervisedRoiRect? roi)
    {
        if (roi == null || roi.Width <= 0 || roi.Height <= 0)
        {
            return mat.Clone();
        }

        var x = Math.Clamp(roi.X, 0, Math.Max(0, mat.Width - 1));
        var y = Math.Clamp(roi.Y, 0, Math.Max(0, mat.Height - 1));
        var w = Math.Clamp(roi.Width, 1, mat.Width - x);
        var h = Math.Clamp(roi.Height, 1, mat.Height - y);
        return new Mat(mat, new Rect(x, y, w, h)).Clone();
    }

    private static UnsupervisedSampleEvaluationItem FailedEval(string filePath, string expected, string error) =>
        new(filePath, Path.GetFileName(filePath), expected, 0.0, false, 0, null, null, null, error);

    private static string? TryEncodeWrapper(object? obj)
    {
        if (obj is ImageWrapper wrapper)
        {
            var mat = wrapper.GetMat();
            if (!mat.Empty())
            {
                return Convert.ToBase64String(EncodeResizedJpeg(mat, 480));
            }
        }

        return null;
    }

    private static void DisposeOutputWrappers(Dictionary<string, object> outputs)
    {
        foreach (var value in outputs.Values)
        {
            if (value is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private static byte[] EncodeResizedJpeg(Mat mat, int maxSide)
    {
        Mat? resized = null;
        try
        {
            var target = mat;
            var longest = Math.Max(mat.Width, mat.Height);
            if (longest > maxSide)
            {
                var scale = maxSide / (double)longest;
                resized = new Mat();
                Cv2.Resize(mat, resized, new Size(Math.Max(1, (int)(mat.Width * scale)), Math.Max(1, (int)(mat.Height * scale))), 0, 0, InterpolationFlags.Area);
                target = resized;
            }

            Cv2.ImEncode(".jpg", target, out var buffer, [new ImageEncodingParam(ImwriteFlags.JpegQuality, 82)]);
            return buffer;
        }
        finally
        {
            resized?.Dispose();
        }
    }

    private static void UpdateJob(UnsupervisedJobStatus status, string state, int progress, string message)
    {
        status.Status = state;
        status.ProgressPercent = Math.Clamp(progress, 0, 100);
        status.StageMessage = message;
        status.UpdatedAtUtc = DateTime.UtcNow;
    }

    private void PruneOldJobsUnsafe()
    {
        if (_jobs.Count <= MaxJobHistory) return;
        foreach (var old in _jobs.Values
                     .Where(j => j.Status is "completed" or "failed" or "cancelled")
                     .OrderBy(j => j.CreatedAtUtc)
                     .Take(_jobs.Count - MaxJobHistory))
        {
            _jobs.TryRemove(old.JobId, out _);
        }
    }

    private static string ResolveScenarioDisplayPrefix(string scenario) => scenario switch
    {
        UnsupervisedScenario.VariationModel => "黄金模板",
        UnsupervisedScenario.PatchCore => "异常检测",
        UnsupervisedScenario.ColorAnomaly => "颜色分布",
        _ => "无监督模型"
    };

    private static double ReadDoubleParam(Dictionary<string, object?> parameters, string key, double fallback)
    {
        if (!parameters.TryGetValue(key, out var raw) || raw == null) return fallback;
        if (raw is System.Text.Json.JsonElement el && el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetDouble(out var d))
        {
            return d;
        }

        return double.TryParse(raw.ToString(), out var parsed) ? parsed : fallback;
    }

    private static bool ReadBoolParam(Dictionary<string, object?> parameters, string key, bool fallback)
    {
        if (!parameters.TryGetValue(key, out var raw) || raw == null) return fallback;
        if (raw is System.Text.Json.JsonElement el && el.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
        {
            return el.GetBoolean();
        }

        return bool.TryParse(raw.ToString(), out var parsed) ? parsed : fallback;
    }
}
