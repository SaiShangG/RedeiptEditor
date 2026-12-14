# 运行时报表构建器实施方案与执行步骤（三栏 UI 重设计）

- 编制日期：2026-10-30。
- 本轮修订：2026-11-02，根据用户提供的 UI 草图重新规划编辑器。
- 项目：RedeiptEditor。
- 版本基线：FactoryTalk Optix Studio `1.7.1.46-Stable`，依据 [IDEVersion.txt](../../IDEVersion.txt)。
- 文档范围：提供开发架构、实施顺序、验证门槛和验收清单；本次不实现或修改报表功能。
- 状态：已有构建器作为基础；本轮三栏 UI、报表删除和编辑器分页符支持均为待实施设计。历史验证记录不代表新设计已实现或通过验收。

## 1. 结论与推荐路线

保留“设计时维护模板 Type，运行时创建报表配置，生成时组装独立报表实例”的既有路线；本轮将集中式设置表单重设计为草图中的三栏编辑器，不重新开发 PDF 引擎：

```text
Studio 中的报表组件 Type
        |
        v
模板目录自动发现 --> Runtime 报表编辑器 --> 报表定义 JSON
                                              |
                                              v
                               校验模板、字段、数据源及布局
                                              |
                                              v
                               组装本次任务的 Report 实例
                                              |
                                              v
                               GeneratePdf --> 完成事件
                                              |
                                              v
                               成功后显示 PDF，释放任务资源
```

核心原则：

1. `ReportTemplates` 作为设计时模板库保留，不直接作为用户成品报表输出。
2. 用户编辑的是报表配置与组件实例，不修改原始模板 Type。
3. 不在 Runtime 修改项目 YAML，也不依赖运行时节点自动写回 Studio 工程。
4. 报表定义持久化；生成用节点可以临时创建，并在下次启动时由定义重新构建。
5. 优先使用现有 `FTOptix.Report`、`Store` 与 .NET 能力，不引入第三方 PDF 引擎。
6. 复用已有模板发现、字段绑定、定义持久化及生成队列。新列表交互、删除和分页符单独验证，不把现有生成成功当成新功能已通过。

“用户创建一份 Report”在界面上是创建一份可保存、可再次打开的报表定义。既有实现按定义建立 GeneratedReports 中的常驻节点，重启后从 JSON 重建；每次生成另外建立任务独占实例。持久化依据是定义文件，不是临时节点或旧 NodeId。

### 1.1 已确认的执行范围

- 模板使用现有 `Reports/ReportTemplates`；不重新制作或替换已有页眉、正文类型。
- C# 文件组织在 [NetLogic/ReportLogic](../NetSolution/NetLogic/ReportLogic) 下，对应项目节点 `NetLogic/ReportLogic`。
- UI 继续使用 `UI/Panels/RecipeEditorPanels/PanelTest/ReportEditor`，保留 PanelTest 的类型身份和现有 Report 导航入口；不另建独立报表页面。
- Model 当前值来源为 `Model/ReportBuilder/ReportBuilder`，目前包含 Pressure、Temp。
- Store 为 `DataStores/ReportBuilder`；实际工程中的表名是 `ReportBuilder`，不是问卷中的候选名 DB。数据来自 `Loggers/ReportBuilder`，实现应从元数据读取真实表及列。
- Header、Sections、Footer 都允许多个组件并支持区域内排序；显示标题及数据字段映射由运行时用户配置。
- 报表节点在 Runtime 运行期间保留；重启后按配置重建，不要求 NodeId 保持不变。生成任务不得删除用户已经保存的常驻报表节点。
- Model 在生成时取当前值，数据库按配置条件查询；不承诺跨来源原子快照。
- 测试阶段由实现配置可写目录，PDF 在 Runtime 内查看，权限、审计和签名后续接入。
- 先在当前开发电脑进行隔离 R0 验证；不运行项目的生产 PLC 通信，不修改生产数据。

### 1.2 本轮 UI 与行为决策，已由用户确认

| 项目 | 确定的设计 |
|---|---|
| 本次交付 | 只更新本实施方案，不修改 YAML、C# 或运行中应用。 |
| 左栏 | 报表配置、报表列表、五个工具按钮，以及页眉/正文/页脚三组模板选择器和组件实例列表；生成 PDF 固定在左下。 |
| 中栏 | 仅显示生成后的 PDF，不做实时布局预览、不自动生成 PDF，也不通过 PDF 点击选择或拖拽组件。 |
| 右栏 | “组件属性”“数据绑定”两个页签，编辑左栏选中的组件实例。 |
| 五个工具按钮 | 从左到右为新建、打开、保存、另存为、删除报表。第四项不是导入图片或导出配置。 |
| 组件操作 | 在所属区域中添加、选中、上移、下移、移除；同一模板允许重复添加。首版不提供自由拖拽和跨区域移动。 |
| 分页符 | 草图中的 PageBreaker 使用官方 `PageBreak` 语义，作为正文列表中的特殊项，不作为页眉/页脚模板。 |
| PDF 命名 | 保留现有 `reportId_jobId.pdf` 自动唯一命名，每次生成新文件；用户不用每次设置文件名。 |

核心使用流程：新建/打开报表 → 分区域添加组件 → 在右栏修改属性和绑定 → 保存配置 → 点击左下生成 PDF → 中栏查看结果。保存不是生成的前置要求，校验通过的未保存草稿也可以生成；生成不会自动保存草稿。

## 2. 已核对的项目现状

| 项目事实 | 当前状态及对实施的影响 |
|---|---|
| 报表模块 | [项目头](../../RedeiptEditor.optix) 声明 `ProductVersion: 1.7`、`CoreVersion: 5.0`；包含 `FTOptix.Report 4.1`、`FTOptix.Report.Net 2.5`、Store、SQLiteStore 和 NativeUI 依赖。无需为本方案预先增加 PDF 包。 |
| 模板库 | [Reports.yaml](../../Nodes/Reports/Reports.yaml) 已有 `ReportTemplates`，其自身是 `Type: Report` 的实例，不是 Report 的 ObjectType。 |
| 页眉模板 | 模板库已有 `HeaderT4`、`HeaderT3`，均为 `Supertype: ReportPanel`；HeaderT4 已有参数化字段机制，重设计须保留，详见第 7.1 节。 |
| 正文和页脚 | 已有 `ProcessDataTable : DataGridSection`、`SectionTemplate1 : PanelSection`、`StandardFooter : ReportPanel`；2026-11-02 按独立模板制作请求新增 `FlowPathSection : PanelSection`，原有模板不变。 |
| 布局与字体 | 生成时仍须按所选实例计算区域高度。现有中文 PDF 字形验收未完成；编辑器中文显示正常不能证明 PDF 中文输出正常。 |
| 原有报表 | `BatchReport` 节点保留。本轮不改其模板或恢复/新增旧测试按钮；当前业务生成路径使用独立的 ReportGenerationLogic。 |
| 当前 UI | [RecipeEditorPanels.yaml](../../Nodes/UI/Panels/RecipeEditorPanels/RecipeEditorPanels.yaml) 的 PanelTest/ReportEditor 已有静态设置表单和 PdfViewer，设计尺寸为 1280 × 900；本轮只在同一路径下调整三栏结构。 |
| 已有逻辑 | [ReportBuilderEditorLogic.cs](../NetSolution/NetLogic/ReportLogic/ReportBuilderEditorLogic.cs) 维护会话草稿；[ReportGenerationLogic.cs](../NetSolution/NetLogic/ReportLogic/ReportGenerationLogic.cs) 提供 Save、Generate、Result，当前没有删除已保存定义的接口。 |
| 分页符缺口 | BatchReport 已有 PageBreak，但 [ReportTemplateCatalog.cs](../NetSolution/NetLogic/ReportLogic/ReportTemplateCatalog.cs) 的正文模板发现只接受 PanelSection/DataGridSection；构建器尚不能把分页符作为特殊组件保存和生成。 |
| 当前数据源 | [ReportLogic.yaml](../../Nodes/NetLogic/ReportLogic/ReportLogic.yaml) 指向 `Model/ReportBuilder/ReportBuilder` 和 `DataStores/ReportBuilder`；本轮不把选择器扩展到所有 Model 或 Store。 |
| 实际过程数据库 | [DataStores.yaml](../../Nodes/DataStores/DataStores.yaml) 第 699 行的 `DB` 是 SQLiteStore，表 `DB` 包含 `Timestamp`、`LocalTimestamp`、`RPM`、`Temp`、`DO`、`PH`、`Pressure` 等列。适合验证“温度 → Temp、压力 → Pressure”的真实字段映射。 |
| 其他数据库 | 同一文件还有 `ReceiptDB`、`PhaseParametersDB` 及审计相关 Store。数据源选择器必须有允许范围，不应默认开放全部审计和用户相关数据。 |
| Model 数据 | [DashboardData.yaml](../../Nodes/Model/DashboardData/DashboardData.yaml) 已有 `ControlDashboard.BatchInfo` 标量变量，以及 `KeyParameters` 一维数组，可用于标量和指定数组下标的绑定验证；不依赖其中的现有示例值。 |
| C# 与 JSON | [C# 项目](../NetSolution/RedeiptEditor.csproj) 目标为 `net8.0`。[PhaseUILayoutModel.cs](../NetSolution/PhaseUILayoutModel.cs) 已使用 `System.Text.Json` 和强类型配置模型，可沿用这种模式，不必增加序列化依赖。 |
| 表结构发现 | [现有数据库逻辑](../NetSolution/RecipeDatabaseTreeLoader.PersistenceAndBuffer.cs) 第 258 行附近通过 `Table.Columns` 读取工程表定义。可复用这一思路，但不能照搬其中的静默异常处理，也不能把代码注释当作官方数据库能力保证。 |

## 3. 文档明确支持的能力与未验证边界

### 3.1 Documented facts：官方本地帮助明确的事实

