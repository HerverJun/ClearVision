# 仿射变换 / AffineTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `AffineTransformOperator` |
| 枚举值 (Enum) | `OperatorType.AffineTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用三点或旋转-缩放-平移模式执行二维仿射变换。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维图像仿射几何变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：根据模式由纯托管核心求解三对非共线控制点的双精度 2×3 仿射矩阵或绕图像中心构建旋转缩放平移 2×3 仿射矩阵（校验有限性与行列式非奇异），随后以双线性插值与黑色常量边界执行 Cv2.WarpAffine 重采样并输出变换矩阵。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 9 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `AffineTransformCore / Cv2.WarpAffine`
- `Cv2.WarpAffine`
- `Cv2.CheckRange`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 模式 | `enum` | RotateScaleTranslate | ThreePoint/三点映射；RotateScaleTranslate/旋转缩放平移 | Yes | 仿射矩阵构建方式：ThreePoint 通过三对控制点求解，RotateScaleTranslate 绕图像中心旋转缩放并平移。 |
| `SrcPoints` | 源点集 | `string` | [[0,0],[100,0],[0,100]] | - | Yes | 三点模式下的源图像控制点 JSON 数组（支持 [[x,y],...] 或对象数组，单位 px），至少需 3 个不共线点。 |
| `DstPoints` | 目标点集 | `string` | [[0,0],[100,0],[0,100]] | - | Yes | 三点模式下的目标图像对应控制点 JSON 数组（单位 px），取前 3 个不共线点与源控制点一一对应。 |
| `Angle` | 角度 | `double` | 0 | [-3600, 3600] | Yes | 旋转缩放平移模式下绕输入图像中心逆时针旋转的角度（单位 °，范围 -3600~3600）。 |
| `Scale` | 缩放 | `double` | 1 | [0.001, 1000] | Yes | 旋转缩放平移模式下的等比例缩放因子（必须大于 0，1.0 表示保持原尺寸比例）。 |
| `TranslateX` | 平移X | `double` | 0 | [-100000, 100000] | Yes | 旋转缩放平移模式下沿水平 X 轴附加的平移量（单位 px，正值向右平移）。 |
| `TranslateY` | 平移Y | `double` | 0 | [-100000, 100000] | Yes | 旋转缩放平移模式下沿垂直 Y 轴附加的平移量（单位 px，正值向下平移）。 |
| `OutputWidth` | 输出宽度 | `int` | 0 | [0, 10000] | Yes | 输出图像目标宽度（单位 px）；设为 0 时自动沿用输入图像的宽度。 |
| `OutputHeight` | 输出高度 | `int` | 0 | [0, 10000] | Yes | 输出图像目标高度（单位 px）；设为 0 时自动沿用输入图像的高度。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行二维仿射几何变换的源图像，支持单通道灰度或多通道彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 经二维仿射重采样后的输出图像，保留输入通道数与位深，越界区域填充为黑色。 |
| `TransformMatrix` | 仿射变换矩阵 | `Any` | 实际应用的 2×3 浮点仿射变换矩阵，以 double[2][3] 二维锯齿数组形式输出。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Angle` | metadata; - | visible: -; hidden: ALL(Mode != RotateScaleTranslate) | enabled: -; disabled: ALL(Mode != RotateScaleTranslate) | ALL(Mode != RotateScaleTranslate) | - | - | `AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE` |
| `DstPoints` | metadata; ALL(Mode == ThreePoint) | visible: -; hidden: ALL(Mode != ThreePoint) | enabled: -; disabled: ALL(Mode != ThreePoint) | ALL(Mode != ThreePoint) | - | - | `AFFINE_POINTS_ONLY_IN_THREE_POINT_MODE` |
| `Scale` | metadata; - | visible: -; hidden: ALL(Mode != RotateScaleTranslate) | enabled: -; disabled: ALL(Mode != RotateScaleTranslate) | ALL(Mode != RotateScaleTranslate) | - | - | `AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE` |
| `SrcPoints` | metadata; ALL(Mode == ThreePoint) | visible: -; hidden: ALL(Mode != ThreePoint) | enabled: -; disabled: ALL(Mode != ThreePoint) | ALL(Mode != ThreePoint) | - | - | `AFFINE_POINTS_ONLY_IN_THREE_POINT_MODE` |
| `TranslateX` | metadata; - | visible: -; hidden: ALL(Mode != RotateScaleTranslate) | enabled: -; disabled: ALL(Mode != RotateScaleTranslate) | ALL(Mode != RotateScaleTranslate) | - | - | `AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE` |
| `TranslateY` | metadata; - | visible: -; hidden: ALL(Mode != RotateScaleTranslate) | enabled: -; disabled: ALL(Mode != RotateScaleTranslate) | ALL(Mode != RotateScaleTranslate) | - | - | `AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:6, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits native OpenCvSharp WarpAffine depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels. | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain without implicit depth scaling. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Cv2.WarpAffine linear interpolation does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Cv2.WarpAffine resamples 1/3/4-channel images natively while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain; out-of-bounds pixels fill with constant zero. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Cv2.WarpAffine resamples 1/3/4-channel images natively while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve the admitted source numeric domain; out-of-bounds pixels fill with constant zero. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`3044B1405F66E7652B72F20947BB3AEC5956EB9DA180233947E57EADD9BC94D1`
- `type:ClearVision.Product.Infrastructure.Operators.AffineTransformCore`
- `type:ClearVision.Product.Infrastructure.Operators.AffineTransformImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×C) |
| 典型耗时 (Typical Latency) | 耗时与输出图像分辨率成正比，常规 200 万像素图像 CPU 双线性重采样约数毫秒 |
| 内存特征 (Memory Profile) | O(W_out×H_out×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：基于定位基准点的工件平面刚性或仿射姿态摆正（平移、旋转、缩放与剪切校正）
- 适合 (Suitable)：多工位相机平行视角下的平面线性坐标对齐与图像配准预处理
- 不适合 (Not Suitable)：相机倾斜拍摄导致的近大远小梯形透视畸变（应使用透视变换算子）
- 不适合 (Not Suitable)：镜头径向/切向非线性畸变或柔性材料局部非刚性形变校正

## 已知限制 / Known Limitations
1. 重采样固定采用双线性插值（InterpolationFlags.Linear），图像边界外区域固定以黑色常量（Scalar.Black）填充
2. ThreePoint 模式仅取前 3 个控制点求解且要求三点严格不重合且不共线
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
