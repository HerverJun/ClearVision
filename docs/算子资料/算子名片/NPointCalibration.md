# N点标定 / NPointCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `NPointCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.NPointCalibration` |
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
该算子用于基于全部点对鲁棒估计仿射或单应性标定模型。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 RANSAC / 直接最小二乘与射影几何校验的二维 N 点仿射/透视标定` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 InvariantCulture 解析点对与标定参数（支持 Enabled 开关过滤与条件参数隔离），校验源点与目标点非共线及四点射影一般位置（General Position）；委托 NPointCalibrationSolver 统一求解 Affine（2x3，Kahan 奇异值条件数门禁）或 Perspective（3x3，Hartley 归一化条件数与视平线手性门禁），一致输出内点与全样本 RMS/Mean/Max 重投影误差、PlanarTransform2D 类型 CalibrationBundleV2，并在可选 8U/16U/32F 1/3/4 通道参考图上安全裁剪叠加标定点与重投影残差。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`。
- 参数解析覆盖 11 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `NPointCalibrationCore -> NPointCalibrationSolver.Solve -> OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `NPointCalibrationSolver.Solve`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationMode` | 标定模式 | `enum` | Affine | Affine/仿射变换；Perspective/透视单应变换 | Yes | 二维变换模型：Affine 求解 6 自由度仿射矩阵（需>=3个非共线点，适合相机正视平面）；Perspective 求解 8 自由度单应矩阵（需>=4个射影一般位置点，适合倾斜视角）。 |
| `PointPairs` | 点对 | `string` | "" | - | Yes | 图像像素与物理世界坐标点对集合（JSON 数组，支持 ImageX/ImageY/WorldX/WorldY、ImagePoint/WorldPoint 或 PixelX/PixelY/PhysicalX/PhysicalY 字段及 Enabled 开关）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | No | 可选的标定资产唯一标识字符串，用于输出候选资产标记与内容哈希。 |
| `UseRansac` | Use RANSAC | `bool` | true | - | Yes | 是否启用 RANSAC 鲁棒离群点剔除；开启（默认）时自动筛除粗差并重拟合内点，关闭时采用全部有效点直接拟合。 |
| `RansacReprojectionThreshold` | RANSAC Reprojection Threshold | `double` | 3 | [1E-06, 100000] | Yes | RANSAC 内点判定的最大重投影残差阈值（单位与 CalibrationUnit 一致，默认 3.0 mm），超出该阈值的点对视为离群点。 |
| `RansacMaxIterations` | RANSAC Max Iterations | `int` | 3000 | [1, 100000] | Yes | RANSAC 随机采样一致性搜索的最大迭代次数上限（1~100000，默认 3000）。 |
| `RansacConfidence` | RANSAC Confidence | `double` | 0.995 | [0.001, 0.999999] | Yes | RANSAC 期望采样到全内点子集的置信度概率（0.001~0.999999，默认 0.995）。 |
| `MaxAcceptedReprojectionError` | Max Accepted Reprojection Error | `double` | 3 | [0, 100000] | Yes | 标定质量验收门禁允许的最大内点重投影误差上限（单位同 CalibrationUnit，默认 3.0）；超过则 Accepted 置为 false。 |
| `MinInlierCount` | Minimum Inlier Count | `int` | 0 | [0, 1000000] | Yes | 质量验收要求的最少内点数量；设为 0 时自动采用当前模型的最小几何点数（仿射 3 点，透视 4 点）。 |
| `MinInlierRatio` | Minimum Inlier Ratio | `double` | 0.5 | [0, 1] | Yes | 质量验收要求的最小内点占总有效点对比例（0.0~1.0，默认 0.5）；低于该比例时拒绝通过门禁。 |
| `CalibrationUnit` | Calibration Unit | `string` | mm | - | Yes | 目标世界坐标系的物理长度单位符号（默认 mm），写入 CalibrationBundleV2 供下游坐标转换统一量纲契约。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选参考图像（支持 CV_8U/CV_16U/CV_32F × 1/3/4 通道）；连入时将安全归一化为 CV_8UC3 画布并叠加绘制内点/离群标定点、序号与重投影残差。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | PlanarTransform2D 类型（Affine 或 Homography 模型）的 CalibrationBundleV2 JSON 字符串。 |
| `ReprojectionError` | 重投影误差 | `Float` | 主重投影误差指标（等同于内点平均重投影误差，单位由 CalibrationUnit 指定，默认 mm）。 |
| `RmsReprojectionError` | 均方根重投影误差 | `Float` | 当前统计口径（Inlier 内点集）下的物理重投影均方根误差（RMS）。 |
| `MeanReprojectionError` | 平均重投影误差 | `Float` | 当前统计口径（Inlier 内点集）下的平均物理重投影误差。 |
| `MaxReprojectionError` | 最大重投影误差 | `Float` | 当前统计口径（Inlier 内点集）下的最大单点物理重投影误差。 |
| `InlierMeanReprojectionError` | 内点平均误差 | `Float` | 保留内点样本在目标物理坐标系下的平均重投影残差。 |
| `InlierRmsReprojectionError` | 内点均方根误差 | `Float` | 保留内点样本在目标物理坐标系下的均方根重投影残差（RMS）。 |
| `InlierMaxReprojectionError` | 内点最大误差 | `Float` | 保留内点样本在目标物理坐标系下的最大单点重投影残差。 |
| `AllSampleMeanReprojectionError` | 全样本平均误差 | `Float` | 包含被剔除离群点在内的全部输入有效点对的平均物理重投影误差。 |
| `AllSampleRmsReprojectionError` | 全样本均方根误差 | `Float` | 包含被剔除离群点在内的全部输入有效点对的均方根物理重投影误差（RMS）。 |
| `AllSampleMaxReprojectionError` | 全样本最大误差 | `Float` | 包含被剔除离群点在内的全部输入有效点对的最大单点物理重投影误差。 |
| `ReprojectionErrorScope` | 误差统计范围 | `String` | 主重投影误差端口所采用的样本统计范围标识（固定输出 Inlier）。 |
| `InlierCount` | 内点数量 | `Integer` | 参与最终标定模型拟合的有效内点数量。 |
| `InlierRatio` | 内点比例 | `Float` | 有效内点占全部已启用输入点对的比例（0.0~1.0）。 |
| `Accepted` | 质量达标 | `Boolean` | 标定结果是否满足最大允许重投影误差及最少内点数/内点率质量门禁。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的二维平面标定资产标识符，用于工程级标定资产归档。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否符合候选标定资产契约，可供受控工程资产归档服务消费。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | CalibrationData JSON 内容的 SHA-256 哈希摘要。 |
| `Image` | 可视化图像 | `Image` | 叠加了标定内点/离群点位置、序号与重投影误差标注的 CV_8UC3 可视化结果图像（仅在提供输入图像时输出）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CalibrationAssetId` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `NPOINT_CALIBRATION_ASSET_ID_OPTIONAL` |
| `MinInlierCount` | metadata; - | visible: -; hidden: ALL(UseRansac == false) | enabled: -; disabled: ALL(UseRansac == false) | ALL(UseRansac == false) | - | - | `NPOINT_INLIER_GATE_ONLY_WHEN_RANSAC_ENABLED` |
| `MinInlierRatio` | metadata; - | visible: -; hidden: ALL(UseRansac == false) | enabled: -; disabled: ALL(UseRansac == false) | ALL(UseRansac == false) | - | - | `NPOINT_INLIER_GATE_ONLY_WHEN_RANSAC_ENABLED` |
| `RansacConfidence` | metadata; - | visible: -; hidden: ALL(UseRansac == false) | enabled: -; disabled: ALL(UseRansac == false) | ALL(UseRansac == false) | - | - | `NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED` |
| `RansacMaxIterations` | metadata; - | visible: -; hidden: ALL(UseRansac == false) | enabled: -; disabled: ALL(UseRansac == false) | ALL(UseRansac == false) | - | - | `NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED` |
| `RansacReprojectionThreshold` | metadata; - | visible: -; hidden: ALL(UseRansac == false) | enabled: -; disabled: ALL(UseRansac == false) | ALL(UseRansac == false) | - | - | `NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for optional CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA reference images. | Explicit channel/depth normalization to CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3. | 8-bit BGR visualization canvas domain; solver geometry uses double-precision coordinates. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC3 | Optional reference image is normalized via EnsureBgr8VisualizationCanvas to CV_8UC3 for safe calibration point and reprojection residual overlay. | `Allowed` | `VerifiedSupport` | CV_8UC3 clones directly; CV_8UC1/C4 convert to BGR; CV_16U/CV_32F convert to single-channel gray, min-max scale to 8-bit, and expand to CV_8UC3. | Optional visualization Image output is always CV_8UC3; calibration solver math runs in double-precision point coordinates. | 8-bit BGR visualization canvas domain; point pair coordinates remain unscaled. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Optional reference image is normalized via EnsureBgr8VisualizationCanvas to CV_8UC3 for safe calibration point and reprojection residual overlay. | `Allowed` | `VerifiedConversion` | CV_8UC3 clones directly; CV_8UC1/C4 convert to BGR; CV_16U/CV_32F convert to single-channel gray, min-max scale to 8-bit, and expand to CV_8UC3. | Optional visualization Image output is always CV_8UC3; calibration solver math runs in double-precision point coordinates. | 8-bit BGR visualization canvas domain; point pair coordinates remain unscaled. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Optional reference image is normalized via EnsureBgr8VisualizationCanvas to CV_8UC3 for safe calibration point and reprojection residual overlay. | `Allowed` | `VerifiedConversion` | CV_8UC3 clones directly; CV_8UC1/C4 convert to BGR; CV_16U/CV_32F convert to single-channel gray, min-max scale to 8-bit, and expand to CV_8UC3. | Optional visualization Image output is always CV_8UC3; calibration solver math runs in double-precision point coordinates. | 8-bit BGR visualization canvas domain; point pair coordinates remain unscaled. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel reference image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported reference image bit depth for BGR8 calibration visualization canvas normalization. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`8B22BE5BEAA49A34D7F684A144820E04464979E4EF4522FC27AE3692339935AC`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationAssetCandidateOutput`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Helpers`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.NPointCalibrationCore`
- `type:ClearVision.Product.Infrastructure.Calibration.NPointCalibrationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Calibration.NPointCalibrationSolver`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CalibrationBundle` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InlierMask` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ReprojectionErrorUnit` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `TotalSampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | RANSAC 模式 O(I * N)；直接最小二乘模式 O(N)（无图像时）或 O(W*H + N)（连入参考图像绘制叠加时） |
| 典型耗时 (Typical Latency) | < 2 ms（常规 9 点、12 点或数十点标定求解） |
| 内存特征 (Memory Profile) | O(N)（无输入图像时）或 O(W*H + N)（传入图像归一化为 CV_8UC3 叠加绘制标定点时） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：经典九点标定、十二点标定等二维平面相机与机械手/XY 平台之间的像素到物理坐标映射标定。
- 适合 (Suitable)：相机存在明显倾斜安装角度需采用 Perspective 透视单应矩阵补偿平面透视形变的引导场景。
- 不适合 (Not Suitable)：标定点呈近似共线排列、四点单应中存在三点共线退化或集中于极小局部区域的退化点集。
- 不适合 (Not Suitable)：待测目标不在同一标定工作平面（存在显著高度 Z 变化）的三维场景。

## 已知限制 / Known Limitations
1. Affine 模式至少需要 3 对非共线有效点，Perspective 模式至少需要 4 对处于射影一般位置（存在无三点共线四元组）的有效点。
2. 本身不拟合镜头非线性径向畸变，广角或大畸变镜头需先经过 Undistort 去畸变后再提取标定点。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
