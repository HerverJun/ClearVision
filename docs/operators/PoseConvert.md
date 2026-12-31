# 位姿单位姿态转换 / PoseConvert

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PoseConvertOperator` |
| 枚举值 (Enum) | `OperatorType.PoseConvert` |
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
该算子用于显式转换 6D 位姿的长度单位（m <-> mm）与旋转姿态表示（Matrix4x4 / ZYX_Deg / XYZ_Deg / ZXZ_Deg / RotVec_Rad）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于双精度 SO(3)/SE(3) 的三维位姿长度单位与姿态角显式互转` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：强制显式配置源/目标长度单位（m 或 mm）与源/目标姿态格式（Matrix4x4、ZYX_Deg、XYZ_Deg、ZXZ_Deg、RotVec_Rad）；支持 4x4 齐次矩阵、6 元素数组/字典与标量 X~Rz 端口输入，内部经双精度 SO(3) 投影与四元数无奇异点转换后再按目标量纲输出 Matrix4x4、6D 数组与分解标量，彻底消除 1000 倍与 57.3 倍量纲错配。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Pose`、`X`、`Y`、`Z`、`Rx`、`Ry`、`Rz`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PoseConvertCore -> Pose3DRotationMath（Shepperd 四元数奇异点免疫转换 + Rodrigues 轴角 + 显式 m/mm 缩放）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `SourceLengthUnit` | 源长度单位 | `enum` | m | m/米(m)；mm/毫米(mm) | Yes | 输入位姿平移坐标当前所处的长度单位。 |
| `TargetLengthUnit` | 目标长度单位 | `enum` | mm | m/米(m)；mm/毫米(mm) | Yes | 输出位姿平移坐标期望转换至的长度单位。 |
| `SourceAngleFormat` | 源姿态格式 | `enum` | Matrix4x4 | Matrix4x4/4x4齐次矩阵；ZYX_Deg/欧拉角 ZYX (度)；XYZ_Deg/欧拉角 XYZ (度)；ZXZ_Deg/欧拉角 ZXZ (度)；RotVec_Rad/旋转矢量 (弧度) | Yes | 输入位姿旋转分量的表示格式。 |
| `TargetAngleFormat` | 目标姿态格式 | `enum` | ZYX_Deg | Matrix4x4/4x4齐次矩阵；ZYX_Deg/欧拉角 ZYX (度)；XYZ_Deg/欧拉角 XYZ (度)；ZXZ_Deg/欧拉角 ZXZ (度)；RotVec_Rad/旋转矢量 (弧度) | Yes | 输出姿态分量 Rx/Ry/Rz 采用的表示格式。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Pose` | 输入位姿 | `Any` | No | 待转换的 4x4 矩阵（Matrix4x4 / JSON）或 6D 位姿（[X,Y,Z,Rx,Ry,Rz] / 字典）。 |
| `X` | X | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 X 分量。 |
| `Y` | Y | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Y 分量。 |
| `Z` | Z | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Z 分量。 |
| `Rx` | Rx | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Rx 分量。 |
| `Ry` | Ry | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Ry 分量。 |
| `Rz` | Rz | `Float` | No | 当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Rz 分量。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `PoseMatrix` | 目标矩阵 | `Any` | 已转换为 TargetLengthUnit 的 4x4 齐次刚体变换矩阵（System.Numerics.Matrix4x4）。 |
| `PoseMatrixJson` | 目标矩阵JSON | `String` | PoseMatrix 对应的平台标准 4x4 矩阵 JSON 文本。 |
| `PoseArray` | 6D位姿数组 | `Any` | 转换后的 [X, Y, Z, Rx, Ry, Rz] 双精度数组。 |
| `X` | X | `Float` | 转换到 TargetLengthUnit 后的 X 平移坐标。 |
| `Y` | Y | `Float` | 转换到 TargetLengthUnit 后的 Y 平移坐标。 |
| `Z` | Z | `Float` | 转换到 TargetLengthUnit 后的 Z 平移坐标。 |
| `Rx` | Rx | `Float` | 转换到 TargetAngleFormat 后的 Rx 姿态分量。 |
| `Ry` | Ry | `Float` | 转换到 TargetAngleFormat 后的 Ry 姿态分量。 |
| `Rz` | Rz | `Float` | 转换到 TargetAngleFormat 后的 Rz 姿态分量。 |
| `TargetLengthUnit` | 目标长度单位 | `String` | 输出长度单位（m 或 mm）。 |
| `TargetAngleFormat` | 目标姿态格式 | `String` | 输出姿态表示格式名称。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`292C6F6549D9082C9F98F46FAB461FAC8E6D653C0E544CB80170A80521BCEF47`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DInputParser`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DRotationMath`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DSerialization`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PoseConvertCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将手眼标定输出的米（m）级 4x4 矩阵转换为工业机器人控制器所需的毫米（mm）与 ZYX 欧拉角（KUKA/ABB/FANUC）或旋转矢量（UR）。
- 适合 (Suitable)：将机器人上报的 mm + 欧拉角/旋转矢量转换为手眼链路所需的 m + Matrix4x4。
- 不适合 (Not Suitable)：一维长度/像素标量单位换算（请使用 UnitConvert 算子）。
- 不适合 (Not Suitable)：不同物理坐标系之间的空间变换（请使用 HandEyeTransform 或 PixelToWorldTransform）。

## 已知限制 / Known Limitations
1. 当 TargetAngleFormat 设为 Matrix4x4 时，分解输出端口 Rx/Ry/Rz 默认按 ZYX_Deg 投影展示，请以 PoseMatrix 或选择目标欧拉/轴角格式为准。
2. 欧拉角在万向节锁奇异点处不唯一，但重建得到的旋转矩阵与物理姿态完全等价。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
