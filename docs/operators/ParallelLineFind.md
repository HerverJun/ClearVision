# 平行线查找 / ParallelLineFind

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ParallelLineFindOperator` |
| 枚举值 (Enum) | `OperatorType.ParallelLineFind` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.0.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于在图像中查找最佳近似平行线对。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `霍夫边缘平行线对优选` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对灰度图执行高斯平滑、Canny 边缘提取与 3x3 形态学闭运算后，利用概率霍夫变换检测候选线段并按长度与位姿剪枝（最多保留 48 条），再在角度容差、法向间距范围与投影重叠率（>= 0.25）约束下按综合代价选出最优平行线对。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp.GaussianBlur + Canny + MorphologyEx(Close) + HoughLinesP + 几何约束成对评分`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.GaussianBlur`
- `Cv2.Canny`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.HoughLinesP`
- `Cv2.Line`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `AngleTolerance` | 角度容差 | `double` | 5 | [0, 45] | Yes | 判定两条线段近似平行的最大允许方向夹角偏差阈值（0.0~45.0°）。 |
| `MinLength` | 最小长度 | `double` | 40 | [1, 100000] | Yes | 参与概率霍夫提取与平行配对的最短线段长度阈值（单位：px，>= 1.0）。 |
| `MinDistance` | 最小距离 | `double` | 2 | [0, 100000] | Yes | 两条平行线段之间允许的最小法向垂直距离下限（单位：px，须不大于 MaxDistance）。 |
| `MaxDistance` | 最大距离 | `double` | 200 | [0, 100000] | Yes | 两条平行线段之间允许的最大法向垂直距离上限（单位：px，须不小于 MinDistance）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测平行线对的输入图像，支持单通道灰度图或多通道彩色图。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在原图副本上分别以绿色和蓝色绘制最优平行线对 Line1 与 Line2 的可视化图像。 |
| `Line1` | 直线1 | `LineData` | 最优平行线对中的第一条线段端点数据（LineData）；未检出时为零长度默认对象。 |
| `Line2` | 直线2 | `LineData` | 最优平行线对中的第二条线段端点数据（LineData）；未检出时为零长度默认对象。 |
| `Distance` | 距离 | `Float` | 检出平行线对之间的法向垂直间距（单位：px）；未检出时为 0。 |
| `Angle` | 角度 | `Float` | 检出两条近似平行线之间的角度偏差绝对值（单位：°，范围 0~AngleTolerance）。 |
| `PairCount` | 平行线对数 | `Integer` | 检出的有效平行线对数量（检出最佳线对时为 1，未检出时为 0）。 |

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
- 组合指纹 (Generation Fingerprint)：`1E8BBA88980F6978AB3D463D35A71631F9581CE7877EBE5739B42B4DE2806756`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + K^2)，其中 W*H 为图像像素数，K 为剪枝后保留的候选线段数（K <= 48） |
| 典型耗时 (Typical Latency) | 通常 2~10 ms（取决于图像分辨率与边缘线段密度） |
| 内存特征 (Memory Profile) | O(W*H + K)（灰度/边缘缓冲与候选线段列表） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：导轨、引脚两侧边、狭缝、PCB 走线等具有清晰双侧直线边缘的平行线对定位。
- 适合 (Suitable)：为下游宽度测量或边缘间距缺陷检测算子提供初始 Line1 / Line2 基准边线。
- 不适合 (Not Suitable)：弯曲弧线边缘或梯度极弱、断裂严重导致霍夫线段长度不足的目标。
- 不适合 (Not Suitable)：同一视野中需要同时返回多组独立平行线对的场景（当前仅输出最优 1 对）。

## 已知限制 / Known Limitations
1. 内部 Canny 阈值（60/180）与 HoughLinesP 累加器阈值（80）为固定经验值，低对比图像建议前置增强处理。
2. 两条候选线段沿主方向投影重叠比例必须不低于 0.25 才会参与配对，错位过大的平行短线将被过滤。
3. 单次执行最多输出 1 对最佳平行线（PairCount 为 0 或 1）。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
