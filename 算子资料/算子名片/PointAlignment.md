# 点位偏差计算 / PointAlignment

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PointAlignmentOperator` |
| 枚举值 (Enum) | `OperatorType.PointAlignment` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.0.4` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算当前点相对参考点的 X/Y 偏差与距离；属于像素空间偏差工具，按 PixelSize 换算 mm 前需确认标定尺度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维点位差值与欧氏距离计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：解析并校验有限浮点数坐标点 CurrentPoint 与 ReferencePoint，计算像素空间有向位移 OffsetX、OffsetY 及直线欧氏距离 Distance；当 OutputUnit 设为 mm 时按各向同性比例系数 PixelSize 线性换算为毫米值。
- 先校验必填输入：`CurrentPoint`、`ReferencePoint`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `二维笛卡尔坐标差值 (CurrentPoint - ReferencePoint) + 欧氏范数 + 线性单像素当量换算`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `OutputUnit` | 输出单位 | `enum` | Pixel | Pixel/像素；mm/毫米 | Yes | 输出偏差与距离的数值单位：Pixel 直接输出像素差，mm 按 PixelSize 线性乘算为毫米。 |
| `PixelSize` | 像素尺寸 | `double` | 1 | [1E-09, 1000000] | Yes | 单像素对应的物理毫米尺寸（单位：mm/px，正有限数），仅在 OutputUnit 为 mm 时参与换算。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `CurrentPoint` | 当前点 | `Point` | Yes | 当前实测点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。 |
| `ReferencePoint` | 参考点 | `Point` | Yes | 基准参考点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `OffsetX` | X方向偏差 | `Float` | 当前点相对参考点的 X 轴有向偏差（CurrentPoint.X - ReferencePoint.X，单位由 OutputUnit 决定）。 |
| `OffsetY` | Y方向偏差 | `Float` | 当前点相对参考点的 Y 轴有向偏差（CurrentPoint.Y - ReferencePoint.Y，单位由 OutputUnit 决定）。 |
| `Distance` | 距离 | `Float` | 当前点与参考点之间的二维欧氏直线距离（单位由 OutputUnit 决定）。 |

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
- 组合指纹 (Generation Fingerprint)：`AF306B52263987FA95BCC51371819A655A2B50FC7415DDAE153CCAA8E1EF1613`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级标量计算） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯标量算术计算） |
| 内存特征 (Memory Profile) | O(1)（常数额外空间） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机平行正视场景下，模板定位点或质心点相对于示教基准点的 X/Y 位置偏移监控。
- 适合 (Suitable)：无镜头畸变与透视倾斜前提下，使用已知均匀单像素当量快速换算平面位置误差。
- 不适合 (Not Suitable)：存在相机倾斜透视、镜头桶形/枕形畸变或 X/Y 轴方向尺度不一致的物理坐标转换（应先执行标定变换）。
- 不适合 (Not Suitable)：包含旋转角度耦合的机械手抓取位姿补偿（应改用点位刚性补偿或手眼标定算子）。

## 已知限制 / Known Limitations
1. 偏差符号固定为 CurrentPoint 减去 ReferencePoint，若下游机构需要反向纠偏量请留意符号方向。
2. mm 模式仅对像素差乘以单一标量 PixelSize，不具备旋转轴对齐与非均匀畸变校正能力。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.4 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
