# 矩形检测 / RectangleDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RectangleDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.RectangleDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于根据轮廓检测矩形/四边形目标。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `直角约束轮廓矩形检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入统一转换并仿射量化至 8 位单通道灰度工作域，在 Canny 与闭运算闭合边缘上提取外轮廓，筛选面积与凸四顶点逼近轮廓，执行 CornerSubPix 亚像素角点细化后复验严格同向凸四边形、边长下界与四个内角相对 90° 的偏差容差，最后拟合最小外接旋转矩形并对长方形（[-90°, 90°)）与近正方形（[-45°, 45°)）连续确定性折算主方向角。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RectangleDetectionCore + OperatorImageDepthHelper + OpenCvSharp.Canny + FindContours + ApproxPolyDP + CornerSubPix + MinAreaRect`
- `Cv2.CheckRange`
- `Cv2.GaussianBlur`
- `Cv2.Canny`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.FindContours`
- `Cv2.ContourArea`
- `Cv2.ArcLength`
- `Cv2.ApproxPolyDP`
- `Cv2.IsContourConvex`
- `Cv2.MinAreaRect`
- `Cv2.Polylines`
- `Cv2.Circle`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MinArea` | 最小面积 | `int` | 100 | [0, 100000000] | Yes | 候选轮廓参与矩形筛选所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。 |
| `MaxArea` | 最大面积 | `int` | 10000000 | [0, 100000000] | Yes | 候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。 |
| `AngleTolerance` | 角度容差 | `double` | 15 | [0, 90] | Yes | 四边形每个内角相对于标准直角 90° 允许的最大角度偏差容差（0.0~90.0°）。 |
| `ApproxEpsilon` | 近似精度 | `double` | 0.02 | [0.0001, 1000] | Yes | 轮廓多边形逼近容差：<= 1.0 时为轮廓周长的比例系数，> 1.0 时为绝对像素距离（px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测矩形目标的输入图像，支持 CV_8U/CV_16U/CV_32F 位深的 1/3/4 通道图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了所有检出矩形绿色边框与红色中心圆点的 CV_8UC3 可视化图像。 |
| `Rectangles` | 矩形列表 | `Any` | 按面积降序排列的矩形字典列表，每项包含 CenterX/Y、Width/Height、Angle、NormalizedAngle、LongSide、ShortSide、Area 与 Points。 |
| `Count` | 矩形数量 | `Integer` | 通过面积、严格凸四顶点与直角容差校验的有效矩形总数量。 |
| `Center` | 中心坐标 | `Point` | 面积最大主矩形的中心像素坐标 Position(X, Y)；未检出时为 (0, 0)。 |
| `Angle` | 角度 | `Float` | 面积最大主矩形由 OpenCvSharp MinAreaRect 输出的原始旋转角（单位：°）；未检出时为 0。 |
| `Width` | 宽度 | `Float` | 面积最大主矩形由 MinAreaRect 输出的原始宽度（单位：px）；未检出时为 0。 |
| `Height` | 高度 | `Float` | 面积最大主矩形由 MinAreaRect 输出的原始高度（单位：px）；未检出时为 0。 |
| `NormalizedAngle` | 规范化角度 | `Float` | 面积最大主矩形折算至 [-90°, 90°)（近正方形折算至 [-45°, 45°)）的连续规范化旋转角度（单位：°）。 |
| `LongSide` | 长边长度 | `Float` | 面积最大主矩形的长边像素长度（单位：px）；未检出时为 0。 |
| `ShortSide` | 短边长度 | `Float` | 面积最大主矩形的短边像素长度（单位：px）；未检出时为 0。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny edge extraction and CornerSubPix. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 edge and subpixel corner working domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Input is converted to single-channel grayscale and affine-quantized to CV_8UC1 before GaussianBlur, Canny, and CornerSubPix. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is always CV_8UC3 visualization; Rectangles and scalar geometry ports are pixel-domain measurements. | 8-bit 0..255 Canny and CornerSubPix working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input is converted to single-channel grayscale and affine-quantized to CV_8UC1 before GaussianBlur, Canny, and CornerSubPix. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is always CV_8UC3 visualization; Rectangles and scalar geometry ports are pixel-domain measurements. | 8-bit 0..255 Canny and CornerSubPix working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input is converted to single-channel grayscale and affine-quantized to CV_8UC1 before GaussianBlur, Canny, and CornerSubPix. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is always CV_8UC3 visualization; Rectangles and scalar geometry ports are pixel-domain measurements. | 8-bit 0..255 Canny and CornerSubPix working domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for rectangle contour detection. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`A1658301FD1F9A501E53511287153D99703D1BFF904AB5CF7BC7D6BCEF6C575E`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.RectangleDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.RectangleDetectionImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ImageHeight` | `Integer` | 由带自定义尺寸字段名的图像输出封装附加。 |
| `ImageWidth` | `Integer` | 由带自定义尺寸字段名的图像输出封装附加。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + C*P + R)，其中 W*H 为图像像素数，C*P 为轮廓点数，R 为检出矩形角点细化开销 |
| 典型耗时 (Typical Latency) | 通常 1~8 ms（取决于图像尺寸与外轮廓数量） |
| 内存特征 (Memory Profile) | O(W*H + C)（8 位灰度工作图、边缘中间图、外轮廓集合与 CV_8UC3 可视化底图） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：盒体、芯片封装、极片、PCB 板框等近似直角矩形或正方形工件的位置、长短边与旋转角检测。
- 适合 (Suitable)：同视野多个矩形目标同时检出并按面积降序获取结构化 Rectangles 列表。
- 不适合 (Not Suitable)：严重透视倾斜导致四角偏离 90° 超过 AngleTolerance 的梯形目标（应改用四边形查找算子）。
- 不适合 (Not Suitable)：倒圆角较大或边缘局部缺损导致外轮廓不闭合、多边形顶点数不等于 4 的工件。

## 已知限制 / Known Limitations
1. 仅检索外部轮廓（RetrievalModes.External），嵌套内框不参与检测；16U/32F 图像先按每帧有效灰度范围仿射量化至 8 位后以固定 Canny 阈值 60/180 提取边缘。
2. 标量端口 Center、Angle、Width、Height、NormalizedAngle、LongSide、ShortSide 仅对应面积最大的首个矩形。
3. 长方形 NormalizedAngle 沿长边折算至 [-90°, 90°)，近正方形（长短边相对差 <= 1e-4）利用 90° 旋转对称性连续折算至 [-45°, 45°) 以消除宽高翻转跳变。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
