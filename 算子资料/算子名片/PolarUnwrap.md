# 极坐标展开 / PolarUnwrap

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PolarUnwrapOperator` |
| 枚举值 (Enum) | `OperatorType.PolarUnwrap` |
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
该算子用于将环形图像区域展开为矩形视图。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `圆环区域线性极坐标矩形展开` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：优先解析动态圆心端口或静态圆心参数，自动按外径圆弧周长推导缺省展开宽度；默认调用 Cv2.WarpPolar 生成极坐标图后按角度区间跨零度环绕切片、截取内外径列并转置重采样（若异常则自动回退构建三角函数坐标表调用 Cv2.Remap）。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Center`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.WarpPolar / Cv2.Transpose / Cv2.Resize / Cv2.Remap`
- `OperatorBase.Get*Param(...)`
- `Cv2.WarpPolar`
- `Cv2.Transpose`
- `Cv2.Resize`
- `Cv2.Remap`
- `Cv2.VConcat`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CenterX` | 中心X | `int` | 0 | - | Yes | 未提供动态 Center 端口时使用的圆环中心水平 X 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。 |
| `CenterY` | 中心Y | `int` | 0 | - | Yes | 未提供动态 Center 端口时使用的圆环中心垂直 Y 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。 |
| `InnerRadius` | 内半径 | `int` | 0 | [0, 100000] | Yes | 展开圆环的内圆起始半径（单位 px，范围 >=0 且须小于外半径，执行时上限钳位至图像短边一半）。 |
| `OuterRadius` | 外半径 | `int` | 100 | [1, 100000] | Yes | 展开圆环的外圆终止半径（单位 px，须大于内半径，执行时上限钳位至图像短边一半）。 |
| `StartAngle` | 起始角度 | `double` | 0 | [-3600, 3600] | Yes | 圆环展开的起始极角（单位 °，0° 指向水平正右方，顺时针递增，不可与终止角度相等）。 |
| `EndAngle` | 结束角度 | `double` | 360 | [-3600, 3600] | Yes | 圆环展开的终止极角（单位 °，小于起始角时自动加 360° 按正向跨度计算）。 |
| `OutputWidth` | 输出宽度 | `int` | 0 | [0, 20000] | Yes | 展开后矩形图像的水平像素宽度（单位 px）；设为 0 时按外径圆弧周长 round(2π×OuterRadius×角度跨度/360) 自动计算。 |
| `UseWarpPolar` | 使用WarpPolar | `bool` | true | - | Yes | 是否优先使用 OpenCV 原生 Cv2.WarpPolar 加速展开（true 优先调用并在异常时回退 Remap，false 直接使用三角函数 Remap 映射）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 包含待展开圆形或圆环区域的源图像，支持单通道灰度或多通道彩色图像。 |
| `Center` | 圆心坐标 | `Point` | No | 可选的动态极坐标圆心输入（支持 Position、Point/Point2f/Point2d 或含 X/Y 的字典），提供时优先于 CenterX/CenterY 参数。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 展开图像 | `Image` | 展开后的矩形条带图像：水平 X 轴从左到右对应 StartAngle 至 EndAngle 角度方向，垂直 Y 轴从上到下对应 InnerRadius 至 OuterRadius 径向，高度为 OuterRadius-InnerRadius。 |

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
- 组合指纹 (Generation Fingerprint)：`9258D351F1E4A53E290D3E7E0E701A92B691E80205110C41009FC9EDFFC594D8`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Method` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×C) |
| 典型耗时 (Typical Latency) | WarpPolar 路径在常规百像素级环宽下约 1~4 毫秒；回退至托管循环构建映射表的 Remap 路径耗时随展开面积增加 |
| 内存特征 (Memory Profile) | O(OuterRadius×max(W_out,360)×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：瓶盖、轴承端面、O 型圈、表盘或圆形法兰盘上的环形排布字符（OCR）与条码拉直展开识别
- 适合 (Suitable)：圆形密封圈、镜头镜片边缘或圆孔内壁周向划痕、缺口与毛刺的一维水平条带化检测
- 不适合 (Not Suitable)：相机斜视拍摄导致目标在图像中呈现明显椭圆而非正圆的未透视纠偏图像（直接按定半径展开会产生径向波浪摆动）
- 不适合 (Not Suitable)：圆心定位偏差较大且环带极窄的场景（偏心会导致环形目标在展开图中呈正弦曲线扭曲甚至脱出内外径窗口）

## 已知限制 / Known Limitations
1. 运行时会将 InnerRadius 与 OuterRadius 的最大上限钳位至输入图像短边的一半 min(Width, Height)/2，超出的外径部分会被自动收缩
2. 未连接 Center 端口时直接读取 CenterX/CenterY 参数（默认值为 0, 0 即图像左上角），需由上游圆定位算子传入 Center 或手动填写圆心像素坐标
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
