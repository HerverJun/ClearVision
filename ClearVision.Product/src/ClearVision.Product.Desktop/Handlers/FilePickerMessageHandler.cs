using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClearVision.Product.Contracts.Messages;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Handlers;

internal sealed class FilePickerMessageHandler
{
    internal delegate Task<(string? filePath, string[]? filePaths, bool isCancelled)> FileDialogRunner(PickFileCommand command);

    private readonly IWebMessageClient _client;
    private readonly ILogger<FilePickerMessageHandler> _logger;
    private readonly FileDialogRunner _dialogRunner;

    public FilePickerMessageHandler(
        IWebMessageClient client,
        ILogger<FilePickerMessageHandler> logger,
        FileDialogRunner? dialogRunner = null)
    {
        _client = client;
        _logger = logger;
        _dialogRunner = dialogRunner ?? ShowFileDialogOnStaThreadAsync;
    }

    public async Task HandleAsync(string messageJson, WebMessageDeliveryBinding binding)
    {
        try
        {
            using var document = JsonDocument.Parse(messageJson);
            var root = document.RootElement;
            var commandElement = root.TryGetProperty("payload", out var payload) &&
                                 payload.ValueKind == JsonValueKind.Object
                ? payload
                : root;
            var command = commandElement.Deserialize<PickFileCommand>(new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (command == null || string.IsNullOrWhiteSpace(command.ParameterName))
            {
                _client.SendBoundProgressMessage("PickFileCommandResult", new
                {
                    success = false,
                    code = WebMessageErrorCodes.Validation,
                    errorMessage = "parameterName is required."
                }, binding);
                return;
            }

            var (filePath, filePaths, isCancelled) = await _dialogRunner(command);

            _client.SendBoundEvent(new FilePickedEvent
            {
                ParameterName = command.ParameterName,
                FilePath = filePath,
                FilePaths = filePaths,
                IsCancelled = isCancelled
            }, binding);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "[FilePickerMessageHandler] Invalid file picker payload.");
            _client.SendBoundProgressMessage("PickFileCommandResult", new
            {
                success = false,
                code = WebMessageErrorCodes.Validation,
                errorMessage = "File picker payload is invalid."
            }, binding);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[FilePickerMessageHandler] File picker command failed.");
            _client.SendBoundProgressMessage("PickFileCommandResult", new
            {
                success = false,
                code = WebMessageErrorCodes.Conflict,
                errorMessage = "File picker is temporarily unavailable."
            }, binding);
        }
    }

    private Task<(string? filePath, string[]? filePaths, bool isCancelled)> ShowFileDialogOnStaThreadAsync(PickFileCommand command)
    {
        var tcs = new TaskCompletionSource<(string?, string[]?, bool)>();

        var thread = new Thread(() =>
        {
            try
            {
                if (command.PickFolder)
                {
                    using var folderDialog = new System.Windows.Forms.FolderBrowserDialog
                    {
                        Description = "选择样本图像文件夹",
                        UseDescriptionForTitle = true,
                        ShowNewFolderButton = false
                    };

                    if (folderDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK &&
                        !string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
                    {
                        tcs.SetResult((folderDialog.SelectedPath, [folderDialog.SelectedPath], false));
                    }
                    else
                    {
                        tcs.SetResult((null, null, true));
                    }

                    return;
                }

                using var dialog = new System.Windows.Forms.OpenFileDialog
                {
                    Filter = command.Filter,
                    Title = command.Multiselect ? "Select files" : "Select file",
                    Multiselect = command.Multiselect
                };

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    var selectedPaths = command.Multiselect && dialog.FileNames is { Length: > 0 }
                        ? dialog.FileNames
                        : (!string.IsNullOrWhiteSpace(dialog.FileName) ? [dialog.FileName] : Array.Empty<string>());
                    var primaryPath = selectedPaths.Length > 0 ? selectedPaths[0] : dialog.FileName;
                    tcs.SetResult((primaryPath, selectedPaths, false));
                }
                else
                {
                    tcs.SetResult((null, null, true));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FilePickerMessageHandler] File picker dialog thread failed.");
                tcs.SetResult((null, null, true));
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        return tcs.Task;
    }
}
