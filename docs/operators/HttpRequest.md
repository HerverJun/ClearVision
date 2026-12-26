# HTTP 请求 / HttpRequest

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HttpRequestOperator` |
| 枚举值 (Enum) | `OperatorType.HttpRequest` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Communication` |
| 分类 (Category) | 通信 |
| 分类顺序 (CategoryOrder) | 13 |
| 版本 (Version) | `2.0.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | No |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Communication`, `分类显示:通信`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于调用外部 REST API。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `受出站资源策略管控的 RESTful HTTP 客户端请求与幂等重试` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：对声明输入端口 Body/Headers 执行大小写不敏感原位归一化与重键冲突拦截，执行与 ValidateParameters 同源的严格参数校验（URL Scheme/主机/无凭据、Method 合法性及 TimeoutMs/RetryCount/RetryDelayMs 无静默夹紧整数范围校验），委托 IHttpResourceBroker 发送受出站安全策略约束的异步请求；仅对 GET/HEAD/OPTIONS 等幂等只读方法按 RetryCount 与 RetryDelayMs 重试，非 2xx 错误信息截断正文预览并在输出中保留 StatusCode 与 Response。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Body`、`Headers`。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IHttpResourceBroker.SendAsync + OperatorScalarInputHelper + CancellationTokenSource 超时链接 + 幂等方法重试控制`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `OperatorEnumOptionHelper.StripLabel`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Url` | API 地址 | `string` | "" | - | Yes | 目标 REST 接口的完整 http:// 或 https:// 绝对地址（不得包含用户名密码等内嵌凭据）。 |
| `Method` | 方法 | `enum` | POST | GET/GET请求；POST/POST提交；PUT/PUT更新；DELETE/DELETE删除；PATCH/PATCH局部更新 | Yes | HTTP 请求动作类型；其中仅 GET/HEAD/OPTIONS 等幂等只读请求允许在失败时触发自动重试，写请求不自动重试。 |
| `TimeoutMs` | 超时(ms) | `int` | 10000 | [1000, 60000] | Yes | 单次 HTTP 请求尝试的超时时间（毫秒，范围 1000~60000）。 |
| `RetryCount` | 最大重试 | `int` | 0 | [0, 5] | Yes | GET 等幂等请求失败或超时后的最大额外重试次数（0~5）；POST/PUT/DELETE/PATCH 忽略此配置。 |
| `ContentType` | 内容类型 | `string` | application/json | - | Yes | 发送请求体时声明的 MIME 内容类型标头（例如 application/json 或 text/plain; charset=gbk）。 |
| `RetryDelayMs` | 重试延迟(ms) | `int` | 1000 | [0, 10000] | Yes | 相邻两次自动重试之间的异步等待间隔时间（毫秒，范围 0~10000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Body` | 请求体 | `String` | No | 可选的 HTTP 请求正文文本（如序列化后的 JSON 字符串），通常在 POST/PUT/PATCH 请求中发送。 |
| `Headers` | 请求头 | `Any` | No | 可选的自定义 HTTP 请求头键值集合（支持 IDictionary/IReadOnlyDictionary 与 JsonElement Object）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应内容 | `String` | 远端 HTTP 服务端返回的响应正文字符串。 |
| `StatusCode` | 状态码 | `Integer` | 远端服务返回的标准 HTTP 整型状态码（如 200、201、204）。 |
| `IsSuccess` | 是否成功 | `Boolean` | HTTP 响应状态码是否处于 200~299 成功区间。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Url` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | network_endpoint | - | `HTTP_URL_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`B1823D4A7884DF4D36916BF1DC47CB9094CA0BC63616C7B8877B506366B008D7`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Services/HttpResourceBroker.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L_req + L_resp) 序列化与报文读取，受网络 RTT 主导 |
| 典型耗时 (Typical Latency) | 局域网 MES/服务通常 5~100 ms（取决于远端接口响应与重试次数） |
| 内存特征 (Memory Profile) | O(L_req + L_resp) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：向工厂 MES、QMS 或立体库/AGV 调度系统上报检测结果 JSON 报文。
- 适合 (Suitable)：通过 GET 接口查询工单配方参数、条码状态或工艺校验信息。
- 不适合 (Not Suitable)：毫秒级高频硬实时控制闭环（应使用工业以太网 PLC 协议或硬件 IO）。
- 不适合 (Not Suitable)：大体积原始图像或视频流的直接二进制分块上传。

## 已知限制 / Known Limitations
1. 为防止重复提交产生业务副作用，POST、PUT、DELETE、PATCH 等非幂等方法即使配置了 RetryCount > 0 也不会自动重试。
2. 远端返回非 2xx HTTP 状态码（如 400/500）时算子判定为执行失败，ErrorMessage 最多包含 512 字符的响应正文预览，同时保留 StatusCode、Response 与 IsSuccess=false 输出便于诊断。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
