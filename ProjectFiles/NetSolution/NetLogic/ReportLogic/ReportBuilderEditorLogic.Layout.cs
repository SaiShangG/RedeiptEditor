using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using FTOptix.Core;
using FTOptix.CoreBase;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.UI;
using ReportBuilderRuntime;
using UAManagedCore;

public partial class ReportBuilderEditorLogic
{
    private const string PageBreakKey = "builtin:page-break";
    private const string SessionDraftName = "ReportEditorDraftState";
    private const int CompletedEditorJobLimit = 20;
    private readonly Dictionary<ReportRegion, ColumnLayout> instanceRows = new Dictionary<ReportRegion, ColumnLayout>();
    private readonly Dictionary<string, string> selectionKeys = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<string, string> inputBaseline = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly HashSet<string> pendingInputs = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<Action> rowUnsubscribe = new List<Action>();
    private readonly List<EditorJob> editorJobs = new List<EditorJob>();
    private IUAObject reportSession;
    private IUAObjectType rowType;
    private RowLayout workspace;
    private Panel confirmation;
    private ScrollView propertiesScroll, bindingsScroll;
    private Action confirmedAction;
    private Guid selectedInstanceId;
    private Guid editorContext = Guid.NewGuid();
    private bool bindingPage;
    private string savedContent = "";
    private string displayedContent = "";
    private string displayedPdfInfo = "";

    public sealed class EditorJob
    {
        public Guid Id { get; set; }
        public Guid Context { get; set; }
        public string Content { get; set; } = "";
        public string Name { get; set; } = "";
        public string State { get; set; } = "";
        public string Output { get; set; } = "";
        public string Completed { get; set; } = "";
        public bool IsPartial { get; set; }
    }

    public sealed class SessionDraft
    {
        public ReportDefinition Draft { get; set; }
        public Guid Context { get; set; }
        public Guid SelectedInstance { get; set; }
        public string SelectedField { get; set; } = "";
        public string SelectedColumn { get; set; } = "";
        public string SavedContent { get; set; } = "";
        public bool BindingPage { get; set; }
        public Dictionary<string, string> Inputs { get; set; } = new Dictionary<string, string>();
        public List<EditorJob> Jobs { get; set; } = new List<EditorJob>();
    }

    private void InitializeLayout()
    {
        workspace = editor.Get<RowLayout>("Workspace") ?? throw new InvalidOperationException("Workspace is missing.");
        confirmation = editor.Get<Panel>("Confirmation") ?? throw new InvalidOperationException("Confirmation panel is missing.");
        propertiesScroll = editor.Get<ScrollView>("Workspace/Inspector/PropertiesScroll")
            ?? throw new InvalidOperationException("Properties scroll is missing.");
        bindingsScroll = editor.Get<ScrollView>("Workspace/Inspector/BindingsScroll")
            ?? throw new InvalidOperationException("Bindings scroll is missing.");
        rowType = Project.Current.Get<IUAObjectType>("UI/Panels/RecipeEditorPanels/ReportComponentRow")
            ?? throw new InvalidOperationException("ReportComponentRow type is missing.");
        reportSession = Session ?? throw new InvalidOperationException("The editor requires a UI session.");
        foreach (var region in Enum.GetValues<ReportRegion>())
            instanceRows.Add(region, editor.Get<ColumnLayout>("Workspace/Configuration/ComponentsScroll/Components/"
                + region + "Group/InstanceRows") ?? throw new InvalidOperationException("Missing component list: " + region));
    }

    [ExportMethod]
    public void AddHeader() => AddRegionComponent(ReportRegion.Header);

    [ExportMethod]
    public void AddSections() => AddRegionComponent(ReportRegion.Sections);

    [ExportMethod]
    public void AddFooter() => AddRegionComponent(ReportRegion.Footer);

