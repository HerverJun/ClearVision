# 像素世界映射 / PixelToWorldTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PixelToWorldTransformOperator` |
| 枚举值 (Enum) | `OperatorType.PixelToWorldTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于通过 CalibrationBundleV2 执行坐标转换，可使用 Transform2D 或相机射线与平面求交。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多坐标系双向像素-世界映射（支持二维平面变换与三维相机射线-平面求交）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持内联标定包或运行时标定资产解析；若标定包携带 Transform2D 则走二维平面正逆变换，若携带相机内参/外参则走三维相机视线去畸变（兼容 Brown-Conrady 与 Kannala-Brandt）与指定高度 Z 世界平面求交（或反向投影加畸变）；自动感知并传递 ROI/整图 SpatialContextV1 坐标系链、量纲换算与往返精度验证报告。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`Points`、`CalibrationData`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `SpatialCalibrationTransformService.TryTransformPlanar / Ray-Plane Intersection + BrownConrady/KannalaBrandt Undistort`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.Line`
- `Cv2.GetTextSize`
- `Cv2.PutText`
- `Cv2.UndistortPoints`
- `Cv2.FishEye`
- `Cv2.ProjectPoints`
- `MeasurementGeometryHelper.Distance`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureBgrColor`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TransformMode` | 变换模式 | `enum` | PixelToWorld | PixelToWorld/像素到世界坐标；WorldToPixel/世界到像素坐标 | Yes | 映射方向：PixelToWorld 将图像/ROI 像素坐标映射至世界物理坐标；WorldToPixel 将世界物理坐标反向投影回像素坐标。 |
| `InputFrame` | Input Frame | `enum` | Auto | Auto/自动推断；ImageFull/整图像素坐标系；RoiLocal/ROI局部坐标系；Undistorted/去畸变像素坐标系；World2D/二维世界坐标系 | Yes | 输入点所属参考坐标系：Auto 会优先根据上游点集的 SpatialContextV1 自动识别整图或 ROI 局部坐标并自动补偿偏移。 |
| `OutputFrame` | Output Frame | `enum` | Auto | Auto/自动推断；ImageFull/整图像素坐标系；RoiLocal/ROI局部坐标系；Undistorted/去畸变像素坐标系；World2D/二维世界坐标系 | Yes | 期望输出的目标参考坐标系：Auto 在正向模式下默认输出 World2D，反向模式下默认输出 ImageFull 整图像素系。 |
| `WorldPlaneZ` | 世界平面Z（mm） | `double` | 0 | - | Yes | 相机射线-平面求交路径下目标工作平面在世界坐标系中的 Z 轴高度（单位：mm，默认 0.0 即标定板基准面）。 |
| `UnitScale` | 单位比例（每单位mm） | `double` | 1 | [0.0001, 10000] | Yes | 每个标定世界坐标单位对应的毫米换算系数（mm/unit，范围 0.0001~10000.0，标定单位为 mm 时保持 1.0）。 |
| `InputPointX` | 输入点X（单点模式） | `double` | 0 | - | Yes | 未连接 Points 点集输入端口时，单点转换模式下使用的输入点 X 坐标（像素 px 或世界物理单位）。 |
| `InputPointY` | 输入点Y（单点模式） | `double` | 0 | - | Yes | 未连接 Points 点集输入端口时，单点转换模式下使用的输入点 Y 坐标（像素 px 或世界物理单位）。 |
| `CalibrationAssetId` | Runtime Calibration Asset Id | `string` | "" | - | No | 未直接传入 CalibrationData 时，从工程运行时资产库检索标定包的标定资产 ID。 |
| `CalibrationBundleId` | Runtime Calibration Bundle Id | `string` | "" | - | No | 未直接传入 CalibrationData 时，按指定标定包唯一 BundleId 精确绑定运行时标定数据。 |
| `CalibrationData` | Calibration Data | `string` | "" | - | No | 未连接 CalibrationData 输入端口时使用的内联 CalibrationBundleV2 JSON 字符串。 |
| `UseDistortion` | 使用畸变模型 | `bool` | true | - | Yes | 在三维相机射线投影/反投影路径中是否启用标定包内的镜头畸变模型（Brown-Conrady 或鱼眼 Kannala-Brandt）。 |
| `GenerateReport` | 生成精度报告 | `bool` | true | - | Yes | 是否对转换点执行正逆往返重投影自检并生成包含最大/平均往返残差的 AccuracyReport 精度报告。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选背景图像；提供时在其上绘制输入点与转换结果可视化，并读取其关联的图像空间上下文（SpatialContext）。 |
| `Points` | 输入点集 | `PointList` | No | 待转换的二维或三维点列表；未连接时自动回退使用参数 InputPointX 与 InputPointY 构成单点输入。 |
| `CalibrationData` | 标定数据 | `String` | No | 通过质量门禁的 CalibrationBundleV2 JSON 字符串；未连接时可通过运行时标定资产 ID 或内联参数解析。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 可视化图像 | `Image` | 绘制了输入坐标点与转换后坐标映射标注的可视化结果图像。 |
| `TransformedPoints` | 转换后点集 | `PointList` | 转换至目标坐标系后的输出点列表（Position 列表），同时附带更新后的 TransformedPointsSpatialContext 侧车数据。 |
| `TransformResult` | 变换详情 | `Any` | 包含实际生效的输入/输出坐标系、量纲单位、变换路径链、标定资产版本与诊断日志的结构化字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CalibrationData` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | CalibrationData | `PIXEL_TO_WORLD_CALIBRATION_DATA_SATISFIED_BY_INPUT_PORT` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Optional background Image port admits CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels and safely renders a CV_8UC3 visualization canvas. | None | Visualization output is always CV_8UC3; omitted Image falls back to a 640x480 CV_8UC3 canvas. | Floating-point inputs (CV_32F, CV_64F) reject NaN and Infinity pixels. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Optional visualization background image is safely converted to CV_8UC3 canvas before rendering markers and coordinate labels. | `Allowed` | `VerifiedSupport` | None | Visualization output is CV_8UC3 BGR canvas; input coordinate transform math is independent of image depth. | Preserve admitted source numeric domain during visualization normalization without implicit depth scaling on non-floating inputs. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Optional visualization background image is safely converted to CV_8UC3 canvas before rendering markers and coordinate labels. | `Allowed` | `VerifiedSupport` | None | Visualization output is CV_8UC3 BGR canvas; input coordinate transform math is independent of image depth. | Preserve admitted source numeric domain during visualization normalization without implicit depth scaling on non-floating inputs. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for pixel-to-world visualization canvas. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Visualization canvas conversion does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`1BD4AA3227EFAA41EAE999EA7F56C4867A5884167490CB61A011B691BAB889AA`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Calibration/SpatialContextV1.cs`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Helpers`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationPlanarTransformRuntime`
- `type:ClearVision.Product.Infrastructure.Calibration.SpatialCalibrationTransformService`
- `type:ClearVision.Product.Infrastructure.Calibration.SpatialContextV1`
- `type:ClearVision.Product.Infrastructure.Calibration.SpatialTransform2DV1`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.PixelToWorldTransformCore`
- `type:ClearVision.Product.Infrastructure.Operators.PixelToWorldTransformImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AccuracyReport` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `TransformedPlanarPoints` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TransformedPointsSpatialContext` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(M)（M 为待转换点数量，迭代反向去畸变每点固定常数次收敛）；含可视化绘制时附加 O(W*H) |
| 典型耗时 (Typical Latency) | < 1 ms（百点以内纯坐标映射与精度自检）；约 1~3 ms（含可视化图像渲染） |
| 内存特征 (Memory Profile) | O(M + W*H)（始终生成或基于输入图像克隆输出可视化图像） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 18 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：批量特征点在整图像素、ROI 局部像素、去畸变像素与二维世界平面（指定 Z 高度）之间的双向坐标转换。
- 适合 (Suitable)：串联在 ROI 裁剪算子之后，自动利用 SpatialContextV1 补偿 ROI 偏移量并输出世界物理坐标。
- 不适合 (Not Suitable)：未知目标表面高度 Z 的任意三维曲面单目深度恢复（单目射线求交必须已知目标所在平面 WorldPlaneZ）。
- 不适合 (Not Suitable)：视线方向与目标世界平面近似平行（掠射角接近 0°）的极端几何构型。

## 已知限制 / Known Limitations
1. 仅接受 Quality.Accepted 为 true 的 CalibrationBundleV2 标定包或已发布运行时标定资产。
2. 未提供输入图像时默认生成 640x480 黑色背景可视化预览图。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
