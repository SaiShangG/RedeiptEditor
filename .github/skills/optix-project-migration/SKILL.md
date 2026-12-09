---
name: optix-project-migration
description: "仅用于本次 RedeiptEditor → SemiAutomatedTFF 迁移。继续迁移、处理节点或类型冲突、排查 Studio 打开失败、核验功能保真或总结经验时使用。每批完成或受阻前，把新发现和验证结果回写本 Skill。"
user-invocable: true
---

# RedeiptEditor → SemiAutomatedTFF 迁移

本 Skill 放在源仓库，只指导这两个工程的迁移。目标是迁入源工程**已有的全部功能**，同时保持目标原功能。分批实施不等于裁剪最终范围。

## 每次执行

开始下一个迁移批次之前，先为上一批做本地 Git 检查点：核对分支、已有提交、暂存区和逐文件范围；目标工程变更与源仓库的日志/Skill 分开提交，不夹带无关改动，不推送。已有提交不重复提交，工作树无变化不造空提交。提交不是设计时或 Runtime 验收。

1. **确认基线。** 读取两边 `IDEVersion.txt`、根 `.optix` 和 Git 状态。本次两个工程均为 Studio `1.8.0.555-Stable`。写工程节点前确认目标 Studio 已保存并关闭；在目标 `main` 工作区修改，不把独立工作树当作用户正在打开的工程。发现上次存在的节点或用户改动消失时，先只读核对，不覆盖、不猜原因。
2. **按原功能列依赖。** 从本批原版页面、方法或模型出发，列出图形类型、数据类型、动态链接、绝对路径、NetLogic 字符串查找、会话或别名、Store/表、资源和启动行为。区分：文件已复制、类型在项目树可见、导航入口可达、业务功能可用。四者不能互相代替。
3. **先核冲突，再绑定。** 同名不等于同一对象。核对父路径、节点类别、类型定义、NodeId 和数据用途；Store 同时查 `Filename`。跨项目命名空间按 `.optix` 的 URI 和 `ProjectNamespaceIndex` 映射，不全局替换数字。原实现不同则保留两侧，仅适配迁入侧必要引用，不覆盖目标实现。
4. **遵守并存边界。** 目标五套旧配方 CIP、Equilibration、Batch、General、NWP 保留原模型、库和执行路径；源 `Receipt → Operation → Phase` 不按名称与旧配方合并。源编辑器没有电子签名，不添加签名，也不改变目标签名流程。不用新草稿界面、重写的保存方法或裁剪表结构替代原版行为。
5. **默认离线。** 保留目标 Driver1；源工程的控制器引用映射到目标 Driver2，本轮不联网联调。不要启动 Runtime、部署、写 PLC、测试握手或把源数据库覆盖到目标。隐藏按钮不等于隔离：还要查启动订阅、周期任务和字段加载/保存时的写入。
6. **逐层验收。** 依次检查根 `.optix` 到节点的 `File:` 链、变量自定义类型及其基型、节点/方法/资源绑定、C# 离线构建、Studio 原生加载或隔离副本导出。比对受保护的旧节点与本批前基线。请用户在项目树按具体路径复核，需要验证持久化时再关闭重开。未进行的运行时、权限或设备测试必须明确写为未验证。
7. **回写经验。** 每遇到新问题、新方法，或旧结论被新证据推翻，在本批答复前更新下表。已知案例更新原行，不重复堆日志。记录“现象 → 已证实原因或未知 → 保真的处理 → 验证证据及局限”；尚未复现的标为待验证。若经验改变操作方法，同时修订上面的步骤。无新经验不凑条目。不要记密码、端点、生产记录、原始日志或整段客户代码。
8. **维护[迁移与验收日志](../../../Document/OptixMigrationJournal.md)。** 开始前查上一批状态；每次迁移、修复、撤回或单独验证，都在答复前按日志模板追加批次或在对应批次追加带日期的复验结果。即使失败、受阻或没有新经验也要记。用户说“已验收”时注明对应批次与验收层级；不要以新结果抹掉先前失败。日志记事实和待验清单，本 Skill 记可复用方法。两者都只维护在源工程。

## 本批人工验收方法（设计时，不运行）

自第 11 批复验起默认由助手自动做设计时验收，不再要求用户逐项点检。记录实际使用的验证输入、原生导出、落盘比对和未覆盖项；自动通过不写作人工 GUI 通过。只有发现冲突、需要用户决策或无法自动覆盖的验收项时再单列。写入前确认目标已关闭的要求不变。

