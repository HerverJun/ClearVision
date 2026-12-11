# ShadingCorrectionOperator 深度拆解与工业级改进调研

## 1. 算子定位与现状概览

- **源码路径**：`ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/ShadingCorrectionOperator.cs`（494 行）
- **图像契约**：`ShadingCorrectionExactImageContractProvider.cs`（严格支持 `CV_8U`、`CV_16U`、`CV_32F`、`CV_64F` 单通道/三通道，其中 `CV_64FC3 + LumaOnly` 显式拒绝）
- **现有方法**：
  1. `DivideByBackground`：要求外部输入同尺寸同深度的 `Background` 参考图，调用 `DivideByIlluminationModel`。
  2. `GaussianModel`（默认）：对原图执行一次 `Cv2.GaussianBlur(gray, bg, Size(k, k), 0)`（默认 `KernelSize=51`，范围 `3..501`），再用 `DivideByIlluminationModel` 做除法归一化。
  3. `MorphologicalTopHat`：对原图执行椭圆结构元 `Cv2.MorphologyEx(gray, result, MorphTypes.TopHat, ellipse(k, k))`。
- **色彩处理**：`LumaOnly`（`BGR -> YUV`，仅校正 Y 通道）或 `PerChannel`（拆分 B/G/R 独立校正）。

---

## 2. 源码核心逻辑与产线痛点拆解

### 2.1 核心数学公式（现状）

`DivideByIlluminationModel`（第 429–443 行）的核心计算：

$$I_{\text{out}}(x, y) = \frac{I(x, y)}{B(x, y) + 1.0} \times \max\bigl(1.0, \overline{B}\bigr)$$

### 2.2 五大工程痛点与产线翻车点

1. **大尺寸前景导致严重 Halo（光晕）伪影与对比度坍塌（`GaussianModel`）**
   - `GaussianBlur` 默认 `KernelSize = 51`（自动推导 $\sigma \approx 7.7$），直接把前景工件/焊盘/字符与背景混合平滑。
   - 当工件尺寸超过核宽时，工件内部估计出的背景 $B(x,y)$ 被前景拉低，除法后工件内部被强行“洗白”成与背景相近的灰阶（对比度坍塌），同时在工件边缘外侧形成刺眼的亮/暗 Halo 尖刺，导致下游 Otsu/固定阈值分割大面积漏检。
2. **暗部无增益限幅（`MaxGain`）且无暗场偏置扣除（`DarkOffset`）**
   - 在镜头强暗角或局部遮挡区域（如 $B=15, \overline{B}=150$），局部增益可达 $10\times$ 以上，传感器暗电流与读出噪声被等比放大，导致图像四角炸出大片雪花噪点。
   - 目标电平写死为 `Mean(B)`，受画面前景占比与暗角面积波动，无法锁定固定参考灰阶（如 `TargetLevel=180`），影响跨工位/跨批次的绝对阈值一致性。
3. **`CV_32F` / `CV_64F` `[0, 1]` 归一化浮点图平场除法存在隐蔽数值 Bug**
   - `denom = bg32 + 1.0` 硬编码加 `1.0`，`targetLevel = Math.Max(1.0, Cv2.Mean(bg32).Val0)` 硬编码下限 `1.0`。
   - 对 `[0, 1]` 浮点图而言，`+ 1.0` 直接把分母抬升到 `[1.0, 2.0]`，使平场除法几乎失效（实测在完美真值白板下背景变异系数仍高达 `17.06%`，输出值域被压缩到 `[0.12, 0.46]`）。
4. **`MorphologicalTopHat` 语义错位且对暗目标完全失效**
   - TopHat 输出 $I - (I \circ S)$ 本质是“亮前景高通提取”，把背景压到 0 而非照度平整化；面对工业最常见的**亮背景+暗缺陷/暗字符/暗工件**（背光、陶瓷/硅片/标签检测），TopHat 会将目标直接抹除，且全分辨率大核形态学耗时极高（`800x600, k=51` 约 20.5ms）。
5. **缺少光照健康度诊断输出**
   - 现有输出仅含 `Image` / `Method` / `ColorMode` / `Channels`，缺少 `BgMin`、`BgMax`、`UniformityBefore/After`、`ClampedPixelRatio` 等关键诊断字段，现场调参难以定位是光源衰减、增益截断还是模型欠拟合。

---

## 3. 工业界经典改进方案对照

