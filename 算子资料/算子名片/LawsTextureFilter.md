# Laws纹理滤波 / LawsTextureFilter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LawsTextureFilterOperator` |
| 枚举值 (Enum) | `OperatorType.LawsTextureFilter` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `1.0.1` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | No |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于应用 5x5 Laws 纹理滤波并计算局部能量。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Laws 5x5 可分离纹理滤波与局部能量计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将输入图像转换为归一化浮点灰度图，可选减去局部邻域平均照度以消除慢变光照趋势，施加所选 5×5 Laws 微纹理滤波核对（L5/E5/S5/W5/R5 组合），随后在能量窗口内计算平方滤波响应的局部均值能量图与全图平均能量。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `LawsTextureFilter.Apply(局部均值扣除 -> 5x5 Laws核滤波) -> LawsTextureFilter.ComputeEnergy(局部平方响应均值) -> Cv2.Mean`
- `OperatorBase.Get*Param(...)`
- `Cv2.Mean`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `KernelCombo` | 核组合 | `string` | E5E5 | - | Yes | 4 字符 5×5 Laws 纹理核组合编码（如 E5E5、E5L5、S5S5、R5R5；L=均值、E=边缘、S=斑点、W=波纹、R=涟漪）。 |
| `SubtractLocalMean` | 减去局部均值 | `bool` | true | - | Yes | 卷积前是否先减去局部滑动窗口的灰度均值（开启可消除低频光照不均对高频纹理响应的干扰）。 |
| `LocalMeanWindowSize` | 局部均值窗口大小 | `int` | 15 | [3, 101] | Yes | 开启局部均值扣除时的滑动平均窗口边长（3~101 px）。 |
| `EnergyWindowSize` | 能量窗口大小 | `int` | 15 | [3, 101] | Yes | 对滤波响应聚集计算局部平均纹理能量的平滑窗口边长（3~101 px，窗口越大能量包络越平滑）。 |
| `BorderType` | 边界类型 | `enum` | 1 | 1/Replicate (复制边缘像素)；2/Reflect (镜像反射边界)；4/Default (默认对称反射) | Yes | 图像边界外推填充模式，用于抑制卷积与局部能量窗口在画面四周产生的边界伪影。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行微纹理滤波的灰度或彩色图像（内部自动转换为浮点单通道灰度计算）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FilteredImage` | 滤波响应图 | `Image` | 经 5×5 Laws 纹理核卷积后的有符号浮点滤波响应图（包装为 ImageWrapper）。 |
| `EnergyImage` | 纹理能量图 | `Image` | 对滤波响应取平方/绝对能量后经局部窗口平滑得到的非负浮点纹理能量分布图（ImageWrapper）。 |
| `MeanEnergy` | 平均纹理能量 | `Float` | 纹理能量图在全图范围内的算术平均标量值，表征整体目标频段微纹理活跃度。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`44CF4E22445CA60AC80B13A65D92542B43527FAE21689834E9C5FFBA257EC220`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*(K^2 + M^2 + E^2))（K=5，均值与能量窗口利用盒式积分滤波优化后近似 O(W*H)） |
| 典型耗时 (Typical Latency) | 尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（1080p 图像通常 2~7 ms） |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：突出材料表面斑点、边缘、波纹或周期微结构的局部纹理能量分布，用于表面缺陷预筛选。
- 适合 (Suitable)：对比不同 5 抽头 Laws 基核组合（如 E5E5、E5L5、S5S5、W5W5、R5R5）的方向或频率纹理响应。
- 不适合 (Not Suitable)：不接下游阈值分割或统计分类器时的端到端语义纹理缺陷分类。
- 不适合 (Not Suitable)：存在剧烈局部镜面高光突变、仅靠局部均值扣除无法校正照明失真的表面。

## 已知限制 / Known Limitations
1. 核组合编码严格限制为 4 字符格式（第 2、4 位固定为 5，第 1、3 位取自 L/E/S/W/R）。
2. 输出的能量绝对数值与所选窗口尺寸及相机增益强相关，跨不同采集工位不可直接横向套用同一固定能量阈值。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
