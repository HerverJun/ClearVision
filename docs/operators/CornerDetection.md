# 角点检测 / CornerDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CornerDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.CornerDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用 Harris 或 Shi-Tomasi 检测角点。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Shi-Tomasi / Harris 角点检测与亚像素梯度正交精化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将输入转换为单通道灰度图，构建局部邻域梯度协方差矩阵，按 Shi-Tomasi 最小特征值或 Harris 响应（k=0.04）筛选并执行最小欧氏距离非极大值抑制，随后统一在 5×5 半窗（11×11 邻域）内执行最多 30 次迭代的梯度点积正交亚像素角点精化。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.CvtColor(可选) -> Cv2.GoodFeaturesToTrack -> Cv2.CornerSubPix(winSize=5x5, maxIter=30, eps=0.01)`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.GoodFeaturesToTrack`
- `Cv2.CornerSubPix`
- `Cv2.DrawMarker`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | ShiTomasi | Harris/Harris自相关响应角点；ShiTomasi/Shi-Tomasi最小特征值角点 | Yes | 角点响应度量算法：Shi-Tomasi 直接取梯度结构张量较小特征值，定位稳定性通常优于固定 k=0.04 的 Harris 响应。 |
| `MaxCorners` | 最大角点数 | `int` | 100 | [1, 5000] | Yes | 按角点响应强度降序保留的最大角点数量上限（1~5000 个）。 |
| `QualityLevel` | 质量等级 | `double` | 0.01 | [1E-06, 1] | Yes | 角点最低响应质量比例系数（1e-6~1.0），低于全图最强角点响应乘以该系数的弱候选点将被剔除。 |
| `MinDistance` | 最小距离 | `double` | 10 | [0, 10000] | Yes | 保留角点之间的最小欧氏像素间距（0~10000 px），用于在强角点邻域执行空间非极大值抑制以防扎堆。 |
| `BlockSize` | 块大小 | `int` | 3 | [2, 31] | Yes | 计算每个像素邻域梯度导数协方差矩阵（结构张量）的平均窗口边长（2~31 px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取关键角点的单通道灰度图或 3 通道 BGR 彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 角点标注图 | `Image` | 在原图副本上以红色十字准星标记全部检出角点位置的可视化图像。 |
| `Corners` | 角点列表 | `PointList` | 经 11×11 窗口亚像素精化后的角点浮点坐标列表（List<Position>，含双精度 X、Y 像素坐标）。 |
| `Count` | 角点数量 | `Integer` | 实际检出并通过非极大值最小间距抑制的关键角点总数。 |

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
- 组合指纹 (Generation Fingerprint)：`F4B059C1AD4497911B35139A1503C766CC5CD3E198DE7F66728D85E8510A71BF`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*B^2 + N*I_sub)（B 为结构张量窗口尺寸，N 为检出角点数，I_sub 为亚像素迭代次数） |
| 典型耗时 (Typical Latency) | 1080p 图像（检出 100~500 个角点）通常 3~9 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：棋盘格相机标定板内角点、矩形工件顶点、十字靶标交叉点及图像配准跟踪特征点的亚像素提取。
- 不适合 (Not Suitable)：圆弧平滑过渡无双向梯度突变的边缘目标，或存在大幅尺度缩放变化的跨视角匹配（本身不具备尺度不变特征描述子）。

## 已知限制 / Known Limitations
1. 非单通道输入默认按 BGR2GRAY 转换，若输入为 4 通道 BGRA 图像需先由上游转为 BGR 或灰度。
2. 亚像素精化搜索半径固定为 5 px（11×11 窗口），当 MinDistance 小于 10 px 且多个角点紧邻时亚像素收敛可能受邻近边缘干扰。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
