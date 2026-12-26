# 圆弧卡尺 / ArcCaliper

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ArcCaliperOperator` |
| 枚举值 (Enum) | `OperatorType.ArcCaliper` |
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
该算子用于沿圆弧路径检测边缘，支持亚像素精度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `径向条带剖面圆弧边缘亚像素扫描` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按可配置角度步长沿圆弧路径生成径向法线扫描线（360° 闭合整圆自动消除 0°/360° 接缝重复点），校验径向搜索半长与切向平均厚度四角包络完整落在有效双线性插值域内后，对 8U 原生灰度或 16U/32F 仿射映射至 [0, 255] 的 CV_32FC1 工作图提取径向灰度剖面，执行高斯导数极性边缘检测与多策略（最强/最内/最外/最贴近标称半径）择优插值，输出图像亚像素坐标与实测亚像素半径。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`CenterX`、`CenterY`、`Radius`、`StartAngle`、`EndAngle`、`Transition`。
- 参数解析覆盖 11 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ArcCaliperCore -> IndustrialCaliperKernel.SampleBandProfile -> CaliperMeasurementEngine.EstimateStepEdgeThreshold / DetectEdgesGaussianDerivative -> TrySelectEdge -> InterpolatePosition, OperatorImageDepthHelper`
- `Cv2.MinMaxLoc`
- `Cv2.Ellipse`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.Line`
- `IndustrialCaliperKernel.SampleBandProfile`
- `CaliperMeasurementEngine.EstimateStepEdgeThreshold`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `IndustrialCaliperKernel.InterpolatePosition`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CenterX` | 圆弧中心 X(px) | `int` | 0 | - | Yes | 未连接 CenterX 端口且 Radius 参数大于 0 时使用的圆弧圆心 X 像素坐标（px）。 |
| `CenterY` | 圆弧中心 Y(px) | `int` | 0 | - | Yes | 未连接 CenterY 端口且 Radius 参数大于 0 时使用的圆弧圆心 Y 像素坐标（px）。 |
| `Radius` | 标称半径(px) | `int` | 0 | >= 0 | Yes | 未连接 Radius 端口时使用的圆弧标称半径（px）；设为 0 表示自动回退取图像中心及短边 1/4 半径，大于 0 时启用参数 CenterX/CenterY/Radius。 |
| `StartAngle` | 起始角度(度) | `double` | 0 | - | Yes | 未连接 StartAngle 端口时的圆弧扫描起始角度（deg，默认 0°）。 |
| `EndAngle` | 终止角度(度) | `double` | 360 | - | Yes | 未连接 EndAngle 端口时的圆弧扫描终止角度（deg，默认 360°）。 |
| `Transition` | 极性过渡 | `enum` | all | all/双向(任意极性)；positive/暗到亮(Positive)；negative/亮到暗(Negative) | Yes | 未连接 Transition 端口时沿径向由圆心向外的边缘灰度过渡极性。 |
| `AngleStep` | 角度步长(度) | `double` | 1 | [0.1, 90] | Yes | 沿圆弧路径生成径向卡尺扫描线的角度步长（deg，范围 0.1~90.0，默认 1.0°）。 |
| `SearchHalfLength` | 径向搜索半长(px) | `double` | 6 | [2, 200] | Yes | 以标称圆弧半径为中心沿径向内外延伸的法线搜索半长（px，范围 2.0~200.0，默认 6.0 px）。 |
| `AveragingThickness` | 切向平均厚度(px) | `double` | 5 | [1, 50] | Yes | 垂直于径向扫描线的切向投影条带平均厚度（px，范围 1.0~50.0，默认 5.0 px）。 |
| `MinEdgeContrast` | 最小边缘对比度 | `double` | 6 | [1, 255] | Yes | 0~255 灰度量纲下的边缘梯度对比度下限阈值（范围 1.0~255.0，默认 6.0）。 |
| `SelectionMode` | 边缘选择策略 | `enum` | Strongest | Strongest/最强对比度；Innermost/最靠圆心(内侧)；Outermost/最远圆心(外侧)；ClosestToNominal/最贴近标称半径 | Yes | 单条径向扫描线上检出多个候选边缘时的选取策略：最强对比度、最靠圆心(内侧)、最远圆心(外侧)或最贴近标称半径。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待沿圆弧路径扫描边缘的输入图像（支持 CV_8U、CV_16U、CV_32F 的 1/3/4 通道图像）。 |
| `CenterX` | 圆弧中心 X | `Integer` | No | 圆弧扫描路径的圆心 X 像素坐标（px），未连接时优先使用节点参数 CenterX（当参数 Radius > 0 时），否则回退取图像宽度中心。 |
| `CenterY` | 圆弧中心 Y | `Integer` | No | 圆弧扫描路径的圆心 Y 像素坐标（px），未连接时优先使用节点参数 CenterY（当参数 Radius > 0 时），否则回退取图像高度中心。 |
| `Radius` | 圆弧半径 | `Integer` | No | 圆弧扫描路径的标称半径（px，须大于 0），未连接时优先使用节点参数 Radius（>0 时生效，0 表示回退取图像短边的 1/4）。 |
| `StartAngle` | 起始角度 | `Float` | No | 圆弧扫描起始角度（deg，默认 0°），未连接时回退使用节点参数 StartAngle 并自动归一化至 [0°, 360°)。 |
| `EndAngle` | 终止角度 | `Float` | No | 圆弧扫描终止角度（deg，默认 360°），未连接时回退使用节点参数 EndAngle 并与起始角度构成正方向圆弧扫描跨度。 |
| `Transition` | 极性过渡 | `String` | No | 沿径向由圆心向外的边缘灰度过渡类型：positive/darktolight（暗到亮）、negative/lighttodark（亮到暗）或 all/both（双向，默认），未连接时回退使用节点参数 Transition。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Points` | 边缘点列表 | `Any` | 检出的圆弧亚像素边缘点列表（List<ArcCaliperPoint>，每项含像素坐标 X/Y(px)、角度 Angle(deg)、实测亚像素半径 Radius(px) 与梯度对比度 Contrast）。 |
| `Image` | 结果图像 | `Image` | 叠加绘制了圆弧路径、圆心标记与检出边缘点的 CV_8UC3 可视化图像。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CenterX` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | CenterX | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |
| `CenterY` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | CenterY | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |
| `EndAngle` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | EndAngle | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |
| `Radius` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Radius | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |
| `StartAngle` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | StartAngle | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |
| `Transition` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Transition | `ARC_CALIPER_GEOMETRY_FALLBACK_PARAM` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA images. | Explicit color-to-gray conversion (BGR/BGRA -> Gray); CV_8U remains native CV_8UC1 while CV_16U and CV_32F convert via per-image affine range scaling to [0, 255] CV_32FC1. | Visualization Image output is always CV_8UC3. | 0..255 edge contrast working domain across CV_8UC1 and CV_32FC1. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | 8U C1 samples native CV_8UC1 directly; C3/C4 convert to grayscale; 16U/32F scale affinely to [0, 255] CV_32FC1 working domain. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; 16U/32F gray -> per-image affine range scaling to [0, 255] CV_32FC1 (constant image maps to 0f). | Visualization Image output is always CV_8UC3; Points coordinates and Radius are subpixel geometry. | 0..255 edge contrast working domain across CV_8UC1 and CV_32FC1. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | 8U C1 samples native CV_8UC1 directly; C3/C4 convert to grayscale; 16U/32F scale affinely to [0, 255] CV_32FC1 working domain. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; 16U/32F gray -> per-image affine range scaling to [0, 255] CV_32FC1 (constant image maps to 0f). | Visualization Image output is always CV_8UC3; Points coordinates and Radius are subpixel geometry. | 0..255 edge contrast working domain across CV_8UC1 and CV_32FC1. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | 8U C1 samples native CV_8UC1 directly; C3/C4 convert to grayscale; 16U/32F scale affinely to [0, 255] CV_32FC1 working domain. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; 16U/32F gray -> per-image affine range scaling to [0, 255] CV_32FC1 (constant image maps to 0f). | Visualization Image output is always CV_8UC3; Points coordinates and Radius are subpixel geometry. | 0..255 edge contrast working domain across CV_8UC1 and CV_32FC1. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for arc caliper radial profile sampling. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`55C9F834E103B2FC9E075499BED61EA093569794F15E94398F5A6620558B4BA4`
- `type:ClearVision.Product.Infrastructure.Operators.ArcCaliperCore`
- `type:ClearVision.Product.Infrastructure.Operators.ArcCaliperImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AverageContrast` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Count` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(A*S)（A 为圆弧角度采样步数，S 为单条径向剖面采样规模） |
| 典型耗时 (Typical Latency) | 31 个合成 Golden 基准用例实测平均 4.169 ms，最大 5.747 ms |
| 内存特征 (Memory Profile) | O(W*H + S + P)（灰度/可视化图像缓冲、单剖面数组 S 及检出边缘点集 P） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：圆心、半径及角度搜索跨度已由上游定位约束的圆弧或环形零件内外边缘点集亚像素采集。
- 不适合 (Not Suitable)：无先验圆心与半径估计的未知圆全局搜索（应改用圆测量算子）。
- 不适合 (Not Suitable)：低纹理弱对比度圆弧且下游要求对无边缘响应返回显式低置信度失败的场景。

## 已知限制 / Known Limitations
1. 径向搜索半长叠加切向平均厚度包络越出图像有效像素中心 [0, W-1]×[0, H-1] 的方位角会被跳过；若整段圆弧均无可采样条带则返回显式越界失败。
2. 16U 与 32F 输入按单帧有效值区间仿射映射至 [0, 255] 浮点工作域以对齐 MinEdgeContrast 量纲，平坦常值图像直接映射为 0。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
