# GeometricFittingOperator 深度拆解与工业级改进调研

## 1. 算子定位与选型理由
- **目标算子**：`ClearVision.Product.Infrastructure.Operators.GeometricFittingOperator`（`OperatorType.GeometricFitting`）。
- **选型理由**：几何拟合（直线 / 圆 / 椭圆拟合）是工业视觉尺寸计量、圆弧倒角测量、倾斜圆孔（椭圆投影）定位与焊缝直线度检测的核心枢纽算子。当前源码虽有 1144 行，但在**前端特征点提取、短圆弧代数曲率偏置、椭圆抗离群稳定性及残差不确定度估计**四个环节均存在典型的产线翻车点，具备极高的工程改造价值。

## 2. 现有源码核心逻辑拆解

### 2.1 数据流与 OpenCV 调用链
1. **硬编码 4 倍三次插值放大 + 全局固定二值化轮廓提取**（`TryExtractContourPoints`）：
   - 先对全图执行 `Cv2.Resize(gray, width * 4, height * 4, InterpolationFlags.Cubic)`（`ContourUpscale = 4`）；
   - 再执行固定阈值 `Cv2.Threshold(upsampled, binary, Threshold=127.0, 255, ThresholdTypes.Binary)` 与 `Cv2.FindContours(..., External, ApproxNone)`；
   - 按 `LargestContour` 或 `BestResidual` 仅挑选单条外轮廓，将整数轮廓像素除以 `4.0f` 作为伪亚像素点集。
2. **三类几何图元拟合**：
   - **Line**：可选 2 点随机采样 RANSAC 粗筛后，调用 `Cv2.FitLine(fitPoints, DistanceTypes.L2, ...)`，仅输出横跨整幅图像边界的无限直线点向参数 `(Vx, Vy, X0, Y0, Angle)`。
   - **Circle**：可选 3 点外接圆 RANSAC 粗筛后，调用手写 **Kåsa 代数最小二乘** `FitCircleLeastSquares(fitPoints)`（最小化 $\sum ((x_i - c_x)^2 + (y_i - c_y)^2 - R^2)^2$）。
   - **Ellipse**：可选 5 点采样 RANSAC（基于一阶 Sampson 近似距离 `ApproximateGeometricDistancePointToEllipse` 计内点），最终调用 OpenCV `Cv2.FitEllipse(fitPoints)`。
3. **残差与不确定度输出**：无论是否开启 RANSAC，最终 `ResidualMean` / `ResidualMax` 始终在**包含全部离群点的原始点集 `points`** 上计算，并以 `ResidualMean / sqrt(N)` 作为 `UncertaintyPx`。

### 2.2 隐含假设、硬编码与产线翻车点
1. **前端 4× 图像放大 + 固定全局二值化（内存膨胀与等照度线漂移）**：
   - **内存与带宽灾难**：工业 500 万像素（$2448 \times 2048$）单帧放大 $4 \times 4 = 16$ 倍后高达 8020 万像素，单次 `upsampled + binary` 即产生上百 MB 瞬时分配；
   - **光照不均等照度线偏移**：斜射光或镜头渐晕下，固定阈值 `127.0` 在暗侧向内收缩、在亮侧向外膨胀，导致圆心与半径发生系统性像素级偏移；且写死 `ThresholdTypes.Binary` 无法直接提取亮背景暗目标或非闭合开圆弧边缘；
   - **无法接收上游亚像素点集**：文件头注释声明“对输入点集执行拟合”，实际却无 `Points` 输入端口，无法串联上游 `SubpixelEdgeDetection`（Devernay）或 `ArcCaliper` 输出的亚像素点云。
2. **Kåsa 代数圆拟合在部分圆弧（Partial Arc）上的严重曲率坍缩**：
   - 工业倒角、C 形卡簧、局部遮挡轴孔常仅有 $60^\circ \sim 100^\circ$ 圆弧。Kåsa 代数残差 $\approx 2R \cdot d_{\text{geom}}$ 对大半径施加二次惩罚，即便开启 `Ransac` 剔除毛刺后，二次重拟合仍会系统性向小圆坍缩（$75^\circ$ 含噪圆弧平均半径偏小 $>10\text{ px}$）。
3. **非鲁棒 L2 精修与椭圆局部反光拖尾失锁**：
   - `LeastSquares` 模式下无任何抗离群权重；局部金属高光飞溅、加工毛刺或缺口会直接拉偏 `FitLine` 与 `FitEllipse`；且 `FitLine` 不输出内点真实投影线段端点与长度。
4. **离群点污染不确定度（`UncertaintyPx`）与缺少取消检查**：
   - RANSAC 成功剔除大片毛刺后，`UncertaintyPx` 仍用全量含离群点的 `ResidualMean` 计算，导致置信度失真；此外最高 5000 次 RANSAC 循环全程未检查 `CancellationToken`。

