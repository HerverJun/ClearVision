// GpuAvailabilityChecker.cs
// DirectML

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// GPU可用性检测器 - P3阶段O3.1 GPU加速基础设施
/// 安全检测CUDA、TensorRT、DirectML等GPU加速后端
/// </summary>
public static class GpuAvailabilityChecker
{
    private static readonly ILogger? Logger;
    private static readonly Lazy<GpuInfo> CachedInfo = new(DetectGpuInfo);

    /// <summary>
    /// 获取GPU信息（缓存）
    /// </summary>
    public static GpuInfo Info => CachedInfo.Value;

    /// <summary>
    /// 是否可用CUDA加速
    /// </summary>
    public static bool IsCudaAvailable => CachedInfo.Value.CudaAvailable;

    /// <summary>
    /// 是否可用TensorRT加速
    /// </summary>
    public static bool IsTensorRtAvailable => CachedInfo.Value.TensorRtAvailable;

    /// <summary>
    /// 是否可用DirectML加速（Windows）
    /// </summary>
    public static bool IsDirectMlAvailable => CachedInfo.Value.DirectMlAvailable;

    /// <summary>
    /// 静态构造函数
    /// </summary>
    static GpuAvailabilityChecker()
    {
        // 使用静态日志或空实现
        Logger = null;
    }

    /// <summary>
    /// 检测GPU信息（内部方法）
    /// </summary>
    private static GpuInfo DetectGpuInfo()
    {
        var info = new GpuInfo
        {
            DetectionTime = DateTime.UtcNow,
            Platform = RuntimeInformation.OSDescription
        };

        try
        {
            // 1. 检测CUDA
            info.CudaAvailable = DetectCuda(out var cudaVersion);
            info.CudaVersion = cudaVersion;

            // 2. 检测TensorRT（依赖CUDA）
            if (info.CudaAvailable)
            {
                info.TensorRtAvailable = DetectTensorRt(out var trtVersion);
                info.TensorRtVersion = trtVersion;
            }

            // 3. 检测DirectML（Windows平台）
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                info.DirectMlAvailable = DetectDirectMl();
            }

            // 4. 检测GPU设备信息
            DetectGpuDevices(info);

            Logger?.LogInformation(
                "[GpuAvailability] 检测完成 - CUDA: {Cuda}, TensorRT: {TensorRT}, DirectML: {DirectML}",
                info.CudaAvailable, info.TensorRtAvailable, info.DirectMlAvailable);
        }
        catch (Exception ex)
        {
            Logger?.LogError(ex, "[GpuAvailability] GPU检测失败");
            info.ErrorMessage = ex.Message;
        }

