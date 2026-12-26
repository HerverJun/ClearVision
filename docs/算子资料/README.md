# 算子资料

`docs/算子资料/` 是 ClearVision 算子文档的唯一正式源，包含算子目录、算子名片、算子手册、版本记录与专项说明。

## 正式入口

- [算子资料导航](./导航.md)
- [算子目录](./算子目录.md)
- [算子名片索引](./算子名片/CATALOG.md)
- [算子手册](./算子手册.md)
- [算子变更记录](./算子变更记录.md)
- [算子文档现状对齐说明](./算子文档现状对齐说明-2026-04.md)
- [测量类算子精度升级说明](./测量类算子精度升级说明-2026-04.md)

## 当前口径

- 正式算子：157 个（含 156 个 `package-public` 公开算子与 1 个 `package-internal` 包内算子 `FrameChangeTrigger`）。
- 枚举与兼容映射：`OperatorType` 共 162 项，除 157 个正式算子外含 3 个兼容别名（`Preprocessing`、`GaussianBlur`、`OnnxInference`）与 2 个已禁用历史占位（`ModbusRtuCommunication`、`MqttPublish`）。
- 正式名片目录：`docs/算子资料/算子名片/`（157 张正式算子名片，与 `算子目录.json` 一一对应）。
- 英文路径兼容镜像：`docs/operators/`（供前端与自动化测试读取 `catalog.json`）。

## 维护规则

- 新增或修改算子元数据/源码后，运行 `scripts/OperatorDocGenerator/OperatorDocGenerator.csproj` 自动同步 `docs/算子资料/`、`docs/operators/`、`docs/CATALOG.md`、`docs/OPERATOR_CATALOG.md`、`docs/CHANGELOG.md` 与四轴质量报告。
- 不直接手改 `docs/operators/` 镜像文件。
- 外部沟通统一使用 157 个正式算子（或 156 个公开算子）口径；兼容别名只用于历史流程反序列化，不计为额外产品能力。
- 算子质量结论须引用 `quality/evals/reports/operator_quality_four_axis.md` 或专项证据报告。
