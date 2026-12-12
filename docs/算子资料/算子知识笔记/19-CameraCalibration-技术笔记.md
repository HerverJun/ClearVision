# CameraCalibration 技术笔记

> **对应算子**: `CameraCalibrationOperator` / `OperatorType.CameraCalibration`
> **现行运行时契约**: `CalibrationBundleV2`
> **正式算子名片**: [`../算子名片/CameraCalibration.md`](../算子名片/CameraCalibration.md) | **总手册**: [`../算子手册.md`](../算子手册.md)

## 1. 现行主链核心机制（V2）

早期 V1/V1.5 的散装 `JSON/XML` 输出与旧版 `SingleImage` 行为已退役，当前仓库统一基于 **`CalibrationBundleV2`** 构建针孔相机标定主链：

1. **多靶标与高精度角点提取**：支持标准棋盘格（含传统 `FindChessboardCorners` + 亚像素细化与基于扇区的 `FindChessboardCornersSB` 模式）、对称圆点阵及**非对称圆点阵（`AsymmetricCircleGrid`）**。
2. **畸变模型分级（`DistortionProfile`）**：可根据镜头畸变强度与样本充裕度选择标准 5 参数径向-切向模型或高阶有理畸变模型，避免欠定过拟合。
3. **鲁棒离群视图剔除（`OutlierRejectionMode`）**：支持基于每帧 RMS 重投影误差的**迭代中位数绝对偏差（MAD）离群剔除**，自动过滤运动模糊、反光误检或姿态退化的标定图像后重拟合。
4. **覆盖率与健康度门禁（`EnableHealthGate`）**：对有效视图数量、视场四角/边缘空间覆盖率、姿态多样性及总体 RMS 重投影误差执行健康度诊断，未达标时显式给出诊断告警或门禁拦截，防止病态内参流入产线。
5. **标准下游交接**：标定产物统一封装为 `CalibrationBundleV2`（含内参矩阵 `K`、畸变系数 `D`、图像分辨率、误差统计与坐标系元数据），直接供 `CalibrationLoader`、`Undistort`、`CoordinateTransform`、`PixelToWorldTransform` 等下游算子消费。

## 2. 接入与调参建议

- 采集标定板图像时建议不少于 12~20 张，覆盖视场中心与四角，并包含 15°~35° 的俯仰/偏航倾斜姿态以充分激励焦距与主点解算。
- 现场光照不均或棋盘格边缘轻微模糊时，优先切换 `DetectorMode` 至 SB 扇区检测器并开启迭代 MAD 离群剔除。
- 精确参数列表、默认值、约束条件与输出端口定义请直接查阅 [`../算子名片/CameraCalibration.md`](../算子名片/CameraCalibration.md)。
