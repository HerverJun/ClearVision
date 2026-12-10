# CameraCalibrationOperator 深度拆解与工业级改进调研

> 调研对象：`ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/CameraCalibrationOperator.cs`（v1.1.0，628 行）  
> 下游契约：`CalibrationBundleV2.cs`、`IntrinsicsCalibrationRuntime.cs`（已原生兼容 0/4/5/8/12/14 参数 Brown-Conrady 畸变系数）  
> 依赖版本：`OpenCvSharp4 4.9.0.20240103`（原生支持 `FindChessboardCornersSB`、`CalibrateCameraRO`、`CalibrationFlags.FixK3` / `RationalModel`）

---

## 1. 源码拆解（核心逻辑、隐含假设与产线翻车点）

### 1.1 核心数学与 OpenCV 执行链路
1. **双模式分流**：
   - `SingleImage`：仅灰度化 → 检测角点 → 亚像素精修（容差 `0.1`）→ 绘制预览图，强制输出 `Accepted = false` 的 `TransformModelV2.Preview` 束。
   - `FolderCalibration`：遍历文件夹下图像（强制全图同分辨率）→ 逐图检测角点并精修（容差 `0.001`）→ 校验有效样本数 $\ge 12$ → 调用张正友法 `Cv2.CalibrateCamera` 求解 5 参数 Brown-Conrady 模型 $(k_1, k_2, p_1, p_2, k_3)$ → 单轮离群视图剔除与重算 → 门禁验收（`MeanError <= 0.35 && MaxError <= 0.60`）。
2. **角点提取**：
   - `Chessboard`：调用旧版 `Cv2.FindChessboardCorners(..., AdaptiveThresh | NormalizeImage | FastCheck)`，失败后去掉 `FastCheck` 重试一次；检出后再执行固定 `Size(11, 11)` 窗口的 `Cv2.CornerSubPix`。
   - `CircleGrid`：写死 `Cv2.FindCirclesGrid(..., FindCirclesGridFlags.SymmetricGrid)`，不支持工业主流的非对称圆点阵（`AsymmetricGrid`）。

### 1.2 隐含假设与硬编码参数
| 位置 | 硬编码 / 隐含假设 | 工程隐患 |
|---|---|---|
| `TryFindCalibrationCorners` (L434–447) | 依赖传统二值化四边形轮廓检测 `FindChessboardCorners`，无 `FastCheck` 回退无超时保护 | 遇到局部反光、光照渐变或模糊时检出率骤降；且在强反光失败图上会陷入四边形组合搜索爆炸，单帧耗时飙升至数秒甚至近十秒 |
| `CornerSubPix` (L138 / L247) | 搜索半径写死 `Size(11, 11)`（$23\times 23$ px），且单图模式容差 `0.1` 与文件夹模式 `0.001` 不一致 | 格距较小时窗口跨入邻格导致梯度拉偏；离焦模糊+低对比度下小窗易受噪声主导，亚像素精度大幅退化 |
| `TrySolveCalibration` (L505) | 写死 `CalibrationFlags.None`（自由 5 参数，盲目释放 $k_3$），无 `FixK3` / `RationalModel` / `CalibrateCameraRO` 选项 | 常规镜头四角覆盖不足时 $k_3$ 极易过拟合翘尾；短焦广角镜头（4–6mm）下 5 参又拟合不足（而下游 `IntrinsicsCalibrationRuntime` 早已支持 8 参 Rational 模型） |
| `ExecuteFolderCalibration` (L280–307) | 单轮非鲁棒离群视图剔除 `Math.Max(0.60, MeanError * 1.8)` | 初次 L2 求解受脏图污染会抬高 `MeanError`，触发统计学 **Masking 效应**，导致中等脏图（0.4–1.0 px）逃逸并污染最终内参 |
| 质量门禁 (L309–312) | 仅校验 `samples >= 12 && Mean <= 0.35 && Max <= 0.60` | 缺乏空间覆盖率、倾角多样性与内参不确定度（$\sigma_{f_x}, \sigma_{c_x}$）校验，操作员居中正拍即可轻松拿到“假绿灯”，产线边缘测量直接翻车 |
| `CircleGrid` (L452) | 写死 `SymmetricGrid`，且对称标定板无 180° 顺序一致性检查 | 无法使用工业高精度标定最常用的非对称圆点阵（如 `4x11`） |

