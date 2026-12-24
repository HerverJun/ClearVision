# PPF点云粗匹配 / PPFMatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PPFMatchOperator` |
| 枚举值 (Enum) | `OperatorType.PPFMatch` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `PointCloud3D` |
| 分类 (Category) | 3D点云 |
| 分类顺序 (CategoryOrder) | 10 |
| 版本 (Version) | `1.1.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:PointCloud3D`, `分类显示:3D点云`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于 PPF 对模型点云与场景点云执行三维粗匹配，输出候选位姿、内点与稳定性诊断。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于量化四维 PPF 哈希检索与 RANSAC 刚体校验的三维点云粗匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：自动补齐模型与场景点云法线，按 DistanceStep 与 AngleStepDeg 构建并缓存模型的量化四维 PPF 哈希表（最多缓存 32 个模型）；在场景中采样 NumSamples 个参考点通过哈希表检索候选对应关系，经 RANSAC 迭代估计模型到场景的 4x4 刚体变换矩阵，并叠加对称歧义度检测、位姿稳定性（>=0.12）与法线一致性（>=0.70）闭环校验。
- 先校验必填输入：`ModelPointCloud`、`ScenePointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PPFMatcher.Match (Quantized 4D PPF ModelHashCache -> Scene Sampling Hash Lookup -> 3D RANSAC Rigid SVD -> Symmetry/Stability/Normal Verification)`
- `PPFMatcher.Match`
- `PPFMatcher.MinimumRecommendedStabilityScore`
- `PPFMatcher.MinimumRecommendedNormalConsistency`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `NormalRadius` | 法线半径 | `double` | 0.03 | [1E-06, 1000] | Yes | 当模型或场景点云缺失法线时，执行局部表面法线估计的邻域搜索半径（单位同点云坐标，默认 0.03）。 |
| `FeatureRadius` | 特征半径 | `double` | 0.08 | [1E-06, 1000] | Yes | 计算模型与场景四维点对特征（PPF）的邻域配对半径（单位同点云坐标，默认 0.08，通常取目标尺寸的 15%~30%）。 |
| `NumSamples` | 采样数量 | `int` | 120 | [10, 5000] | Yes | 在场景点云中随机抽取用于 PPF 哈希查表投票的参考点采样数量（10~5000，默认 120）。 |
| `ModelRefStride` | 模型参考步长 | `int` | 3 | [1, 50] | Yes | 构建模型 PPF 哈希表时的参考点跳跃采样步长（1~50，默认 3；为 1 时使用全部模型点，增大步长可加速建表）。 |
| `Seed` | 随机种子 | `int` | 123 | [-1, 2147483647] | Yes | 场景采样与 RANSAC 的随机数种子（-1 表示非确定性随机采样，>=0 表示固定种子以保证结果可复现）。 |
| `RansacIterations` | RANSAC迭代次数 | `int` | 800 | [50, 100000] | Yes | 从候选点对中鲁棒估计三维刚体变换矩阵的 RANSAC 最大迭代次数（50~100000，默认 800）。 |
| `InlierThreshold` | 内点阈值 | `double` | 0.005 | [1E-06, 1000] | Yes | RANSAC 位姿验证判定模型变换点与场景点重合的最大三维距离阈值（单位同点云坐标，默认 0.005）。 |
| `MinInliers` | 最小内点数 | `int` | 80 | [3, 1000000] | Yes | 判定粗配准命中所需达到的最少匹配内点数量（3~1000000，默认 80）。 |
| `DistanceStep` | 距离步长 | `double` | 0.01 | [1E-06, 1000] | Yes | 四维点对特征哈希表的两点间距量化步长（单位同点云坐标，默认 0.01）。 |
| `AngleStepDeg` | 角度步长（度） | `double` | 5 | [0.1, 90] | Yes | 四维点对特征哈希表的法线与连线夹角量化步长（单位：度 deg，范围 0.1~90.0，默认 5.0°）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `ModelPointCloud` | 模型点云 | `Any` | Yes | 已知标准姿态的三维目标模板点云（PointCloud，建议预先体素下采样以提升匹配速度与稳定性）。 |
| `ScenePointCloud` | 场景点云 | `Any` | Yes | 待搜索目标位姿的三维实测场景点云（PointCloud，坐标单位须与模型点云一致）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `IsMatch` | 匹配通过 | `Boolean` | 最终综合匹配判定结果（须同时满足粗匹配成功、无位姿歧义且稳定性与法线一致性校验通过）。 |
| `IsMatched` | 粗配准命中 | `Boolean` | RANSAC 刚体变换估计的原始内点数是否达到 MinInliers 基础门槛（未扣除歧义与稳定性拦截）。 |
| `Score` | 分数 | `Float` | 匹配综合得分：校验通过时输出模型内点覆盖率（InlierCount / 模型总点数），未通过时输出 0.0。 |
| `MatchCount` | 匹配数量 | `Integer` | 通过完整验证的有效目标实例匹配数（当前单目标粗匹配通过为 1，否则为 0）。 |
| `Method` | 方法 | `String` | 所使用的三维匹配算法标识字符串（固定输出 PPF-CoarsePose）。 |
| `FailureReason` | 失败原因 | `String` | 当匹配或一致性校验未通过时给出的具体诊断原因（如位姿歧义、稳定性不足或法线一致性不达标；通过时为空）。 |
| `VerificationPassed` | 校验通过 | `Boolean` | 粗位姿是否通过无歧义、位姿稳定性（>=0.12）与法线方向一致性（>=0.70）的全部后验门禁。 |
| `AmbiguityDetected` | 检出位姿歧义 | `Boolean` | 指示目标几何对称性或场景多解是否导致粗位姿存在不可唯一确定的旋转/平移歧义。 |
| `AmbiguityScore` | 歧义度分数 | `Float` | 候选位姿多解冲突与几何对称歧义程度评分，数值越高代表多解歧义风险越大。 |
| `StabilityScore` | 稳定性分数 | `Float` | 最优刚体位姿在几何扰动与内点分布下的空间约束稳定性评分（推荐门禁阈值 >= 0.12）。 |
| `NormalConsistency` | 法线一致性 | `Float` | 模型点云经估计位姿变换到场景后，对应内点对的表面法线余弦方向平均一致度（门禁要求 >= 0.70）。 |
| `TransformMatrix` | 变换矩阵 | `Any` | 从模型点云坐标系变换到场景点云坐标系的 4x4 三维刚体齐次变换矩阵（System.Numerics.Matrix4x4）。 |
| `InlierCount` | 内点数量 | `Integer` | 模型点云经估计变换矩阵投影后，与场景最近点距离小于等于 InlierThreshold 的内点数量。 |
| `InlierRatio` | 内点比例 | `Float` | 匹配内点数量占输入模型点云总点数的比例（0.0~1.0）。 |
| `CorrespondenceCount` | 候选对应数 | `Integer` | 通过量化四维 PPF 哈希查表生成的模型-场景候选对应点对数量。 |
| `RmsError` | 均方根误差 | `Float` | 所有匹配内点对之间的三维欧氏距离均方根配准残差（单位与点云坐标一致）。 |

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
- 组合指纹 (Generation Fingerprint)：`3F9AB5AF35BE1C4F58F085FCBCBA353A3951B8CB548935FBF4CC5DC96B258446`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/PointCloud/Features/PPFFeature.cs`
- `type:ClearVision.Product.Infrastructure.Operators.PPFEstimationCore`
- `type:ClearVision.Product.Infrastructure.Operators.PPFMatchCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Features.SpatialHashGrid`
- `type:ClearVision.Product.Infrastructure.PointCloud.Matching.PPFMatcher`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 模型哈希构建 O(N_m * K_m)（命中缓存时 O(1)）；场景匹配与 RANSAC 校验 O(S * K_s * H + I * C) |
| 典型耗时 (Typical Latency) | 约 15~120 ms（经体素下采样至数千点的模型与场景点云粗配准） |
| 内存特征 (Memory Profile) | O(N_m * K_m + N_s + C)（C <= 5000 为候选对应点对上限） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：无初始位姿先验的三维散乱工件抓取引导粗定位（为下游 ICP 精配准提供初始 4x4 刚体变换矩阵）。
- 适合 (Suitable)：需要自动拦截球面/平面旋转对称导致的单值位姿歧义及低稳定性误匹配的稳健三维定位流程。
- 不适合 (Not Suitable)：纯平面、纯球面等缺乏独特局部曲率变化的几何退化目标（易触发对称歧义拦截）。
- 不适合 (Not Suitable)：未经体素下采样的几十万点原始点云直接匹配，或要求亚毫米最终精配准但未串联精配准步骤的场景。

## 已知限制 / Known Limitations
1. 当前采用无 alpha_m 的简化四维 PPF 哈希加 RANSAC 架构，属于粗配准算子，高精度抓取建议在下游串联 ICP 精化。
2. 当检出对称多解歧义（AmbiguityDetected=true）或稳定性/法线一致性未达门禁时，即使内点数达标也会将 IsMatch 与 VerificationPassed 置为 false。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
