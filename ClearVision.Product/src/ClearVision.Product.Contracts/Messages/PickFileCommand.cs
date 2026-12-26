// PickFileCommand.cs
// 文件过滤器（例如 Image Files|*.bmp;*.jpg;*.png）
// 作者：蘅芜君

namespace ClearVision.Product.Contracts.Messages;

/// <summary>
/// 请求选择文件命令
/// </summary>
public class PickFileCommand : CommandBase
{
    public PickFileCommand()
    {
        MessageType = nameof(PickFileCommand);
    }

    /// <summary>
    /// 参数名称（用于标识是哪个参数触发的选择）
    /// </summary>
    public string ParameterName { get; set; } = string.Empty;

    /// <summary>
    /// 文件过滤器（例如 "Image Files|*.bmp;*.jpg;*.png"）
    /// </summary>
    public string Filter { get; set; } = "All Files|*.*";

    /// <summary>
    /// 是否允许一次选择多个文件（默认 false，兼容单文件参数选择器）
    /// </summary>
    public bool Multiselect { get; set; } = false;

    /// <summary>
    /// 是否弹出文件夹选择对话框（默认 false；为 true 时返回所选目录路径）
    /// </summary>
    public bool PickFolder { get; set; } = false;
}
