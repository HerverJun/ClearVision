# 算子目录 / Operator Catalog

> 生成时间 / Generated At: `2027-01-01 12:12:46 +08:00`
> 算子总数 / Total Operators: **162**

## 分类统计 / Category Summary
| 分类 ID | 分类 (Category) | 数量 (Count) | 占比 (Ratio) |
|------|------|------:|------:|
| `Acquisition` | 采集 | 1 | 0.6% |
| `ImagePreprocessing` | 图像预处理 | 28 | 17.3% |
| `SegmentationAndRegion` | 分割与区域 | 17 | 10.5% |
| `FeatureExtraction` | 特征提取 | 13 | 8.0% |
| `MatchingAndLocalization` | 匹配与定位 | 17 | 10.5% |
| `DefectDetection` | 缺陷检测 | 6 | 3.7% |
| `Measurement` | 测量 | 17 | 10.5% |
| `CalibrationAndCoordinates` | 标定与坐标 | 14 | 8.6% |
| `AiInference` | AI推理 | 4 | 2.5% |
| `PointCloud3D` | 3D点云 | 6 | 3.7% |
| `DataProcessing` | 数据处理 | 18 | 11.1% |
| `FlowControl` | 流程控制 | 8 | 4.9% |
| `Communication` | 通信 | 8 | 4.9% |
| `OutputAndAuxiliary` | 输出与辅助 | 5 | 3.1% |

## 四轴质量状态 / Four-Axis Quality State
> 四个轴必须独立解释；生命周期、测试数量或历史 A/B 分数均不能代表整体成熟度。合成或公开数据证据不会自动提升 ProductionReadiness 或 FieldValidation。
- Execution: Implemented=162
- AlgorithmQuality: PublicDatasetEvidence=1, SyntheticBenchmarkEvidence=3, Unknown=158
- ProductionReadiness: CompatibilityOnly=1, Experimental=5, Reference=1, Unknown=155
- FieldValidation: NotValidated=162

## 分类索引 / Grouped Index

### 采集 / `Acquisition` (1)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.ImageAcquisition` | 图像采集 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 6 | `1.1.0` | 多源图像采集与帧流解码 | [ImageAcquisition](./operators/ImageAcquisition.md) |

### 图像预处理 / `ImagePreprocessing` (28)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.AffineTransform` | 仿射变换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 9 | `1.1.0` | 二维图像仿射几何变换 | [AffineTransform](./operators/AffineTransform.md) |
| `OperatorType.BilateralFilter` | 双边滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 3 | `1.2.0` | 保边双边平滑滤波 | [BilateralFilter](./operators/BilateralFilter.md) |
| `OperatorType.ClaheEnhancement` | CLAHE增强 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 5 | `1.1.0` | 限制对比度自适应直方图均衡化（CLAHE） | [ClaheEnhancement](./operators/ClaheEnhancement.md) |
| `OperatorType.ColorConversion` | 颜色空间转换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 2 | `1.1.0` | 图像颜色空间映射转换 | [ColorConversion](./operators/ColorConversion.md) |
| `OperatorType.CopyMakeBorder` | 边界填充 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 6 | `1.0.0` | 图像四周边界扩充填充 | [CopyMakeBorder](./operators/CopyMakeBorder.md) |
| `OperatorType.FFT1D` | 信号/图像傅里叶变换（FFT） | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 0 | `1.1.0` | 一维信号与二维图像离散傅里叶变换（DFT） | [FFT1D](./operators/FFT1D.md) |
| `OperatorType.Filtering` | 滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 8 | `1.3.0` | 统一空域平滑滤波（高斯/均值/中值/双边） | [Filtering](./operators/Filtering.md) |
| `OperatorType.FrameAveraging` | 帧平均 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 2 | `1.0.1` | 多帧滑动窗口时域均值与中值融合 | [FrameAveraging](./operators/FrameAveraging.md) |
| `OperatorType.FrequencyFilter` | 频域滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 5 | 3 | 4 | `1.1.0` | 巴特沃斯（Butterworth）一维与二维频域滤波 | [FrequencyFilter](./operators/FrequencyFilter.md) |
| `OperatorType.HistogramEqualization` | 直方图均衡化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 4 | `1.1.0` | 全局直方图均衡化与自适应局部直方图均衡化 | [HistogramEqualization](./operators/HistogramEqualization.md) |
| `OperatorType.ImageAdd` | 图像加法 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 6 | `1.1.0` | 双图像对齐与线性加权叠加 | [ImageAdd](./operators/ImageAdd.md) |
| `OperatorType.ImageBlend` | 图像融合 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 3 | `1.0.0` | 前景背景线性透明加权融合（Alpha Blending） | [ImageBlend](./operators/ImageBlend.md) |
| `OperatorType.ImageCompose` | 图像组合 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 1 | 3 | `1.0.0` | 多图画布排版拼接与多通道合并 | [ImageCompose](./operators/ImageCompose.md) |
| `OperatorType.ImageCrop` | 图像裁剪 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 4 | `1.0.0` | 矩形感兴趣区域（ROI）边界钳位裁剪 | [ImageCrop](./operators/ImageCrop.md) |
| `OperatorType.ImageNormalize` | 图像归一化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 6 | 4 | `1.0.3` | 极值范围归一化、浮点标准分（Z-Score）与直方图归一化 | [ImageNormalize](./operators/ImageNormalize.md) |
| `OperatorType.ImageResize` | 图像缩放 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 5 | `1.0.0` | 二维图像多插值核尺寸缩放重采样 | [ImageResize](./operators/ImageResize.md) |
| `OperatorType.ImageRotate` | 图像旋转 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 5 | `1.0.0` | 二维图像任意角度旋转与外接画布自适应重采样 | [ImageRotate](./operators/ImageRotate.md) |
| `OperatorType.ImageStitching` | 图像拼接 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 3 | `1.1.0` | 基于 ORB 特征单应性配准与距离羽化/多频段金字塔融合的双图拼接 | [ImageStitching](./operators/ImageStitching.md) |
| `OperatorType.ImageSubtract` | 图像减法 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 1 | `1.0.0` | 双图像逐像素差分与差异统计 | [ImageSubtract](./operators/ImageSubtract.md) |
| `OperatorType.ImageTiling` | 图像切片 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 4 | `1.0.0` | 图像规则网格分块与重叠扩展切分 | [ImageTiling](./operators/ImageTiling.md) |
| `OperatorType.InverseFFT1D` | 信号/图像逆傅里叶变换（IFFT） | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 0 | `1.1.0` | 一维信号与二维图像逆离散傅里叶变换（IDFT） | [InverseFFT1D](./operators/InverseFFT1D.md) |
| `OperatorType.LaplacianSharpen` | 拉普拉斯锐化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 6 | 3 | `1.0.3` | 有符号浮点拉普拉斯二阶导数图像锐化 | [LaplacianSharpen](./operators/LaplacianSharpen.md) |
| `OperatorType.MeanFilter` | 均值滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 2 | `1.2.0` | 归一化方框均值平滑滤波 | [MeanFilter](./operators/MeanFilter.md) |
| `OperatorType.MedianBlur` | 中值滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 1 | `1.2.0` | 非线性顺序统计中值平滑滤波 | [MedianBlur](./operators/MedianBlur.md) |
| `OperatorType.PerspectiveTransform` | 透视变换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 2 | 20 | `1.1.0` | 四点单应性平面透视投影校正 | [PerspectiveTransform](./operators/PerspectiveTransform.md) |
| `OperatorType.PolarUnwrap` | 极坐标展开 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 8 | `1.1.0` | 圆环区域线性极坐标矩形展开 | [PolarUnwrap](./operators/PolarUnwrap.md) |
| `OperatorType.RoiManager` | ROI裁剪与掩膜 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 10 | `1.1.0` | 多形状感兴趣区域（ROI）裁剪、二值掩膜与空间坐标系传递 | [RoiManager](./operators/RoiManager.md) |
| `OperatorType.ShadingCorrection` | 光照校正 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 10 | `1.1.0` | 多模型平场照度补偿与阴影暗角校正 | [ShadingCorrection](./operators/ShadingCorrection.md) |

