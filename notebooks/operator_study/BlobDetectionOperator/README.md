# BlobDetectionOperator 深度拆解与工业级改进调研

## 1. 算子定位与选型理由
- **目标算子**：`ClearVision.Product.Infrastructure.Operators.BlobDetectionOperator`（`OperatorType.BlobAnalysis`，v1.2.1）及辅助类 `BlobSegmentation.cs`。
- **选型理由**：Blob 连通域分析是工业视觉 AOI 缺陷检测、来料计数、表面异物筛查与分选的核心基础算子（仅次于模板/形状匹配与亚像素边缘）。当前代码规模达 1293 行，已具备完善的 AST 特征过滤表达式引擎（`FeatureFilter`）与环绕色相 HSV 掩码，但**前端分割、粘连拆分与几何特征定义**仍存在典型的产线翻车点，改进投入产出比极高。

## 2. 现有源码核心逻辑拆解

### 2.1 数据流与 OpenCV 调用链
1. **输入与灰度化**：接收主图 `Image` 与可选参考图 `SourceImage`（供底图绘制、灰度统计和 HSV 过滤），转单通道灰度。
2. **二值分割（硬编码全局 Otsu）**：直接调用 `BlobSegmentation.ApplyOtsu(gray, binary, color == "Black")`，内部仅判断 `if (max == min)` 全黑短路，其余全部执行 `Cv2.Threshold(..., Otsu)`。
3. **可选 HSV 预过滤**：`ApplyColorFilter`（支持跨 0°/179° 环绕色相）后与二值图做 `Cv2.BitwiseAnd`。
4. **8 连通标记**：`Cv2.ConnectedComponentsWithStats(binary, labels, stats, centroids, Connectivity8, CV_32S)`。
5. **逐标签特征提取循环**（`for label = 1..labelCount-1`）：
   - 先用 `MinArea <= area <= MaxArea` 粗筛；
   - 按 `Rect(left, top, width, height)` 切片 `labels`，`Cv2.Compare(labelRoi, label, mask, EQ)` 后执行 `Cv2.FindContours(mask, CComp, ApproxSimple)`；
   - 计算 `Perimeter`、`ContourArea`、`Convexity`（实为 Solidity：`contourArea / hullArea`）、**轴对齐 `Rectangularity = contourArea / (width * height)`**、`Circularity`（经 `ApproxPolyDP` 抗锯齿修正）、`Eccentricity / InertiaRatio`（二阶中心矩特征值比）、`HoleCount / EulerNumber` 及 `MeanGray / GrayDeviation`；
   - 依次执行静态下限阈值与自定义 AST 表达式 `FeatureFilter` 过滤。

### 2.2 隐含假设、硬编码与产线翻车点
1. **硬编码全局 Otsu 分割（头号翻车点）**：
   - **光照不均 / 金属斜射反光**：全局单阈值将暗区背景整体吸为前景或吞没亮区缺陷。
   - **极小占比缺陷（类不平衡）**：表面黑点/针孔面积常占 `< 1%`，违背 Otsu 双峰假设，阈值漂移至背景内部。
   - **纯背景 OK 良品图误报灾难**：传感器只要存在 $\ge 1$ 灰阶噪声或微弱渐晕，`max == min` 守卫即失效，Otsu 强行在纯背景噪声中间切一刀，产生数千个噪声连通域并输出大量假阳性（FP）。
2. **粘连目标无法拆分**：仅做 8 连通标记，相邻零件/焊球只要有 1 像素粘连即合并为一个大 Blob，计数漏报且圆度/面积失真。
3. **轴对齐矩形度缺乏旋转不变性**：`Rectangularity = contourArea / (width * height)` 依赖轴对齐外接框（AABB），45° 旋转的矩形芯片矩形度从 `1.0` 暴跌至 `0.41~0.50`，导致 `MinRectangularity` 过滤直接漏检。
4. **`ContourArea` 与像素 `Area` 混用**：带孔洞环形件（垫圈、螺母）的 `ContourArea` 包含孔洞内部面积，导致形状指标虚高。
5. **工程细节缺口**：
   - 缺少 `ExcludeBorderBlobs`（排除视野边缘被截断的残缺零件）与可选形态学开/闭运算去噪；
   - 存在未调用的 100 行死代码 `ExecuteCoreAsync_Legacy`；
   - 标签循环未检查 `cancellationToken.ThrowIfCancellationRequested()`，在噪声图产生数千连通域时无法及时取消。

## 3. 工业界经典方案对照与 Python 沙盒实测

在 `benchmark_blob_detection.py` 中构造 4 类 640×480 工业退化场景，对比现行实现与工业界标准方案（HALCON `dyn_threshold` 局部背景差分、Distance Transform + 局部极大值种子 Watershed、OBB `MinAreaRect` 旋转不变矩形度）：

| 场景 | 现行实现（Global Otsu / AABB） | 工业改进方案 | 核心收益 |
| --- | --- | --- | --- |
| **S1 光照不均 + 微小暗缺陷**（GT=8） | TP=3, FP=1, FN=5, rawCC=761 (1.53 ms) | **DynThresh**：**TP=8, FP=0, FN=0**, rawCC=8 (4.80 ms) | 召回率 **37.5% → 100%**，消除背景碎裂 |
| **S2 纯背景 OK 良品图**（GT=0，渐晕+$\sigma=4$ 噪声） | **FP=20**, rawCC=4342 (2.45 ms) | **DynThresh**：**FP=0**, rawCC=0 (3.53 ms) | 彻底根治 OK 件假阳性误报 |
| **S3 粘连亮圆零件计数**（GT=12，含双联/三联） | Count=8, TP=5, FP=3, FN=7 (1.00 ms) | **Dyn+Watershed**：**Count=11, TP=11, FP=0, FN=1** (26.27 ms) | 召回率 **41.7% → 91.7%**，精确率 **100%** |
| **S4 旋转 $0^\circ \sim 75^\circ$ 矩形芯片**（GT=6） | AABB Rect: mean=0.563, min=0.410, 通过($\ge 0.85$)=**1/6** | **OBB MinAreaRect**：mean=**0.999**, min=**0.996**, 通过=**6/6** | 彻底恢复旋转不变性 |

可视化对比见同目录 `comparison_results.png`。

## 4. 后续 C# 改造建议（优先级：**高 / 强烈推荐**）
1. **保持默认 `SegmentationMode = Otsu` 完全向后兼容**，新增 `DynamicLocal`（`BgKernelSize` + `DynamicOffset` + `MorphOpenSize`）与 `DirectBinary`（供上游已二值化图像直通，避免二次 Otsu 误切）模式。
2. **新增可选粘连拆分开关** `EnableWatershedSplit`（搭配 `WatershedMinPeakDistance` 与 `WatershedDistRatio`），仅在开启时触发 `DistanceTransform + Watershed`，零开销影响常规路径。
3. **几何特征增强与向后兼容**：新增 `OrientedRectangularity`（基于 `Cv2.MinAreaRect`）、`Angle`、`AspectRatio` 字段（并注入 `FeatureFilter` 白名单），新增 `ExcludeBorderBlobs` 开关；清理 `ExecuteCoreAsync_Legacy` 死代码并在标签循环内补齐 `cancellationToken.ThrowIfCancellationRequested()`。
