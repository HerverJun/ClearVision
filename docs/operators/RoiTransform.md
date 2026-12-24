# ROI位姿变换 / RoiTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RoiTransformOperator` |
| 枚举值 (Enum) | `OperatorType.RoiTransform` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于根据匹配位姿（中心、角度、尺度）变换基础 ROI，并输出矩形 SearchRegion。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `位姿驱动 ROI 矩形变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以文化无关（InvariantCulture）与有限性门禁（double.IsFinite）严格解析 MatchIndex、AngleConvention、基准矩形 BaseRoi 及上游单目标或序列匹配位姿（兼容大小写无关字典、只读字典、JsonElement、强类型视觉值对象及匿名包围盒），将输入角度统一归一化至 [-180°, 180°)，围绕基准 ROI 双精度几何中心按显式 AngleConvention（默认 ImageClockwise 图像系顺时针为正，与 PointAlignment/PointCorrection/PositionCorrection 一致；可选 OpenCvCounterClockwise 兼容 Cv2.GetRotationMatrix2D 逆时针正角约定）执行象限精确三角旋转缩放（消除 90°/180° 浮点外扩毛刺与奇数尺寸半像素偏差）并平移至匹配中心，经 32 位整型溢出防护后输出轴对齐外接整数矩形 SearchRegion。
- 先校验必填输入：`BaseRoi`、`Matches`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `RoiTransformCore（TryExecute / TryParseBaseRoi / TryResolveMatchPose / TryTransformRoi）`
- `Cv2.GetRotationMatrix2D`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MatchIndex` | 匹配索引 | `int` | 0 | [0, 100] | Yes | 选取目标的从零开始索引（0~100，默认 0 取首个目标；单目标输入仅允许索引 0）。 |
| `AngleConvention` | 角度正方向约定 | `enum` | ImageClockwise | ImageClockwise/图像顺时针(与定位纠偏一致)；OpenCvCounterClockwise/OpenCV逆时针(GetRotationMatrix2D) | Yes | 输入匹配角度的正方向约定（均归一化至 [-180°, 180°)）：ImageClockwise 为图像坐标系 Y 轴向下顺时针为正（与 PointAlignment/PointCorrection/PositionCorrection 一致，默认）；OpenCvCounterClockwise 为 OpenCV GetRotationMatrix2D 逆时针为正（兼容模板/形状匹配角度）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `BaseRoi` | 基准ROI | `Rectangle` | Yes | 示教基准矩形区域，支持 OpenCvSharp.Rect、RegionOfInterest、JsonElement 或包含正整数 Width/Height 与整数 X/Y 的字典。 |
| `Matches` | 匹配位姿 | `Any` | Yes | 上游匹配结果对象/字典或匹配序列（支持字典、只读字典、JsonElement、Position、Point/Point2f/Point2d、DetectionResult 等），提取中心点及可选 Angle、Scale。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `SearchRegion` | 跟踪搜索区域 | `Rectangle` | 按目标位姿变换后的轴对齐整数外接矩形字典（含 X、Y、Width、Height 四个整型字段）。 |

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
- 组合指纹 (Generation Fingerprint)：`7EAFDD089D284FF9AC9188834ECC0B202306BB7B7E68B4CBEB4E46DCC2F911AC`
- `type:ClearVision.Product.Infrastructure.Operators.RoiTransformCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(I+C)，其中 I 为定位到 MatchIndex 的遍历步数，C 为角点或字典字段数 |
| 典型耗时 (Typical Latency) | < 0.05 ms（零原生图像分配的纯托管双精度标量几何运算） |
| 内存特征 (Memory Profile) | O(C)（归一化字段字典） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将形状匹配、模板匹配、平面匹配或目标检测输出的位姿桥接转换为下游卡尺、边缘或缺陷算子的动态跟随搜索窗口。
- 适合 (Suitable)：已知示教基准 ROI 在帧间发生平移、旋转与尺度变化时的快速搜索框重定位。
- 不适合 (Not Suitable)：在算子内部同时跟踪输出多个目标的 ROI 列表或自动按分数重新排序选优。
- 不适合 (Not Suitable)：需要保留斜矩形旋转角或透视四边形掩膜、无法用轴对齐外接矩形近似的局部裁剪。

## 已知限制 / Known Limitations
1. 输出 SearchRegion 为变换后四个角点的整数轴对齐外接矩形（AABB），发生 45° 等旋转时外接框面积会增大。
2. 算子不接收图像输入端口，不在内部将 SearchRegion 裁剪至图像边界内（交由下游含图像算子裁剪）；有限的非正缩放系数（Scale <= 0）会自动重置为 1.0，而非有限坐标/角度/尺度、畸形 BaseRoi（Width/Height <= 0）、MatchIndex 越界或 32 位整型范围溢出均严格失败关闭。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
