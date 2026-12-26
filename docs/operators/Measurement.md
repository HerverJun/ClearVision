# 测量 / MeasureDistance

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MeasureDistanceOperator` |
| 枚举值 (Enum) | `OperatorType.Measurement` |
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
该算子用于统一基础二维几何测量入口，支持点点距离、点线距离、线线距离/夹角和三点角度；默认保持旧版点点测量行为。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `统一二维基础几何距离与角度测量门面算子` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按 MeasureType 参数严格物理隔离并分派六类二维几何测量（PointToPoint、Horizontal、Vertical、PointToLine、LineToLine、ThreePointAngle），采用 CultureInfo.InvariantCulture + NumberStyles.Float（拒绝千分位、布尔值与非有限值）解析多格式点/线输入且显式连入端口优先、非法端口严格失败关闭；通过最近端点/质心/顶点局部平移参考系消除 1e8+ 大坐标灾难性抵消，以尺度感知 IEEE-754 阈值 max(1e-11, 64 * 2^-52 * scale) 拦截退化几何与判定共线相交并传播平移不变一阶不确定度；提供可选图像时经 28 变体权威图像契约门禁校验后安全转换至 CV_8UC3 画布，并以 [-16384, 16384] Liang-Barsky 裁剪杜绝 OpenCV XY_SHIFT=16 定点溢出。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`PointA`、`PointB`、`PointC`、`Line1`、`Line2`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MeasureDistanceCore（TryMeasure / TryResolveParameters / TryCompute*Geometry / TryClipSegmentLiangBarsky / BuildOverlayPlan）, ImageInputRuntimeContractEvaluator.TryValidate, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `Cv2.Line`
- `Cv2.Polylines`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `X1` | 起点X | `int` | 0 | - | Yes | 点距离模式下未连接 PointA/PointB 端口时的起点 X 像素坐标（px）。 |
| `Y1` | 起点Y | `int` | 0 | - | Yes | 点距离模式下未连接 PointA/PointB 端口时的起点 Y 像素坐标（px）。 |
| `X2` | 终点X | `int` | 100 | - | Yes | 点距离模式下未连接 PointA/PointB 端口时的终点 X 像素坐标（px）。 |
| `Y2` | 终点Y | `int` | 100 | - | Yes | 点距离模式下未连接 PointA/PointB 端口时的终点 Y 像素坐标（px）。 |
| `MeasureType` | 测量类型 | `enum` | PointToPoint | PointToPoint/点到点；Horizontal/水平距离；Vertical/垂直距离；PointToLine/点到线；LineToLine/线到线；ThreePointAngle/三点角度 | Yes | 默认 PointToPoint 保持旧流程。 |
| `DistanceModel` | 线距离模型 | `enum` | Segment | Segment/线段；InfiniteLine/无限直线 | Yes | 点到线与线到线模式下的直线边界模型：Segment 按有限线段端点区间计算，InfiniteLine 按无限延伸直线计算。 |
| `ParallelThreshold` | 平行阈值(度) | `double` | 2 | [0, 45] | Yes | 线到线（LineToLine）模式下判定两条直线平行的最大方向夹角容差阈值（°，范围 0°~45°）。 |
| `AngleUnit` | 角度单位 | `enum` | Degree | Degree/度；Radian/弧度 | Yes | 三点角度（ThreePointAngle）模式下输出角度的计量单位（角度制 ° 或弧度制 rad）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选可视化底图（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道图像）；点距离模式下若未连接 PointA/PointB 端口，则须提供图像以配合 X1/Y1/X2/Y2 参数执行测量。 |
| `PointA` | 点A/待测点 | `Point` | No | 点距离模式的起点、点到线模式的待测点，或三点角度模式的第一臂端点（像素坐标 px）。 |
| `PointB` | 点B/角度顶点 | `Point` | No | 点距离模式的终点，或三点角度模式的夹角顶点（像素坐标 px）。 |
| `PointC` | 点C | `Point` | No | 三点角度（ThreePointAngle）模式的第二臂端点（像素坐标 px）。 |
| `Line1` | 线1 | `LineData` | No | 点到线（PointToLine）模式的目标直线，或线到线（LineToLine）模式的第一条直线（LineData，单位 px）。 |
| `Line2` | 线2 | `LineData` | No | 线到线（LineToLine）模式的第二条直线（LineData，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了测量连线、垂足连线或夹角边线标注的 CV_8UC3 可视化图像（仅在输入有效图像时输出）。 |
| `Distance` | 测量距离 | `Float` | 点点距离、水平/垂直距离、点线距离或线线距离模式计算出的像素距离（px）。 |
| `DeltaX` | 水平分量 | `Float` | 目标点（或点到线投影垂足）相对于起点的水平 X 轴有符号像素位移分量（px）。 |
| `DeltaY` | 垂直分量 | `Float` | 目标点（或点到线投影垂足）相对于起点的垂直 Y 轴有符号像素位移分量（px）。 |
| `Angle` | 夹角 | `Float` | 线到线模式下的无向直线方向夹角（deg，0°~90°）或三点角度模式下的顶点内角（度或弧度）。 |
| `Value` | 主测量值 | `Float` | 当前测量模式的主标量结果（距离模式下等于 Distance，三点角度模式下等于 Angle）。 |
| `Unit` | 单位 | `String` | 主测量值 Value 的计量单位字符串（Pixel、Degree 或 Radian）。 |
| `MeasurementType` | 实际测量类型 | `String` | 本次实际执行的测量子模式标识（PointToPoint、Horizontal、Vertical、PointToLine、LineToLine 或 ThreePointAngle）。 |
| `StatusCode` | 状态码 | `String` | 测量执行状态码（正常完成时输出 OK）。 |
| `StatusMessage` | 状态信息 | `String` | 测量执行状态的可读描述文本。 |
| `FootPoint` | 垂足 | `Point` | 点到线（PointToLine）模式下待测点在目标线段或无限直线上的投影垂足像素坐标（Position，px）。 |
| `Intersection` | 交点 | `Point` | 线到线（LineToLine）模式下的两线交点像素坐标（Position，px）；无有效交点时为 (NaN, NaN)。 |
| `HasIntersection` | 是否相交 | `Boolean` | 线到线（LineToLine）模式下在所选距离模型中是否存在有效交点。 |
| `IsParallel` | 是否平行 | `Boolean` | 线到线（LineToLine）模式下两直线方向夹角是否小于或等于 ParallelThreshold。 |
| `Confidence` | 测量置信度 | `Float` | 基于几何传播不确定度映射的测量置信度评分（范围 0~1）。 |
| `UncertaintyPx` | 输入几何像素不确定度 | `Float` | 距离模式下的像素距离合成标准差，或三点角度模式下的输入三点平均定位标准差（px）。 |
| `UncertaintyDeg` | 角度不确定度（度） | `Float` | 三点角度（ThreePointAngle）模式下传播得到的夹角标准差不确定度（deg）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AngleUnit` | required; - | visible: -; hidden: ALL(MeasureType != ThreePointAngle) | enabled: -; disabled: ALL(MeasureType != ThreePointAngle) | ALL(MeasureType != ThreePointAngle) | - | - | `MEASUREMENT_ANGLE_UNIT_ONLY_FOR_ANGLE` |
| `DistanceModel` | required; - | visible: -; hidden: ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == ThreePointAngle) | enabled: -; disabled: ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == ThreePointAngle) | ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == ThreePointAngle) | - | - | `MEASUREMENT_DISTANCE_MODEL_ONLY_FOR_LINE_DISTANCE` |
| `MeasureType` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MEASUREMENT_TYPE` |
| `ParallelThreshold` | required; - | visible: -; hidden: ALL(MeasureType != LineToLine) | enabled: -; disabled: ALL(MeasureType != LineToLine) | ALL(MeasureType != LineToLine) | - | - | `MEASUREMENT_PARALLEL_THRESHOLD_ONLY_FOR_LINE_TO_LINE` |
| `X1` | optional; - | visible: -; hidden: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | enabled: -; disabled: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | - | PointA | `MEASUREMENT_COORDINATES_ONLY_FOR_POINT_DISTANCE` |
| `X2` | optional; - | visible: -; hidden: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | enabled: -; disabled: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | - | PointB | `MEASUREMENT_COORDINATES_ONLY_FOR_POINT_DISTANCE` |
| `Y1` | optional; - | visible: -; hidden: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | enabled: -; disabled: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | - | PointA | `MEASUREMENT_COORDINATES_ONLY_FOR_POINT_DISTANCE` |
| `Y2` | optional; - | visible: -; hidden: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | enabled: -; disabled: ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | ANY(MeasureType == PointToLine \|\| MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | - | PointB | `MEASUREMENT_COORDINATES_ONLY_FOR_POINT_DISTANCE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | CV_8U C1/C4 convert to CV_8UC3 via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine intensity range scaling to [0, 255] CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3. | IEEE-754 double-precision coordinate domain for geometric measurements; 8-bit BGR canvas for clipped overlay rendering. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Signed integer and 64-bit floating-point bit depths are outside the verified optional visualization canvas contract for MeasureDistance. | `Rejected` | `VerifiedRejection` | None | No output; rejected before visualization canvas conversion. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are outside the verified optional visualization canvas contract for MeasureDistance. | `Rejected` | `VerifiedRejection` | None | No output; rejected before visualization canvas conversion. | Not applicable. | `RejectNonFinite` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2 | Unsupported 2-channel image layout; MeasureDistance optional visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before visualization canvas conversion. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC2 | Unsupported 2-channel image layout; MeasureDistance optional visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before visualization canvas conversion. | Not applicable. | `RejectNonFinite` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Verified optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs for geometric measurement overlay rendering. | `Allowed` | `VerifiedSupport` | CV_8UC3 clones directly as the 8-bit BGR visualization canvas. | Optional visualization Image output is always CV_8UC3; scalar distance and angle outputs are computed in IEEE-754 double precision. | Geometric distance and angle calculations operate in IEEE-754 double-precision pixel coordinate space; optional visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC4 | Verified optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs for geometric measurement overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion. | Optional visualization Image output is always CV_8UC3; scalar distance and angle outputs are computed in IEEE-754 double precision. | Geometric distance and angle calculations operate in IEEE-754 double-precision pixel coordinate space; optional visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3 | Verified optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs for geometric measurement overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion. | Optional visualization Image output is always CV_8UC3; scalar distance and angle outputs are computed in IEEE-754 double precision. | Geometric distance and angle calculations operate in IEEE-754 double-precision pixel coordinate space; optional visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Verified optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs for geometric measurement overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion. | Optional visualization Image output is always CV_8UC3; scalar distance and angle outputs are computed in IEEE-754 double precision. | Geometric distance and angle calculations operate in IEEE-754 double-precision pixel coordinate space; optional visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0). | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `Angle` | ANY(MeasureType == LineToLine \|\| MeasureType == ThreePointAngle) | `MEASUREMENT_ANGLE_OUTPUT` |
| `DeltaX` | ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == PointToLine) | `MEASUREMENT_DELTA_OUTPUT` |
| `DeltaY` | ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == PointToLine) | `MEASUREMENT_DELTA_OUTPUT` |
| `Distance` | ANY(MeasureType == PointToPoint \|\| MeasureType == Horizontal \|\| MeasureType == Vertical \|\| MeasureType == PointToLine \|\| MeasureType == LineToLine) | `MEASUREMENT_DISTANCE_OUTPUT` |
| `FootPoint` | ALL(MeasureType == PointToLine) | `MEASUREMENT_FOOT_POINT_OUTPUT` |
| `HasIntersection` | ALL(MeasureType == LineToLine) | `MEASUREMENT_INTERSECTION_OUTPUT` |
| `Intersection` | ALL(MeasureType == LineToLine) | `MEASUREMENT_INTERSECTION_OUTPUT` |
| `IsParallel` | ALL(MeasureType == LineToLine) | `MEASUREMENT_PARALLEL_OUTPUT` |
| `UncertaintyDeg` | ALL(MeasureType == ThreePointAngle) | `MEASUREMENT_ANGLE_UNCERTAINTY_OUTPUT` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`C8304E1E263BA867A15667635032585B23D2B50470AC3ECFC995C17089C5129B`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.MeasureDistanceCore`
- `type:ClearVision.Product.Infrastructure.Operators.MeasureDistanceImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementGeometryHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（双精度解析几何、误差传播与 Liang-Barsky 裁剪），连接可选输入图像时画布转换与叠加绘制为 O(W*H) |
| 典型耗时 (Typical Latency) | 无图纯几何计算 < 0.05 ms；含 2MP 图像可视化转换与标注约 1~3 ms |
| 内存特征 (Memory Profile) | 无图模式 O(1)，含图可视化输出模式 O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：通过单一统一入口完成点点欧氏/轴向间距、点线垂距、线线距离或三点夹角计算的通用几何测量流程。
- 适合 (Suitable)：兼容使用 X1/Y1/X2/Y2 固定像素坐标参数并在 CV_8U / CV_16U / CV_32F（1/3/4 通道）底图上绘制距离标注的测距流程。
- 不适合 (Not Suitable)：涉及圆基元（点-圆、线-圆、圆-圆边界净间隙与交点）的多态几何测量（应使用几何测量 GeoMeasurement 算子）。
- 不适合 (Not Suitable)：直接从原始图像中搜索灰度边缘进行测宽的场景（应先通过卡尺工具、直线测量或圆测量提取几何特征）。

## 已知限制 / Known Limitations
1. 所有距离与位移分量均固定输出为图像像素单位（Pixel），物理毫米尺寸转换需在下游标定换算环节完成。
2. 当点对点测量距离退化为零、输入线段长度为零或三点测角存在零长度边臂时，算子会严格返回 [DegenerateGeometry] 失败关闭以防无效零值误导下游判定。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
