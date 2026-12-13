# 矩形检测 / RectangleDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RectangleDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.RectangleDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于根据轮廓检测矩形/四边形目标。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `直角约束轮廓矩形检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：在 Canny 与闭运算闭合边缘上提取外轮廓，筛选面积与凸四顶点逼近轮廓，执行 CornerSubPix 亚像素角点细化并校验四个内角相对 90° 的偏差不超过 AngleTolerance，最后拟合最小外接旋转矩形并规范化长短边与 [-90°, 90°) 主方向角。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp.Canny + FindContours + ApproxPolyDP + CornerSubPix + 内角直角容差校验 + MinAreaRect`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.GaussianBlur`
- `Cv2.Canny`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.FindContours`
- `Cv2.ContourArea`
- `Cv2.ArcLength`
- `Cv2.ApproxPolyDP`
- `Cv2.IsContourConvex`
- `Cv2.MinAreaRect`
- `Cv2.Polylines`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MinArea` | 最小面积 | `int` | 100 | [0, 100000000] | Yes | 候选轮廓参与矩形筛选所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。 |
| `MaxArea` | 最大面积 | `int` | 10000000 | [0, 100000000] | Yes | 候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。 |
| `AngleTolerance` | 角度容差 | `double` | 15 | [0, 90] | Yes | 四边形每个内角相对于标准直角 90° 允许的最大角度偏差容差（0.0~90.0°）。 |
| `ApproxEpsilon` | 近似精度 | `double` | 0.02 | [0.0001, 1000] | Yes | 轮廓多边形逼近容差：<= 1.0 时为轮廓周长的比例系数，> 1.0 时为绝对像素距离（px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测矩形目标的输入图像，支持灰度图或彩色图。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了所有检出矩形绿色边框与红色中心圆点的可视化图像。 |
| `Rectangles` | 矩形列表 | `Any` | 按面积降序排列的矩形字典列表，每项包含 CenterX/Y、Width/Height、Angle、NormalizedAngle、LongSide、ShortSide、Area 与 Points。 |
| `Count` | 矩形数量 | `Integer` | 通过面积、凸四顶点与直角容差校验的有效矩形总数量。 |
| `Center` | 中心坐标 | `Point` | 面积最大主矩形的中心像素坐标 Position(X, Y)；未检出时为 (0, 0)。 |
| `Angle` | 角度 | `Float` | 面积最大主矩形由 OpenCvSharp MinAreaRect 输出的原始旋转角（单位：°）；未检出时为 0。 |
| `Width` | 宽度 | `Float` | 面积最大主矩形由 MinAreaRect 输出的原始宽度（单位：px）；未检出时为 0。 |
| `Height` | 高度 | `Float` | 面积最大主矩形由 MinAreaRect 输出的原始高度（单位：px）；未检出时为 0。 |
| `NormalizedAngle` | 规范化角度 | `Float` | 面积最大主矩形沿长边方向折算至 [-90°, 90°) 区间的规范化旋转角度（单位：°）。 |
| `LongSide` | 长边长度 | `Float` | 面积最大主矩形的长边像素长度（单位：px）；未检出时为 0。 |
| `ShortSide` | 短边长度 | `Float` | 面积最大主矩形的短边像素长度（单位：px）；未检出时为 0。 |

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
- 组合指纹 (Generation Fingerprint)：`FCD5A8E08D6C46BA7EC98FA7E7B87681C1E833CDDA883557545812AAC9F34C12`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + C*P + R)，其中 W*H 为图像像素数，C*P 为轮廓点数，R 为检出矩形角点细化开销 |
| 典型耗时 (Typical Latency) | 通常 1~8 ms（取决于图像尺寸与外轮廓数量） |
| 内存特征 (Memory Profile) | O(W*H + C)（边缘中间图与外轮廓集合） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：盒体、芯片封装、极片、PCB 板框等近似直角矩形工件的位置、长短边与旋转角检测。
- 适合 (Suitable)：同视野多个矩形目标同时检出并按面积降序获取结构化 Rectangles 列表。
- 不适合 (Not Suitable)：严重透视倾斜导致四角偏离 90° 超过 AngleTolerance 的梯形目标（应改用四边形查找算子）。
- 不适合 (Not Suitable)：倒圆角较大或边缘局部缺损导致外轮廓不闭合、多边形顶点数不等于 4 的工件。

## 已知限制 / Known Limitations
1. 仅检索外部轮廓（RetrievalModes.External），嵌套内框不参与检测；内部 Canny 阈值固定为 60/180。
2. 标量端口 Center、Angle、Width、Height、NormalizedAngle、LongSide、ShortSide 仅对应面积最大的首个矩形。
3. 原始 Angle/Width/Height 直接遵循 OpenCvSharp MinAreaRect 约定，跨象限旋转建议优先使用 NormalizedAngle 与 LongSide/ShortSide。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