| 能力 | 已核实内容 | 依据 |
|---|---|---|
| 原生报表 | Report 用于生成包含应用程序及数据库数据的 PDF。 | [H1] |
| 报表区域 | Report 包含 Header、Sections、Footer；Header/Footer 在每页重复。Sections 的内容是 Panel Section、Data Grid Section、Page Break。 | [H2] |
| 表格数据源 | `DataGridSection` 有 `Model`、`Query`、`Columns` 属性。 | [H3] |
| 显示名与数据内容 | `ReportDataGridColumn.Title` 与 `DataItemTemplate` 分离；文本单元格模板提供 `Text`。因此列标题不必等于来源字段名。具体运行时绑定仍需实测。 | [H4]、[H5] |
| 对象创建 | `InformationModel.MakeObject(browseName, objectTypeId)` 接收类型 NodeId 并返回新对象。 | [H6] |
| 数据库查询 | 官方 NetLogic 教程使用 `Store.Query` 获取列头和二维结果集。 | [H7] |
| 动态链接 | 动态链接可以读取变量值或对象属性，并有读取、写入等方向。报表数据绑定只需要读取方向。 | [H8] |
| PDF 方法 | `GeneratePdf` 的输入包含 `OutputPath`、`LocaleId`，输出包含 Guid 类型的 `OperationId`。 | [H2] |
| 生成结果 | `GeneratePdfCompletedEvent` 包含 `OutputPath`、`Result`、`OperationId`；`Result = 0` 表示生成成功。 | [H9] |
| 显式分页 | `PageBreak` 在 Report 的正文区段之间插入分页符，不能按普通字段模板的方式处理。 | [H11]、[H12] |

注意：Report 帮助中 `OperationId` 的说明文字存在容易混淆的地方；实现时按其 Guid 类型与完成事件关联任务，成功与否读取完成事件的 `Result`，不能把 OperationId 当作成功结果。

### 3.2 Unknowns：本轮仍须验证的边界

- 三组动态组件行的选择、按钮事件和销毁是否正确，左右滚动区域及固定按钮是否保持可操作。
- 新 UI 的字段切换和双页签提交是否复用现有校验，不丢失未提交输入或串用另一个实例的值。
- 新增 PageBreak 保存、加载、区域校验及原生分页是否正确；不能凭 BatchReport 中已有分页符推断编辑器已支持。
- 已保存定义删除时的修订冲突、生成任务占用、文件权限及节点清理失败如何呈现。
- PDF 与当前草稿的关联、迟到任务事件和历史结果提示是否准确。
- 中文字体、PDF 查看和目标目录写权限。
- 最终运行平台及其原生报表支持范围；工程声明 NativeUI 不等于已确认部署设备和平台支持。

本轮未启动 Studio/Runtime，也未生成测试 PDF。依据本地版本匹配的中英文官方帮助及项目代码，不借用 1.8 文档补足 1.7.1 的保证；本轮未进行在线或远端示例更新核验。

## 4. 目标节点与代码组织

以下区分已有基础与本轮规划。保留既有节点身份；新增 UI 子节点和行类型使用 Studio 项目机制建立，不杜撰 NodeId。

```text
Reports
  StyleSheet1                       保留
  BatchReport                       保留
  ReportTemplates                   保留为模板库
    Header
      HeaderT3 (type)                现有
      HeaderT4 (type)                现有
    Sections
      SectionTemplate1 (type)       已有，派生 PanelSection
      ProcessDataTable (type)       已有，派生 DataGridSection
      FlowPathSection (type)        按 Flow Path 图片新增，派生 PanelSection
    Footer
      StandardFooter (type)         已有，派生 ReportPanel
  GeneratedReports                  现有逻辑启动时建立，保存定义的常驻节点

Model
  ReportBuilder/ReportBuilder        已有，允许浏览的 Model 数据根

UI
  Panels/RecipeEditorPanels/PanelTest
    ReportEditor                    已有，本轮改为三栏结构
    ReportBuilderEditorLogic        已有，会话草稿与 UI 交互

NetLogic/ReportLogic
  ReportGenerationLogic             已有，模板目录、定义、生成队列
    RenderJobs                      已有，任务独占的临时生成节点
  ReportP0Logic                     保留，隔离验证用途
```

说明：

- Header/Footer 中的组件沿用报表 Panel 类型；正文模板使用 `PanelSection` 或 `DataGridSection`，不要把普通 UI Panel/Label 与报表组件混用。[H2][H3]
- `ReportTemplates` 是实例，不能将它的 NodeId 传给要求 ObjectType 的创建 API。复用当前创建内置 Report 实例的路径，不为 UI 改版再增加 ReportRenderType。[H6]
- 类型发现检查 UA 节点类别和继承关系，不依赖名称包含 `T` 或界面显示的 `(type)`。
- 新 UI 不改变原生生成路线；若新分页或实例组装回归失败，应停止对应功能交付并保留失败证据，不偷偷改用其他 PDF 引擎。
- 不通过新增子类型之外的方式替换现有模板 NodeId，不移动或重命名已有类型来“整理”工程。

复用以下已有文件，不预先建立插件框架或大量服务层：

| 已有文件，位于 `ProjectFiles\NetSolution\NetLogic\ReportLogic` | 本轮职责 |
|---|---|
| `ReportDefinition.cs` | 保留字段/表格 DTO；拟增加组件种类和分页符校验，兼容旧定义。 |
| `ReportTemplateCatalog.cs` | 复用模板和字段发现；为正文选择器提供独立的“分页符”选项，不伪造模板身份。 |
| `ReportFieldDescriptor.cs` | 复用 AllowedModes、FieldKey、类型和只读输出契约。 |
| `ReportDefinitionRepository.cs` | 保留保存/加载/文件锁；拟增加按 ReportId 和 expectedRevision 删除定义。 |
| `ReportBuilderEditorLogic.cs` | 重构为三组组件列表与双页签；统一选中实例、输入提交、未保存提示、删除确认和 PDF 状态。 |
| `ReportGenerationLogic.cs` | 保留后台队列及结果闭环；拟增加删除占用检查和 PageBreak 实例组装。 |
| `ReportP0Logic.cs` | 保留验证入口，必要时增加独立分页验证，不挂到业务自动导出流程。 |

生成后台逻辑与编辑面板分离，防止用户关闭面板时正在生成的报表节点或事件订阅被提前释放。内部优先使用普通方法和 DTO；只有确有复用需求时再抽取数据源类。

## 5. 模板与报表定义的数据契约

### 5.1 模板描述

建议为模板增加以下应用级元数据；这些名称是本方案拟定义的配置，不是 Optix 内置 API：

| 配置 | 作用 |
|---|---|
| `TemplateKey` | 模板的稳定业务标识，不使用可修改的显示名称作为唯一身份。 |
| `TemplateVersion` | 模板内容版本；用于检测字段增删和兼容性变化。 |
| `FieldKey` | Label 或可配置字段的稳定标识。 |
| `DisplayName` | 供模板列表和字段编辑器显示的名称。 |

发现与编辑规则：

1. 递归遍历组件拥有的子节点，覆盖嵌套 Panel/Rectangle 中的 ReportLabel；不跟随任意外部引用无限扩展。
2. 使用完整相对限定路径定位节点，不使用单独的 `Label1` 等 BrowseName，以免不同容器中的重名 Label 相互覆盖。
3. 所有发现的相关 Label 都应出现在配置列表；不支持编辑的字段要显示原因，不能悄悄隐藏。
4. 以 `FieldKey` 持久化覆盖值，并保留模板版本内的定位信息。缺少稳定标识时，应在模板准备阶段补齐；模板改名后不能悄悄把旧设置绑定到别的字段。
5. 表格列标题和单元格模板在“列映射编辑器”中配置，不把一整列误当成一个普通静态 Label，也不允许通过修改单元格配置写回数据库。
6. 页码、页数等系统字段单独识别。默认保留其系统含义，不能在生成前读取一次后写成固定文字。

### 5.2 报表定义字段

| 字段 | 内容与约束 |
|---|---|
| `schemaVersion` | 定义文件格式版本。未知版本明确拒绝加载，不按当前版本强行解释。 |
| `reportId`、`revision`、`name` | 稳定身份、保存修订号和显示名称。显示名称不直接用作文件路径。 |
| `localeId` | 保留当前 `en-US` 限制；本轮不新增纸张、方向或区域设置编辑功能。 |
| `components` | 组件列表，含 `instanceId`、`region`、模板身份及 `contract`。同一区域中的相对数组顺序就是输出顺序。 |
| `components[].kind` | 本轮拟新增：`Template` 或 `PageBreak`。缺失时解释为 `Template`，兼容既有定义；未知值明确拒绝。 |
| `components[].width`、`height` | 组件属性中的可选宽高，单位 mm。空值沿用原模板/生成默认布局，兼容旧定义；宽度须大于 0 且不超过 190，高度须大于 0 且不超过 277。分页符不允许设置。显式宽度按左对齐应用，取消横向拉伸；表格可见列总宽不得超过组件宽度。尺寸不缩放模板内部文字和图形。 |
| `fields` | 字段来源模式、静态文本、来源引用、格式和单位。未覆盖与覆盖为空字符串必须区分。 |
| `fields[].sourceKey`、`arrayIndex` | 复用已有 Model 来源身份及数组下标，不新增任意路径输入。 |
| `table` | 复用现有 ReportTableDefinition：表名、时间列、FromUtc/ToUtc、Descending、MaxRows、Columns；Store 由后台配置限定。 |

来源模式建议为：

- `Inherit`：保留模板既有含义；其中指向旧报表的相对关系仍须在生成时校验和重定位。
- `StaticText`：本实例使用的固定文本。
- `ModelValue`：指定 Model 对象内的变量或属性值。
- `DatabaseScalar`：通过明确的筛选及取值规则得到一个值，供 Label 使用。
- `PageNumber`、`PageCount`、`PrintDateTime`：复用当前 DTO 中的系统模式；不另造尚未实现的 SystemValue 枚举。

来源引用要由选择器从实际节点生成。跨重启身份保存需包含命名空间 URI 与标识，不能只保存易变化的 NamespaceIndex；可附带限定 BrowsePath 供诊断。解析失败时要求修复，不能自动改绑同名节点。

### 5.3 定义示例

以下仅示意本轮拟增加的分页符记录，不是当前 Runtime 已支持的导入文件。普通模板组件继续由当前目录生成真实 templateKey、contract 和 fields，不手工填写占位 NodeId 或复制旧示例键。

```json
{
  "schemaVersion": 1,
  "reportId": "c21177ea-fd98-477c-91f7-c3f3aa735420",
  "revision": 1,
  "name": "生产过程报表",
  "localeId": "en-US",
  "components": [
    {
      "instanceId": "870d2c7d-f26f-4311-a56c-95c870bafc12",
      "region": "Sections",
      "kind": "PageBreak",
      "fields": []
    }
  ]
}
```

