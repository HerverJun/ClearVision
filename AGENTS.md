# AGENTS

## .NET Test Runs
- Never start more than one `dotnet test` process at a time for the same `.csproj`. Tests for different projects may run in parallel only when their build outputs, result directories, and external resources (such as databases, ports, PLCs, or devices) are isolated.
- For targeted .NET test runs, prefer `./scripts/run-dotnet-test-serial.ps1` so multiple `FullyQualifiedName` filters are merged into one invocation and the project lock prevents collisions.
- Invoke that script from the current PowerShell shell with `& "./scripts/run-dotnet-test-serial.ps1" ...`; never wrap it with `powershell.exe -File`, because that mode can leave leaked child processes and make Codex appear stuck.
- Prefer fixed preset scripts when they match the task:
  `./scripts/run-tests-services-regression.ps1`
  `./scripts/run-tests-phase42-regression.ps1`
  `./scripts/run-tests-plc-regression.ps1`
  `./scripts/run-tests-desktop-endpoints.ps1`
- If several test classes need validation in the same test project, pass them together via repeated `-FullyQualifiedName` values instead of spawning parallel test commands.
- After the same project has already built successfully in the current session, prefer `-NoBuild -NoRestore` on follow-up runs.

## Screenshots
- When a task needs screenshots, prefer the built-in browser. Use Computer Use only when the browser cannot perform the required interaction or capture.

## Temporary Build Output
- For ad hoc `dotnet publish` or packaging verification, write temporary output only under `./.tmp/publish-check/` or outside the repo.
- Treat `./.tmp/publish-check/` as disposable scratch space: clean it up after verification unless the user asks to keep it.
- Do not create new unignored temp publish directories in the repo root.

## Example
```powershell
./scripts/run-dotnet-test-serial.ps1 `
  -Project "ClearVision.Product/tests/ClearVision.Product.Tests/ClearVision.Product.Tests.csproj" `
  -FullyQualifiedName FlowExecutionServiceTests,ConnectionPoolManagerTests,InspectionRuntimeCoordinatorTests `
  -NoBuild `
  -NoRestore
```

## Anti Over-Defense Rules (StudioFrontend)
- 写任何防御分支前，必须能写出触发它的具体用户操作路径；写不出就不写。
- 只防三类后果：数据丢失、持久化状态错误、越权。UI 短暂不一致不写防御代码。
- 不重复防御：会话代次只在 `apiClient` 处理（单步请求不在 store 手写 `sessionEpoch` 对比；仅多步串行写操作如 `saveProject` 在入口捕获一次 `stepOpts = captureApiSessionSnapshot()` 传给各步，由 `apiClient` 统一抛 `StaleSessionError`）；HTTP 写操作权限只靠 UI 禁用 + 后端 403（仅保留 `markDirty`、全局快捷键、`canPreviewDraft` 零请求约束这类非按钮本地门控）；并发只靠 `expectedPersistenceRevision`。
- 写操作失败直接抛 `ApiError`，用统一的 `describeApiError` 映射提示；只有需要特殊 UI 的错误（如 409 版本冲突保留输入）才单独处理。
- 删除、保存、导入这类写磁盘路径，必须在干净环境下真实跑一遍。
- 方案一页以内，必须包含“本轮不做”清单。评审意见只收“带复现路径的真实缺陷”和“可删除代码”，假设性边界进 backlog。
- 每个切片 Vitest 控制在约 200 行内，只测状态契约与纯逻辑；仓库只维护一份主线 E2E 冒烟测试，不写一次性 scratch E2E；E2E 禁止修改应用数据目录或环境，只能通过 API 或 UI 操作。
- 单文件超过 600 行必须拆分；测试行数超过业务行数时先停下复查。
- 完成报告不超过 30 行：改动、真实测试结果、已知限制。