- 每批另列“需 Runtime 验证”或说明本批无独立运行时用例。由源表达式/脚本给出前置条件、操作与可观察结果；区分“现在可测”和“待宿主页面迁入”。例如 `Auto`/`Manual` 选择改变三个控件的 `Enabled`，只能在页面实例上验，不必实际输入设定值或操作设备。告知测试需求不等于获准启动 Runtime；须先隔离 PLC 网络和测试数据。

- 用 Studio 打开目标主工程，按本次打开时间检查日志。无修改关闭后再打开一次，确认节点仍在；若打开失败或提示跳过错误，不保存，记录本次第一条错误。
- 枚举检查选实际使用它的 `Model/UIData/FilterData/FilterContext/BatchFilterContext/FilterContext`：类型应为 `FilterType`，值为 `1`（Batch）。不要选 `FilterData/FilterData/FilterType`：那个同名变量在原工程就是字符串 `State`。
- 在 `UI/Widgets/PhaseConfiguration` 设计视图打开三个原组件；核对五个新增 Store、五个旧 RecipeSchema 和四个 Driver2 引用。只读属性，不连接驱动、不调用方法。首页没有完整编辑器入口不算本批失败。
- 筛选与列表组件批次：在 `UI/Widgets` 打开 `SearchName`、`SearchByDate`、`SearchState`；状态页验证 `GenerateCheckbox` 和 `CheckboxContainer`，不要求未运行时出现动态行。`UI/Widgets/Components` 应可见 `NewCheckBox`（含 `Checkbox1`）、三个 `*ListItem` 和 `OperationPhaseCard`。验证类型与图片可见，不把完整筛选执行、批次查询或树加载记作已通过。
- 用户已确认上批筛选与列表组件通过设计时验收。报表批次则另验：原 `Reports/BatchReport` 与迁入的 `RecipeEditorBatchReport` 并存；展开 `ReportTemplates/Header`、`Sections` 与 `Footer` 对照源版；在 `Loggers/ReportBuilder` 核对 Store 与 Pressure、Temp 的相对链接。导出成功不等于已采样或已生成 PDF。
- 这些是人工测试方法，不是已通过的结果。记录主工程路径、Studio 版本、失败步骤和第一条错误；只有用户反馈或对应环境的验证证据才能把人工项标为通过。

## 本次案例与证据