示例省略分页符前后的普通正文组件，不能单独生成完整 PDF。分页符不要求 templateKey、contract 或 table；普通模板组件仍必须校验这些契约。草稿可以暂时存在首项、末项或连续分页符，但生成前应拒绝这三种情况，避免意外空白页；完整 PDF 至少需要一个真正的 PanelSection 或 DataGridSection，分页符不算正文内容。[H2][H11][H12]

拟采用 schemaVersion 1 的向后兼容字段扩展：新程序能读取缺少 kind 的旧定义。含分页符的新定义不能交给旧 Runtime 编辑/保存；未知种类不得静默当成模板。实施前备份定义并增加兼容性测试，不在本次文档修订中迁移实际配置。

建议配置文件使用 `<reportId>.json`，编辑时检查 `expectedRevision`。写入同目录临时文件，校验后在目标文件系统支持的方式下替换正式文件，保留明确的失败状态。不能把解析失败转成空报表，也不能静默使用旧备份冒充本次配置。

文档与默认种子配置可以放在 `ProjectFiles\ReportDevelopment`；用户保存的配置应使用部署目标上经验证的可写目录，由 ResourceUri 配置并解析。项目资源目录与 Runtime 数据目录分开，不默认假设工程目录或应用安装目录可写。

## 6. 数据来源与列映射实现方案

### 6.1 Model 绑定

1. 配置允许浏览的 Model 根节点，选择器只展示其范围内可读取的对象和变量。
2. 用户先选组件的数据对象，再为各个字段选择相对变量；单个字段可以显式覆盖来源对象。
3. 首版覆盖标量，以及显式指定下标的一维数组元素。越界、未支持的数组维度或结构类型应给出明确提示，不强制转换为字符串绕过类型问题。
4. 右栏可以显示字段的只读来源值和校验结果，但这不是中栏的实时布局预览，也不自动生成 PDF。
5. 普通 Model Label 在任务实际执行时读取并格式化一次，写入生成实例；右栏只读值展示复用相同解析与格式化规则，不向 Model 写值。[H8]
6. 记录读取起止时间。多个来源的顺序读取不是原子快照，不能据此声称所有 PLC/Model 值来自同一时刻。

### 6.2 宽表数据库

本轮使用后台已配置的 `ReportBuilder` Store 和同名表，不将过程库 DB 自动加入选择器。当前生成逻辑先受控查询，再构建任务私有的 Model 行对象交给 DataGridSection；保持这一实现，不改成报表渲染期间直接查询源库。[H3]

| 报表列标题 | 数据库字段 | 运行时映射 |
|---|---|---|
| 时间 | `Timestamp` 或经明确选择的 `LocalTimestamp` | 标题独立配置；时间格式和时区显式设置。 |
| 温度 | `Temp` | `Title` 使用“温度”；单元格绑定实际结果字段 `Temp`。 |
| 压力 | `Pressure` | `Title` 使用“压力”；单元格绑定实际结果字段 `Pressure`。 |

具体要求：

- Store、表和列来自允许列表与真实元数据；每次生成前再校验，不把显示列名拼进 SQL。
- 查询只选择需要的字段，本轮提供已有的 UTC 时间窗与排序；批次筛选需有实际字段后另行设计，不在 UI 中展示无效功能。筛选值进行类型验证和所选 Store 方言要求的安全编码，不虚构参数绑定 API。
- 界面不开放任意 SQL 输入。日期筛选先确定 UTC/本地时间含义，时间窗建议明确为左闭右开。
- 数据绑定面板的“开始 UTC（可空）”“结束 UTC（可空）”使用空值占位提示，分别显示 `2026-11-17T00:00:00Z`、`2026-11-17T08:00:00Z`，说明所需的 ISO UTC 输入格式。示例不写入实际输入值，留空仍不限制对应时间边界。
- 列的 `Title`、实际字段、格式、单位、宽度、顺序、可见性分别保存。[H4][H5]
- 点击 `Add Column` 时，当前选择的 `Database Field` 只用于新列，不能改写已选映射列的来源。回归验证：依次添加 `PhaseName`、`EC1Selected`、`EC1Operator`，确认三列各自绑定同名字段；重新选择其中一列、更改字段并直接保存（不点 `Add Column`），确认只修改该列。
- 单元格绑定依据实际查询结果字段构建，不根据中文标题推导字段名称。旧官方示例中的 `{Item}/字段名` 只能作为模式参考，须在当前版本验证。[E1]
- `DatabaseScalar` 保留当前“筛选范围内最新一条”的规则，必须选择时间列；最新时间相同的多条记录明确报错。本轮不增加尚未实现的聚合方式选择器。
- 无行、NULL、无效数字、来源不可读是不同情况；按明确配置显示空态或报错，不默认替换为 `0`。
- 数据库值在任务准备阶段查询并发布到任务私有行对象；与 Model 值的顺序读取仍不构成跨来源原子快照。

### 6.3 按 TagName 存储的长表

如果实际接入库将 Tag 存成行，例如“时间、TagName、Value”，则 TagName 的值不是数据库列名，不能直接使用宽表映射。

处理步骤：

1. 由数据源描述明确实际的时间列、Tag 标识列、值列、批次/采样标识列；这些名称从真实表中选择，示例名不视为已有字段。
2. 每个报表列配置 `sourceTag`，同时配置显示标题；按实际 Tag 标识过滤查询。
3. 确认行对齐规则：按采样标识、批次内序号或明确的时间对齐规则组合为一行。
4. 确认同一键同一 Tag 多条值的规则，以及缺值和坏质量数据如何表示。不得擅自使用 `MAX(Value)`、就近补值或任取第一条。
5. 使用一次受控查询取得结果，在 C# 中转换成固定列的结果集；原始数据库保持只读。
6. 优先验证将转换结果发布为本次任务独占的 Model 行对象，再交给 DataGridSection。仅在后续长表项目的独立原型证明目标引擎不支持该路径后，才评估报表中间 Store；不得修改业务源库或悄悄改用第三方 PDF 引擎。

本轮 UI 重设计只覆盖现有宽表路径，不实现上述长表适配，也不展示 sourceTag 长表映射控件。实际接入长表后单独确定结构和实施范围，不能把宽表界面描述成所有数据库结构均已支持。

### 6.4 一致性和结果规模

- 冻结报表配置与组件实例，不能让用户后续编辑影响已提交任务。
- 普通 Model Label 单次取值；数据库表格使用本次任务的查询结果。二者不是天然同一事务快照。
- 如业务要求严格复现，必须在开发前确定已封存批次、数据库快照或经过验证的任务私有数据集方案，不能仅靠关闭自动刷新声称快照成立。
- 中栏查看本次实际导出的 PDF，不提供另外的预览行数。表格必须选择时间字段，按所选升/降序查询，超过 MaxRows 时只导出排序后的前 MaxRows 行，并在编辑器与日志中明确提示“部分数据”；无行仍显式报错。
- 查询保留 `MaxRows + 1` 探测：仅多读一行判断是否超限，不将探测行写入 PDF，不把探测数量当成完整计数。恰好 MaxRows 行或更少时不标记部分数据。界面状态显示表名、匹配行数下界及输出行数，编辑器的 PDF 信息区保留“部分数据”标记；导出的 PDF 本身不插入部分数据提示文本，也不为提示额外预留页眉空间。
- 默认 MaxRows=10（2026-11-23 调整），允许范围 1～10000、待处理队列上限 10，以及 120 秒后 ResultUnknown 的处理保持不变；这些是当前实现值，不是设备性能保证。目标设备实测后才能调整，不把源表 RecordLimit 当成导出性能指标。

## 7. Runtime 界面与生成流程

### 7.1 已有字段机制，重设计必须保留

#### HeaderT4 参数化字段（2026-11-02）

HeaderT4 保持现有 Type ID 和布局，直接使用 Label1～Label4 String 参数，不要求新增 Fields 文件夹。每个参数带 FieldKey、EditorName、AllowedModes、StaticText、OutputText、SourceMode、SourceTag、Required、ExpectedDataType、Format 和 Unit。

- 四个编辑名称为系统名称、部门名称、报表标题、设备编号。前三项只允许 StaticText，设备编号允许 StaticText 或 ModelValue。
- FieldKey 与对应图形 Label 的现有稳定标识一致，保存文件继续按相同字段身份恢复配置。
- AllowedModes 保持 String，使用逗号分隔；非法模式和重复条目明确报错。
- Label.Text 在实例内读取对应参数的 OutputText；编辑器只编辑文字和来源，输出预览使用只读 Label。
- 模板中的 OutputText 可以保持 AccessLevel: Read。生成逻辑不向此只读定义直接写值，而是在新创建的报表组件内用同名、实例独占的可写 OutputText 结果缓冲替换继承节点，再将 Label 以读取方向连接到该缓冲。原模板、业务 Tag 和其访问权限不变，主参数值不作为另一个可写输出镜像。
- 未选择的 SourceTag 可以返回 null 或空 NodeId；固定文字模式允许这种状态。解析时不直接对可能为 null 的引用访问 IsEmpty。选择 ModelValue 后仍必须提供有效变量，并检查基础标量类型及数组下标。
- 设备编号默认 ExpectedDataType 为 BaseDataType，允许当前 Model 中的基础标量；可在 Studio 收紧为 String、Numeric、DateTime 或 Boolean。程序不自动把压力或温度当作设备编号绑定。
- HeaderT3 的新增参数仍有未填写的 FieldKey 等元数据，模板列表明确标为配置未完成，不将它当作已完成的参数化模板。
- 可以保存仅含页眉的配置草稿；生成完整 PDF 前需添加正文区段，避免空正文触发原生引擎的 Auto height 错误。

历史验证记录：C# 构建通过；31 项字段模式、类型和持久化检查通过；实际 1.7.1 Runtime 已验证空/已绑定 SourceTag、四个业务名称、模式限制、只读输出预览、保存及两个实例互不影响。PDF 完成事件成功，英文设备值及绑定数值已进入输出；中文 PDF 字形验收仍未通过（输出使用 Lato 字体），不据此宣称中文 PDF 支持已完成。本轮没有重新运行这些验证。

#### FlowPathSection 图片模板（2026-11-02，独立制作）

