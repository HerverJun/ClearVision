# 图像裁剪 / ImageCrop

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageCropOperator` |
| 枚举值 (Enum) | `OperatorType.ImageCrop` |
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
该算子用于按指定矩形坐标与宽高裁剪提取感兴趣区域（ROI）子图像。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `矩形感兴趣区域（ROI）边界钳位裁剪` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将起始坐标 (X, Y) 与裁剪宽高 (Width, Height) 自动钳位在源图像有效边界内（至少保留 1×1 像素），构造子图 Mat 视图并拷贝至从 MatPool 租借的独立连续缓冲区输出。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `new Mat(Mat, Rect) / MatPool.Rent / Mat.CopyTo`
- `Cv2.CheckRange`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `X` | 起始X | `int` | 0 | >= 0 | Yes | 裁剪矩形左上角在源图像中的水平起始列坐标（单位 px，从 0 开始，越界时钳位至 Width-1）。 |
| `Y` | 起始Y | `int` | 0 | >= 0 | Yes | 裁剪矩形左上角在源图像中的垂直起始行坐标（单位 px，从 0 开始，越界时钳位至 Height-1）。 |
| `Width` | 宽度 | `int` | 100 | >= 1 | Yes | 期望裁剪的矩形区域像素宽度（单位 px，最小值 1，超出右边界时自动截断至源图右边缘）。 |
| `Height` | 高度 | `int` | 100 | >= 1 | Yes | 期望裁剪的矩形区域像素高度（单位 px，最小值 1，超出下边界时自动截断至源图下边缘）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待截取局部矩形区域的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道或四通道图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 图像 | `Image` | 裁剪并钳位在源图有效范围内的矩形子图像，保持与输入图像一致的通道数与位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | No implicit depth or channel conversion; exact ROI pixel copy preserving source depth and channel count. | Output preserves source depth and channel count at clamped ROI dimensions. | Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are outside the supported ImageCrop contract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are cropped natively preserving exact source depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; pixels are copied directly from the clamped source ROI to the pooled output buffer. | Output preserves exact source depth and channel count at the clamped ROI dimensions (at least 1x1). | Native depth domain preserved; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are cropped natively preserving exact source depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; pixels are copied directly from the clamped source ROI to the pooled output buffer. | Output preserves exact source depth and channel count at the clamped ROI dimensions (at least 1x1). | Native depth domain preserved; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported ImageCrop contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`709F748134C0B5EE1A7AB915DB4CEBFF85B8415783B7AE175AB815D6057A5128`
- `type:ClearVision.Product.Infrastructure.Memory.MatPool`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageCropCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageCropImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ClampedHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `ClampedWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `ClampedX` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ClampedY` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `WasClamped` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi×H_roi×C) |
| 典型耗时 (Typical Latency) | 仅含目标子区域内存块拷贝，常规局部 ROI 提取耗时在亚毫秒级 |
| 内存特征 (Memory Profile) | O(W_roi×H_roi×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在固定工装夹具定位后剔除无关背景，仅截取待检目标局部矩形区域以加速下游算子处理并排除背景干扰
- 适合 (Suitable)：高分辨率相机大视场画面中提取固定坐标窗口的局部细节图
- 不适合 (Not Suitable)：目标带旋转角度的斜矩形裁剪或圆形、多边形掩膜提取（应使用仿射变换或 ROI裁剪与掩膜 算子）
- 不适合 (Not Suitable)：目标位置随工件随机大幅移动却无上游定位坐标补偿的静态固定框裁剪

## 已知限制 / Known Limitations
1. 当起始坐标超出源图宽高或矩形越界时不会报错，而是自动钳位至图像右下边缘（可能导致实际输出宽高小于配置的 Width/Height）
2. 仅支持轴对齐正矩形裁剪，不支持带角度的旋转矩形区域直接摆正截取
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
