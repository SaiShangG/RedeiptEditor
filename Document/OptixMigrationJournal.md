# RedeiptEditor → SemiAutomatedTFF 迁移与验收日志

**截至 2026-12-09 15:37：**第 14 批已提交，第 15 批 Phase 布局读取器通过自动验收，实际读取当前布局的内容已核对。完整编辑器、运行时业务及 PLC 联调均未验收。

本日志记发生过的事，包括失败和撤回；[迁移 Skill](../.github/skills/optix-project-migration/SKILL.md) 记以后如何操作。以下时间为本地时间，同一天的批次按执行顺序排列。

## 范围和验收口径

- 源：`RedeiptEditor`；目标：`D:\Work\2027\Cytiva\SemiAutomatedTFF`。两个工程的 Studio 版本均为 `1.8.0.555-Stable`。最初核对的源、目标 Git 基线分别为 `2262c83`、`e2d2e65`；基线号不表示后续未提交改动已包含在该提交中。
- 最终目标是**保真迁入源工程全部现有功能**，不新增功能。目标 `main` 原功能保留，旧五套配方与新 `Receipt → Operation → Phase` 并存，不按名称合库。源编辑器没有电子签名，不新增签名，也不改目标签名流程。
- 本轮设备边界：保留 Driver1，Driver2 只做离线映射。未部署、未启动 Runtime、未连接 PLC。日志不保留凭据、设备地址或生产数据。
- **静态通过**指文件、节点、数据或引用已比对；**构建通过**指 C# 编译成功；**原生导出通过**指 Studio 成功加载并输出应用；**人工设计时通过**只记用户确认的批次。前三项不能代替主工程重开，更不能代替运行时验收。

## 01 · 目标盘点与并存决策（2026-12-09，只读）

目标已包含主窗口、登录与签名、PLC 通讯、批次记录、审计和五个原配方 Schema。核对了每个 Schema 的 `TargetNode` 与 `Store`：

| Schema | 目标模型 `Model/Recipe/…` | 原 Store |
|---|---|---|
| `LegacyRecipeSchema1` | `CIP` | `RecipeOperation1` |
| `LegacyRecipeSchema2` | `Equilibration` | `RecipeOperation2` |
| `LegacyRecipeSchema3` | `Batch` | `RecipeOperation3` |
| `LegacyRecipeSchema4` | `General` | `RecipeOperation4` |
| `LegacyRecipeSchema5` | `NWP` | `RecipeOperation5` |

**冲突检查：**两边均有 `MainWindow`、`NativePresentationEngine`；五个同名登录/日期时间 C# 文件即使忽略换行也不完全相同。源 `ReceiptDB` 节点的物理文件名为 `ReceiptEditorDB`。决定保留目标实现，逐项核对迁入依赖。本步未改工程，也未读取运行数据库。

## 02 · Driver2 离线映射及切换至 main（2026-12-09）

- 确认用户创建的 `RAEtherNet_IPDriver2/RAEtherNet_IPStation1` 已落盘。先在独立工作树映射，后按用户要求把已验证的修改转到目标 `main`；两份映射文件逐字节一致。此后不再以该工作树作为交付位置。
- **静态验证：**`OperationToPLC` 的 `Operation → OP`（不是 `OP2`）、`Phases → Phases`、`Batch → Batch`、`OperationHandshake → OperationHandshake` 均解析到 Driver2。源节点中 28 条显式控制器标签路径均有同名目标路径。
- **边界：**路径匹配不等于控制器在线、握手正确或写入获准。人工复查只看四个 NodeId 的设计值，不触发控制命令。

## 03 · 简化草稿试作与撤回（2026-12-09，已撤回）

曾建立简化草稿 UI、独立保存及权限逻辑、裁剪后的三个 Store 和本地缓冲。试作中核对过 5 张表的列及 24 个缓冲叶节点，C# 构建为 0 错误、27 警告。**这些结果仅属于已撤回的实现。**

用户明确要求只迁原有功能后，删除自建界面、脚本、裁剪定义和对应挂载项；未把草稿限制、签名要求或替代保存流程作为迁移成果。核对目标旧 UI、配方、驱动及安全配置未被替换。

## 04 · 原始资源、Phase 模型及持久化异常（2026-12-09）