- 位置：`Reports/ReportTemplates/Sections/FlowPathSection`，定义在 [Reports.yaml](../../Nodes/Reports/Reports.yaml)，不替换 SectionTemplate1 或修改原有报表。
- 固定尺寸为 46 × 59 mm；标题单元格 46 × 6.5 mm，正文为双列七行，每格 23 × 7.5 mm。15 个单元格均以一个 `ReportRectangle` 嵌套一个 `ReportLabel`（Label1）组成，右下空白格也保留 Label。
- 标题为 Flow Path；按图片逐行排列 XV101/XV351、XV401/XV701、XV402/XV531、XV201/XV601、XV602/XV511、XV521/XV901、XV301/空白。黑色边框、浅灰标题背景、文字居中；XV401 黑色加粗，其余阀号灰色。样式是图片的静态默认值，未添加阀状态或 PLC 绑定。
- 每个 Label 均有唯一、稳定的 FieldKey，可由既有模板目录发现及字段编辑机制读取；未增加 C# API 或根级参数化字段。
- 依据本地 1.7.1 帮助中的 [PanelSection](../../zh/Reference/FTOptix-Report/ObjectTypes/PanelSection.html)、[ReportRectangle](../../zh/Reference/FTOptix-Report/ObjectTypes/ReportRectangle.html)、[ReportLabel](../../zh/Reference/FTOptix-Report/ObjectTypes/ReportLabel.html) 配置。运行 `python ProjectFiles\ReportDevelopment\Tests\VerifyFlowPathTemplate.py` 检查单元格结构、坐标、文字、样式及 FieldKey；此静态检查不等同于 Studio/PDF 渲染验收。

### 7.2 三栏 UI 规划

#### 7.2.1 布局与节点结构

正式编辑器位置仍为 `UI/Panels/RecipeEditorPanels/PanelTest/ReportEditor`。固定容器、输入框、选择器、按钮、双页签和 PdfViewer 在 [RecipeEditorPanels.yaml](../../Nodes/UI/Panels/RecipeEditorPanels/RecipeEditorPanels.yaml) 的 PanelTest 类型内定义，Studio 可查看。重复组件行使用设计时定义的 UI 行类型，Runtime 只创建/销毁列表行和加载数据，不临时拼装整个编辑器。

```text
┌──────────────────┬──────────────────────────────┬────────────────────┐
│ 报表配置         │ 报表预览                     │ 组件属性｜数据绑定  │
│ 名称 [输入框]    │ 当前 PDF 名称 / 生成时间     │                    │
│ 报表列表 [选择]  │                              │ 选中组件信息       │
│ 新建 打开 保存   │                              │                    │
│ 另存为 删除      │         GeneratedPdf         │ 字段属性           │
├──────────────────┤                              │ 或数据绑定         │
│ 页眉 [模板] ＋   │                              │                    │
│  实例1  ↓ ↑ 移除 │      只显示已生成的 PDF      │                    │
│  实例2  ↓ ↑ 移除 │                              │                    │
│ 正文 [模板] ＋   │                              │                    │
│  实例1  ↓ ↑ 移除 │                              │                    │
│  分页符 ↓ ↑ 移除 │                              │                    │
│ 页脚 [模板] ＋   │                              │                    │
│  实例1  ↓ ↑ 移除 │                              │                    │
├──────────────────┼──────────────────────────────┤                    │
│    生成 PDF      │ 任务状态 / 草稿已修改提示    │                    │
└──────────────────┴──────────────────────────────┴────────────────────┘
```

节点名称是后续设计建议，不是已存在路径；不以草图中的 Template1/Template2 作为硬编码模板名称：

```text
PanelTest
  ReportEditor
    Workspace
      Configuration
        ReportNameRow / SavedReportsRow / ReportActions
        ComponentsScroll
          HeaderGroup
            TemplateSelector / Add / InstanceRows
          SectionsGroup
            TemplateSelector / Add / InstanceRows
          FooterGroup
            TemplateSelector / Add / InstanceRows
        GenerationActions
          Generate
      Preview
        Title / PdfInfo / EmptyState
        GeneratedPdf
        Status
      Inspector
        PropertyTab / BindingTab
        PropertiesScroll
        BindingsScroll
    ReportComponentRow (设计时行类型，具体存放位置由实施确定)
  ReportBuilderEditorLogic
```

布局约束：

- 按用户确认的尺寸：左栏固定 250，右栏固定 280，中栏 HorizontalAlignment=Stretch，使用剩余宽度；栏间距 8，外边距 12。1280 × 900 为设计检查基线，中栏基线宽度为 710；放大窗口时不保持固定宽度。
- 三个区域各在最底层放置一个四边拉伸的 Rectangle 背景，白色填充、1px 边框，不拦截点击；内容内边距为 5，保留既有控件路径与交互。右栏输入、页签及滚动内容同步缩窄，不允许外栏已缩小但内部控件仍越界。
- 外层使用横向布局；固定左栏报表配置区和左下生成按钮，只让组件列表滚动。右栏固定页签，只让属性内容纵向滚动；中栏由 PdfViewer 自己完成 PDF 翻页和查看。
- 图标按钮有中文提示；建议组件行高及按钮点击区域至少 32，名称过长时可查看完整名称，不挤压排序和移除按钮。
- 同区域首项禁用上移，末项禁用下移。三个区域标题有明确归属；窄视口以容器内滚动保持可操作，不用负边距或移出视口“解决”布局。
- 继续保留父导航的 BottomMargin=0；新位置的 Generate 不得位于 ComponentsScroll 或右栏属性滚动内容内部。
- 打开 Studio 的 PanelTest 查看设计；Runtime 使用既有 Report 页签。外部修改后须重新加载和重新部署，不用旧 Emulator 包判断新布局。

#### 7.2.2 左栏：报表配置与三组组件

| 控件/操作 | 行为 |
|---|---|
| 名称 | 编辑当前定义的 name，显示未保存标记；不是模板名，也不直接决定 PDF 文件名。 |
| 报表列表 | 选择已保存定义，但不立即覆盖当前草稿；点击“打开”才加载。列表以 ReportId 为值，重名项附短 ID 便于区分。 |
| 新建 | 处理未保存修改后创建新 ReportId 的空草稿，清除选中组件和中栏 PDF 关联。 |
| 打开 | 处理未保存修改后加载选中定义；只恢复配置，不自动生成或猜测最后一个 PDF。 |
| 保存 | 提交并校验输入，以当前 ReportId/revision 保存；不生成 PDF。成功后清除未保存标记。 |
| 另存为 | 使用现有副本保存语义：新 ReportId、revision=0、重新生成组件 InstanceId；不覆盖源定义。名称可复用，列表用短 ID 区分。 |
| 删除报表 | 按第 7.3 节确认并删除当前已保存定义；不是丢弃草稿或删除选中组件。未保存草稿上禁用此按钮。 |
| 区域模板选择器 | Header、Sections、Footer 各自筛选真实模板；不再用一个全局 Region 选择框切换整个表单。未配置模板显示具体原因并禁用添加。 |
| 区域“＋” | 将选定模板实例追加到该区域末尾，生成独立 InstanceId，选中新实例并加载右栏。 |
| 组件行 | 显示模板名和区域内序号；单击行选中实例。整页只有一个选中实例，三个列表与右栏共享同一个 InstanceId。 |
| 行内 ↓ / ↑ | 只改变该实例在本区域中的顺序，保留模板身份、字段键、来源绑定和选中状态。 |
| 行内移除 | 只从当前草稿移除该实例，不删除模板或已保存定义；有实例级确认，取消不丢输入。移除后优先选同区域邻项，无邻项则清空右栏。 |
| 生成 PDF | 提交并校验草稿，冻结任务配置后进入现有队列；无真实正文、非法分页或输入错误时定位右栏字段/左栏组件。 |

页眉和页脚允许多个实例，按列表顺序纵向组合，并在每页重复；没有组件时保留隐藏空区域的现有处理。仅首页内容放在正文，不改变 Header/Footer 官方语义。[H2]

正文下拉选择器除真实模板外，增加明确标记为“内置”的分页符。可重复添加分页符并使用相同排序/移除按钮；不展示虚假的模板版本、字段列表或数据绑定。模板实例和分页符都保存 InstanceId，但只有模板实例解析 templateKey/contract。

#### 7.2.3 中栏：仅生成结果的 PDF 查看

| 状态 | 显示与约束 |
|---|---|
| 新建或打开定义后 | 显示“尚未生成 PDF，请点击左下生成 PDF”，不放上一次报表的文件冒充当前预览。 |
| 校验失败 | 显示具体字段/组件错误，不调用 GeneratePdf。 |
| 排队/准备/生成中 | 显示 JobId 和阶段；隐藏旧 PDF 或明确标为历史结果，不能显示“本次成功”。 |
| 生成成功 | 完成事件 Result=0 且新文件通过读取校验后，显示完整 PDF，并标明报表名称、文件名和生成时间。 |
| 成功后继续编辑 | PDF 保持只读，明确显示“当前草稿已修改，PDF 尚未更新”；只有再次点击生成才更新结果。 |
| 生成失败/ResultUnknown | 展示实际错误或未知状态，不能把旧 PDF 当作这次结果；未知状态不等于任务已取消。 |
| 切换报表后的迟到完成事件 | 不切换新报表的 PdfViewer。后台任务继续完成，原任务结果仍保留在服务中。 |

此处的“预览”是已生成文件查看，不是实时编辑画布。点击 PDF、切换右栏页签、修改名称/字段、保存配置或采样值变化都不触发生成。生成完成后源数据继续变化也不改写历史 PDF。

#### 7.2.4 右栏：组件属性 / 数据绑定

右栏标题始终显示选中组件的模板名、区域和短 InstanceId。两页签编辑同一组件与同一字段/列，不复制一份独立编辑状态；未选择组件时显示操作提示并禁用编辑。

| 组件 | 组件属性页签 | 数据绑定页签 |
|---|---|---|
| 普通页眉/正文/页脚 | 字段列表使用 EditorName 或现有可读名称；编辑允许的固定文本、字段字号、格式和单位，显示必填与类型限制。 | 为选中字段选择允许的来源模式、Model 来源/数组下标或数据库单值字段；不允许输入任意 NodeId/SQL。 |
| HeaderT4 | 继续显示系统名称、部门名称、报表标题、设备编号；前三项固定文本，设备编号按 AllowedModes 编辑。 | 仅允许设备编号选择固定文本或 Model；不绕过 FieldKey、类型和只读 OutputText 的既有校验。 |
| 表格组件 | 列列表、标题、顺序、宽度、格式、单位、可见性。列选择以 ColumnId 为身份。 | 选择真实表、时间列、UTC 起止时间、排序及 MaxRows；为同一 ColumnId 选择 sourceField。时间窗保持 `[from,to)`。 |
| 分页符 | 只读说明“下一个正文区段从新页开始”；排序/移除仍在左栏完成。 | 显示“不适用”，不提供字段、来源模式或数据库控件。 |

