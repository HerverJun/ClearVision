# 图像差异率分析 / ImageDiff

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageDiffOperator` |
| 枚举值 (Enum) | `OperatorType.ImageDiff` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算两幅同尺寸图像的绝对差异图，并输出非零差异像素占比。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `逐像素全通道绝对差分与最大通道差异像素率统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置规范化 BaseImage/CompareImage 大小写端口并校验双图尺寸、位深与通道一致性（支持 CV_8U/CV_16U/CV_32F/CV_64F × 1/3/4 通道）；对浮点输入执行前置 Cv2.CheckRange 门禁，执行 Cv2.Absdiff 后对浮点结果执行后置有限值溢出门禁；多通道差图通过 Cv2.Split 与逐通道 Cv2.Max 归约为单通道最大绝对差图后再调用 Cv2.CountNonZero，杜绝 BGR2GRAY 量化死区与 BGRA Alpha 通道漏检。
- 先校验必填输入：`BaseImage`、`CompareImage`；缺失时通常返回失败结果。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageDiffCore.TryNormalizeInputPorts -> ImageDiffCore.TryValidateImagePair -> Cv2.CheckRange -> Cv2.Absdiff -> Cv2.Split/Cv2.Max -> Cv2.CountNonZero`
- `Cv2.CheckRange`
- `Cv2.Absdiff`
- `Cv2.Split`
- `Cv2.Max`
- `Cv2.CountNonZero`
- `Cv2.Compare`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Tolerance` | 噪声容差 | `double` | 0 | >= 0 | Yes | 逐像素全通道最大绝对差的噪声死区阈值（>= 0.0，默认 0.0 表示任何非零差异均计入差异率；大于 0 时仅统计最大通道绝对差严格大于该阈值的像素）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `BaseImage` | 基准图 | `Image` | Yes | 作为参照标准的基准图像（须与对比图的宽高尺寸、通道数及位深完全一致）。 |
| `CompareImage` | 对比图 | `Image` | Yes | 待与基准图逐像素做绝对差值比较的实测图像（宽高尺寸、通道数及位深须与基准图一致）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `DiffImage` | 差异图 | `Image` | 逐像素、逐通道绝对差值结果图像（\|BaseImage - CompareImage\|，通道数与位深同输入图像）。 |
| `DiffRate` | 差异率 | `Float` | 存在任意通道非零（或超过容差）绝对差异的像素数占图像总像素面积的比例（0~1，完全一致时为 0.0）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `BaseImage` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown). | No implicit depth or channel conversion; BaseImage and CompareImage must have identical dimensions, bit depth, and channel count. | Output DiffImage preserves exact source bit depth and channel count; DiffRate checks every channel including alpha via per-pixel maximum absolute difference. | Native numeric domain preserved; CV_32F and CV_64F inputs reject NaN/Infinity and outputs enforce finite-range checks against overflow. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `CompareImage` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown). | No implicit depth or channel conversion; BaseImage and CompareImage must have identical dimensions, bit depth, and channel count. | Output DiffImage preserves exact source bit depth and channel count; DiffRate checks every channel including alpha via per-pixel maximum absolute difference. | Native numeric domain preserved; CV_32F and CV_64F inputs reject NaN/Infinity and outputs enforce finite-range checks against overflow. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `BaseImage` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | BaseImage supports CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels for exact element-wise absolute difference. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; BaseImage and CompareImage must share identical MatType and spatial dimensions. | Output DiffImage preserves exact input depth, channel count, and spatial dimensions. | Native numeric domain preserved; floating-point CV_32F and CV_64F inputs and outputs enforce finite-range gates. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `BaseImage` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | BaseImage supports CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels for exact element-wise absolute difference. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; BaseImage and CompareImage must share identical MatType and spatial dimensions. | Output DiffImage preserves exact input depth, channel count, and spatial dimensions. | Native numeric domain preserved; floating-point CV_32F and CV_64F inputs and outputs enforce finite-range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `BaseImage` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Signed integer depths CV_8S, CV_16S, and CV_32S are unsupported by ImageDiff. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `BaseImage` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are unsupported by ImageDiff (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `CompareImage` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CompareImage must match BaseImage spatial size, bit depth, and channel count across CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; BaseImage and CompareImage must share identical MatType and spatial dimensions. | Output DiffImage preserves exact input depth, channel count, and spatial dimensions. | Native numeric domain preserved; floating-point CV_32F and CV_64F inputs and outputs enforce finite-range gates. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `CompareImage` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CompareImage must match BaseImage spatial size, bit depth, and channel count across CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; BaseImage and CompareImage must share identical MatType and spatial dimensions. | Output DiffImage preserves exact input depth, channel count, and spatial dimensions. | Native numeric domain preserved; floating-point CV_32F and CV_64F inputs and outputs enforce finite-range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `CompareImage` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Signed integer depths CV_8S, CV_16S, and CV_32S are unsupported by ImageDiff. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `CompareImage` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are unsupported by ImageDiff (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`916D23EBC1AE5CF1437EF4F4906870F9907C06DFD594308BA70C2F6AEA6F7841`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageDiffCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageDiffImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Image` | `Image` | 源码通过顶层输出字典索引赋值写入。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*C)（C 为图像通道数） |
| 典型耗时 (Typical Latency) | 1080p 图像通常 < 2.0 ms |
| 内存特征 (Memory Profile) | O(W*H*C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机严格固定且无光照波动条件下的帧间异物入侵检测、画面静止/运动判定或渲染回归像素级一致性校验。
- 不适合 (Not Suitable)：存在相机传感器散粒底噪、微小亚像素机械抖动或环境亮度漂移的工业现场（默认死区阈值为 0.0 时微小噪声会使 DiffRate 接近 1.0，应改用带容差差分或模板对齐差分）。

## 已知限制 / Known Limitations
1. 要求两幅输入图像的宽高尺寸、通道数与位深完全相同，不匹配时直接失败关闭返回错误。
2. 仅支持 CV_8U/CV_16U/CV_32F/CV_64F × 1/3/4 通道；浮点输入输出均不允许出现 NaN 或 Infinity。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