    private void AddRegionComponent(ReportRegion region) => Run(() =>
    {
        CommitEditors();
        string key = Selected(region + "Template");
        ReportComponentDefinition added;
        if (key == PageBreakKey)
        {
            ReportDefinition.Require(region == ReportRegion.Sections, "Page breaks can only be added to body sections.");
            added = new ReportComponentDefinition { Region = region, Kind = ReportComponentKind.PageBreak, TemplateName = "Page Break" };
        }
        else
        {
            var template = Service.Catalog.Templates().SingleOrDefault(t => t.Key == key && t.Region == region);
            ReportDefinition.Require(template != null, "Select an available template for this region.");
            added = template.CreateComponent();
            if (template.IsTable)
            {
                string table = Selected("Table");
                ReportDefinition.Require(!string.IsNullOrEmpty(table), "No database tables are available.");
                added.Table = new ReportTableDefinition { SourceId = Selected("DataSource"), TableName = table };
            }
        }
        draft.Components.Add(added);
        RefreshComponents(added.InstanceId.ToString("N"));
        Message("Added " + added.TemplateName + ". Configure fields and data binding before generating.");
    });

    private void ClearComponentRows()
    {
        foreach (var remove in rowUnsubscribe)
            remove();
        rowUnsubscribe.Clear();
        foreach (var rows in instanceRows.Values)
            foreach (var row in rows.Children.OfType<Item>().ToList())
            {
                try { row.Delete(); }
                catch (Exception exception)
                {
                    Log.Error(nameof(ReportBuilderEditorLogic), "Cannot remove component row: " + exception);
                    if (!stopped)
                        throw;
                }
            }
    }

    private void DrawComponentLists()
    {
        ClearComponentRows();
        float total = 16;
        foreach (var region in Enum.GetValues<ReportRegion>())
        {
            var components = draft.Components.Where(c => c.Region == region).ToList();
            var rows = instanceRows[region];
            for (int i = 0; i < components.Count; i++)
            {
                Guid id = components[i].InstanceId;
                var row = InformationModel.MakeObject<RowLayout>("Instance_" + id.ToString("N"), rowType.NodeId);
                rows.Add(row);
                var select = row.Get<Button>("Select");
                select.Text = (i + 1) + ". " + (components[i].Kind == ReportComponentKind.PageBreak ? "Page Break" : components[i].TemplateName);
                select.BackgroundColor = id == selectedInstanceId ? new Color(255, 0x99, 0xb4, 0xe8) : new Color(255, 0xe7, 0xec, 0xf8);
                WireRow(select, () => SelectInstance(id));
                var up = row.Get<Button>("Up");
                var down = row.Get<Button>("Down");
                up.Enabled = i > 0;
                down.Enabled = i < components.Count - 1;
                WireRow(up, () => { SelectInstance(id); MoveComponent(-1); });
                WireRow(down, () => { SelectInstance(id); MoveComponent(1); });
                WireRow(row.Get<Button>("Remove"), () => ConfirmRemove(id));
            }
            rows.Height = components.Count * 38;
            ((ColumnLayout)rows.Owner).Height = 76 + rows.Height;
            total += 76 + rows.Height;
        }
        editor.Get<ColumnLayout>("Workspace/Configuration/ComponentsScroll/Components").Height = total;
    }

    private void WireRow(Button button, Action action)
    {
        EventHandler<UAEventArgs> handler = (_, args) =>
        {
            if (args.EventType.IsSubTypeOf(FTOptix.UI.ObjectTypes.MouseClickEvent))
                Run(action);
        };
        button.UAEvent += handler;
        rowUnsubscribe.Add(() => button.UAEvent -= handler);
    }

    private void SelectInstance(Guid id)
    {
        CommitEditors();
        ReportDefinition.Require(draft.Components.Any(c => c.InstanceId == id), "This component has been removed.");
        if (selectedInstanceId == id)
            return;
        selectedInstanceId = id;
        component = null;
        field = null;
        column = null;
        DrawComponentLists();
        LoadComponent();
    }

