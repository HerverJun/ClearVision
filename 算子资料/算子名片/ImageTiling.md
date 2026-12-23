# 图像切片 / ImageTiling

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageTilingOperator` |
| 枚举值 (Enum) | `OperatorType.ImageTiling` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
| 版本 (Version) | `1.0.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于将图像切分为可选重叠的分块区域。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `图像规则网格分块与重叠扩展切分` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过纯托管 ImageTilingCore 严格解析 Rows/Cols/Overlap/OutputMode 并执行尺寸覆盖与 200M 聚合像素 OOM 门禁；运行时经 ImageInputRuntimeContractEvaluator 校验 28 变体精确契约，对 CV_32F/CV_64F 输入执行 Cv2.CheckRange 拦截非有限值；每个子块按重叠钳位区域从原图无损克隆并保留原生位深与通道数，预览图统一经 OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas 转为 8 位 BGR 画布后绘制 Liang-Barsky 裁剪的黄色基准网格线段。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `new Mat(Mat, Rect) / Mat.Clone / Cv2.Line / Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.CheckRange`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Rows` | 行数 | `int` | 2 | [1, 100] | Yes | 垂直方向均匀切分的网格行数（范围 1~100），末行自动吸收高度整除余数。 |
| `Cols` | 列数 | `int` | 2 | [1, 100] | Yes | 水平方向均匀切分的网格列数（范围 1~100），末列自动吸收宽度整除余数。 |
| `Overlap` | 重叠 | `int` | 0 | [0, 10000] | Yes | 每个基准网格子块向四周（上下左右）额外外扩的重叠像素宽度（单位 px，范围 0~10000，自动钳位至图像边界）。 |
| `OutputMode` | 输出模式 | `enum` | Array | Array/列表数组输出；Sequential/顺序输出(兼容保留) | Yes | 切片输出模式配置（兼容保留参数）：仅接受 Array 或 Sequential，当前运行时统一将全部子图块以 List<ImageWrapper> 列表输出到 Tiles 端口。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待按行列网格切分的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道 BGR 或四通道 BGRA 图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Tiles` | 切片列表 | `Any` | 按先行后列（行优先）顺序切分出的独立子图像集合，运行时类型为 List<ImageWrapper>，无损保留输入位深与通道数。 |
| `Count` | 切片数量 | `Integer` | 本次切分实际生成的子图像总块数（等于 Rows × Cols）。 |
| `Image` | 网格标注图像 | `Image` | 在 8 位 BGR 可视化画布上绘制了经视口裁剪的无重叠基准网格线框（BGR 黄色 1px）的预览图像。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | Tiles output preserves native source depth and channels; preview Image renders an 8-bit BGR visualization canvas with clipped yellow grid lines. | Tiles contains Rows*Cols independent ImageWrapper instances preserving source depth and channel count; preview Image is CV_8UC3. | Native source pixel domain preserved in Tiles; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported by ImageTiling. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are tiled losslessly preserving native depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion on Tiles output; the Image preview output uses an 8-bit BGR visualization canvas with yellow base grid overlays. | Each tile in Tiles preserves exact source depth and channel count; preview Image is CV_8UC3 with source dimensions. | Native depth domain preserved for all tiles; floating-point 32F/64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are tiled losslessly preserving native depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion on Tiles output; the Image preview output uses an 8-bit BGR visualization canvas with yellow base grid overlays. | Each tile in Tiles preserves exact source depth and channel count; preview Image is CV_8UC3 with source dimensions. | Native depth domain preserved for all tiles; floating-point 32F/64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported ImageTiling contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F286BA05311E60A6F3C088876C192C7F0B031DE4669760360EA2FA0C12101432`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ImageTilingCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageTilingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C + Rows×Cols×Overlap) |
| 典型耗时 (Typical Latency) | 仅含子区域内存克隆与裁剪线段绘制，常规百万像素切分耗时约 1~5 毫秒（随切片总数与重叠面积线性增长） |
| 内存特征 (Memory Profile) | O(W×H×C)（含大重叠率时随各子块总像素量增加，受 200000000 总像素预算门禁约束） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：超高分辨率线阵或大靶面面阵图像切分为带重叠边界的子图块（Patch），供固定输入尺寸的深度学习小目标缺陷检测推理
- 适合 (Suitable)：多区域并行统计或分区独立阈值分析前的规则网格拆解与可视化核对
- 不适合 (Not Suitable)：需要按指定固定像素宽高滑窗步进切分而非按行列数等分图像的滑窗采样场景
- 不适合 (Not Suitable)：下游算子仅接收单张 Image 端口而无法遍历 List<ImageWrapper> 集合的直连单图节点（Image 端口输出的是带黄框的整幅标注图）

## 已知限制 / Known Limitations
1. 图像宽度必须 >= Cols 且高度必须 >= Rows（且单边 <= 32768），聚合切片总像素受 200000000 上限门禁保护
2. 当图像宽高不能被 Cols/Rows 整除时，最后一列与最后一行的基准宽高会包含余数像素；且边缘子块因边界钳位其实际重叠扩边尺寸会小于内部子块
3. OutputMode 参数仅接受 Array 或 Sequential（兼容预留项），运行时统一将全部切片封装为 List<ImageWrapper> 输出至 Tiles 端口
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