### 分割与区域 / `SegmentationAndRegion` (17)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.AdaptiveThreshold` | 自适应阈值 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 5 | `1.1.0` | 保精度局部邻域自适应阈值分割 | [AdaptiveThreshold](./operators/AdaptiveThreshold.md) |
| `OperatorType.BinaryImageToRegion` | 二值图转区域 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 3 | `1.2.0` | 二值掩膜转游程编码区域 | [BinaryImageToRegion](./operators/BinaryImageToRegion.md) |
| `OperatorType.BlobAnalysis` | Blob分析 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 26 | `1.4.0` | 多模式连通域特征分析与分水岭粘连拆分 | [BlobAnalysis](./operators/BlobAnalysis.md) |
| `OperatorType.DistanceTransform` | 距离变换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 4 | 8 | `1.1.0` | 二值掩膜距离变换与有符号距离场 | [DistanceTransform](./operators/DistanceTransform.md) |
| `OperatorType.MorphologicalOperation` | 形态学操作 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 7 | `1.0.0` | 多模式灰阶与二值图像形态学变换 | [MorphologicalOperation](./operators/MorphologicalOperation.md) |
| `OperatorType.Morphology` | 形态学（旧版） | `Implemented` | `Unknown` | `CompatibilityOnly` | `NotValidated` | 1 | 1 | 6 | `1.0.1` | 方形核图像形态学变换（旧版兼容） | [Morphology](./operators/Morphology.md) |
| `OperatorType.RectangleRegion` | 矩形框定义 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 0 | 1 | 4 | `1.0.2` | 参数化轴对齐矩形框构造 | [RectangleRegion](./operators/RectangleRegion.md) |
| `OperatorType.RegionClosing` | 区域闭运算 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 3 | `1.1.0` | 纯托管游程编码行区间区域形态学闭运算 | [RegionClosing](./operators/RegionClosing.md) |
| `OperatorType.RegionComplement` | 区域补集 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 3 | 2 | `1.1.0` | 纯托管有界游程编码区域补集计算 | [RegionComplement](./operators/RegionComplement.md) |
| `OperatorType.RegionDifference` | 区域差集 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 0 | `1.1.0` | 纯托管游程编码按行双指针区间差集 | [RegionDifference](./operators/RegionDifference.md) |
| `OperatorType.RegionDilation` | 区域膨胀 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 4 | `1.1.0` | 游程编码行区间归并区域膨胀 | [RegionDilation](./operators/RegionDilation.md) |
| `OperatorType.RegionErosion` | 区域腐蚀 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 4 | `1.1.0` | 纯托管游程编码行区间区域形态学腐蚀 | [RegionErosion](./operators/RegionErosion.md) |
| `OperatorType.RegionIntersection` | 区域交集 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 0 | `1.1.0` | 纯托管游程编码按行双指针线性求交 | [RegionIntersection](./operators/RegionIntersection.md) |
| `OperatorType.RegionOpening` | 区域开运算 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 3 | `1.1.0` | 纯托管游程编码行区间区域形态学开运算 | [RegionOpening](./operators/RegionOpening.md) |
| `OperatorType.RegionSkeleton` | 区域骨架化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 2 | `1.1.0` | Zhang-Suen 双步并行区域骨架细化 | [RegionSkeleton](./operators/RegionSkeleton.md) |
| `OperatorType.RegionUnion` | 区域并集 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 0 | `1.1.0` | 游程编码区域规范化双指针归并求并集 | [RegionUnion](./operators/RegionUnion.md) |
| `OperatorType.Thresholding` | 全局阈值处理 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 4 | `1.1.0` | 契约驱动多模式全局阈值分割 | [Thresholding](./operators/Thresholding.md) |

