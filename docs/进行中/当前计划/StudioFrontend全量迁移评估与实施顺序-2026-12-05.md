# StudioFrontend 全量迁移评估与实施顺序

2026-12-05 · 覆盖工程、流程、检测、追溯、监控、AI、设置七个入口。保留明暗主题、朱砂色主操作、带文字的判定色和左参数、中画布、右预览的布局，优先升级配置、调试和追溯体验。[旧版工作台](../../../quality/evidence/ai-webview2-release/flow-canvas-dpi-1-dark.png) · [七个入口](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/index.html)

## 实施顺序

| 阶段 | 交付与验收 |
| --- | --- |
| M1 工程与账号 | 已完成（M1-A、M1-B、S0）。沿用账号权限、工程管理及 JSON 导入导出。 |
| M1-C 草稿与保存（串行） | `saveProject` 发请求前记录 `flowRevision`（含无参 `markDirty()` 自增，覆盖后续全局变量与判定修改），仅在保存成功且版本未变时同时清除 `dirty` 与该工程本机草稿。验收保存期间再次编辑仍提示未保存，重开可恢复新编辑，再次保存后可见最新值。「重载」和「刷新权威版本」遇未保存修改先确认，取消后保留画布。 |
| M1-C 本机草稿 | 砍掉旧版定时备份，不强绑跨旧入口恢复。仅编辑落定防抖写本机草稿（通过 `new LocalDraftStorage({ userProvider: () => auth.user })` 或等价同键 `cv_local_draft:v1:<用户>:<工程>` 实现，避免默认单例读 `window.currentUser` 失效），并在保存成功且版本未变时按工程清草稿。验收编辑后关窗或异常退出，同用户重开新版工作台可恢复最后一次已完成的编辑，无需另加关窗保护。 |
| M2-A 工作台闭环（接 M1-C 串行） | 复用画布和参数依赖规则，补 ROI、全局变量、最终判定。保存并重开同一工程，核对参数、连线与判定一致。158 个算子按参数编辑器类型选代表验收。 |
| M2-B 设备三页（可与 M2-A 并行） | 相机、PLC、TCP 无画布强依赖，可在 M2-A 串行期同步并行启动，各自验收配置保存、重开与调试。 |
| M3 检测、追溯、监控 | 单次与连续检测可停止、可续读事件，停机原因可追到对应记录。追溯保留工程与工站来源、筛选、基线对比及范围明确的证据导出。监控区分正式包与测试包、命令下发与执行回执。同期升级运行保护、文件存储、工站通讯。 |
| M2-C 长尾功能（后置至 M3 之后） | 用代表工程验收模板、参数推荐与撤销、平面及 N 点标定、线序辅助、子图入口和工站运行包导出，避免长尾项卡住 M3 主干验证。 |
| M4-A AI 与默认入口 | 模型配置与 Agent V2 一起验收选样图、试跑标注、取消、断流后显式重试、离线提示及人工应用。仅栈顶 AI 提交可一次撤销。补齐常规、用户、数据库维护，十个业务 Tab 均通过新版验收后正式切默认。 |
| M4-B 独立退役 | 默认切换后一个发布周期内无 P0、无回退使用，再移除旧壳、AI V1、Pilot、已替代面板及历史 FrontendV2。先迁走全部 `@legacy` 依赖，包括 `flowCanvas.js`、`webMessageBridge.js`、`operatorVisuals.js`、`imagePixelProbe.mjs` 及若仍复用的 `localDraftStorage.js`，保留有效构建守卫并验证新版可独立发布、启动。 |

**切默认定案**　采用 M4-A 完备后一次切默认，不做阶段性提前切默认与跨旧页往返。双线防漂靠冻结旧 `wwwroot` 非 P0 改动及每里程碑合回主干，旧入口仅保留作回退能力。

## 设置中心

保留左侧目录，先显示当前对象和状态，同一作用范围只留一个保存入口。现有接口给不出的字段列入 backlog，本轮不做 UI。下表路径统一以 `/api` 为前缀。[相机旧图](../../../quality/evidence/ai-webview2-release/formal-dpi-1-light-settings-cameras.png) · [PLC 旧图](../../../quality/evidence/ai-webview2-release/formal-dpi-1-light-settings-communication.png) · [现有接口](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/features/settings/settingsApi.js)

