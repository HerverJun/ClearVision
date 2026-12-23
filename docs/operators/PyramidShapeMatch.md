# 金字塔形状匹配 / PyramidShapeMatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PyramidShapeMatchOperator` |
| 枚举值 (Enum) | `OperatorType.PyramidShapeMatch` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于 LINEMOD 的金字塔模板匹配。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `LINEMOD 金字塔与形状描述符匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：根据 MatchMode 从模板图像训练并缓存（容量上限 8）LINEMOD 多层梯度方向量化模板匹配器或轮廓形状描述符匹配器，按配置的金字塔层数、角度采样与梯度阈值在场景中检索目标，输出主匹配位姿、Matches 列表及 MatcherDiagnostics 诊断字典。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 15 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `基于 OpenCvSharp.Mat 的 TemplateMatcher (LINEMOD) 或 ShapeDescriptorMatcher (Hu矩/傅里叶描述符)`
- `Cv2.CheckRange`
- `Cv2.MinMaxLoc`
- `Cv2.CvtColor`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.Compare`
- `Cv2.ImDecode`
- `Cv2.Line`
- `Cv2.GetTextSize`
- `Cv2.PutText`
- `Cv2.Canny`
- `Cv2.FindContours`
- `Cv2.ContourArea`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板路径 | `file` | "" | - | No | 离线模板图像文件路径；未连接 Template 端口时按文件元数据指纹加载并缓存匹配器（上限 8 项）。 |
| `MinScore` | 最小分数(%) | `double` | 80 | [0, 100] | Yes | 判定目标匹配有效的最低百分比得分阈值（0.0~100.0%）。 |
| `AngleRange` | 角度范围(度) | `int` | 180 | [0, 180] | Yes | Template 模式下旋转模板训练的对称角度半范围（单位：°，0~180）。 |
| `AngleStep` | 角度步长 | `int` | 5 | [1, 45] | Yes | Template 模式下构建旋转模板库的角度采样间隔（单位：°，1~45）。 |
| `PyramidLevels` | 金字塔层数 | `int` | 3 | [1, 5] | Yes | Template 模式下 LINEMOD 多分辨率搜索构建的图像金字塔层数（1~5 层）。 |
| `MagnitudeThreshold` | 梯度阈值 | `int` | 30 | [0, 255] | Yes | Template 模式历史兼容梯度阈值（0~255）；当前 LINEMOD 主路径以 WeakThreshold/StrongThreshold 为准。 |
| `WeakThreshold` | 弱梯度阈值 | `double` | 30 | [0, 255] | Yes | LINEMOD 梯度方向量化阶段保留候选边缘像素的弱梯度幅值下限（0.0~255.0）。 |
| `StrongThreshold` | 强梯度阈值 | `double` | 60 | [0, 255] | Yes | LINEMOD 模板特征筛选阶段提取显著结构特征点的强梯度幅值阈值（0.0~255.0）。 |
| `NumFeatures` | 特征点数量 | `int` | 150 | [50, 8191] | Yes | Template 模式下单个旋转模板最多提取的稀疏梯度方向特征点数量（50~8191）。 |
| `SpreadT` | 方向扩展范围 | `int` | 4 | [1, 16] | Yes | LINEMOD 响应图计算中对邻域梯度方向做空间或运算扩散的邻域步长半径（1~16 px）。 |
| `MaxMatches` | 最大匹配数 | `int` | 10 | [1, 100] | Yes | 单帧场景中最多返回并写入 Matches 列表的有效匹配目标上限（1~100）。 |
| `MatchMode` | 匹配模式 | `enum` | Template | Template/模板匹配；ShapeDescriptor/形状描述符匹配 | Yes | 匹配引擎选择：Template 使用 LINEMOD 金字塔梯度方向匹配，ShapeDescriptor 使用轮廓矩/傅里叶描述符匹配。 |
| `DescriptorTypes` | 描述符类型 | `enum` | Hu+Fourier | Hu/Hu矩；Fourier/傅里叶描述符；Hu+Fourier/全部 | Yes | ShapeDescriptor 模式下参与轮廓形状相似度计算的描述符组合（Hu 矩、傅里叶描述符或两者融合）。 |
| `PreFilterArea` | 面积预筛选 | `bool` | true | - | Yes | ShapeDescriptor 模式诊断标记：指示是否启用候选轮廓相对模板面积的比例预筛选。 |
| `AreaTolerance` | 面积容差 | `double` | 0.3 | [0, 1] | Yes | ShapeDescriptor 模式下候选轮廓面积相对模板面积允许的最大相对偏差比例（0.0~1.0，如 0.3 为 ±30%）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像，支持灰度图或彩色图。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像；连接后优先于 TemplatePath 参数训练 LINEMOD 或形状描述符匹配器。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了检出目标矩形框、中心十字、匹配百分比分数及旋转角度叠加信息的可视化图像。 |
| `Position` | 匹配位置 | `Point` | 主匹配目标在场景图像中的像素位置坐标（注意模板模式与形状描述符模式的位置语义不同）。 |
| `Angle` | 旋转角度 | `Float` | 主匹配目标相对于模板的估计旋转角度（单位：°）。 |
| `IsMatch` | 是否匹配 | `Boolean` | 是否至少检出 1 个得分不低于 MinScore 百分比阈值的有效匹配目标。 |
| `Score` | 匹配分数 | `Float` | 主匹配目标的形状相似度百分比得分（单位：%，范围 0~100）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AngleRange` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `AngleStep` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `AreaTolerance` | metadata; - | visible: -; hidden: ANY(MatchMode != ShapeDescriptor \|\| PreFilterArea == false) | enabled: -; disabled: ANY(MatchMode != ShapeDescriptor \|\| PreFilterArea == false) | ANY(MatchMode != ShapeDescriptor \|\| PreFilterArea == false) | - | - | `PYRAMID_SHAPE_MATCH_AREA_TOLERANCE_REQUIRES_PREFILTER` |
| `DescriptorTypes` | metadata; - | visible: -; hidden: ALL(MatchMode != ShapeDescriptor) | enabled: -; disabled: ALL(MatchMode != ShapeDescriptor) | ALL(MatchMode != ShapeDescriptor) | - | - | `PYRAMID_SHAPE_MATCH_SHAPE_DESCRIPTOR_ONLY` |
| `MagnitudeThreshold` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `NumFeatures` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `PreFilterArea` | metadata; - | visible: -; hidden: ALL(MatchMode != ShapeDescriptor) | enabled: -; disabled: ALL(MatchMode != ShapeDescriptor) | ALL(MatchMode != ShapeDescriptor) | - | - | `PYRAMID_SHAPE_MATCH_SHAPE_DESCRIPTOR_ONLY` |
| `PyramidLevels` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `SpreadT` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `StrongThreshold` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |
| `TemplatePath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | template_resource | Template | `PYRAMID_SHAPE_MATCH_TEMPLATE_RESOURCE_OPTIONAL` |
| `WeakThreshold` | metadata; - | visible: -; hidden: ALL(MatchMode != Template) | enabled: -; disabled: ALL(MatchMode != Template) | ALL(MatchMode != Template) | - | - | `PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for 8U, 16U, 16S, finite 32F, and finite 64F grayscale, BGR, and BGRA inputs. | Explicit BT.601 color-to-luma conversion for multi-channel 16S/64F and joint affine range scaling to CV_8UC1 for matching non-8U depths prior to LINEMOD or ShapeDescriptor matching. | Visualization Image output is CV_8UC3 for non-8U inputs and CV_8U matching input layout for 8U inputs. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for 8U, 16U, 16S, finite 32F, and finite 64F grayscale, BGR, and BGRA inputs. | Explicit BT.601 color-to-luma conversion for multi-channel 16S/64F and joint affine range scaling to CV_8UC1 for matching non-8U depths prior to LINEMOD or ShapeDescriptor matching. | Visualization Image output is CV_8UC3 for non-8U inputs and CV_8U matching input layout for 8U inputs. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedSupport` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Image` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedConversion` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedConversion` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for pyramid shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_BATCH10_CONTRACT` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for pyramid shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_BATCH10_CONTRACT` |
| `Template` | Default | CV_8UC1, CV_8UC3 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedSupport` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Template` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedConversion` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Template` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | 8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match. | `Allowed` | `VerifiedConversion` | CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1. | Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs. | 8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_BATCH10_CONTRACT` |
| `Template` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for pyramid shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_BATCH10_CONTRACT` |
| `Template` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for pyramid shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_BATCH10_CONTRACT` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D4DC4A647718DDC6010C3935A824C6B242348BF89E2EEE1F6091864D5C0358F6`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.LineModShapeMatcher`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.ShapeDescriptorMatcher`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.ShapeMatchResult`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.TemplateMatcher`
- `type:ClearVision.Product.Infrastructure.Memory.ResourceFingerprint`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PyramidShapeMatchCore`
- `type:ClearVision.Product.Infrastructure.Operators.PyramidShapeMatchImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `MatchCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `MatcherConfig` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `MatcherDiagnostics` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Matches` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `ScoreScale` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | Template 模式约为 O(L*A*P)（L 为金字塔层数，A 为角度采样数，P 为搜索像素数）；ShapeDescriptor 模式取决于场景提取的候选轮廓数量。 |
| 典型耗时 (Typical Latency) | PyramidShapeMatchContractRunner 基准：合成契约图像 24 个用例全部通过，平均耗时约 4.4 ms。 |
| 内存特征 (Memory Profile) | O(P + F)，用于图像金字塔、方向扩散响应图、旋转模板特征及最多 8 项引用计数缓存。 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：边缘梯度方向比原始灰度亮度更稳定的刚性轮廓零件快速粗定位。
- 适合 (Suitable)：消费匹配分数、角度、目标计数及 MatcherDiagnostics 的有无检测或粗引导任务。
- 适合 (Suitable)：在受控阈值下对比 LINEMOD 梯度模板匹配与闭合轮廓描述符匹配效果。
- 不适合 (Not Suitable)：边缘梯度微弱、无法提取足够稳定方向特征点的低对比模板。
- 不适合 (Not Suitable)：强遮挡或背景连通粘连严重的 ShapeDescriptor 模式（轮廓分割破碎会导致描述符失真）。
- 不适合 (Not Suitable)：要求亚像素中心或精密尺寸测量的计量任务（应交由下游卡尺或亚像素边缘算子承担）。

## 已知限制 / Known Limitations
1. Template 模式与 ShapeDescriptor 模式的 Position 参考点语义不同，下游流程应结合 MatcherDiagnostics 区分消费。
2. 当前契约锁定粗定位容差范围，尚未提供统一的亚像素几何中心重拟合契约。
3. LINEMOD 路径实际以 WeakThreshold 与 StrongThreshold 控制梯度筛选，MagnitudeThreshold 保留用于兼容诊断。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
7. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
8. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
