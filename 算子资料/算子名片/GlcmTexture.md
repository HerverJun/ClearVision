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
| 版本 (Version) | `1.0.2` |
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
- 核心实现策略：裁剪目标 ROI 并转为单通道灰度，将像素强度量化至指定灰阶数 Levels，按配置步长 Distance 在选定方向集（0°/45°/90°/135°）构建灰度共生矩阵（可选对称累加与概率归一化），计算各方向的对比度、相关性、能量、同质性与熵并输出多方向均值及分方向明细。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 9 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ResolveRoi -> GlcmTexture.Compute(灰度量化 -> 多方向共生矩阵累加 -> 对称化与归一化 -> Haralick特征均值)`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Levels` | 量化级数 | `int` | 16 | [2, 256] | Yes | 构建共生矩阵前的灰度离散量化阶数（2~256；默认 16 兼顾统计稳健性与 O(L²) 计算效率）。 |
| `Distance` | 距离 | `int` | 1 | [1, 64] | Yes | 共生像素对的空间采样步长偏移距离（1~64 px，应根据目标纹理基元周期尺度选取）。 |
| `DirectionsDeg` | 方向（度） | `string` | 0,45,90,135 | - | Yes | 以英文逗号分隔的采样方向角度列表（单位 °，仅支持 0、45、90、135 的任意子集组合，留空默认取全部四方向）。 |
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
| `Image` | 输入图像 | `Image` | Yes | 待提取二阶纹理统计特征的灰度或彩色图像（满足 GLCM 图像契约，内部对 ROI 量化提取灰阶）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Contrast` | 对比度 | `Float` | 所选方向上的平均局部灰度反差（Σ\|i-j\|²·P(i,j)，纹理沟纹越深、反差越大则数值越高）。 |
| `Correlation` | 相关性 | `Float` | 所选方向上的平均灰度线性相关度（[-1, 1]，反映纹理沿特定方向的周期性延伸一致性）。 |
| `Energy` | 能量 | `Float` | 所选方向上的平均角二阶矩能量（ΣP(i,j)²，纹理越均匀规则或灰阶分布越集中则数值越大）。 |
| `Homogeneity` | 同质性 | `Float` | 所选方向上的平均逆差距同质性（ΣP(i,j)/(1+\|i-j\|)，衡量局部纹理平滑度与对角线集中度）。 |
| `Entropy` | 信息熵 | `Float` | 所选方向上的平均共生概率香农熵（-ΣP(i,j)·ln P(i,j)，纹理越随机复杂、无序度越高则熵值越大）。 |
| `PerDirection` | 分方向特征 | `Any` | 以方向角度字符串（如 0、45、90、135）为键、对应五项 Haralick 特征字典为值的嵌套字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for the verified gray conversion and quantization path. | Explicit color-to-gray conversion followed by per-ROI affine range mapping to CV_8U. | No image output. | Per-ROI 8-bit quantization domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | The selected ROI is converted to gray and explicitly quantized to an 8-bit affine range domain before GLCM construction. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> CV_32F -> per-ROI affine range mapping -> CV_8U. | No image output. | Texture features are computed in the explicit per-ROI 8-bit quantization domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | The selected ROI is converted to gray and explicitly quantized to an 8-bit affine range domain before GLCM construction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> CV_32F -> per-ROI affine range mapping -> CV_8U. | No image output. | Texture features are computed in the explicit per-ROI 8-bit quantization domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | The selected ROI is converted to gray and explicitly quantized to an 8-bit affine range domain before GLCM construction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> CV_32F -> per-ROI affine range mapping -> CV_8U. | No image output. | Texture features are computed in the explicit per-ROI 8-bit quantization domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9097F075E0DA5C387FE2CF450138C249D802DA8C03CAC342E27D68D56BB926EC`
- `type:ClearVision.Product.Infrastructure.Operators.GlcmTextureImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(D*(W_roi*H_roi + L^2))（D 为方向数，L 为量化灰阶数 Levels） |
| 典型耗时 (Typical Latency) | 尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（常规 ROI 在 Levels=16 下通常 1~6 ms） |
| 内存特征 (Memory Profile) | O(W_roi*H_roi + D*L^2) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：金属拉丝、织物编织、涂装橘皮、砂轮磨削或晶圆表面粗糙度等依靠二阶统计纹理特征（对比度、能量、同质性、熵）区分的表面检测。
- 适合 (Suitable)：固定量化灰阶与方向配置下的局部 ROI 材质一致性比对。
- 不适合 (Not Suitable)：未经方向均值聚合或特征增强的任意角度强旋转不变细粒度纹理分类。
- 不适合 (Not Suitable)：全幅高分辨率大图叠加高量化阶数（如 Levels=256）且单帧节拍极其严苛的高速流水线。

## 已知限制 / Known Limitations
1. 当前方向角度仅支持 0°、45°、90°、135°（支持模 360 等价角），传入其他角度将直接返回失败。
2. 本算子仅提取统计纹理标量与分方向字典（无可视化图像输出端口），缺陷判定需由下游阈值或分类节点完成。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
