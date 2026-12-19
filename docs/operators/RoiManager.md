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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于按矩形、圆形或多边形 ROI 裁剪图像或应用掩膜，保留源图像位深与通道数并输出空间上下文。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多形状感兴趣区域（ROI）裁剪、二值掩膜与空间坐标系传递` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置执行大小写无关图像端口规范化、CV_8U/CV_16U/CV_32F（1/3/4 通道）位深通道校验与 CV_32F 有限值门禁，仅按当前激活 Shape 物理隔离解析几何参数；多边形采用局部锚点指数缩放鞋带面积检验共线退化并以双精度 Sutherland-Hodgman 精确裁剪至图像画布，大坐标/大半径圆与超 16384 尺寸画布自动切换纯托管扫描线光栅化以彻底消除 OpenCV 16 位定点溢出；Crop 模式以独立缓冲区截取有效外接矩形并构建追加平移链的 RoiLocal 空间上下文，Mask 模式保持全图尺寸按掩膜无损复制源像素并透传原坐标系。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RoiManagerCore / Mat.CopyTo / Cv2.Circle / Cv2.FillPoly / Cv2.CheckRange / SpatialContextV1`
- `Cv2.Circle`
- `Cv2.FillPoly`
- `Cv2.CheckRange`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Shape` | 形状 | `enum` | Rectangle | Rectangle/矩形；Circle/圆形；Polygon/多边形 | Yes | 感兴趣区域的几何形状类型：支持轴对齐矩形（Rectangle）、正圆形（Circle）或任意顶点多边形（Polygon）。 |
| `Operation` | 操作 | `enum` | Crop | Crop/裁剪；Mask/掩膜 | Yes | ROI 作用方式：Crop 裁剪为有效外接矩形子图并更新局部空间坐标系，Mask 保持原图尺寸仅将 ROI 外部像素置零。 |
| `X` | X | `int` | 0 | >= 0 | Yes | 当形状为 Rectangle 时，矩形左上角在源图像中的水平列坐标（单位 px，最小值 0）。 |
| `Y` | Y | `int` | 0 | >= 0 | Yes | 当形状为 Rectangle 时，矩形左上角在源图像中的垂直行坐标（单位 px，最小值 0）。 |
| `Width` | 宽度 | `int` | 200 | >= 1 | Yes | 当形状为 Rectangle 时，矩形区域的水平像素宽度（单位 px，最小值 1，超出右边界部分自动裁剪至图像边缘）。 |
| `Height` | 高度 | `int` | 200 | >= 1 | Yes | 当形状为 Rectangle 时，矩形区域的垂直像素高度（单位 px，最小值 1，超出下边界部分自动裁剪至图像边缘）。 |
| `CenterX` | 圆心X | `int` | 100 | - | Yes | 当形状为 Circle 时，圆形 ROI 中心的水平像素列坐标（单位 px）。 |
| `CenterY` | 圆心Y | `int` | 100 | - | Yes | 当形状为 Circle 时，圆形 ROI 中心的垂直像素行坐标（单位 px）。 |
| `Radius` | 半径 | `int` | 50 | >= 1 | Yes | 当形状为 Circle 时，圆形 ROI 的像素半径（单位 px，最小值 1）。 |
| `PolygonPoints` | 多边形顶点(JSON) | `string` | [[10,10],[200,10],[200,200],[10,200]] | - | Yes | 当形状为 Polygon 时的顶点坐标 JSON 数组（支持 [[x,y],...] 或含 x/y/imageX/imageY/pixelX/pixelY 的对象数组，单位 px；空数组 [] 回退整图，少于 3 点、共线退化或损坏 JSON 均报错拦截）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取局部区域或施加二值掩膜的源图像，支持 CV_8U、CV_16U 或有限值 CV_32F 位深的 1/3/4 通道图像（可附带上游空间上下文）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | ROI图像 | `Image` | 保留源图像位深与通道数的目标图像：Crop 模式输出有效外接矩形尺寸独立缓冲区图像（圆形/多边形在形状外置零），Mask 模式输出与原图等尺寸且掩膜外置零的图像。 |
| `Mask` | 掩膜 | `Image` | 始终与输入源图像尺寸完全一致的单通道 8 位二值掩膜图像（CV_8UC1），ROI 内部为 255，外部为 0。 |
| `SpatialContext` | 空间上下文 | `Any` | 描述输出 ROI图像 像素坐标系与父坐标系变换关系的 SpatialContextV1 对象（Crop 模式追加局部平移矩阵，Mask 模式原样透传）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CenterX` | metadata; - | visible: -; hidden: ALL(Shape != Circle) | enabled: -; disabled: ALL(Shape != Circle) | ALL(Shape != Circle) | - | - | `ROI_CIRCLE_PARAMS_ONLY_WHEN_CIRCLE` |
| `CenterY` | metadata; - | visible: -; hidden: ALL(Shape != Circle) | enabled: -; disabled: ALL(Shape != Circle) | ALL(Shape != Circle) | - | - | `ROI_CIRCLE_PARAMS_ONLY_WHEN_CIRCLE` |
| `Height` | metadata; - | visible: -; hidden: ALL(Shape != Rectangle) | enabled: -; disabled: ALL(Shape != Rectangle) | ALL(Shape != Rectangle) | - | - | `ROI_RECTANGLE_PARAMS_ONLY_WHEN_RECTANGLE` |
| `PolygonPoints` | metadata; - | visible: -; hidden: ALL(Shape != Polygon) | enabled: -; disabled: ALL(Shape != Polygon) | ALL(Shape != Polygon) | - | - | `ROI_POLYGON_POINTS_ONLY_WHEN_POLYGON` |
| `Radius` | metadata; - | visible: -; hidden: ALL(Shape != Circle) | enabled: -; disabled: ALL(Shape != Circle) | ALL(Shape != Circle) | - | - | `ROI_CIRCLE_PARAMS_ONLY_WHEN_CIRCLE` |
| `Width` | metadata; - | visible: -; hidden: ALL(Shape != Rectangle) | enabled: -; disabled: ALL(Shape != Rectangle) | ALL(Shape != Rectangle) | - | - | `ROI_RECTANGLE_PARAMS_ONLY_WHEN_RECTANGLE` |
| `X` | metadata; - | visible: -; hidden: ALL(Shape != Rectangle) | enabled: -; disabled: ALL(Shape != Rectangle) | ALL(Shape != Rectangle) | - | - | `ROI_RECTANGLE_PARAMS_ONLY_WHEN_RECTANGLE` |
| `Y` | metadata; - | visible: -; hidden: ALL(Shape != Rectangle) | enabled: -; disabled: ALL(Shape != Rectangle) | ALL(Shape != Rectangle) | - | - | `ROI_RECTANGLE_PARAMS_ONLY_WHEN_RECTANGLE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | None; RoiManager copies and masks pixels directly at native bit depth without implicit depth conversion or dynamic-range rescaling. | Output Image preserves admitted input bit depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4) in an independent owned buffer; output Mask is always a full-frame CV_8UC1 binary mask. | Exact source numeric domain is preserved inside the active ROI while masked-out pixels receive exact zero. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Rectangle, Circle, and Polygon Crop/Mask ROI operations. | `Allowed` | `VerifiedSupport` | None; ROI crop and binary masking preserve native source bit depth and channel count directly without implicit bit-depth scaling. | Output Image preserves the admitted source bit depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4); output Mask is always a full-frame CV_8UC1 binary mask (0 or 255). | Preserves exact source numeric values inside the active ROI without rescaling; masked-out pixels are filled with exact zero in the source domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Rectangle, Circle, and Polygon Crop/Mask ROI operations. | `Allowed` | `VerifiedSupport` | None; ROI crop and binary masking preserve native source bit depth and channel count directly without implicit bit-depth scaling. | Output Image preserves the admitted source bit depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4); output Mask is always a full-frame CV_8UC1 binary mask (0 or 255). | Preserves exact source numeric values inside the active ROI without rescaling; masked-out pixels are filled with exact zero in the source domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are not admitted; RoiManager supports CV_8U, CV_16U, and finite CV_32F. | `Rejected` | `VerifiedRejection` | None | None | None | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout; RoiManager requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | None | None | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`1E1CE27E79C557084E43D9C640131B10FADB3397135B919C7E31A96A66CDDA2E`
- `type:ClearVision.Product.Infrastructure.Calibration.SpatialContextV1`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.RoiManagerCore`
- `type:ClearVision.Product.Infrastructure.Operators.RoiManagerImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C) |
| 典型耗时 (Typical Latency) | 掩膜光栅化与掩膜复制/子图克隆均在原图内存尺度完成，百万像素图像通常耗时 1~3 毫秒 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：圆形表盘、超大曲率半径弧边、异形冲压件或多边形检测区内屏蔽夹具与外部背景干扰，同时输出与全图等尺寸的 CV_8UC1 二值掩膜
- 适合 (Suitable)：8 位、16 位无符号整型或 32 位浮点灰度/BGR/BGRA 局部 ROI 裁剪检测后，通过 SpatialContextV1 将局部检出坐标自动映射还原至父图像或标定世界坐标系的级联流程
- 不适合 (Not Suitable)：旋转斜矩形区域的无黑边旋转摆正裁剪（Polygon 裁剪仍输出轴对齐外接正矩形并在斜边外置零，摆正需用仿射或透视变换）
- 不适合 (Not Suitable)：单次调用同时管理多个互不连通分离多边形或带内部镂空孔洞的复合环形掩膜（当前仅支持单个几何形状）

## 已知限制 / Known Limitations
1. 仅当 PolygonPoints 未配置、为空白字符串或为合法 0 元素空 JSON 数组 [] 时兼容回退至整幅图像范围；损坏 JSON、顶点数少于 3 个、共线零面积或与图像无有效面积交集时均严格失败关闭
2. 仅支持 1 通道、3 通道或 4 通道且位深为 CV_8U、CV_16U 或有限值 CV_32F 的输入图像；若几何区域与源图像范围无有效交集，算子直接返回“ROI区域超出图像边界”失败
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