| 业务 Tab | 新界面应能完成的任务 | 依赖的现有接口 |
| --- | --- | --- |
| 相机管理 | 发现、绑定后再展开曝光与触发参数，预览、保存并重开，保留标定入口。 | `GET /cameras/discover` 与 `GET /cameras/discover/{huaray,hikvision}`，`GET/PUT /cameras/bindings`，`/cameras/continuous-preview/` 下的启动、帧、心跳、停止，`POST /cameras/soft-trigger-capture`，`POST /trigger-input/learn-enter-device`、`GET /trigger-input/serial-photoelectric-ports`、`POST /trigger-input/test-serial-photoelectric` |
| PLC 通讯 | 按当前协议改地址映射并整块保存，连接测试只提交已保存的 `ProfileId`。 | `GET/PUT /plc/settings`（整块保存 `Communication`，带 `expectedRevision`，保持同范围单保存入口）、`POST /plc/test-connection` |
| TCP 通讯 | 按客户端或服务端展示字段，区分配置保存与即时收发。 | `GET/PUT /tcp/profiles`，其 `/{id}/` 下的 `status`、`connect`、`disconnect`、`send`、`frames`、`POST /tcp/profiles/{id}/frames/clear`、`server/start`、`server/stop` |
| 工站通讯 | 并列显示已保存配置与当前进程的监听配置，分别提示 Studio、本机 Station 是否需重启，保留受控 Token 分发。端口实时可达性列入 backlog。 | `GET/PUT /station-communication/settings` 返回 `currentRunning`、`requiresRestart`，`POST /station-communication/token` |
| 生产运行保护 | 把连续 NG、缺料超时阈值与检测页的实际停机原因对应。 | `GET/PUT /settings`（保存范围 `runtime`，保存需带 `expectedRevision`） |
| 文件存储 | 配置图像目录、留图策略和保留天数，查看该目录所在磁盘的可用空间。 | `GET/PUT /settings`（`storage`，保存需带 `expectedRevision`）、`GET /settings/disk-usage` |
| 数据库维护 | 先看健康与备份，再针对明确目标执行恢复、修复或清理。 | `GET /settings/database/status`，`POST /settings/database/{backup,restore,repair,cleanup}` |
| AI 模型 | 区分服务商共享连接、所选模型和生效角色，保留发现、批量添加、测试与激活。 | `/ai/models` 及测试、激活、默认角色操作，`/ai/providers`、`/ai/providers/discover`、`/ai/providers/{id}/models/batch`，`POST /ai/{endpoint-preview,reasoning-support}`、`GET /ai/persistence-health` |
| 常规设置 | 保存标题、主题与重置，改密复用账号入口，开机自启标明安装器依赖。 | `GET/PUT /settings`（`general`，保存需带 `expectedRevision`）、`PUT /settings/theme`、`POST /settings/reset`、`POST /auth/change-password` |
| 用户管理 | 管理账号与角色，启停、重置密码和保存全局安全策略各有入口。 | `/users`、`/users/{id}`、`POST /users/{id}/reset-password`、`GET/PUT /settings`（`users`，保存需带 `expectedRevision`） |

## 主从代理分工

- 每次派一张一页以内的切片卡，列明复用接口、新增内容、3–5 条可实测的验收项及本轮不做事项。防过度防御规则见 [AGENTS.md · Anti Over-Defense Rules](../../../AGENTS.md#anti-over-defense-rules-studiofrontend)。
- 仅公共底座 `router.ts`、`AppShell.vue`、`apiClient.ts` 和共享 store `stores/{auth,projects,workspace}.ts` 由主代理修改；允许并行子代理按切片卡新建独立域 `stores/<domain>.ts`（只依赖 `apiClient`、不互引），登出清理由主代理统一挂入 `router.ts`。发现缺少后端能力时停下上报，不自行补后端。
- M1-C → M2-A 串行；M2-B 的相机、PLC、TCP 可在 M2-A 串行期同步并行启动。M3 的检测、追溯、监控，后置的 M2-C 长尾以及 M4-A 的各设置 Tab 可在各阶段内并行，每名并行作者使用独立工作副本。
- 同一 `.csproj` 的 `dotnet test` 串行执行，遵守[仓库测试规则](../../../AGENTS.md#net-test-runs)。子代理交付 diff、真实测试结果和 30 行以内的报告。主代理只验收可复现的缺陷和可删除的代码，假设性边界进入 backlog。

## 冒烟与发布验收

- 在同盘临时目录组装干净的 Desktop 启动副本：建空 `App_Data`、仅拷贝 `config.json` 等可写文件，只读 DLL/exe 用 NTFS 硬链接、只读子目录用 Junction，使 `config.json` 与 `App_Data` 落在副本中且 `Database__Path` 指向临时数据库；跑检测到追溯前先将存储目录配置指向临时目录，避免留图与证据直写本机 `%LocalAppData%\ClearVision\*`。通过 UI/API 实测保存、导入、删除及检测到追溯。
- 新版 AI 模型配置读写 `BaseDirectory` 下的 `ai_models.json`（及密钥目录），可随临时副本隔离；真正写死 `%LocalAppData%` 无法随副本隔离的是工站通讯等少数配置（Windows 已知文件夹不能靠环境变量重定向），由 Vitest 加人工验收。
- 主线冒烟保持离线、结果确定。Agent V2 强制请求外部模型，不进离线冒烟；用固定结果在 Vitest 验证应用与撤销，真实模型交互留给人工验收。
- 正式切换前在干净 Release 的真实 WebView2 验证离线启动、100%／125% DPI 下的 ROI、文件选择和旧入口回退。相机、PLC 实机结果记入执行日志。

**本轮不做**　后端统一数据根目录开关、通用表单引擎、新导航体系、逐 Tab 审计代理、逐页像素门禁、提前删除旧入口。
