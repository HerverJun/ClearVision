# 帧平均 / FrameAveraging

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FrameAveragingOperator` |
| 枚举值 (Enum) | `OperatorType.FrameAveraging` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
| 版本 (Version) | `1.0.1` |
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
该算子用于对多帧输入取平均以降低时域噪声。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多帧滑动窗口时域均值与中值融合` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格解析 FrameCount（1~64）与 Mode（Mean/Median），规范化输入图像键并执行 28 变体精确图像契约校验与 CV_32F/CV_64F 非有限值门禁（异常帧在进入窗口锁前立即拒绝，绝不污染既有历史缓存帧）；随后按 ExecutionStateKey 维护带 30 分钟 TTL 清理的纯托管滑动窗口快照：Mean 模式对无符号整数采用 64 位精确整数求和四舍五入、对浮点采用二进制指数预缩放无漂移双精度均值；Median 模式采用三路划分快速选择，无符号整数保持离散上中位数，连续浮点在偶数帧下采用符号感知防溢出中点公式。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `FrameAveragingCore / FrameAveragingWindowStore / ExecutionStateKey / Cv2.CheckRange`
- `Cv2.CheckRange`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FrameCount` | 帧数 | `int` | 8 | [1, 64] | Yes | 滑动时间窗口缓存的最大连续帧数（单位 帧，范围 1~64），帧数越多静态降噪越强但内存占用与状态滞后越大。 |
| `Mode` | 模式 | `enum` | Mean | Mean/时域均值；Median/时域中值 | Yes | 多帧时域融合算法：Mean 用窗口快照无漂移累加求均值，Median 用逐像素快速选择求时域中值。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 按时间顺序送入滑动窗口的当前帧图像；要求连续帧尺寸与类型一致，变化时会自动重置窗口缓存。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 当前滑动窗口内已缓存帧经时域均值或时域中值融合后的降噪图像，保持与输入帧一致的通道数与位深。 |
| `FrameCount` | 帧数 | `Integer` | 本次融合计算实际使用的窗口缓存帧数（冷启动填充期间从 1 递增至配置的 FrameCount 上限）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `FrameCount` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `FRAME_AVERAGING_FRAME_COUNT` |
| `Mode` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `FRAME_AVERAGING_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, finite CV_32F, and finite CV_64F across 1-channel, 3-channel, and 4-channel images. | None; frames are buffered and fused at their native bit depth and channel layout without implicit depth rescaling. | Output Image preserves the exact bit depth and channel count of the admitted input frame. | Preserves native unsigned integer or finite floating-point sample domain across temporal Mean and Median fusion. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_8UC1). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_8UC3). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC4 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_8UC4). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_16UC1). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_16UC3). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC4 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_16UC4). | Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_32FC1). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_32FC3). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC4 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_32FC4). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_64FC1 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_64FC1). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_64FC3 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_64FC3). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_64FC4 | Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion. | `Allowed` | `VerifiedSupport` | Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count. | Preserves exact input depth and channel count (CV_64FC4). | Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Signed integer bit depths (CV_8S, CV_16S, CV_32S) are not admitted; FrameAveraging supports CV_8U, CV_16U, finite CV_32F, and finite CV_64F. | `Rejected` | `VerifiedRejection` | None | Rejected before temporal sliding-window state access. | Rejected before execution. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout; FrameAveraging requires 1-channel, 3-channel, or 4-channel images. | `Rejected` | `VerifiedRejection` | None | Rejected before temporal sliding-window state access. | Rejected before execution. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `FrameCount` | - | `FRAME_AVERAGING_OUTPUT` |
| `Image` | - | `FRAME_AVERAGING_OUTPUT` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`93B4034A29D657BA977D1FF66D1AB2EB884371576C5FF572D4FF73D53D6AB6E4`
- `source:ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs`
- `type:ClearVision.Product.Infrastructure.Operators.FrameAveragingCore`
- `type:ClearVision.Product.Infrastructure.Operators.FrameAveragingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.FrameAveragingWindowStore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C×N)，N 为当前滑动窗口缓存帧数（1~64） |
| 典型耗时 (Typical Latency) | 常规分辨率图像多帧窗口快照时域融合耗时通常在数毫秒级；大帧数下随缓存帧数 N 线性增长 |
| 内存特征 (Memory Profile) | O(N×W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机与被测工件静止状态下的弱光高感光度传感器热噪声无损抑制（信噪比约提升 √N 倍）
- 适合 (Suitable)：固定机位连续采集中利用时域中值融合剔除飞虫、粉尘掠过或偶发频闪等瞬态异常干扰
- 不适合 (Not Suitable)：流水线高速运动目标在线检测（多帧时域叠加会产生严重运动拖影与轮廓重影）
- 不适合 (Not Suitable)：单次孤立拍照且无连续历史帧输入的静态单张离线图片处理（N=1 时退化为原图克隆）

## 已知限制 / Known Limitations
1. 合法输入图像分辨率、通道数或位深发生改变时会自动清空已有历史帧缓存重新累积；超过 30 分钟未访问的窗口状态会被定时回收
2. 仅准入 CV_8U、CV_16U、有限 CV_32F 和有限 CV_64F 的 1/3/4 通道图像（拒绝 2 通道图像、有符号整数位深及含 NaN/Infinity 的浮点帧）
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
