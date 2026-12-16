# 轮廓测量 / ContourMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ContourMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.ContourMeasurement` |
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
该算子用于计算轮廓面积、周长和质心，并支持按灰度权重估算面积。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `局部包围盒 P95 稳健灰度归一化亚像素轮廓几何计量` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 1/3/4 通道输入转为原生位深单通道灰度图并校验有限值，按源位深值域比例映射二值化阈值提取无压缩轮廓链（ApproxNone）；在裁剪后的紧凑局部包围盒 ROI 内统计前景第 95 百分位（P95）对比度并对单像素权重钳位于 [0, 1] 积分亚像素面积与灰度加权质心（零对比度/平坦常值前景安全回退至几何面积与几何矩/顶点/包围盒质心），按 [MinArea, MaxArea] 过滤后输出完整对齐的结果字段与 CV_8UC3 可视化画布。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `EnsureSingleChannelGray -> 原生深度比例阈值二值化 -> Cv2.FindContours (Tree/ApproxNone) -> ContourMeasurementCore(局部包围盒 P95 对比度归一化亚像素面积与加权质心)`
- `Cv2.FindContours`
- `Cv2.CheckRange`
- `Cv2.BoundingRect`
- `Cv2.DrawContours`
- `Cv2.ContourArea`
- `Cv2.ArcLength`
- `Cv2.Moments`
- `Cv2.Circle`
- `Cv2.Rectangle`
- `Cv2.Threshold`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Threshold` | 阈值 | `double` | 127 | [0, 255] | Yes | 前景二值化固定灰度阈值（8 位基准范围 0~255，对 16U/32F 按源值域比例映射），大于映射阈值的像素被分割为前景。 |
| `MinArea` | 最小面积 | `int` | 100 | >= 0 | Yes | 允许保留的最小轮廓有效像素面积下界（px²，设为 0 表示不限制最小面积）。 |
| `MaxArea` | 最大面积 | `int` | 100000 | >= 0 | Yes | 允许保留的最大轮廓有效像素面积上界（px²，须大于或等于 MinArea）。 |
| `SortBy` | 排序依据 | `enum` | Area | Area/按面积降序；Perimeter/按周长降序 | Yes | 多个有效轮廓检出时的降序排列依据，首位轮廓将作为主 Area/Perimeter 端口输出。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行阈值分割与轮廓几何测量的输入图像（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道灰度、BGR 或 BGRA 图像）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了有效轮廓绿线、灰度加权质心红点及蓝色外接矩形框的 8 位 BGR 可视化图像。 |
| `Area` | 面积 | `Float` | 排序首位轮廓经前景 P95 稳健灰度归一化的亚像素覆盖面积（px²）；无有效轮廓时输出 0.0。 |
| `Perimeter` | 周长 | `Float` | 排序首位闭合轮廓的欧氏像素周长（px）；无有效轮廓时输出 0.0。 |
| `ContourCount` | 轮廓数量 | `Integer` | 满足 [MinArea, MaxArea] 面积范围约束的有效检出轮廓总数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion (BGR/BGRA -> Gray) followed by native-domain thresholding and P95-normalized subpixel area/centroid integration. | Visualization Image output is always CV_8UC3. | 0..255 threshold parameter mapped proportionally to native depth domain; subpixel weights clamped to [0, 1]. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Input converts to single-channel grayscale in native depth, thresholds via proportional domain mapping, and integrates P95-normalized subpixel weights. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray preserving depth; Threshold maps proportionally to native domain; subpixel area normalizes by foreground P95 contrast. | Visualization Image output is always CV_8UC3; Area, Perimeter, and Centroid are pixel-domain measurements. | Depth-invariant px^2 subpixel coverage weights in [0, 1] with zero-contrast geometric fallback. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input converts to single-channel grayscale in native depth, thresholds via proportional domain mapping, and integrates P95-normalized subpixel weights. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray preserving depth; Threshold maps proportionally to native domain; subpixel area normalizes by foreground P95 contrast. | Visualization Image output is always CV_8UC3; Area, Perimeter, and Centroid are pixel-domain measurements. | Depth-invariant px^2 subpixel coverage weights in [0, 1] with zero-contrast geometric fallback. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input converts to single-channel grayscale in native depth, thresholds via proportional domain mapping, and integrates P95-normalized subpixel weights. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray preserving depth; Threshold maps proportionally to native domain; subpixel area normalizes by foreground P95 contrast. | Visualization Image output is always CV_8UC3; Area, Perimeter, and Centroid are pixel-domain measurements. | Depth-invariant px^2 subpixel coverage weights in [0, 1] with zero-contrast geometric fallback. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for P95 gray-normalized contour measurement. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`481C4639AFDC60633CAB1EDBB6FD4D216C5085CA64FA5426C0524BDD3F4EE5BC`
- `type:ClearVision.Product.Infrastructure.Operators.ContourMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.ContourMeasurementImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + sum(W_i * H_i))（全图阈值轮廓提取加各候选轮廓局部包围盒线性阶统计与加权积分） |
| 典型耗时 (Typical Latency) | 2MP 图像含数十个常规轮廓约 2~8 ms |
| 内存特征 (Memory Profile) | O(W*H + max(W_i * H_i))（仅分配紧凑局部包围盒掩膜并复用池化缓冲区） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：背光或均匀明场照明下冲压零件、斑点、孔洞在 8U/16U/32F 图像上的亚像素面积、周长、圆度、等效直径与灰度质心测量。
- 适合 (Suitable)：目标内部偶发孤立高光噪点（极值反光）但仍需稳定估算真实平台亚像素面积与抗偏移质心的工业检测。
- 不适合 (Not Suitable)：背景光照显著不均、单一全局灰度阈值无法稳定分割前景轮廓的场景（需先经自适应阈值或光照校正）。
- 不适合 (Not Suitable)：多目标边界严重粘连且未经形态学开运算或分水岭分离的独立个体面积计量。

## 已知限制 / Known Limitations
1. 采用 RetrievalModes.Tree 提取全层级轮廓，若目标内部存在面积落在 [MinArea, MaxArea] 内的嵌套内孔轮廓，也会被独立计入结果。
2. 内部使用正向 Binary 二值化提取亮于阈值的目标，暗色目标需在上游先做灰度反相。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