普通字段的格式、单位和模式编辑受模板契约约束；未知或不支持的字段必须说明原因，不能隐藏后当成已配置。表格列的中文标题与 sourceField 分离，改标题不改绑定；本轮不增加任意 CSS/坐标、模板 Type 编辑、数据库写入或新聚合功能。

### 7.3 交互、提交与删除规则

#### 7.3.1 草稿与选择状态

- 草稿仍在当前编辑器会话中，后台保存定义与生成任务不作为 UI 的可变草稿。
- 以 InstanceId 管理组件选择，以 FieldKey/ColumnId 管理字段和列选择；重名模板行不可用显示文字作为事件路由键。
- 有效输入在交互提交点更新当前草稿并设置 dirty。切换实例、字段、页签，以及保存/另存为/生成前，统一复用 CommitEditors 及字段/表格/列校验。
- 输入无效时保留控件内容、显示具体错误并阻止会丢失该输入的切换；提供明确的“放弃该输入”操作，不静默恢复旧值。右栏无需保留原长表单的一排 ApplyField/ApplyTable/ApplyColumn 工具按钮，但内部提交逻辑不能删除。
- 新建、打开遇到未保存修改时，使用“保存并继续 / 放弃修改 / 取消”确认；保存失败不执行后续切换。确认窗口在编辑器内显示，不复用配方重命名对话框的业务逻辑。按用户确认的行为，导航离开时保留当前 UI Session 的草稿、选择及未提交原始输入，返回时恢复；不是离开前拦截导航，也不跨会话持久化。
- 为当前编辑上下文及内容版本保留 UI 侧标记，并随生成请求记录。收到任务结果时同时检查 JobId、报表身份和编辑上下文；同一报表生成后又编辑，也不能把旧快照误标为当前草稿结果。
- 同一编辑器有非终态任务时禁用再次生成，后台队列仍为其他会话服务。已冻结任务不受后续草稿编辑影响；ResultUnknown 时不提供未经验证的“取消成功”按钮。

#### 7.3.2 删除已保存报表

1. 顶部删除操作针对当前打开的已保存 ReportId，不针对下拉框里尚未打开的候选项；确认框显示名称和短 ID。
2. 当前草稿有修改时，确认需明确“放弃当前修改并删除已保存报表”；取消不改变草稿。未保存的新草稿通过“新建/放弃修改”处理，不冒充文件删除。
3. 后台先检查 expectedRevision 和该 ReportId 的待处理/生成中/ResultUnknown 任务；有非终态任务时拒绝删除并提示等待，不自动取消任务。
4. Repository 使用现有同目录 `.lock` 文件与锁规则，核对最新修订后删除对应定义；已被其他会话删除、修订变化、权限或文件占用均明确通知，不能返回假成功。
5. 定义文件删除成功后移除服务缓存及 GeneratedReports 中属于该定义的常驻节点，刷新报表列表；不得删除 ReportTemplates、BatchReport、RenderJobs 或其他定义。
6. 若文件已删而后续节点清理失败，报告“定义已删除、节点清理失败”的真实状态，并记录 ReportId 和异常；不得把失败伪装成全部成功或偷偷恢复旧定义。文件删除失败则保留可用定义并报告失败。
7. 成功后编辑器进入新的空草稿，清空组件选择和 PDF 关联。已生成的历史 PDF 不随定义删除；历史文件清理和保留周期不在本轮范围。
8. 其他会话持有的旧草稿后续保存应触发“定义已删除/需重新打开”的冲突，不用旧 revision 自动复活同一 ReportId；允许用户明确另存为新的定义。

### 7.4 后台生成

```text
编辑草稿
  -> 校验并冻结配置
  -> 排队
  -> 解析来源、校验字段及输出路径
  -> 创建本次任务的 Report 和组件
  -> 应用实例覆盖值、绑定、列映射及样式
  -> 校验区域高度、列宽和分页
  -> 注册完成事件并调用 GeneratePdf
  -> 记录返回的 OperationId
  -> 按 OperationId 处理完成事件
  -> Result=0 且输出文件有效后发布结果
  -> 释放事件、临时报表与任务数据
```

实现约束：

1. 首版导出串行排队，编辑草稿按会话隔离。保存通过 revision 冲突检查，避免后保存者覆盖他人修改。
2. 保留独立 JobId，输出文件使用 `ReportBuilder\Output\<reportId>_<jobId>.pdf`，相对于 Runtime 应用程序目录。更改显示名称不会覆盖旧文件；不新增用户任意输出路径或每次另存文件名对话框。
3. 在调用生成前建立监听及任务上下文，处理调用返回 OperationId 与完成事件到达的先后顺序，避免快速完成事件被漏掉。
4. 模板内局部引用和报表系统字段须指向本次实例；不能直接复制指向 BatchReport 或 ReportTemplates 的链接。
5. 多个 Header/Footer 组件累计有效高度和间距，计算区域高度；正文使用允许的区段类型。超过页面可用高度或列总宽度时明确报错，不依赖 PDF 引擎裁切。
6. 生成进行中不得修改或删除其节点。节点操作采用 Optix 允许的事件/任务上下文，不在任意后台线程跨线程修改节点。
7. 通过完成事件判定结果，不以方法返回、固定延时结束或旧文件存在作为成功依据。[H9]
8. 超时表示结果未知，不表示原生任务已取消。未验证取消 API 时，不立即销毁仍可能被使用的节点；共享骨架也不能立即被下一任务复用。等待完成、隔离任务或通过受控重启恢复。
9. 成功事件之后校验本次新文件可读取且含有效 PDF 标识，再按当前编辑上下文更新中栏 PdfViewer。失败时不要把上一份 PDF 显示为本次成功结果。
10. 会话关闭不销毁后台任务；完成后按授权范围提供结果。资源释放与失败信息必须可追踪，不能使用空 catch。

完成事件结果码处理表：[H9]

| Result | 处理 |
|---|---|
| 0 | 原生引擎报告成功；继续检查本次输出文件并发布。 |
| 1 | 区域设置不支持，提示检查 LocaleId。 |
| 2 | 模板处理失败，提示检查组件类型、链接与布局。 |
| 3 | 无法覆盖输出文件，提示文件占用、权限或文件名冲突。 |
| 4 | 无法生成 PDF，保留 JobId 与上下文供排查。 |
| 5 | 输出 ResourceUri 为空或无效。 |
| 其他值 | 记录原始结果并报告未知失败，不当成成功。 |

## 8. 分阶段执行步骤

本轮实施顺序为 R0 → R1 → R2 → R3 → R4 → R5。以下都是后续开发任务，不是本次文档修订已经执行的动作。

### R0：固定现有基线与验证新增能力

**目标：复核既有基础，为新增分页和组件行机制取得最小实际证据。**

1. 记录现有 PanelTest、模板、定义和生成逻辑；在隔离环境备份测试定义，保留既有 ReportId、FieldKey、contract 与导航入口。
2. 用 HeaderT4、正文模板和 StandardFooter 复核原有生成闭环；中文字体问题单独记录。
3. 验证 PageBreak 加入原生 Sections 后的实际分页，以及重复 UI 行的创建、选择和事件释放。
4. 确认实际视口、展示引擎、可写目录和隔离测试方式，不运行生产 PLC 通信。

**退出条件：** 已有功能基线可复现；新分页与动态行机制有最小实际证据。不能只凭构建或文档继续承诺交付。

### R1：静态三栏 UI

1. 在现有 ReportEditor 内建立左配置、中 PDF、右 Inspector，保留固定父页面身份。
2. 建立三组模板选择器、列表容器、组件行类型、双页签和提示状态；将 Generate 移到左下非滚动区。
3. 复用项目 Dialog 外观建立未保存/删除确认；不挂接配方专用重命名逻辑。
4. 同步修改 VerifyPanelTestUi 的旧控件数量、路径和布局断言，分别覆盖新固定控件及动态行类型。

**退出条件：** Studio 可查看三栏；1280 × 900 下无栏间覆盖，滚动后生成按钮和右栏页签仍可点击。

### R2：三组实例列表与双页签编辑

1. 按模板 Region 填充三个选择器；按 InstanceId 路由选中、添加、排序和移除。
2. 复用现有字段/表格/列编辑方法，拆分属性与绑定页签，保留 HeaderT4 的模式和只读输出约束。
3. 统一输入提交和 dirty 状态；处理未保存确认、非法输入阻止切换、移除邻项选择与无选中空态。
4. 更新 UI 控件注册/方法挂接，销毁列表行时释放其事件；不能把重名行按钮放入单一全局名称字典后互相覆盖。

**退出条件：** 三个区域各自排序；同一模板两个实例互不影响；切页签、字段或组件不丢值，不写回模板/Model/数据库。

### R3：报表删除与分页符持久化

1. Repository 与服务增加修订检查的删除流程、任务占用拒绝及清理错误反馈；旧会话不自动复活已删除定义。
2. DTO 增加 kind，旧定义缺失字段按 Template 读取；分页符不走普通模板发现或字段契约。
3. 生成逻辑单独创建 PageBreak；校验区域、首尾/连续分页符及至少一个真实正文组件。
4. 以旧定义、新分页定义、保存失败、删除冲突和清理失败分别测试；原有效配置不得被错误输入覆盖。

**退出条件：** 删除语义和历史 PDF 保留明确；重启后分页顺序一致，未知 kind 明确失败，PDF 实际从指定区段换页。

### R4：中栏 PDF 与任务上下文

1. 复用现有 Generate/Result/完成事件，只在 Generate 点击后提交任务。
2. 记录生成时的编辑上下文及内容版本，区分当前 PDF、已修改草稿和其他报表的迟到结果。
3. 为排队、准备、生成、成功、失败和 ResultUnknown 显示准确状态；中栏不做实时自动生成。
4. 保留唯一文件名、可读 PDF 检查和后台独立生命周期；只读查看不承担报表编辑操作。

**退出条件：** 保存/修改不生成新文件；只有当前上下文的成功结果显示为当前 PDF；失败、未知或迟到事件不冒充新结果。

### R5：回归与交付

