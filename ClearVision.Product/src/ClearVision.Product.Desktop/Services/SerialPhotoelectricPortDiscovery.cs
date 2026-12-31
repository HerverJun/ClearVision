// SerialPhotoelectricPortDiscovery.cs
// 串口光电传感器 COM 口枚举与推荐评分服务

using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text.RegularExpressions;
using ClearVision.Product.Desktop.Endpoints;
using Microsoft.Win32;

namespace ClearVision.Product.Desktop.Services;

internal static class SerialPhotoelectricPortDiscovery
{
    private static readonly Regex WindowsComPortRegex = new(
        @"^COM(?<num>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LinuxTtyPortRegex = new(
        @"^/dev/tty(?<kind>USB|ACM|S)(?<num>\d+)$",
        RegexOptions.Compiled);

    public static IReadOnlyList<SerialPhotoelectricPortInfo> DiscoverPorts()
    {
        return DiscoverFromPortNames(
            SerialPort.GetPortNames(),
            OperatingSystem.IsWindows(),
            OperatingSystem.IsLinux());
    }

    internal static IReadOnlyList<SerialPhotoelectricPortInfo> DiscoverFromPortNames(
        IEnumerable<string> rawPortNames,
        bool isWindows,
        bool isLinux)
    {
        var friendlyNames = isWindows
            ? ReadSerialPortFriendlyNamesFromRegistry()
            : new Dictionary<string, string>(StringComparer.Ordinal);
        var portComparer = isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var portComparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var portNames = (rawPortNames ?? Array.Empty<string>())
            .Where(port => !string.IsNullOrWhiteSpace(port))
            .Select(port => NormalizePortName(port, isWindows))
            .Where(port => IsSupportedSerialPortName(port, isWindows, isLinux))
            .Distinct(portComparer)
            .OrderBy(port => ExtractPortKindPriority(port))
            .ThenBy(ExtractPortNumber)
            .ThenBy(port => port, portComparer)
            .ToArray();

        var candidates = portNames
            .Select(port =>
            {
                var displayName = friendlyNames.TryGetValue(port, out var friendlyName)
                    ? friendlyName
                    : port;
                return new SerialPhotoelectricPortCandidate(
                    port,
                    displayName,
                    ScoreSerialPhotoelectricPort(port, displayName));
            })
            .ToArray();

        var recommended = candidates
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => ExtractPortKindPriority(candidate.PortName))
            .ThenBy(candidate => ExtractPortNumber(candidate.PortName))
            .FirstOrDefault();

        recommended ??= candidates.Length == 1
            ? candidates[0]
            : candidates
                .Where(candidate => !LooksLikeBluetoothSerialPort(candidate.DisplayName))
                .OrderBy(candidate => ExtractPortKindPriority(candidate.PortName))
                .ThenBy(candidate => ExtractPortNumber(candidate.PortName))
                .FirstOrDefault();

