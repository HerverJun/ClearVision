// DemoProjectService.cs
// 演示步骤DTO
// 作者：蘅芜君

using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using System.Text.Json;

namespace ClearVision.Product.Application.Services;

/// <summary>
/// 演示工程服务 - 创建示例工程用于演示
/// </summary>
public class DemoProjectService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly ProjectSaveCoordinator _saveCoordinator;
    private readonly IProjectAssetStorage? _projectAssetStorage;
    private readonly IOperatorFactory? _operatorFactory;

    public DemoProjectService(
        ProjectSaveCoordinator saveCoordinator,
        IProjectAssetStorage? projectAssetStorage = null,
        IOperatorFactory? operatorFactory = null)
    {
        _saveCoordinator = saveCoordinator ?? throw new ArgumentNullException(nameof(saveCoordinator));
        _projectAssetStorage = projectAssetStorage;
        _operatorFactory = operatorFactory;
    }

    /// <summary>
    /// 创建一个演示工程 - PCB缺陷检测流程
    /// </summary>
    public async Task<ProjectDto> CreateDemoProjectAsync()
    {
        // 创建工程
        var project = new Project("PCB缺陷检测演示", "用于演示工业视觉检测的示例工程");

        // 添加全局设置
        project.SetGlobalSetting("InspectionMode", "Single");
        project.SetGlobalSetting("SaveResults", "true");
        project.SetGlobalSetting("DefectThreshold", "0.75");

        // 获取流程并设置名称
        var flow = project.Flow;

        // 1. 图像采集算子
        var acquisitionOp = CreateCanonicalOperator(
            OperatorType.ImageAcquisition,
            "图像采集",
            100,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, false);
                op.AddInputPort("FilePath", PortDataType.String, false);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddParameter(new Parameter(Guid.NewGuid(), "SourceType", "采集源", "选择图像来源类型", "enum", "File", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "FilePath", "文件路径", "图像文件路径", "file", "", null, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "CameraId", "相机", "相机设备ID", "cameraBinding", "", null, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "ExposureTime", "曝光时间(us)", "曝光时间", "double", 5000.0, 1.0, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Gain", "增益(dB)", "增益", "double", 1.0, 0.0, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "TriggerMode", "触发模式", "触发模式", "enum", "Software", null, null, false));
            });
        SetOperatorParameter(acquisitionOp, "SourceType", "File");
        SetOperatorParameter(acquisitionOp, "FilePath", "");
        SetOperatorParameter(acquisitionOp, "CameraId", "");
        flow.AddOperator(acquisitionOp);

        // 2. 高斯滤波算子（规范类型：Filtering）
        var blurOp = CreateCanonicalOperator(
            OperatorType.Filtering,
            "高斯滤波",
            300,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, true);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddOutputPort("FilterMode", PortDataType.String);
                op.AddOutputPort("FilterDiagnostics", PortDataType.Any);
                op.AddParameter(new Parameter(Guid.NewGuid(), "FilterMode", "滤波模式", "滤波模式", "enum", "Gaussian", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "KernelSize", "Kernel Size", "核大小", "int", 5, 1, 63, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "SigmaX", "Sigma X", "X方向标准差", "double", 1.5, 0.1, 10.0, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "SigmaY", "Sigma Y", "Y方向标准差", "double", 1.5, 0.0, 10.0, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "BorderType", "Border Type", "边界类型", "enum", "4", null, null, true));
            });
        SetOperatorParameter(blurOp, "FilterMode", "Gaussian");
        SetOperatorParameter(blurOp, "KernelSize", 5);
        SetOperatorParameter(blurOp, "SigmaX", 1.5);
        SetOperatorParameter(blurOp, "SigmaY", 1.5);
        flow.AddOperator(blurOp);
        ConnectPorts(flow, acquisitionOp, "Image", blurOp, "Image");

        // 3. Canny边缘检测算子
        var cannyOp = CreateCanonicalOperator(
            OperatorType.EdgeDetection,
            "边缘检测",
            500,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, true);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddOutputPort("Edges", PortDataType.Image);
                op.AddParameter(new Parameter(Guid.NewGuid(), "Method", "Method", "边缘检测方法", "enum", "Canny", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Threshold1", "Low Threshold", "低阈值", "double", 50.0, 0.0, 255.0, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Threshold2", "High Threshold", "高阈值", "double", 150.0, 0.0, 255.0, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "ApertureSize", "Sobel Aperture Size", "Sobel核大小", "enum", "3", null, null, true));
            });
        SetOperatorParameter(cannyOp, "Method", "Canny");
        SetOperatorParameter(cannyOp, "Threshold1", 50.0);
        SetOperatorParameter(cannyOp, "Threshold2", 150.0);
        SetOperatorParameter(cannyOp, "ApertureSize", "3");
        flow.AddOperator(cannyOp);
        ConnectPorts(flow, blurOp, "Image", cannyOp, "Image");

        // 4. 全局阈值处理算子
        var thresholdOp = CreateCanonicalOperator(
            OperatorType.Thresholding,
            "全局阈值处理",
            700,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, true);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", "二值化阈值", "double", 127.0, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "MaxValue", "Max Value", "最大值", "double", 255.0, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Type", "Type", "阈值类型", "enum", "0", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "UseOtsu", "Use Otsu", "Otsu标志", "bool", false, null, null, false));
            });
        SetOperatorParameter(thresholdOp, "Threshold", 127.0);
        SetOperatorParameter(thresholdOp, "MaxValue", 255.0);
        SetOperatorParameter(thresholdOp, "Type", "0");
        flow.AddOperator(thresholdOp);
        ConnectPorts(flow, cannyOp, "Image", thresholdOp, "Image");

        // 5. 轮廓查找算子
        var contourOp = CreateCanonicalOperator(
            OperatorType.ContourDetection,
            "轮廓查找",
            900,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, true);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddOutputPort("Contours", PortDataType.Contour);
                op.AddOutputPort("ContourCount", PortDataType.Integer);
                op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "检索模式", "轮廓检索模式", "enum", "External", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Method", "近似方法", "轮廓近似方法", "enum", "Simple", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "最小面积", "最小轮廓面积", "int", 100, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "最大面积", "最大轮廓面积", "int", 10000, null, null, true));
            });
        SetOperatorParameter(contourOp, "Mode", "External");
        SetOperatorParameter(contourOp, "Method", "Simple");
        SetOperatorParameter(contourOp, "MinArea", 100);
        SetOperatorParameter(contourOp, "MaxArea", 10000);
        flow.AddOperator(contourOp);
        ConnectPorts(flow, thresholdOp, "Image", contourOp, "Image");

        // 6. 结果输出算子
        var outputOp = CreateCanonicalOperator(
            OperatorType.ResultOutput,
            "结果输出",
            1100,
            100,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, false);
                op.AddInputPort("Result", PortDataType.Any, false);
                op.AddInputPort("Text", PortDataType.String, false);
                op.AddInputPort("Data", PortDataType.Any, false);
                op.AddOutputPort("Output", PortDataType.Any);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddOutputPort("Result", PortDataType.Any);
                op.AddOutputPort("Text", PortDataType.String);
                op.AddOutputPort("Data", PortDataType.Any);
                op.AddOutputPort("FilePath", PortDataType.String);
                op.AddParameter(new Parameter(Guid.NewGuid(), "Format", "输出格式", "输出格式", "enum", "JSON", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "SaveToFile", "保存到文件", "是否保存到文件", "bool", false, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "MaxFormattedCollectionItems", "最大格式化集合项数", "最大格式化集合项数", "int", 256, 1, 10000, true));
            });
        SetOperatorParameter(outputOp, "Format", "JSON");
        SetOperatorParameter(outputOp, "SaveToFile", false);
        flow.AddOperator(outputOp);
        ConnectPorts(flow, contourOp, "Contours", outputOp, "Data");

        // 7. 结果判定算子（官方最终判定事实源）
        var judgmentOp = CreateCanonicalResultJudgment(1320, 100, "GreaterOrEqual", "0");
        flow.AddOperator(judgmentOp);
        ConnectPorts(flow, contourOp, "ContourCount", judgmentOp, "Value");
        BindFinalDecision(flow, judgmentOp);

        return await PersistDemoProjectAsync(project);
    }

    /// <summary>
    /// 创建简单演示工程 - 只有图像采集和结果输出
    /// </summary>
    public async Task<ProjectDto> CreateSimpleDemoProjectAsync()
    {
        var project = new Project("简单检测演示", "最简化的检测流程示例");

        var flow = project.Flow;

        // 图像采集
        var acquisitionOp = CreateCanonicalOperator(
            OperatorType.ImageAcquisition,
            "图像采集",
            150,
            150,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, false);
                op.AddInputPort("FilePath", PortDataType.String, false);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddParameter(new Parameter(Guid.NewGuid(), "SourceType", "采集源", "选择图像来源类型", "enum", "File", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "FilePath", "文件路径", "图像文件路径", "file", "", null, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "CameraId", "相机", "相机设备ID", "cameraBinding", "", null, null, false));
            });
        SetOperatorParameter(acquisitionOp, "SourceType", "File");
        flow.AddOperator(acquisitionOp);

        // 结果输出
        var outputOp = CreateCanonicalOperator(
            OperatorType.ResultOutput,
            "结果输出",
            450,
            150,
            op =>
            {
                op.AddInputPort("Image", PortDataType.Image, false);
                op.AddInputPort("Result", PortDataType.Any, false);
                op.AddInputPort("Text", PortDataType.String, false);
                op.AddInputPort("Data", PortDataType.Any, false);
                op.AddOutputPort("Output", PortDataType.Any);
                op.AddOutputPort("Image", PortDataType.Image);
                op.AddOutputPort("Result", PortDataType.Any);
                op.AddOutputPort("Text", PortDataType.String);
                op.AddOutputPort("Data", PortDataType.Any);
                op.AddOutputPort("FilePath", PortDataType.String);
                op.AddParameter(new Parameter(Guid.NewGuid(), "Format", "输出格式", "输出格式", "enum", "JSON", null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "SaveToFile", "保存到文件", "是否保存到文件", "bool", false, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "MaxFormattedCollectionItems", "最大格式化集合项数", "最大格式化集合项数", "int", 256, 1, 10000, true));
            });
        SetOperatorParameter(outputOp, "Format", "JSON");
        SetOperatorParameter(outputOp, "SaveToFile", false);
        flow.AddOperator(outputOp);

        ConnectPorts(flow, acquisitionOp, "Image", outputOp, "Image");

        // 3. 结果判定算子（官方最终判定事实源）
        var judgmentOp = CreateCanonicalResultJudgment(750, 150, "NotEqual", "");
        flow.AddOperator(judgmentOp);
        ConnectPorts(flow, outputOp, "Output", judgmentOp, "Value");
        BindFinalDecision(flow, judgmentOp);

        return await PersistDemoProjectAsync(project);
    }

    private Core.Entities.Operator CreateCanonicalResultJudgment(
        double x,
        double y,
        string condition,
        string expectValue)
    {
        var judgmentOp = CreateCanonicalOperator(
            OperatorType.ResultJudgment,
            "结果判定",
            x,
            y,
            op =>
            {
                op.AddInputPort("Value", PortDataType.Any, false);
                op.AddInputPort("Confidence", PortDataType.Float, false);
                op.AddOutputPort("JudgmentResult", PortDataType.String);
                op.AddOutputPort("IsOk", PortDataType.Boolean);
                op.AddOutputPort("ConditionResult", PortDataType.Boolean);
                op.AddOutputPort("JudgmentValue", PortDataType.String);
                op.AddOutputPort("Details", PortDataType.String);
                op.AddParameter(new Parameter(Guid.NewGuid(), "FieldName", "Field Name", "判定字段名", "string", "Value", null, null, false));
                op.AddParameter(new Parameter(Guid.NewGuid(), "Condition", "Condition", "判定条件", "enum", condition, null, null, true));
                op.AddParameter(new Parameter(Guid.NewGuid(), "ExpectValue", "Expected Value", "期望值", "string", expectValue, null, null, false));
            });
        SetOperatorParameter(judgmentOp, "FieldName", "Value");
        SetOperatorParameter(judgmentOp, "Condition", condition);
        SetOperatorParameter(judgmentOp, "ExpectValue", expectValue);
        return judgmentOp;
    }

    private static void BindFinalDecision(OperatorFlow flow, Core.Entities.Operator judgmentOp)
    {
        var judgmentPort = judgmentOp.OutputPorts.First(p =>
            string.Equals(p.Name, "JudgmentResult", StringComparison.OrdinalIgnoreCase));
        flow.DecisionConfiguration = new DecisionConfiguration
        {
            FinalDecisionBinding = new FinalDecisionBinding
            {
                SourceOperatorId = judgmentOp.Id,
                SourceOutputPortId = judgmentPort.Id,
                SourceOutputName = judgmentPort.Name,
                DataType = DecisionValueType.String,
                Rule = DecisionInterpretationRule.StringMap,
                OkValue = "OK",
                NgValue = "NG"
            }
        };
    }

    private Core.Entities.Operator CreateCanonicalOperator(
        OperatorType type,
        string name,
        double x,
        double y,
        Action<Core.Entities.Operator> configureFallback)
    {
        if (_operatorFactory != null)
        {
            return _operatorFactory.CreateOperator(type, name, x, y);
        }

        var op = new Core.Entities.Operator(name, type, x, y);
        configureFallback(op);
        return op;
    }

    private static void SetOperatorParameter(Core.Entities.Operator op, string name, object value)
    {
        var param = op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        param?.SetValue(value);
    }

    private static void ConnectPorts(
        OperatorFlow flow,
        Core.Entities.Operator sourceOp,
        string sourcePortName,
        Core.Entities.Operator targetOp,
        string targetPortName)
    {
        var sourcePort = sourceOp.OutputPorts.First(p => string.Equals(p.Name, sourcePortName, StringComparison.OrdinalIgnoreCase));
        var targetPort = targetOp.InputPorts.First(p => string.Equals(p.Name, targetPortName, StringComparison.OrdinalIgnoreCase));
        flow.AddConnection(new OperatorConnection(sourceOp.Id, sourcePort.Id, targetOp.Id, targetPort.Id));
    }

    /// <summary>
    /// 获取演示说明
    /// </summary>
    public DemoGuideDto GetDemoGuide()
    {
        return new DemoGuideDto
        {
            Title = "ClearVision 演示指南",
            Description = "本演示展示了一个完整的PCB缺陷检测流程",
            Steps = new List<DemoStepDto>
            {
                new DemoStepDto
                {
                    Step = 1,
                    Title = "选择图像",
                    Description = "点击工具栏的'打开图像'按钮，选择一张PCB图像文件（支持JPG、PNG、BMP格式）",
                    ExpectedResult = "图像显示在主窗口中"
                },
                new DemoStepDto
                {
                    Step = 2,
                    Title = "配置算子",
                    Description = "在流程编辑器中，点击各个算子节点，在右侧属性面板中调整参数",
                    ExpectedResult = "算子参数更新"
                },
                new DemoStepDto
                {
                    Step = 3,
                    Title = "运行检测",
                    Description = "点击工具栏的'运行'按钮（▶）执行完整检测流程",
                    ExpectedResult = "检测进度显示，完成后显示结果"
                },
                new DemoStepDto
                {
                    Step = 4,
                    Title = "查看结果",
                    Description = "切换到'结果'视图，查看检测统计和缺陷列表",
                    ExpectedResult = "显示OK/NG判定、缺陷数量和位置"
                }
            },
            Tips = new List<string>
            {
                "可以通过拖拽算子库中的算子到画布来添加新算子",
                "在算子之间拖动连线来建立数据流",
                "使用鼠标滚轮缩放画布，按住空格拖动平移",
                "检测结果会实时显示在图像查看器中，缺陷用红色方框标注"
            }
        };
    }

    private async Task<ProjectDto> PersistDemoProjectAsync(Project project)
    {
        var flow = MapProjectToDto(project).Flow!;
        var saved = await _saveCoordinator.CreateProjectAsync(new ProjectCreateSaveRequest(
            project,
            flow,
            JsonSerializer.Serialize(flow, JsonOptions),
            _projectAssetStorage == null ? null : new ProjectAssetsDto()));
        var dto = MapProjectToDto(saved.Project);
        dto.Flow = flow;
        return dto;
    }

    private static ProjectDto MapProjectToDto(Project project)
    {
        return new ProjectDto
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            Version = project.Version,
            PersistenceRevision = project.PersistenceRevision,
            CreatedAt = project.CreatedAt,
            ModifiedAt = project.ModifiedAt,
            LastOpenedAt = project.LastOpenedAt,
            GlobalSettings = project.GlobalSettings,
            GlobalVariables = project.GlobalVariables,
            Flow = new OperatorFlowDto
            {
                Id = project.Flow.Id,
                Name = project.Flow.Name,
                DecisionConfiguration = project.Flow.DecisionConfiguration,
                Operators = project.Flow.Operators.Select(op => new OperatorDto
                {
                    Id = op.Id,
                    Name = op.Name,
                    Type = op.Type,
                    X = op.Position.X,
                    Y = op.Position.Y,
                    IsEnabled = op.IsEnabled,
                    ExecutionStatus = op.ExecutionStatus,
                    ExecutionTimeMs = op.ExecutionTimeMs,
                    ErrorMessage = op.ErrorMessage,
                    InputPorts = op.InputPorts.Select(p => new PortDto
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Direction = p.Direction,
                        DataType = p.DataType,
                        IsRequired = p.IsRequired
                    }).ToList(),
                    OutputPorts = op.OutputPorts.Select(p => new PortDto
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Direction = p.Direction,
                        DataType = p.DataType,
                        IsRequired = p.IsRequired
                    }).ToList(),
                    Parameters = op.Parameters.Select(p => new ParameterDto
                    {
                        Id = p.Id,
                        Name = p.Name,
                        DisplayName = p.DisplayName,
                        Description = p.Description,
                        DataType = p.DataType,
                        Value = p.GetValue(),
                        DefaultValue = p.DefaultValue,
                        MinValue = p.MinValue,
                        MaxValue = p.MaxValue,
                        IsRequired = p.IsRequired
                    }).ToList()
                }).ToList(),
                Connections = project.Flow.Connections.Select(conn => new OperatorConnectionDto
                {
                    Id = conn.Id,
                    SourceOperatorId = conn.SourceOperatorId,
                    SourcePortId = conn.SourcePortId,
                    TargetOperatorId = conn.TargetOperatorId,
                    TargetPortId = conn.TargetPortId
                }).ToList()
            }
        };
    }
}

/// <summary>
/// 演示指南DTO
/// </summary>
public class DemoGuideDto
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<DemoStepDto> Steps { get; set; } = new();
    public List<string> Tips { get; set; } = new();
}

/// <summary>
/// 演示步骤DTO
/// </summary>
public class DemoStepDto
{
    public int Step { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ExpectedResult { get; set; } = string.Empty;
}