- 原样迁入 80 个资源：`Echarts` 7、`Graphics` 13、`Images` 56、`PhaseConfiguratorTool` 3、`PhaseConfigure` 1。无覆盖，逐文件 SHA-256 相同。
- 对照源/目标的 VariableType 和 DataType：Driver2 的 `UDT_Phase.PP` 使用 `UDT_PhaseParameters1`。核对 Phase、参数、结束条件三个结构的有序字段；原版 `PhaseData` 仅调整四处驱动路径和两处类型名，反向替换后与源文件字节一致。
- **异常与处理：**用户打开目标后看不到界面。完整编辑器页面当时本就没有迁入；另外，之前确实落盘的 `UIData` 包含项和 `PhaseData` 后来不在目标磁盘上。消失原因未证实。确认目标工程已保存并关闭后，在下一批恢复。不把资源存在或一次文件比对当作 Studio 重开通过。

## 05 · 基础模型、Store、三个 Phase 组件及 FilterType 修复（2026-12-09）

| 阶段 | 迁入或验证 | 结果与边界 |
|---|---|---|
| 原版节点 | 恢复 `PhaseData`；挂入 `TreeListData`、`AuditData`、`FilterData`、`PhaseData`、`SystemData`、`PhaseConfigurator`、`UIConfigurator` 七组模型。迁入 `PanelPhaseParameters`、`PanelPhaseParametersValve`、`PanelPhaseParametersPump`。 | 能从工程根追溯这些文件；它们不是首页编辑器入口。 |
| 数据定义 | 迁入 `BatchRecipeEditorAuditDB`、`PhaseParametersDB`、`PhaseAuditDB`、`DB`、`ReportBuilder` 五个原版 Store 及 `GeneratePhaseColumns.cs`。 | 未复制历史数据、未调用建列方法。C# 构建 0 错误、27 警告。 |
| 首次打开 | 初查 133 个 YAML 文件可达；首次隔离导出记录 `Opening project canceled`。用户在目标主工程得到 `Supertype of data type '-1.FilterType' is not primitive`，无法打开。 | **文件可达不等于类型可解析。** 四处变量使用 `FilterType`，但源枚举目录漏挂。 |
| 修复和复验 | 补齐 `Model/UIData/Type/Filter` 中五个原版枚举，保留 GUID、成员和值；仅五处项目命名空间 `7 → 38`。 | 135 个 YAML 可达，四处使用解析到唯一枚举；已检查迁入变量对源自定义类型的引用。修复副本的 Studio 原生日志确认导出成功且有可执行产物；包装器终态未取得。 |

人工复核步骤：打开目标主工程 → 核对 `FilterData/FilterContext/BatchFilterContext/FilterContext` 的类型是 `FilterType`、值是 `1`（Batch）→ 打开三个 Phase 组件 → 核对五个 Store、五套旧配方及四条 Driver2 引用 → 关闭重开。同名的 `FilterData/FilterData/FilterType` 是原版字符串 `State`，不是要改的枚举变量。

## 06 · 筛选子页面和列表组件（2026-12-09，人工设计时已验收）

- **变更：**在 `UI/Widgets` 迁入 `Header`、`LeftContainer`、`TitlleValue`（源拼写）、`SearchState`、`SearchName`、`SearchByDate` 六项；在 `Components` 迁入三个 `*ListItem`、`ButtonWithIcon`、`IconLabelValue`、`OperationPhaseCard`、`IconTitleWithSubtitle`、`TitleWithSubtitle`、`Search`、`NewCheckBox`、`LabelValueHorizontal` 共十一项。同步原版 `GenerateCheckbox.cs`。
- **验证：**17 个图形类型、904 个节点条目和 8 条资源路径已比对；C# 构建 0 错误、27 警告。Studio 隔离副本原生日志确认导出成功且有可执行产物，未取得包装器最终退出码。
- **人工清单：**打开三个筛选子页面；核对 `SearchState` 的 `CheckboxContainer`、`GenerateCheckbox` 和 `NewCheckBox/Checkbox1`；打开三个列表项及卡片查看图标；核对 `SearchedString`、`DateFrom`、`DateTo` 的目标路径；检查五套旧配方及关闭重开。
- **反馈：**2026-12-09 13:28 用户回复“已验收”。记为本批设计时通过，不扩展为运行时动态复选框、完整筛选对话框、批次查询或 PLC 验收。

## 07 · 报表模板、样式与采样模型（2026-12-09，人工设计时已验收）

