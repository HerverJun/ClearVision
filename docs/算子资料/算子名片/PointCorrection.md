# 点位刚性补偿 / PointCorrection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PointCorrectionOperator` |
| 枚举值 (Enum) | `OperatorType.PointCorrection` |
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
该算子用于根据检测点/角度与参考点/角度计算像素空间二维刚性补偿量、变换矩阵及可选批量点集纠偏；按 PixelSize 输出 mm 前需确认标定尺度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维平面刚性位姿纠偏与旋转中心运动学补偿` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 InvariantCulture 与有限数门禁解析实测点/参考点及距离防呆阈值（MaxAllowedDistance）；在 TranslationOnly 模式下物理隔离旋转中心参数并输出纯平移偏差，在 TranslationRotation 模式下按 [-180°, 180°) 严格 IEEE-754 归一化差角（ReferenceAngle - DetectedAngle）与所选旋转中心（Origin / DetectedPoint / ReferencePoint / Custom）求解机构平台平移补偿量 Δt = (ref - C) - R*(det - C) 及全局像素空间 2x3 齐次刚性变换矩阵，并以 DetectedPoint 为局部锚点批量映射可选 TargetPoints 防大坐标灾难性相消。
- 先校验必填输入：`DetectedPoint`、`ReferencePoint`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`DetectedAngle`、`ReferenceAngle`、`RotationCenter`、`TargetPoints`。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PointCorrectionCore (TryCompute / NormalizeAngle / double.SinCosPi / TransformPointAnchored)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CorrectionMode` | 校正模式 | `enum` | TranslationOnly | TranslationOnly/仅平移；TranslationRotation/平移加旋转 | Yes | 位姿纠偏模式：TranslationOnly 仅计算平移差，TranslationRotation 同时计算旋转与绕指定旋转中心的平移刚性变换。 |
| `OutputUnit` | 输出单位 | `enum` | Pixel | Pixel/像素；mm/毫米 | Yes | CorrectionX、CorrectionY 及距离防呆阈值的单位：Pixel 为像素，mm 按 PixelSize 换算为毫米。 |
| `PixelSize` | 像素尺寸 | `double` | 1 | [1E-09, 1000000] | Yes | 单像素对应的物理毫米当量（单位：mm/px，正有限数），仅在 OutputUnit 为 mm 时生效。 |
| `MaxAllowedDistance` | Max Allowed Distance | `double` | 0 | [0, 1000000] | Yes | 检测点与参考点间允许的最大安全距离（单位同 OutputUnit）；0 表示不限制，超限则执行报错拦截。 |
| `RotationCenterMode` | Rotation Center Mode | `enum` | Origin | Origin/坐标原点(0,0)；DetectedPoint/当前检测点；ReferencePoint/基准参考点；Custom/自定义旋转中心 | Yes | TranslationRotation 模式下的旋转中心绑定方式：默认 Origin 保持与全局 2x3 矩阵平移项一致，DetectedPoint/ReferencePoint/Custom 计算绕对应中心先旋转后平移的机构补偿量。 |
| `RotationCenterX` | Rotation Center X | `double` | 0 | [-1000000000, 1000000000] | Yes | 未连接 RotationCenter 端口且 RotationCenterMode=Custom 时的自定义旋转中心像素 X 坐标。 |
| `RotationCenterY` | Rotation Center Y | `double` | 0 | [-1000000000, 1000000000] | Yes | 未连接 RotationCenter 端口且 RotationCenterMode=Custom 时的自定义旋转中心像素 Y 坐标。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `DetectedPoint` | 检测点 | `Point` | Yes | 当前实测特征点像素坐标（支持 Position、OpenCvSharp 点、二维数组/元组、JSON 或含有限数值 X/Y 的字典）。 |
| `DetectedAngle` | 检测角度 | `Float` | No | 当前实测目标旋转角度（单位：°），未连接时默认取 0°（显式传入非有限值时失败关闭）。 |
| `ReferencePoint` | 参考点 | `Point` | Yes | 示教基准参考点像素坐标（支持 Position、OpenCvSharp 点、二维数组/元组、JSON 或含有限数值 X/Y 的字典）。 |
| `ReferenceAngle` | 参考角度 | `Float` | No | 示教基准参考角度（单位：°），未连接时默认取 0°（显式传入非有限值时失败关闭）。 |
| `RotationCenter` | 旋转中心 | `Point` | No | 可选的动态自定义旋转中心像素坐标；在 TranslationRotation 且 RotationCenterMode=Custom 时生效并优先于 RotationCenterX/Y 参数。 |
| `TargetPoints` | 待纠偏点集 | `PointList` | No | 可选的批量待纠偏像素点列表；连接后以 DetectedPoint 为局部锚点应用同一像素刚性变换并输出至 CorrectedPoints。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CorrectionX` | X补偿量 | `Float` | 绕有效旋转中心旋转 CorrectionAngle 后将检测点纠偏至参考点所需的 X 轴平移补偿量（单位由 OutputUnit 决定）。 |
| `CorrectionY` | Y补偿量 | `Float` | 绕有效旋转中心旋转 CorrectionAngle 后将检测点纠偏至参考点所需的 Y 轴平移补偿量（单位由 OutputUnit 决定）。 |
| `CorrectionAngle` | 角度补偿量 | `Float` | 严格归一化到半开区间 [-180°, 180°) 的旋转补偿角度（单位：°，仅平移模式下固定为 0）。 |
| `TransformMatrix` | 变换矩阵 | `Any` | 将像素空间点 p 刚性映射至 R*(p - DetectedPoint) + ReferencePoint 的全局 2x3 仿射变换矩阵（double[2][3]）。 |
| `TransformUnit` | 变换矩阵单位 | `String` | TransformMatrix 所在的坐标空间单位标识，固定输出为 Pixel。 |
| `CorrectedPoints` | 纠偏后点集 | `PointList` | 对可选输入 TargetPoints 应用像素空间刚性纠偏变换后的二维点列表（List<Position>，未提供 TargetPoints 时为空列表）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CorrectionMode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `POINT_CORRECTION_MODE_REQUIRED` |
| `OutputUnit` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `POINT_CORRECTION_OUTPUT_UNIT_REQUIRED` |
| `PixelSize` | metadata; - | visible: -; hidden: ALL(OutputUnit != mm) | enabled: -; disabled: ALL(OutputUnit != mm) | ALL(OutputUnit != mm) | - | - | `POINT_CORRECTION_PIXEL_SIZE_ONLY_IN_MM` |
| `RotationCenterMode` | metadata; - | visible: -; hidden: ALL(CorrectionMode != TranslationRotation) | enabled: -; disabled: ALL(CorrectionMode != TranslationRotation) | ALL(CorrectionMode != TranslationRotation) | - | - | `POINT_CORRECTION_PIVOT_ONLY_IN_TRANSLATION_ROTATION` |
| `RotationCenterX` | optional; - | visible: -; hidden: ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | enabled: -; disabled: ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | - | RotationCenter | `POINT_CORRECTION_CUSTOM_PIVOT_COORDINATES` |
| `RotationCenterY` | optional; - | visible: -; hidden: ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | enabled: -; disabled: ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | ANY(CorrectionMode != TranslationRotation \|\| RotationCenterMode != Custom) | - | RotationCenter | `POINT_CORRECTION_CUSTOM_PIVOT_COORDINATES` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9F0FB1CAB75B7A53FE04B362E49C5508702E07609DEC229DC9341F9AEBB6A103`
- `type:ClearVision.Product.Infrastructure.Operators.PointCorrectionCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（单点位姿纠偏）；提供 N 个 TargetPoints 时为 O(N) |
| 典型耗时 (Typical Latency) | < 0.05 ms（单点标量与三角函数计算） |
| 内存特征 (Memory Profile) | O(1)（单点 2x3 矩阵与标量输出）；提供 N 个 TargetPoints 时为 O(N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：平面视觉引导（机械手 TCP / UVW 对位平台）中按坐标原点、实测特征点、参考点或自定义旋转中心计算将当前位姿对齐至示教位姿的平移与旋转补偿量。
- 适合 (Suitable)：带最大允许纠偏行程防呆拦截（MaxAllowedDistance）的单点纠偏与多特征点批量像素刚性纠偏（TargetPoints -> CorrectedPoints）。
- 不适合 (Not Suitable)：图像坐标系与机械手物理坐标系存在旋转夹角、镜像或透视倾斜且尚未完成九点手眼标定的直接物理轴下发。
- 不适合 (Not Suitable)：三维空间六自由度（6-DoF）空间姿态变换补偿。

## 已知限制 / Known Limitations
1. RotationCenterMode 默认值为 Origin (0, 0) 以兼容全局齐次变换平移分量；若机械手或 UVW 平台绕吸嘴/法兰/自定义工具中心旋转，请切换为 DetectedPoint、ReferencePoint 或 Custom。
2. 即使 OutputUnit 选为 mm，TransformMatrix 与 CorrectedPoints 仍固定保持像素空间坐标，且 TransformUnit 恒输出 Pixel。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
