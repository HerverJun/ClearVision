# 手眼标定验证 / HandEyeCalibrationValidator

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HandEyeCalibrationValidatorOperator` |
| 枚举值 (Enum) | `OperatorType.HandEyeCalibrationValidator` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.0.1` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于验证手眼标定 CalibrationBundleV2 并生成质量指标、HTML 报告和位姿建议。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `手眼标定三维位姿一致性验证` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 InvariantCulture 解析 CalibrationType 与多格式三维机器人位姿、标定板位姿及 HandEye 类型 CalibrationBundleV2 标定包，对全部位姿与手眼矩阵执行 SE(3) 右手正交刚体门禁与构型一致性校验；在纯托管双精度下基于静态参考系闭环约束、SO(3) Kabsch 投影均值、Atan2 反对称轴角残差与防上溢 SafeHypot3D 评估平移与旋转一致性，输出有限值门禁复核后的标量误差、质量评级、HTML 安全转义诊断报告、改进建议及更新质量元数据后的标定包。
- 先校验必填输入：`RobotPoses`、`CalibrationBoardPoses`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`CalibrationData`。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `HandEyeCalibrationValidatorCore (SE(3) Rigid Guard & Double-Precision Closed-Loop Atan2/SafeHypot3D Evaluator) -> CalibrationBundleV2Json`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationType` | 标定类型 | `enum` | eye_in_hand | eye_in_hand/眼在手上；eye_to_hand/眼在手外 | Yes | 待验证的手眼系统构型：eye_in_hand 为相机随机械臂末端运动，eye_to_hand 为相机固定安装于基座外部。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `RobotPoses` | 机器人位姿列表 | `Any` | Yes | 用于精度验证的机器人 4x4 齐次位姿序列，必须与标定板位姿按采样顺序一一对应。 |
| `CalibrationBoardPoses` | 标定板位姿列表 | `Any` | Yes | 用于精度验证的相机系标定板 4x4 齐次外参位姿序列，数量须与机器人位姿一致。 |
| `CalibrationData` | 标定数据 | `String` | No | 待验证的 HandEye 类型 CalibrationBundleV2 JSON 字符串（必须包含有效的 Transform3D 刚体矩阵）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | 写入最新验证误差、质量等级与 Accepted 门禁状态后的 HandEye 类型 CalibrationBundleV2 JSON 字符串。 |
| `MeanError` | 平均误差 | `Float` | 验证位姿集上的闭环平均三维平移误差（单位与标定包 Unit 一致，通常为 m）。 |
| `MaxError` | 最大误差 | `Float` | 验证位姿集上的闭环最大单点三维平移误差（单位与标定包 Unit 一致，通常为 m）。 |
| `MeanRotationError` | 平均旋转误差 | `Float` | 验证位姿集上的闭环平均姿态旋转角度残差（单位：度 deg）。 |
| `Quality` | 质量评级 | `String` | 手眼一致性验证质量评级（如 excellent、good、acceptable、poor），poor 表示未通过验收。 |
| `HtmlReport` | HTML诊断报告 | `String` | 包含逐位姿残差明细与统计评估的可视化 HTML 验证报告文本。 |
| `Suggestions` | 优化建议 | `Any` | 根据验证误差分布生成的标定重采或工装排查建议列表。 |
| `SuggestedValidationPoses` | 建议验证位姿 | `String` | 推荐补充测试的机器人验证位姿 JSON 字符串。 |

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
- 组合指纹 (Generation Fingerprint)：`7D1317F07CD9C7557E03212AC4AD4973AC600238416D56622B9620298DA31E1C`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2PoseHelpers`
- `type:ClearVision.Product.Infrastructure.Calibration.HandEyeCalibrationValidator`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DSerialization`
- `type:ClearVision.Product.Infrastructure.Operators.HandEyeCalibrationValidatorCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)（N 为验证位姿对数量） |
| 典型耗时 (Typical Latency) | HandEyeCalibrationValidatorContractRunner 契约基线：24 组用例通过，合成位姿包平均耗时约 1.8 ms |
| 内存特征 (Memory Profile) | O(N)（存储 N 组双精度验证位姿矩阵与一致性报告数据） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：使用独立采集的机器人与标定板位姿样本，对手眼标定结果进行离线复核或现场调试一致性检验。
- 适合 (Suitable)：在下游坐标转换算子消费 CalibrationBundleV2 之前执行自动化质量门禁拦截。
- 适合 (Suitable)：生成面向现场工程师的可视化 HTML 精度诊断报告与补充验证位姿建议。
- 不适合 (Not Suitable)：从零求解手眼变换矩阵本身（AX=XB 求解请使用 HandEyeCalibration 算子）。
- 不适合 (Not Suitable)：直接输入未按平台标准位姿 Schema 归一化的任意畸形位姿数组或非刚体仿射/反射矩阵。
- 不适合 (Not Suitable)：将 HTML 报告文本作为下游自动化解析契约（自动化逻辑应消费标量误差与 Quality 端口）。

## 已知限制 / Known Limitations
1. 缺失 RobotPoses、CalibrationBoardPoses 或有效位姿对少于 2 组会触发执行失败，调用方不应硬编码绑定具体错误文本。
2. 位姿 JSON 必须遵循 Pose3DSerialization 使用的平台 Matrix4x4 行主序序列化格式，且所有位姿与手眼矩阵须满足 SE(3) 右手正交刚体约束。
3. 质量阈值是基于验证样本闭环一致性的工程门禁，不等同于完整的产线计量不确定度模型。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