        var recommendedPortName = recommended?.PortName;
        return candidates
            .Select(candidate => new SerialPhotoelectricPortInfo(
                candidate.PortName,
                candidate.DisplayName,
                string.Equals(candidate.PortName, recommendedPortName, portComparison)))
            .ToArray();
    }

    internal static string NormalizePortName(string? value) =>
        NormalizePortName(value, OperatingSystem.IsWindows());

    internal static string NormalizePortName(string? value, bool isWindows)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return isWindows ? trimmed.ToUpperInvariant() : trimmed;
    }

    internal static bool IsSupportedSerialPortName(string? value) =>
        IsSupportedSerialPortName(value, OperatingSystem.IsWindows(), OperatingSystem.IsLinux());

    internal static bool IsSupportedSerialPortName(string? value, bool isWindows, bool isLinux)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (isWindows)
            return WindowsComPortRegex.IsMatch(trimmed);

        if (isLinux)
            return LinuxTtyPortRegex.IsMatch(trimmed);

        return WindowsComPortRegex.IsMatch(trimmed) || LinuxTtyPortRegex.IsMatch(trimmed);
    }

    private static Dictionary<string, string> ReadSerialPortFriendlyNamesFromRegistry()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
            return result;

        var roots = new[]
        {
            @"SYSTEM\CurrentControlSet\Enum\USB",
            @"SYSTEM\CurrentControlSet\Enum\BTHENUM",
            @"SYSTEM\CurrentControlSet\Enum\FTDIBUS",
            @"SYSTEM\CurrentControlSet\Enum\SERENUM",
            @"SYSTEM\CurrentControlSet\Enum\ROOT"
        };

        foreach (var rootPath in roots)
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(rootPath);
                if (root != null)
                {
                    ReadSerialPortFriendlyNamesFromRegistry(root, result, depth: 0);
                }
            }
            catch
            {
                // Registry access can fail for some device classes; other roots still provide useful matches.
            }
        }

        return result;
    }

    private static void ReadSerialPortFriendlyNamesFromRegistry(
        RegistryKey key,
        Dictionary<string, string> result,
        int depth)
    {
        if (!OperatingSystem.IsWindows() || depth > 8)
            return;

        try
        {
            if (key.GetValue("FriendlyName") is string friendlyName &&
                TryExtractComPortName(friendlyName, out var portName))
            {
                result[portName] = friendlyName;
            }

            foreach (var subKeyName in key.GetSubKeyNames())
            {
                try
                {
                    using var subKey = key.OpenSubKey(subKeyName);
                    if (subKey != null)
                    {
                        ReadSerialPortFriendlyNamesFromRegistry(subKey, result, depth + 1);
                    }
                }
                catch
                {
                    // Ignore individual device keys that cannot be opened.
                }
            }
        }
        catch
        {
            // Ignore registry branches that cannot be enumerated.
        }
    }

    private static bool TryExtractComPortName(string friendlyName, out string portName)
    {
        portName = string.Empty;
        var start = friendlyName.LastIndexOf("(COM", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return false;

        var end = friendlyName.IndexOf(')', start);
        if (end <= start + 1)
            return false;

        var candidate = friendlyName.Substring(start + 1, end - start - 1).Trim().ToUpperInvariant();
        if (!WindowsComPortRegex.IsMatch(candidate))
            return false;

        portName = candidate;
        return true;
    }

    private static int ExtractPortKindPriority(string portName)
    {
        if (portName.StartsWith("/dev/ttyUSB", StringComparison.Ordinal))
            return 0;
        if (portName.StartsWith("/dev/ttyACM", StringComparison.Ordinal))
            return 1;
        if (portName.StartsWith("/dev/ttyS", StringComparison.Ordinal))
            return 2;
        return 0;
    }

    private static int ExtractPortNumber(string portName)
    {
        var winMatch = WindowsComPortRegex.Match(portName);
        if (winMatch.Success && int.TryParse(winMatch.Groups["num"].Value, out var comNum))
            return comNum;

        var linuxMatch = LinuxTtyPortRegex.Match(portName);
        if (linuxMatch.Success && int.TryParse(linuxMatch.Groups["num"].Value, out var ttyNum))
            return ttyNum;

        return int.MaxValue;
    }

    private static int ScoreSerialPhotoelectricPort(string portName, string displayName)
    {
        var normalized = displayName.ToLowerInvariant();
        if (LooksLikeBluetoothSerialPort(normalized))
            return -100;

        var score = 0;
        if (portName.StartsWith("/dev/ttyUSB", StringComparison.Ordinal) ||
            portName.StartsWith("/dev/ttyACM", StringComparison.Ordinal))
            score += 80;

        if (normalized.Contains("ch340", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("ch341", StringComparison.OrdinalIgnoreCase))
            score += 120;

        if (normalized.Contains("usb-serial", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("usb serial", StringComparison.OrdinalIgnoreCase))
            score += 100;

        if (normalized.Contains("cp210", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("ftdi", StringComparison.OrdinalIgnoreCase))
            score += 90;

        if (normalized.Contains("usb", StringComparison.OrdinalIgnoreCase))
            score += 70;

        if (normalized.Contains("serial", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("串行", StringComparison.OrdinalIgnoreCase))
            score += 10;

        return score;
    }

    private static bool LooksLikeBluetoothSerialPort(string displayName) =>
        displayName.Contains("bluetooth", StringComparison.OrdinalIgnoreCase) ||
        displayName.Contains("蓝牙", StringComparison.OrdinalIgnoreCase) ||
        displayName.Contains("bthenum", StringComparison.OrdinalIgnoreCase);

    private sealed record SerialPhotoelectricPortCandidate(
        string PortName,
        string DisplayName,
        int Score);
}
