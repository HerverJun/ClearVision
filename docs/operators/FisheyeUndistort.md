# 鱼眼去畸变 / FisheyeUndistort

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FisheyeUndistortOperator` |
| 枚举值 (Enum) | `OperatorType.FisheyeUndistort` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用标定数据校正鱼眼镜头畸变，并支持 LUT 加速。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Kannala-Brandt 鱼眼镜头去畸变与 LUT 缓存重映射` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：校验 FisheyeIntrinsics 类型（Kannala-Brandt 四阶等距投影畸变模型）的 CalibrationBundleV2 与图像尺寸一致性，按 Balance 与缩放倍率估计新相机内参矩阵，支持通过引用计数缓存（RefCountedResourceCache）复用 LUT 映射表并以双线性插值输出透视校正图像。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`CalibrationData`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.FishEye.EstimateNewCameraMatrixForUndistortRectify -> Cv2.FishEye.InitUndistortRectifyMap -> Cv2.Remap`
- `Cv2.FishEye`
- `Cv2.Remap`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationData` | Calibration Data | `string` | "" | - | No | 内联 FisheyeIntrinsics 类型（Kannala-Brandt 模型）CalibrationBundleV2 JSON 字符串；未连接标定数据输入端口时作为回退标定源。 |
| `UseLut` | 使用LUT加速 | `bool` | true | - | Yes | 是否启用重映射查找表（LUT）内存缓存；开启后相同标定包与尺寸参数可直接复用映射矩阵以显著降低单帧耗时。 |
| `LutCacheSize` | LUT缓存大小 | `int` | 10 | [1, 100] | Yes | LUT 重映射表缓存的最大条目数（1~100），多相机或多组 Balance 参数切换时可适当调大。 |
| `Balance` | 平衡系数 | `double` | 0 | [0, 1] | Yes | 视场保留与黑边裁剪平衡系数（0.0~1.0）：0.0 裁剪全部无效黑边像素，1.0 保留全部原始鱼眼视场像素。 |
| `NewImageSizeFactor` | 新图像尺寸系数 | `double` | 1 | [0.1, 2] | Yes | 输出去畸变图像相对于输入图像宽高的缩放倍率（0.1~2.0），1.0 表示保持原分辨率输出。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待校正的原始鱼眼相机图像，其宽高必须与鱼眼标定包中的 ImageSize 完全一致。 |
| `CalibrationData` | 标定数据 | `String` | No | FisheyeIntrinsics 类型（Kannala-Brandt 模型）的 CalibrationBundleV2 JSON 字符串；未连接时回退读取同名内联参数。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 鱼眼去畸变后的主输出图像，供下游标准图像算子直接连接。 |
| `UndistortedImage` | 去畸变图像 | `Image` | 与主输出共享底层图像视图的鱼眼去畸变图像端口，便于显式语义连线。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CalibrationData` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | CalibrationData | `FISHEYE_UNDISTORT_CALIBRATION_FROM_PORT_OR_PARAM` |
| `LutCacheSize` | metadata; - | visible: -; hidden: ALL(UseLut == false) | enabled: -; disabled: ALL(UseLut == false) | ALL(UseLut == false) | - | - | `FISHEYE_UNDISTORT_CACHE_SIZE_ONLY_WHEN_LUT_ENABLED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits native OpenCvSharp Remap depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels. | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Cv2.Remap linear interpolation does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Cv2.Remap linear interpolation resamples 1/3/4-channel fisheye images natively while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Cv2.Remap linear interpolation resamples 1/3/4-channel fisheye images natively while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for fisheye undistort remap. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`225A3E4E377BF3EF38C6085E25FC7DB54DAD7D9C7BC1576B58E3770297E1340B`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Helpers`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.IntrinsicsCalibrationRuntimeFactory`
- `type:ClearVision.Product.Infrastructure.Operators.FisheyeUndistortCore`
- `type:ClearVision.Product.Infrastructure.Operators.FisheyeUndistortImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Accepted` | `Boolean` | 源码通过顶层输出字典索引赋值写入。 |
| `Applied` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `CalibrationKind` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `Diagnostics` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `DistortionModel` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Message` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `OriginalSize` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `OutputSize` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `UseLutAcceleration` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 构建鱼眼映射表 O(W_out*H_out)，LUT 命中后每帧重映射 O(W_out*H_out) |
| 典型耗时 (Typical Latency) | 约 2~6 ms（1080p 输出开启 LUT 缓存命中）；关闭 LUT 时约 8~20 ms |
| 内存特征 (Memory Profile) | O(C*W_out*H_out)，C 为 LutCacheSize 指定的缓存容量 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：广角及鱼眼工业相机（Kannala-Brandt 模型）的透视平面展开与桶形畸变校正。
- 适合 (Suitable)：需要在裁剪黑边（Balance=0）与保留完整大视场（Balance=1）之间灵活权衡的检测场景。
- 不适合 (Not Suitable)：普通针孔镜头（Brown-Conrady 畸变模型）的标定结果（请改用 Undistort）。
- 不适合 (Not Suitable)：输入图像分辨率与鱼眼标定包 ImageSize 不匹配的子区域 ROI 图像。

## 已知限制 / Known Limitations
1. 严格要求输入图像分辨率与标定包 ImageSize 一致。
2. 当视场角接近或超过 180° 且 Balance 较大时，透视投影边缘会出现剧烈拉伸伪影与黑边区域。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