- **变更：**目标 `Reports/BatchReport` 原样保留。迁入侧改名 `RecipeEditorBatchReport`，与 `ReportBuilderStyle`、`ReportTemplates`、`StyleSheet2` 一起迁入；补齐 `Model/ReportBuilder` 和 `Loggers/ReportBuilder`，指向先前已迁入的 `DataStores/ReportBuilder`。
- **验证：**六份定义、2,764 个节点条目、10 个显式 ID 已比对。工程根可达，原目标定义未被替换。`Pressure`、`Temp` 的模型、记录器、表列均为 `Int32`。Studio 1.8.0.555 隔离副本原生日志确认导出成功并有可执行产物；未取得包装器最终退出码。
- **已知基线差异：**[流路图测试](../ProjectFiles/ReportDevelopment/Tests/VerifyFlowPathTemplate.py)期待 15 个直接矩形，源和目标均为 3 个；[页眉参数测试](../ProjectFiles/ReportDevelopment/Tests/VerifyHeaderParameters.py)的 `EditorName` 断言也在两边同处失败。两项均**未通过**；没有为迎合测试改动原模板。

用户反馈“已验收通过”。以下是当时的设计时清单；用户按批确认，未分别回报各项结果。不含运行、采样或 PDF 生成：

- [ ] `Reports` 下原 `BatchReport` 与迁入的 `RecipeEditorBatchReport` 均能打开。
- [ ] `ReportTemplates` 的 Header 有 `HeaderT3`、`HeaderT4`；Sections 有 `FlowPathSection`、`ProcessDataTable`、`SectionTemplate1`；Footer 有 `StandardFooter`。
- [ ] 迁入报表引用目标内的 `Reports/ReportBuilderStyle`；旧报表仍使用原配置。
- [ ] `Model/ReportBuilder/ReportBuilder` 下 `Pressure=32`、`Temp=56`，均为 `Int32` 设计初值。
- [ ] `Loggers/ReportBuilder` 指向 `DataStores/ReportBuilder`，两个采样变量链接上述模型，不是 PLC。
- [ ] 无修改关闭重开后，两个报表、模板仍在，本次打开无新增加载错误。

## 08 · 完整配方库与报表编辑器（2026-12-09，人工设计时已验收）

- **变更：**迁入完整 `DataStores/ReceiptDB`，未复制数据；报表编辑器 `PanelTest`、动态行类型 `ReportComponentRow`、`NetLogic/ReportLogic/ReportGenerationLogic` 已挂入工程树。未增加首页入口，未覆盖原报表或登录。报表服务有运行时启动逻辑，本批没有执行。
- **失败与修复：**直接引入 `BatchProcessDataLog` 的整条 C# 依赖链，首次构建在 `PhaseManager` 遇到 6 个未解析的 UI 类型。核对建表调用只依赖列类型映射后，撤回该批次临时引入的记录器、登录及树编辑依赖，仅将源映射方法和字段集合原样抽到内部 `BatchProcessLogColumnTypes`，调整建表脚本调用。没有伪造类型、删建表方法或启用采集。后续迁回记录器时应复用同一映射。
- **自动验证：**四份节点子树、九份 C# 文件按映射比对；核对根包含链、显式 GUID、库文件名不冲突及服务引用。五张表为 `Receipts`、`Operations`、`Phases`、`Batches`、`BatchProcessLog`。C# 构建 0 错误、27 警告。Studio 1.8.0.555 原生日志于 13:48:17 记录隔离副本导出成功，产物存在，随后正常关闭。此结果不证明数据库写入或报表生成正确。

人工清单（只用 Studio 设计模式）：

- [ ] 打开目标主工程。`DataStores/ReceiptDB` 的 `Filename` 为 `ReceiptEditorDB`，上述五表存在；能看到 `CreateBatchProcessTable`，不调用其方法。
- [ ] `UI/Panels/RecipeEditorPanels` 能打开 `PanelTest` 和 `ReportComponentRow`；`PanelTest` 含 `ReportEditor` 和 `ReportBuilderEditorLogic`。无需在首页寻找入口。
- [ ] `NetLogic/ReportLogic/ReportGenerationLogic` 的 `DataSources` 依次为 `BatchRecipeEditorAuditDB`、`PhaseAuditDB`、`PhaseParametersDB`、`ReceiptDB`；模板、样式和模型指向第 07 批的定义。
- [ ] 原目标的 `Reports/BatchReport` 和五套旧配方仍可查看。无修改关闭并重开，以上节点仍在且无新加载错误。

未启动 Runtime、生成 PDF、执行建表、部署或连接 PLC。本批不是完整 `Receipt → Operation → Phase` 编辑器的业务验收。

2026-12-09 13:58 用户反馈“验收通过”，对应上述第 08 批设计时清单，未单独反馈逐项结果。

