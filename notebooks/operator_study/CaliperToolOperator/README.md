# CaliperToolOperator 深度源码拆解与工业级改进调研

## 1. 算子定位与现状概览

`CaliperToolOperator`（`ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/CaliperToolOperator.cs`，v1.2.1）是 ClearVision 的 1D 亚像素卡尺测量算子，对应 Halcon `measure_pos` / `measure_pairs` 与 Cognex `CogCaliperTool`，是工业产线中最高频的宽度、间距与边位置测量工具。

---

## 2. 源码拆解

### 2.1 核心数学与 OpenCV/托管逻辑
1. **搜索区域与扫描线构建**：从 `SearchRegion`（默认全图）按 `Direction`（`Horizontal` / `Vertical` / `Custom`）生成中心扫描线段 `(Start, End, Length)`。
2. **投影带采样**：`ResolveProfileSampleCount` 按 `SubpixelAccuracy` 选择过采样倍率（`true -> 6.0x`，`false -> 2.5x`，限制在 `[48, 4096]`）；垂直带宽硬编码为 `averagingThickness = clamp(min(roi.W, roi.H) / 6.0, 3.0, 9.0)`，在法线方向做算术平均投影（`IndustrialCaliperKernel.SampleBandProfile`）。
3. **边缘检测**：
   - 先用 `sigma = 1.0`（样本单位）高斯平滑 + 中心差分 `(s[i+1]-s[i-1])*0.5` 计算 `median + 2*MAD` 自适应下限阈值，与 `EdgeThreshold` 取 `Max`。
   - 再用 `sigma = 1.2`（样本单位）高斯平滑 + 中心差分做局部极大值与二次抛物线峰值定位（`IndustrialCaliperKernel.DetectEdges`）。
4. **亚像素精修**：当 `SubpixelAccuracy = true` 时，对未平滑的逐样本一阶差分 `samples[k+1]-samples[k]` 开窗送入 `SubPixelEdgeDetector.DetectCentroid` 或 `DetectGradientMoment`；若未超过 `edgeThreshold` 返回 `-1`，则回退到三点差分公式 `0.5*(g0+g1)/(g0-g1)`。
5. **配对逻辑**：`BuildEdgePairs` 仅检查**相邻**边缘 `(edges[i], edges[i+1])` 的极性匹配，贪心消费直到 `ExpectedCount`。

### 2.2 隐含假设与硬编码缺陷
1. **6× 过采样与逐样本差分耦合导致阈值语义崩塌（最严重缺陷）**：
   - `SubpixelAccuracy = true` 时每物理像素被插值为 6 个采样点，但 `DetectEdges` 的差分 `(s[i+1]-s[i-1])*0.5` 和平滑核 `sigma = 1.2` 均在**样本坐标系**而非**物理像素坐标系**下计算！
   - 一个对比度 100 灰阶、PSF $\sigma = 1.0\text{ px}$ 的标准金属台阶边缘，在 6× 过采样下的逐样本一阶差分峰值仅约 **6.5 灰阶/样本**，远低于默认 `EdgeThreshold = 18.0`，导致**开启亚像素后在默认参数下直接 `[NoFeature]` 检不出边**！
   - 同理，`sigma = 1.2` 样本仅折合 `0.2 px`，在物理空间几乎无降噪能力。
2. **亚像素质心 `+1` 索引系统性偏移**：
   - `TryRefineSubpixelCentroid` / `TryRefineSubpixelGradientMoment` 中，梯度数组 `window[i] = samples[start+i+1] - samples[start+i]` 的物理中心位于 `start + i + 0.5`，但代码使用 `refinedSampleIndex = refinedGradientIndex + 1`，引入系统性 `+0.5` 样本偏差；且传给 `DetectCentroid` 的阈值未随过采样缩放，多数情况下直接静默回退到未平滑三点差分。
3. **贪心相邻配对无宽度先验与评分机制**：
   - `BuildEdgePairs` 只看 `edges[i]` 与 `edges[i+1]`，不支持跨过中间干扰边配对，也无 `ExpectedWidth` / `MinWidth` / `MaxWidth` 约束与综合评分（对比度 × 宽度贴合度）。产线工件内部只要有一道划痕、毛刺或反光，宽度测量即彻底翻车。
4. **投影带硬编码上限 `9 px` 且仅算术平均**：
   - 即使工程师拉高 ROI 高度（如 88 px）来平均噪声与避开局部污点，代码也强行截断在中心 9 px；且算术平均对局部强反光/灰尘斑块高度敏感。
5. **功能缺失**：`MeasureMode` 硬限制只允许 `edge_pairs`，无法执行工业产线最基础的 `single_edge` 单边定位；同目录已存在的 `CaliperEdgeModelKernel` 未接入主流程（`EdgeModel` 恒为 `"Legacy"`）。

---

## 3. 工业界经典改进方案

对标 **Halcon `measure_pos` / `measure_pairs`（Steger 1D 高斯导数模型）** 与 **Cognex `CogCaliperTool`**：