    private void ConfirmRemove(Guid id)
    {
        var target = draft.Components.Single(c => c.InstanceId == id);
        string name = target.Kind == ReportComponentKind.PageBreak ? "Page Break" : target.TemplateName;
        ShowConfirmation("Remove component '" + name + "'? Only the current draft will change; the template will not be deleted."
            + (id == selectedInstanceId && pendingInputs.Count > 0 ? "\nThis component's uncommitted input will be discarded." : ""), () =>
        {
            if (id != selectedInstanceId)
                CommitEditors();
            var region = draft.Components.Where(c => c.Region == target.Region).ToList();
            int index = region.FindIndex(c => c.InstanceId == id);
            draft.Components.RemoveAll(c => c.InstanceId == id);
            region.RemoveAt(index);
            if (id == selectedInstanceId)
                selectedInstanceId = region.Count == 0 ? Guid.Empty : region[Math.Min(index, region.Count - 1)].InstanceId;
            RefreshComponents();
            Message("Component removed from the draft. Save to update the definition.");
        }, false, "Remove");
    }

    private void CommitEditors(bool allowIncompleteBinding = false, bool preserveColumnSource = false)
    {
        var candidate = ReportJson.Clone(draft);
        candidate.Name = Value("ReportName");
        ReportDefinition.Require(!string.IsNullOrWhiteSpace(candidate.Name) && candidate.Name.Length <= 200, "Report name must contain 1-200 characters.");
        var nextComponent = candidate.Components.SingleOrDefault(c => c.InstanceId == selectedInstanceId);
        string fieldPath = field?.Path;
        Guid? columnId = column?.ColumnId;
        if (nextComponent != null && nextComponent.Kind == ReportComponentKind.Template)
        {
            nextComponent.Width = string.IsNullOrWhiteSpace(Value("ComponentWidth")) ? null : Number("ComponentWidth");
            nextComponent.Height = string.IsNullOrWhiteSpace(Value("ComponentHeight")) ? null : Number("ComponentHeight");
            nextComponent.SpacingBefore = string.IsNullOrWhiteSpace(Value("ComponentSpacingBefore")) ? 0 : Number("ComponentSpacingBefore");
            nextComponent.SpacingAfter = string.IsNullOrWhiteSpace(Value("ComponentSpacingAfter")) ? 0 : Number("ComponentSpacingAfter");
            if (field != null)
            {
                var nextField = ReadFieldEditor();
                var mode = fieldDescriptor.ResolveMode(nextField.Mode);
                if (mode == ReportValueMode.StaticText || mode == ReportValueMode.Inherit)
                    fieldDescriptor.ValidateValue(mode == ReportValueMode.Inherit ? fieldDescriptor.Text : nextField.Text);
                else if (mode == ReportValueMode.ModelValue)
                    Service.Catalog.ReadModelValue(nextField, fieldDescriptor);
                nextComponent.Fields[nextComponent.Fields.FindIndex(f => f.Path == fieldPath)] = nextField;
            }
            var template = Service.Catalog.Resolve(nextComponent);
            bool needsTable = template.IsTable || nextComponent.Table != null
                || nextComponent.Fields.Any(f => template.Fields.Single(d => d.Path == f.Path).ResolveMode(f.Mode) == ReportValueMode.DatabaseScalar);
            if (needsTable)
                nextComponent.Table = new ReportTableDefinition
                {
                    SourceId = Selected("DataSource"),
                    TableName = Selected("Table"),
                    TimeColumn = Selected("TimeColumn"),
                    FromUtc = ParseUtc(Value("FromUtc")),
                    ToUtc = ParseUtc(Value("ToUtc")),
                    MaxRows = (nextComponent.Table ?? new ReportTableDefinition()).ParseMaxRowsInput(Value("MaxRows")),
                    Descending = Checked("Descending"),
                    Columns = nextComponent.Table?.Columns ?? new List<ReportColumnDefinition>()
                };
            if (column != null)
            {
                var nextColumn = new ReportColumnDefinition
                {
                    ColumnId = column.ColumnId,
                    SourceField = preserveColumnSource ? column.SourceField : Selected("ColumnField"),
                    Title = Value("ColumnTitle"),
                    Format = Value("ColumnFormat"),
                    Unit = Value("ColumnUnit"),
                    Width = Number("ColumnWidth"),
                    Visible = Checked("ColumnVisible")
                };
                nextComponent.Table.Columns[nextComponent.Table.Columns.FindIndex(c => c.ColumnId == column.ColumnId)] = nextColumn;
            }
        }
        if (candidate.Components.Count > 0 && !allowIncompleteBinding)
            candidate.ValidateShape();
        draft = candidate;
        component = nextComponent;
        field = component?.Fields.SingleOrDefault(f => f.Path == fieldPath);
        column = component?.Table?.Columns.SingleOrDefault(c => c.ColumnId == columnId);
        if (component?.Table != null)
            SetText("MaxRows", component.Table.MaxRows.ToString(CultureInfo.InvariantCulture));
        CaptureInputs();
    }