## 3. 工业界经典方案对照与 Python 沙盒实测

对标 HALCON `fit_line_contour_xld` / `fit_circle_contour_xld` / `fit_ellipse_contour_xld`（`'geotukey'` / `'geohuber'`），在 `benchmark_geometric_fitting.py` 中实现并评测四项工业级算法组合：
- **前端点源解耦**：支持 `InputPoints` 上游点云直通 + 1× 原分辨率 **Devernay 连续高斯导数亚像素边缘链**（消除 16 倍像素膨胀与固定阈值漂移）；
- **圆拟合**：**Taubin (1991) 归一化代数种子**（消除短圆弧曲率偏置）+ **阻尼 Gauss-Newton 几何正交距离 Huber / Tukey Biweight IRLS**；
- **椭圆拟合**：**Halíř & Flusser (1998) 分块数值稳定直接椭圆拟合**（严格保证 $4AC - B^2 > 0$ 正定椭圆约束）+ **Sampson 几何距离 Huber / Tukey IRLS**；
- **直线拟合**：**加权正交总体最小二乘（2×2 协方差特征分解 TLS）Huber / Tukey IRLS** + 内点真实投影线段端点与跨度输出。

| 工业退化场景 | 现行实现（4×Thresh127 / Kåsa / L2） | 工业改进方案（1× Devernay + 几何正交 Tukey IRLS） | 核心指标提升 |
| --- | --- | --- | --- |
| **S1 $75^\circ$ 短圆弧 + 毛刺**（50 轮，$R=85.0\text{ px}$） | Kåsa: $\Delta R = 10.30\text{ px}$, $\Delta C = 11.99\text{ px}$；RANSAC+Kåsa: $\Delta R = 13.56\text{ px}$ | **Taubin + GeoTukey**: $\Delta R = \mathbf{1.113\text{ px}}$, $\Delta C = \mathbf{1.255\text{ px}}$ | 短弧半径误差降低 **>9×**，消除 Kåsa 曲率坍缩 |
| **S2 $640\times 480$ 强光照不均圆盘**（$R=108.40\text{ px}$） | 4×Bicubic+Thresh127+Kåsa: $\Delta C = 1.27\text{ px}$, $\Delta R = 1.14\text{ px}$ (3.25 ms, 16× 缓冲) | **1× Devernay + Taubin-GeoTukey**: $\Delta C = \mathbf{0.008\text{ px}}$, $\Delta R = \mathbf{0.016\text{ px}}$ (Python 17.85 ms) | 圆心精度提升 **>150×**，直达百分之一像素级且免 4× 放大 |
| **S3 局部遮挡椭圆 + 镜面反光拖尾** | `Cv2.FitEllipse`: $\Delta C = 9.06\text{ px}$, $\Delta\text{Axes} = 28.72\text{ px}$ | **Halíř-Flusser + Sampson-Tukey**: $\Delta C = \mathbf{0.271\text{ px}}$, $\Delta\text{Axes} = \mathbf{0.825\text{ px}}$ | 中心与轴长精度提升 **33×** |
| **S4 机加工边缘 + 18% 焊渣飞溅** | `Cv2.FitLine` L2: $\Delta\theta = 1.594^\circ$, $\Delta d = 2.83\text{ px}$（无端点） | **Orthogonal TLS + GeoTukey**: $\Delta\theta = \mathbf{0.0079^\circ}$, $\Delta d = \mathbf{0.007\text{ px}}$，跨度 **260.00 px** | 角度精度提升 **200×**，精确恢复真实有效线段端点 |

直观对比见同目录 `comparison_results.png`。

## 4. 后续 C# 改造建议（优先级：**高 / 强烈推荐**）
1. **抽离纯托管核心引擎 `GeometricFittingEngine.cs`（零 OpenCV 依赖）**：内置加权正交 TLS 直线 IRLS（含内点投影端点）、Taubin + 阻尼 Gauss-Newton 几何圆 IRLS、加权 Halíř-Flusser + Sampson 几何椭圆 IRLS（支持 `GeoHuber`、`GeoTukey` 与 `RansacGeoTukey`），可在 Linux / Windows 纯托管单测中全量确定性验证。
2. **保持默认参数 100% 向后兼容**：保留 `PointSource = ThresholdContour` 与 `RobustMethod = LeastSquares` 默认路径不变（确保现有 50 次重复确定性测试及反射方法 `ApproximateGeometricDistancePointToEllipse` 完全兼容）。
3. **打通亚像素点源与诊断闭环**：新增可选输入端口 `Points` 及 `PointSource`（`ThresholdContour` / `SubpixelEdges` / `InputPoints`），`SubpixelEdges` 直接复用仓库既有 `DevernaySubpixelEdgeEngine`；补充内点残差统计（`InlierResidualMean` / `InlierResidualRmse` / `InlierCount`）与循环内 `CancellationToken` 响应。
