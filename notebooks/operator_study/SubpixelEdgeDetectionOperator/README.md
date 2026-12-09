# SubpixelEdgeDetectionOperator 深度拆解与工业级改进调研

## 1. 算子定位与核心原理拆解

`SubpixelEdgeDetectionOperator` 位于 `ClearVision.Product.Infrastructure/Operators/SubpixelEdgeDetectionOperator.cs`，承担工业视觉中的全局亚像素边缘提取职责（对应 Halcon `edges_sub_pix`），当前暴露 3 种模式：

- **`GradientInterp` / `GaussianFit`（传统路径，`DetectEdgesTraditional`）**：
  1. `Cv2.GaussianBlur(gray, blurred, kernelSize, sigma)` 平滑，其中 `kernelSize = Math.Max(3, ((int)(sigma * 6)) | 1)`；
  2. `Cv2.Canny(blurred, edges, lowThreshold, highThreshold)` 生成 8-bit 离散二值边缘图；
  3. `Cv2.FindContours(edges, RetrievalModes.List, ApproxNone)` 收集轮廓像素并去重；
  4. 对 `blurred` 计算 3×3 `Cv2.Sobel(CV_64F)`，转 `CV_32FC1` 梯度幅值图 `gradMag32F`，通过 `Cv2.Remap` 双线性插值采样沿梯度法向 $\pm 1$ 像素处的幅值 $M(-1), M(+1)$；
  5. 当且仅当 $M(0) \ge M(-1)$ 且 $M(0) \ge M(+1)$ 时，执行三点抛物线插值（`GradientInterp`）或对数三点高斯拟合（`GaussianFit`）计算法向偏移 $t \in [-0.5, 0.5]$。
- **`Steger`（`StegerSubpixelEdgeDetector.DetectEdges`，默认 `ProfileMode = "Auto"`）**：
  1. 先对高斯平滑图跑 `Cv2.Canny` 生成二值候选掩码；
  2. 对全图计算 5 张 `CV_64F` 可分离高斯导数平面（`dx, dy, dxx, dyy, dxy`）；
  3. 对每个 Canny 像素先走 `TryComputeDirectionalStepSubpixel`（沿法向双线性采样幅值 + 三点抛物线），失败时再回退到 Hessian 特征值/特征向量脊线公式 $t = -(\nabla I \cdot \vec{n}) / \lambda$。

## 2. 现有代码的隐含假设与产线翻车点

1. **前置 `Cv2.Canny` 的 4 方向量化与重复像素误差**：
   - `Cv2.Canny` 内部使用 8-bit 整数 Sobel 与 0°/45°/90°/135° 四方向非极大值抑制（NMS），其产出的离散 1 像素骨架在斜边与圆弧上经常不是连续梯度法向的局部极大值。
   - 当 Canny 候选像素不满足 `m2 >= m1 && m2 >= m3` 时，`GradientInterp`/`GaussianFit` **静默回退 `offset = 0.0`（退化为整像素坐标）**；实测 7.4%–8.3% 的边缘点完全丢失亚像素精修，同时 `Cv2.FindContours` 对 1 像素 Canny 链双向追踪导致轮廓数翻倍（2 个目标报 4 条轮廓）。
2. **双线性插值法向采样的系统性偏移**：
   - 沿任意角度法向 $(x \pm n_x, y \pm n_y)$ 对梯度幅值做双线性插值（`Cv2.Remap`）会引入各向异性平滑，破坏非极大值条件并在斜边上产生高达 0.20–0.25 px RMSE（P95 达 0.62 px）的定位误差。
3. **`Steger` 模式的内存与耗时浪费及轮廓信息缺失**：
   - 对普通阶跃边缘（Step Edge）仍全图分配并计算 5 张 `CV_64F` 导数平面（2000×2000 图像约占 160 MB 内存），耗时比传统路径高 2.5–3 倍；
   - `ContourCount` 被硬编码为 `edgePoints.Count > 0 ? 1 : 0`，下游无法区分独立轮廓。
4. **参数语义与低对比度/强噪声失效**：
   - `Steger` 模式同时受 `LowThreshold`/`HighThreshold`（Canny 阶段）和 `EdgeThreshold`（导数阶段）双重截断，且二者量纲不一致，低对比度金属件或失焦场景极易断链。

## 3. 工业界方案对照

调研两种工业视觉最经典的确定性方案：

1. **Devernay (1995) 连续高斯导数 + 轴向亚像素 NMS + 滞后轮廓连接**（Halcon `edges_sub_pix` 与 IPOL 工业参考实现核心）：
   - 彻底摆脱 `Cv2.Canny`，仅需 2 张 `CV_64F` 可分离高斯一阶导数平面 $(g_x, g_y)$（并将一阶高斯导数核按 Sobel-3×3 等效增益 $4.0$ 标定，使 `LowThreshold` / `HighThreshold` 与现有配方 100% 量纲兼容）；
   - **Devernay 轴向 1D 亚像素 NMS**：按主梯度轴（$|g_x| \ge |g_y|$ 走水平三邻域，否则走垂直三邻域）判定局部极大值并做 1D 抛物线插值，数学上消除双线性插值偏差与 4 方向量化误差；
   - 在连续浮点梯度幅值上直接执行双阈值滞后连通（Hysteresis Chaining），输出真实的连通轮廓计数与亚像素点集。