## 09 · Phase 参数与结束条件模板（2026-12-09，人工设计时已验收）

已定位第 08 批首次编译报缺的六个类型：源 `Private/UITypeDefinitions.cs` 有六个包装类，原工程 `PhaseParaTemplateUnit` 定义其中五个图形类型，子目录 `EndConditionUnit` 定义 `PanelEndConditionsOperator`。用户确认目标工程已关闭。按源命名空间 URI 映射迁入八个原版类型（含其中五个报缺类型及三个配套类型），不迁入运行时管理器，不改首页。

- **暂缓：**`PhaseParaCompare` 的组合框 `Model` 及项类型使用两个项目 GUID。在源项目文件中仅查到引用，未找到对应的显式定义；不能据此判定源运行时一定失效。本批未复制这个组件，也未猜测替代绑定。
- **验证：**隔离副本按工程根核对八个模板可达，九个显式 ID 未与目标冲突；Studio 1.8.0.555 于 14:05:49 原生日志确认导出成功，有导出产物，且副本生成的 C# 含全部八个包装类。原生进程正常退出后停止仍在等待的包装脚本，未取得其最终退出码。核对目标 UI 清单未发生并发改动后安装，逐文件比对及根挂载复查通过；主工程 C# 构建 0 错误、27 警告。未启动 Runtime、部署或连接 PLC。

人工清单（仅设计模式）：

- [ ] 打开 `UI/Templates/PhaseTemplate/PhaseParaTemplateUnit`，可见 `PhaseSinglePara`、`PhaseValvePanel`、`PhaseParasPanel`、`PanelEndConditionGroup`；打开单参数及阀门面板，检查数值输入及 ON/OFF 显示。
- [ ] 展开 `EndConditionUnit`：可见 `SelectItemTemplatePanel`、`PanelEndConditionsEnable`、`PanelEndConditionsOperator`、`PanelEndConditionSelection`。打开运算符及选择面板查看设计布局，不操作设备。
- [ ] 检查原五套配方和第 08 批报表编辑面板仍在；不修改，关闭并重新打开目标主工程，上述节点仍可打开且无新加载错误。

2026-12-09 14:14 用户确认第 09 批设计时验收通过。动态创建 Phase 参数控件、缓冲数据回显和条件选择交互仍需待完整 Phase 页面可达后在隔离 Runtime 验证；本次反馈不包含这些项目。

## 10 · Operation 模板与 Dashboard 模型（2026-12-09，人工设计时已验收）

- **变更：**在 `UI/Templates/OperationTemplate` 迁入原版 `ControlFaceplates`、`ParameterWithStatus`、五个信息卡片、三个布局容器及 `BatchProgress`，共 11 个类型。完整 `Model/DashboardData` 保留 `ControlDashboard`、`ProductionDashboard`、`QualityDashboard`、`SustanabilityDashboard`（源拼写）四组。`CardChart` 暂缓：其 WebBrowser 依赖 `Model/EchartLibrary/PieCharts/Pie4/URL`，未用静态图片或空地址代替。未新增导航或向现有运行画面放置实例。
- **离线验证：**两份定义按源映射比对；1,010 个节点条目、16 个显式 ID；11 个不同图片资源与源字节一致。两种面板的绝对模型引用均能解析至目标，保留原表达式和相对链接。隔离副本原生日志于 14:20:46 确认 Studio 1.8.0.555 成功导出，产物存在，11 个包装类均生成。原生 Studio 退出后停止了仍在等待的包装脚本，未取得其退出码。安装后复核两个包含清单与节点文件，主工程构建 0 错误、27 警告。未启动 Runtime、部署或连接 PLC。
- **Studio 清单：**打开上述两个面板，检查模式选择框、输入框和状态开关布局；在 `ControlDashboard/Module` 核对 `Auto`、`Manual`；打开 `BatchProgress` 及信息卡片检查布局、图标。关闭重开，确认本批节点与旧五套配方仍在。
- **须 Runtime（未测试，待原版宿主页面可达）：**用与 PLC 物理或网络隔离的测试副本、临时数据目录，不在现场主工程运行。切换两个面板的模式：按源 `Enabled` 表达式，`Auto` 应禁用 `ControlFaceplates` 的输入框及 `ParameterWithStatus` 的数值输入和开关；`Manual` 应重新启用；再切回确认。验证启用状态无需写入实际设定值或操作阀门。模板预览、默认文字和导出结果不能证明交互有效。

