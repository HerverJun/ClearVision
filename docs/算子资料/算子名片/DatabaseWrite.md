# 数据库写入 / DatabaseWrite

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DatabaseWriteOperator` |
| 枚举值 (Enum) | `OperatorType.DatabaseWrite` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `OutputAndAuxiliary` |
| 分类 (Category) | 输出与辅助 |
| 分类顺序 (CategoryOrder) | 14 |
| 版本 (Version) | `1.2.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:OutputAndAuxiliary`, `分类显示:输出与辅助`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于将输入数据写入 SQLite / SQL Server / MySQL 表。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `受服务端数据库 Profile 管控的多方言自动建表与幂等 Upsert 持久化` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过服务端 ProfileId 与表名白名单解析权威连接字符串、数据库方言与合法标识符表名，将输入 Data 序列化为紧凑 JSON 并生成或校验不超过 128 字符的 RecordId；利用 SHA-256 键控的有界建表缓存（上限 512）与引用计数互斥锁按需初始化结果表，并以最多 3 次线性退避重试处理瞬态异常执行参数化 Upsert。
- 先校验必填输入：`Data`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`RecordId`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolveDatabase + IDatabaseWriteProvider(SQLite/SQLServer/MySQL) + JsonSerializer`
- `JsonSerializer.Serialize`
- `JsonSerializer.Deserialize`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | 数据库Profile | `string` | "" | - | Yes | 服务端预授权的数据库连接 Profile 标识（必填，运行时以此解析连接凭据、数据库类型与表名白名单）。 |
| `ConnectionString` | 连接字符串 | `string` | "" | - | Yes | 兼容保留的连接配置项；受控执行环境下实际连接串由服务端 ProfileId 安全托管下发，避免流程明文泄露凭据。 |
| `TableName` | 表名 | `string` | InspectionResults | - | Yes | 请求写入的目标数据表名（仅限字母/下划线开头加字母数字下划线，且须通过服务端 Profile 授权；留空默认 InspectionResults）。 |
| `DbType` | 数据库类型 | `enum` | SQLite | SQLite/SQLite轻量库；SQLServer/SQL Server数据库；MySQL/MySQL数据库 | Yes | 目标关系型数据库引擎方言类型（运行时与所选服务端数据库 Profile 配置保持一致）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | Yes | 待持久化的必填检测结果对象或字典，写入前自动序列化为紧凑 JSON 文本。 |
| `RecordId` | 记录ID | `String` | No | 可选的业务唯一主键（最长 128 字符，如产品条码）；未连接或为 null 时自动生成 32 位无连字符 GUID。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Status` | 状态 | `Boolean` | 记录成功通过建表校验并完成数据库 Upsert 提交时输出 true。 |
| `RecordId` | 记录ID | `String` | 本次实际写入数据库的记录主键值（透传外部传入的 RecordId 或回显自动生成的 GUID）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`A242E5EEFB2B5B1F421A88CB2C3345B8221D03A972AAA823E1F32D158F93EC89`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Timestamp` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L)，L 为输入对象 JSON 序列化字节长度，受数据库磁盘或网络事务 I/O 主导 |
| 典型耗时 (Typical Latency) | 本地 SQLite 通常 1~10 ms；局域网 SQL Server / MySQL 通常 3~30 ms |
| 内存特征 (Memory Profile) | O(L) 序列化缓冲 + 最多 512 条静态建表状态缓存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将每件产品的视觉检测汇总指标、条码与时间戳以主键幂等更新（Upsert）方式持久化至本地 SQLite 或工厂关系型数据库。
- 适合 (Suitable)：利用外部传入的工件条码或流水号作为 RecordId 防止重检时产生重复脏记录。
- 不适合 (Not Suitable)：直接将未压缩原始大图（ImageWrapper/Mat）塞入 Data 写入关系表 JSON 字段（图像落盘应使用图像保存算子，数据库仅存路径）。
- 不适合 (Not Suitable)：需要自定义多列宽表 Schema 映射的复杂报表写入（本算子统一写入标准 RecordId/DataJson/Timestamp 结构表）。

## 已知限制 / Known Limitations
1. 运行时实际使用的连接字符串、数据库类型与授权表名均由服务端 ProfileId 解析决定，表名仅允许字母或下划线开头并由字母、数字、下划线组成。
2. 显式传入非 null 的 RecordId 时不得为空白字符串，且最大长度不能超过 128 个字符。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
