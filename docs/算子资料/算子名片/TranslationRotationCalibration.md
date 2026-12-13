# 平移旋转标定 / TranslationRotationCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TranslationRotationCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.TranslationRotationCalibration` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.2.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于从图像/机器人点对拟合二维刚性或相似变换，支持可选的 RANSAC 与 Huber 稳健模式。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维平移旋转刚体/相似变换稳健标定（SVD / 最小二乘 + RANSAC / Huber）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：从至少 3 组非共线二维图像-机器人点对（支持附加输入旋转角约束）求解 4 自由度相似变换（LeastSquares）或 3 自由度等距刚性变换（正交 SVD）；支持 None、RANSAC 两阶段一致性重拟合与 Huber 迭代重加权最小二乘（IRLS）三种抗离群模式，按内点 RMS<=0.15、最大残差<=0.30 评估门禁并输出 RigidTransform2D 类型的 CalibrationBundleV2。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `2D Umeyama Orthogonal SVD / Similarity Least-Squares + RANSAC / IRLS Huber + Angle Constraint`
- `OperatorBase.Get*Param(...)`
- `Cv2.SVDecomp`
- `Cv2.Transpose`
- `Cv2.Gemm`
- `Cv2.Determinant`
- `Cv2.Circle`
- `Cv2.PutText`
- `JsonSerializer.Serialize`
- `JsonDocument.Parse`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationPoints` | 标定点 | `string` | [] | - | Yes | 图像与机器人坐标点对 JSON 数组（至少 3 个非共线点，支持像素/物理坐标字段及可选旋转角度约束字段）。 |
| `Method` | 方法 | `enum` | LeastSquares | LeastSquares/最小二乘相似变换；SVD/SVD刚性正交变换 | Yes | 变换求解方法：LeastSquares 拟合含统一缩放尺度的 4 自由度相似变换；SVD 拟合纯旋转加平移的等距刚性变换。 |
| `RobustMode` | Robust Mode | `enum` | None | None/无稳健剔除；Ransac/RANSAC随机采样一致性；Huber/Huber迭代重加权 | Yes | 离群粗差抑制策略：None 使用全点直接拟合；Ransac 适合剔除大偏差野值；Huber 通过 IRLS 平滑降权中等偏差点。 |
| `RobustResidualThreshold` | Robust Residual Threshold | `double` | 0.3 | [1E-12, 1000000000000] | Yes | RANSAC 或稳健拟合判定样本为内点的最大物理残差阈值（单位：mm，默认 0.30）。 |
| `RobustMaxIterations` | Robust Max Iterations | `int` | 256 | [1, 10000] | Yes | RANSAC 采样或 Huber 迭代重加权求解的最大迭代轮数上限（1~10000，默认 256）。 |
| `RobustMinInlierRatio` | Robust Minimum Inlier Ratio | `double` | 0.5 | [0.1, 1] | Yes | 稳健拟合要求保留的最小内点占有效样本比例（0.1~1.0，默认 0.5）；不足时判定拟合失败。 |
| `HuberDelta` | Huber Delta | `double` | 0.15 | [1E-12, 1000000000000] | Yes | Huber 损失函数由二次损失过渡到线性降权区的拐点残差阈值 delta（单位：mm，默认 0.15）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | Yes | 可选的标定资产唯一标识字符串，配置后输出候选资产标记与内容哈希。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选背景图像；提供时将在克隆图像上分别以不同颜色绘制内点与被剔除的离群标定点位置。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | RigidTransform2D 类型（Rigid 或 Similarity 模型）的 CalibrationBundleV2 JSON 字符串。 |
| `CalibrationError` | 标定均方根误差 | `Float` | 内点样本集上的物理坐标重投影均方根残差（RMS Error，单位：mm，门禁要求 <= 0.15）。 |
| `MaxCalibrationError` | 最大标定误差 | `Float` | 内点样本集上的最大单点物理坐标重投影残差（单位：mm，门禁要求 <= 0.30）。 |
| `Accepted` | 质量达标 | `Boolean` | 标定是否收敛且同时满足内点 RMS <= 0.15 与最大误差 <= 0.30 的质量门禁。 |
| `TransformModel` | 变换模型 | `String` | 实际求解生成的二维变换模型名称（LeastSquares 对应 Similarity，SVD 对应 Rigid）。 |
| `RotationDeg` | 旋转角度(度) | `Float` | 拟合得到的图像坐标系到机器人坐标系的平面旋转角（单位：度 deg，范围 -180~180）。 |
| `AngleConstraintApplied` | 已应用角度约束 | `Boolean` | 指示输入标定点数据中是否包含有效角度字段并在拟合中启用了旋转角一致性约束。 |
| `RobustMode` | 稳健拟合模式 | `String` | 本次标定实际运行的抗离群稳健模式名称（None、Ransac 或 Huber）。 |
| `InlierCount` | 内点数量 | `Integer` | 最终参与模型参数确定的有效内点样本数量。 |
| `OutlierCount` | 离群点数量 | `Integer` | 被稳健拟合或角度一致性检查判定为粗差并剔除的离群样本数量。 |
| `Residuals` | 逐点残差 | `Any` | 稳健模式下按原始样本索引映射的每个标定点物理重投影残差字典（Dictionary<int, double>）。 |
| `Diagnostics` | 拟合诊断信息 | `Any` | 记录求解方法、估计尺度、旋转角、迭代次数、收敛原因及离群索引的结构化诊断字符串列表。 |
| `AllPointCalibrationError` | 全样本均方根误差 | `Float` | 包含离群点在内的全部有效输入样本重投影均方根误差（RMS）。 |
| `AllPointMaxCalibrationError` | 全样本最大误差 | `Float` | 包含离群点在内的全部有效输入样本最大单点重投影误差。 |
| `InlierIndices` | 内点索引列表 | `Any` | 最终保留为内点的标定样本在原始输入数组中的零基索引数组（int[]）。 |
| `OutlierIndices` | 离群点索引列表 | `Any` | 被判定为离群点的标定样本在原始输入数组中的零基索引数组（int[]）。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的平移旋转标定资产标识符，用于工程级标定资产归档。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否配置了非空资产 ID 与有效标定负载，可归档为候选标定资产。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | CalibrationData JSON 内容的 SHA-256 哈希摘要。 |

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
- 组合指纹 (Generation Fingerprint)：`E81FEBB61658F520A54721E09B6DDCAC10ABA8BFCF87F82D9918FE440CBE9BC0`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | None 模式 O(N)；RANSAC 模式 O(I * N)；Huber IRLS 模式 O(K * N)，N 为标定点数，I/K 为迭代轮数 |
| 典型耗时 (Typical Latency) | < 1 ms（数十个点对以内的纯代数 SVD / IRLS / RANSAC 求解） |
| 内存特征 (Memory Profile) | O(N)（无输入图像时）或 O(W*H + N)（传入图像绘制内点/离群点标记时） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机正视安装且横纵像素当量一致时，仅需少量移动旋转点位即可建立图像到机械手的刚性/相似坐标变换。
- 适合 (Suitable)：标定采样点混入个别视觉误检粗差时，利用 RANSAC 或 Huber 模式自动隔离离群点并输出逐点残差诊断。
- 不适合 (Not Suitable)：相机与工作平面存在明显倾斜透视畸变或 X/Y 轴存在非等比拉伸切变的场景（请改用 NPointCalibration 的 Affine 或 Perspective 模式）。
- 不适合 (Not Suitable)：所有采样点共线或重合导致旋转角无法唯一约束的退化点位轨迹。

## 已知限制 / Known Limitations
1. 至少需要 3 个有效非共线点对；启用 RANSAC 或 Huber 稳健模式时严禁输入含格式错误或非有限数值的畸形样本。
2. 质量验收硬门禁固定要求拟合收敛且内点 RMS 误差 <= 0.15 mm、最大误差 <= 0.30 mm。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
