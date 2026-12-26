# 间隙测量 / GapMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GapMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.GapMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.2.0` |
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
该算子用于通过点或图像投影方式测量间距。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `点集主轴差分与多子带聚合投影卡尺间隙统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持双输入路径：当提供不少于 2 个特征点时，按指定方向或最大坐标跨度主轴排序并计算相邻正差分；当仅输入图像时，按 MultiScanCount 划分无重叠非空子带调用 Cv2.Reduce 聚合一维灰度剖面（Auto 下对比横纵投影方差择优），通过 IndustrialCaliperKernel 配对亮/暗条带边缘并择优选取方差更稳定的条带间净间隙（无配对时回退至亮/暗条带中心节距），最后执行上下界过滤、带量化下限保护的 MAD 鲁棒离群剔除及低对比度/过曝诊断。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`Points`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `GapMeasurementCore, Cv2.Reduce (分段行/列均值投影), IndustrialCaliperKernel, MeasurementStatisticsHelper, OperatorImageDepthHelper`
- `Cv2.Reduce`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.MeanStdDev`
- `Cv2.Threshold`
- `Cv2.CountNonZero`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgrColor`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Direction` | 方向 | `enum` | Auto | Horizontal/水平方向；Vertical/垂直方向；Auto/自动主轴 | Yes | 间隙度量与投影扫描方向；Auto 按点集最大跨度或横纵投影方差自动选择主轴。 |
| `MinGap` | 最小间隙 | `double` | 0 | [0, 1000000] | Yes | 允许保留的最小像素间隙下界（px）；设为 0 表示不限制最小间隙。 |
| `MaxGap` | 最大间隙 | `double` | 0 | [0, 1000000] | Yes | 允许保留的最大像素间隙上界（px）；设为 0 表示不限制最大间隙。 |
| `ExpectedCount` | 期望数量 | `int` | 0 | [0, 10000] | Yes | 最多截取保留的前 N 个间隙样本数量上限（0~10000）；设为 0 表示保留全部有效样本。 |
| `RobustMode` | Robust Mode | `bool` | true | - | Yes | 是否启用 MAD 鲁棒离群间隙剔除，并在图像投影边缘检测中采用更稳健的高斯平滑（σ=1.6）。 |
| `OutlierSigmaK` | Outlier Sigma K | `double` | 3 | [0.5, 10] | Yes | RobustMode 开启时基于 MAD 鲁棒标准差（1.4826×MAD）剔除异常间隙的 σ 倍数阈值（0.5~10.0）。 |
| `MinValidSamples` | Min Valid Samples | `int` | 0 | [0, 256] | Yes | 判定测量有效所需的最少间隙样本数门禁（0~256）；设为 0 表示不强制要求最少样本数。 |
| `MultiScanCount` | Multi Scan Count | `int` | 8 | [1, 64] | Yes | 图像投影模式下沿正交方向划分平行子带分段投影求均值的条带数（1~64），用于平滑局部噪声。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 图像多子带投影测距模式的输入图像，或在提供 Points 输入时作为可视化绘制底图（与 Points 至少提供一个）。 |
| `Points` | 特征点列表 | `PointList` | No | 直接参与间距计算的特征点集合（IEnumerable<Position> 等，单位 px）；不少于 2 点时优先执行点集测距。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了排序点连线或投影边缘位置线及间隙统计摘要的可视化图像。 |
| `Gaps` | 间隙列表 | `Any` | 经范围过滤与鲁棒离群剔除后保留的有效相邻像素间隙列表（List<double>，单位 px）。 |
| `MeanGap` | 平均间隙 | `Float` | 所有有效间隙样本的算术平均值（px）。 |
| `MinGap` | 最小间隙 | `Float` | 所有有效间隙样本中的最小像素间距（px）。 |
| `MaxGap` | 最大间隙 | `Float` | 所有有效间隙样本中的最大像素间距（px）。 |
| `P95Gap` | P95 间隙 | `Float` | 有效间隙样本升序排列后的第 95 百分位像素间距（px）。 |
| `StdDev` | 标准差 | `Float` | 有效间隙样本的样本标准差（px），用于衡量多间隙排布的均匀度。 |
| `ValidSampleRate` | 有效样本率 | `Float` | 过滤与离群剔除后保留的有效间隙数占原始检出间隙数的比例（范围 0~1）。 |
| `Count` | 有效数量 | `Integer` | 最终保留的有效间隙样本数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `OutlierSigmaK` | metadata; - | visible: -; hidden: ALL(RobustMode == false) | enabled: -; disabled: ALL(RobustMode == false) | ALL(RobustMode == false) | - | - | `GAP_OUTLIER_SIGMA_ONLY_IN_ROBUST_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | Depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1 for projection and CV_8UC3 for visualization. | Output Image is CV_8UC3; numerical gap outputs are computed in double precision from the aggregated 1D projection profile. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for GapMeasurement image input. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U C1 is processed natively; CV_16U/CV_16S/CV_32F/CV_64F and 3/4-channel inputs are converted via depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1/CV_8UC3. | `Allowed` | `VerifiedSupport` | Multi-channel CV_16S/CV_64F inputs avoid OpenCV CvtColor via split + BT.601 weighted sum; non-8U inputs use overflow-safe linear scaling to [0, 255] before projection. | Output Image is a CV_8UC3 visualization canvas with gap measurement overlays drawn using local SubMat and bisected line segments. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U C1 is processed natively; CV_16U/CV_16S/CV_32F/CV_64F and 3/4-channel inputs are converted via depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1/CV_8UC3. | `Allowed` | `VerifiedConversion` | Multi-channel CV_16S/CV_64F inputs avoid OpenCV CvtColor via split + BT.601 weighted sum; non-8U inputs use overflow-safe linear scaling to [0, 255] before projection. | Output Image is a CV_8UC3 visualization canvas with gap measurement overlays drawn using local SubMat and bisected line segments. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U C1 is processed natively; CV_16U/CV_16S/CV_32F/CV_64F and 3/4-channel inputs are converted via depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1/CV_8UC3. | `Allowed` | `VerifiedConversion` | Multi-channel CV_16S/CV_64F inputs avoid OpenCV CvtColor via split + BT.601 weighted sum; non-8U inputs use overflow-safe linear scaling to [0, 255] before projection. | Output Image is a CV_8UC3 visualization canvas with gap measurement overlays drawn using local SubMat and bisected line segments. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported GapMeasurement image contract (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`880879C997004FC1C32DA6F1DB42E4BE4B44F3C9550299E87FAE69066211BCCD`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GapMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.GapMeasurementImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `LowContrast` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `OverExposed` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `RawCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `WideBrightStripe` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 点集模式 O(P log P)（P 为输入点数）；图像投影模式 O(W*H + L log L)（L 为主轴像素长度） |
| 典型耗时 (Typical Latency) | 点集模式 < 0.2 ms；2MP 图像多子带投影模式约 1.5~5 ms |
| 内存特征 (Memory Profile) | O(W*H + L)（灰度/可视化图像缓冲及一维聚合投影数组） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：连接器排针、引脚阵列、光栅条纹或散热鳍片的周期性相邻间隙均值、P95 与一致性标准差统计。
- 适合 (Suitable)：接收上游多目标定位点列表（Points），直接计算水平或垂直排布特征的相邻像素间距分布。
- 不适合 (Not Suitable)：目标呈显著任意倾斜角度（非水平/垂直对齐）且未经旋转校正的图像直投测距。
- 不适合 (Not Suitable)：视野内包含大面积复杂无关背景干扰、未裁剪至周期性目标局部区域的整图投影。

## 已知限制 / Known Limitations
1. 点集与图像投影均沿正交像素轴（水平 X 或垂直 Y）度量间距，倾斜排列目标会引入余弦投影偏差。
2. 图像模式下若条带边缘无法成对闭合，将自动回退为相邻亮/暗条带中心距（节距 Pitch）作为间隙估计。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