### 特征提取 / `FeatureExtraction` (13)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.BlobLabeling` | Blob分类标注 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 4 | `1.1.0` | 连通域特征区间分级与标签着色 | [BlobLabeling](./operators/BlobLabeling.md) |
| `OperatorType.CodeRecognition` | 条码识别 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 4 | 3 | `1.0.0` | 基于 ZXing 多码制灰度缓冲池条码识别 | [CodeRecognition](./operators/CodeRecognition.md) |
| `OperatorType.ColorDetection` | 颜色分析 | `Implemented` | `Unknown` | `Experimental` | `NotValidated` | 2 | 10 | 18 | `2.1.0` | 多色彩空间统计、确定性K-Means++主色与CIEDE2000色差分析 | [ColorDetection](./operators/ColorDetection.md) |
| `OperatorType.ContourDetection` | 轮廓检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 11 | `1.1.0` | 多阈值预处理与层级重映射轮廓提取 | [ContourDetection](./operators/ContourDetection.md) |
| `OperatorType.CornerDetection` | 角点检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 8 | `1.1.0` | Shi-Tomasi / Harris 角点检测与自适应安全窗口亚像素梯度正交精化 | [CornerDetection](./operators/CornerDetection.md) |
| `OperatorType.EdgeDetection` | 边缘检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 14 | `1.1.0` | 多引擎保精度梯度/过零点边缘与 ONNX 深度边缘检测 | [EdgeDetection](./operators/EdgeDetection.md) |
| `OperatorType.GlcmTexture` | GLCM纹理特征 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 6 | 9 | `1.1.0` | 量化灰度共生矩阵（GLCM）多方向纹理统计 | [GlcmTexture](./operators/GlcmTexture.md) |
| `OperatorType.HistogramAnalysis` | 直方图分析 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 18 | 6 | `1.2.0` | 8位固定值域通道直方图、两遍补偿统计、香农信息熵与双峰谷底分布分析 | [HistogramAnalysis](./operators/HistogramAnalysis.md) |
| `OperatorType.ImageDiff` | 图像差异率分析 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 1 | `1.1.0` | 逐像素全通道绝对差分与最大通道差异像素率统计 | [ImageDiff](./operators/ImageDiff.md) |
| `OperatorType.LawsTextureFilter` | Laws纹理滤波 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 5 | `1.1.0` | Laws 5x5 二维外积微纹理滤波与局部平方能量计算 | [LawsTextureFilter](./operators/LawsTextureFilter.md) |
| `OperatorType.PixelStatistics` | 像素统计 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 14 | 5 | `1.1.0` | 全位深数值稳定掩码像素统计与8位直方图/防退化三路快选稳健分位数计算 | [PixelStatistics](./operators/PixelStatistics.md) |
| `OperatorType.SharpnessEvaluation` | 清晰度评估 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 8 | `1.2.0` | 多算子双精度焦点清晰度评估与分块不确定度估计 | [SharpnessEvaluation](./operators/SharpnessEvaluation.md) |
| `OperatorType.SubpixelEdgeDetection` | 亚像素边缘 | `Implemented` | `Unknown` | `Reference` | `NotValidated` | 1 | 2 | 5 | `1.0.0` | 多引擎亚像素边缘定位（Devernay连续高斯导数 / Steger海森特征 / 法向梯度插值） | [SubpixelEdgeDetection](./operators/SubpixelEdgeDetection.md) |

