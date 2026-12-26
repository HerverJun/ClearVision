# 鱼眼标定 / FisheyeCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FisheyeCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.FisheyeCalibration` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.3.0` |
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
该算子用于使用棋盘格或圆点阵图案标定鱼眼相机内参和畸变参数，支持 SB 扇区检测、非对称圆点阵、迭代 MAD 离群剔除与覆盖率健康度诊断。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Kannala-Brandt 鱼眼相机标定（融合 SB 检测、病态视图剥离与迭代 MAD 剔除）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：针对大畸变鱼眼图像禁用基于直线假设的 FastCheck 棋盘格误筛，预过滤共线/退化平面角点视图；优先采用单应性内参初值调用 Cv2.FishEye.Calibrate 求解 Kannala-Brandt 四参数模型（k1~k4），支持自动剥离触发 CALIB_CHECK_COND 的病态样本与迭代 MAD 离群重求解，最终通过重投影误差与可选覆盖率健康度门禁输出 CalibrationBundleV2。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.FindChessboardCornersSB / Cv2.FindCirclesGrid -> Cv2.FishEye.Calibrate -> Cv2.FishEye.ProjectPoints`
- `Cv2.FindChessboardCornersSB`
- `Cv2.FindCirclesGrid`
- `Cv2.FishEye`
- `Cv2.ImRead`
- `Cv2.FindChessboardCorners`
- `Cv2.CornerSubPix`
- `Cv2.CheckRange`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.DrawChessboardCorners`
- `Cv2.Line`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `PatternType` | 标定板类型 | `enum` | Chessboard | Chessboard/棋盘格；CircleGrid/对称圆点阵；AsymmetricCircleGrid/非对称圆点阵 | Yes | 标定板图案类型：支持黑白棋盘格、对称圆点阵与非对称交错圆点阵。 |
| `BoardWidth` | 标定板宽度 | `int` | 9 | [2, 30] | Yes | 标定板水平方向的内角点数（棋盘格）或每行圆心列数（圆点阵），取值范围 2~30。 |
| `BoardHeight` | 标定板高度 | `int` | 6 | [2, 30] | Yes | 标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。 |
| `SquareSize` | 方格尺寸（mm） | `double` | 25 | [0.1, 1000] | Yes | 相邻内角点或基准圆心之间的物理尺寸间距（单位：mm），取值范围 0.1~1000.0。 |
| `Mode` | 模式 | `enum` | SingleImage | SingleImage/单图预览；FolderCalibration/文件夹标定 | Yes | 运行模式：SingleImage 仅预览单帧鱼眼角点检测结果；FolderCalibration 批量读取目录图像求解鱼眼内参。 |
| `DetectorMode` | Detector Mode | `enum` | Auto | Auto/自动优选；SectorBasedSB/SB扇区检测；Classic/传统亚像素 | Yes | 棋盘格角点检测器：Auto 优先使用 SB 扇区算法并在回退时禁用直线 FastCheck 以保护鱼眼边缘弯曲板。 |
| `OutlierRejectionMode` | Outlier Rejection | `enum` | IterativeMad | IterativeMad/迭代MAD稳健剔除；SinglePassLegacy/单轮均值倍率剔除 | Yes | 离群样本视图剔除模式：IterativeMad 基于每视图重投影误差的中位数绝对偏差多轮稳健剔除异常图。 |
| `EnableHealthGate` | Enable Health Gate | `bool` | false | - | Yes | 是否启用视场覆盖率与板倾角健康度硬门禁；启用后覆盖不足时即使重投影误差达标也会将 Accepted 置为 false。 |
| `ImageFolder` | 图像文件夹 | `string` | "" | - | No | FolderCalibration 模式下存放鱼眼标定图像的文件夹路径（需至少包含 12 张同尺寸有效样本）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | No | 可选的鱼眼标定资产唯一标识字符串，用于生成资产候选标记与哈希追踪。 |
| `RecomputeExtrinsic` | 重新计算外参 | `bool` | true | - | Yes | 是否在每次鱼眼内参优化迭代后重新计算各视图外参（CALIB_RECOMPUTE_EXTRINSIC），建议保持开启以提升收敛精度。 |
| `CheckConditions` | 检查条件 | `bool` | true | - | Yes | 是否启用雅可比条件数检查（CALIB_CHECK_COND），用于自动识别并剥离导致数值发散的病态姿态视图。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | SingleImage 单图预览模式下的待检测鱼眼标定板图像（FolderCalibration 模式下从 ImageFolder 读取图像集）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加了检出角点连线、重投影误差与质量门禁判定结果的可视化图像。 |
| `CalibrationData` | 标定数据 | `String` | 序列化后的 FisheyeIntrinsics 类型（Kannala-Brandt 模型）CalibrationBundleV2 JSON 字符串。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的标定资产标识符，用于工程级鱼眼标定资产归档与追踪。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否具备非空资产 ID 与有效标定负载，可注册为候选标定资产。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | CalibrationData JSON 文本的 SHA-256 内容哈希值，供下游 LUT 缓存键与资产版本校验使用。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CheckConditions` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `DetectorMode` | metadata; - | visible: -; hidden: ALL(PatternType != Chessboard) | enabled: -; disabled: ALL(PatternType != Chessboard) | ALL(PatternType != Chessboard) | - | - | `FISHEYE_CALIB_DETECTOR_ONLY_FOR_CHESSBOARD` |
| `EnableHealthGate` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `ImageFolder` | optional; ALL(Mode == FolderCalibration) | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `FISHEYE_CALIB_IMAGE_FOLDER_ONLY_IN_FOLDER_MODE` |
| `OutlierRejectionMode` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `RecomputeExtrinsic` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F depths for 1, 3, and 4 channels with overflow-safe conversion to CV_8UC1 detection gray and CV_8UC3 preview output. | ConvertToGray8AndBgr8Visualization | Always output CV_8UC3 visualization image. | Normalize admitted non-8-bit images with overflow-safe min-max scaling; reject NaN/Infinity for floating inputs. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Admits 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F; multi-channel CV_16S and CV_64F use overflow-safe BT.601 split conversion to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | ConvertToGray8AndBgr8Visualization | Always output CV_8UC3 visualization image with detected corners and diagnostics. | Normalize non-8-bit depths to CV_8UC1 using overflow-safe scaling prior to chessboard/circle-grid detection; reject non-finite floating inputs. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Admits 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F; multi-channel CV_16S and CV_64F use overflow-safe BT.601 split conversion to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | ConvertToGray8AndBgr8Visualization | Always output CV_8UC3 visualization image with detected corners and diagnostics. | Normalize non-8-bit depths to CV_8UC1 using overflow-safe scaling prior to chessboard/circle-grid detection; reject non-finite floating inputs. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Fisheye calibration does not admit CV_8S or CV_32S image depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for fisheye calibration corner detection. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`642981AA239A0C8F48EBBC35B9BFCF5F78E76DD0CF23A366925183B4B04CC659`
- `type:ClearVision.Product.Infrastructure.Calibration.CameraCalibrationHealthEvaluator`
- `type:ClearVision.Product.Infrastructure.Calibration.FisheyeCalibrationCore`
- `type:ClearVision.Product.Infrastructure.Operators.FisheyeCalibrationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.FisheyeCalibrationOperatorCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Accepted` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `CalibrationError` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `CornerCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `CornersCovered` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `CoverageRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DetectorUsed` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Diagnostics` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Found` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `HealthPassed` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `HealthWarnings` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ImageCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `MaxReprojectionError` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MaxTiltDeg` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MeanTiltDeg` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `PerViewErrors` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `RejectedDetectionCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `RejectedOutlierCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `ReprojectionError` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `TotalImages` | `Image` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单图预览 O(W*H)；文件夹标定 O(N*W*H + R*K*M^2)，N 为样本图像数，R 为病态剥离与离群重标定轮数 |
| 典型耗时 (Typical Latency) | 单图预览约 20~90 ms；20 张鱼眼样本文件夹完整标定约 0.8~3.5 s |
| 内存特征 (Memory Profile) | O(W*H + N*P)，P 为单板角点数量 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：140°~195° 大视场广角及鱼眼镜头的内参矩阵与 Kannala-Brandt 等距投影畸变参数（k1~k4）高精度标定。
- 适合 (Suitable)：单图模式下验证鱼眼边缘强桶形弯曲区域的棋盘格或圆点阵角点检出效果。
- 不适合 (Not Suitable)：窄视场常规工业镜头（鱼眼等距模型在弱畸变窄视场下雅可比条件数较差，请改用 CameraCalibration）。
- 不适合 (Not Suitable)：有效样本少于 12 张或标定板姿态过于单一导致海森矩阵病态的数据集。

## 已知限制 / Known Limitations
1. SingleImage 模式仅输出预览诊断包（Accepted=false），正式去畸变必须使用 FolderCalibration 模式生成的通过门禁标定包。
2. 要求目录内全部图像分辨率严格一致且有效非退化图像不少于 12 张。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
