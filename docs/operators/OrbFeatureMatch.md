# ORB特征匹配 / OrbFeatureMatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `OrbFeatureMatchOperator` |
| 枚举值 (Enum) | `OperatorType.OrbFeatureMatch` |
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
该算子用于使用 ORB 特征和单应性校验进行快速模板定位。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `ORB 单应性局部特征匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：从场景图与模板图提取带方向多尺度 ORB 二进制描述子，经 Lowe 距离比值与可选双向对称测试筛选候选匹配对，再通过 RANSAC 估计单应性矩阵并执行几何合法性验证，输出 Position、MatchPoint、Score 及 NG 诊断指标。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 17 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp.ORB 特征提取 + BFMatcher(Hamming) 汉明匹配 + FindHomography(RANSAC) 单应性拟合`
- `OperatorBase.Get*Param(...)`
- `Cv2.DrawMarker`
- `Cv2.PutText`
- `Cv2.CvtColor`
- `Cv2.PerspectiveTransform`
- `HomographyVerificationHelper.ComputeVerificationScore`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板路径 | `file` | "" | - | Yes | 离线模板图像文件路径；仅在未连接 Template 输入端口时生效，内部按文件指纹缓存特征。 |
| `MaxFeatures` | 最大特征点 | `int` | 500 | [100, 2000] | Yes | ORB 检测器在单幅图像中提取并保留的最大特征点数量上限（100~2000）。 |
| `ScaleFactor` | 尺度因子 | `double` | 1.2 | [1, 2] | Yes | ORB 图像金字塔相邻层之间的降采样尺度倍率（1.0~2.0，默认 1.2）。 |
| `NLevels` | 金字塔层数 | `int` | 8 | [1, 12] | Yes | ORB 多尺度特征提取构建的图像金字塔总层数（1~12 层）。 |
| `EdgeThreshold` | 边缘阈值 | `int` | 31 | [3, 100] | Yes | 图像边界周围不提取 ORB 特征点的安全留边像素宽度（3~100 px，需匹配描述子块大小）。 |
| `EnableSymmetryTest` | 对称测试 | `bool` | true | - | Yes | 是否启用模板与场景双向互为最优匹配的对称性过滤，开启后可有效降低误匹配率。 |
| `MinMatchCount` | 最小匹配数 | `int` | 10 | [3, 100] | Yes | 通过单应性校验所需的最小有效匹配对与最小内点数量阈值（3~100）。 |
| `EnableCandidateProfile` | Enable Candidate Profile | `bool` | false | - | Yes | 是否启用预设候选参数配置覆盖当前手动设置的 ORB 提取与校验阈值。 |
| `CandidateProfile` | Candidate Profile | `enum` | default | default/默认配置；replay_safe_dense_strict/ORB高密严格回放配置 | Yes | 预设候选参数配置方案；选为 replay_safe_dense_strict 且启用时套用高密特征与严格比值阈值。 |
| `MatchRatio` | 匹配比率（Lowe） | `double` | 0.75 | [0.5, 0.95] | Yes | Lowe 次近邻距离比值阈值（0.5~0.95），仅保留最近邻汉明距离小于该比值乘以次近邻距离的匹配。 |
| `RansacThreshold` | RANSAC阈值（px） | `double` | 5 | [0.5, 10] | Yes | RANSAC 单应性估计判定内点的最大允许重投影误差阈值（0.5~10.0 px）。 |
| `MinInlierRatio` | 最小内点比例 | `double` | 0.25 | [0.1, 1] | Yes | 单应性几何校验通过所需的最小内点比例阈值（0.1~1.0）。 |
| `AllowCenterOnlyProjection` | Allow Center-Only Projection | `bool` | false | - | Yes | 当目标部分出界导致角点落在图像外时，是否允许仅凭投影中心在视场内判定校验通过。 |
| `FastThreshold` | ORB FAST Threshold | `int` | 20 | [1, 100] | Yes | ORB 内部 FAST 角点检测像素亮度差阈值（1~100），越小对弱对比角点越敏感。 |
| `OriginMode` | Origin Mode | `enum` | Center | Center/中心；TopLeft/左上角；Custom/自定义 | Yes | 输出 Position 参考点在模板坐标系中的基准位置模式（中心、左上角或自定义坐标）。 |
| `OriginX` | Origin X | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 X 像素坐标（单位：px）。 |
| `OriginY` | Origin Y | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 Y 像素坐标（单位：px）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像，支持单通道灰度图或多通道彩色图（内部自动转灰度提取 ORB 特征）。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像；连接后优先于 TemplatePath 参数提取模板 ORB 描述子。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了透视投影四边形、代表匹配点及 OK/NG 内点统计叠加文本的可视化图像。 |
| `Position` | 匹配位置 | `Point` | 按 OriginMode 计算并经单应矩阵投影到场景图像中的目标参考点像素坐标 (X, Y)。 |
| `MatchPoint` | 代表匹配点 | `Point` | 最优特征匹配对在场景图像中的关键点像素坐标；无匹配时回退为图像中心。 |
| `IsMatch` | 是否匹配 | `Boolean` | 单应性矩阵几何与内点校验是否通过，true 表示定位成功，false 表示业务级 NG。 |
| `Score` | 匹配分数 | `Float` | 基于内点比例与重投影误差计算的单应性几何验证分数（0~1）。 |
| `InlierRatio` | 内点比例 | `Float` | RANSAC 单应性拟合内点数占有效候选匹配总数的比例（0~1）。 |
| `MeanReprojectionError` | 平均重投影误差 | `Float` | 单应性内点投影坐标与场景匹配点之间的平均欧氏距离误差（单位：px）。 |
| `MaxReprojectionError` | 最大重投影误差 | `Float` | 单应性内点集合中的最大单点重投影距离误差（单位：px）。 |
| `AreaRatio` | 投影面积比 | `Float` | 模板四角投影四边形面积与原始模板图像面积的比值，用于检测退化或尺度异常。 |
| `CornersInsideCount` | 视场内角点数 | `Integer` | 模板四个角点经单应矩阵投影后落在场景图像边界内的角点个数（0~4）。 |
| `ProjectedCenterInside` | 投影中心在视场内 | `Boolean` | 模板中心经单应矩阵投影后是否位于场景图像有效范围内。 |
| `Corners` | 投影角点 | `PointList` | 模板图像四个角点按序投影到场景图像后的像素坐标列表（4 个 Position 点）。 |
| `HomographyFailureReason` | 单应性失败原因 | `String` | 单应性估计或几何校验未通过时的诊断原因说明，匹配成功时为空字符串。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |
| `Template` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Template` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`C71E896E99CE41636613142F16A839CFAB48FF4D80384C3797A07DDB5C018C78`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `FailureReason` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Inliers` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ScoreDefinition` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `TotalMatches` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(P + T*S)，其中 P 为图像像素数，T 与 S 分别为保留的模板与场景描述子数量 |
| 典型耗时 (Typical Latency) | FeatureMatchContractRunner 基准：合成契约图像 22 个用例全部通过，平均耗时约 7.6 ms。 |
| 内存特征 (Memory Profile) | O(P + T + S)，另加 TemplatePath 模式下容量受限的进程内静态模板特征缓存。 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：模板包含充足可重复 FAST/Harris 角点时的快速实时特征定位。
- 适合 (Suitable)：目标存在任意平面旋转与一定尺度/轻微透视变化的平面位姿估计。
- 适合 (Suitable)：依赖 IsMatch 与 FailureReason 进行业务判定的契约式视觉流水线。
- 不适合 (Not Suitable)：弱纹理、光滑曲面或强重复网格图案模板（二进制描述子易产生歧义匹配）。
- 不适合 (Not Suitable)：要求标定物理中心或亚像素边缘拟合精度的精密几何计量任务。
- 不适合 (Not Suitable)：背景纹理极度密集且未配置 ROI 或未调优阈值的大图全帧搜索。

## 已知限制 / Known Limitations
1. Score 为基于单应性内点证据计算的几何验证得分，而非描述子汉明距离。
2. MatchRatio、RansacThreshold、MinMatchCount、MinInlierRatio 与 FastThreshold 建议通过回放数据验证调优。
3. TemplatePath 模式采用按文件指纹与 ORB 参数配置索引的容量受限进程内缓存。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
