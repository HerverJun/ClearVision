---
title: "ClearVision AI 密钥本地配置说明"
doc_type: "guide"
status: "active"
topic: "secret-management"
created: "2026-04-29"
updated: "2026-12-21"
---

# ClearVision AI 密钥本地配置说明

ClearVision 已重构为 **Provider-First** AI 配置架构（PR #53 / PR #59）：

1. **运行时配置与密钥存储（推荐日常使用）**：
   - 服务商、模型清单与角色路由持久化于应用运行目录下的 `ai_models.json`（Schema V3，备份为 `ai_models.json.previous`）。
   - API Key 由 `AiApiKeySecretStore` 使用 **Windows DPAPI**（`ProtectedData`，`DataProtectionScope.CurrentUser`）加密保存在 `ai_model_secrets/` 目录中；HTTP 接口只返回掩码与 `hasApiKey` 状态，不回传明文。
   - 首次启动会自动检测并迁移旧版 `ai_config.json`。
   - 推荐直接通过界面“**设置 → AI 模型**”录入服务商与密钥，无需手改 JSON。

2. **`appsettings.json` 与环境变量默认值（初始化 / 自动化场景）**：
   - `ClearVision.Product/src/ClearVision.Product.Desktop/appsettings.json` 只保留非敏感默认值，`AiFlowGeneration.ApiKey` 必须留空。
   - 本地开发或 CI 需要通过环境变量覆盖启动初始默认选项时，可使用：

```powershell
$env:AiFlowGeneration__ApiKey = "<YOUR_API_KEY>"
$env:AiFlowGeneration__Provider = "OpenAI"
$env:AiFlowGeneration__Model = "deepseek-chat"
$env:AiFlowGeneration__BaseUrl = "https://api.deepseek.com/chat/completions"
```

## 安全注意事项

- 真实 key 只允许存在于用户界面录入的 DPAPI 加密存储、个人用户环境变量、受保护的 secret store 或 CI secrets 中。
- **不要**把真实 key 写入 `appsettings.json`、`ai_models.json`、`ai_config.json`、测试结果、日志、截图或审计文档。
- 曾泄漏的 key 应视为失效凭据，由服务商控制台人工吊销或轮换。
- 提交前可运行 `& "./scripts/scan-secrets.ps1"` 做当前工作区扫描。