1. **物理空间 1D 高斯导数核（Steger-DoG）+ 台阶增益归一化**：
   - 核半径与 $\sigma_{\text{px}}$ 按**物理像素**定义（如默认 $\sigma_{\text{px}} = 1.2\sim 1.5\text{ px}$），在采样步长 $p$ 下换算 $\sigma_s = \sigma_{\text{px}} / p$：
     $$h[k] = -k \cdot \exp\left(-\frac{k^2}{2\sigma_s^2}\right), \quad \hat{h}[k] = \frac{h[k]}{\sum_{k<0}|h[k]|}$$
   - **关键物理性质**：单位阶跃边缘（对比度 $\Delta I$）卷积后的峰值严格等于 $\Delta I$，**完全与采样倍率解耦**，用户填写 `EdgeThreshold = 18.0` 直观对应 18 灰阶有效对比度！
   - 亚像素定位采用有符号高斯导数响应的抛物线峰值插值，无 `+0.5` 偏移且同步输出高斯导数拟合残差与多峰歧义诊断。
2. **全 ROI 带宽的 Alpha-Trimmed Mean 鲁棒投影**：
   - 支持可配置 `ProjectionWidth`（`0` 表示自动使用 ROI 垂向带宽）与 `TrimRatio`（截尾均值，默认可裁剪首尾 20% 极值），有效免疫局部金属强反光、焊渣与灰尘。
3. **Cognex 风格非相邻宽度评分边缘对匹配（+ SingleEdge 单边模式）**：
   - 枚举所有满足极性与 `[MinWidth, MaxWidth]` 的候选对 `(i, j)`（$j > i$），按对比度强度与 `ExpectedWidth` 高斯贴合度联合打分，并支持 `PairSelect`（`BestScore` / `Strongest` / `First` / `Last` / `ClosestToCenter`）贪心选取互不重叠的 Top-K 对。
   - 同步开放 `MeasureMode = single_edge`，支持 `EdgeSelect` 选取单边。

---

## 4. Python 沙盒退化对比实测

测试场景：16× 超采样精确亚像素垂直金属条（真实左边 `88.35 px`、右边 `148.65 px`、真实宽度 **`60.30 px`**，ROI `160×88`），对比 **Legacy（默认 T=18 / 降阈 T=3）** 与 **Improved（默认 T=18, $\sigma_{\text{px}}=1.5$, 20% 截尾投影, 期望宽度 60 px）**：

| 退化场景 | Legacy (默认 T=18) | Legacy (降阈 T=3) | Improved (默认 T=18) |
| :--- | :--- | :--- | :--- |
| **A: 标准亚像素金属边** ($\Delta I=100$, PSF=1.0) | **FAIL (0 pairs)** | 59.97 (`-0.33 px`) | **60.25 (`-0.05 px`)** |
| **B: 局部强反光 + 内部划痕** | **FAIL (0 pairs)** | 42.02 (`-18.28 px`) | **60.25 (`-0.05 px`)** |
| **C: 低对比度 + 强高斯噪点** ($\Delta I=35, \sigma_n=12$) | **FAIL (0 pairs)** | **FAIL (0 pairs)** | **60.50 (`+0.20 px`)** |
| **D: 强光照斜坡 + 外侧重影反光** | **FAIL (0 pairs)** | 6.00 (`-54.30 px`) | **60.26 (`-0.04 px`)** |

- **单帧平均耗时**（Python 50 次平均）：Legacy `0.910 ms` vs Improved `1.088 ms`（Improved 覆盖整条 88 px 垂直 ROI 投影带，因纵向采样无需 6× 冗余过采样，耗时几乎持平，C# 零 GC 实现下可稳定在 `< 0.5 ms`）。
- 直观对比图见同目录 `comparison_results.png`。

---

## 5. 改造优先级与 C# 落地切入点

- **优先级**：**P0（极高，强烈建议立即改造）**。默认 `EdgeThreshold=18` + `SubpixelAccuracy=true` 在标准 100 灰阶边直接 `[NoFeature]` 是严重产线级缺陷。
- **落地架构**：
  1. 新增零 OpenCV 依赖的纯托管核心引擎 `CaliperMeasurementEngine.cs`（实现 Alpha-Trimmed 投影统计、台阶增益归一化物理空间 1D Steger-DoG 核、无偏亚像素峰提取与拟合残差/歧义度计算、Cognex/Halcon 非相邻宽度评分边缘对匹配与单边筛选）。
  2. 在 `CaliperToolOperator.cs` 中保持所有既有参数/输出与默认契约 100% 向后兼容，新增 `SubPixelMode = "gaussian_derivative"`、`MeasureMode = "single_edge"`、`SigmaPx`、`ProjectionWidth`、`ProjectionTrimRatio`、`ExpectedWidth`、`MinWidth`、`MaxWidth`、`PairSelect` / `EdgeSelect` 等工业级参数与 `[OperatorParameterRule]` 联动规则。
  3. 补齐纯托管零 OpenCV 单元测试（`CaliperMeasurementEngineTests.cs`）与 `ExecuteAsync` OpenCV 端到端退化回归测试（`CaliperToolOperatorTests.cs`）。