1. 执行第 9 节适用验收项，尤其是三栏 UI、删除、分页、旧定义兼容和 PDF 关联。
2. 运行更新后的 UI 静态检查、现有 DTO 检查及 C# 构建，再在目标 Runtime 逐项核对页面和输出。
3. 检查多会话、重复打开/关闭、列表行事件释放及生成任务清理；不把历史字段验证记录当作新 UI 验收。
4. 补充三栏操作说明，明确当前字体、数据源、输出规模和文件保留限制。

**退出条件：** 新设计的成功及失败场景都得到验证。长表、实时画布、拖拽、审计签名及目标平台外的能力不因本轮通过而自动成立。

## 9. 验收矩阵

| 编号 | 操作/输入 | 必须验证的结果 |
|---|---|---|
| A01 | 新增一个合规 Header 模板 | 无需修改硬编码名称列表，Runtime 目录可发现。 |
| A02 | 同一模板添加两次，分别修改文本和来源 | 两个实例结果不同，模板 Type 和其他报表不变。 |
| A03 | Label 位于三层容器内，且不同容器存在同名 Label | 均可发现，按完整身份分别编辑，不串值。 |
| A04 | 修改表格标题“温度”为“培养温度” | 仍读取 `Temp`，数据库字段和源库结构不变。 |
| A05 | Model 标量、一维数组有效及越界下标 | 有效值与来源一致；越界明确报错且不写回 Model。 |
| A06 | ReportBuilder 表的 `Temp`、`Pressure` 使用可核对数据 | 表头、列顺序、每行数据及格式均正确，不只核对 PDF 存在。 |
| A07 | NULL、零、无行、不可读变量分别输入 | 四种情况可区分，缺失不伪装成零或正常成功。 |
| A08 | 标题含引号，筛选值含特殊字符 | 显示文字不作为 SQL 标识符使用，筛选安全处理或明确拒绝。 |
| A09 | 日期范围跨时区/本地日边界 | `[from,to)` 范围和 UTC/本地时间规则符合配置，无重复或遗漏边界行。 |
| A10 | 多 Header/Footer、多 Sections 及跨页表格 | 顺序正确，每页重复区域正确，无重叠、截断和错页码。 |
| A11 | Header/Footer 超出可用高度或表格过宽 | 生成前给出具体布局错误，不输出被静默裁切的报表。 |
| A12 | 保存后重启 Runtime | 所有可持久化配置恢复；不依赖旧动态节点。 |
| A13 | 两个会话同时打开同一 revision 后保存 | 第二次冲突被识别，不无提示覆盖；草稿互不影响。 |
| A14 | 模板/字段删除或模板版本变化 | 标记需要修复或迁移，不按同名字段自动改绑。 |
| A15 | 数据库断开、表或列不存在 | 显示来源、字段与任务上下文，不输出假成功。 |
| A16 | 无效输出目录、文件占用、无效 LocaleId | 根据调用错误或完成事件显示失败；旧 PDF 不被当作本次结果。 |
| A17 | 连续提交两个任务及重复点击 | JobId、OperationId、实例和文件各自独立，符合串行队列策略。 |
| A18 | 生成中关闭编辑面板、任务超时或迟到事件 | 后台生命周期正确；超时不误报成功、不提前销毁仍在使用的节点。 |
| A19 | 原有模板、PanelTest 类型及 Report 导航 | 既有身份不变，BatchReport 和模板 Type 不被重设计删除或改写。 |
| A20 | 后续明确接入长表时，非本轮验收 | 单独核对多个 Tag、重复值和缺值规则，不把宽表 UI 算作已支持长表。 |
| A21 | 后续将严格复现/快照列为业务要求时 | 单独实测任务私有数据集或封存批次机制；不能以固定配置代替数据一致性证明。 |
| A22 | 超过约定行数/列数/超时限值 | 超出 MaxRows 时按时间排序取前 N 行，编辑器与日志明确提示部分数据，导出 PDF 不插入提示；列宽和超时限制保留。 |
| A23 | 1280 × 900 下滚动左/右列表并查看多页 PDF | 三栏不重叠；Generate 和右栏页签固定可点击，PDF 查看操作不改变组件选择。 |
| A24 | 五个报表工具按钮及列表候选选择 | 新建/打开/保存/另存为/删除语义各自正确；选择候选不立即覆盖草稿，保存不生成 PDF。 |
| A25 | 三组各添加多个实例并分别排序 | 不跨区域，边界按钮禁用；选中和 FieldKey/ColumnId 绑定不随显示序号改变。 |
| A26 | 输入非法字号、日期或字段来源后切实例/页签 | 输入保留且错误明确；修复或明确放弃前不丢内容，不偷偷提交旧值。 |
| A27 | 添加并移动正文分页符，保存后重启 | 排序恢复；正文内容按指定位置换页；页眉/页脚拒绝分页符，分页符没有数据编辑控件。 |
| A28 | 只有分页符、首尾分页符或连续分页符 | 可保存待修复草稿但不能生成；错误定位具体项，不输出意外空白页。 |
| A29 | 删除定义后重启、取消删除或删除无权限 | 成功删除不恢复；取消不改草稿；失败显示真实状态，不删除模板或历史 PDF。 |
| A30 | 两会话删除/保存同一修订，或删除有任务的报表 | 修订/已删除冲突明确；非终态任务阻止删除；旧草稿不能原 ID 自动复活。 |
| A31 | 打开新报表后旧任务完成，或成功后继续编辑 | 旧任务不覆盖新预览；已修改草稿提示 PDF 未更新，配置保存不消除真实内容差异。 |
| A32 | 打开缺失 kind 的旧定义及未知 kind 的文件 | 旧文件按 Template 恢复；未知值明确拒绝，不能丢字段后另存“成功”。 |
| A33 | 同一模板重复添加、移除并多次关闭/打开面板 | 每个行按钮只作用于对应 InstanceId，订阅不重复、行节点与事件释放正确。 |
| A34 | 修改名称、字段、绑定、列表候选或采样值 | 均不触发自动 GeneratePdf；每次显式生成的文件名唯一，历史文件不覆盖。 |

校验时使用可控、可核对的测试数据，不修改生产数据来制造案例。目标设备视口和性能上限在 R0/R5 核对，再将具体结果补入验收记录；本表是验收要求，不是已通过清单。

## 10. 拟变更范围与验证方式

| 位置 | 后续开发动作 |
|---|---|
| [RecipeEditorPanels.yaml](../../Nodes/UI/Panels/RecipeEditorPanels/RecipeEditorPanels.yaml) | 在既有 ReportEditor 内建立三栏、组件行类型、双页签、固定生成按钮与确认交互；保留 PanelTest 身份和导航。 |
| [Reports.yaml](../../Nodes/Reports/Reports.yaml) | 原则上保留现有模板、NodeId、BatchReport 和样式；新 PageBreak 属于本次输出实例，不为它复制普通模板。 |
| [ReportLogic.yaml](../../Nodes/NetLogic/ReportLogic/ReportLogic.yaml) | 保留后台指针和服务位置；仅在实际导出方法需要时补充节点声明。 |
| [NetLogic/ReportLogic](../NetSolution/NetLogic/ReportLogic) | 修改第 4 节已有代码，保留生命周期分离；不另建通用插件/服务框架。 |
| [VerifyPanelTestUi.py](Tests/VerifyPanelTestUi.py) | 更新旧路径、45 个控件计数、Generate 位置及行类型/页签断言，避免旧测试通过却没有验证新布局。 |
| [Tests](Tests) | 扩展已有定义/持久化检查，覆盖 kind 兼容、分页校验、删除修订和失败状态。 |
| `ProjectFiles\ReportDevelopment` | 保存本方案及后续模板/操作说明；仅在需要时增加明确的种子配置。 |
| 经验证的 Runtime 可写目录 | 保存用户报表定义与独立输出 PDF；不硬编码开发机绝对路径。 |

后续实现后先更新相关检查，再运行最小验证：

```powershell
python .\ProjectFiles\ReportDevelopment\Tests\VerifyPanelTestUi.py
python .\ProjectFiles\ReportDevelopment\Tests\VerifyHeaderParameters.py
dotnet run --project .\ProjectFiles\ReportDevelopment\Tests\ReportDefinitionTests.csproj --no-restore
dotnet build .\ProjectFiles\NetSolution\RedeiptEditor.csproj --no-restore
```

这些命令覆盖静态 UI、字段、定义和编译，不替代 Studio/Runtime 三栏操作与实际 PDF 分页验收。需要既有引用和依赖可用；仅在缺少已有依赖时恢复，不为本次方案修订安装包或执行功能测试。

### 10.1 NetLogic 找不到项目程序集的处理

2026-11-02 核实：源工程和正在运行的 Emulator 均缺少 `ProjectFiles\NetSolution\bin\RedeiptEditor.dll`，源工程也缺少 `obj\project.assets.json`。直接构建报 `NETSDK1004`；不是已确认的 C# 源码编译错误。

本次从已有本机 NuGet 缓存恢复依赖，再编译：

```powershell
dotnet restore .\ProjectFiles\NetSolution\RedeiptEditor.csproj --source (Join-Path $env:USERPROFILE '.nuget\packages') -p:NuGetAudit=false
dotnet build .\ProjectFiles\NetSolution\RedeiptEditor.csproj --no-restore
```

实际结果：构建通过，0 警告、0 错误；已生成 501248 字节的 `RedeiptEditor.dll`，并核实依赖描述文件及 Newtonsoft.Json 程序集存在。以上本机缓存恢复命令仅适用于依赖包已在缓存中的环境。

运行中的旧 Emulator 包不会因源工程生成 DLL 自动更新。需要安全停止当前会话，使用 Studio 重新生成并部署到 Emulator 后再运行；不能只启动旧导出包，也不要将 DLL 手工覆盖到运行中的应用。部署后须核实 Emulator 的 `ProjectFiles\NetSolution\bin\RedeiptEditor.dll` 实际存在，并检查新的启动日志。当前尚未验证这次重新部署后的运行结果。

### 10.2 未添加页眉或页脚时的 PDF 处理

用户任务 `5aed3662e68e4a658519cb35cf416b14` 的原生错误为 `Unsupported Auto height`，不是结果码 2 本身给出的完整原因。该报表选择了 HeaderT4 和正文区段，没有页脚；构建器保留的空 Footer 区域仍可见，原生引擎处理空区域时失败。

Report 的 Header、Sections、Footer 是必需区域，因此不删除这些节点、不插入虚假的页脚，也不要求用户额外选择页脚来绕过错误。构建器按所选组件计算区域高度，同时将没有组件的 Header/Footer 设为不可见。完整 PDF 仍要求至少一个正文区段。