2026-12-09 14:46 用户确认第 10 批设计时验收通过；未反馈 Runtime 测试。下一批写入前已从目标 `40ce229` 建立本地提交 `3826fa1`，仅含本批四个文件，提交后目标工作树干净。未推送。

## 11 · 配方信息面板与状态模型（2026-12-09，自动设计时验收通过）

- **提交基线：**写入前目标仓库为 `3826fa1`、源迁移文档为 `fe7c108`，均在 `main`，未推送。已确认目标工程关闭。
- **变更：**迁入 `UI/Widgets/ReceiptInfoPannel`（保留原拼写），以及 `Model/UIData` 原版 `ReceiptStatus`、`ReceiptStatusSet`、`DiscardedData`、`DiscardedInfo`、`RecipeList`。保留三组废弃列表配置及原 SQL，包括未提供查询初值的 `UnusedOperation/Query`。未执行查询，未接入发布、废弃或删除流程。
- **离线验证：**六份定义共 255 个节点条目，11 个显式 ID 未发现冲突，3 个图片资源与源字节一致。状态、选中树节点、图形类型及 `ReceiptDB` 的项目引用从根可解析。隔离 Studio 1.8.0.555 于 14:51:55 原生导出成功，产物和面板包装类存在；原生进程关闭后停止仍在等待的包装脚本，未取得其退出码。安装后复核定义与引用，目标构建 0 错误、27 警告。未启动 Runtime 或连接 PLC。
- **人工清单：**打开面板核对配方名、当前状态、可选状态、选中 Operation/Phase 的布局；核对 `ReceiptStatus` 的 `Development`、`Released`、`Discarded` 和 `ReceiptStatusSet` 的初值 `Development`；在 `DiscardedData` 的三个列表下查看各自 `ItemKindNodeId` 均指向迁入的 `ReceiptDB`。不修改关闭重开，核对节点及旧五套配方仍在。
- **需 Runtime，待原版宿主可达：**在与 PLC 隔离且使用临时数据的副本，分别选中测试 Receipt、Operation、Phase，核对名称回显；改变状态下拉选项，核对 `ReceiptStatusSet` 和当前状态标签随选择更新。该交互仅证明 UI 写入状态变量，不证明数据库持久化或正式发布/废弃成功。勿用真实配方做此测试。

2026-12-09 14:58 按用户要求改为自动验收。三个目标文件与本批已成功导出的快照逐一核对 SHA-256 相同，导出日志与产物已复核；仅覆盖上述离线项目，未人工查看 GUI 或执行状态切换。下一批前目标提交 `d83dba9`，未推送。

## 12 · 配方流程图形模板（2026-12-09，自动设计时验收通过）

- **基线与范围：**目标 `d83dba9`、源迁移文档 `904140d`，开始前均已本地提交。目标仅新增 `UI/Widgets/RecipeFlow/RecipeFlow.yaml` 并在 `Widgets.yaml` 挂入；不增加首页入口或批次运行逻辑。
- **验收：**完整模板文件与源逐字节相同，60 个节点条目、3 个显式 ID；从工程根解析到标题及两种行模板。验证标题左右组的 `Recipe:`、`Batch:` 和原值占位文本；`RecipeFlowOpRow` 与 `RecipeFlowPhaseRow` 源版都只有宽、高及对齐四项，没有遗漏行内容。隔离 Studio 1.8.0.555 于 15:02:19 原生导出成功，产物存在，三个生成类均继承 `FTOptix.UI.Panel`。原生 Studio 退出后停止仍在等待的包装脚本，未取得其最终退出码。安装后复验字节与包含链，主工程构建 0 错误、27 警告，Git 变更仅上述两文件。
- **Runtime 边界：**本批三个类型无事件、动态链接或 NetLogic，无独立交互需要现在运行。源 `OperationPanels` 的宿主实例绑定标题；`GenerateBatchRunFlow` 的动态步骤另用 `OperationListItem` / `PhaseListItem`。待宿主、批次数据和生成逻辑均迁齐后，再在断开 PLC 网络的隔离测试副本用测试数据核对标题和步骤；本批不证明列表生成或运行步高亮。未启动 Runtime、部署或连接 PLC。

## 13 · 界面时钟 NetLogic（2026-12-09，自动设计时验收通过）