### 匹配与定位 / `MatchingAndLocalization` (17)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.AkazeFeatureMatch` | AKAZE特征匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 13 | 14 | `1.0.0` | AKAZE 单应性局部特征匹配 | [AkazeFeatureMatch](./operators/AkazeFeatureMatch.md) |
| `OperatorType.ContourExtrema` | 轮廓极值 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 6 | 4 | `1.1.0` | 双精度定向轮廓极值线性扫描与自适应安全视口可视化 | [ContourExtrema](./operators/ContourExtrema.md) |
| `OperatorType.EdgeIntersection` | 边线交点 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 1 | `1.1.0` | 中心化双精度二维直线/线段解析求交与尺度不变平行门禁 | [EdgeIntersection](./operators/EdgeIntersection.md) |
| `OperatorType.GradientShapeMatch` | 梯度形状匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 6 | 12 | `1.3.0` | 梯度方向量化形状匹配 | [GradientShapeMatch](./operators/GradientShapeMatch.md) |
| `OperatorType.LocalDeformableMatching` | 局部可变形匹配 | `Implemented` | `Unknown` | `Experimental` | `NotValidated` | 2 | 6 | 15 | `1.2.0` | 由粗到精局部可变形匹配 | [LocalDeformableMatching](./operators/LocalDeformableMatching.md) |
| `OperatorType.OrbFeatureMatch` | ORB特征匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 13 | 17 | `1.0.0` | ORB 单应性局部特征匹配 | [OrbFeatureMatch](./operators/OrbFeatureMatch.md) |
| `OperatorType.ParallelLineFind` | 平行线查找 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 8 | 10 | `1.1.0` | 同向共享基准系法向垂距与纵向重叠平行线对优选 | [ParallelLineFind](./operators/ParallelLineFind.md) |
| `OperatorType.PlanarMatching` | 平面特征匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 19 | 20 | `1.2.0` | 多特征单应性平面匹配 | [PlanarMatching](./operators/PlanarMatching.md) |
| `OperatorType.PointAlignment` | 点位偏差计算 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 14 | 4 | `1.1.0` | 二维单点有向差值与 Kabsch-Umeyama SO(2) 多点集刚性/相似配准 | [PointAlignment](./operators/PointAlignment.md) |
| `OperatorType.PointCorrection` | 点位刚性补偿 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 6 | 6 | 7 | `1.1.0` | 二维平面刚性位姿纠偏与旋转中心运动学补偿 | [PointCorrection](./operators/PointCorrection.md) |
| `OperatorType.PositionCorrection` | ROI位姿补偿（像素） | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 10 | 3 | `1.1.0` | 像素空间 ROI 跟随位姿补偿 | [PositionCorrection](./operators/PositionCorrection.md) |
| `OperatorType.PyramidShapeMatch` | 金字塔形状匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 15 | `1.2.0` | LINEMOD 金字塔与形状描述符匹配 | [PyramidShapeMatch](./operators/PyramidShapeMatch.md) |
| `OperatorType.QuadrilateralFind` | 四边形查找 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 6 | 4 | `1.1.0` | 多边形逼近与亚像素角点四边形检测 | [QuadrilateralFind](./operators/QuadrilateralFind.md) |
| `OperatorType.RectangleDetection` | 矩形检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 10 | 4 | `1.1.0` | 直角约束轮廓矩形检测 | [RectangleDetection](./operators/RectangleDetection.md) |
| `OperatorType.RoiTransform` | ROI位姿变换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 2 | `1.1.0` | 位姿驱动 ROI 矩形变换 | [RoiTransform](./operators/RoiTransform.md) |
| `OperatorType.ShapeMatching` | 旋转尺度模板匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 16 | `1.4.0` | 金字塔旋转尺度灰度与稀疏梯度形状匹配 | [ShapeMatching](./operators/ShapeMatching.md) |
| `OperatorType.TemplateMatching` | 模板匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 13 | 20 | `1.4.0` | 多域模板匹配与归一化梯度向量匹配（NGVC） | [TemplateMatching](./operators/TemplateMatching.md) |

### 缺陷检测 / `DefectDetection` (6)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.ColorAnomaly` | 颜色分布异常检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 8 | 4 | `1.0.0` | CIE Lab 6 维色彩与局部纹理多元高斯马氏距离无监督异常检测 | [ColorAnomaly](./operators/ColorAnomaly.md) |
| `OperatorType.DetectionSequenceJudge` | 检测顺序判定 | `Implemented` | `Unknown` | `Experimental` | `NotValidated` | 4 | 13 | 13 | `1.0.2` | 多目标空间排序、槽位分配与标签序列判定 | [DetectionSequenceJudge](./operators/DetectionSequenceJudge.md) |
| `OperatorType.DualModalVoting` | 双模态投票 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 6 | `1.1.0` | 深度学习与传统视觉双模态决策融合 | [DualModalVoting](./operators/DualModalVoting.md) |
| `OperatorType.EdgePairDefect` | 边缘间距缺陷检测 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 4 | 7 | `1.1.0` | 双边法向剖面边缘间距凹凸缺陷检测 | [EdgePairDefect](./operators/EdgePairDefect.md) |
| `OperatorType.SurfaceDefectDetection` | 表面缺陷检测 | `Implemented` | `Unknown` | `Experimental` | `NotValidated` | 2 | 8 | 24 | `2.0.1` | 多模式传统表面缺陷响应增强与连通域精筛 | [SurfaceDefectDetection](./operators/SurfaceDefectDetection.md) |
| `OperatorType.VariationModel` | 统计黄金模板比对 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 8 | 8 | `1.0.0` | 统计黄金模板（Variation Model）逐像素自适应容差比对 | [VariationModel](./operators/VariationModel.md) |

