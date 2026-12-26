# 参考资料 · 指南索引

本目录存放 ClearVision 与当前代码现状同步的入门、使用、部署与硬件排障指南。

## 快速上手

- [项目说明](./项目说明.md) — 一页速览 ClearVision 能力、技术栈、仓库结构、环境要求与常用验证命令。
- [用户指南](./用户指南.md) — 面向工程师与操作员的 `StudioFrontend` 日常操作、快捷键与故障排查。
- [螺钉检测教程](./螺钉检测教程.md) — 搭建第一条视觉检测流程的实操示例。

## 部署、配置与工具链

- [部署指南](./部署指南.md) — 便携包脚本、诊断发布、MSIX 工程说明、CI/CD 发布流水线与数据目录。
- [ClearVision SDK 与依赖版本口径](./ClearVision-SDK与依赖版本口径.md) — `global.json`（`9.0.300 + latestPatch`）、中央包管理与验证口径。
- [ClearVision AI 密钥本地配置说明](./ClearVision-AI密钥本地配置说明.md) — Schema V3 `ai_models.json`、Windows DPAPI 密钥存储与 `AiFlowGeneration__*` 环境变量覆盖说明。
- [ClearVision.OperatorLibrary 快速开始与质量验证](./ClearVision.OperatorLibrary-快速开始与质量验证.md) — 独立 NuGet 算子包（`1.0.3`）打包、调用、smoke 测试与质量套件入口。

## 硬件接入

- [华睿相机 SDK 接入与排障指南](./硬件/华睿相机连接详细指导.md) — ClearVision 华睿（Huaray）相机接入文件映射、`MVSDK_Net` 调用顺序与常见故障排查清单。
