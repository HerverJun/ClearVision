# 轮廓极值 / ContourExtrema

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ContourExtremaOperator` |
| 枚举值 (Enum) | `OperatorType.ContourExtrema` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于在指定坐标轴、任意方向角或参考点距离度量下精确查找轮廓极值点。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双精度定向轮廓极值线性扫描与自适应安全视口可视化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 CultureInfo.InvariantCulture 与有限值门禁严格解析多格式轮廓（Point/Point2f/Point2d/Position/字典/JSON）与参考点，任何 null 元素、非法 Direction 字符串或 NaN/±Infinity 立即失败关闭；全程在 IEEE-754 double 域执行单趟线性极值扫描（angle 模式使用 double.SinCosPi 并以首点局部中心化消除大坐标灾难性抵消，distance 模式采用防平方溢出欧氏范数），通过全局极值带确定性多级次序打破平局；可视化阶段按双精度包围盒自动计算最大 2048 px 各向同性缩放画布并以 [-16384, 16384] Liang-Barsky 线段裁剪彻底杜绝超大坐标 OOM 与 OpenCV XY_SHIFT=16 定点溢出。
- 先校验必填输入：`Contour`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Direction`、`ReferencePoint`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ContourExtremaCore（TryExecute / TryComputeExtrema / BuildCanvasPlan / TryClipSegmentLiangBarsky） + OpenCvSharp 安全视口绘制`
- `Cv2.Circle`
- `Cv2.Line`
- `Cv2.PutText`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Direction` | 搜索方向 | `enum` | horizontal | horizontal/水平方向 (X 轴)；vertical/垂直方向 (Y 轴)；angle/任意方向角；distance/参考点欧氏距离 | Yes | 未连入非空 Direction 端口时使用的极值度量模式：horizontal（或 x）、vertical（或 y）、angle（配合 AngleDeg）或 distance（配合 ReferencePoint）。 |
| `AngleDeg` | 投影方向角(°) | `double` | 0 | [-360, 360] | Yes | 仅在 Direction 为 angle 时生效：投影单位向量 (cos θ, sin θ) 的角度（单位 °，范围 -360~360，0° 为水平向右 +X，90° 为垂直向下 +Y）。 |
| `ReferencePoint` | 参考点回退坐标 | `string` | "" | - | Yes | 仅在 Direction 为 distance 且未连入 ReferencePoint 端口时使用的可选回退坐标（格式如 '100, 200' 或 JSON '{"X":100,"Y":200}'；留空则要求端口输入）。 |
| `RequireMultiplePoints` | 要求多点轮廓 | `bool` | false | - | Yes | 是否要求输入轮廓至少包含 2 个有效点；默认 false（允许有效有限单点轮廓输出重合的唯一极值点）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Contour` | 输入轮廓 | `Any` | Yes | 非空有效轮廓点集，支持 Point[]、Point2f[]、Point2d[]、Position[]、对应 IEnumerable<T>、JSON 点数组或含有限数值 X/Y 的字典点列表。 |
| `Direction` | 搜索方向 | `String` | No | 可选动态极值方向覆盖端口，支持 horizontal（别名 x）、vertical（别名 y）、angle（任意方向角）与 distance（到参考点距离）；传入非法字符串严格失败关闭。 |
| `ReferencePoint` | 参考点 | `Any` | No | distance 模式下的参考点坐标（支持 Point2f、Point、Point2d、Position、{X,Y} 字典、二元数组/元组或 'x,y' 字符串）；非 distance 模式下自动忽略。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `ExtremaPoints` | 极值点列表 | `Any` | 极值点列表（List<Point2f>），依次包含极小值点与极大值点（单点或两点重合时仅含 1 个点）。 |
| `MinPoint` | 极小值点 | `Any` | 选定方向投影或距离度量下的极小值轮廓点坐标（Point2f；双精度坐标同步输出于 MinPosition）。 |
| `MaxPoint` | 极大值点 | `Any` | 选定方向投影或距离度量下的极大值轮廓点坐标（Point2f；双精度坐标同步输出于 MaxPosition）。 |
| `Image` | 可视化图像 | `Image` | 按双精度包围盒自适应缩放并经 [-16384, 16384] Liang-Barsky 裁剪的黑底可视化图（上限 2048×2048），标注轮廓与红/绿 MIN/MAX 极值点。 |
| `MinValue` | 极小值 | `Float` | 极小值点对应的双精度轴向/方向角投影值或到参考点的最小欧氏距离（单位：px）。 |
| `MaxValue` | 极大值 | `Float` | 极大值点对应的双精度轴向/方向角投影值或到参考点的最大欧氏距离（单位：px）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AngleDeg` | metadata; - | visible: -; hidden: ALL(Direction != angle) | enabled: -; disabled: ALL(Direction != angle) | ALL(Direction != angle) | - | - | `CONTOUR_EXTREMA_ANGLE_ONLY_IN_ANGLE_DIRECTION` |
| `Direction` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Direction | `CONTOUR_EXTREMA_DIRECTION_OVERRIDDEN_BY_INPUT_PORT` |
| `ReferencePoint` | optional; - | visible: -; hidden: ALL(Direction != distance) | enabled: -; disabled: ALL(Direction != distance) | ALL(Direction != distance) | - | ReferencePoint | `CONTOUR_EXTREMA_REFERENCE_POINT_ONLY_IN_DISTANCE_DIRECTION` |
| `RequireMultiplePoints` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `CONTOUR_EXTREMA_REQUIRE_MULTIPLE_POINTS_OPTIONAL` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`034AC5662F685F534B8F766E0A4911083EE7E34C8015C84497FFF3DF0B4FA3E1`
- `type:ClearVision.Product.Infrastructure.Operators.ContourExtremaCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)，其中 N 为输入轮廓点数（单趟双精度线性极值扫描与分段裁剪） |
| 典型耗时 (Typical Latency) | 22 个合成 Golden 基准用例平均 < 0.25 ms |
| 内存特征 (Memory Profile) | O(N + W_vis * H_vis)，可视化画布上限受控于 2048×2048 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在已知轮廓点集上提取最左/最右、最上/最下、任意投影角度方向或距参考点最近/最远的边界极值点。
- 适合 (Suitable)：大视场拼接/世界大坐标偏移或存在共线重复极值点、需要双精度确定性平局决胜规则的下游几何尺寸测量。
- 不适合 (Not Suitable)：直接从原始图像提取轮廓（须先串联轮廓检测算子输出轮廓点集）。
- 不适合 (Not Suitable)：超出离散轮廓采样点精度的连续样条曲线拟合或曲率极值估计。

## 已知限制 / Known Limitations
1. 未知或非法的 Direction 字符串严格失败关闭（支持 horizontal/x、vertical/y、angle、distance）；仅当 Direction 缺省或为 null 时默认按 horizontal 计算。
2. distance 模式必须通过 ReferencePoint 输入端口或回退参数提供有限二维参考点；非 distance 模式下自动隔离 ReferencePoint 与 AngleDeg。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