### 测量 / `Measurement` (17)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.AngleMeasurement` | 角度测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 6 | 6 | 7 | `1.1.0` | 二维三点/双线矢量夹角测量、不确定度传播与安全视口裁剪叠加 | [AngleMeasurement](./operators/AngleMeasurement.md) |
| `OperatorType.ArcCaliper` | 圆弧卡尺 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 7 | 2 | 11 | `1.1.0` | 径向条带剖面圆弧边缘亚像素扫描 | [ArcCaliper](./operators/ArcCaliper.md) |
| `OperatorType.CaliperTool` | 卡尺工具 | `Implemented` | `SyntheticBenchmarkEvidence` | `Unknown` | `NotValidated` | 2 | 10 | 17 | `1.3.0` | 一维条带鲁棒投影与物理空间 Steger 高斯导数卡尺测量 | [CaliperTool](./operators/CaliperTool.md) |
| `OperatorType.CircleMeasurement` | 圆测量 | `Implemented` | `SyntheticBenchmarkEvidence` | `Unknown` | `NotValidated` | 1 | 14 | 26 | `1.3.0` | 多模式圆形检测与径向卡尺鲁棒几何圆计量 | [CircleMeasurement](./operators/CircleMeasurement.md) |
| `OperatorType.ColorMeasurement` | 颜色测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 8 | 9 | `2.1.0` | ROI 感知均匀 CIE Lab 色差计量与 HSV 圆周方向统计 | [ColorMeasurement](./operators/ColorMeasurement.md) |
| `OperatorType.ContourMeasurement` | 轮廓测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 4 | 4 | `1.1.0` | 局部包围盒 P95 稳健灰度归一化亚像素轮廓几何计量 | [ContourMeasurement](./operators/ContourMeasurement.md) |
| `OperatorType.GapMeasurement` | 间隙测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 9 | 8 | `1.2.0` | 点集主轴差分与多子带聚合投影卡尺间隙统计 | [GapMeasurement](./operators/GapMeasurement.md) |
| `OperatorType.GeoMeasurement` | 几何测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 3 | `1.1.0` | 二维多态几何图元双精度局部锚点解析、距离交点求解与一阶不确定度传播 | [GeoMeasurement](./operators/GeoMeasurement.md) |
| `OperatorType.GeometricFitting` | 几何拟合 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 12 | `1.3.0` | 多源亚像素点云与正交几何距离 IRLS 鲁棒图元拟合 | [GeometricFitting](./operators/GeometricFitting.md) |
| `OperatorType.GeometricTolerance` | 二维几何公差判定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 5 | 7 | 5 | `1.1.0` | 局部锚点双精度二维基准系构建与受限 GD&T 几何公差带数值评定 | [GeometricTolerance](./operators/GeometricTolerance.md) |
| `OperatorType.LineLineDistance` | 线线距离 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 3 | `1.1.0` | 二维双线对称解析距离、无向方向夹角、最近点对/交点求解与双精度一阶不确定度传播 | [LineLineDistance](./operators/LineLineDistance.md) |
| `OperatorType.LineMeasurement` | 直线测量 | `Implemented` | `SyntheticBenchmarkEvidence` | `Unknown` | `NotValidated` | 1 | 6 | 8 | `1.4.0` | 霍夫初值引导的多截面 Steger 高斯导数卡尺重采样与正交 IRLS 直线计量 | [LineMeasurement](./operators/LineMeasurement.md) |
| `OperatorType.Measurement` | 测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 6 | 17 | 8 | `1.1.0` | 统一二维基础几何距离与角度测量门面算子 | [Measurement](./operators/Measurement.md) |
| `OperatorType.MinEnclosingGeometry` | 最小外接几何体 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 10 | `1.2.0` | 轮廓驱动的最小外接几何体求解与 RANSAC/MSAC 鲁棒圆弧拟合 | [MinEnclosingGeometry](./operators/MinEnclosingGeometry.md) |
| `OperatorType.PhaseClosure` | 相位解缠绕 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 4 | 2 | `1.0.1` | Itoh 行列积分、质量图引导与 2D DCT 全局最小二乘二维相位解缠绕 | [PhaseClosure](./operators/PhaseClosure.md) |
| `OperatorType.PointLineDistance` | 点线距离 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 2 | `1.1.0` | 二维点到线段/无限直线局部中心化双精度正交投影与解析不确定度传播 | [PointLineDistance](./operators/PointLineDistance.md) |
| `OperatorType.WidthMeasurement` | 宽度测量 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 8 | 8 | `1.1.0` | 双参考线引导的多截面物理空间高斯导数卡尺测宽与跨扫描一致性配对 | [WidthMeasurement](./operators/WidthMeasurement.md) |