### 1.3 产线高频翻车点
1. **金属/玻璃标定板局部反光与暗角**：传统自适应二值化直接破坏黑白格连通性，不仅漏检率高，失败图还会导致整个标定流程卡死几十秒。
2. **离焦模糊与低对比度**：固定 `11×11` `CornerSubPix` 亚像素定位漂移逼近 1 px，标定精度丧失。
3. **少量手抖/重影脏图混入**：单轮 `Mean * 1.8` 漏删次重脏图，拉偏焦距 $f_x$ 与主点 $(c_x, c_y)$，造成全视场数像素系统误差。
4. **操作员居中平拍“假绿灯”**：板内重投影低至 `0.05 px` 轻松过门禁，但自由 $k_3$ 在图像四角剧烈外推爆炸（数十至数百像素失真）。

---

## 2. 工业界经典改进方案

拒绝不可控的学术玩具，选用工业视觉（HALCON / OpenCV 4 / 工业精密标定规范）公认确定性强、可直接用 `OpenCvSharp4 4.9` 落地的三段式改进：

1. **检测端升级：Radon 扇区鞍点检测（`FindChessboardCornersSB`）**
   - 基于 Duda & Frese (BMVC 2018) 的对称扇区滤波与局部鞍点亚像素精修，对光照渐变、局部眩光、离焦模糊与强畸变具有天然不变性，且无需固定窗 `CornerSubPix`。
   - 策略：先以 `NormalizeImage | Accuracy` 快速检测，失败时回退 `Exhaustive`；同时开放 `AsymmetricCircleGrid` 支持。
2. **求解端鲁棒化：迭代 MAD 离群视图剔除 + 自适应畸变模型（`FixK3` / `RationalModel` / `CalibrateCameraRO`）**
   - 将单轮 `max(0.60, Mean * 1.8)` 替换为**迭代中位数绝对偏差（MAD）**门限 `max(0.20, median + 3.0 * 1.4826 * MAD)`，按最差优先逐轮剔除直至收敛（下限保护 `MinValidFolderSamples`），彻底消除 Masking 效应。
   - 增加 `DistortionProfile` 参数：`Standard4`（默认对常规/边缘覆盖不足镜头启用 `FixK3` 防翘尾）、`Standard5`（5 参）、`WideAngle8`（`RationalModel` 8 参，下游已兼容）；可选 `UseReleasedObject` 调用 `CalibrateCameraRO` 补偿廉价/轻微翘曲标定板平面度误差。
3. **门禁端防呆：标定健康度诊断（空间覆盖率 + 倾角多样性 + 内参标准差）**
   - 统计角点在图像 $4\times 4$ 分区的覆盖率（建议 $\ge 75\%$）与四角覆盖数（建议 $\ge 3/4$）；
   - 由 `rvecs` 计算标定板法向量相对光轴的最大倾角（建议 $\ge 15^\circ$），消除焦距与物距的病态耦合；
   - 利用协方差/内参标准差检验焦距相对不确定度 $\sigma_{f_x}/f_x \le 0.8\%$，将“低重投影、真病态”的假绿灯直接拦截并输出明确补拍引导。

---

## 3. Python 沙盒对比实测

仿真环境：$1280\times 960$ 工业相机，$f_x=1050, f_y=1052, c_x=648.5, c_y=472.0$，中广角畸变 $k_1=-0.28, k_2=0.095, p_1=0.0012, p_2=-0.0008, k_3=-0.018$，$9\times 6$ 棋盘格（`25 mm`），基于精确逆向射线投射渲染。脚本见 [`benchmark_calibration.py`](./benchmark_calibration.py)，完整原始数据见 [`benchmark_metrics.json`](./benchmark_metrics.json)。

### 3.1 实验 A：角点检测端压力测试（18 视角 × 3 场景 + 极端失败耗时）

