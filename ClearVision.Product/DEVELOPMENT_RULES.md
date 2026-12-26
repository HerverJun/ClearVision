# ClearVision 开发规则

> 规则版本：v2.1

## 规则 1：代码与文档同步

文档主入口统一为 `docs/README.md`，不再维护分散的临时计划目录或根目录算子镜像。

### 当前文档事实源

- 文档总入口：`docs/README.md`
- 项目总览：`docs/项目总览.md`
- 使用、部署与硬件指南：`docs/参考资料/指南/README.md`
- 算子文档正式源：`docs/算子资料/`（英文路径镜像 `docs/operators/` 由生成器同步）
- 架构与运行时契约：`docs/runtime/`、`docs/frontend/`、`docs/engineering/`、`docs/operator-library/`

### 适用范围

- 代码、配置、项目结构、脚本或 CI 修改。
- API、运行时契约、算子行为、Station 同步、部署方式、质量门禁或用户工作流变化。

### 执行要求

1. **修改前**：通过 `docs/README.md` 确认受影响的正式文档域。
2. **修改后**：
   - 用户可见行为变化：同步更新 `README.md`、`docs/参考资料/指南/用户指南.md` 或相关指南。
   - 开发者契约变化：同步更新 `docs/runtime/`、`docs/frontend/`、`docs/engineering/` 或 `docs/operator-library/`。
   - 算子源码、属性或 `OperatorEnums.cs` 变化：运行 `scripts/OperatorDocGenerator/OperatorDocGenerator.csproj` 同步 `docs/算子资料/`、`docs/operators/` 及 `quality/evals/reports/operator_quality_four_axis.*`。
   - 仅内部重构或测试桩调整且无外部行为/契约变化时，无需改动文档。

## 规则 2：代码注释规范

- 公共 API、跨模块契约和复杂生命周期逻辑应提供清晰的 XML 文档注释或行内说明。
- 注释解释设计意图、边界条件与风险，不复述显而易见的语句。
- 并发控制、取消传播、非托管资源释放（`ImageWrapper` / `MatPool`）、Station 同步与持久化恢复逻辑须写明维护约束。
- 不在源码注释、文档或测试报告中写入本机绝对路径、个人账号信息或敏感凭据。

## 规则 3：仓库整洁约束

- 临时发布、诊断或验证产物统一写入已忽略的 `./.tmp/` 目录，不向根目录或 `docs/` 提交临时草稿、个人笔记与测试输出（`.trx`）。
- 提交前运行密钥扫描与编码/空白检查（`git diff --check`、`scripts/scan-secrets.ps1`）。
