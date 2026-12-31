# 手眼坐标变换 / HandEyeTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HandEyeTransformOperator` |
| 枚举值 (Enum) | `OperatorType.HandEyeTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.0.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | No |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于消费 HandEye 4x4 标定包，将相机坐标系下的目标位姿转换至机器人基座坐标系并分解输出 X/Y/Z/Rx/Ry/Rz。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 CalibrationBundleV2(HandEye) 的 SE(3) 手眼运行时坐标链变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：反序列化并严格校验 HandEye 类型 CalibrationBundleV2（含 Quality.Accepted 门禁与 SE(3) 正交校验），按 TargetFrame 自动识别 eye_in_hand（执行 T_base_tool * T_tool_cam * T_cam_obj，强制要求 RobotFlangePose）或 eye_to_hand（执行 T_base_cam * T_cam_obj）；支持 4x4 矩阵与 6D 位姿多格式输入、可选长度单位换算与欧拉角/旋转矢量分解输出，并显式附带标定单位说明。
- 先校验必填输入：`ObjectPoseInCamera`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`CalibrationData`、`RobotFlangePose`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `HandEyeTransformCore（CalibrationBundleV2Json + CalibrationBundleV2PoseHelpers + Pose3DRotationMath）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationData` | 标定数据 JSON | `string` | "" | - | No | 未连接 CalibrationData 端口时使用的内联 HandEye CalibrationBundleV2 JSON 字符串。 |
| `RequireAcceptedQuality` | 要求验收质量门禁 | `bool` | true | - | Yes | 是否强制要求标定包 Quality.Accepted 为 true（生产环境建议开启）。 |
| `InputPoseFormat` | 6D输入姿态格式 | `enum` | ZYX_Deg | ZYX_Deg/欧拉角 ZYX (度)；XYZ_Deg/欧拉角 XYZ (度)；ZXZ_Deg/欧拉角 ZXZ (度)；RotVec_Rad/旋转矢量 (弧度) | Yes | 当 ObjectPoseInCamera 或 RobotFlangePose 传入 6D 位姿而非 4x4 矩阵时使用的旋转表示格式。 |
| `OutputAngleFormat` | 输出姿态格式 | `enum` | ZYX_Deg | ZYX_Deg/欧拉角 ZYX (度)；XYZ_Deg/欧拉角 XYZ (度)；ZXZ_Deg/欧拉角 ZXZ (度)；RotVec_Rad/旋转矢量 (弧度) | Yes | 分解输出 Rx/Ry/Rz 时采用的旋转表示格式。 |
| `OutputLengthUnit` | 输出长度单位 | `enum` | Preserve | Preserve/保持标定单位；m/米(m)；mm/毫米(mm) | Yes | 选择保持标定包原始单位，或显式换算为米(m) / 毫米(mm)。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | No | HandEye 类型 CalibrationBundleV2 JSON 字符串；未连接时可由同名参数提供。 |
| `ObjectPoseInCamera` | 相机系目标位姿 | `Any` | Yes | 目标在相机坐标系下的 4x4 齐次位姿矩阵（Matrix4x4 / JSON）或 6D 位姿（[X,Y,Z,Rx,Ry,Rz]）。 |
| `RobotFlangePose` | 机器人法兰位姿 | `Any` | No | 当前机器人在基座坐标系下的末端法兰位姿；Eye-in-Hand 构型下为必填输入。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `TargetPoseInBase` | 基座系目标矩阵 | `Any` | 目标在机器人基座坐标系下的 4x4 齐次刚体变换矩阵（System.Numerics.Matrix4x4）。 |
| `TargetPoseInBaseJson` | 基座系位姿JSON | `String` | TargetPoseInBase 对应的平台标准 4x4 矩阵 JSON 文本。 |
| `X` | X | `Float` | 目标在机器人基座坐标系下的 X 坐标（单位见 OutputUnit）。 |
| `Y` | Y | `Float` | 目标在机器人基座坐标系下的 Y 坐标（单位见 OutputUnit）。 |
| `Z` | Z | `Float` | 目标在机器人基座坐标系下的 Z 坐标（单位见 OutputUnit）。 |
| `Rx` | Rx | `Float` | 按 OutputAngleFormat 分解的 Rx 姿态分量。 |
| `Ry` | Ry | `Float` | 按 OutputAngleFormat 分解的 Ry 姿态分量。 |
| `Rz` | Rz | `Float` | 按 OutputAngleFormat 分解的 Rz 姿态分量。 |
| `CalibrationUnit` | 标定单位 | `String` | 手眼标定包声明的长度单位（通常为 m 或 mm）。 |
| `OutputUnit` | 输出单位 | `String` | TargetPoseInBase 与 X/Y/Z 实际采用的长度单位（m 或 mm）。 |
| `UnitNotice` | 单位与构型说明 | `String` | 显式标明标定单位、输出单位、姿态表示及所采用的手眼变换公式。 |
| `CalibrationType` | 手眼构型 | `String` | 由标定包 TargetFrame 解析得到的手眼构型（eye_in_hand 或 eye_to_hand）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CalibrationData` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | CalibrationData | `HANDEYE_TRANSFORM_CALIBRATION_DATA` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`0222B58802BF1514E88D43B9A0D699BBCA313365B37A8581E01FA70C17A7E1B0`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2PoseHelpers`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DInputParser`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DRotationMath`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DSerialization`
- `type:ClearVision.Product.Infrastructure.Operators.HandEyeTransformCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级 4x4 双精度刚体矩阵乘法与欧拉/旋转矢量分解） |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：Eye-in-Hand（眼在手上）或 Eye-to-Hand（眼在手外）手眼标定完成后的产线实时目标位姿计算。
- 适合 (Suitable)：连接 PoseConvert 与 RobotPoseFormat 构建标准机器人视觉引导坐标链路。
- 不适合 (Not Suitable)：二维像素点到平面世界坐标的单应/仿射映射（请改用 PixelToWorldTransform）。
- 不适合 (Not Suitable)：未完成 HandEyeCalibration 求解或标定包 Quality.Accepted=false 的未验收标定结果直接投产。

## 已知限制 / Known Limitations
1. 输入的 ObjectPoseInCamera 与 RobotFlangePose 平移量纲必须与标定包 Unit（通常为 m）保持一致。
2. Eye-in-Hand 模式下必须提供 RobotFlangePose，否则算子将失败关闭。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
