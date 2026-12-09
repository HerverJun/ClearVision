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

## Remote Linux Lightweight Environment (ARM64 / 2GB)
- 当运行环境为 Linux 且无 `.NET SDK` / `Node.js`（或内存受限 ≤ 2GB）时生效；本机 Windows 仍严格遵守上文全部构建与测试门禁。
- **职责边界**：仅执行代码阅读、方案设计、定向源码/文档编辑与静态检查（如 `git diff --check`、文本检索）；禁止在容器内安装 `.NET` / `Node.js` / `NuGet` / `npm` 依赖，禁止强跑 `.ps1`、`dotnet build/test`、`npm`、`playwright` 或 `OperatorDocGenerator`。
- **Git 与钩子**：始终基于 `main` 新建独立分支提交并推送，不直接推送 `main`；远程不要安装会调用 `dotnet` 的 `.githooks/pre-commit`（若修改了算子源码/属性/枚举，在交接说明中注明需由装有 `.NET 8 SDK` 的环境如 Spark Linux 或本机 Windows 运行 `OperatorDocGenerator` 同步算子目录）。
- **交付与验收**：未在远程执行的构建、单测及写磁盘实测必须明确标注 `NOT RUN (remote Linux)`，并在完成说明中列出供本机 Windows 执行的精确验收命令（如 `./scripts/run-dotnet-test-serial.ps1 ...`、`npm run typecheck/test:unit`、`test:studio-smoke`）。

## Remote Linux Development Environment (Spark / .NET 8 SDK)
- 当运行环境为已安装 `.NET 8 SDK`（及可选 `Node.js`）的远程 Linux 开发机（如 Spark ARM64 Linux）时生效；不适用上文“禁止运行 `OperatorDocGenerator`”的轻量容器限制，本机 Windows 仍严格遵守全部构建与测试门禁。
- **构建与算子目录同步**：
  - 跨平台构建须加 `-p:EnableWindowsTargeting=true`（ARM64 需配合 `-p:PlatformTarget=AnyCPU`）；禁止提交因 Linux 环境产生的无关 `packages.lock.json` 变更。
  - 凡修改 `Operators/`、算子属性/枚举、`OperatorEnums.cs` 或 `OperatorDocGenerator`，推送 PR 前须运行 `dotnet run --project scripts/OperatorDocGenerator/OperatorDocGenerator.csproj -p:PlatformTarget=AnyCPU -p:EnableWindowsTargeting=true -- .` 同步目录/变更记录/四轴报告文件（复跑一次确认幂等，仅提交 `docs/`、`quality/evals/reports/`、`算子资料/` 下的生成产物），避免 GitHub CI 在 `Verify Operator Catalog Sync` 中断。
- **测试与云端闭环**：
  - 本地必跑非 OpenCV / 非 WinForms 的纯托管 `net8.0` 单测与 `StudioFrontend`（`typecheck` / `test:unit`）；涉及 OpenCV 算子新增模式或参数时，须同步在对应 `*OperatorTests.cs` 补齐 `ExecuteAsync` 端到端测试并确保测试项目 0 错误编译，由 GitHub Windows CI 执行实测。
  - 始终基于 `main` 新建独立分支提交并推送，不直接推送 `main`；推送 PR 后主动跟踪 GitHub CI 与自动代码审查（如 Codex）反馈并修复带复现路径的真实缺陷，待 CI 全绿后再提请合入；本地未运行的 Windows/OpenCV 实测须明确标注 `NOT RUN (remote Linux)`。
