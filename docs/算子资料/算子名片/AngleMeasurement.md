# 角度测量 / AngleMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `AngleMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.AngleMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.0.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | No |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于通过三点或两线计算角度，兼容亚像素级输入。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维三点/双线矢量夹角测量与不确定度传播` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：优先解析 Line1/Line2 双直线模式（求无限延长线交点为顶点并计算方向夹角），否则解析三点输入或回退坐标参数；执行零长度退化臂校验后计算夹角，并基于端点定位标准差进行一阶角度不确定度传播与可视化叠加。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Point1`、`Point2`、`Point3`、`Line1`、`Line2`。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MeasurementGeometryHelper.AngleBetweenLineDirections / ThreePointAngleRadians / PropagateThreePointAngleUncertaintyDegrees（夹角与不确定度传播）, Cv2.Line/Circle/PutText`
- `OperatorBase.Get*Param(...)`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `MeasurementGeometryHelper.AngleBetweenLineDirections`
- `MeasurementGeometryHelper.ThreePointAngleRadians`
- `MeasurementGeometryHelper.PropagateThreePointAngleUncertaintyDegrees`
- `MeasurementGeometryHelper.IsFinite`
- `MeasurementGeometryHelper.TryGetInfiniteLineIntersection`
- `MeasurementGeometryHelper.TryParsePoint`
- `MeasurementGeometryHelper.EstimateAnglePointSigma`
- `MeasurementGeometryHelper.TryParseLine`
- `MeasurementGeometryHelper.EstimateLineSigma`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Point1X` | Point1 X | `int` | 0 | - | Yes | 未连接 Point1 输入端口时使用的第一臂端点 X 像素坐标（px）。 |
| `Point1Y` | Point1 Y | `int` | 0 | - | Yes | 未连接 Point1 输入端口时使用的第一臂端点 Y 像素坐标（px）。 |
| `Point2X` | Point2 X | `int` | 100 | - | Yes | 未连接 Point2 输入端口时使用的夹角顶点 X 像素坐标（px）。 |
| `Point2Y` | Point2 Y | `int` | 100 | - | Yes | 未连接 Point2 输入端口时使用的夹角顶点 Y 像素坐标（px）。 |
| `Point3X` | Point3 X | `int` | 200 | - | Yes | 未连接 Point3 输入端口时使用的第二臂端点 X 像素坐标（px）。 |
| `Point3Y` | Point3 Y | `int` | 0 | - | Yes | 未连接 Point3 输入端口时使用的第二臂端点 Y 像素坐标（px）。 |
| `Unit` | Angle Unit | `enum` | Degree | Degree/角度 (°)；Radian/弧度 (rad) | Yes | 输出角度的计量单位，支持角度制（°，0~180）或弧度制（rad，0~π）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 用于绘制测量角度几何叠加层的输入图像。 |
| `Point1` | 点 1 | `Point` | No | 三点测角模式的第一臂端点（像素坐标 px），未连接时回退使用 Point1X/Point1Y 参数。 |
| `Point2` | 点 2 | `Point` | No | 三点测角模式的夹角顶点（像素坐标 px），未连接时回退使用 Point2X/Point2Y 参数。 |
| `Point3` | 点 3 | `Point` | No | 三点测角模式的第二臂端点（像素坐标 px），未连接时回退使用 Point3X/Point3Y 参数。 |
| `Line1` | 直线 1 | `LineData` | No | 两线测角模式的第一条输入直线（像素域 LineData），与 Line2 同时提供时优先启用两线测角。 |
| `Line2` | 直线 2 | `LineData` | No | 两线测角模式的第二条输入直线（像素域 LineData），与 Line1 同时提供时优先启用两线测角。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了测角顶点、边线及角度读数的可视化图像。 |
| `Angle` | 角度 | `Float` | 测得的夹角数值，单位由 Unit 参数决定（角度 ° 或弧度 rad）。 |
| `Vertex` | 顶点 | `Point` | 夹角顶点的亚像素图像坐标（px）；两线平行无交点时取两线段中点的均值位置。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`3AC5D143418F159E31E97AD8DB6568E1A2B2C28D9149FD238A1DF81D0932990B`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InputMode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyDeg` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（几何解析与误差传播）+ O(W*H)（结果图像克隆与绘制） |
| 典型耗时 (Typical Latency) | 纯几何计算 < 0.1 ms，含 2MP 图像克隆与叠加约 1~3 ms |
| 内存特征 (Memory Profile) | O(W*H)（克隆输出可视化图像） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：上游卡尺或直线拟合输出的两条边缘直线夹角测量（如倒角、折弯角、V 型槽角度）。
- 适合 (Suitable)：基于三个亚像素特征点或标定点的局部几何夹角计算与不确定度评估。
- 不适合 (Not Suitable)：未经过边缘或特征提取的原始图像直接测角（本算子不直接从图像搜索边缘）。
- 不适合 (Not Suitable)：存在显著透视畸变且未做相机标定与平面校正的三维空间真实角度测量。

## 已知限制 / Known Limitations
1. 两线模式计算无向直线方向夹角（0°~90°），三点模式计算有向顶点内角（0°~180°），需按几何语义选择输入模式。
2. 任一测角臂长度小于 1e-9 px 时将判定为退化几何并返回失败；未提供上游定位方差时回退采用 0.5 px 默认点位标准差估计不确定度。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