| 场景 | Baseline 检出率 | Improved (SB) 检出率 | Baseline 亚像素 RMSE | Improved (SB) RMSE | Baseline 耗时/帧 | Improved 耗时/帧 |
|---|---:|---:|---:|---:|---:|---:|
| Clean（洁净） | 18/18 (100%) | 18/18 (100%) | 0.125 px | **0.081 px (-35%)** | 3.7 ms | 127.2 ms |
| Specular+Vignette（反光+暗角） | 13/18 (72.2%) | **17/18 (94.4%)** | 0.146 px | **0.131 px** | 2,897.8 ms | **145.3 ms (快 20×)** |
| LowContrast+Blur（低对比度+离焦） | 18/18 (100%) | 18/18 (100%) | 0.948 px | **0.207 px (精 4.6×)** | 51.4 ms | 126.7 ms |
| ExtremeGlare 失败图（最坏耗时） | — | — | — | — | 6,405.8 ms | **373.9 ms (快 17×)** |

### 3.2 实验 B：求解端脏图污染测试（15 正常图 + 3 级脏图 `[2, 7, 13]`）

| 指标 | Baseline（单轮 `Mean*1.8`） | Improved（SB + 迭代 MAD） | 改进幅度 |
|---|---:|---:|---|
| 剔除脏图索引 | `[2, 7]`（漏删 `13`） | **`[2, 7, 13]`（100% 召回）** | 消除 Masking 漏删 |
| 重投影误差 Mean / Max | 0.144 / 0.453 px | **0.068 / 0.124 px** | -53% / -73% |
| 焦距误差 $|\Delta f_x|$ | 1.173 px | **0.177 px** | **精度提升 6.6×** |
| 主点误差 $|\Delta c_x|$ | 1.636 px | **0.641 px** | **精度提升 2.6×** |
| 全视场去畸变 RMSE / Max | 2.335 / 8.105 px | **0.714 / 1.799 px** | **-69% / -78%** |
| 求解总耗时 | 73.1 ms | 92.6 ms | +19.5 ms（离线可忽略） |

### 3.3 实验 C：操作员居中低倾角误操作（15 张居中图，覆盖率 25%，最大倾角 7.1°）

| 指标 | Baseline（自由 5 参 + 仅重投影门禁） | Improved（`FIX_K3` + 健康度门禁） | 说明 |
|---|---:|---:|---|
| 板内重投影 Mean / Max | 0.051 / 0.193 px | 0.051 / 0.193 px | 仅看板内误差极易产生假象 |
| 拟合 $k_3$（真值 `-0.018`） | **`+2.024`（严重过拟合）** | `0.000`（锁定抑制） | 杜绝高次项翘尾 |
| 全视场去畸变 RMSE / Max（四角） | 47.98 / **253.44 px** | **3.27 / 11.77 px** | 四角失真降低 **21.5×** |
| 门禁判定结果 | **`Accepted = True`（假绿灯放行！）** | **`Accepted = False`（精准拦截）** | 检出覆盖率/四角/倾角不达标 |

![CameraCalibrationOperator 对比实验结果](./comparison_results.png)

---

## 4. 后续 C# 源码改造建议（优先级：高 P1）

`CameraCalibrationOperator` 处于所有测量、定位与去畸变链路的源头，改造收益极高且与下游 `CalibrationBundleV2` / `IntrinsicsCalibrationRuntime` 完全向后兼容（零破坏性）：

1. **纯托管核心抽取（便于 Spark 本地零 OpenCV 单测）**：新增 `CalibrationHealthEvaluator`（纯托管计算 4×4 空间覆盖率、四角覆盖、法向量倾角统计与迭代 MAD 视图筛选逻辑），在 Spark 本地直接跑满纯逻辑单元测试。
2. **算子参数增量扩展（默认兼容旧配置）**：
   - `DetectorMode`：`SectorBasedSB`（新推荐）/ `Classic`（向后兼容）；
   - `PatternType` 增补 `AsymmetricCircleGrid`；
   - `DistortionModelProfile`：`Auto`（按覆盖率与镜头畸变自动选 `FixK3` 或 5 参）/ `Standard4_FixK3` / `Standard5` / `Rational8`；
   - `EnableHealthGate`（默认开启，在 `Diagnostics` 与输出字典中输出 `CoverageRatio`、`CornersCovered`、`MaxTiltDeg` 及补拍建议）。
3. **工程细节修补**：统一单图与文件夹模式的 `CornerSubPix` 容差（`0.001`），并为 `Classic` 路径实现基于相邻角点距的自适应窗口尺寸；同时执行 `OperatorDocGenerator` 同步算子目录并在 `CameraCalibrationOperatorTests.cs` 补齐 `ExecuteAsync` 端到端测试。
