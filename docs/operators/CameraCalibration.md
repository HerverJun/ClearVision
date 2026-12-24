# 相机标定 / CameraCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CameraCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.CameraCalibration` |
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
该算子用于根据棋盘格或圆点阵图像标定相机内参与畸变，支持 SB 扇区检测、迭代 MAD 离群剔除与覆盖率健康度诊断。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `张正友平面标定法（融合 SB 扇区检测、自适应畸变阶数与迭代 MAD 离群剔除）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持棋盘格（优先 SB 扇区亚像素检测并支持自适应窗口传统回退）、对称与非对称圆点阵；文件夹标定模式要求至少 12 张同分辨率有效样本，结合视场覆盖度与板倾角健康度动态优选畸变模型（防止边缘覆盖不足时 k3 过拟合翘尾），经最多 4 轮迭代 MAD 离群视图剔除与重标定后，按均值<=0.35px、最大<=0.60px 及可选健康度门禁输出 CalibrationBundleV2。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.FindChessboardCornersSB / Cv2.FindCirclesGrid -> Cv2.CornerSubPix -> Cv2.CalibrateCamera`
- `Cv2.FindChessboardCornersSB`
- `Cv2.FindCirclesGrid`
- `Cv2.CornerSubPix`
- `Cv2.CalibrateCamera`
- `Cv2.ImRead`
- `Cv2.FindChessboardCorners`
- `Cv2.ProjectPoints`
- `Cv2.CheckRange`
- `Cv2.MinMaxLoc`
- `Cv2.CvtColor`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.Compare`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `PatternType` | 标定板类型 | `enum` | Chessboard | Chessboard/棋盘格；CircleGrid/对称圆点阵；AsymmetricCircleGrid/非对称圆点阵 | Yes | 标定板图案类型：支持标准黑白棋盘格、对称圆点网格与非对称交错圆点网格。 |
| `BoardWidth` | 标定板宽度 | `int` | 9 | [2, 30] | Yes | 标定板水平方向的内角点数（棋盘格）或每行圆心列数（圆点阵），取值范围 2~30。 |
| `BoardHeight` | 标定板高度 | `int` | 6 | [2, 30] | Yes | 标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。 |
| `SquareSize` | 方格尺寸（mm） | `double` | 25 | [0.1, 1000] | Yes | 相邻内角点或同行/同列基准圆心之间的物理间距（单位：mm，非对称圆点阵为半行距步长），范围 0.1~1000.0。 |
| `Mode` | 模式 | `enum` | SingleImage | SingleImage/单图预览；FolderCalibration/文件夹标定 | Yes | 运行模式：SingleImage 仅对输入图像做角点检出预览；FolderCalibration 扫描图像目录求解正式标定包。 |
| `DetectorMode` | Detector Mode | `enum` | Auto | Auto/自动优选；SectorBasedSB/SB扇区检测；Classic/传统亚像素 | Yes | 棋盘格角点检测策略：Auto 优先使用抗噪更强的 SB 扇区检测并支持快速传统回退；仅在棋盘格图案下生效。 |
| `DistortionProfile` | Distortion Profile | `enum` | Auto | Auto/自动防过拟合；Standard4_FixK3/四参数固定K3；Standard5/五参数标准模型；Rational8/八参数有理分式 | Yes | 畸变系数阶数配置：Auto 会根据角点视场边缘覆盖度自动锁定 K3 防止翘尾过拟合；仅文件夹标定生效。 |
| `OutlierRejectionMode` | Outlier Rejection | `enum` | IterativeMad | IterativeMad/迭代MAD稳健剔除；SinglePassLegacy/单轮均值倍率剔除 | Yes | 高重投影误差离群图像剔除算法：IterativeMad 采用最多 4 轮中位数绝对偏差稳健剔除；仅文件夹标定生效。 |
| `EnableHealthGate` | Enable Health Gate | `bool` | false | - | Yes | 是否启用几何健康度硬门禁；开启后若视场覆盖率、四角覆盖数或标定板倾斜角多样性不足则将 Accepted 置为 false。 |
| `ImageFolder` | 图像文件夹 | `string` | "" | - | No | FolderCalibration 模式下存放多姿态标定图像的本地文件夹路径（需至少包含 MinValidImages 张同分辨率有效图像）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | No | 可选的标定资产唯一标识字符串；填写后输出候选资产标记与内容哈希以支持标定资产管理。 |
| `MinValidImages` | Minimum Valid Images | `int` | 12 | [3, 1000] | Yes | 文件夹标定要求成功检出角点的最少有效图像数量（3~1000，默认 12 张）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | SingleImage 单图预览模式下的待检测标定板图像（FolderCalibration 模式下由 ImageFolder 读取样本集）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了检出角点网格、重投影误差或质量验收状态文字的可视化预览图像。 |
| `CalibrationData` | 标定数据 | `String` | 序列化后的 CameraIntrinsics 类型 CalibrationBundleV2 JSON 字符串（含相机内参矩阵、畸变系数与质量诊断明细）。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的标定资产标识符，用于工程级标定资产注册、归档与版本追踪。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否同时配置了非空 CalibrationAssetId 与有效标定内容，可作为候选标定资产归档。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | CalibrationData JSON 内容的 SHA-256 摘要哈希值，用于去畸变缓存校验与资产幂等比对。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CalibrationAssetId` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `CAMERA_CALIB_ASSET_ID_OPTIONAL` |
| `DetectorMode` | metadata; - | visible: -; hidden: ALL(PatternType != Chessboard) | enabled: -; disabled: ALL(PatternType != Chessboard) | ALL(PatternType != Chessboard) | - | - | `CAMERA_CALIB_DETECTOR_ONLY_FOR_CHESSBOARD` |
| `DistortionProfile` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `EnableHealthGate` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `ImageFolder` | optional; ALL(Mode == FolderCalibration) | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `CAMERA_CALIB_IMAGE_FOLDER_ONLY_IN_FOLDER_MODE` |
| `MinValidImages` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `OutlierRejectionMode` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via overflow-safe BT.601 grayscale conversion. | ConvertToGray8BT601 | Emit CV_8UC3 annotated visualization preview image. | Normalize admitted non-8U source numeric domains safely to CV_8UC1 with half-range overflow protection for extreme CV_64F values. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Calibration pattern detection converts 1/3/4-channel inputs to overflow-safe BT.601 8-bit grayscale (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4). | `Allowed` | `VerifiedSupport` | ConvertToGray8BT601 | Emit CV_8UC3 annotated visualization preview image. | Normalize admitted non-8U source numeric domains safely to CV_8UC1 with half-range overflow protection for extreme CV_64F values. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Calibration pattern detection converts 1/3/4-channel inputs to overflow-safe BT.601 8-bit grayscale (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4). | `Allowed` | `VerifiedSupport` | ConvertToGray8BT601 | Emit CV_8UC3 annotated visualization preview image. | Normalize admitted non-8U source numeric domains safely to CV_8UC1 with half-range overflow protection for extreme CV_64F values. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Camera calibration does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for camera calibration detection. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`78DB8ADB8FE9D361FF72850719ED13E6A9CF34603A0585964164530AB1E4B0EE`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Helpers`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.CameraCalibrationHealthEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.CameraCalibrationCore`
- `type:ClearVision.Product.Infrastructure.Operators.CameraCalibrationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Accepted` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `CornerCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `CornersCovered` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `CoverageRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DetectorUsed` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Diagnostics` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EffectiveDistortionProfile` | `Any` | 源码顶层输出字典初始化中可见字段。 |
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
| 时间复杂度 (Time Complexity) | 单图预览 O(W*H)；文件夹标定 O(N*W*H + R*K*M^2)，N 为图像数，R<=5 为重求解轮数，M 为总角点数 |
| 典型耗时 (Typical Latency) | 单图预览约 15~80 ms；20 张 200 万像素文件夹完整标定约 0.5~2.5 s |
| 内存特征 (Memory Profile) | O(W*H + N*P)，P 为单板角点数量 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工业面阵针孔相机内参矩阵与 Brown-Conrady 径向/切向畸变系数的高精度离线或产线自动标定。
- 适合 (Suitable)：单图模式下实时预览标定板角点检出数量与所用检测器类型，辅助调焦与布光。
- 不适合 (Not Suitable)：视场角超过 140° 的大广角或鱼眼镜头标定（针孔多项式模型在边缘发散，请改用 FisheyeCalibration）。
- 不适合 (Not Suitable)：有效标定图像少于 12 张或标定板仅平行于像面平移（缺乏倾斜姿态会导致焦距求解退化）。

## 已知限制 / Known Limitations
1. SingleImage 模式仅生成 TransformModel=Preview 且 Accepted=false 的诊断预览包，不可直接用于下游去畸变。
2. FolderCalibration 严格要求目录内所有可读图像分辨率完全一致且有效检出样本不少于 12 张。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
