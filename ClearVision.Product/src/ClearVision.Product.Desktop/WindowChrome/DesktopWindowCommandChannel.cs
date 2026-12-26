// DesktopWindowCommandChannel.cs
// 独立于登录鉴权的可信源桌面窗口控制消息通道（严格限定 https://app.local 与白名单命令）。

using ClearVision.Product.Desktop.Handlers;

namespace ClearVision.Product.Desktop.WindowChrome;

internal enum DesktopWindowCommandKind
{
    None = 0,
    GetState,
    Minimize,
    ToggleMaximize,
    Close,
    StartDrag,
    ShowSystemMenu,
    SyncTheme,
    AppAction
}

internal enum DesktopAppActionKind
{
    None = 0,
    ForceReload,
    ClearCache,
    OpenDevTools
}

internal readonly record struct DesktopWindowCommand(
    DesktopWindowCommandKind Kind,
    string? Theme = null,
    DesktopAppActionKind AppAction = DesktopAppActionKind.None);

internal sealed record DesktopWindowStateSnapshot(
    bool IsMaximized,
    bool IsActive,
    string Theme,
    bool IsDebug,
    bool SupportsNativeDragRegion);

/// <summary>
/// 解析与校验来自 StudioFrontend 的桌面窗口外壳控制消息。
/// 与业务 WebMessageAdmissionService 隔离，确保登录前即可操作窗口三键与主题同步，同时严格限定可信源。
/// </summary>
internal static class DesktopWindowCommandChannel
{
    public const string MessagePrefix = "desktopWindow:";
    public const string StateChangedMessageType = "desktopWindow:stateChanged";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// 判断原始 WebMessage JSON 是否属于桌面窗口控制命名空间，供业务 WebMessageHandler 跳过免误报拒绝。
    /// </summary>
    public static bool IsWindowCommandMessage(string? messageJson)
    {
        if (string.IsNullOrWhiteSpace(messageJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(messageJson);
            var messageType = ReadMessageType(document.RootElement);
            return messageType.StartsWith(MessagePrefix, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 校验来源与命令白名单；非 https://app.local 来源或非法/越权命令一律拒绝。
    /// </summary>
    public static bool TryParseAdmittedCommand(
        string? messageJson,
        string? source,
        bool isDebugBuild,
        out DesktopWindowCommand command)
    {
        command = default;
        if (string.IsNullOrWhiteSpace(messageJson) || !WebMessageAdmissionService.IsTrustedOrigin(source))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(messageJson);
            var root = document.RootElement;
            var messageType = ReadMessageType(root);
            if (!messageType.StartsWith(MessagePrefix, StringComparison.Ordinal))
            {
                return false;
            }

            var payload = root.TryGetProperty("payload", out var payloadElement) &&
                          payloadElement.ValueKind == JsonValueKind.Object
                ? payloadElement
                : root;

            switch (messageType)
            {
                case "desktopWindow:getState":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.GetState);
                    return true;
                case "desktopWindow:minimize":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.Minimize);
                    return true;
                case "desktopWindow:toggleMaximize":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.ToggleMaximize);
                    return true;
                case "desktopWindow:close":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.Close);
                    return true;
                case "desktopWindow:startDrag":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.StartDrag);
                    return true;
                case "desktopWindow:showSystemMenu":
                    command = new DesktopWindowCommand(DesktopWindowCommandKind.ShowSystemMenu);
                    return true;
                case "desktopWindow:syncTheme":
                    var rawTheme = ReadString(payload, "theme", "Theme");
                    if (string.IsNullOrWhiteSpace(rawTheme))
                    {
                        return false;
                    }

                    command = new DesktopWindowCommand(
                        DesktopWindowCommandKind.SyncTheme,
                        Theme: DesktopWindowPalette.NormalizeTheme(rawTheme));
                    return true;
                case "desktopWindow:appAction":
                    var rawAction = ReadString(payload, "action", "Action");
                    var action = rawAction switch
                    {
                        "forceReload" => DesktopAppActionKind.ForceReload,
                        "clearCache" => DesktopAppActionKind.ClearCache,
                        "openDevTools" when isDebugBuild => DesktopAppActionKind.OpenDevTools,
                        _ => DesktopAppActionKind.None
                    };
                    if (action == DesktopAppActionKind.None)
                    {
                        return false;
                    }

                    command = new DesktopWindowCommand(
                        DesktopWindowCommandKind.AppAction,
                        AppAction: action);
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string SerializeStateChangedMessage(DesktopWindowStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(
            new
            {
                messageType = StateChangedMessageType,
                payload = new
                {
                    isMaximized = snapshot.IsMaximized,
                    isActive = snapshot.IsActive,
                    theme = DesktopWindowPalette.NormalizeTheme(snapshot.Theme),
                    isDebug = snapshot.IsDebug,
                    supportsNativeDragRegion = snapshot.SupportsNativeDragRegion
                }
            },
            JsonOptions);
    }

    private static string ReadMessageType(JsonElement root)
    {
        return ReadString(root, "messageType", "MessageType", "type", "Type");
    }

    private static string ReadString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString()?.Trim() ?? string.Empty;
            }
        }

        return string.Empty;
    }
}
