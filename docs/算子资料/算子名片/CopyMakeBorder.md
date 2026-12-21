# 边界填充 / CopyMakeBorder

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CopyMakeBorderOperator` |
| 枚举值 (Enum) | `OperatorType.CopyMakeBorder` |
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
该算子用于使用 OpenCV 边界策略填充图像边缘。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `图像四周边界扩充填充` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过纯托管 CopyMakeBorderCore 严格解析上下左右扩边像素、边界外推枚举及十六进制颜色（#RRGGBB 或 #RRGGBBAA），在非 Constant 模式下物理隔离忽略 Color；运行时经 ImageInputRuntimeContractEvaluator 校验 28 变体精确契约，对 CV_32F/CV_64F 输入执行 Cv2.CheckRange 拦截非有限值，再按源位深与通道数精确映射常量标量（8U:0~255、16U:0~65535、16S:0~32767、32F/64F:0~1，C1 采用 ITU-R BT.601 亮度，C3/C4 为 BGR/BGRA）并调用 Cv2.CopyMakeBorder。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.CopyMakeBorder / Cv2.CheckRange`
- `Cv2.CopyMakeBorder`
- `Cv2.CheckRange`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Top` | 上 | `int` | 0 | [0, 10000] | Yes | 图像上边缘向外扩充的像素行数（单位 px，范围 0~10000）。 |
| `Bottom` | 下 | `int` | 0 | [0, 10000] | Yes | 图像下边缘向外扩充的像素行数（单位 px，范围 0~10000）。 |
| `Left` | 左 | `int` | 0 | [0, 10000] | Yes | 图像左边缘向外扩充的像素列数（单位 px，范围 0~10000）。 |
| `Right` | 右 | `int` | 0 | [0, 10000] | Yes | 图像右边缘向外扩充的像素列数（单位 px，范围 0~10000）。 |
| `BorderType` | 边界类型 | `enum` | Constant | Constant/常量填充；Replicate/边缘复制；Reflect/镜像反射；Reflect101/镜像反射101；Wrap/周期环绕 | Yes | 扩展边框像素生成模式：支持固定颜色常量填充、边缘像素复制、边界镜像反射、Reflect101 镜像或对侧周期环绕。 |
| `Color` | 颜色 | `string` | #000000 | - | Yes | 常量填充模式（Constant）下的边框颜色，采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（按源位深自动缩放，C1 取 BT.601 亮度，C4 含 Alpha）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待在四周添加扩展边框的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道 BGR 或四通道 BGRA 图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 四周扩充边界后的输出图像，分辨率为 (Width+Left+Right)×(Height+Top+Bottom)，保持原通道数与位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Color` | metadata; - | visible: -; hidden: ALL(BorderType != Constant) | enabled: -; disabled: ALL(BorderType != Constant) | ALL(BorderType != Constant) | - | - | `COPY_MAKE_BORDER_COLOR_ONLY_WHEN_CONSTANT` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | No implicit depth or channel conversion; constant fill hex color is scaled to source depth (8U:0..255, 16U:0..65535, 16S:0..32767, 32F/64F:0..1) and BT.601 luminance for C1. | Output preserves source depth and channel count at (W+Left+Right)x(H+Top+Bottom). | Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not natively supported by Cv2.CopyMakeBorder. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are padded natively by Cv2.CopyMakeBorder preserving depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; constant border color is scaled natively from 8-bit hex to the source depth domain (8U:[0..255], 16U:[0..65535], 16S:[0..32767], 32F/64F:[0..1]). | Output preserves exact source depth and channel count with dimensions (W+Left+Right)x(H+Top+Bottom). | Native depth domain preserved; floating-point 32F/64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are padded natively by Cv2.CopyMakeBorder preserving depth and channel count. | `Allowed` | `VerifiedSupport` | No implicit depth or channel conversion; constant border color is scaled natively from 8-bit hex to the source depth domain (8U:[0..255], 16U:[0..65535], 16S:[0..32767], 32F/64F:[0..1]). | Output preserves exact source depth and channel count with dimensions (W+Left+Right)x(H+Top+Bottom). | Native depth domain preserved; floating-point 32F/64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported CopyMakeBorder contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`7E9B394C66B72E69E0951D4A06052F7212294E9E28C6E1396AF30A1646ED948B`
- `type:ClearVision.Product.Infrastructure.Operators.CopyMakeBorderCore`
- `type:ClearVision.Product.Infrastructure.Operators.CopyMakeBorderImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O((W+Left+Right)×(H+Top+Bottom)×C) |
| 典型耗时 (Typical Latency) | 纯内存拷贝与边界索引映射，百万像素图像扩边耗时通常在 1~2 毫秒以内 |
| 内存特征 (Memory Profile) | O((W+Left+Right)×(H+Top+Bottom)×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：大核卷积滤波、形态学运算或模板匹配前预先扩充图像边缘以避免边界截断伪影
- 适合 (Suitable)：深度学习推理输入前将非标长宽比图像填充（Letterbox）至固定正方形或网络对齐尺寸
- 不适合 (Not Suitable)：需要智能纹理合成（Inpainting）修复大面积缺失区域的场景
- 不适合 (Not Suitable)：输入位深为 CV_8S/CV_32S 或双通道（C2）图像的扩边任务

## 已知限制 / Known Limitations
1. 单侧扩边上限为 10000 像素，输出画布受单边 32768 像素与总像素 100000000 上限门禁保护
2. Color 参数仅在 BorderType=Constant 时生效，采用严格的 #RRGGBB 或 #RRGGBBAA 十六进制格式（非法值失败关闭）
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
