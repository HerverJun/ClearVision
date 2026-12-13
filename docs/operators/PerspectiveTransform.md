# 透视变换 / PerspectiveTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PerspectiveTransformOperator` |
| 枚举值 (Enum) | `OperatorType.PerspectiveTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于通过四对非退化源控制点与目标点求解单应性矩阵执行四边形透视校正。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `四点单应性平面透视投影校正` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按优先级解析源与目标四点坐标（输入端口 PointList > JSON 字符串参数 > 传统 16 个独立坐标参数），校验四点无重复且非共线退化后求解 3×3 透视变换矩阵（验证有限性与行列式非奇异），最后调用 Cv2.WarpPerspective 以双线性插值和黑色常量边界重采样至指定输出尺寸。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`SrcPoints`、`DstPoints`。
- 参数解析覆盖 20 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.GetPerspectiveTransform / Cv2.Determinant / Cv2.WarpPerspective`
- `OperatorBase.Get*Param(...)`
- `Cv2.GetPerspectiveTransform`
- `Cv2.Determinant`
- `Cv2.WarpPerspective`
- `JsonDocument.Parse`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `SrcPointsJson` | 源点集合(JSON) | `string` | "" | - | Yes | 源图像 4 个四边形控制点的 JSON 数组（如 [[x1,y1],[x2,y2],[x3,y3],[x4,y4]]，单位 px）；非空时须与目标点 JSON 成对提供。 |
| `DstPointsJson` | 目标点集合(JSON) | `string` | "" | - | Yes | 目标画布 4 个对应顶点的 JSON 数组（单位 px）；非空时优先于下方独立点坐标参数（但低于动态输入端口）。 |
| `SrcX1` | 源点1 X | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）水平 X 坐标（单位 px）。 |
| `SrcY1` | 源点1 Y | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）垂直 Y 坐标（单位 px）。 |
| `SrcX2` | 源点2 X | `double` | 100 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）水平 X 坐标（单位 px）。 |
| `SrcY2` | 源点2 Y | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）垂直 Y 坐标（单位 px）。 |
| `SrcX3` | 源点3 X | `double` | 100 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）水平 X 坐标（单位 px）。 |
| `SrcY3` | 源点3 Y | `double` | 100 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）垂直 Y 坐标（单位 px）。 |
| `SrcX4` | 源点4 X | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）水平 X 坐标（单位 px）。 |
| `SrcY4` | 源点4 Y | `double` | 100 | - | Yes | 未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）垂直 Y 坐标（单位 px）。 |
| `DstX1` | 目标点1 X | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）水平 X 坐标（单位 px）。 |
| `DstY1` | 目标点1 Y | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）垂直 Y 坐标（单位 px）。 |
| `DstX2` | 目标点2 X | `double` | 640 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）水平 X 坐标（单位 px）。 |
| `DstY2` | 目标点2 Y | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）垂直 Y 坐标（单位 px）。 |
| `DstX3` | 目标点3 X | `double` | 640 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）水平 X 坐标（单位 px）。 |
| `DstY3` | 目标点3 Y | `double` | 480 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）垂直 Y 坐标（单位 px）。 |
| `DstX4` | 目标点4 X | `double` | 0 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）水平 X 坐标（单位 px）。 |
| `DstY4` | 目标点4 Y | `double` | 480 | - | Yes | 未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）垂直 Y 坐标（单位 px）。 |
| `OutputWidth` | 输出宽度 | `int` | 640 | [1, 8192] | Yes | 透视校正后输出目标画布的像素宽度（单位 px，范围 1~8192）。 |
| `OutputHeight` | 输出高度 | `int` | 480 | [1, 8192] | Yes | 透视校正后输出目标画布的像素高度（单位 px，范围 1~8192）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待执行四边形透视投影校正的源图像，支持单通道灰度或多通道彩色图像。 |
| `SrcPoints` | 源点集合 | `PointList` | No | 可选的动态源四边形顶点集合（支持 Position/Point/Point2f 列表或 JSON，至少 4 点），提供时须同步提供目标点集合且优先级最高。 |
| `DstPoints` | 目标点集合 | `PointList` | No | 可选的动态目标四边形顶点集合（与源点集合按顶点顺序一一对应，至少 4 点），提供时优先级高于静态参数。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 图像 | `Image` | 经 3×3 透视矩阵投影校正后的正视图输出图像，分辨率为 OutputWidth×OutputHeight，保持输入通道数与位深。 |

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
- 组合指纹 (Generation Fingerprint)：`5C101F783BCB1232FA0A56CBC969BEAD4BECD908BD1563AC72330648B1590CEE`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `PointCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `PointSetMode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×C) |
| 典型耗时 (Typical Latency) | 3×3 矩阵求解开销极小，主要耗时为输出画布双线性透视重采样，百万像素级输出通常在 1~4 毫秒内 |
| 内存特征 (Memory Profile) | O(W_out×H_out×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机倾斜拍摄导致的铭牌、屏幕、文档、托盘或方形工件的梯形透视畸变正视图展平校正
- 适合 (Suitable)：基于四个定位靶标角点将斜视视野映射至标准矩形像素测量坐标系
- 不适合 (Not Suitable)：鱼眼或广角镜头的非线性桶形/枕形径向畸变校正（直线已弯曲，单应性透视矩阵无法将曲线拉直）
- 不适合 (Not Suitable)：被测表面为圆柱面、球面或高低起伏三维非平面物体的几何展开

## 已知限制 / Known Limitations
1. SrcPoints 与 DstPoints（或对应的 JSON 参数）必须成对同时提供；若点集超过 4 个点，仅截取前 4 个点且顺序必须严格一一对应
2. 重采样固定使用双线性插值（InterpolationFlags.Linear）与纯黑常量边界（Scalar.Black），输出宽高上限为 8192×8192
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