    private RowLayout EditorRow(string name)
    {
        var found = FindItem(editor, name) as RowLayout;
        return found ?? throw new InvalidOperationException("Missing editor row: " + name);
    }

    private static Item FindItem(IUANode root, string name)
    {
        foreach (var child in root.Children.OfType<Item>())
        {
            if (child.BrowseName == name)
                return child;
            var found = FindItem(child, name);
            if (found != null)
                return found;
        }
        return null;
    }

    private void RefreshInspector()
    {
        bool template = component?.Kind == ReportComponentKind.Template;
        bool table = template && Service.Catalog.Resolve(component).IsTable;
        ((Label)controls["SelectedComponent"]).Text = component == null ? "Select a component on the left."
            : component.Kind == ReportComponentKind.PageBreak ? "Page Break: the next body section starts on a new page. Data binding does not apply."
            : component.TemplateName + " / " + component.Region + "\n" + component.InstanceId.ToString("N").Substring(0, 8);
        EditorRow("FieldRow").Visible = field != null;
        EditorRow("ColumnRow").Visible = table;
        EditorRow("ComponentWidthRow").Visible = template;
        EditorRow("ComponentHeightRow").Visible = template;
        EditorRow("ComponentSpacingBeforeRow").Visible = template;
        EditorRow("ComponentSpacingAfterRow").Visible = template;
        foreach (string name in new[] { "FieldTextRow", "FieldFontRow", "FieldFormatRow", "FieldUnitRow", "FieldPreviewRow",
            "ModeRow", "ModelSourceRow", "ArrayIndexRow", "DbValueSourceRow" })
            EditorRow(name).Visible = field != null;
        foreach (string name in new[] { "ColumnTitleRow", "ColumnFormatRow", "ColumnUnitRow", "ColumnWidthRow",
            "ColumnVisibleRow", "ColumnActions" })
            EditorRow(name).Visible = table && column != null;
        EditorRow("ColumnFieldRow").Visible = table;
        EditorRow("AddColumnActions").Visible = table;
        bool query = template && (table || component.Table != null || fieldDescriptor != null
            && !string.IsNullOrEmpty(Selected("Mode")) && fieldDescriptor.ResolveMode(Enum.Parse<ReportValueMode>(Selected("Mode"))) == ReportValueMode.DatabaseScalar);
        foreach (string name in new[] { "DataSourceRow", "TableRow", "TimeColumnRow", "FromUtcRow", "ToUtcRow", "MaxRowsRow", "DescendingRow" })
            EditorRow(name).Visible = query;
        controls["DiscardInput"].Enabled = template;
        propertiesScroll.Visible = template && !bindingPage;
        bindingsScroll.Visible = template && bindingPage;
        controls["PropertyTab"].Enabled = component != null;
        controls["BindingTab"].Enabled = component != null;
        ((Button)controls["PropertyTab"]).BackgroundColor = !bindingPage ? new Color(255, 0x99, 0xb4, 0xe8) : new Color(255, 0xd6, 0xde, 0xf2);
        ((Button)controls["BindingTab"]).BackgroundColor = bindingPage ? new Color(255, 0x99, 0xb4, 0xe8) : new Color(255, 0xd6, 0xde, 0xf2);
        if (field != null)
            UpdateFieldControls();
    }