2. **Devernay + Zernike 7×7 正交矩精修（Ghosal & Mehrotra 1993）**：
   - 在 Devernay 候选点上叠加 7×7 Zernike 正交矩模板（$M_{11}, M_{20}$）求解亚像素偏移 $l = A_{20} / A'_{11}$。
   - **实测结论**：7×7 Zernike 矩依赖“理想锐利阶跃边缘”假设，在失焦模糊（Defocus）和低对比度强噪声下精度明显劣于连续高斯导数 Devernay，且耗时翻倍。这与 Halcon 默认采用 Devernay/Steger 阶跃模型而非 Zernike 的工业实践完全一致。

## 4. Python 沙盒对比实测结果

在 640×480 图像上通过 8×8 解析超采样构造真值精度 $< 0.001$ px 的工业计量靶标（圆 $R = 73.35$ px + $23.7^\circ$ 斜边），测试 4 种典型工况（`sigma = 1.2`）：

| 工况 | 算法 | 耗时 (ms) | 圆 RMSE (px) | 半径偏差 (px) | 斜边 RMSE (px) | 斜边 P95 (px) | 轮廓数 (真值=2) |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| Clean Baseline | GradientInterp (现) | 6.08 | 0.1995 | -0.0244 | 0.2504 | 0.6234 | 4 |
| Clean Baseline | GaussianFit (现) | 6.20 | 0.1966 | -0.0257 | 0.2482 | 0.6234 | 4 |
| Clean Baseline | Steger-Auto (现) | 17.33 | 0.0581 | -0.0113 | 0.0517 | 0.0686 | 1 |
| **Clean Baseline** | **Devernay (新)** | **10.28** | **0.0172** | **-0.0107** | **0.0165** | **0.0238** | **2** |
| Clean Baseline | Devernay+Zernike7×7 | 22.30 | 0.0579 | -0.0333 | 0.0716 | 0.1301 | 2 |
| Low Contrast + Noise | GradientInterp (现) | 8.75 | 0.2231 | -0.0218 | 0.2398 | 0.6686 | 5 |
| Low Contrast + Noise | Steger-Auto (现) | 20.94 | 0.1214 | -0.0206 | 0.1163 | 0.2152 | 1 |
| **Low Contrast + Noise** | **Devernay (新)** | **13.13** | **0.1109** | **-0.0223** | **0.1058** | **0.2009** | **2** |
| Uneven Light + Glare | GradientInterp (现) | 8.13 | 0.1946 | -0.0009 | 0.2374 | 0.6101 | 4 |
| Uneven Light + Glare | Steger-Auto (现) | 21.16 | 0.0728 | +0.0019 | 0.0771 | 0.1732 | 1 |
| **Uneven Light + Glare** | **Devernay (新)** | **13.16** | **0.0433** | **+0.0010** | **0.0587** | **0.1577** | **2** |
| Defocus Blur + Noise | GradientInterp (现) | 8.57 | 0.1884 | -0.0294 | 0.2265 | 0.6213 | 4 |
| Defocus Blur + Noise | Steger-Auto (现) | 21.42 | 0.0846 | -0.0302 | 0.0692 | 0.1332 | 1 |
| **Defocus Blur + Noise** | **Devernay (新)** | **12.95** | **0.0764** | **-0.0295** | **0.0619** | **0.1187** | **2** |

对比可视化见同目录 `comparison_results.png`。

## 5. 改造结论与 C# 落地切入点

- **改造优先级：高（强烈建议落地）**。
- **落地方式（完全向后兼容）**：
  1. 在 `ClearVision.Product.Infrastructure/Operators/` 新增纯托管核心引擎 `DevernaySubpixelEdgeEngine.cs`（零 OpenCV 依赖，包含：Sobel 等效增益标定的可分离高斯一阶导数核生成、Devernay 1D 轴向亚像素 NMS、滞后双阈值连通轮廓提取与最小轮廓长度过滤），可在 Spark Linux 沙箱 100% 跑通纯托管单测；
  2. 在 `SubpixelEdgeDetectionOperator.cs` 的 `Method` 枚举新增 `"Devernay|Devernay"` 选项，保留原有 `GradientInterp`、`GaussianFit`、`Steger` 逻辑与契约不变；
  3. 同步补齐 `DevernaySubpixelEdgeEngineTests.cs`（纯托管核心单测）与 `SubpixelEdgeDetectionOperatorTests.cs`（`ExecuteAsync` OpenCV 端到端与精度回归测试），并运行 `OperatorDocGenerator` 同步算子目录。