| 现象 | 已确认的原因或边界 | 处理与验证 |
|---|---|---|
| 在目标工程里找不到先前修改 | 曾在独立工作树修改，而用户打开目标 `main`。另一次，先前已验证的模型文件后来在磁盘上消失；**消失原因没有证实**。 | 核对用户实际打开的 `.optix`、Git 根、分支、磁盘文件和挂载链。写入前关闭目标工程；不能仅凭目录存在、窗口标题或一次静态检查断言已保存。 |
| 资源迁完，首页没有编辑器 | 静态资源、图形类型和导航入口是三层。已迁 `UI/Widgets/PhaseConfiguration` 的三个类型，不代表完整的 `RecipeEditorPanel` 或首页入口已迁。 | 静态文件逐个比 SHA-256（首批 80 个一致）；检查类型时给用户项目树路径，检查入口时另验导航引用。不要为“看得见”新造一个编辑器。 |
| 静态节点树看不出状态筛选依赖哪个复选框模板 | 源 `GenerateCheckbox.cs` 按名称寻找 `NewCheckBox`，再取实例中的 `Checkbox1`；`FilterDialogLogic.cs` 还调用 `BatchEditorLogic.Instance` 和 `GenerateTreeList.Instance`。 | 本批迁入三个筛选子页面、原脚本及所需模板，保留原名；完整对话框待其调用方可用再接入。17 个图形类型逐节点比对，仅适配项目路径/命名空间，核验 8 条资源路径；Studio 1.8.0.555 隔离副本原生日志记录导出成功且有导出产物。动态行生成和应用筛选尚未运行验收。 |
| 同名报表与旧模板测试同时出现 | 源、目标各有 `Reports/BatchReport` 且内容不同。源 `VerifyFlowPathTemplate.py:26` 预期 15 个直接 `ReportRectangle`，源版实际为 3 个；`VerifyHeaderParameters.py:73` 的 `EditorName` 断言在源版也失败。 | 保留目标原报表，迁入侧名为 `RecipeEditorBatchReport`；检查节点、脚本对旧名的引用，后续迁入的调用方也须沿用映射。两个测试对源、目标均在同一断言失败，不修改旧模板去迎合测试。报表、模型和记录器六份定义逐节点比对，原生导出有成功日志和产物；旧测试仍未通过。 |
| 源目标有重名 UI、脚本或数据库概念 | `MainWindow`、`NativePresentationEngine` 重名；五个同名登录/日期时间 C# 文件忽略换行后内容仍不一致。源 `ReceiptDB` 节点的 `Filename` 实际是 `ReceiptEditorDB`。 | 对两侧定义和调用方做差异检查。不覆盖同名脚本、窗口或数据文件；仅编译通过不能证明保存到了正确的库。 |
| Driver2 的标签路径存在，但类型不能照抄 | 源 `UDT_Phase.PP` 使用 `UDT_PhaseParameters`；目标 Driver2 对应 `UDT_PhaseParameters1`，无后缀的名称已在 Driver1 出现。 | 核对 VariableType 和 DataType 的有序字段、类型及数组形状，再映射 `PP`。原版 `PhaseData` 的四条路径和两处类型名反向替换后与源字节一致。28 条显式标签路径在离线标签树找到同名路径，不代表在线值或执行行为已验证。 |
| 迁出了简化的草稿 UI、写入逻辑和表子集 | 这是替代实现，不是原功能迁移；草稿可编辑也不能证明原版发布、废弃、批次和审计功能得到保留。 | 已移除该替代实现。后续按源定义成组迁入，逐项比对页面、方法、表字段和启动行为；缺依赖就记录缺项，不用自造功能补齐。 |
| `Supertype of data type '-1.FilterType' is not primitive`，Studio 无法打开 | 迁入了 `FilterData` 的四处 `DataType: FilterType`，但漏了源 `Model/UIData/Type/Filter`。此前 `File:` 引用检查和 C# 构建都通过，却没有验证自定义类型可解析。 | 补回源 `Type/Type.yaml → Filter/Filter.yaml` 及五个原版枚举，保持 GUID、成员和值，仅把定义内五处项目命名空间 `7` 映射到目标 `38`。经根节点遍历，四处使用都解析到唯一枚举；已检查迁入变量对源自定义数据类型的引用。不要改成整数绕过加载错误。 |
| Studio 导出呈现“取消”或工具调用被打断 | 首次隔离导出日志为 `Opening project canceled`，不能由此断定具体原因。补齐枚举后的另一次调用被打断，但原生进程留下了终态日志和产物。 | 不盲目重跑。核对**同一次**导出的输入、日志和输出：2026-12-09 修复后原生日志记录 `Application succesfully exported` 并正常关闭，输出有 `FTOptixApplication/FTOptixRuntime.exe`。这验证的是**修复副本的原生加载和导出**；未取得包装器最终退出码，未验证用户主工程重开或运行时业务。 |

| 建表脚本随记录器引入后，编译在 `PhaseManager` 报 6 个 UI 类型缺失 | 建表仅依赖列类型映射。六个 UI 包装类实际在源 `Private/UITypeDefinitions.cs`；其图形定义分布在 `PhaseParaTemplateUnit` 及子目录 `EndConditionUnit`。 | 本批仅抽出原映射，保留完整源表及生成方法；构建和隔离导出成功。后续迁回记录器时复用同一映射；迁 Phase UI 时应迁原图形定义并验证目标生成的类型，不复制源 `Private` 或造桩。 |

| 模块路径映射正确，但组合框引用的是内嵌 GUID | 源 `PhaseParaCompare` 的 `Model` 和项类型有两个项目 GUID，文本搜索未找到显式定义，不能断定它们运行时无效，也不能擅自改为空。 | 暂缓该组件，独立迁入其余八个类型。隔离导出后检查**目标生成的** `Private/UITypeDefinitions.cs` 包含每个预期包装类，再比对目标清单基线并安装；这不代替控件运行时验收。 |
| 流程行模板设计时没有内容 | 两个 `RecipeFlow*Row` 类型在源版仅含尺寸与对齐；`GenerateBatchRunFlow` 实际使用另一组列表项。 | 分别查宿主实例及生成器的取型逻辑，不按模板名称推断业务行为。不向空模板补控件，也不把加载成功当作动态步骤已验收。 |
| 原生导出日志有厂商云配置超时，但也有成功记录 | 第 13 批同一日志中，两次云配置请求失败后，Studio 完成导出并关闭，产物存在。 | 分开记录外部配置诊断、工程导出终态和包装脚本退出状态；不能报告“日志无错误”，也不能用云服务超时替代工程加载结论。 |

产品行为查证结合项目的 `zh-help-reference` 与版本匹配的 1.8 本地帮助；Studio 导出按 `factorytalk-optix-cli` 的隔离副本、独立日志和不部署要求执行。若后续目标版本、现场结论或用户授权有变，更新相应案例，不把本次经验推广成所有项目的产品保证。
