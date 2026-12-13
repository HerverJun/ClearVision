# ROI裁剪与掩膜 / RoiManager

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RoiManagerOperator` |
| 枚举值 (Enum) | `OperatorType.RoiManager` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于按矩形、圆形或多边形 ROI 裁剪图像或应用掩膜，并输出空间上下文。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多形状感兴趣区域（ROI）裁剪、二值掩膜与空间坐标系传递` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：在源图像等尺寸 CV_8UC1 画布上绘制矩形、圆形或多边形实心二值掩膜（255），计算与图像边界的有效交集包围盒：Crop 模式截取外接矩形独立缓冲区（圆形/多边形对包围盒外置黑）并构建带平移变换链的 RoiLocal 空间上下文；Mask 模式保留全图尺寸对外部区域按位清零并透传原坐标系。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.Rectangle / Cv2.Circle / Cv2.FillPoly / Cv2.BitwiseAnd / SpatialContextV1`
- `OperatorBase.Get*Param(...)`
- `Cv2.Rectangle`
- `Cv2.Circle`
- `Cv2.FillPoly`
- `Cv2.BitwiseAnd`
- `JsonDocument.Parse`
- `JsonSerializer.Deserialize`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Shape` | 形状 | `enum` | Rectangle | Rectangle/矩形；Circle/圆形；Polygon/多边形 | Yes | 感兴趣区域的几何形状类型：支持轴对齐矩形（Rectangle）、正圆形（Circle）或任意顶点多边形（Polygon）。 |
| `Operation` | 操作 | `enum` | Crop | Crop/裁剪；Mask/掩膜 | Yes | ROI 作用方式：Crop 裁剪为有效外接矩形子图并更新局部空间坐标系，Mask 保持原图尺寸仅将 ROI 外部像素置黑。 |
| `X` | X | `int` | 0 | >= 0 | Yes | 当形状为 Rectangle 时，矩形左上角在源图像中的水平列坐标（单位 px，最小值 0）。 |
| `Y` | Y | `int` | 0 | >= 0 | Yes | 当形状为 Rectangle 时，矩形左上角在源图像中的垂直行坐标（单位 px，最小值 0）。 |
| `Width` | 宽度 | `int` | 200 | >= 1 | Yes | 当形状为 Rectangle 时，矩形区域的水平像素宽度（单位 px，最小值 1，超出右边界部分自动裁剪至图像边缘）。 |
| `Height` | 高度 | `int` | 200 | >= 1 | Yes | 当形状为 Rectangle 时，矩形区域的垂直像素高度（单位 px，最小值 1，超出下边界部分自动裁剪至图像边缘）。 |
| `CenterX` | 圆心X | `int` | 100 | - | Yes | 当形状为 Circle 时，圆形 ROI 中心的水平像素列坐标（单位 px）。 |
| `CenterY` | 圆心Y | `int` | 100 | - | Yes | 当形状为 Circle 时，圆形 ROI 中心的垂直像素行坐标（单位 px）。 |
| `Radius` | 半径 | `int` | 50 | >= 1 | Yes | 当形状为 Circle 时，圆形 ROI 的像素半径（单位 px，最小值 1）。 |
| `PolygonPoints` | 多边形顶点(JSON) | `string` | [[10,10],[200,10],[200,200],[10,200]] | - | Yes | 当形状为 Polygon 时的顶点坐标 JSON 数组（支持 [[x,y],...] 或含 x/y/pixelX/pixelY 的对象数组，单位 px，少于 3 点或无效时回退整图）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取局部区域或施加二值掩膜的源图像，支持单通道灰度或多通道彩色图像（可附带上游空间上下文）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | ROI图像 | `Image` | 处理后的目标图像：Crop 模式输出有效外接矩形尺寸图像（圆形/多边形在形状外置零），Mask 模式输出与原图等尺寸且掩膜外置零的图像。 |
| `Mask` | 掩膜 | `Image` | 始终与输入源图像尺寸完全一致的单通道 8 位二值掩膜图像（CV_8UC1），ROI 内部为 255，外部为 0。 |
| `SpatialContext` | 空间上下文 | `Any` | 描述输出 ROI图像 像素坐标系与父坐标系变换关系的 SpatialContextV1 对象（Crop 模式追加局部平移矩阵，Mask 模式原样透传）。 |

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
- 组合指纹 (Generation Fingerprint)：`E097053D8B62C319C797AF1C3BAAFD302DA694F9B8FF98723F488943C7DFC0CF`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C) |
| 典型耗时 (Typical Latency) | 掩膜光栅化与按位与/子图克隆均在原图内存尺度完成，百万像素图像通常耗时 1~3 毫秒 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：圆形表盘、异形冲压件或多边形检测区内屏蔽夹具与外部背景干扰，同时输出与全图一致的二值掩膜
- 适合 (Suitable)：局部 ROI 裁剪检测后需通过 SpatialContextV1 将局部检出坐标自动映射还原至父图像或标定世界坐标系的级联流程
- 不适合 (Not Suitable)：旋转斜矩形区域的无黑边旋转摆正裁剪（Polygon 裁剪仍输出轴对齐外接正矩形并在斜边外填黑，摆正需用仿射或透视变换）
- 不适合 (Not Suitable)：单次调用同时管理多个互不连通分离多边形或带内部镂空孔洞的复合环形掩膜（当前仅支持单个连通几何形状）

## 已知限制 / Known Limitations
1. 当 PolygonPoints JSON 解析失败、顶点数少于 3 个或全部退化为 0 面积时，不会报错而是自动回退为覆盖整幅图像的默认矩形四顶点
2. 若矩形或圆形与源图像范围完全无交集（有效宽高 <=0），算子将直接返回“ROI区域超出图像边界”失败
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
