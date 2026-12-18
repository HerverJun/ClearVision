# 手眼标定 / HandEyeCalibration

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HandEyeCalibrationOperator` |
| 枚举值 (Enum) | `OperatorType.HandEyeCalibration` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于根据机器人位姿和标定板位姿求解手眼或简化眼在手外标定。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `机器人手眼标定（AX=XB 三维刚体变换求解）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 InvariantCulture（无千分位歧义、拒绝布尔与非有限数）解析配置参数与多格式三维位姿（Matrix4x4、4x4/16 元素数组、字典与 CalibrationBundleV2），对全部输入位姿强制执行 SE(3) 刚体正交性与 det(R)=+1 右手系校验，前置拦截纯平移、单轴平行旋转及 AX=XB 旋转迹失配退化轨迹；支持眼在手上（Eye-in-Hand）与眼在手外（Eye-to-Hand）双构型及 Tsai/Park/Horaud/Andreff/Daniilidis 五种求解器，对输出变换执行 SO(3) 正交化与可逆性后置复核，自动生成 HTML 诊断报告、补采位姿建议与 HandEye 类型 CalibrationBundleV2。
- 先校验必填输入：`RobotPoses`、`CalibrationBoardPoses`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `HandEyeCalibrationCore (SE(3) Rigid Guard & Trajectory Motion Gate) -> HandEyeCalibrationSolver.Solve (Cv2.CalibrateHandEye + SO(3) Post-Verification) -> HandEyeCalibrationValidator.Validate`
- `Cv2.CalibrateHandEye`
- `HandEyeCalibrationSolver.Solve`
- `HandEyeCalibrationValidator.Validate`
- `HandEyeCalibrationSolver.SolvePrevalidated`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CalibrationType` | 标定类型 | `enum` | eye_in_hand | eye_in_hand/眼在手上；eye_to_hand/眼在手外 | Yes | 相机安装构型：eye_in_hand 表示相机固连于机器人末端工具（camera->tool），eye_to_hand 表示相机固定于外部基座（camera->base）。 |
| `Method` | 方法 | `enum` | TSAI | TSAI/Tsai 经典两步法；PARK/Park 李群对数法；HORAUD/Horaud 四元数法；ANDREFF/Andreff 克罗内克积法；DANIILIDIS/Daniilidis 对偶四元数法 | Yes | OpenCV 手眼标定方程 AX=XB 求解算法：默认 TSAI 速度最快，PARK/DANIILIDIS 旋转与平移抗噪性更优（仅接受明确枚举名）。 |
| `CameraMatrix` | 相机矩阵 | `string` | "" | - | Yes | 可选的相机 3x3 内参矩阵序列化字符串（为空忽略；非空时严格校验 3x3 有限内参矩阵合法性）。 |
| `DistortionCoeffs` | 畸变系数 | `string` | "" | - | Yes | 可选的镜头畸变系数序列化字符串（为空忽略；非空时严格校验 0/4/5/8/12/14 维有限畸变系数向量合法性）。 |
| `CalibrationAssetId` | Calibration Asset Id | `string` | "" | - | Yes | 可选的手眼标定资产唯一标识字符串；配置后同步输出候选资产标记与内容哈希。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `RobotPoses` | 机器人位姿列表 | `Any` | Yes | 机器人基座与末端工具之间的 4x4 齐次刚体变换矩阵序列（支持 Matrix4x4 列表、4x4/16元素 JSON 数组或字典），数量须与标定板位姿一致且满足 SE(3) 正交约束。 |
| `CalibrationBoardPoses` | 标定板位姿列表 | `Any` | Yes | 相机坐标系下观测到的标定板 4x4 齐次刚体外参位姿序列，须与机器人位姿按采集时刻一一对应且满足 SE(3) 正交约束。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | HandEye 类型（Rigid3D 模型）的 CalibrationBundleV2 JSON 字符串，包含 4x4 手眼矩阵、逆矩阵及质量门禁状态。 |
| `ReprojectionError` | 平均位置误差 | `Float` | 手眼变换一致性校验的平均三维平移残差（单位与输入位姿平移单位一致，通常为 m）。 |
| `CalibrationQuality` | 标定质量评级 | `String` | 手眼标定一致性等级字符串（如 good、fair、poor），poor 时标定包不通过验收。 |
| `MatrixConvention` | 矩阵坐标约定 | `String` | 输出手眼变换矩阵的行主序/列主序及源坐标系到目标坐标系变换方向说明。 |
| `HtmlReport` | HTML诊断报告 | `String` | 面向工程师展示的完整手眼标定误差分布与诊断 HTML 报告文本。 |
| `Suggestions` | 优化建议 | `Any` | 针对当前位姿分布、旋转轴覆盖度或误差异常给出的改进建议列表。 |
| `SuggestedValidationPoses` | 建议验证位姿 | `String` | 推荐用于下一轮独立精度复核的机器人验证位姿 JSON 字符串。 |
| `CalibrationAssetId` | 标定资产ID | `String` | 关联的手眼标定资产标识符，用于工程级标定资产归档。 |
| `CalibrationAssetCandidate` | 可作候选资产 | `Boolean` | 指示本次输出是否具备非空资产 ID 与有效标定内容，可作为候选标定资产保存。 |
| `CalibrationContentHash` | 标定内容哈希 | `String` | CalibrationData JSON 内容的 SHA-256 哈希摘要，用于资产幂等比对。 |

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
- 组合指纹 (Generation Fingerprint)：`053BF1981109586E74866F54D57AF116F32B75CDBBEA9DCB254B4D5795F347A8`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationAssetCandidateOutput`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2Json`
- `type:ClearVision.Product.Infrastructure.Calibration.CalibrationBundleV2PoseHelpers`
- `type:ClearVision.Product.Infrastructure.Calibration.HandEyeCalibrationSolver`
- `type:ClearVision.Product.Infrastructure.Calibration.HandEyeCalibrationValidator`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DSerialization`
- `type:ClearVision.Product.Infrastructure.Operators.HandEyeCalibrationCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N^2)（N 为输入位姿对数量，构建相对运动对执行多轴旋转秩校验并求解 AX=XB） |
| 典型耗时 (Typical Latency) | 约 1~5 ms（10~30 组三维位姿对校验、求解与一致性报告生成） |
| 内存特征 (Memory Profile) | O(N^2)（存储 N 组 4x4 双精度刚体位姿矩阵、相对运动对及逐样本残差明细） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：机械臂末端搭载相机（眼在手上）或固定相机引导机械臂（眼在手外）的三维空间手眼关系标定。
- 适合 (Suitable)：标定后直接生成质量评级、HTML 可视化报告与建议验证位姿的调试与交付流程。
- 不适合 (Not Suitable)：仅在单一平面内做纯平移或绕单一平行轴旋转的退化采集轨迹（AX=XB 旋转与平移子问题秩亏不可解，前置门禁直接失败关闭）。
- 不适合 (Not Suitable)：仅需二维平面像素到机械手 XY 坐标映射且无三维姿态输入的场景（请改用 NPointCalibration 或 TranslationRotationCalibration）。

## 已知限制 / Known Limitations
1. 要求机器人位姿数与标定板位姿数严格相等（>=3 组），全部满足 SE(3) 右手刚体正交约束且至少包含两组绕非平行轴（夹角 >= 3°、旋转角 >= 1°）的有效旋转运动。
2. 输出 CalibrationBundleV2 的平移单位默认为米（m），输入两个位姿序列的平移量纲必须一致。
3. 当质量评级为 poor 时生成的标定包 Quality.Accepted 会被标记为 false。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