- **先提交再迁移：**第 12 批两个目标文件与已导出快照 SHA-256 相同，目标提交 `c08b2e5`；源日志和 Skill 提交 `92baffb`。两边提交后均干净，均未推送。
- **范围：**原版 `SystemDataClockLogic.cs` 与同名 NetLogic 节点；仅向目标 `NetLogic.yaml` 添加包含项。未改动目标日期时间设置或旧配方。
- **自动验收：**C# 与源逐字节一致、无同名类；按模块 URI 将库索引 4 映射为 23；从工程根解析时钟节点和 `RefreshNow`，其方法元数据与脚本导出声明一致。脚本的两个写入路径解析至 `Model/UIData/SystemData/SystemData` 中的 `DateTime`（DateTime）与 `DateTimeText`（String），均无动态链接。核对原脚本的 1000 ms 周期与 `dd/MM/yyyy HH:mm:ss` 格式。
- **导出及落盘：**隔离 Studio 曾两次获取厂商云连接配置超时，日志中有错误；同一次导出于 15:09:57 明确成功，产物存在，原生进程正常关闭。包装脚本仍在等待，停止后未取得其终态退出码。安装后复验节点、原脚本和绑定，目标 C# 构建 0 错误、27 警告，变更范围为三个文件。
- **需 Runtime：**以后在与 PLC 网络隔离的副本观察两个变量连续数秒：时间应推进，文本与同一时间的日/月/年和 24 小时格式一致。设计时检查不证明实际刷新频率。本批没有启动 Runtime、调用 `RefreshNow`、部署或连接 PLC。

## 14 · 图表模拟数据及 DB 记录器（2026-12-09，自动设计时验收通过）

- **先提交再迁移：**第 13 批目标三文件 SHA-256 与原生导出快照一致；目标本地提交 `3904aa4`，源文档本地提交 `0810e32`，未推送。已确认目标工程关闭。
- **范围：**迁入完整 `Model/EchartLibrary/SimulateData`、`RandomData.cs` 和 `Loggers/DB`，使用既有 `DataStores/DB`。没有迁入或启动 HTTP 服务、图表页、真实批次记录器。目标仅六个文件变化。
- **自动验证：**模拟模型及 C# 均与源字节相同；脚本的八个常量与八个本地 `Float` 变量逐一匹配，无 PLC 动态链接。`Loggers/DB` 的八个相对链接及同名表列类型均匹配；记录器设置、方法 `StartTimer`、原脚本均保留。首次预检因 `Class: Reference` 的 `Target: ns=25;i=21` 中含模块编号而中止，未写入目标；按依赖 URI 映射、保留标识 `i=21` 后通过。工程根可达，隔离 Studio 1.8.0.555 于 15:17:12 导出成功，有产物，原生进程正常退出。停止仍等待的包装脚本，未取得其退出码。安装后逐文件及引用复核，C# 构建 0 错误、27 警告。
- **需 Runtime：**以后只在与 PLC 网络隔离、使用临时数据库的测试副本，修改一个模拟变量，检查它被原脚本恢复为预设值；分别核验记录器实际采样、时间戳和八列值。轮询期 1 秒不等于每秒一定新增一条记录，不能仅按行数验收。未启动 Runtime、触发方法、写入数据库、部署或连接 PLC。

### 第 14 批后：剩余范围盘点（2026-12-09，只读，不计入新批次）

按源、目标目录的直接子项比对，包含拆为 `File:` 的定义：配方页面组 13 项中目标有 2 项，Operation 仪表板 5 项中有 0 项，Widgets 顶层 20 项中有 10 项，NetLogic 顶层 12 项中有 2 项，EchartLibrary 顶层 7 项中有 1 项。同名只表示存在，不证明内容或运行行为一致。排除 Private、obj、bin、.vs 及 ` copy.cs` 后，50 份源 C# 中，目标同相对路径缺 33 份、11 份仅忽略换行后相同、6 份内容不同；六份中包含已适配的建表脚本和五份须保留目标实现的登录/时间脚本。各口径相互重叠，不能相加或当作完成率。

按可独立验证的业务依赖重组，预计剩 **10–15 个迁移批次**：Phase 类型与参数配置 2–3，配方树/数据库/原版编辑器 2–3，废弃/筛选/审计 1–2，批次编辑与执行的离线集成 2–3，图表与五个仪表板 2–3，原版导航及全量差异收口 1。最后一项须覆盖登录/安全冲突、翻译、资源、报表余项及其他工程类别，不按目录一律复制。另安排隔离 Runtime 验收，不含真实 PLC 联调。上述为规划值；若维持近几批的单组件粒度，或未解 GUID 和同名实现需单独处理，实际批数会更高。第 15 批开始前仍先提交已验收的第 14 批。

