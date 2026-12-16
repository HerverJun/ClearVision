# 平行线查找 / ParallelLineFind

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ParallelLineFindOperator` |
| 枚举值 (Enum) | `OperatorType.ParallelLineFind` |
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
该算子用于在图像或外部候选线段集合中查找满足角度、真实法向间距与纵向重叠率约束的最佳平行线对。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `同向共享基准系法向垂距与纵向重叠平行线对优选` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持 8U/16U/32F（1/3/4 通道）输入图像（浮点非有限值前置拦截）转换并量化至 CV_8UC1 工作域执行高斯平滑、Canny 边缘提取、3x3 闭运算与概率霍夫线段提取（或直接接收外部候选线段集合）；候选对配对时先将反向线段翻转至同向建立共享切向与单位法向，严格依据共享法向真实垂距（及重叠走廊两端非交叉同侧垂距）执行 [MinDistance, MaxDistance] 门禁，并结合无向夹角平行度、纵向投影重叠率与有效重叠长度确定性选出最优平行线对与同向中心线。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Lines`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OperatorImageDepthHelper 灰度8位量化 + OpenCvSharp.GaussianBlur + Canny + MorphologyEx(Close) + HoughLinesP + ParallelLineFindCore 同向对齐/共享法向垂距/纵向投影重叠评分`
- `Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.GaussianBlur`
- `Cv2.Canny`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.HoughLinesP`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `InputMode` | 输入来源 | `enum` | Image | Image/图像霍夫提取；ExternalLines/外部线段集合 | Yes | 候选线段来源：Image 对输入图像执行内部 Canny 与概率霍夫直线提取，ExternalLines 直接对 Lines 端口输入的线段集合配对。 |
| `AngleTolerance` | 角度容差 | `double` | 5 | [0, 45] | Yes | 判定两条线段近似平行的最大允许无向方向夹角偏差阈值（0.0~45.0°）。 |
| `MinLength` | 最小长度 | `double` | 40 | [1, 100000] | Yes | 参与提取与平行配对的最短线段长度阈值（单位：px，1.0~100000.0）。 |
| `MinDistance` | 最小距离 | `double` | 2 | [0, 100000] | Yes | 两条平行线段之间允许的最小真实法向垂直间距下限（单位：px，>= 0 且须不大于 MaxDistance）。 |
| `MaxDistance` | 最大距离 | `double` | 200 | [0.001, 100000] | Yes | 两条平行线段之间允许的最大真实法向垂直间距上限（单位：px，> 0 且须不小于 MinDistance）。 |
| `MinOverlapRatio` | 最小纵向重叠率 | `double` | 0.25 | [0.05, 1] | Yes | 两条线段在共享切向上的纵向投影重叠长度占较短线段长度的最小比例（0.05~1.0）。 |
| `CannyLowThreshold` | Canny低阈值 | `double` | 60 | [0, 255] | Yes | 仅 Image 模式生效：Canny 边缘提取低滞后阈值（0~255，须不大于 CannyHighThreshold）。 |
| `CannyHighThreshold` | Canny高阈值 | `double` | 180 | [0, 255] | Yes | 仅 Image 模式生效：Canny 边缘提取高滞后阈值（0~255，须不小于 CannyLowThreshold）。 |
| `HoughThreshold` | 霍夫累加阈值 | `int` | 80 | [1, 5000] | Yes | 仅 Image 模式生效：概率霍夫变换累加器投票阈值（1~5000）。 |
| `MaxLineGap` | 最大断裂间隙 | `double` | 10 | [0, 10000] | Yes | 仅 Image 模式生效：同一直线上允许桥接的最大断裂像素间隙（0~10000 px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测或可视化绘制平行线对的输入图像，支持 8U/16U/32F 的 1/3/4 通道灰度图或彩色图。 |
| `Lines` | 候选线段集合 | `Any` | No | 可选外部候选线段集合（IEnumerable<LineData>、端点字典列表或 JsonElement 数组）；InputMode 为 ExternalLines 时使用该集合跳过内部 Canny/Hough 提取。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在 8 位 BGR 画布上分别以绿色、蓝色与青色绘制最优平行线对 Line1、Line2 及对齐中心线 CenterLine 的可视化图像。 |
| `Line1` | 直线1 | `LineData` | 最优平行线对中的第一条线段端点数据（LineData）；未检出时为零长度默认对象。 |
| `Line2` | 直线2 | `LineData` | 最优平行线对中已翻转至与 Line1 同向的第二条线段端点数据（LineData）；未检出时为零长度默认对象。 |
| `CenterLine` | 中心线 | `LineData` | 最优平行线对在纵向重叠走廊内的同向对齐中心线（LineData）；未检出时为零长度默认对象。 |
| `Distance` | 距离 | `Float` | 检出平行线对在共享单位法向上的真实垂直间距（单位：px）；未检出时为 0。 |
| `Angle` | 角度 | `Float` | 检出两条近似平行线折叠至 [0°, 90°] 的无向夹角偏差（单位：°，范围 0~AngleTolerance）；未检出时为 0。 |
| `PairCount` | 平行线对数 | `Integer` | 最佳平行线对检出计数（检出最佳线对时为 1，未检出时为 0）。 |
| `Found` | 是否检出 | `Boolean` | 是否成功检出满足约束的平行线对。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CannyHighThreshold` | metadata; - | visible: -; hidden: ALL(InputMode != Image) | enabled: -; disabled: ALL(InputMode != Image) | ALL(InputMode != Image) | - | - | `PARALLEL_LINE_CANNY_HIGH_ONLY_IN_IMAGE_MODE` |
| `CannyLowThreshold` | metadata; - | visible: -; hidden: ALL(InputMode != Image) | enabled: -; disabled: ALL(InputMode != Image) | ALL(InputMode != Image) | - | - | `PARALLEL_LINE_CANNY_LOW_ONLY_IN_IMAGE_MODE` |
| `HoughThreshold` | metadata; - | visible: -; hidden: ALL(InputMode != Image) | enabled: -; disabled: ALL(InputMode != Image) | ALL(InputMode != Image) | - | - | `PARALLEL_LINE_HOUGH_THRESHOLD_ONLY_IN_IMAGE_MODE` |
| `MaxLineGap` | metadata; - | visible: -; hidden: ALL(InputMode != Image) | enabled: -; disabled: ALL(InputMode != Image) | ALL(InputMode != Image) | - | - | `PARALLEL_LINE_MAX_GAP_ONLY_IN_IMAGE_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny/Hough line extraction. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 edge threshold working domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Hough line detection, and rendered as CV_8UC3 visualization. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; Line1, Line2, CenterLine, Distance, and Angle are pixel/degree-domain measurements. | 8-bit 0..255 edge detection working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Hough line detection, and rendered as CV_8UC3 visualization. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; Line1, Line2, CenterLine, Distance, and Angle are pixel/degree-domain measurements. | 8-bit 0..255 edge detection working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Hough line detection, and rendered as CV_8UC3 visualization. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; Line1, Line2, CenterLine, Distance, and Angle are pixel/degree-domain measurements. | 8-bit 0..255 edge detection working domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for parallel line detection. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`8943CE5EF373B165E2C0B8045D5EAB765739944EB95389D6E588B3348E13BD4E`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ParallelLineFindCore`
- `type:ClearVision.Product.Infrastructure.Operators.ParallelLineFindImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | Image 模式为 O(W*H + K^2)，ExternalLines 模式为 O(K^2)，其中 K 为剪枝后保留的候选线段数（K <= 64） |
| 典型耗时 (Typical Latency) | Image 模式通常 2~10 ms，ExternalLines 模式 < 0.2 ms |
| 内存特征 (Memory Profile) | O(W*H + K)（量化灰度/边缘缓冲、CV_8UC3 可视化画布与候选线段列表） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：导轨、引脚两侧边、狭缝、PCB 走线等具有清晰双侧直线边缘的平行线对及中心线定位。
- 适合 (Suitable)：为下游宽度测量或边缘间距缺陷检测算子提供方向已对齐的 Line1 / Line2 / CenterLine 基准边线。
- 不适合 (Not Suitable)：大幅弯曲弧线边缘或梯度极弱、断裂严重导致线段长度低于 MinLength 的目标。
- 不适合 (Not Suitable)：两条纵向投影重叠比例低于 MinOverlapRatio 的远端错位短线段。

## 已知限制 / Known Limitations
1. 16U/32F 输入在内部霍夫边缘提取前会仿射量化至 8 位灰度工作域，CannyLowThreshold 与 CannyHighThreshold 定义在 0~255 工作域内。
2. 两条候选线段在共享切向上的纵向投影重叠率须不低于 MinOverlapRatio 且有限线段不交叉才会参与配对。
3. 主端口输出最优 1 对平行线（检出时 PairCount 为 1，未检出时为 0），完整排序候选对列表写入输出字典 Pairs。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
