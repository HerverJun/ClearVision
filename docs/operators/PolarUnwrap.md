# 极坐标展开 / PolarUnwrap

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PolarUnwrapOperator` |
| 枚举值 (Enum) | `OperatorType.PolarUnwrap` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于将环形图像区域展开为矩形视图。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `圆环区域线性极坐标矩形展开` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：优先解析动态圆心端口（畸形或非有限载荷严格失败关闭，缺失或为空时回退严格解析静态 CenterX/CenterY 参数），按外径圆弧周长推导缺省展开宽度并执行尺寸与像素预算防溢出门禁；仅当全圆 360° 且起始角对齐精确整数采样行、径向开销在预算内时调用带 WarpFillOutliers 零填充的 Cv2.WarpPolar 截取内外径列并转置（消除二次 Resize 插值模糊与越界未初始化脏内存），其余局部圆弧、亚行角度偏移或大半径薄环统一由纯托管核心预计算 SinCos 表经 Marshal.Copy 批量填充 CV_32FC1 映射矩阵调用 Cv2.Remap 单次双线性重采样，原位保留 CV_8U/16U/32F 的 1/3/4 通道精度。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Center`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `PolarUnwrapCore / Cv2.WarpPolar / Cv2.Transpose / Cv2.Remap`
- `Cv2.WarpPolar`
- `Cv2.Transpose`
- `Cv2.Remap`
- `Cv2.CheckRange`
- `Cv2.VConcat`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CenterX` | 中心X | `int` | 0 | - | Yes | 未提供动态 Center 端口时使用的圆环中心水平 X 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。 |
| `CenterY` | 中心Y | `int` | 0 | - | Yes | 未提供动态 Center 端口时使用的圆环中心垂直 Y 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。 |
| `InnerRadius` | 内半径 | `int` | 0 | [0, 100000] | Yes | 展开圆环的内圆起始半径（单位 px，范围 >=0 且须小于外半径，展开高度 OuterRadius-InnerRadius 上限 20000 px）。 |
| `OuterRadius` | 外半径 | `int` | 100 | [1, 100000] | Yes | 展开圆环的外圆终止半径（单位 px，须大于内半径，展开高度 OuterRadius-InnerRadius 上限 20000 px）。 |
| `StartAngle` | 起始角度 | `double` | 0 | [-3600, 3600] | Yes | 圆环展开的起始极角（单位 °，0° 指向水平正右方，顺时针递增，不可与终止角度相等）。 |
| `EndAngle` | 结束角度 | `double` | 360 | [-3600, 3600] | Yes | 圆环展开的终止极角（单位 °，小于起始角且差值大于 -360° 时自动加 360° 按顺时针正向跨度计算，总跨度上限 360°）。 |
| `OutputWidth` | 输出宽度 | `int` | 0 | [0, 20000] | Yes | 展开后矩形图像的水平像素宽度（单位 px）；设为 0 时按外径圆弧周长 round(2π×OuterRadius×角度跨度/360) 自动计算（上限 20000 px）。 |
| `UseWarpPolar` | 使用WarpPolar | `bool` | true | - | Yes | 全圆且角度行精确对齐时是否优先使用 OpenCV 原生 Cv2.WarpPolar 单次插值快速路径（true 优先调用并在不满足无损对齐或异常时自动走直接 Remap，false 始终使用直接 Remap 映射）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 包含待展开圆形或圆环区域的源图像，支持 CV_8U/16U/32F 的 1/3/4 通道图像。 |
| `Center` | 圆心坐标 | `Point` | No | 可选的动态极坐标圆心输入（支持 Position、Point/Point2f/Point2d、JSON 或含 X/Y 的字典），非空时优先于 CenterX/CenterY 参数。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 展开图像 | `Image` | 展开后的矩形条带图像：水平 X 轴从左到右对应 StartAngle 至 EndAngle 顺时针角度方向，垂直 Y 轴从上到下对应 InnerRadius 至 OuterRadius 径向，高度为 OuterRadius-InnerRadius，原位保持输入位深与通道数。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CenterX` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Center | `POLAR_UNWRAP_CENTER_OVERRIDDEN_BY_INPUT_PORT` |
| `CenterY` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Center | `POLAR_UNWRAP_CENTER_OVERRIDDEN_BY_INPUT_PORT` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Admits CV_8U, CV_16U, and CV_32F images for 1, 3, and 4 channels with native precision preservation. | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Cv2.WarpPolar and Cv2.Remap linear interpolation resample 1/3/4-channel images natively while preserving source depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Cv2.WarpPolar and Cv2.Remap linear interpolation resample 1/3/4-channel images natively while preserving source depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for polar annular unwrap resampling; admitted depths are CV_8U, CV_16U, and CV_32F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`4C4A201BCA24ACEF39B0BD16D15178DB03E2366540E209637211916AF7790AE2`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.PolarUnwrapCore`
- `type:ClearVision.Product.Infrastructure.Operators.PolarUnwrapImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Method` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×C) |
| 典型耗时 (Typical Latency) | 全圆 WarpPolar 快速路径或 Marshal.Copy 批量映射 Remap 路径在常规百像素级环宽下约 1~4 毫秒 |
| 内存特征 (Memory Profile) | O(W_out×H_out×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：瓶盖、轴承端面、O 型圈、表盘或圆形法兰盘上的环形排布字符（OCR）与条码拉直展开识别
- 适合 (Suitable)：圆形密封圈、镜头镜片边缘或圆孔内壁周向划痕、缺口与毛刺的一维水平条带化检测
- 不适合 (Not Suitable)：相机斜视拍摄导致目标在图像中呈现明显椭圆而非正圆的未透视纠偏图像（直接按定半径展开会产生径向波浪摆动）
- 不适合 (Not Suitable)：圆心定位偏差较大且环带极窄的场景（偏心会导致环形目标在展开图中呈正弦曲线扭曲甚至脱出内外径窗口）

## 已知限制 / Known Limitations
1. 展开图像单边上限为 20000 px 且总像素预算上限为 64M（8192×8192 等效像素），越出源图像边界的极坐标采样点统一以全通道零值常量（Scalar.All(0)）填充
2. 未连接 Center 端口（或传入 null）时回退读取 CenterX/CenterY 参数（默认值为 0, 0 即图像左上角）；若已连接 Center 端口但载荷畸形或含 NaN/Infinity 则严格失败关闭
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
