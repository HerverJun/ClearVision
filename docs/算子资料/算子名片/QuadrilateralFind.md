# 四边形查找 / QuadrilateralFind

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `QuadrilateralFindOperator` |
| 枚举值 (Enum) | `OperatorType.QuadrilateralFind` |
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
该算子用于查找不受直角约束的四边形轮廓。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多边形逼近与亚像素角点四边形检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对灰度图像执行高斯平滑、Canny 边缘提取与 3x3 闭运算后检索外部轮廓，按面积筛选并用道格拉斯-普克（ApproxPolyDP）多边形逼近过滤出 4 顶点轮廓（可选凸性校验），经 CornerSubPix 亚像素角点精修与极角顺时针规范化排序后按面积降序输出。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp 高斯平滑 + Canny 边缘 + MorphologyEx(Close) 闭运算 + FindContours + ApproxPolyDP + CornerSubPix`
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
- `Cv2.Moments`
- `Cv2.Polylines`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MinArea` | 最小面积 | `int` | 100 | [0, 100000000] | Yes | 候选轮廓参与四边形逼近所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。 |
| `MaxArea` | 最大面积 | `int` | 10000000 | [0, 100000000] | Yes | 候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。 |
| `ApproxEpsilon` | 近似精度 | `double` | 0.02 | [0.0001, 1000] | Yes | 多边形逼近精度阈值：<= 1.0 时表示占轮廓周长的比例系数，> 1.0 时表示绝对像素距离（px）。 |
| `ConvexOnly` | 仅保留凸形 | `bool` | false | - | Yes | 是否仅保留几何凸四边形（开启后会自动剔除凹四边形或自交退化轮廓）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测四边形轮廓的输入图像，支持灰度图或彩色图。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在原图副本上以绿色闭合多边形绘制所有检出四边形轮廓的可视化图像。 |
| `Vertices` | 顶点列表 | `PointList` | 面积最大四边形经亚像素细化后的原始 4 顶点坐标列表（List<Position>）；未检出时为空列表。 |
| `OrderedVertices` | 有序顶点列表 | `PointList` | 面积最大四边形以最上方（Y 最小、次选 X 最小）角点起始、按正向环绕排列的 4 顶点列表。 |
| `Count` | 检出数量 | `Integer` | 满足面积、四顶点逼近及可选凸性约束的四边形总数量。 |
| `Area` | 面积 | `Float` | 面积最大主四边形的轮廓包围面积（单位：px²）；未检出时为 0。 |
| `Center` | 质心坐标 | `Point` | 由几何矩计算的面积最大主四边形质心像素坐标 Position(X, Y)；未检出时为 (0, 0)。 |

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
- 组合指纹 (Generation Fingerprint)：`634CE428E41A4F435801A69525B13A260F07D45BC791A52146945535B52607F2`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + C*P + Q*R)，其中 W*H 为图像像素数，C*P 为轮廓点数，Q 为检出四边形数，R 为 CornerSubPix 局部迭代开销 |
| 典型耗时 (Typical Latency) | 通常 1~8 ms（取决于图像分辨率与候选外轮廓数量） |
| 内存特征 (Memory Profile) | O(W*H + C)（边缘中间图与外轮廓缓存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：发生透视梯形畸变的平面卡片、标签、屏幕边框或非直角菱形/梯形工件轮廓定位。
- 适合 (Suitable)：为下游透视变换（WarpPerspective）提供按一致拓扑顺序排列的 4 个亚像素角点。
- 不适合 (Not Suitable)：圆角过大导致四顶点多边形逼近退化为多于 4 个顶点的目标。
- 不适合 (Not Suitable)：边缘严重断裂、被遮挡无法闭合为单一外轮廓的四边形（闭运算核为固定 3x3）。

## 已知限制 / Known Limitations
1. 仅检索最外层轮廓（RetrievalModes.External），嵌套在封闭外框内部的孔洞四边形不会被检出。
2. Vertices、OrderedVertices、Area 与 Center 仅输出面积最大的主四边形结果，其余四边形仅绘制在结果图像并计入 Count。
3. 紧贴图像最外圈 1 像素边界的角点会跳过 CornerSubPix 亚像素细化。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
