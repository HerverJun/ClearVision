// SerialPhotoelectricPortDiscovery.cs
// 串口光电传感器 COM 口枚举与推荐评分服务

using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using ClearVision.Product.Desktop.Endpoints;
using Microsoft.Win32;

namespace ClearVision.Product.Desktop.Services;

internal static class SerialPhotoelectricPortDiscovery
{
    public static IReadOnlyList<SerialPhotoelectricPortInfo> DiscoverPorts()
    {
        var friendlyNames = ReadSerialPortFriendlyNamesFromRegistry();
        var portNames = SerialPort.GetPortNames()
            .Select(port => port.Trim().ToUpperInvariant())
            .Where(IsComPortName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ExtractComPortNumber)
            .ThenBy(port => port, StringComparer.OrdinalIgnoreCase)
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
                    ScoreSerialPhotoelectricPort(displayName));
            })
            .ToArray();

        var recommended = candidates
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => ExtractComPortNumber(candidate.PortName))
            .FirstOrDefault();

        recommended ??= candidates.Length == 1
            ? candidates[0]
            : candidates
                .Where(candidate => !LooksLikeBluetoothSerialPort(candidate.DisplayName))
                .OrderBy(candidate => ExtractComPortNumber(candidate.PortName))
                .FirstOrDefault();

        var recommendedPortName = recommended?.PortName;
        return candidates
            .Select(candidate => new SerialPhotoelectricPortInfo(
                candidate.PortName,
                candidate.DisplayName,
                string.Equals(candidate.PortName, recommendedPortName, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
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
        if (!IsComPortName(candidate))
            return false;

        portName = candidate;
        return true;
    }

    private static bool IsComPortName(string value)
    {
        if (value.Length <= 3 || !value.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
            return false;

        for (var index = 3; index < value.Length; index++)
        {
            if (!char.IsDigit(value[index]))
                return false;
        }

        return true;
    }

    private static int ExtractComPortNumber(string portName) =>
        int.TryParse(portName.AsSpan(3), out var number) ? number : int.MaxValue;

    private static int ScoreSerialPhotoelectricPort(string displayName)
    {
        var normalized = displayName.ToLowerInvariant();
        if (LooksLikeBluetoothSerialPort(normalized))
            return -100;

        var score = 0;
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