        return info;
    }

    /// <summary>
    /// 检测CUDA运行时
    /// </summary>
    private static bool DetectCuda(out string? version)
    {
        version = null;
        try
        {
            foreach (var envPath in GetCudaPathsFromEnvironment())
            {
                if (Directory.Exists(envPath))
                {
                    version = GetCudaVersionFromPath(envPath);
                    return true;
                }
            }

            var nvccPath = FindNvccExecutable();
            if (!string.IsNullOrEmpty(nvccPath))
            {
                version = GetCudaVersionFromNvcc(nvccPath);
                return true;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var baseDirs = new[]
                {
                    string.IsNullOrWhiteSpace(programFiles)
                        ? @"C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA"
                        : Path.Combine(programFiles, "NVIDIA GPU Computing Toolkit", "CUDA"),
                    @"C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA"
                }.Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var baseDir in baseDirs)
                {
                    var latest = SelectLatestCudaToolkitDirectory(baseDir, isWindows: true);
                    if (latest is not null) { version = latest.Value.VersionText; return true; }
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                var latest = SelectLatestCudaToolkitDirectory("/usr/local", isWindows: false);
                if (latest is not null) { version = latest.Value.VersionText; return true; }
            }

            return false;
        }
        catch { return false; }
    }

    internal static IReadOnlyList<string> GetCudaPathsFromEnvironment()
    {
        var results = new List<(Version? Version, string Path)>();
        var primary = Environment.GetEnvironmentVariable("CUDA_PATH");
        if (!string.IsNullOrWhiteSpace(primary))
            results.Add((new Version(int.MaxValue, 0), primary.Trim()));

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || !key.StartsWith("CUDA_PATH_V", StringComparison.OrdinalIgnoreCase) ||
                entry.Value is not string val || string.IsNullOrWhiteSpace(val))
                continue;

            Version.TryParse(key["CUDA_PATH_V".Length..].Replace('_', '.'), out var parsed);
            results.Add((parsed, val.Trim()));
        }

        return results.OrderByDescending(i => i.Version ?? new Version(0, 0))
            .Select(i => i.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static (string DirectoryPath, string VersionText)? SelectLatestCudaToolkitDirectory(string baseDir, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir)) return null;

        var candidates = new List<(Version Version, string Dir, string VersionText)>();
        foreach (var dir in Directory.EnumerateDirectories(baseDir))
        {
            var name = Path.GetFileName(dir);
            if (isWindows)
            {
                if (!TryParseCudaVersionToken(name, out var ver, out var verText)) continue;
                var binDir = Path.Combine(dir, "bin");
                if (Directory.Exists(binDir) && Directory.EnumerateFiles(binDir, "cudart64_*.dll").Any())
                    candidates.Add((ver, dir, verText));
            }
            else if (name.StartsWith("cuda", StringComparison.OrdinalIgnoreCase))
            {
                var libDir = Path.Combine(dir, "lib64");
                if (!Directory.Exists(libDir) || !Directory.EnumerateFiles(libDir, "libcudart.so*").Any()) continue;
                var token = name.Equals("cuda", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : name["cuda".Length..].TrimStart('-', '_', 'v', 'V');
                var parsedOk = TryParseCudaVersionToken(token, out var ver, out var verText);
                if (!parsedOk)
                {
                    verText = GetCudaVersionFromPath(dir) ?? "cuda";
                    ver = Version.TryParse(verText, out var v) ? v : new Version(0, 0);
                }
                candidates.Add((ver, dir, verText));
            }
        }

        var best = candidates.OrderByDescending(c => c.Version).FirstOrDefault();
        return best.Dir is null ? null : (best.Dir, best.VersionText);
    }

    internal static bool TryParseCudaVersionToken(string? raw, out Version version, out string versionText)
    {
        version = new Version(0, 0);
        versionText = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(trimmed, out var parsed) || parsed is null) return false;
        version = parsed;
        versionText = trimmed;
        return true;
    }

    internal static string? TryParseVersionFromVersionJson(string jsonContent)
    {
        if (string.IsNullOrWhiteSpace(jsonContent)) return null;
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var sectionName in new[] { "cuda", "cuda_cudart", "cuda_nvcc" })
            {
                if (doc.RootElement.TryGetProperty(sectionName, out var section) &&
                    section.ValueKind == JsonValueKind.Object &&
                    section.TryGetProperty("version", out var verElem) &&
                    verElem.ValueKind == JsonValueKind.String)
                {
                    var text = verElem.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
        }
        catch { /* Ignore malformed version.json */ }
        return null;
    }

    internal static string? TryParseNvccReleaseVersion(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var match = Regex.Match(output, @"release\s+(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// 检测TensorRT
    /// </summary>
    private static bool DetectTensorRt(out string? version)
    {
        version = null;
        try
        {
            // 检查TensorRT库文件
            var trtPaths = new[]
            {
                @"C:\Program Files\NVIDIA GPU Computing Toolkit\TensorRT",
                @"C:\TensorRT",
                @"/usr/lib/x86_64-linux-gnu",
                @"/usr/local/tensorrt"
            };

            foreach (var basePath in trtPaths)
            {
                if (!Directory.Exists(basePath))
                    continue;

                // Windows
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    var dllPath = Path.Combine(basePath, "lib", "nvinfer.dll");
                    if (File.Exists(dllPath))
                    {
                        var versionInfo = FileVersionInfo.GetVersionInfo(dllPath);
                        version = versionInfo.FileVersion;
                        return true;
                    }
                }
                // Linux
                else
                {
                    var soPath = Path.Combine(basePath, "libnvinfer.so");
                    if (File.Exists(soPath))
                    {
                        version = "8.x"; // 简化版本检测
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 检测DirectML（Windows ML）
    /// </summary>
    private static bool DetectDirectMl()
    {
        try
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return false;

            // 检查DirectML.dll
            var system32Path = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var directMlPaths = new[]
            {
                Path.Combine(system32Path, "DirectML.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DirectML.dll"),
                @"C:\Windows\System32\DirectML.dll"
            };

            return directMlPaths.Any(File.Exists);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 检测GPU设备信息
    /// </summary>
    private static void DetectGpuDevices(GpuInfo info)
    {
        try
        {
            // Windows: 使用WMI或nvidia-smi
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && info.CudaAvailable)
            {
                var nvidiaSmiPath = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe";
                if (File.Exists(nvidiaSmiPath))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = nvidiaSmiPath,
                        Arguments = "--query-gpu=name,memory.total,memory.free,driver_version --format=csv,noheader",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var process = Process.Start(psi);
                    if (process != null)
                    {
                        process.WaitForExit(5000);
                        var output = process.StandardOutput.ReadToEnd();
                        info.GpuDevices = ParseNvidiaSmiOutput(output);
                    }
                }
            }
        }
        catch
        {
            // 忽略检测错误
        }
    }

    /// <summary>
    /// 从CUDA路径提取版本
    /// </summary>
    private static string? GetCudaVersionFromPath(string cudaPath)
    {
        var versionFile = Path.Combine(cudaPath, "version.json");
        if (File.Exists(versionFile))
        {
            try
            {
                var content = File.ReadAllText(versionFile);
                var parsed = TryParseVersionFromVersionJson(content);
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[GpuAvailabilityChecker] Failed to read CUDA version file: {ex.Message}");
            }
        }

        // 从路径名推断
        var dirName = Path.GetFileName(cudaPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (TryParseCudaVersionToken(dirName, out _, out var tokenVersion))
            return tokenVersion;

        if (dirName.StartsWith("cuda-", StringComparison.OrdinalIgnoreCase))
            return dirName["cuda-".Length..];

        return null;
    }

    /// <summary>
    /// 查找nvcc可执行文件
    /// </summary>
    private static string? FindNvccExecutable()
    {
        var nvccFileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "nvcc.exe" : "nvcc";
        try
        {
            var cudaPath = Environment.GetEnvironmentVariable("CUDA_PATH");
            if (!string.IsNullOrEmpty(cudaPath))
            {
                var nvccPath = Path.Combine(cudaPath, "bin", nvccFileName);
                if (File.Exists(nvccPath))
                    return nvccPath;
            }

            // 在PATH中搜索
            var path = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(path))
            {
                foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var nvccPath = Path.Combine(dir, nvccFileName);
                    if (File.Exists(nvccPath))
                        return nvccPath;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[GpuAvailabilityChecker] Failed to locate nvcc: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// 从nvcc获取版本
    /// </summary>
    private static string? GetCudaVersionFromNvcc(string nvccPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = nvccPath,
                Arguments = "--version",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process != null)
            {
                process.WaitForExit(5000);
                var output = process.StandardOutput.ReadToEnd();
                return TryParseNvccReleaseVersion(output) ?? "unknown";
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[GpuAvailabilityChecker] Failed to read nvcc version: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// 解析nvidia-smi输出
    /// </summary>
    private static List<GpuDevice> ParseNvidiaSmiOutput(string output)
    {
        var devices = new List<GpuDevice>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(',').Select(p => p.Trim()).ToArray();
            if (parts.Length >= 4)
            {
                devices.Add(new GpuDevice
                {
                    Name = parts[0],
                    TotalMemory = parts[1],
                    FreeMemory = parts[2],
                    DriverVersion = parts[3]
                });
            }
        }

        return devices;
    }

    /// <summary>
    /// 获取推荐的最优GPU后端
    /// </summary>
    public static GpuBackend GetRecommendedBackend()
    {
        var info = Info;

        if (info.TensorRtAvailable)
            return GpuBackend.TensorRT;

        if (info.CudaAvailable)
            return GpuBackend.CUDA;

        if (info.DirectMlAvailable)
            return GpuBackend.DirectML;

        return GpuBackend.CPU;
    }
}

/// <summary>
/// GPU信息
/// </summary>
public class GpuInfo
{
    public DateTime DetectionTime { get; set; }
    public string Platform { get; set; } = string.Empty;

    // CUDA
    public bool CudaAvailable { get; set; }
    public string? CudaVersion { get; set; }

    // TensorRT
    public bool TensorRtAvailable { get; set; }
    public string? TensorRtVersion { get; set; }

    // DirectML
    public bool DirectMlAvailable { get; set; }

    // 设备列表
    public List<GpuDevice> GpuDevices { get; set; } = new();

    // 错误信息
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 获取摘要信息
    /// </summary>
    public string GetSummary()
    {
        if (!string.IsNullOrEmpty(ErrorMessage))
            return $"GPU检测失败: {ErrorMessage}";

        var backends = new List<string>();
        if (CudaAvailable)
            backends.Add($"CUDA {CudaVersion}");
        if (TensorRtAvailable)
            backends.Add($"TensorRT {TensorRtVersion}");
        if (DirectMlAvailable)
            backends.Add("DirectML");

        if (backends.Count == 0)
            return "无GPU加速后端可用";

        return $"可用后端: {string.Join(", ", backends)}";
    }
}

/// <summary>
/// GPU设备信息
/// </summary>
public class GpuDevice
{
    public string Name { get; set; } = string.Empty;
    public string TotalMemory { get; set; } = string.Empty;
    public string FreeMemory { get; set; } = string.Empty;
    public string DriverVersion { get; set; } = string.Empty;

    public override string ToString() => $"{Name} ({TotalMemory})";
}

/// <summary>
/// GPU后端枚举
/// </summary>
public enum GpuBackend
{
    /// <summary>CPU模式</summary>
    CPU,

    /// <summary>NVIDIA CUDA</summary>
    CUDA,

    /// <summary>NVIDIA TensorRT</summary>
    TensorRT,

    /// <summary>Windows DirectML</summary>
    DirectML
}