### 标定与坐标 / `CalibrationAndCoordinates` (14)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.CalibrationLoader` | 标定加载 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 0 | 3 | 1 | `1.0.1` | CalibrationBundleV2 标定包加载与契约反序列化 | [CalibrationLoader](./operators/CalibrationLoader.md) |
| `OperatorType.CameraCalibration` | 相机标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 5 | 12 | `1.3.0` | 张正友平面标定法（融合 SB 扇区检测、自适应畸变阶数与迭代 MAD 离群剔除） | [CameraCalibration](./operators/CameraCalibration.md) |
| `OperatorType.CoordinateTransform` | 像素到物理坐标（单点） | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 3 | 3 | `1.1.0` | 二维平面单点像素到物理坐标双精度变换与安全视口叠加 | [CoordinateTransform](./operators/CoordinateTransform.md) |
| `OperatorType.FisheyeCalibration` | 鱼眼标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 5 | 12 | `1.3.0` | Kannala-Brandt 鱼眼相机标定（融合 SB 检测、病态视图剥离与迭代 MAD 剔除） | [FisheyeCalibration](./operators/FisheyeCalibration.md) |
| `OperatorType.FisheyeUndistort` | 鱼眼去畸变 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 5 | `1.2.0` | Kannala-Brandt 鱼眼镜头去畸变与 LUT 缓存重映射 | [FisheyeUndistort](./operators/FisheyeUndistort.md) |
| `OperatorType.HandEyeCalibration` | 手眼标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 10 | 5 | `1.2.0` | 机器人手眼标定（AX=XB 三维刚体变换求解） | [HandEyeCalibration](./operators/HandEyeCalibration.md) |
| `OperatorType.HandEyeCalibrationValidator` | 手眼标定验证 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 8 | 1 | `1.0.1` | 手眼标定三维位姿一致性验证 | [HandEyeCalibrationValidator](./operators/HandEyeCalibrationValidator.md) |
| `OperatorType.HandEyeTransform` | 手眼坐标变换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 12 | 5 | `1.0.0` | 基于 CalibrationBundleV2(HandEye) 的 SE(3) 手眼运行时坐标链变换 | [HandEyeTransform](./operators/HandEyeTransform.md) |
| `OperatorType.NPointCalibration` | N点标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 19 | 11 | `1.2.0` | 基于 RANSAC / 直接最小二乘与射影几何校验的二维 N 点仿射/透视标定 | [NPointCalibration](./operators/NPointCalibration.md) |
| `OperatorType.PixelToWorldTransform` | 像素世界映射 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 3 | 12 | `1.1.0` | 多坐标系双向像素-世界映射（支持二维平面变换与三维相机射线-平面求交） | [PixelToWorldTransform](./operators/PixelToWorldTransform.md) |
| `OperatorType.PoseConvert` | 位姿单位姿态转换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 7 | 11 | 4 | `1.0.0` | 基于双精度 SO(3)/SE(3) 的三维位姿长度单位与姿态角显式互转 | [PoseConvert](./operators/PoseConvert.md) |
| `OperatorType.StereoCalibration` | 双目标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 9 | 11 | `1.2.0` | 双目立体相机内外参联合标定与 Bouguet 极线校正 | [StereoCalibration](./operators/StereoCalibration.md) |
| `OperatorType.TranslationRotationCalibration` | 平移旋转标定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 20 | 8 | `1.2.0` | 二维平移旋转刚体/相似变换稳健标定（SVD / 最小二乘 + RANSAC / Huber） | [TranslationRotationCalibration](./operators/TranslationRotationCalibration.md) |
| `OperatorType.Undistort` | 畸变校正 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 3 | `1.1.0` | 针孔相机径向与切向畸变重映射校正 | [Undistort](./operators/Undistort.md) |

### AI推理 / `AiInference` (4)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.AnomalyDetection` | 异常检测 | `Implemented` | `PublicDatasetEvidence` | `Experimental` | `NotValidated` | 2 | 8 | 17 | `1.4.0` | 简化版 PatchCore 局部特征记忆库无监督异常检测 | [AnomalyDetection](./operators/AnomalyDetection.md) |
| `OperatorType.DeepLearning` | 深度学习 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 31 | 27 | `1.2.0` | 统一多任务 ONNX 深度学习推理引擎（YOLO 目标检测 / 图像分类 / 语义分割） | [DeepLearning](./operators/DeepLearning.md) |
| `OperatorType.OcrRecognition` | OCR 识别 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 0 | `1.1.0` | 基于 PaddleOCR 引擎的光学字符检测与文本识别 | [OcrRecognition](./operators/OcrRecognition.md) |
| `OperatorType.SemanticSegmentation` | 语义分割 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 12 | 12 | `1.1.0` | ONNX 像素级多类别语义分割推理 | [SemanticSegmentation](./operators/SemanticSegmentation.md) |

### 3D点云 / `PointCloud3D` (6)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.EuclideanClusterExtraction` | 欧氏聚类分割 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 4 | `1.2.0` | 基于三维空间哈希网格与 BFS 连通分量的点云欧氏聚类分割 | [EuclideanClusterExtraction](./operators/EuclideanClusterExtraction.md) |
| `OperatorType.PPFEstimation` | PPF点对特征 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 3 | `1.1.0` | 三维点云法线估计与规范化四维点对特征（PPF）提取 | [PPFEstimation](./operators/PPFEstimation.md) |
| `OperatorType.PPFMatch` | PPF点云粗匹配 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 16 | 10 | `1.1.0` | 基于量化四维 PPF 哈希检索与 RANSAC 刚体校验的三维点云粗匹配 | [PPFMatch](./operators/PPFMatch.md) |
| `OperatorType.RansacPlaneSegmentation` | RANSAC平面分割 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 8 | 4 | `1.1.0` | 基于两阶段分层采样的三维点云 RANSAC 平面分割 | [RansacPlaneSegmentation](./operators/RansacPlaneSegmentation.md) |
| `OperatorType.StatisticalOutlierRemoval` | 点云统计离群点去除（SOR） | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 2 | `1.1.0` | 基于三维 KD-Tree K 近邻距离统计的点云离群噪点滤除（SOR） | [StatisticalOutlierRemoval](./operators/StatisticalOutlierRemoval.md) |
| `OperatorType.VoxelDownsample` | 体素下采样 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 1 | `1.1.0` | 三维体素网格质心下采样 | [VoxelDownsample](./operators/VoxelDownsample.md) |

