# 双目标定 / StereoCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `StereoCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.StereoCalibration` |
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
该算子用于标定双目相机并生成极线校正映射。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双目立体相机内外参联合标定与 Bouguet 极线校正` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持单对图像角点预览与双文件夹批量配对标定；文件夹模式下先分别标定左右单目内参，再联合优化求解双目旋转矩阵 R、平移向量 T、本质矩阵 E 与基础矩阵 F，随后调用 StereoRectify 计算极线行对齐旋转与投影矩阵并生成左右 CV_32F 重映射表，经双目 RMS<=0.35px、单目均值<=0.35px、单视图<=0.60px 与极线误差<=0.75px 门禁评估后输出 StereoRig 类型 CalibrationBundleV2。
- 先校验必填输入：`LeftImage`、`RightImage`；缺失时通常返回失败结果。
- 参数解析覆盖 11 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.FindChessboardCorners / Cv2.FindCirclesGrid -> Cv2.CalibrateCamera -> Cv2.StereoCalibrate -> Cv2.StereoRectify -> Cv2.InitUndistortRectifyMap`
- `Cv2.FindChessboardCorners`
- `Cv2.FindCirclesGrid`
- `Cv2.CalibrateCamera`
- `Cv2.StereoCalibrate`
- `Cv2.StereoRectify`
- `Cv2.InitUndistortRectifyMap`
- `Cv2.CornerSubPix`
- `Cv2.ImRead`
- `Cv2.SolvePnP`
- `Cv2.ProjectPoints`
- `Cv2.UndistortPoints`
- `Cv2.Remap`
- `Cv2.CvtColor`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `PatternType` | 标定板类型 | `enum` | Chessboard | Chessboard/棋盘格；CircleGrid/对称圆点阵 | Yes | 双目标定板图案类型：支持标准黑白棋盘格与对称圆点网格。 |
| `BoardWidth` | 标定板宽度 | `int` | 9 | [2, 30] | Yes | 标定板水平方向的内角点数（棋盘格）或每行圆点列数（圆点阵），取值范围 2~30。 |
| `BoardHeight` | 标定板高度 | `int` | 6 | [2, 30] | Yes | 标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。 |
| `SquareSize` | 方格尺寸（mm） | `double` | 25 | [0.1, 1000] | Yes | 相邻内角点或圆心之间的实际物理间距（单位：mm，范围 0.1~1000.0），直接决定双目基线平移向量 T 的物理尺度。 |
| `Mode` | 模式 | `enum` | SinglePair | SinglePair/单对预览；FolderCalibration/文件夹标定 | Yes | 运行模式：SinglePair 仅验证单对左右图像角点同步检出；FolderCalibration 读取左右目录配对图像求解完整双目标定。 |
| `LeftImageFolder` | 左图像文件夹 | `string` | "" | - | No | FolderCalibration 模式下存放左相机同步采集标定图像的本地文件夹路径。 |
| `RightImageFolder` | 右图像文件夹 | `string` | "" | - | No | FolderCalibration 模式下存放右相机同步采集标定图像的本地文件夹路径（需与左目录图像一一配对）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | No | 可选的双目标定资产唯一标识字符串，用于生成候选资产标记与内容哈希。 |
| `MinValidPairs` | 最少有效对数 | `int` | 12 | [3, 100] | Yes | 文件夹双目标定要求左右同时成功检出角点的最少有效图像对数（3~100，默认 12 对）。 |
| `ZeroDisparity` | 零视差 | `bool` | false | - | Yes | 极线校正时是否启用 CALIB_ZERO_DISPARITY 使左右校正后图像的主点（cx, cy）处于相同像素坐标。 |
| `Alpha` | Alpha（0=裁剪，1=保留） | `double` | 0 | [-1, 1] | Yes | 立体校正自由缩放系数（-1.0~1.0）：0.0 裁剪至仅保留有效像素无黑边，1.0 保留全部原始像素，-1.0 使用默认缩放。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `LeftImage` | 左目图像 | `Image` | Yes | SinglePair 单对预览模式下的左相机输入图像（分辨率须与右目图像完全一致）。 |
| `RightImage` | 右目图像 | `Image` | Yes | SinglePair 单对预览模式下的右相机输入图像（分辨率须与左目图像完全一致）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 左右相机并排拼接的角点检出预览或叠加了水平极线对齐参考线的立体校正可视化图像。 |
| `CalibrationData` | 双目标定数据 | `String` | StereoRig 类型的 CalibrationBundleV2 JSON 字符串，包含左右内参、外参 R/T、本质/基础矩阵、重投影矩阵 Q 及质量诊断。 |
| `LeftMap1` | 左目校正映射表1 | `Any` | 左相机立体极线校正 X 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。 |
| `LeftMap2` | 左目校正映射表2 | `Any` | 左相机立体极线校正 Y 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。 |
| `RightMap1` | 右目校正映射表1 | `Any` | 右相机立体极线校正 X 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。 |
| `RightMap2` | 右目校正映射表2 | `Any` | 右相机立体极线校正 Y 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的双目标定资产标识符，用于工程级双目标定资产管理。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否具备非空资产 ID 与有效双目标定数据，可归档为候选标定资产。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | 双目 CalibrationData JSON 内容的 SHA-256 哈希摘要。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `LeftImageFolder` | optional; ALL(Mode == FolderCalibration) | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `STEREO_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `MinValidPairs` | metadata; - | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `STEREO_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |
| `RightImageFolder` | optional; ALL(Mode == FolderCalibration) | visible: -; hidden: ALL(Mode != FolderCalibration) | enabled: -; disabled: ALL(Mode != FolderCalibration) | ALL(Mode != FolderCalibration) | - | - | `STEREO_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `LeftImage` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F depths for 1, 3, and 4 channels on both LeftImage and RightImage. | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `RightImage` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F depths for 1, 3, and 4 channels on both LeftImage and RightImage. | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `LeftImage` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Depth-safe conversion (Cv2.Split + BT.601 for 16S/64F) normalizes 1/3/4-channel stereo inputs to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `LeftImage` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Depth-safe conversion (Cv2.Split + BT.601 for 16S/64F) normalizes 1/3/4-channel stereo inputs to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `LeftImage` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Stereo calibration does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `LeftImage` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for stereo calibration. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `RightImage` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Depth-safe conversion (Cv2.Split + BT.601 for 16S/64F) normalizes 1/3/4-channel stereo inputs to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `RightImage` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Depth-safe conversion (Cv2.Split + BT.601 for 16S/64F) normalizes 1/3/4-channel stereo inputs to CV_8UC1 for corner detection. | `Allowed` | `VerifiedSupport` | None | Convert stereo preview/calibration visualization canvas to CV_8UC3 while preserving input resolution. | Normalize non-8U luminance range safely without overflow for corner detection; reject NaN/Infinity on floating inputs. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `RightImage` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Stereo calibration does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `RightImage` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for stereo calibration. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`898D43E24C04F43E2DE2229F697024E83BB7187D1589FE3B06F6865D14DD5E74`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Helpers`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.StereoCalibrationCore`
- `type:ClearVision.Product.Infrastructure.Operators.StereoCalibrationImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Accepted` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `CameraMatrixLeft` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `CameraMatrixRight` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `DistCoeffsLeft` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `DistCoeffsRight` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EpipolarError` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `EssentialMatrix` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FailedPairs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Found` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FundamentalMatrix` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `LeftCornerCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `LeftRectifiedRoi` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `MaxPerViewError` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MaxPerViewErrorLeft` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MaxPerViewErrorRight` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ReprojectionErrorLeft` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ReprojectionErrorRight` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ReprojectionErrorStereo` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `RightCornerCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `RightRectifiedRoi` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `RotationMatrix` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TotalPairs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TranslationVector` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ValidPairs` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单对预览 O(W*H)；文件夹标定 O(N*W*H + K*M^2)，N 为左右图像对数，M 为总对应角点数 |
| 典型耗时 (Typical Latency) | 单对预览约 30~120 ms；15 对 200 万像素双目文件夹完整标定与极线映射生成约 1.0~4.0 s |
| 内存特征 (Memory Profile) | O(W*H + N*P)（包含 4 张立体校正 float32 映射表内存开销） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 15 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：双目立体视觉三维重建、视差深度计算（SGBM/BM）前的左右相机内外参联合标定与极线行对齐映射表生成。
- 适合 (Suitable)：SinglePair 单对模式下在线验证左右相机公共视场内的标定板同步检出效果。
- 不适合 (Not Suitable)：左右相机分辨率不一致或公共重叠视场过小导致无法同时完整观测标定板的双相机系统。
- 不适合 (Not Suitable)：超广角鱼眼双目系统（本算子基于标准针孔畸变模型，不支持 Kannala-Brandt 鱼眼立体校正）。

## 已知限制 / Known Limitations
1. SinglePair 模式仅输出预览包（Accepted=false）且不生成立体校正映射表，正式标定须使用 FolderCalibration 模式。
2. 左右文件夹图像必须满足稳定文件名配对且所有图像对宽高分辨率完全一致。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