| 方案 | 数学与工程原理 | 适用场景 | 理论边界 |
| :--- | :--- | :--- | :--- |
| **方案 A：鲁棒 2D 多项式照度曲面（`PolynomialSurface` / Poly2 & Poly3 + 极性感知 Tukey-IRLS）** | 在降采样网格（如长边 $\le 64\text{--}96$）上，以归一化坐标 $(\tilde{x},\tilde{y})\in[-1,1]^2$ 拟合 2 阶（6 参数）或 3 阶（10 参数）多项式曲面；用非对称 Tukey-IRLS 将前景目标自动降权剔除，再解析/双三次重建全分辨率平滑背景并执行带 `MaxGain` 的安全平场除法 | **镜头暗角 + 斜照明渐变 + 含大面积前景工件**（覆盖 70%+ 工业无白板场景）；**零 Halo 光晕** | 对高频局部非单调阴影（多灯管波纹、局部尖锐遮挡）会欠拟合 |
| **方案 B：降采样形态学背景除法（`MorphologicalBackground` / Rolling-Ball 近似）** | 图像 4x 降采样后按前景极性执行大核闭运算（暗前景）或开运算（亮前景）提取背景包络，轻度高斯平滑后上采样执行带 `MaxGain` 的安全平场除法 | **多光源波纹、非多项式局部阴影、中小尺寸目标/缺陷**；速度比全分辨率 TopHat 快 2~3 倍 | 要求结构元尺寸大于最大目标半宽（否则超大目标内部仍会轻微渗入） |
| **基础底座修复：安全平场除法（`SafeFlatFieldDivide`）** | 扣除 `DarkOffset`、采用相对量纲 $\varepsilon = \max(10^{-6}, 10^{-4} \cdot P_{95}(B))$ 替代硬编码 `+1.0`、默认取背景中位数或可配 `TargetLevel`、增益限幅 $[1/\text{MaxGain}, \text{MaxGain}]$ 并统计 `ClampedPixelRatio` | 同时惠及 `DivideByBackground`、`GaussianModel` 及新增的 `PolynomialSurface` / `MorphologicalBackground` | 需通过可配 `MaxGain`（建议默认 `4.0`）在暗角拉平与噪声抑制间取得平衡 |

---

## 4. Python 沙盒对比实验结果（800×600）

运行 `python3 shading_benchmark.py` 生成的定量对比（详见同目录 `comparison_results.png`）：

### S1：大尺寸暗工件（220×180px）+ 细小划痕 + 镜头暗角 & 斜向渐变