### 数据处理 / `DataProcessing` (18)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.Aggregator` | 数据聚合 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 6 | 1 | `1.1.0` | 多路数据列表合并与有限数值统计聚合 | [Aggregator](./operators/Aggregator.md) |
| `OperatorType.ArrayIndexer` | 数组索引器 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 3 | `1.1.0` | 集合索引寻址与检测目标度量择优提取 | [ArrayIndexer](./operators/ArrayIndexer.md) |
| `OperatorType.BoxFilter` | 候选框筛选 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 9 | `1.1.0` | 检测边界框多维条件过滤与安全视口叠加可视化 | [BoxFilter](./operators/BoxFilter.md) |
| `OperatorType.BoxNms` | 候选框抑制 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 3 | 7 | 5 | `1.1.0` | 双精度贪心非极大值抑制与安全视口可视化（Double-Precision Greedy NMS） | [BoxNms](./operators/BoxNms.md) |
| `OperatorType.Comparator` | 数值比较 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 5 | `1.1.0` | 双精度标量关系比较与容差区间判定 | [Comparator](./operators/Comparator.md) |
| `OperatorType.JsonExtractor` | JSON 提取器 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 4 | `1.1.0` | 基于 JsonNode 的轻量级路径寻址与严格类型转换提取 | [JsonExtractor](./operators/JsonExtractor.md) |
| `OperatorType.LogicGate` | 逻辑门 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 1 | 1 | `1.1.0` | 布尔代数单目与双目逻辑门求值 | [LogicGate](./operators/LogicGate.md) |
| `OperatorType.MathOperation` | 数值计算 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 1 | `1.1.0` | 有限双精度标量算术与初等函数运算 | [MathOperation](./operators/MathOperation.md) |
| `OperatorType.PointSetTool` | 点集工具 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 4 | 6 | `1.1.0` | 双精度二维点集合并、确定性排序、轴对齐裁剪与 Andrew 单调链凸包/包围盒计算 | [PointSetTool](./operators/PointSetTool.md) |
| `OperatorType.ScriptOperator` | 脚本算子 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 2 | 3 | `1.1.0` | 受限沙箱多语句赋值与纯托管递归下降表达式求值 | [ScriptOperator](./operators/ScriptOperator.md) |
| `OperatorType.Statistics` | 统计分析 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 7 | 5 | `1.1.0` | 基于平移双遍 Neumaier 补偿求和的滚动窗口 SPC 过程能力统计 | [Statistics](./operators/Statistics.md) |
| `OperatorType.StringFormat` | 字符串格式化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 3 | 4 | `1.2.0` | 占位符模板替换（含标准格式符）、多参数分隔拼接与本地日期时间格式化 | [StringFormat](./operators/StringFormat.md) |
| `OperatorType.TimerStatistics` | 计时统计 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 4 | 4 | `1.1.0` | 基于 Stopwatch、Neumaier 补偿累加与实例状态隔离的触发周期计时统计 | [TimerStatistics](./operators/TimerStatistics.md) |
| `OperatorType.TypeConvert` | 类型转换 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 6 | 2 | `1.1.0` | 多目标基础标量类型安全转换与格式化 | [TypeConvert](./operators/TypeConvert.md) |
| `OperatorType.UnitConvert` | 单位换算 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 4 | `1.1.0` | 基于毫米中间基准的像素与物理长度双向线性换算 | [UnitConvert](./operators/UnitConvert.md) |
| `OperatorType.VariableIncrement` | 变量递增 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 0 | 5 | 7 | `1.1.0` | 单次运行与项目全局 Int64 计数器原子递增及阈值重置 | [VariableIncrement](./operators/VariableIncrement.md) |
| `OperatorType.VariableRead` | 变量读取 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 0 | 12 | 10 | `1.1.0` | 多作用域变量快照读取、嵌套字段寻址与受控类型转换 | [VariableRead](./operators/VariableRead.md) |
| `OperatorType.VariableWrite` | 变量写入 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 11 | 12 | `1.1.0` | 带上游状态门控的多作用域变量转换与受控写入 | [VariableWrite](./operators/VariableWrite.md) |

