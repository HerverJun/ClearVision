# Undistort 技术笔记

> **对应算子**: `UndistortOperator` / `OperatorType.Undistort`
> **现行运行时契约**: `CalibrationBundleV2`（兼容 `CalibrationLoader` 输出）
> **正式算子名片**: [`../算子名片/Undistort.md`](../算子名片/Undistort.md) | **总手册**: [`../算子手册.md`](../算子手册.md)

## 1. 现行主链核心机制（V2）

早期 V1/V1.5 的隐式散装文件回退路径已收敛，当前 `Undistort` 统一消费 **`CalibrationBundleV2`** 标定包执行针孔镜头畸变校正（鱼眼镜头请使用专属的 `FisheyeCalibration` + `FisheyeUndistort` 链路）：

1. **映射表预计算与重映射**：基于标定包中的内参矩阵 `K`、畸变系数 `D` 及最优新相机矩阵（支持 `Alpha` 自由缩放系数在“裁剪黑边 `0`”与“保留全视场像素 `1`”之间权衡），通过 `Cv2.InitUndistortRectifyMap` 构建像素映射表并用 `Cv2.Remap` 完成插值重采样。
2. **映射缓存加速热路径**：在输入图像分辨率、标定包指纹与 `Alpha`/插值参数不变的连续产线检测周期内，复用预计算的 `map1`/`map2` 映射矩阵，避免逐帧重复解算畸变逆映射。
3. **分辨率与模型一致性校验**：执行前严格核对输入图像尺寸及标定包镜头模型类型（拒绝将鱼眼模型误喂给针孔 `Undistort`），防止静默几何失真。

## 2. 接入与调参建议

- 推荐标准连线：`CalibrationLoader`（加载已签收的 `CalibrationBundleV2` 文件） -> `Undistort.CalibrationData`，并与待测图像一同输入 `Undistort`。
- 若下游连接高精度几何测量（`CaliperTool`、`CircleMeasurement`、`LineMeasurement`），建议固定 `Alpha = 0`（或显式传入更新后的新内参），插值优先采用双线性 `Linear` 或双三次 `Cubic`，切勿使用最近邻插值以免破坏亚像素灰度梯度连续性。
- 精确参数列表、输入输出端口与图像位深合同请查阅 [`../算子名片/Undistort.md`](../算子名片/Undistort.md)。
