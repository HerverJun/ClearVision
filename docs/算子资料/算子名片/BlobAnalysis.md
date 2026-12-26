# Blob分析 / BlobDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BlobDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.BlobAnalysis` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
| 版本 (Version) | `1.4.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于支持全局Otsu、局部动态阈值与分水岭粘连拆分的连通域检测及多维几何灰度特征过滤算子。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模式连通域特征分析与分水岭粘连拆分` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持全局 Otsu、局部动态背景差分阈值或直通二值图分割，可选形态学开运算与 HSV 环绕色相掩膜过滤；通过 8 邻域连通域或基于欧氏距离场局部峰值的分水岭算法拆分粘连目标，逐目标提取外轮廓、孔洞欧拉数、旋转最小外接矩形（OBB）矩形度、多边形修正圆度、中心矩离心率与灰度统计，并执行阈值与 AST 表达式过滤。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`SourceImage`。
- 参数解析覆盖 26 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `BlobSegmentation.ApplyOtsu / BlobAnalysisEngine.SegmentDynamicLocal -> SplitTouchingBlobsWatershed / Cv2.ConnectedComponentsWithStats -> Cv2.FindContours -> ComputeOrientedBoundingBox`
- `Cv2.ConnectedComponentsWithStats`
- `Cv2.FindContours`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.BitwiseAnd`
- `Cv2.Compare`
- `Cv2.ArcLength`
- `Cv2.ContourArea`
- `Cv2.ConvexHull`
- `Cv2.Moments`
- `Cv2.MeanStdDev`
- `Cv2.Line`
- `Cv2.Circle`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MinArea` | 最小面积 | `int` | 100 | >= 0 | Yes | 保留连通域的最小像素面积下限（像素²），小于该面积的噪点或细小斑块将被剔除。 |
| `MaxArea` | 最大面积 | `int` | 100000 | >= 0 | Yes | 保留连通域的最大像素面积上限（像素²，必须大于最小面积），超过该面积的大块背景或干扰区将被过滤。 |
| `Color` | 目标颜色 | `enum` | White | White/白色；Black/黑色 | Yes | 待提取目标相对于背景的明暗极性：白色提取高亮前景斑块，黑色提取暗色缺陷或字符。 |
| `SegmentationMode` | 分割模式 | `enum` | Otsu | Otsu/全局Otsu；DynamicLocal/局部动态阈值；DirectBinary/直通二值图 | Yes | Otsu 兼容默认全局分割；DynamicLocal 采用局部背景差分应对光照不均与良品误报；DirectBinary 直通上游已二值化掩码。 |
| `BgKernelSize` | 背景核尺寸 | `int` | 51 | [3, 511] | Yes | 局部动态阈值估计背景的平滑窗口尺寸（像素）。 |
| `DynamicOffset` | 动态阈值偏移 | `double` | 15 | [0, 255] | Yes | 前景与局部平滑背景的最小灰度温差。 |
| `MorphOpenSize` | 形态学开运算尺寸 | `int` | 0 | [0, 31] | Yes | 可选椭圆结构元开运算核尺寸（0 为关闭，>=3 剔除孤立噪点与细毛刺）。 |
| `EnableWatershedSplit` | 启用分水岭拆分 | `bool` | false | - | Yes | 基于精确欧氏距离变换与局部峰值种子的分水岭粘连目标拆分。 |
| `WatershedMinPeakDistance` | 分水岭最小峰距 | `int` | 15 | [3, 255] | Yes | 粘连目标距离场峰值种子的最小空间间隔（像素）。 |
| `WatershedDistRatio` | 分水岭峰高比例 | `double` | 0.45 | [0.05, 0.95] | Yes | 距离场峰值相对于该连通域最大内切半径的最小比例。 |
| `ExcludeBorderBlobs` | 排除触边目标 | `bool` | false | - | Yes | 剔除触碰图像四周边框的截断残缺目标。 |
| `MinCircularity` | 最小圆度 | `double` | 0 | [0, 1] | Yes | 最小圆度阈值（0~1，1 表示理想正圆），基于多边形逼近抑制锯齿后的 4π·Area/Perimeter² 计算，0 表示不限制。 |
| `MinConvexity` | 最小凸度 | `double` | 0 | [0, 1] | Yes | 最小凸度阈值（0~1），定义为轮廓面积与凸包面积之比，用于剔除边缘严重凹陷或分叉的不规则区域。 |
| `MinInertiaRatio` | 最小惯性比 | `double` | 0 | [0, 1] | Yes | 最小惯性比阈值（0~1），由二阶中心矩主轴特征值之比 λ2/λ1 计算，越接近 1 越趋近各向同性圆形，越接近 0 越细长。 |
| `MinRectangularity` | 最小矩形度 | `double` | 0 | [0, 1] | Yes | 最小轴对齐矩形度阈值（0~1），定义为轮廓面积与水平外接矩形面积之比，适合筛选无旋转的矩形目标。 |
| `MinOrientedRectangularity` | 最小旋转矩形度 | `double` | 0 | [0, 1] | Yes | 基于最小面积外接矩形（OBB）的旋转不变矩形度下限。 |
| `MinEccentricity` | 最小离心率 | `double` | 0 | [0, 1] | Yes | 最小离心率阈值（0~1），定义为 sqrt(1 - 惯性比)，数值越大目标越狭长，适合筛选划痕或条状目标。 |
| `OutputDetailedFeatures` | 输出详细特征 | `bool` | false | - | Yes | 是否填充 BlobFeatures 详细特征端口输出（关闭时输出空列表以节省字典分配开销，开启时附带顶层特征与 Features 嵌套字典）。 |
| `FeatureFilter` | 特征过滤表达式 | `string` | "" | - | No | 可选。支持 Area、ContourArea、Perimeter、Circularity、Convexity、Rectangularity、OrientedRectangularity、Angle、AspectRatio、MajorAxisLength、MinorAxisLength、Eccentricity、EulerNumber、MeanGray、GrayDeviation、Width、Height、X、Y、CenterX、CenterY、InertiaRatio、ConvexHullArea、HoleCount；示例：Area >= 100 && Circularity >= 0.8。留空不过滤。 |
| `EnableColorFilter` | 启用颜色过滤 | `bool` | false | - | Yes | 启用HSV颜色范围预过滤 |
| `HueLow` | 色相下限 | `int` | 0 | [0, 180] | Yes | HSV 颜色预过滤的色相下限（0~180 对应 0°~360°；当色相下限大于上限时自动启用跨 0° 环绕区间匹配如红色）。 |
| `HueHigh` | 色相上限 | `int` | 180 | [0, 180] | Yes | HSV 颜色预过滤的色相上限（0~180 对应 0°~360°，内部钳位至 0~179；小于下限时匹配首尾两段色相并集）。 |
| `SatLow` | 饱和度下限 | `int` | 50 | [0, 255] | Yes | HSV 颜色预过滤的饱和度下限（0~255），提高该值可排除接近灰白的无彩色背景像素。 |
| `SatHigh` | 饱和度上限 | `int` | 255 | [0, 255] | Yes | HSV 颜色预过滤的饱和度上限（0~255），用于限定目标颜色的鲜艳度上限。 |
| `ValLow` | 明度下限 | `int` | 50 | [0, 255] | Yes | HSV 颜色预过滤的明度下限（0~255），提高该值可剔除过暗阴影像素。 |
| `ValHigh` | 明度上限 | `int` | 255 | [0, 255] | Yes | HSV 颜色预过滤的明度上限（0~255），降低该值可抑制镜面高光过曝像素。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 二值图像 | `Image` | Yes | 用于连通域分析的二值图或可自动阈值化的灰度图。 |
| `SourceImage` | 参考图像 | `Image` | No | 可选，作为标注底图，启用 HSV 颜色过滤时也作为颜色来源。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 标记图像 | `Image` | 绘制 Blob 边界与中心点的可视化图像。 |
| `Blobs` | Blob结果列表 | `BlobList` | 兼容旧流程端口名的 Blob 结果字典列表，包含边界框、中心、面积及常用度量；不是 Contour 或 Region。 |
| `BlobFeatures` | Blob详细特征 | `BlobFeatureList` | 稳定输出的 Blob 详细特征列表：关闭详细特征时为空列表；开启时 Area、Circularity、CenterX 等旧字段保留在条目顶层，并提供 Features 嵌套别名。不是轮廓或像素区域。 |
| `BlobCount` | Blob数量 | `Integer` | 通过面积、形状与可选特征过滤后的 Blob 数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `BgKernelSize` | metadata; - | visible: -; hidden: ALL(SegmentationMode != DynamicLocal) | enabled: -; disabled: ALL(SegmentationMode != DynamicLocal) | ALL(SegmentationMode != DynamicLocal) | - | - | `BLOB_DYNAMIC_ONLY_IN_DYNAMIC_MODE` |
| `DynamicOffset` | metadata; - | visible: -; hidden: ALL(SegmentationMode != DynamicLocal) | enabled: -; disabled: ALL(SegmentationMode != DynamicLocal) | ALL(SegmentationMode != DynamicLocal) | - | - | `BLOB_DYNAMIC_ONLY_IN_DYNAMIC_MODE` |
| `FeatureFilter` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `BLOB_FEATURE_FILTER_OPTIONAL` |
| `HueHigh` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `HueLow` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `SatHigh` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `SatLow` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `ValHigh` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `ValLow` | metadata; - | visible: -; hidden: ALL(EnableColorFilter == false) | enabled: -; disabled: ALL(EnableColorFilter == false) | ALL(EnableColorFilter == false) | - | - | `BLOB_HSV_ONLY_WITH_COLOR_FILTER` |
| `WatershedDistRatio` | metadata; - | visible: -; hidden: ALL(EnableWatershedSplit == false) | enabled: -; disabled: ALL(EnableWatershedSplit == false) | ALL(EnableWatershedSplit == false) | - | - | `BLOB_WATERSHED_ONLY_WHEN_ENABLED` |
| `WatershedMinPeakDistance` | metadata; - | visible: -; hidden: ALL(EnableWatershedSplit == false) | enabled: -; disabled: ALL(EnableWatershedSplit == false) | ALL(EnableWatershedSplit == false) | - | - | `BLOB_WATERSHED_ONLY_WHEN_ENABLED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs on Image and SourceImage ports. | Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F C3/C4) and explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation and visualization. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `SourceImage` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs on Image and SourceImage ports. | Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F C3/C4) and explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation and visualization. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_16SC1 | CV_16S 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16SC3 | CV_16S 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16SC4 | CV_16S 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC1 | CV_16U 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC3 | CV_16U 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC4 | CV_16U 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC1 | CV_8U 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedSupport` | Direct CV_8UC1 segmentation input; visualization canvas promoted to CV_8UC3. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC3 | CV_8U 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale for Otsu/DynamicLocal/DirectBinary segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC4 | CV_8U 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale for Otsu/DynamicLocal/DirectBinary segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC1 | Finite CV_32F 1-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC3 | Finite CV_32F 3-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC4 | Finite CV_32F 4-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC1 | Finite CV_64F 1-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC3 | Finite CV_64F 3-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC4 | Finite CV_64F 4-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for blob analysis and BGR visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for blob analysis and BGR visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16SC1 | CV_16S 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16SC3 | CV_16S 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16SC4 | CV_16S 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16UC1 | CV_16U 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16UC3 | CV_16U 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_16UC4 | CV_16U 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_8UC1 | CV_8U 1-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedSupport` | Direct CV_8UC1 segmentation input; visualization canvas promoted to CV_8UC3. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_8UC3 | CV_8U 3-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale for Otsu/DynamicLocal/DirectBinary segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_8UC4 | CV_8U 4-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale for Otsu/DynamicLocal/DirectBinary segmentation; EnableColorFilter requires 8-bit 3/4-channel color image. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_32FC1 | Finite CV_32F 1-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_32FC3 | Finite CV_32F 3-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_32FC4 | Finite CV_32F 4-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_64FC1 | Finite CV_64F 1-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_64FC3 | Finite CV_64F 3-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_64FC4 | Finite CV_64F 4-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input. | Visualization output Image is always CV_8UC3. | 8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for blob analysis and BGR visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `SourceImage` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for blob analysis and BGR visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`435CCC21921D66006748CBD298374DD2FEB5B9E50362B0A510FBE0C9D76A811C`
- `type:ClearVision.Product.Infrastructure.Operators.BlobAnalysisEngine`
- `type:ClearVision.Product.Infrastructure.Operators.BlobDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.BlobDetectionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.BlobSegmentation`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + K*P)（K 为候选连通域数，P 为单目标轮廓及 ROI 像素规模） |
| 典型耗时 (Typical Latency) | 1080p 图像常规模式约 3~12 ms；开启局部动态阈值或分水岭粘连拆分时约 8~25 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：表面斑点、脏污、孔洞、颗粒计数及基于面积、圆度、旋转不变矩形度（OBB）与灰度均值的多维缺陷筛选。
- 适合 (Suitable)：光照渐变不均场景下的局部动态阈值缺陷提取，以及轻微粘连颗粒的分水岭自动拆分计量。
- 不适合 (Not Suitable)：严重重叠遮挡且无明显距离场双峰内切半径差异的粘连目标分离（应改用实例分割模型）。
- 不适合 (Not Suitable)：仅需亚像素级几何边缘定位而无需闭合区域的精密尺寸测量（应改用亚像素边缘或卡尺算子）。

## 已知限制 / Known Limitations
1. HSV 颜色过滤仅支持 8 位三通道或四通道彩色主图/同尺寸参考图。
2. 输出 Blobs 与 BlobFeatures 为特征字典集合，不可直接作为 Region 或轮廓点集接入区域布尔算子。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.4.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