## 15 · Phase 布局读取与比较控件溯源（2026-12-09，自动验收通过）

- **基线与变更：**第 14 批目标六文件 SHA-256 与原生导出快照一致；目标本地提交 `77107c9`，源日志、Skill 和后续计划提交 `faf3b98`。目标关闭后仅迁入当前源版 `PhaseUILayoutJson.cs`、`PhaseUILayoutModel.cs`；沿用已迁入的 `PhaseConfigure/phase_ui_layout.sample.json`，未修改样例、节点或 UI。
- **解开第 09 批疑点：**源 Git `8ea736c` 将两个 GUID 分别定义为 `ParaCompareMethods` 及其 `>=` 项，`4439c1b` 删除整组，但当前 `PhaseParaCompare` 仍引用它们。当前样例不实例化该控件；未恢复旧模型、猜测绑定或宣称下拉已修复。比较类型仍为后续编译 `PhaseManager` 时要单列处理的依赖。
- **自动验收：**两份脚本和 JSON 分别与源逐字节一致。3 个区域及全部行容器路径可解析；19 项为单参数 7、阀门 7、结束条件组 3、结束条件运算符 2，对应模板均可达。隔离 Studio 1.8.0.555 于 15:36:29 成功导出且有应用产物；原生进程关闭后停止仍在等待的包装脚本，未取得其终态退出码。分别加载导出程序集和目标主工程构建出的程序集，直接调用原 `PhaseUILayoutJson.TryLoadFromFile`，对照 JSON 全部 190 个标量值（含条件配置和绑定）两次通过。主工程 C# 构建 0 错误、27 警告，目标 Git 仅两份新增脚本。
- **Runtime 边界：**没有启动 Runtime、渲染控件、绑定在线数据或连接 PLC。当前通过的是实际文件反序列化和模板路径验证；待 `PhaseManager`、宿主和树加载逻辑接齐后，再验证动态布局、选中 Phase 的参数回显和条件切换。

### 第 15 批后：按用户画面交付的执行计划（2026-12-09，只做规划）

以后用“入口 → 页面 → 原操作 → 数据 → 返回”定义模块，不以复制文件或编译成功代替功能交付。五张截图是界面和操作基准，不是要导入的业务记录。先提交第 15 批已确认内容，再执行下一批。按原路径、类型/ID、必要映射、脚本和资源内容核对已迁项：一致则复用，有差异先解释，不覆盖目标旧实现。

| 模块及顺序 | 复用、不重迁 | 增量与验收 |
|---|---|---|
| M1 Recipe Management 主页面 | ReceiptDB、Receipts、页眉与按钮资源 | 迁入 RecipeOverviewPanel，复核列表列、查询、选择、入口和 Exit。与目标原首页并存；先在隔离副本联装，未到位的目标页登记依赖，不造占位页、不发布无效按钮。 |
| M2 Recipe Editor | 信息面板、列表/卡片、Phase 模型、已迁参数模板和布局读取器 | 以原 RecipeEditorPanel 集成数据库与树加载、左右列表、中部参数、编辑命令和对话框。分别验证选中/回显、编辑保存/重开、返回；Discarded Recipe 作为维护子模块单独验。源版已删除的比较选项不恢复。 |
| M3 Audit Report | 审计库、筛选模型和已验收筛选子页面 | 迁 AuditPanel、审计事件及完整筛选调用链。隔离测试数据下核对一笔源版可审计操作、九列表格、搜索、More Filter 和返回。不是 PDF 报表，也不新增签名。 |
| M4 Phase UI Configurator | PhaseConfiguratorTool 静态资源、模型、JSON 和原布局读取器 | 源菜单实际打开 UIConfigurator；补原页面和 PhaseConfigurator 读写服务，不重做 Web 编辑器。用测试 JSON 验证 Get Json → 修改 → Save → 重开，另验布局能被原读取器读取。 |
| M5 Report Configurator | PanelTest、ReportComponentRow、模板/样式、报告生成服务和四个数据源 | 补 BatchConfigurator 外层与返回；源版两个 Report 标签均指向 PanelTest，不复制两份编辑器。隔离验证定义保存/重开、绑定、PDF 生成和预览，不覆盖目标旧 BatchReport。 |

M1 是集成骨架而非提前宣布所有入口可用；优先打通 M1↔M2，再接 M3–M5。主页面上的 Batch Editor、Control Dashboard 及其仪表板是后续独立模块；登录/退出和原五套配方列入最终并存回归。按模块记录“已复用/本次新增/自动设计时通过/待隔离 Runtime/未完成”；业务数据写入及设备动作不作为默认自动测试。

