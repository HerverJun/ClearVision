// AiApiClient.Messages.cs
// AI API 多模态消息与 Ollama 请求体组装
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiApiClient
{
    private static Dictionary<string, object?> BuildOllamaRequestBody(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        bool stream)
    {
        var capabilities = ResolveCapabilities(options);
        var body = CreateObjectMap(
            ("model", options.Model),
            ("messages", BuildOllamaMessages(systemPrompt, messages)),
            ("stream", stream),
            ("options", CreateObjectMap(("temperature", options.Temperature))));

        if (capabilities.SupportsJsonMode)
        {
            body["format"] = "json";
        }

        MergeAdditionalBody(body, options.ExtraBody);
        return body;
    }

    private static List<object> BuildOllamaMessages(string systemPrompt, List<ChatMessage> messages)
    {
        var apiMessages = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            apiMessages.Add(new { role = "system", content = systemPrompt });
        }

        apiMessages.AddRange(messages.Select(message => new
        {
            role = message.Role,
            content = ExtractChatMessageText(message)
        }));
        return apiMessages;
    }

    private static string ExtractChatMessageText(ChatMessage message)
    {
        if (!message.HasRichContent)
            return message.Content;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(message.Content))
            parts.Add(message.Content);

        if (message.Parts != null)
        {
            parts.AddRange(message.Parts
                .Where(part => part.Type == ChatContentPartType.Text && !string.IsNullOrWhiteSpace(part.Text))
                .Select(part => part.Text!));
        }

        return string.Join("\n", parts);
    }

    private static bool TryExtractOllamaContent(JsonElement root, out string content)
    {
        content = string.Empty;
        if (root.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.Object &&
            TryExtractTextProperty(message, "content", out content))
        {
            return !string.IsNullOrEmpty(content);
        }

        return TryExtractTextProperty(root, "response", out content) && !string.IsNullOrEmpty(content);
    }

    // 保留旧方法以兼容
    private static object BuildAnthropicMessage(ChatMessage message)
    {
        if (!message.HasRichContent)
        {
            return new { role = message.Role, content = message.Content };
        }

        var contentParts = BuildAnthropicContentParts(message);
        if (contentParts.Count == 0)
        {
            return new { role = message.Role, content = message.Content };
        }

        return new { role = message.Role, content = contentParts };
    }

    private static List<object> BuildAnthropicContentParts(ChatMessage message)
    {
        var parts = new List<object>();

        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            parts.Add(new { type = "text", text = message.Content });
        }

        if (message.Parts == null)
        {
            return parts;
        }

        foreach (var part in message.Parts)
        {
            if (part.Type == ChatContentPartType.Text)
            {
                if (!string.IsNullOrWhiteSpace(part.Text))
                {
                    parts.Add(new { type = "text", text = part.Text });
                }
                continue;
            }

            if (part.Type == ChatContentPartType.Image &&
                TryReadImageData(part.ImagePath, out var imageBase64, out var mediaType))
            {
                parts.Add(new
                {
                    type = "image",
                    source = new
                    {
                        type = "base64",
                        media_type = mediaType,
                        data = imageBase64
                    }
                });
            }
        }

        return parts;
    }

    private static object BuildOpenAiMessage(ChatMessage message)
    {
        if (!message.HasRichContent)
        {
            return new { role = message.Role, content = message.Content };
        }

        var contentParts = BuildOpenAiContentParts(message);
        if (contentParts.Count == 0)
        {
            return new { role = message.Role, content = message.Content };
        }

        return new { role = message.Role, content = contentParts };
    }

    private static List<object> BuildOpenAiResponsesInput(List<ChatMessage> messages)
    {
        return messages.Select(BuildOpenAiResponsesMessage).ToList();
    }

    private static object BuildOpenAiResponsesMessage(ChatMessage message)
    {
        if (!message.HasRichContent)
        {
            return new { role = message.Role, content = message.Content };
        }

        var contentParts = BuildOpenAiResponsesContentParts(message);
        if (contentParts.Count == 0)
        {
            return new { role = message.Role, content = message.Content };
        }

        return new { role = message.Role, content = contentParts };
    }

    private static List<object> BuildOpenAiResponsesContentParts(ChatMessage message)
    {
        var parts = new List<object>();

        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            parts.Add(new { type = "input_text", text = message.Content });
        }

        if (message.Parts == null)
        {
            return parts;
        }

        foreach (var part in message.Parts)
        {
            if (part.Type == ChatContentPartType.Text)
            {
                if (!string.IsNullOrWhiteSpace(part.Text))
                {
                    parts.Add(new { type = "input_text", text = part.Text });
                }
                continue;
            }

            if (part.Type == ChatContentPartType.Image &&
                TryReadImageData(part.ImagePath, out var imageBase64, out var mediaType))
            {
                parts.Add(new
                {
                    type = "input_image",
                    image_url = $"data:{mediaType};base64,{imageBase64}",
                    detail = part.Detail
                });
            }
        }

        return parts;
    }

    private static List<object> BuildOpenAiContentParts(ChatMessage message)
    {
        var parts = new List<object>();

        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            parts.Add(new { type = "text", text = message.Content });
        }

        if (message.Parts == null)
        {
            return parts;
        }

        foreach (var part in message.Parts)
        {
            if (part.Type == ChatContentPartType.Text)
            {
                if (!string.IsNullOrWhiteSpace(part.Text))
                {
                    parts.Add(new { type = "text", text = part.Text });
                }
                continue;
            }

            if (part.Type == ChatContentPartType.Image &&
                TryReadImageData(part.ImagePath, out var imageBase64, out var mediaType))
            {
                parts.Add(new
                {
                    type = "image_url",
                    image_url = new
                    {
                        url = $"data:{mediaType};base64,{imageBase64}",
                        detail = part.Detail
                    }
                });
            }
        }

        return parts;
    }

    private static bool TryReadImageData(
        string? imagePath,
        out string imageBase64,
        out string mediaType)
    {
        imageBase64 = string.Empty;
        mediaType = string.Empty;

        if (string.IsNullOrWhiteSpace(imagePath))
            return false;

        var normalizedPath = imagePath.Trim();
        if (!File.Exists(normalizedPath))
            return false;

        var extension = Path.GetExtension(normalizedPath);
        mediaType = GetImageMediaType(extension);
        if (string.IsNullOrWhiteSpace(mediaType))
            return false;

        var fileInfo = new FileInfo(normalizedPath);
        if (fileInfo.Length <= 0 || fileInfo.Length > MaxImageBytes)
            return false;

        var bytes = File.ReadAllBytes(normalizedPath);
        imageBase64 = Convert.ToBase64String(bytes);
        return true;
    }

    private static string GetImageMediaType(string? extension) =>
        extension?.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".gif" => "image/gif",
            ".tif" => "image/tiff",
            ".tiff" => "image/tiff",
            _ => string.Empty
        };

    internal static bool IsSupportedImageExtension(string? extension) =>
        !string.IsNullOrWhiteSpace(GetImageMediaType(extension));

}
