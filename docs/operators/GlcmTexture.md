# GLCM纹理特征 / GlcmTexture

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GlcmTextureOperator` |
| 枚举值 (Enum) | `OperatorType.GlcmTexture` |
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
该算子用于计算灰度共生矩阵（GLCM）纹理特征。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `量化灰度共生矩阵（GLCM）多方向纹理统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：校验输入图像位深（CV_8U/CV_16U/CV_32F）与通道（1/3/4）并拦截 CV_32F 非有限值，裁剪有效 ROI 后按原生位深转换为单通道灰度（C3 走 BGR2GRAY、C4 走 BGRA2GRAY），直接从 8U [0,256)、16U [0,65536) 或 32F 有限 ROI 区间单步量化至 [0, Levels-1]（消除 16U/32F 经 8U 中间截断的双重阶梯伪影），在有效采样对数 > 0 的前提下构建选定方向集（0°/45°/90°/135°）的共生矩阵（可选对称累加与概率归一化），以双精度稳定计算对比度、相关性、能量、同质性与非负香农信息熵并输出多方向均值及分方向明细。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 9 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `GlcmTextureCore(严格参数/ROI/采样对数校验 + 单步高精度灰度量化 + 多方向共生矩阵累加 + 双精度 Haralick 特征) + OperatorImageDepthHelper.EnsureSingleChannelGray`
- `Cv2.CheckRange`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Levels` | 量化级数 | `int` | 16 | [2, 256] | Yes | 构建共生矩阵前的灰度离散量化阶数（2~256；默认 16 兼顾统计稳健性与 O(L²) 计算效率）。 |
| `Distance` | 距离 | `int` | 1 | [1, 64] | Yes | 共生像素对的空间采样步长偏移距离（1~64 px，应根据目标纹理基元周期尺度选取）。 |
| `DirectionsDeg` | 方向（度） | `string` | 0,45,90,135 | - | Yes | 以英文逗号分隔的采样方向角度列表（单位 °，仅支持 0、45、90、135 的不重复子集组合，留空默认取全部四方向）。 |
| `Symmetric` | 对称 | `bool` | true | - | Yes | 是否构建无向对称共生矩阵（开启时同时累加正向与反向像素对 (i,j) 与 (j,i)）。 |
| `Normalize` | 归一化 | `bool` | true | - | Yes | 在计算 Haralick 特征前是否将共生频数矩阵归一化为总和等于 1 的联合概率分布矩阵。 |
| `RoiX` | ROIX | `int` | 0 | >= 0 | Yes | 纹理统计 ROI 左上角水平像素坐标（px，>= 0）。 |
| `RoiY` | ROIY | `int` | 0 | >= 0 | Yes | 纹理统计 ROI 左上角垂直像素坐标（px，>= 0）。 |
| `RoiW` | ROI宽 | `int` | 0 | >= 0 | Yes | 纹理统计 ROI 水平像素宽度（px，设为 0 表示从 RoiX 延伸至图像右边界）。 |
| `RoiH` | ROI高 | `int` | 0 | >= 0 | Yes | 纹理统计 ROI 垂直像素高度（px，设为 0 表示从 RoiY 延伸至图像底边界）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取二阶纹理统计特征的灰度或彩色图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入，内部按原生位深单步量化提取 ROI 灰阶）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Contrast` | 对比度 | `Float` | 所选方向上的平均局部灰度反差（Σ\|i-j\|²·P(i,j)，纹理沟纹越深、反差越大则数值越高）。 |
| `Correlation` | 相关性 | `Float` | 所选方向上的平均灰度线性相关度（[-1, 1]，反映纹理沿特定方向的周期性延伸一致性）。 |
| `Energy` | 能量 | `Float` | 所选方向上的平均角二阶矩能量（ΣP(i,j)²，纹理越均匀规则或灰阶分布越集中则数值越大）。 |
| `Homogeneity` | 同质性 | `Float` | 所选方向上的平均逆差距同质性（ΣP(i,j)/(1+\|i-j\|)，衡量局部纹理平滑度与对角线集中度）。 |
| `Entropy` | 信息熵 | `Float` | 所选方向上的平均共生概率香农熵（-ΣP(i,j)·ln P(i,j)，非负，纹理越随机复杂、无序度越高则熵值越大）。 |
| `PerDirection` | 分方向特征 | `Any` | 以方向角度字符串（如 0、45、90、135）为键、对应五项 Haralick 特征字典为值的嵌套字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | C3/C4 convert to single-channel grayscale via BGR2GRAY/BGRA2GRAY at native bit depth, then quantize directly to [0, Levels-1] without intermediate 8-bit truncation. | No image output; outputs five double-precision Haralick scalar ports and PerDirection dictionary. | Direct quantization to [0, Levels-1] from native CV_8U [0, 256), native CV_16U [0, 65536), or finite CV_32F ROI affine span. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedSupport` | Single-channel ROI is quantized in a single step (CV_8U [0,256), CV_16U [0,65536), CV_32F finite ROI affine span) directly to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Fixed 8-bit full-scale domain [0, 256) mapped directly to [0, Levels-1]. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedSupport` | Single-channel ROI is quantized in a single step (CV_8U [0,256), CV_16U [0,65536), CV_32F finite ROI affine span) directly to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Fixed 16-bit full-scale domain [0, 65536) mapped directly to [0, Levels-1] without intermediate CV_8U conversion. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedSupport` | Single-channel ROI is quantized in a single step (CV_8U [0,256), CV_16U [0,65536), CV_32F finite ROI affine span) directly to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Finite 32-bit float ROI affine span mapped in one double-precision step to [0, Levels-1] (constant flat ROI maps deterministically to bin 0). | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedConversion` | C3 converts via BGR2GRAY and C4 converts via BGRA2GRAY at native bit depth, followed by direct single-step quantization to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Fixed 8-bit full-scale domain [0, 256) mapped directly to [0, Levels-1]. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedConversion` | C3 converts via BGR2GRAY and C4 converts via BGRA2GRAY at native bit depth, followed by direct single-step quantization to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Fixed 16-bit full-scale domain [0, 65536) mapped directly to [0, Levels-1] without intermediate CV_8U conversion. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation. | `Allowed` | `VerifiedConversion` | C3 converts via BGR2GRAY and C4 converts via BGRA2GRAY at native bit depth, followed by direct single-step quantization to [0, Levels-1]. | No image output; emits double-precision Haralick scalar features and PerDirection dictionary. | Finite 32-bit float ROI affine span mapped in one double-precision step to [0, Levels-1] (constant flat ROI maps deterministically to bin 0). | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths do not have a verified grayscale conversion and quantization contract for GLCM co-occurrence counting. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV conversion or GLCM co-occurrence counting. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; GlcmTexture requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV conversion or GLCM co-occurrence counting. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`4DB86343E9F5B85660CEB4B0629F312CFD0BA8E7FC20071F38FDD5F6488368D9`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.GlcmTexture`
- `type:ClearVision.Product.Infrastructure.Operators.GlcmTextureCore`
- `type:ClearVision.Product.Infrastructure.Operators.GlcmTextureExactImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi*H_roi + D*(W_roi*H_roi + L^2))（D 为方向数，L 为量化灰阶数 Levels） |
| 典型耗时 (Typical Latency) | 尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（常规 ROI 在 Levels=16 下通常 1~6 ms） |
| 内存特征 (Memory Profile) | O(W_roi*H_roi + D*L^2) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：金属拉丝、织物编织、涂装橘皮、砂轮磨削或晶圆表面粗糙度等依靠二阶统计纹理特征（对比度、能量、同质性、熵）区分的表面检测。
- 适合 (Suitable)：8 位/16 位工业相机固定满量程或 32 位浮点滤波响应图下的局部 ROI 材质一致性比对。
- 不适合 (Not Suitable)：未经方向均值聚合或特征增强的任意角度强旋转不变细粒度纹理分类。
- 不适合 (Not Suitable)：全幅高分辨率大图叠加高量化阶数（如 Levels=256）且单帧节拍极其严苛的高速流水线。

## 已知限制 / Known Limitations
1. 当前方向角度仅支持 0°、45°、90°、135°（支持模 360 等价角且禁止重复方向），若 ROI 尺寸相对 Distance 过小导致任一请求方向无有效共生像素对则失败关闭。
2. 本算子仅提取统计纹理标量与分方向字典（无可视化图像输出端口），缺陷判定需由下游阈值或分类节点完成。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