    [ExportMethod]
    public void ShowProperties() => Run(() => { CommitEditors(); bindingPage = false; RefreshInspector(); });

    [ExportMethod]
    public void ShowBindings() => Run(() => { CommitEditors(); bindingPage = true; RefreshInspector(); });

    [ExportMethod]
    public void DiscardInput() => Run(() => ShowConfirmation("Discard this component's uncommitted input? Settings already committed to the draft will remain unchanged.", () =>
    {
        RefreshComponents();
        CaptureInputs();
        Message("Component input restored.");
    }, false, "Discard Input"));

    private void ConfirmUnsaved(Action continuation)
    {
        if (!HasEdits())
            continuation();
        else
            ShowConfirmation("The current report has unsaved changes.\nSave and continue, or discard the changes?", continuation, true, "Discard Changes");
    }

    private void ShowConfirmation(string message, Action action, bool canSave, string discardText)
    {
        confirmedAction = action;
        ((Label)controls["ConfirmationMessage"]).Text = message;
        controls["ConfirmSave"].Visible = canSave;
        ((Button)controls["ConfirmDiscard"]).Text = discardText;
        confirmation.Visible = true;
        workspace.Enabled = false;
    }

    private void HideConfirmation()
    {
        confirmation.Visible = false;
        workspace.Enabled = true;
        confirmedAction = null;
    }

    [ExportMethod]
    public void ConfirmSave()
    {
        if (!confirmation.Visible || confirmedAction == null)
            return;
        var action = confirmedAction;
        HideConfirmation();
        Save(false, action);
    }

    [ExportMethod]
    public void ConfirmDiscard() => Run(() =>
    {
        ReportDefinition.Require(confirmation.Visible && confirmedAction != null, "There is no operation awaiting confirmation.");
        var action = confirmedAction;
        HideConfirmation();
        action();
    });

    [ExportMethod]
    public void ConfirmCancel() => Run(() => { HideConfirmation(); Message("Operation cancelled. Draft and input remain unchanged."); });

    [ExportMethod]
    public void DeleteReport() => Run(() =>
    {
        ReportDefinition.Require(draft.Revision > 0, "An unsaved draft has no definition to delete.");
        Guid id = draft.ReportId;
        int revision = draft.Revision;
        ShowConfirmation("Delete report '" + draft.Name + "' [" + id.ToString("N").Substring(0, 8) + "]?\n"
            + "Current changes will be discarded; templates and historical PDFs will be retained.", () => Work(() =>
        {
            try
            {
                Service.Delete(id, revision);
                ResetDraft();
                RefreshReportList();
                Message("Report definition deleted. Historical PDFs have been retained.");
            }
            catch
            {
                if (!Service.List().Any(d => d.ReportId == id))
                {
                    ResetDraft();
                    RefreshReportList();
                }
                throw;
            }
        }), false, "Delete Report");
    });

