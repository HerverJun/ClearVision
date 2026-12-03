---
title: "检测与 Agent 前端、Blob 计数修复计划"
doc_type: "plan"
status: "closed"
topic: "单次检测、Agent V2 与 Blob 分析"
created: "2026-11-30"
updated: "2026-11-30"
---

# 检测与 Agent 前端、Blob 计数修复计划

## 执行结果

- 单次检测绑定发起时的运行。切换工程、切回同一工程或启动新一轮检测后，旧成功和失败响应不再写入当前检测状态。
- Agent 复用正在初始化的面板和会话。切换工程后丢弃旧选图结果，并发选图以最后一次选择为准。
- Blob 纯色图计数为 0。显式开启 HSV 时使用主图或对齐的 8 位彩色参考图，输入不匹配时返回具体错误。
- 现有前端单测 1079 项通过，Blob 与阈值定向回归 39 项通过。新增的复现用例由现有测试入口执行。

目标是让检测页只显示当前工程的结果，让 Agent 使用用户最后选中的样本，让 Blob 的计数与目标颜色、过滤条件一致。建议一名开发者用 2～3 个工作日，按下面三个改动交付。估时包含回归。

## 已查清的行为

前端复现调用了实际 JavaScript 方法，用可控的 Promise 排定返回顺序。

| 操作 | 当前结果 | 原因 |
| --- | --- | --- |
| 工程 A 发起单次检测，切到 B，再返回 A 的结果 | 控制器的当前工程是 B，全局检测状态和最近结果却写回 A | 面板的请求序号只保护面板自己的按钮和提示。控制器在 HTTP 返回后直接发布结果，失败分支也会修改当前状态。 |
| 在 A 选择样本，注册请求返回前切到 B | B 的当前附件显示 A 的文件名，保留 A 的图片 ID | 工程切换会清空附件，但文件注册与预览加载返回后直接写入面板。浏览器文件上传走另一条同样的回写路径。 |
| 首次打开 Agent，在模块加载完成前再打开一次 | 创建了两个面板实例，服务注册了两次 | 入口缓存了模块加载，只在等待之前检查面板实例。两次调用都能越过检查并各自创建实例。 |

算子复现直接执行桌面和独立算子包共用的 `BlobDetectionOperator`。主图均为 64×64，方块为 20×20，面积范围用默认值。以下 6 组都是本轮实测。

| 输入与设置 | 当前结果 | 修复后应得到 |
| --- | --- | --- |
| 纯白背景，查黑色目标 | 1 | 0 |
| 纯白背景，查白色目标 | 0 | 0 |
| 白底单个黑方块，查黑色目标 | 1 | 1 |
| 灰度图上有白方块，启用 HSV，最低饱和度 200 | 成功，1 | 提示颜色过滤需要彩色输入 |
| 同一主图，另接 80×80 全白 BGR 参考图，同一过滤条件 | 成功，1 | 提示参考图与主图尺寸不一致 |
| 同一主图，另接 64×64 全白 BGR 参考图，同一过滤条件 | 成功，0 | 0 |

## 1. 单次检测结果跟随发起请求的工程（约半天）

- 在 `inspectionController.executeSingle` 发起请求时记住当前工程和本次运行序号。真正切换或关闭工程时使旧序号失效，同工程刷新保留在途运行。这样从 A 切到 B 再切回 A，第一次 A 的响应也能正确识别。
- 把判断放到控制器发布结果和错误之前，覆盖成功、失败、最近结果和图像通知。切工程时让旧单次运行占用的状态复位，使新工程能立即运行。同步处理工具栏调用方，过期错误应安静结束，避免在新工程弹出旧工程的最终判定配置。
- 在现有 `inspection-controller-memory.test.mjs` 中延迟 A 的响应，分别返回成功和失败；再让 B 正常完成一次。预期 B 只收到自己的结果、图像和运行状态。

代码入口见 [检测控制器](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/features/inspection/inspectionController.js)、[检测面板](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/features/inspection/inspectionPanel.js) 和[工具栏运行命令](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/core/app/commandHandlers.js)。

## 2. 修正 Agent 面板创建和选图顺序（约一天）

- **先改面板创建。** 让同一模式的并发打开共享正在创建的面板。切换新版、旧版或离开页面时使先前的创建请求失效，在构造和注册前确认仍需要该模式；加载失败后允许再次打开。
- **再改会话和选图。** 同一工程并发请求会话时共用一次创建。切工程、新建会话、销毁面板时使旧请求失效。保留应用草稿后自动建工程并接续当前操作的行为。每次选择或清除图片时标记最新操作，上传、注册和预览返回后，只有该次选择才能显示附件或错误。
- **从打开文件框时区分请求。** 原生选图事件目前使用固定参数名。宿主会原样返回参数名，可直接利用它区分本次选择。浏览器选图、拖放和粘贴复用同一份附件处理逻辑。旧图片加载完成后及时释放其预览地址。
- 用现有前端测试入口模拟并发打开、选图后换工程，以及先选慢图再选快图。应只创建一个面板，换工程后附件为空，同工程连续选图时最后选中的图生效。保留正常选图后发送的路径。

代码入口见[面板初始化](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/app.js)、[Agent 面板](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/features/ai-v2/aiV2Panel.js)、[图片缓存](../../../ClearVision.Product/src/ClearVision.Product.Desktop/wwwroot/src/features/ai-v2/aiV2Api.js) 和[宿主选图回调](../../../ClearVision.Product/src/ClearVision.Product.Desktop/Handlers/FilePickerMessageHandler.cs)。

## 3. 修正 Blob 空场景和 HSV 过滤（约半天到一天）

- **纯色图。** 在生成二值掩码时一并处理目标极性。纯色输入直接得到空前景；有明暗变化的输入才按黑件或白件选择阈值方向。继续走现有输出构造，让下游照常取得标注图、空列表和计数 0。
- **颜色过滤。** 仅在用户开启 HSV 时解析颜色来源。有参考图时使用参考图，否则使用主图。检查可用颜色通道和尺寸，用明确的算子错误说明怎样修正输入。合法图像执行现有 HSV 范围和跨零色相过滤；转换失败时向调用方返回原因。同步修正 `SourceImage` 的端口说明，说明它在开启 HSV 时也提供颜色来源。
- 把上表的预期结果加入现有 `BlobDetectionOperatorTests`，沿用已有红绿目标及色相跨零测试。修改位于共享算子源码，桌面和 NuGet 包均会使用这份实现。

代码入口见 [Blob 算子](../../../ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/BlobDetectionOperator.cs) 和[现有算子测试](../../../ClearVision.Product/tests/ClearVision.Product.Tests/Operators/BlobDetectionOperatorTests.cs)。

## 验证安排

开发时运行正在修改的用例。前端两项合并后，在 `ClearVision.Product/tests/ClearVision.Product.UI.Tests` 运行一次 `npm run test:unit`。Blob 修复后，在仓库根目录运行一次现有串行测试脚本：

```powershell
& "./scripts/run-dotnet-test-serial.ps1" -Project "ClearVision.Product/tests/ClearVision.Product.Tests/ClearVision.Product.Tests.csproj" -FullyQualifiedName BlobDetectionOperatorTests -NoRestore
```
