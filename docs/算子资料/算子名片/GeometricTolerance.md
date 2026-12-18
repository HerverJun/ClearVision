# 二维几何公差判定 / GeometricTolerance

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GeometricToleranceOperator` |
| 枚举值 (Enum) | `OperatorType.GeometricTolerance` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于特征与基准评估平行度、垂直度、位置度、同心度等受限二维公差带并输出判定。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `局部锚点双精度二维基准系构建与受限 GD&T 几何公差带数值评定` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 CultureInfo.InvariantCulture 与严格正有限公差限值（ZoneSize > 0）校验活跃参数，并在非 Position 模式下物理隔离 EvaluationMode / NominalX / NominalY；全程在 IEEE-754 双精度局部锚点中心化坐标系下评定平行度、垂直度端点法向/切向投影带宽、位置度双基准施密特正交基准系（DRF）L2/L∞/L1 径向偏移（拦截双基准平行/近似共线退化）及同心度圆心防溢出欧氏偏移，同步执行局部平移不变一阶不确定度传播；提供可选底图（CV_8U/CV_16U/CV_32F 的 1/3/4 通道）时安全归一化至 CV_8UC3 画布并经 [-16384, 16384] Liang-Barsky 裁剪叠加绘制。
- 先校验必填输入：`FeaturePrimary`、`DatumA`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image`、`DatumB`、`DatumC`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `GeometricToleranceCore（TryParseParameters / TryEvaluate / BuildOverlayPlan / TryClipSegmentLiangBarsky）, ImageInputRuntimeContractEvaluator.TryValidate, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ToleranceType` | Tolerance Type | `enum` | Parallelism | Parallelism/平行度；Perpendicularity/垂直度；Position/位置度；Concentricity/同心度 | Yes | 二维形位公差评定项目：平行度、垂直度（线对线）、位置度（点/圆对双线基准系）或同心度（圆对圆）。 |
| `ZoneSize` | Zone Size | `double` | 2 | >= 1E-09 | Yes | 允许的公差带尺寸（px，严格要求 > 0）：平行度/垂直度下为全带宽上限，位置度/同心度下为直径公差带（允许半宽 ZoneSize/2）。 |
| `EvaluationMode` | Evaluation Mode | `enum` | CircularZone | CircularZone/圆形公差带 (L2)；RectangularZone/矩形公差带 (L∞)；Projected2D/二维投影公差带 (L1) | Yes | 仅在位置度（Position）模式下生效的偏差合成模式：圆形（欧氏径向偏移）、矩形（双轴最大偏移）或二维投影绝对偏移之和。 |
| `NominalX` | Nominal X | `double` | 0 | - | Yes | 仅在位置度（Position）模式下生效：被测特征中心在 DatumA-DatumB 二维基准坐标系中的理论标称 X 像素坐标（px）。 |
| `NominalY` | Nominal Y | `double` | 0 | - | Yes | 仅在位置度（Position）模式下生效：被测特征中心在 DatumA-DatumB 二维基准坐标系中的理论标称 Y 像素坐标（px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选可视化底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；提供时安全转换为 CV_8UC3 画布并裁剪绘制基准、被测特征及 PASS/FAIL 判定标识。 |
| `FeaturePrimary` | 被测主特征 | `Any` | Yes | 待评定公差的几何特征（平行度/垂直度需输入非退化直线；位置度需输入有限二维点或正半径圆；同心度需输入正半径圆，单位 px）。 |
| `DatumA` | 第一基准 A | `Any` | Yes | 第一基准几何元素（平行度/垂直度/位置度需输入非退化直线；同心度需输入正半径基准圆，单位 px）。 |
| `DatumB` | 第二基准 B | `Any` | No | 位置度（Position）模式下与 DatumA 非平行相交以构建二维正交基准坐标系的第二基准直线（单位 px）。 |
| `DatumC` | 第三基准 C | `Any` | No | 预留的辅助第三基准端口（当前二维 DatumZone2D 模型仅使用 DatumA 与 DatumB）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 提供可选底图时输出的 CV_8UC3 可视化图像，叠加经 [-16384, 16384] 安全裁剪的绿色基准 A、青黄色基准 B、红色被测特征及 PASS/FAIL 偏差读数。 |
| `Tolerance` | 公差带 | `Float` | 当前设定的公差带尺寸配置值 ZoneSize（px，> 0）。 |
| `ZoneDeviation` | 偏离公差带 | `Float` | 实测特征相对于基准的公差偏离量（px）：平行度/垂直度为端点投影带宽，位置度/同心度为中心偏移度量。 |
| `AngularDeviationDeg` | 角度偏差(度) | `Float` | 平行度（相对 0°）或垂直度（相对 90°）的方向角度偏差绝对值（deg）；位置度与同心度下固定为 0。 |
| `LinearBand` | 线性偏差带(像素) | `Float` | 被测特征在公差敏感方向上展开的线性偏差带宽或中心偏移距离（px）。 |
| `MeasurementModel` | 测量模型 | `String` | 当前二维几何公差评定所使用的数学模型标识（固定为 DatumZone2D）。 |
| `Accepted` | 判定通过 | `Boolean` | 几何公差合格判定结果：平行度/垂直度要求偏离量 ≤ ZoneSize，位置度/同心度要求偏移度量 ≤ ZoneSize/2。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EvaluationMode` | metadata; - | visible: -; hidden: ALL(ToleranceType != Position) | enabled: -; disabled: ALL(ToleranceType != Position) | ALL(ToleranceType != Position) | - | - | `GEOMETRIC_TOLERANCE_EVALUATION_MODE_ONLY_IN_POSITION` |
| `NominalX` | metadata; - | visible: -; hidden: ALL(ToleranceType != Position) | enabled: -; disabled: ALL(ToleranceType != Position) | ALL(ToleranceType != Position) | - | - | `GEOMETRIC_TOLERANCE_NOMINAL_ONLY_IN_POSITION` |
| `NominalY` | metadata; - | visible: -; hidden: ALL(ToleranceType != Position) | enabled: -; disabled: ALL(ToleranceType != Position) | ALL(ToleranceType != Position) | - | - | `GEOMETRIC_TOLERANCE_NOMINAL_ONLY_IN_POSITION` |
| `ToleranceType` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `GEOMETRIC_TOLERANCE_TYPE_REQUIRED` |
| `ZoneSize` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `GEOMETRIC_TOLERANCE_ZONE_SIZE_REQUIRED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization base images. | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR visualization canvas creation. | When optional Image is supplied, output Image is always CV_8UC3; omitted Image produces pure scalar outputs. | Double-precision subpixel coordinate domain for GD&T evaluation; 8-bit BGR canvas for clipped overlay rendering. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC3 | Optional base image supports CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) layouts for GD&T datum/feature overlay visualization without altering double-precision tolerance evaluation. | `Allowed` | `VerifiedSupport` | CV_8UC3 input is cloned directly as the 8-bit BGR overlay canvas. | When optional Image is supplied, output Image is always CV_8UC3; scalar GD&T metrics remain IEEE-754 double. | Geometric tolerance evaluation runs purely in double-precision coordinate space; optional visualization maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Optional base image supports CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) layouts for GD&T datum/feature overlay visualization without altering double-precision tolerance evaluation. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR canvas creation. | When optional Image is supplied, output Image is always CV_8UC3; scalar GD&T metrics remain IEEE-754 double. | Geometric tolerance evaluation runs purely in double-precision coordinate space; optional visualization maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Optional base image supports CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) layouts for GD&T datum/feature overlay visualization without altering double-precision tolerance evaluation. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR canvas creation. | When optional Image is supplied, output Image is always CV_8UC3; scalar GD&T metrics remain IEEE-754 double. | Geometric tolerance evaluation runs purely in double-precision coordinate space; optional visualization maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for GeometricTolerance. | `Rejected` | `VerifiedRejection` | None | No output; rejected before tolerance evaluation and overlay rendering. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; GeometricTolerance optional base image requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before tolerance evaluation and overlay rendering. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`A2857D9102993932E8602D411500939DB0F2B6E1BD75669B248B66F36C50EFCF`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricToleranceCore`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricToleranceImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（双精度局部中心化几何公差评定与局部有限差分不确定度传播）；提供可选底图时可视化画布转换与叠加为 O(W*H) |
| 典型耗时 (Typical Latency) | 纯公差计算 < 0.05 ms；含图像叠加绘制约 1~3 ms |
| 内存特征 (Memory Profile) | 无输入图像时 O(1)，含可视化图像输出时 O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：机加工件或冲压件正交平面视图中边缘平行度、直角边垂直度、孔位相对双基准边位置度及内外圆同心度的在线合格判定。
- 适合 (Suitable)：大视场拼接/世界大坐标偏移（1e8+）或上游几何提取算子附带 UncertaintyPx 时的无损亚像素公差裕量与置信度门禁。
- 不适合 (Not Suitable)：需要三维空间平面度、圆柱度、跳动公差或最大/最小实体要求（MMC/LMC）补偿的完整三维 ASME/ISO GD&T 计量。
- 不适合 (Not Suitable)：存在显著相机透视倾斜且未经平面单应性校正的图像直接替代物理毫米级形位公差评定。

## 已知限制 / Known Limitations
1. 采用二维图像像素域公差模型（DatumZone2D），ZoneSize（严格要求 > 0）、NominalX、NominalY 均以像素（px）为单位，需预先按标定当量换算。
2. 平行度与垂直度通过被测线段端点 Start/End 投影差度量线性偏差带，位置度要求 DatumA 与 DatumB 非平行且非近似共线（|u_A × u_B| > 1e-3）；DatumC 当前为预留端口。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