### M1 主页面 · 第 4 步隔离装入（2026-12-09，静态通过，Studio 验收未通过）

- 基线：第 15 批目标 `dae4444`、源文档 `8dcef62`。仅在目标隔离副本的 `RecipeEditorPanels` 挂入原版 `RecipeOverviewPanel`；没有替换首页、添加占位页、启动 Runtime 或写入目标 `main`。
- 静态：整页 555 个节点条目，按模块 URI 和工程根映射；从工程根可达，复用 Header、ButtonWithIcon。六个图标与源逐字节相同。`ReceiptDB` 查询为 `SELECT * FROM Receipts`；六列显示绑定均有对应字段。创建日期沿用源显示 `CreatedDateTime`、排序 `CreatedDate`，表中无后者，未宣称排序可用。
- 导航：8 个原事件均通过 `{PanelLoader2}` 调用 `ChangePanel`。Editor→RecipeEditorPanel、Discarded Recipe→DiscardedPanel、Audit Trail→AuditPanel、UI Configurator→UIConfigurator、Batch Report→BatchConfigurator、Batch Editor→BatchEditor、Control Dashboard→UnitMainDashboard、Exit→LoginPanel，八个目标页在对应路径均未挂入。目标已有 `PanelTest` 不等于已有 `BatchConfigurator`。
- 原生 A/B：Studio 1.8.0.555 带首页副本日志止于 Opening project；300 秒超时，包装器退出 1，无导出产物。相同提交、相同参数、不含首页的干净对照副本于 17:47:34 原生日志确认成功导出，有产物，随后正常关闭；对照包装脚本仍在等待，已停止，未取得其终态码。不能据此锁定某个按钮或别名为超时原因。目标工作区仍干净。下一步建议仅在诊断副本分离导航与内容，定位后以未删减首页复验；未经确认不执行。

### M1 主页面 · 第 5 步列表与导航对照（2026-12-09，仅诊断副本）

用户确认配方首页列表是 `RecipeOverviewPanel`；其中显示六列的是 `DataGrid1`，不是编辑页 `RecipeEditorPanel`。基于目标 `dae4444` 和第 4 步同一份已映射首页，保持原页面 ID、资源与挂载位置不变，串行运行 Studio 1.8.0.555：

| 副本 | 唯一主动移除的子树 | 原生结果 |
|---|---|---|
| A：六列表格保留 | 八个点击事件处理器（387 个节点条目保留） | 17:58:14 原生日志确认导出成功，有产物，17:58:22 Studio 关闭；仍在等待的包装脚本已停止，未取得其终态码。 |
| B：八个点击事件保留 | 一个 `DataGrid1`（474 个节点条目保留） | 日志止于 Opening project；300 秒超时、退出 1，无产物。 |

与第 4 步完整页超时、干净对照成功结合：导航事件保留时可在没有列表的条件下复现，六列表格在没有这些事件时可加载。尚未证明是哪一个按钮、加载器别名或目标路径导致；不代表列表运行时查询、排序或切页通过。未向 `main` 安装删减页面；目标仍干净，未启动 Runtime、部署或连接 PLC。下一步建议经确认后仅在副本改变 `NewPanel` 目标引用这一因素，保留其余事件、别名和列表做对照。

## 后续记录模板

自 2026-12-09 15:24 起按风险验证：普通批次做静态比对与适用的离线构建；新增自定义类型、调整命名空间或合并整页时加做隔离副本的 Studio 打开、关闭及加载日志检查；阶段性交付前再完整导出。各批记录风险依据、实际检查及未验证项。此规则不追溯更改前 14 批的验收结果，也不授权启动 Runtime 或连接 PLC。

每次迁移、修复或单独验证后，在本模板**之前**追加记录；同一批复验可在原批次下面追加日期和结果。保留失败、撤回和未验证事项，不用新的“通过”覆盖旧证据。同步更新开头的最新状态；有可复用经验时再更新 Skill。

```text
批次 / 日期 / 状态：
源功能 → 目标路径；本批迁入、保留或有意未迁的内容：
冲突或问题 → 原因（未知则注明）→ 处理：
自动/静态验证：检查对象、关键结果、失败项及证据：
人工清单：Studio 位置 → 操作 → 预期：
复验反馈：日期、通过/失败/待验、未覆盖范围：
```