    private Dictionary<string, string> ReadInputs()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in controls)
            if (pair.Value is TextBox box)
                values[pair.Key] = box.Text;
            else if (pair.Value is CheckBox check)
                values[pair.Key] = check.Checked.ToString(CultureInfo.InvariantCulture);
            else if (pair.Value is ComboBox && pair.Key != "Field" && pair.Key != "Column"
                && pair.Key != "SavedReports" && !pair.Key.EndsWith("Template", StringComparison.Ordinal))
                values[pair.Key] = Selected(pair.Key);
        return values;
    }

    private void CaptureInputs()
    {
        inputBaseline.Clear();
        foreach (var pair in ReadInputs())
            inputBaseline.Add(pair.Key, pair.Value);
        inputBaseline["ReportName"] = draft.Name;
        pendingInputs.Clear();
        if (Value("ReportName") != draft.Name)
            pendingInputs.Add("ReportName");
    }

    private void RegisterInputChanges()
    {
        foreach (string name in ReadInputs().Keys)
        {
            IUAVariable variable = controls[name] is TextBox box ? box.TextVariable
                : controls[name] is CheckBox check ? check.CheckedVariable : ((ComboBox)controls[name]).SelectedItemVariable;
            EventHandler<VariableChangeEventArgs> handler = (_, _) =>
            {
                if (loading || busy || stopped || !initialized)
                    return;
                foreach (var pair in ReadInputs())
                    if (inputBaseline.TryGetValue(pair.Key, out string previous) && previous == pair.Value)
                        pendingInputs.Remove(pair.Key);
                    else
                        pendingInputs.Add(pair.Key);
                RefreshLayoutState();
            };
            variable.VariableChange += handler;
            unsubscribe.Add(() => variable.VariableChange -= handler);
        }
    }

    private void BeginContext()
    {
        editorContext = Guid.NewGuid();
        displayedContent = "";
        displayedPdfInfo = "";
        viewer.Visible = false;
        ((Label)controls["EmptyState"]).Visible = true;
        ((Label)controls["PdfInfo"]).Text = "No PDF generated yet";
    }

    private void SubmitPdf()
    {
        ReportDefinition.Require(!editorJobs.Any(j => !IsCompleted(j)),
            "This editor already has a generation task. Wait for it to finish.");
        CommitEditors();
        Guid jobId = Service.Generate(draft);
        editorJobs.Add(new EditorJob { Id = jobId, Context = editorContext, Content = ReportJson.ContentKey(draft), Name = draft.Name });
        displayedContent = "";
        viewer.Visible = false;
        ((Label)controls["EmptyState"]).Visible = true;
        ((Label)controls["PdfInfo"]).Text = "Generation task queued: " + jobId.ToString("N").Substring(0, 8);
        Message("Generation task queued: " + jobId);
        RefreshLayoutState();
    }

    private void RefreshPdfJobs()
    {
        if (busy || stopped)
            return;
        foreach (var job in editorJobs.Where(j => !IsCompleted(j)).ToList())
        {
            try
            {
                var result = Service.Result(job.Id);
                if (job.State == result.State)
                    continue;
                job.State = result.State;
                job.Output = result.Output;
                job.IsPartial = result.IsPartial;
                if (result.State == "Succeeded")
                    job.Completed = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                if (job.Context != editorContext)
                    continue;
                Message("Task " + job.Id.ToString("N").Substring(0, 8) + ": " + result.State + " " + result.Message);
                if (result.State == "Succeeded")
                    DisplayPdf(job);
                else
                {
                    viewer.Visible = false;
                    ((Label)controls["EmptyState"]).Visible = true;
                    ((Label)controls["EmptyState"]).Text = result.State == "Failed" ? "Generation failed. See the error below." : "Task status: " + result.State;
                }
            }
            catch (Exception exception)
            {
                job.State = "Unavailable";
                Error(exception);
            }
        }
        TrimEditorJobs();
    }

    private static bool IsCompleted(EditorJob job) => job.State is "Succeeded" or "Failed" or "Unavailable";

    private void TrimEditorJobs()
    {
        var completed = editorJobs.Where(IsCompleted).ToList();
        foreach (var job in completed.Take(Math.Max(0, completed.Count - CompletedEditorJobLimit)))
            editorJobs.Remove(job);
    }

    private void DisplayPdf(EditorJob job)
    {
        viewer.Path = new ResourceUri(job.Output);
        viewer.Visible = true;
        ((Label)controls["EmptyState"]).Visible = false;
        displayedContent = job.Content;
        displayedPdfInfo = (job.IsPartial ? "[Partial Data] " : "") + job.Name + " / "
            + Path.GetFileName(job.Output) + "\nGenerated: " + job.Completed;
    }

    private void RefreshLayoutState()
    {
        if (stopped)
            return;
        controls["Delete"].Enabled = draft.Revision > 0;
        controls["Generate"].Enabled = initialized && !busy
            && !editorJobs.Any(j => !IsCompleted(j));
        if (!string.IsNullOrEmpty(displayedContent))
            ((Label)controls["PdfInfo"]).Text = displayedPdfInfo
                + (pendingInputs.Count > 0 || displayedContent != ReportJson.ContentKey(draft) ? "\nThe draft has changed; the PDF has not been updated." : "");
    }

    private void PreserveSessionDraft()
    {
        if (reportSession == null || controls.Count == 0)
            return;
        try
        {
            TrimEditorJobs();
            var state = new SessionDraft
            {
                Draft = draft,
                Context = editorContext,
                SelectedInstance = selectedInstanceId,
                SelectedField = Selected("Field"),
                SelectedColumn = Selected("Column"),
                SavedContent = savedContent,
                BindingPage = bindingPage,
                Inputs = ReadInputs(),
                Jobs = editorJobs
            };
            var variable = reportSession.GetVariable(SessionDraftName);
            if (variable == null)
            {
                variable = InformationModel.MakeVariable(SessionDraftName, UAManagedCore.OpcUa.DataTypes.String);
                reportSession.Add(variable);
            }
            variable.Value = JsonSerializer.Serialize(state, ReportJson.Options);
            if (HasEdits())
                Log.Info(nameof(ReportBuilderEditorLogic), "Draft and pending inputs retained in the current UI session.");
        }
        catch (Exception exception)
        {
            Log.Error(nameof(ReportBuilderEditorLogic), "Cannot retain the UI session draft: " + exception);
        }
    }

    private void RestoreSessionDraft()
    {
        var variable = reportSession.GetVariable(SessionDraftName);
        if (variable == null || string.IsNullOrEmpty((string)variable.Value))
            return;
        var state = JsonSerializer.Deserialize<SessionDraft>((string)variable.Value, ReportJson.Options)
            ?? throw new InvalidOperationException("The session draft is invalid.");
        ReportDefinition.Require(state.Draft != null && state.Context != Guid.Empty, "The session draft has no identity.");
        draft = state.Draft;
        editorContext = state.Context;
        selectedInstanceId = state.SelectedInstance;
        savedContent = state.SavedContent;
        bindingPage = state.BindingPage;
        editorJobs.AddRange(state.Jobs);
        TrimEditorJobs();
        SetText("ReportName", draft.Name);
        RefreshComponents();
        Select("Field", state.SelectedField);
        LoadField();
        Select("Column", state.SelectedColumn);
        LoadColumn();
        CaptureInputs();
        if (state.Inputs.TryGetValue("DataSource", out string sourceId))
            Select("DataSource", sourceId);
        RefreshTables(state.Inputs.TryGetValue("Table", out string tableName) ? tableName : Selected("Table"));
        foreach (var pair in state.Inputs)
        {
            ReportDefinition.Require(controls.ContainsKey(pair.Key), "An old session input is no longer supported: " + pair.Key);
            if (pair.Key == "DataSource" || pair.Key == "Table")
                continue;
            if (controls[pair.Key] is TextBox)
                SetText(pair.Key, pair.Value);
            else if (controls[pair.Key] is CheckBox)
                SetChecked(pair.Key, bool.Parse(pair.Value));
            else if (controls[pair.Key] is ComboBox)
                Select(pair.Key, pair.Value);
        }
        foreach (var pair in ReadInputs())
            if (!inputBaseline.TryGetValue(pair.Key, out var previous) || previous != pair.Value)
                pendingInputs.Add(pair.Key);
        var completed = editorJobs.LastOrDefault(j => j.Context == editorContext && j.State == "Succeeded");
        if (completed != null)
            DisplayPdf(completed);
        RefreshInspector();
        Log.Info(nameof(ReportBuilderEditorLogic), "Restored the current UI session draft.");
    }
}
