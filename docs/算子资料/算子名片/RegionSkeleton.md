# 区域骨架化 / RegionSkeleton

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RegionSkeletonOperator` |
| 枚举值 (Enum) | `OperatorType.RegionSkeleton` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用 Zhang-Suen 细化算法提取骨架，并保持拓扑与连通性。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Zhang-Suen 双步并行区域骨架细化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：直接在纯托管一维平坦 byte[] 网格（带 1 像素零边框与 16384 单边 / 64M 像素预算门禁）上光栅化 Region.RunLengths，执行零迭代内堆分配的 Zhang-Suen 双子步 8 邻域跃迁细化直至收敛或达到最大迭代次数，直接提取原坐标系骨架 Region 与端点/分支点；可选 Image 经 28 变体契约准入与安全视口裁剪后叠加预览。
- 先校验必填输入：`Region`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image`。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RegionSkeletonCore.TryComputeSkeleton（纯托管一维平坦数组 Zhang-Suen 细化）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `Cv2.CheckRange`
- `Cv2.PutText`
- `Cv2.Circle`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MaxIterations` | 最大迭代次数 | `int` | 100 | [1, 1000] | Yes | Zhang-Suen 双步细化的最大迭代轮数上限（1~1000 次；实心区域半宽超过该轮数时内部可能残留未完全细化的核块）。 |
| `PreserveTopology` | 保持拓扑 | `bool` | true | - | Yes | 是否严格保持完整骨架拓扑：true 保留 Zhang-Suen 全部端枝与连通结构；false 在细化后剪除长度 <= 3px 的分支短毛刺。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Region` | 输入区域 | `Region` | Yes | 待提取单像素骨架的源像素区域（RLE Region）。 |
| `Image` | 参考图像（可选） | `Image` | No | 可选参考底图（支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 的 1/3/4 通道图像），仅用于叠加绘制黄色骨架线、红色端点与蓝色分支点预览，不参与骨架计算。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 骨架区域 | `Region` | 细化收敛后与原区域同坐标系的单像素级骨架 RLE Region。 |
| `Image` | 可视化图像 | `Image` | 骨架拓扑诊断预览图（黄色为骨架像素，红点为端点，蓝点为分支点）。 |
| `SkeletonLength` | 骨架长度 | `Integer` | 骨架 Region 包含的像素总个数（px，作为离散骨架像素长度估计）。 |
| `BranchPoints` | 分支点数量 | `Integer` | 骨架上 8 邻域顺时针 0->1 跃迁数 A(p) >= 3（Crossing Number >= 3）的分叉/交叉像素点数量。 |
| `EndPoints` | 端点数量 | `Integer` | 骨架上 8 邻域前景邻居数等于 1 的末端像素点数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F grayscale (C1), BGR (C3), and BGRA (C4) preview background images (15 allowed, 13 rejected, 0 unknown). | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U/CV_16S/CV_32F/CV_64F convert via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3; skeleton region extraction is pure managed and independent of background image depth. | Thinning runs in exact integer grid coordinates; floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are outside the verified RegionSkeleton preview canvas contract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel image layout is unsupported; RegionSkeleton preview requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Verified optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 1/3/4-channel reference image for RegionSkeleton preview overlay rendering. | `Allowed` | `VerifiedSupport` | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; higher bit depths convert to single-channel grayscale and scale linearly across the frame intensity span to 8-bit BGR. | Optional visualization Image output is always CV_8UC3 with viewport-clipped skeleton runs, endpoints, and branch points. | Skeleton thinning runs purely on managed RLE coordinates independent of image depth; CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Verified optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 1/3/4-channel reference image for RegionSkeleton preview overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; higher bit depths convert to single-channel grayscale and scale linearly across the frame intensity span to 8-bit BGR. | Optional visualization Image output is always CV_8UC3 with viewport-clipped skeleton runs, endpoints, and branch points. | Skeleton thinning runs purely on managed RLE coordinates independent of image depth; CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Verified optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 1/3/4-channel reference image for RegionSkeleton preview overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; higher bit depths convert to single-channel grayscale and scale linearly across the frame intensity span to 8-bit BGR. | Optional visualization Image output is always CV_8UC3 with viewport-clipped skeleton runs, endpoints, and branch points. | Skeleton thinning runs purely on managed RLE coordinates independent of image depth; CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`B9ECDD67C48853C771528D90AD79112109909BA1A44BB1374649AF99D357FCF3`
- `source:ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.RegionSkeletonCore`
- `type:ClearVision.Product.Infrastructure.Operators.RegionSkeletonImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Algorithm` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Connectivity` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `OriginalArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ReductionRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(I*W_bbox*H_bbox)（I 为实际收敛迭代轮数，W_bbox、H_bbox 为区域外接框宽高） |
| 典型耗时 (Typical Latency) | 100 组合成黄金基准样本实测平均 1.438 ms，最大 18.477 ms（纯托管重构消除迭代内 List<byte> 分配） |
| 内存特征 (Memory Profile) | O(W_bbox*H_bbox)（受 16384×16384 / 64M 像素门禁保护） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：提取条状区域、字符笔画、焊缝或裂纹的像素级中心骨架，用于拓扑连通性检查及粗略端点/分叉点计数。
- 不适合 (Not Suitable)：需要亚像素级中心线提取、计量级中轴拟合（可改用 Steger 条纹线条提取）或超大跨度稀疏块直接细化场景。

## 已知限制 / Known Limitations
1. 端点（8 邻域前景数=1）与分支点（8 邻域顺时针 0->1 跃迁数 A(p)>=3，即 Crossing Number >= 3）基于离散单像素栅格统计，已消除 90° 折线拐角与分叉邻接像素的误报。
2. 当 PreserveTopology=false 时，在 Zhang-Suen 细化后会额外剪除长度不超过 3 像素且直连分支点的短端枝毛刺。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
