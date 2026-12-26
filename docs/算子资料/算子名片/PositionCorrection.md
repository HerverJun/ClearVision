# ROI位姿补偿（像素） / PositionCorrection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PositionCorrectionOperator` |
| 枚举值 (Enum) | `OperatorType.PositionCorrection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.1.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于根据参考点与基准点的像素偏差，对 ROI 坐标执行平移或平移旋转补偿并输出变换信息；作为物理世界补偿使用前需先完成标定。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `像素空间 ROI 跟随位姿补偿` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格以 InvariantCulture 与有限数门禁解析必填点（ReferencePoint、BasePoint）及可选 ROI 起点（RoiX、RoiY）；在 Translation 模式下彻底隔离隐藏的角度参数并叠加 (ReferencePoint - BasePoint) 纯平移偏差，在 TranslationRotation 模式下按 [-180°, 180°) 归一化差角（ReferenceAngle - CurrentAngle）通过 double.SinCosPi 围绕 BasePoint 旋转局部向量后再平移至 ReferencePoint，经 Int32 溢出保护取整后输出跟随像素坐标、精确浮点实际位移与 2x3 刚性矩阵。
- 先校验必填输入：`ReferencePoint`、`BasePoint`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`RoiX`、`RoiY`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PositionCorrectionCore (TryCompute / NormalizeAngle / double.SinCosPi / TryBuildRigidTransformMatrix / TryRoundCoordinateToInt32)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CorrectionMode` | 校正模式 | `enum` | Translation | Translation/仅平移；TranslationRotation/平移加旋转 | Yes | ROI 跟随补偿模式：Translation 仅叠加平移偏移，TranslationRotation 绕基准点旋转后再平移。 |
| `ReferenceAngle` | 参考角度 | `double` | 0 | [-360, 360] | Yes | 用于计算旋转差（ReferenceAngle - CurrentAngle）的目标角度参数（单位：°，-360~360，仅在 TranslationRotation 模式下生效）。 |
| `CurrentAngle` | 当前角度 | `double` | 0 | [-360, 360] | Yes | 用于计算旋转差（ReferenceAngle - CurrentAngle）的起始角度参数（单位：°，-360~360，仅在 TranslationRotation 模式下生效，运行期可被 BaseAngle / CurrentAngle 输入覆盖）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `ReferencePoint` | 当前参考点 | `Point` | Yes | 当前帧定位到的目标参考点像素坐标（支持 Position、OpenCvSharp 点、二维元组/数组、含 X/Y 的字典/JSON 或 InvariantCulture 'x,y' 文本）。 |
| `BasePoint` | 基准点 | `Point` | Yes | 模板示教阶段记录的基准特征点像素坐标，同时作为旋转补偿的旋转中心。 |
| `RoiX` | ROI起点X | `Integer` | No | 示教阶段原始 ROI 左上角或锚点的 X 像素坐标，未连接时默认取 0（显式传入非法或非有限值时失败关闭）。 |
| `RoiY` | ROI起点Y | `Integer` | No | 示教阶段原始 ROI 左上角或锚点的 Y 像素坐标，未连接时默认取 0（显式传入非法或非有限值时失败关闭）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CorrectedX` | 补偿后X | `Integer` | 经平移或平移旋转刚性补偿后四舍五入的 ROI X 像素坐标（单位：px，含 Int32 范围溢出保护）。 |
| `CorrectedY` | 补偿后Y | `Integer` | 经平移或平移旋转刚性补偿后四舍五入的 ROI Y 像素坐标（单位：px，含 Int32 范围溢出保护）。 |
| `OffsetX` | 基准偏移X | `Float` | 当前参考点相对基准点的纯平移 X 像素偏差（ReferencePoint.X - BasePoint.X，单位：px）。 |
| `OffsetY` | 基准偏移Y | `Float` | 当前参考点相对基准点的纯平移 Y 像素偏差（ReferencePoint.Y - BasePoint.Y，单位：px）。 |
| `Angle` | 角度 | `Float` | 实际应用的归一化旋转补偿角度（ReferenceAngle - CurrentAngle，单位：°，范围 [-180, 180)）。 |
| `AppliedOffsetX` | 实际应用偏移X | `Float` | 含旋转效应后 ROI 坐标实际发生的 X 总位移量（精确未取整浮点位移 ExactCorrectedX - RoiX，单位：px）。 |
| `AppliedOffsetY` | 实际应用偏移Y | `Float` | 含旋转效应后 ROI 坐标实际发生的 Y 总位移量（精确未取整浮点位移 ExactCorrectedY - RoiY，单位：px）。 |
| `TransformMatrix` | 变换矩阵 | `Any` | 从示教基准坐标系变换到当前参考坐标系的像素空间 2x3 刚性变换矩阵（double[2][3]）。 |
| `RotationCenter` | 旋转中心 | `Point` | 执行刚性旋转补偿所围绕的中心点像素坐标（即输入 BasePoint）。 |
| `CompensationMode` | 补偿模式 | `String` | 本次执行实际采用的规范化位姿补偿模式标识字符串（Translation 或 TranslationRotation）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CorrectionMode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `POSITION_CORRECTION_MODE_REQUIRED` |
| `CurrentAngle` | metadata; - | visible: -; hidden: ALL(CorrectionMode != TranslationRotation) | enabled: -; disabled: ALL(CorrectionMode != TranslationRotation) | ALL(CorrectionMode != TranslationRotation) | - | - | `POSITION_CORRECTION_ANGLES_ONLY_IN_TRANSLATION_ROTATION` |
| `ReferenceAngle` | metadata; - | visible: -; hidden: ALL(CorrectionMode != TranslationRotation) | enabled: -; disabled: ALL(CorrectionMode != TranslationRotation) | ALL(CorrectionMode != TranslationRotation) | - | - | `POSITION_CORRECTION_ANGLES_ONLY_IN_TRANSLATION_ROTATION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`7D47DC6DCD2E9CADE78EE06D28642834A8B097C15181D1B1C836443F2F6DF5F3`
- `type:ClearVision.Product.Infrastructure.Operators.PositionCorrectionCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级二维刚性坐标变换） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯托管标量几何运算） |
| 内存特征 (Memory Profile) | O(1)（仅 2x3 矩阵与标量输出） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：上游定位算子检出当前帧特征点后，驱动下游轴对齐裁剪/测量 ROI 起点跟随平移或旋转偏移。
- 适合 (Suitable)：在像素坐标系内构造绕基准点旋转并平移至当前特征点的 2x3 刚性跟随变换矩阵。
- 不适合 (Not Suitable)：需要同时输出带旋转角度的斜矩形 ROI（SearchRegion 字典结构）供卡尺/测量算子消费的场景（应优先使用 ROI位姿变换 RoiTransform 算子）。
- 不适合 (Not Suitable)：未经相机与手眼标定的机械手物理坐标直接补偿。

## 已知限制 / Known Limitations
1. 注意角度定义：旋转角 Angle = NormalizeAngle(ReferenceAngle - CurrentAngle)，归一化至半开区间 [-180°, 180°)，请确认示教角与当前实测角的绑定关系。
2. CorrectedX 与 CorrectedY 按银行家舍入（MidpointRounding.ToEven）取整为 Int32 像素坐标（越出 Int32 范围时失败关闭），亚像素位移请读取 AppliedOffsetX/Y 或 TransformMatrix。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