若使用 Studio CLI，应遵循已配置的 `factorytalk-optix-cli` 工作流，先核实当前版本支持的操作，不将未经核实的命令当作项目验证工具。

### 10.3 三栏编辑器实施与启动修复

用户授权实施后，已修改静态三栏 UI、组件行交互、定义删除、分页符及会话草稿恢复。静态 UI 检查、51 项定义/持久化检查和 C# 构建已通过；这些结果不代表 A01–A34 全部通过，也不代替原生加载与实际 PDF 验收。

2026-11-02 Studio 1.7.1.46 启动日志明确报告：`ReportComponentRow` 对象类型缺少必需的 `Id`，导致项目无法打开。已为该类型补充固定、唯一的 GUID 标识，保留原 PanelTest 身份，并扩展 UI 检查以拒绝缺少标识的顶层对象类型。先前原生 `Value` 反序列化错误已通过使用 JSON 兼容的字符串/对象语法修正，静态检查覆盖这两类原生格式要求。

本次修复后实际验证结果：

- UI/类型标识检查、HeaderT4 检查、51 项定义/持久化检查均通过；主项目构建 0 警告、0 错误。
- Studio 1.7.1.46 日志在 17:57:12 确认原项目 `Opened project`。随后源 UI 检查仍通过，原 PanelTest 和新增行类型身份保留。
- 用户重新启动的真实 Emulator 在 17:59:36、17:59:41、17:59:42 确认编辑器初始化成功，后两次记录同一 UI Session 草稿恢复。只读窗口检查确认三栏、独立组件行、分页符和 PDF 预览均已显示；未改动用户当前会话。
- 18:00:55 至 18:02:30 的四次原生 PDF 输出均可读取，页数依次为 1、3、2、2，四个文件名不同且历史输出仍存在。这验证本次实际输出，不代表分页位置及全部 A01–A34 已逐项验收。
- 禁用通信的隔离副本原生加载、编译和导出完成，已核实 Runtime EXE 与项目 DLL 存在。CLI 包装器在原生进程退出后递归统计文件时持续占用大量内存，已停止该统计进程，未取得最终 JSON，不能计为包装器整体校验通过。未启动隔离副本自动交互探针，避免与用户当前 Emulator 的本地服务冲突。

云端连接配置警告仍出现，但上述原生加载和输出已经成功，不将该警告当作本次缺少类型标识的启动失败原因。中文 PDF 字体和完整交互验收仍需逐项核实。

### 10.4 固定侧栏、伸缩中栏与背景边框

按用户新要求将左栏设为 250、右栏设为 280，中栏使用 Stretch。三个区域的背景 Rectangle 均为白色、1px 边框，四边拉伸且 HitTestVisible=false；保留控件路径，右侧输入、列操作按钮和页签同步缩窄，内容与边框保留 5px 内边距。

依据本地 1.7.1 [HorizontalAlignment](../../zh/Reference/FTOptix-UI/DataTypes/HorizontalAlignment.html)、[RowLayout](../../zh/Reference/FTOptix-UI/ObjectTypes/RowLayout.html) 与 [Rectangle](../../zh/Reference/FTOptix-UI/ObjectTypes/Rectangle.html) 参考。实际原生像素检查结果：

| 客户区宽度 | 左栏 | 中栏 | 右栏 | 边框与背景 |
|---|---:|---:|---:|---|
| 1280 | 250 | 710 | 280 | 白色；上下边框各 1px |
| 1920 | 250 | 1350 | 280 | 白色；上下边框各 1px |

两组均实测栏间距为 8px。UI 几何/原生格式检查与 HeaderT4 检查通过；隔离校验程序集构建 0 警告、0 错误，隔离 Runtime 编辑器初始化成功。所有 PanelTest 以外的 UI 节点、导航与行类型身份保持不变。校验使用禁用通信的隔离运行包，完成后停止该辅助进程。

经用户确认已保存并允许关闭后更新源文件，Studio 1.7.1.46 在 18:28:52 重新加载原项目成功，原生编译成功，加载后源 UI 检查仍通过。未自动启动连接 PLC 的真实 Emulator；用户重新运行模拟器后使用新布局。

## 11. 执行前需要确认的事项

本轮已确认交付范围、PDF 预览方式和五个图标含义；其余会影响实际开发的事项在 R0 核对：

1. 目标运行平台、设备和展示引擎；用户如何打开或取得最终 PDF。
2. 当前采用“持久化定义 + 常驻重建节点 + 任务独占临时实例”；如需改变节点保留语义另行确认。
3. 本轮 Header/Footer 支持多个纵向组件；若新增仅首页/末页内容需求，应单独设计，不默认改变其每页重复语义。
4. 本轮只开放现有 ReportBuilder Model 根及 Store；扩大范围或跨 Store 联合需另行确认。
5. 本轮仅宽表；若真实业务需要长表，须另行确认采样键、时间对齐、重复值及质量规则。
6. Model 值、数据库数据的读取时点与一致性要求，是否需要严格复现。
7. 最大输出规模、生成时限、队列长度及定义/输出文件保留策略。
8. 报表定义的编辑、保存和生成权限；是否纳入现有审计或电子签名流程。普通配置文件不自动构成合规电子记录机制。

## 12. Sources：帮助、示例与兼容性记录

### 12.1 本地官方帮助，FactoryTalk Optix 1.7.1

已搜索中文 `creating-projects/report`、`creating-projects/dynamic-links`，并核对英文 Report 对象、列与单元格模板、完成事件及 C# API 原页。

| 编号 | 原始页面及主要核对位置 |
|---|---|
| H1 | [中文：报表][H1]，正文第 74 行起。 |
| H2 | [英文：Report 对象][H2]，Header/Sections/Footer 第 279 行起，GeneratePdf 第 329 行起。 |
| H3 | [英文：DataGridSection][H3]，Model/Query/Columns 第 224 行起。 |
| H4 | [英文：ReportDataGridColumn][H4]，Title 和 DataItemTemplate 属性。 |
| H5 | [英文：ReportDataGridLabelItemTemplate][H5]，Text 属性。 |
| H6 | [英文：InformationModel.MakeObject(browseName, objectTypeId)][H6]，正文第 74 行起。 |
| H7 | [英文：通过 NetLogic 查询数据库并显示结果][H7]，正文及 Store.Query 示例。 |
| H8 | [中文：动态链接][H8]，变量/对象来源含义及链接模式。 |
| H9 | [英文：GeneratePdfCompletedEvent][H9]，Result、OutputPath、OperationId 属性。 |
| H10 | [中文：创建报表][H10]，Header 与 Panel Section 的配置步骤。 |
| H11 | [英文：PageBreak][H11]，第 74 行起，正文区段之间插入分页符。 |
| H12 | [中文：分页符][H12]，第 74 行起，与英文语义核对。 |

外部本地帮助链接依赖本机知识库位置；换机后应重新定位相同版本的原始帮助页面，而不是直接改用最新版本。

### 12.2 Example evidence：本地官方示例

| 示例 | 元数据、许可证与用途 |
|---|---|
| [Training_Reports README][E1R]、[报表 YAML][E1] | 本地提交 `3617f0ee96ec126ce2737b78d86051511a8e9015`；[项目头][E1P] 为 ProductVersion `1.2`、CoreVersion `2.0`，Report `1.2`、Report.Net `1.1`、SQLiteStore `1.0`；[许可证][E1L] 为 MIT。报表文件第 2708 行附近展示 Title 与 `{Item}/LocalTimestamp` 的分离，第 2987 行附近展示 Query。仅用于理解原生表格映射模式；旧版本示例不是 1.7.1 Runtime 动态组装保证，不直接导入其旧模块版本。 |
| [Optix_Sample_CustomPDFReports README][E2R] | 本地提交 `bf182c087314c6cd75dc8063add45bbca7224842`；[项目头][E2P] 为 ProductVersion `1.5`、CoreVersion `4.0`，声明 UI `14.2`、Store `1.0`、SQLiteStore `1.0`，没有原生 Report 模块依赖；[仓库许可证][E2L] 为 MIT。它使用外部 PDFsharp/MigraDoc，属于另一技术路线，不作为本方案模板构建器的实现依据，也不默认引入其依赖。 |

示例只作为模式参考，不是产品支持保证。未复制示例代码，也未核验远端是否有更新；上表记录的是本机可用版本。

### 12.3 本轮使用的项目证据与设计输入

- 用户 2026-11-02 提供的三栏 UI 草图，以及确认的“只更新方案、仅查看生成后 PDF、新建/打开/保存/另存为/删除”。
- [当前 UI](../../Nodes/UI/Panels/RecipeEditorPanels/RecipeEditorPanels.yaml)：PanelTest/ReportEditor 身份、1280 × 900 设计尺寸和现有静态设置/PdfViewer。
- [模板库](../../Nodes/Reports/Reports.yaml)：HeaderT3/HeaderT4、SectionTemplate1、ProcessDataTable、StandardFooter；BatchReport 的 PageBreak 仅证明项目已有该节点类型用法。
- [编辑器逻辑](../NetSolution/NetLogic/ReportLogic/ReportBuilderEditorLogic.cs)：SaveAsReport、GeneratePdf、CommitEditors、控件注册和结果展示。
- [生成逻辑](../NetSolution/NetLogic/ReportLogic/ReportGenerationLogic.cs)：独立 JobId、冻结配置、唯一输出名、任务私有表格行和完成事件；本轮新增删除/分页行为不得冒充已有接口。
- [定义](../NetSolution/NetLogic/ReportLogic/ReportDefinition.cs)、[持久化](../NetSolution/NetLogic/ReportLogic/ReportDefinitionRepository.cs)：现有字段、表格、修订与文件锁。
- [静态 UI 检查](Tests/VerifyPanelTestUi.py)：覆盖当前控件、尺寸属性、布局、C#/YAML 方法一致性，以及任务释放顺序的静态约束。
- [项目 Dialog 模式](../../Nodes/UI/Widgets/Widgets.yaml)：仅参考项目已有 Dialog 的容器和交互形式，不复用配方专用业务行为。

### 12.4 2026-11-03 优化与精简