### 流程控制 / `FlowControl` (8)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.ConditionalBranch` | 条件分支 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 12 | `1.1.0` | 多模态字段路径寻址与二路互斥分支短路路由 | [ConditionalBranch](./operators/ConditionalBranch.md) |
| `OperatorType.CycleCounter` | 循环计数器 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 0 | 5 | 2 | `1.0.1` | 运行上下文循环计数器读写、上限门控自增与进度核算 | [CycleCounter](./operators/CycleCounter.md) |
| `OperatorType.Delay` | 延时 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 1 | `1.0.1` | 基于 Task.Delay 的协作式异步非阻塞延时与数据流透传 | [Delay](./operators/Delay.md) |
| `OperatorType.ForEach` | ForEach 循环 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 1 | 4 | `1.0.2` | 受控权限快照绑定的集合迭代子图并行/串行调度 | [ForEach](./operators/ForEach.md) |
| `OperatorType.FrameChangeTrigger` | 帧变化触发 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 10 | 20 | `1.0.1` | 基于 ROI 灰度帧差、参考背景更新与单调时钟边沿冷却的视频流到料软触发 | [FrameChangeTrigger](./operators/FrameChangeTrigger.md) |
| `OperatorType.ResultJudgment` | 结果判定 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 5 | 8 | `1.1.0` | 带置信度门限与绝对/相对双容差的工位业务 OK/NG 综合判定 | [ResultJudgment](./operators/ResultJudgment.md) |
| `OperatorType.TriggerModule` | 触发模块 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 3 | `1.0.2` | 基于实例状态隔离的软件、定时间隔与外部电平触发状态机 | [TriggerModule](./operators/TriggerModule.md) |
| `OperatorType.TryCatch` | Try分支透传 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 4 | 3 | `1.0.1` | 兼容拓扑的 Try 分支零拷贝/引用计数透传 | [TryCatch](./operators/TryCatch.md) |

### 通信 / `Communication` (8)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.HttpRequest` | HTTP 请求 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 3 | 6 | `2.0.0` | 受出站资源策略管控的 RESTful HTTP 客户端请求与幂等重试 | [HttpRequest](./operators/HttpRequest.md) |
| `OperatorType.MitsubishiMcCommunication` | 三菱MC通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 10 | `2.0.0` | 基于自研 PlcComm 协议栈与统一连接池的三菱 MC 协议 PLC 受控读写 | [MitsubishiMcCommunication](./operators/MitsubishiMcCommunication.md) |
| `OperatorType.ModbusCommunication` | Modbus TCP通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 6 | `2.0.0` | 基于 KeyedConnectionPool 统一连接池与 IByteTransform 字节序编解码的异步 Modbus TCP 通信 | [ModbusCommunication](./operators/ModbusCommunication.md) |
| `OperatorType.OmronFinsCommunication` | 欧姆龙FINS通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 10 | `2.0.0` | 基于自研 PlcComm 协议栈与统一连接池的欧姆龙 FINS/TCP 受控通信 | [OmronFinsCommunication](./operators/OmronFinsCommunication.md) |
| `OperatorType.RobotPoseFormat` | 机器人位姿格式化 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 9 | 3 | 13 | `1.0.0` | 工业机器人 6D 位姿报文拼装与失败安全应答 | [RobotPoseFormat](./operators/RobotPoseFormat.md) |
| `OperatorType.SerialCommunication` | 串口通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 10 | `2.0.0` | 基于 KeyedConnectionPool 独占租约与单调超时预算/定界符截断拼包的 RS-232/485 串口通信 | [SerialCommunication](./operators/SerialCommunication.md) |
| `OperatorType.SiemensS7Communication` | 西门子S7通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 10 | `2.0.0` | 基于自研 PlcComm 协议栈与统一连接池的西门子 S7 ISO-on-TCP 受控通信 | [SiemensS7Communication](./operators/SiemensS7Communication.md) |
| `OperatorType.TcpCommunication` | TCP通信 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 3 | 12 | `2.0.0` | 基于全局 TCP 设备管理器的 Profile 化收发通信 | [TcpCommunication](./operators/TcpCommunication.md) |

### 输出与辅助 / `OutputAndAuxiliary` (5)
| 枚举 (Enum) | 显示名 (DisplayName) | Execution | AlgorithmQuality | ProductionReadiness | FieldValidation | 输入 | 输出 | 参数 | 版本 (Version) | 算法 (Algorithm) | 文档 |
|------|------|------|------|------|------|------:|------:|------:|------|------|------|
| `OperatorType.Comment` | 注释 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 1 | `1.0.2` | 工作流设计意图注释与零副作用载荷透传 | [Comment](./operators/Comment.md) |
| `OperatorType.DatabaseWrite` | 数据库写入 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 4 | `1.2.0` | 受服务端数据库 Profile 管控的多方言自动建表与幂等 Upsert 持久化 | [DatabaseWrite](./operators/DatabaseWrite.md) |
| `OperatorType.ImageSave` | 图像保存 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 1 | 2 | 3 | `1.1.0` | 带路径防穿越校验、位深安全编码与重名序号防覆盖保护的原子图像落盘 | [ImageSave](./operators/ImageSave.md) |
| `OperatorType.ResultOutput` | 结果输出 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 4 | 6 | 3 | `1.1.0` | 工位多路结果汇聚、有界集合归一化渲染与安全防注入文本导出 | [ResultOutput](./operators/ResultOutput.md) |
| `OperatorType.TextSave` | 文本保存 | `Implemented` | `Unknown` | `Unknown` | `NotValidated` | 2 | 2 | 5 | `1.0.3` | 基于固定分片文件锁条带与防公式注入的线程安全文本/CSV/JSON 异步落盘 | [TextSave](./operators/TextSave.md) |