| 方法 | BgCV(%) ↓ | BgStd ↓ | CNR ↑ | Otsu Dice ↑ | HaloΔ ↓ | 单帧耗时 (ms) |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| Raw Input | 24.95 | 39.68 | 2.48 | 0.473 | 18.79 | — |
| Current: `Gaussian(k=51)` | 5.93 | 8.76 | 2.96 | 0.543 | **27.48** | 5.69 |
| Current: `TopHat(k=51)` | 121.94 | 6.53 | 0.06 | 0.198 | 10.87 | 20.46 |
| **Proposed A: `Poly3-IRLS`** | **2.73** | **4.67** | **25.08** | **1.000** | **0.47** | 13.75 (C# 降采样可压至 ~3ms) |
| **Proposed B: `MorphBgDiv`** | **2.64** | **4.49** | **25.57** | **1.000** | **2.29** | **8.20** |

### S2：极端暗角阴影（最低照度 0.08）+ 传感器噪声

| 方法 | BgCV(%) ↓ | CNR ↑ | Otsu Dice ↑ | HaloΔ ↓ | ClampedRatio |
| :--- | ---: | ---: | ---: | ---: | ---: |
| Raw Input | 32.75 | 1.86 | 0.071 | 21.74 | — |
| Current: `Gaussian(k=51)` | 4.89 | 6.91 | 0.675 | 19.77 | 无保护（四角噪声放大 ~10×） |
| **Proposed A: `Poly3-IRLS` (`MaxGain=3.5`)** | 7.82 | **8.52** | 0.567 | **1.48** | 3.69% |
| **Proposed B: `MorphBgDiv` (`MaxGain=3.5`)** | 8.93 | 7.35 | 0.461 | 4.25 | 2.74% |

> **工程发现**：极端暗角下，过度收紧 `MaxGain=3.5` 会保留极黑四角导致全局 Otsu 误分割；因此 `MaxGain` 必须作为可调参数（默认 `4.0`，高信噪比可放宽）并输出 `ClampedPixelRatio` 告警。

### S3：非多项式多光源波纹阴影 + 15 个中小暗目标

| 方法 | BgCV(%) ↓ | CNR ↑ | Otsu Dice ↑ | HaloΔ ↓ | 单帧耗时 (ms) |
| :--- | ---: | ---: | ---: | ---: | ---: |
| Raw Input | 24.54 | 2.55 | 0.111 | 13.33 | — |
| Current: `Gaussian(k=51)` | 3.76 | 9.58 | 0.989 | 16.86 | 5.48 |
| Proposed A: `Poly3-IRLS` | 22.88 | 2.69 | 0.113 | 9.43 | 12.32 |
| **Proposed B: `MorphBgDiv`** | **5.59** | **10.43** | **0.963** | **0.74** | **11.29** |

> **互补结论**：`PolynomialSurface`（全局平滑暗角/大工件零 Halo）与 `MorphologicalBackground`（局部多光源复杂阴影）形成完整工业互补，缺一不可。

### S4：`CV_32F [0, 1]` 浮点图白板平场除法 Bug 验证

| 状态 | BgCV(%) ↓ | Otsu Dice ↑ | 输出值域 |
| :--- | ---: | ---: | :--- |
| Raw Input `[0, 1]` | 24.84 | 0.475 | `[0.186, 0.845]` |
| Current (`+1.0` 硬编码 Bug) | **17.06** | 0.630 | `[0.120, 0.456]` |
| **Fixed (相对量纲 `eps`)** | **0.00** | **1.000** | `[0.203, 0.670]` |

---

## 5. C# 源码改造建议方案

建议立项改造，优先级 **高（P1）**，完全向后兼容现有 `DivideByBackground` / `GaussianModel` / `MorphologicalTopHat` 默认契约，按以下三层推进：

1. **提取纯托管核心引擎 `ShadingCorrectionEngine.cs`（零 OpenCV 依赖，可在 Spark 本地跑通 100% 单元测试）**：
   - 实现归一化坐标 2D 多项式设计矩阵与 Cholesky / 岭正则化求解器（支持 2 阶 / 3 阶）+ 极性感知 Tukey-IRLS；
   - 实现安全平场增益计算与诊断统计逻辑（`SafeFlatFieldDivide` 标量/Span 核、`ClampedPixelRatio`、`BgMin`/`BgMax`）。
2. **升级 `ShadingCorrectionOperator.cs` 与 `ShadingCorrectionExactImageContractProvider.cs`**：
   - 新增两个 `Method` 枚举项：`PolynomialSurface`（鲁棒 2D 多项式拟合平场）与 `MorphologicalBackground`（降采样形态学背景包络平场）；
   - 新增可选高级参数（均有安全默认值，不破坏旧工程）：
     - `PolynomialOrder`（`2 | 3`，默认 `2`）
     - `ForegroundPolarity`（`Auto | DarkForeground | BrightForeground`，默认 `DarkForeground`）
     - `MaxGain`（`double`，默认 `4.0`，范围 `1.0..20.0`）
     - `DarkOffset`（`double`，默认 `0.0`）
     - `TargetLevelMode`（`BackgroundMedian | BackgroundMean | Fixed`，默认 `BackgroundMedian`）与 `TargetLevel`（默认 `180.0`）
     - `DownsampleFactor`（`int`，默认 `4`，范围 `1..16`）
   - 修复 `DivideByIlluminationModel` 在 `CV_32F`/`CV_64F` `[0, 1]` 浮点域的 `+1.0` 硬编码失真问题；
   - 输出新增诊断字段：`BackgroundMin`、`BackgroundMax`、`BackgroundMean`、`ClampedPixelRatio`、`AppliedTargetLevel`；
   - 同步更新 `ShadingCorrectionExactImageContractProvider`、声明 `[OperatorGenerationDependency(typeof(ShadingCorrectionEngine))]`、补充 `[OperatorParameterRule]` 并运行 `OperatorDocGenerator` 保持目录同步。
3. **补齐双层测试**：
   - 纯托管单测 `ShadingCorrectionEngineTests.cs`（覆盖 2/3 阶多项式 IRLS 抗大面积前景污染、极性切换、`MaxGain` 限幅、`[0, 1]` 浮点域精确还原）；
   - OpenCV 端到端测试 `ShadingCorrectionOperatorTests.cs`（覆盖新增两种方法、`CV_32FC1/C3` 浮点平场修复、`LumaOnly`/`PerChannel` 契约及诊断字段）。