- 统一使用 `CommitEditors` 提交输入，移除只写不读的 `dirty`、无调用方的 `Snapshot` 和重复转发方法；`HasEdits` 继续比较草稿内容和待提交输入。
- 从 C# 和 YAML 同步移除仓库内无调用方的 `DiscardDraft`、`AddComponent`、`RemoveComponent`、`MoveUp`、`MoveDown`、`ApplyField`、`ApplyTable`、`ApplyColumn`。正式按钮和组件行操作保持不变；仓库外对旧导出方法的调用需迁移到当前入口。
- 模板描述按服务实例惰性加载并缓存，保留字段契约检查。运行中修改模板结构后须重启服务；Model 实时值与数据库查询结果不缓存。
- `ReportJson.ContentKey` 单次序列化时输出修订号零值，不修改原定义；输出与旧版克隆后归零的格式兼容，不改变正常持久化修订号。
- 服务端保留最近 100 条已完成任务摘要，编辑器会话保留最近 20 条完成记录，待完成任务不裁剪。完成后释放定义、事件处理器和报表节点包装引用；历史 PDF 文件保留。超过保留范围的服务端结果不再可查询，编辑器标记为 `Unavailable`，不据此断言原 PDF 生成失败。
- 服务停止先标记停止，再等待初始化、周期调度和 worker 退出；旧 worker 在锁外释放，避免持锁等待。P0 验证入口保留，成功或失败后清理临时报表节点。
- FlowPath 静态检查识别省略默认值和左右锚点，继续约束两列位置、黑色文字、Stretch 和唯一字段键。静态检查和控制台测试不能替代 Optix Runtime 中的停机、分页与 PDF 渲染验证。
- 当时数据查询超过 `MaxRows` 会拒绝生成 PDF；此规则已由下述 2026-11-17 用户确认的部分导出行为替代。

### 12.5 2026-11-17 按时间排序的部分导出

- `MaxRows` 改为实际输出上限，而非超限失败阈值；当时默认 1000，2026-11-23 按用户要求改为默认 10 行；允许范围仍为 1～10000，已有报表的明确行数及空白输入保留该报表原值。
- 表格必须配置时间字段；降序取最新的前 N 行，升序取最早的前 N 行。时间区间过滤先于排序和取行数执行。
- 查询多读一行探测是否还有记录，实际仅渲染前 N 行。只有确实超限时，任务成功消息和日志才提示部分数据；编辑器的 PDF 信息区及会话恢复后的结果保留部分数据标记。按用户后续要求，导出 PDF 不再插入部分数据提示文本，模板页眉与表格内容保持原布局。其他异常仍按失败处理。
- 行数限制只影响报表输出，不删除或修改数据库记录。既有数据库单值字段仍取筛选区间内最新值，不受表格显示升序设置影响。

### 12.6 2026-11-23 多 Store 数据源

- 本节替代此前单 Store 的选择范围限制。`ReportGenerationLogic/DataSources` 使用用户配置的一维 `NodeId[]` 变量，元素直接引用 Store 对象，不需要 Folder 或自定义数据源对象。数组可以保留空槽，重复 Store 自动合并；非空但无效或非 Store 的引用明确报错，全部为空也报错。
- 数组存在时即为允许列表，不自动追加原 `Store`。数组未创建时保留旧行为，只开放原 `Store`，方便旧项目升级。原 `Store` 继续作为旧定义迁移的依据；不要在迁移前改变它。
- 编辑器在数据表上方新增“数据源 / Data Source”，按选中的 Store 枚举表和字段。每个组件的 `ReportTableDefinition.SourceId` 保存基于命名空间 URI 的稳定 Store 身份，不保存数组下标；数组重排不会改变已保存绑定。
- 服务启动时，将缺少 SourceId 的旧定义明确绑定到原 Store，并通过现有仓库保存、递增修订号。原库不在允许列表时，该定义明确报告需修复，不静默切换其他库。旧定义本来未保存历史 Store 身份，无法反推更早的配置。
- 已有列映射或数据库字段引用时，切库/切表先确认，取消保留原绑定；确认后清空表格列映射，保留数据库标量字段名供核对，目标表不存在的字段标记为失效。保存和生成继续检查实际表、字段与允许列表；未完成的绑定仅能作为编辑中草稿保留。
- 查询统一按组件 SourceId 解析目标 Store，覆盖表格和数据库标量字段；继续使用任务私有 Model 行渲染 PDF，不修改业务库，不支持跨 Store JOIN 或跨库事务快照。SQL 构造仍沿用现有查询语法，不新增数据库方言支持。
- 当前验证覆盖定义往返、同名表不同 Store 的独立持久化、界面 YAML/中英标签/查询接线静态检查与工程编译。Optix Runtime 仍需验证数组实际值读取、切换确认/取消、保存重开及同一 PDF 中两个库的真实数据。

### 12.7 2026-11-23 组件段前与段后间距

- 页眉、正文、页脚的每个模板组件可在“组件属性”中独立设置“段前间距 / Space Before”和“段后间距 / Space After”，单位 mm，支持小数，范围 0～100，默认及空白值为 0。分页符不提供间距设置。
- 定义保存 `SpacingBefore`、`SpacingAfter`，打开旧定义时缺失字段按 0 读取，不改变原有布局。间距参与修改检测、保存/另存为及会话草稿恢复。
- 正文段前间距叠加到原生 TopMargin。目标版本的 PanelSection/DataGridSection.BottomMargin C# 属性只读，段后间距通过紧随组件的固定高度空白 PanelSection 实现，不插入业务数据行，不改变表格行高。跨页留白行为需 Runtime 验证。
- 页眉页脚沿用原有组件排列和基础 2 mm 间隔，新增的段前/段后间距计入定位及区域总高度。相邻组件的段后与段前设置相加，不折叠；间距过大导致没有可打印正文或固定区段超高时明确报错。
- 已有定义/持久化检查覆盖默认值、旧 JSON、保存重开、修改检测、数值范围及分页符限制；UI 静态检查覆盖中英文标签、控件尺寸、加载/提交和渲染接线。最终 PDF 的留白、重复页眉页脚及跨页表现仍需 Optix Runtime 实测。

### 12.8 2026-11-23 废弃 FieldKey，按 Label 路径识别字段

- 本节替代本文前述 FieldKey 配置及匹配要求。图形 Label 和根级参数均不再需要配置 FieldKey；原有该属性可以保留或删除，运行时不读取其值。
- 字段唯一身份改为模板内完整相对路径（例如 `Rectangle1/Label1`）。字段选择、提交、预览、生成和持久化统一使用 Path；不同容器中的同名 Label 不冲突。路径缺失或重复明确报错，模板重命名/移动 Label 后须重新添加组件。
- 参数化字段通过 Label.Text 上的 DynamicLink 实际目标与参数 OutputText 匹配，支持现有 `../../../Label1/OutputText@Value` 和不带 `@Value` 的形式。一个参数必须对应一个 Label；普通非参数化 Label 无需该链接。AllowedModes、数据类型、Required 和输出变量规则保留。
- 模板契约按路径集合生成；已有定义的路径与模板一致时刷新契约，无需读取旧字段键。读取旧 JSON 时仅丢弃废弃的 `fieldKey` 属性，新文件不再写出；其他未知属性仍按严格模式拒绝。
- 定义/持久化测试覆盖路径身份、同名 Label、空路径、重复路径和废弃属性读取。页眉模板及编辑器静态检查通过；当前 FlowPathSection 单元格数量与既有测试预期 15 不符，该布局检查仍失败，本次不更改模板。参数动态链接解析和新增无 FieldKey 模板的实际 PDF 输出仍需重启 Optix Runtime 后验证。

### 12.9 2026-11-26 报表编辑器英文文案

- 现有 ReportEditor 的固定标签、按钮、内置下拉选项、确认弹窗、字段预览说明、校验错误及 PDF 任务状态统一使用英文；部分导出仍保留 `[Partial Data]` 标记和表名、排序、匹配行数下界、输出行数说明，不再重复显示中文提示。
- 保留三栏布局、节点身份、方法、绑定及保存/生成行为。现有尺寸、数据源和间距翻译资源继续使用已有 en-US 文案，不修改其他页面或 zh-CN 资源。
- 不翻译用户填写的报表名、模板名、字段内容或列标题。旧定义中的内置分页符按组件 Kind 显示为 `Page Break`，不为更改界面语言重写已保存定义。
- 修改后需重新启动 Optix Runtime，重新加载静态界面及 NetLogic 文案；已有 PDF 内容不因编辑器语言调整而变化。
- 文本配置依据本地 [Label 对象参考](../../zh/Reference/FTOptix-UI/ObjectTypes/Label.html) 的 Text/LocalizedText 属性。

[H1]: D:/Work/2026/AI/HelpDoc/zh/creating-projects/report/Reports.html
[H2]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/Report.html
[H3]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/DataGridSection.html
[H4]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/ReportDataGridColumn.html
[H5]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/ReportDataGridLabelItemTemplate.html
[H6]: D:/Work/2026/AI/HelpDoc/en/extending-projects/api/objects/InformationModel-MakeObject2.html
[H7]: D:/Work/2026/AI/HelpDoc/en/tutorials/netlogic/database-interaction/Develop-a-netlogic-for-displaying-a-query-result.html
[H8]: D:/Work/2026/AI/HelpDoc/zh/creating-projects/dynamic-links/Dynamic-Links.html
[H9]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/GeneratePdfCompletedEvent.html
[H10]: D:/Work/2026/AI/HelpDoc/zh/creating-projects/report/Create-a-report.html
[H11]: D:/Work/2026/AI/HelpDoc/en/Reference/FTOptix-Report/ObjectTypes/PageBreak.html
[H12]: D:/Work/2026/AI/HelpDoc/zh/Reference/FTOptix-Report/ObjectTypes/PageBreak.html
[E1R]: D:/Work/2026/AI/FactoryTalk-Optix/Training_Reports/README.md
[E1]: D:/Work/2026/AI/FactoryTalk-Optix/Training_Reports/Nodes/Reports/Reports.yaml
[E1P]: D:/Work/2026/AI/FactoryTalk-Optix/Training_Reports/Training_Reports.optix
[E1L]: D:/Work/2026/AI/FactoryTalk-Optix/Training_Reports/LICENSE
[E2R]: D:/Work/2026/AI/FactoryTalk-Optix/Optix_Sample_CustomPDFReports/README.md
[E2P]: D:/Work/2026/AI/FactoryTalk-Optix/Optix_Sample_CustomPDFReports/Optix_Sample_CustomPDFReports.optix
[E2L]: D:/Work/2026/AI/FactoryTalk-Optix/Optix_Sample_CustomPDFReports/LICENSE
