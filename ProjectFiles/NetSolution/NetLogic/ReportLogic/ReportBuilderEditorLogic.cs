using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FTOptix.Core;
using FTOptix.CoreBase;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.UI;
using ReportBuilderRuntime;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;

public partial class ReportBuilderEditorLogic : BaseNetLogic
{
    private readonly Dictionary<string, Item> controls = new Dictionary<string, Item>();
    private readonly Dictionary<string, IUAObject> options = new Dictionary<string, IUAObject>();
    private readonly List<Action> unsubscribe = new List<Action>();
    private ReportDefinition draft = new ReportDefinition();
    private ReportComponentDefinition component;
    private ReportFieldDefinition field;
    private ReportFieldDescriptor fieldDescriptor;
    private ReportColumnDefinition column;
    private Panel editor;
    private Label status;
    private PdfViewer viewer;
    private PeriodicTask initialize;
    private LongRunningTask work;
    private PeriodicTask monitor;
    private bool loading, busy, stopped, initialized;
    private ReportGenerationLogic Service => ReportGenerationLogic.Current
        ?? throw new InvalidOperationException("The report generation service is not running.");

    public override void Start()
    {
        Log.Info(nameof(ReportBuilderEditorLogic), "Starting settings UI for " + Owner.BrowseName);
        try
        {
            editor = Owner.Get<Panel>("ReportEditor")
                ?? throw new InvalidOperationException("PanelTest/ReportEditor is missing from the project UI.");
            status = editor.Get<Label>("Workspace/Preview/Status")
                ?? throw new InvalidOperationException("PanelTest/ReportEditor/Workspace/Preview/Status is missing.");
            viewer = editor.Get<PdfViewer>("Workspace/Preview/GeneratedPdf")
                ?? throw new InvalidOperationException("PanelTest/ReportEditor/Workspace/Preview/GeneratedPdf is missing.");
            RegisterControls(editor);
            foreach (string name in ControlNames)
                ReportDefinition.Require(controls.ContainsKey(name), "Missing report editor control: " + name);
            editor.Enabled = false;
            WireCommands();
            InitializeLayout();
            initialize = new PeriodicTask(InitializeSelectors, 500, LogicObject);
            initialize.Start();
        }
        catch (Exception exception)
        {
            Error(exception);
        }
    }

    public override void Stop()
    {
        PreserveSessionDraft();
        stopped = true;
        initialize?.Dispose();
        monitor?.Dispose();
        work?.Dispose();
        foreach (var remove in unsubscribe)
            remove();
        ClearComponentRows();
    }

    private void InitializeSelectors()
    {
        if (initialized || stopped)
            return;
        if (ReportGenerationLogic.Current?.IsReady != true)
        {
            Message("Waiting for the report service. Check NetLogic/ReportLogic/ReportGenerationLogic/Status.");
            return;
        }
        try
        {
            Bind("Mode", Enumerable.Empty<(string, string)>(), "");
            OnSelection("Field", () => { CommitEditors(); LoadField(); CaptureInputs(); RefreshInspector(); });
            OnSelection("Mode", RefreshInspector);
            OnSelection("ModelSource", UpdateFieldPreview);
            OnSelection("DataSource", () => ChangeDatabaseBinding(true));
            OnSelection("Table", () => ChangeDatabaseBinding(false));
            OnSelection("Column", () => { CommitEditors(); LoadColumn(); CaptureInputs(); RefreshInspector(); });
            RefreshSources();
            RefreshReportList();
            RefreshTemplates();
            RefreshComponents();
            savedContent = ReportJson.ContentKey(draft);
            RestoreSessionDraft();
            RegisterInputChanges();
            initialized = true;
            editor.Enabled = true;
            RefreshLayoutState();
            Message("Ready. Add components on the left, configure properties/data binding on the right, then generate PDF at the bottom left. UTC example: 2026-11-01T00:00:00Z");
            Log.Info(nameof(ReportBuilderEditorLogic), "PanelTest/ReportEditor selectors initialized.");
            monitor = new PeriodicTask(() => { UpdateFieldPreview(); RefreshPdfJobs(); RefreshLayoutState(); }, 500, LogicObject);
            monitor.Start();
        }
        catch (Exception exception)
        {
            initialized = true;
            editor.Enabled = false;
            Error(exception);
        }
    }

    [ExportMethod]
    public void NewReport() => Run(() => ConfirmUnsaved(ResetDraft));

    private void ResetDraft()
    {
        draft = new ReportDefinition();
        selectedInstanceId = Guid.Empty;
        BeginContext();
        SetText("ReportName", draft.Name);
        RefreshComponents();
        savedContent = ReportJson.ContentKey(draft);
        CaptureInputs();
        Message("New report draft; not saved yet.");
    }

    [ExportMethod]
    public void OpenReport() => Run(() =>
    {
        string id = Selected("SavedReports");
        ReportDefinition.Require(!string.IsNullOrEmpty(id), "Select a saved report.");
        ConfirmUnsaved(() =>
        {
            draft = Service.List().Single(d => d.ReportId.ToString("N") == id);
            BeginContext();
            selectedInstanceId = draft.Components.FirstOrDefault()?.InstanceId ?? Guid.Empty;
            SetText("ReportName", draft.Name);
            savedContent = ReportJson.ContentKey(draft);
            RefreshComponents();
            CaptureInputs();
            Message("Opened revision " + draft.Revision + ". Click Generate PDF to view the report.");
        });
    });

    [ExportMethod]
    public void SaveReport() => Save(false);

    [ExportMethod]
    public void SaveAsReport() => Save(true);

    private void Save(bool copy, Action continuation = null) => Run(() =>
    {
        CommitEditors();
        var snapshot = ReportJson.Clone(draft);
        if (copy)
        {
            snapshot.ReportId = Guid.NewGuid();
            snapshot.Revision = 0;
            foreach (var c in snapshot.Components)
                c.InstanceId = Guid.NewGuid();
        }
        Guid context = editorContext;
        Work(() =>
        {
            var saved = Service.Save(snapshot);
            if (context != editorContext)
                return;
            draft = saved;
            savedContent = ReportJson.ContentKey(draft);
            if (stopped)
            {
                PreserveSessionDraft();
                return;
            }
            if (copy)
            {
                BeginContext();
                selectedInstanceId = draft.Components.FirstOrDefault()?.InstanceId ?? Guid.Empty;
            }
            RefreshReportList();
            RefreshComponents();
            CaptureInputs();
            Message("Saved revision " + saved.Revision + ". Runtime nodes are under Reports/GeneratedReports.");
            continuation?.Invoke();
        });
    });

    private void MoveComponent(int direction) => Run(() =>
    {
        RequireComponent();
        CommitEditors();
        var region = draft.Components.Where(c => c.Region == component.Region).ToList();
        int index = region.IndexOf(component), next = index + direction;
        ReportDefinition.Require(next >= 0 && next < region.Count, "The component is already at the region boundary.");
        int a = draft.Components.IndexOf(component), b = draft.Components.IndexOf(region[next]);
        (draft.Components[a], draft.Components[b]) = (draft.Components[b], draft.Components[a]);
        RefreshComponents(component.InstanceId.ToString("N"));
    });

    private ReportFieldDefinition ReadFieldEditor()
    {
        var mode = Enum.Parse<ReportValueMode>(Selected("Mode"));
        string text = Value("FieldText");
        if (field.Mode == ReportValueMode.Inherit && mode == fieldDescriptor.ResolveMode(field.Mode)
            && text == fieldDescriptor.Text)
            mode = ReportValueMode.Inherit;
        if (mode == ReportValueMode.Inherit && text != (field.Mode == ReportValueMode.Inherit ? fieldDescriptor.Text : field.Text))
            mode = ReportValueMode.StaticText;
        var resolvedMode = fieldDescriptor.ResolveMode(mode);
        string font = Value("FieldFont");
        return new ReportFieldDefinition
        {
            Path = field.Path,
            Mode = mode,
            Text = text,
            SourceKey = resolvedMode == ReportValueMode.ModelValue ? Selected("ModelSource") : field.SourceKey,
            SourceField = resolvedMode == ReportValueMode.DatabaseScalar ? Selected("DbValueSource") : field.SourceField,
            ArrayIndex = resolvedMode == ReportValueMode.ModelValue ? Integer("ArrayIndex") : -1,
            Format = Value("FieldFormat"),
            Unit = Value("FieldUnit"),
            FontSize = string.IsNullOrWhiteSpace(font) ? null : Number("FieldFont")
        };
    }

    [ExportMethod]
    public void AddColumn() => Run(() =>
    {
        RequireComponent();
        ReportDefinition.Require(Service.Catalog.Resolve(component).IsTable, "Select a body table template before adding columns.");
        string source = Selected("ColumnField");
        ReportDefinition.Require(!string.IsNullOrEmpty(source), "Select a database field.");
        CommitEditors(preserveColumnSource: true);
        var added = new ReportColumnDefinition { SourceField = source, Title = source };
        component.Table.Columns.Add(added);
        RefreshColumns(added.ColumnId.ToString("N"));
    });

    [ExportMethod]
    public void RemoveColumn() => Run(() =>
    {
        ReportDefinition.Require(column != null, "Select a column to remove.");
        Guid id = column.ColumnId;
        ShowConfirmation("Remove this column? Its uncommitted input will be discarded.", () =>
        {
            var previous = column;
            column = null;
            try { CommitEditors(); }
            catch { column = previous; throw; }
            component.Table.Columns.RemoveAll(c => c.ColumnId == id);
            RefreshColumns();
            CaptureInputs();
            RefreshInspector();
        }, false, "Remove Column");
    });

    [ExportMethod]
    public void ColumnUp() => MoveColumn(-1);

    [ExportMethod]
    public void ColumnDown() => MoveColumn(1);

    private void MoveColumn(int direction) => Run(() =>
    {
        ReportDefinition.Require(column != null, "Select a column to reorder.");
        CommitEditors();
        var columns = component.Table.Columns;
        int index = columns.IndexOf(column), next = index + direction;
        ReportDefinition.Require(next >= 0 && next < columns.Count, "The column is already at the boundary.");
        (columns[index], columns[next]) = (columns[next], columns[index]);
        RefreshColumns(column.ColumnId.ToString("N"));
    });

    [ExportMethod]
    public void GeneratePdf() => Run(SubmitPdf);

    private void RefreshSources()
    {
        Bind("ModelSource", new[] { ("", "Select a variable") }.Concat(Service.Catalog.ModelSources().Select(s => (s.Key, s.Path))), "");
        var sources = Service.Catalog.DataSources();
        var preferred = sources.FirstOrDefault(source => ReportTemplateCatalog.StableId(source) == Service.Catalog.DefaultSourceId
            && source.Tables.Any()) ?? sources.FirstOrDefault(source => source.Tables.Any()) ?? sources.First();
        Bind("DataSource", sources.Select(source => (ReportTemplateCatalog.StableId(source), source.BrowseName)),
            ReportTemplateCatalog.StableId(preferred));
        RefreshTables();
    }

    private void RefreshTables(string selected = "")
    {
        var store = Service.Catalog.ResolveStore(Selected("DataSource"));
        Bind("Table", store.Tables.Select(table => (table.BrowseName, table.BrowseName)), selected);
        RefreshDbFields();
    }

    private void ChangeDatabaseBinding(bool sourceChanged)
    {
        string control = sourceChanged ? "DataSource" : "Table";
        string next = Selected(control);
        string previous = selectionKeys.TryGetValue(control, out string value) ? value : "";
        Select(control, previous);
        if (next == previous)
            return;
        if (sourceChanged)
            ReportDefinition.Require(Service.Catalog.ResolveStore(next).Tables.Any(),
                "The selected Store has no available tables.");
        CommitEditors(true);
        Action apply = () =>
        {
            if (component?.Table != null)
                component.Table.Columns.Clear();
            column = null;
            Select(control, next);
            if (sourceChanged)
                RefreshTables();
            else
                RefreshDbFields();
            if (component?.Table != null)
            {
                component.Table.SourceId = Selected("DataSource");
                component.Table.TableName = Selected("Table");
                component.Table.TimeColumn = Selected("TimeColumn");
            }
            LoadField();
            RefreshColumns();
            CaptureInputs();
            RefreshInspector();
        };
        if (component?.Table != null && (component.Table.Columns.Count > 0
            || component.Fields.Any(item => !string.IsNullOrEmpty(item.SourceField))))
            ShowConfirmation("Switching Store or table clears table columns and changes database field sources. Check field mappings.",
                apply, false, "Switch");
        else
            apply();
    }

    private void RefreshReportList()
    {
        var reports = Service.List();
        Bind("SavedReports", new[] { ("", "Select a report") }.Concat(reports.Select(d => (d.ReportId.ToString("N"),
            d.Name + " [" + d.ReportId.ToString("N").Substring(0, 8) + "; r" + d.Revision + "]"))),
            reports.Any(d => d.ReportId == draft.ReportId) ? draft.ReportId.ToString("N") : "");
    }

    private void RefreshTemplates()
    {
        var templates = Service.Catalog.Templates();
        foreach (var region in Enum.GetValues<ReportRegion>())
        {
            var items = templates.Where(t => t.Region == region)
                .Select(t => (t.Key, t.Name + (t.Error == null ? "" : " (configuration incomplete)"))).ToList();
            if (region == ReportRegion.Sections)
                items.Add((PageBreakKey, "Page Break (built-in)"));
            Bind(region + "Template", items, "");
        }
    }

    private void RefreshComponents(string selected = "")
    {
        Guid previousInstance = component?.InstanceId ?? Guid.Empty;
        string previousField = field?.Path;
        string previousColumn = column?.ColumnId.ToString("N");
        component = null;
        field = null;
        fieldDescriptor = null;
        column = null;
        if (!string.IsNullOrEmpty(selected))
            selectedInstanceId = Guid.ParseExact(selected, "N");
        DrawComponentLists();
        LoadComponent();
        if (previousInstance == selectedInstanceId && component != null)
        {
            if (!string.IsNullOrEmpty(previousField))
            {
                Select("Field", previousField);
                LoadField();
            }
            if (!string.IsNullOrEmpty(previousColumn) && component.Table?.Columns.Any(c => c.ColumnId.ToString("N") == previousColumn) == true)
            {
                Select("Column", previousColumn);
                LoadColumn();
            }
            CaptureInputs();
            RefreshInspector();
        }
    }

    private void LoadComponent()
    {
        component = draft.Components.SingleOrDefault(c => c.InstanceId == selectedInstanceId);
        field = null;
        column = null;
        SetText("ComponentWidth", component?.Width?.ToString(CultureInfo.InvariantCulture) ?? "");
        SetText("ComponentHeight", component?.Height?.ToString(CultureInfo.InvariantCulture) ?? "");
        SetText("ComponentSpacingBefore", (component?.SpacingBefore ?? 0).ToString(CultureInfo.InvariantCulture));
        SetText("ComponentSpacingAfter", (component?.SpacingAfter ?? 0).ToString(CultureInfo.InvariantCulture));
        var descriptors = component == null || component.Kind == ReportComponentKind.PageBreak
            ? new List<ReportFieldDescriptor>() : Service.Catalog.Resolve(component).Fields;
        Bind("Field", descriptors.Select(f => (f.Path, f.EditorName + (f.Required ? " *" : ""))), "");
        if (component?.Table != null)
        {
            Select("DataSource", string.IsNullOrEmpty(component.Table.SourceId)
                ? Service.Catalog.DefaultSourceId : component.Table.SourceId);
            RefreshTables(component.Table.TableName);
            Select("TimeColumn", component.Table.TimeColumn);
            SetText("FromUtc", component.Table.FromUtc?.ToString("O") ?? "");
            SetText("ToUtc", component.Table.ToUtc?.ToString("O") ?? "");
            SetText("MaxRows", component.Table.MaxRows.ToString(CultureInfo.InvariantCulture));
            SetChecked("Descending", component.Table.Descending);
        }
        else
        {
            SetText("FromUtc", "");
            SetText("ToUtc", "");
            SetText("MaxRows", "10");
            SetChecked("Descending", false);
        }
        LoadField();
        RefreshColumns();
        CaptureInputs();
        RefreshInspector();
    }

    private void LoadField()
    {
        field = component?.Fields.SingleOrDefault(f => f.Path == Selected("Field"));
        fieldDescriptor = field == null ? null : Service.Catalog.Resolve(component).Fields.Single(f => f.Path == field.Path);
        if (field == null)
        {
            SetText("FieldText", "");
            Bind("Mode", Enumerable.Empty<(string, string)>(), "");
            ((Label)controls["FieldPreview"]).Text = "Add a component and select a field.";
            return;
        }
        var selectedMode = fieldDescriptor.ParameterPath != null ? fieldDescriptor.ResolveMode(field.Mode) : field.Mode;
        Bind("Mode", fieldDescriptor.AllowedModes.Select(m => (m.ToString(), ModeName(m))), selectedMode.ToString());
        SetText("FieldText", field.Mode == ReportValueMode.Inherit ? fieldDescriptor.Text : field.Text);
        Select("ModelSource", field.SourceKey);
        Select("DbValueSource", field.SourceField);
        SetText("ArrayIndex", field.ArrayIndex.ToString(CultureInfo.InvariantCulture));
        SetText("FieldFormat", field.Format);
        SetText("FieldUnit", field.Unit);
        SetText("FieldFont", field.FontSize?.ToString(CultureInfo.InvariantCulture) ?? "");
        UpdateFieldControls();
    }

    private static string ModeName(ReportValueMode mode) => mode switch
    {
        ReportValueMode.Inherit => "Template Default",
        ReportValueMode.StaticText => "Static Text",
        ReportValueMode.ModelValue => "Current Model Value",
        ReportValueMode.DatabaseScalar => "Latest Database Value",
        ReportValueMode.PageNumber => "Page Number",
        ReportValueMode.PageCount => "Page Count",
        ReportValueMode.PrintDateTime => "Print Date/Time",
        _ => throw new InvalidOperationException("Unsupported field mode.")
    };

    private void UpdateFieldControls()
    {
        if (fieldDescriptor == null)
            return;
        var mode = fieldDescriptor.ResolveMode(Enum.Parse<ReportValueMode>(Selected("Mode")));
        bool literal = mode == ReportValueMode.StaticText || mode == ReportValueMode.Inherit;
        controls["Mode"].Enabled = fieldDescriptor.AllowedModes.Count > 1;
        EditorRow("FieldTextRow").Visible = literal;
        EditorRow("ModelSourceRow").Visible = mode == ReportValueMode.ModelValue;
        EditorRow("ArrayIndexRow").Visible = mode == ReportValueMode.ModelValue;
        EditorRow("DbValueSourceRow").Visible = mode == ReportValueMode.DatabaseScalar;
        EditorRow("FieldFormatRow").Visible = !literal;
        EditorRow("FieldUnitRow").Visible = !literal;
        UpdateFieldPreview();
    }

    private void UpdateFieldPreview()
    {
        if (busy || stopped || field == null || fieldDescriptor == null)
            return;
        string preview;
        try
        {
            preview = Service.PreviewField(component, ReadFieldEditor());
        }
        catch (Exception exception) when (exception is InvalidOperationException || exception is FormatException)
        {
            preview = "Configuration required: " + exception.Message;
        }
        var label = (Label)controls["FieldPreview"];
        if (label.Text != preview)
            label.Text = preview;
    }

    private void RefreshDbFields()
    {
        string table = Selected("Table");
        var fields = string.IsNullOrEmpty(table) ? new List<string>() : Service.Catalog.Columns(Selected("DataSource"), table);
        bool timeRequired = component?.Kind == ReportComponentKind.Template && Service.Catalog.Resolve(component).IsTable;
        Bind("TimeColumn", new[] { ("", timeRequired ? "Select a time field" : "No time sorting") }.Concat(fields.Select(f => (f, f))),
            fields.Contains("Timestamp") ? "Timestamp" : "");
        var missing = (component?.Fields ?? new List<ReportFieldDefinition>()).Select(item => item.SourceField)
            .Where(name => !string.IsNullOrEmpty(name) && !fields.Contains(name)).Distinct(StringComparer.Ordinal);
        Bind("DbValueSource", new[] { ("", "Select a field") }.Concat(fields.Select(f => (f, f)))
            .Concat(missing.Select(name => (name, "Missing field: " + name))), field?.SourceField ?? "");
        Bind("ColumnField", fields.Select(f => (f, f)), column?.SourceField ?? "");
    }

    private void RefreshColumns(string selected = "")
    {
        column = null;
        Bind("Column", component?.Table?.Columns.Select((c, i) => (c.ColumnId.ToString("N"),
            (i + 1) + ". " + c.Title + " → " + c.SourceField)) ?? Enumerable.Empty<(string, string)>(), selected);
        LoadColumn();
        CaptureInputs();
        RefreshInspector();
    }

    private void LoadColumn()
    {
        column = component?.Table?.Columns.SingleOrDefault(c => c.ColumnId.ToString("N") == Selected("Column"));
        if (column == null)
        {
            SetText("ColumnTitle", "");
            SetText("ColumnFormat", "");
            SetText("ColumnUnit", "");
            SetText("ColumnWidth", "40");
            SetChecked("ColumnVisible", true);
            return;
        }
        Select("ColumnField", column.SourceField);
        SetText("ColumnTitle", column.Title);
        SetText("ColumnFormat", column.Format);
        SetText("ColumnUnit", column.Unit);
        SetText("ColumnWidth", column.Width.ToString(CultureInfo.InvariantCulture));
        SetChecked("ColumnVisible", column.Visible);
    }

    private static readonly HashSet<string> ControlNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "ReportName", "SavedReports", "HeaderTemplate", "SectionsTemplate", "FooterTemplate", "Field", "Mode", "FieldText",
        "ModelSource", "ArrayIndex", "DbValueSource", "FieldFormat", "FieldUnit", "FieldFont", "FieldPreview",
        "ComponentWidth", "ComponentHeight",
        "ComponentSpacingBefore", "ComponentSpacingAfter",
        "DataSource", "Table", "TimeColumn", "FromUtc", "ToUtc", "MaxRows", "Descending",
        "Column", "ColumnField", "ColumnTitle", "ColumnFormat", "ColumnUnit", "ColumnWidth", "ColumnVisible",
        "New", "Open", "Save", "SaveAs", "Delete", "AddHeader", "AddSections", "AddFooter",
        "AddColumn", "RemoveColumn", "ColumnUp", "ColumnDown", "Generate",
        "PropertyTab", "BindingTab", "DiscardInput", "ConfirmSave", "ConfirmDiscard", "ConfirmCancel",
        "PdfInfo", "EmptyState", "SelectedComponent", "ConfirmationMessage"
    };

    private void RegisterControls(IUANode parent)
    {
        foreach (var item in parent.Children.OfType<Item>())
        {
            if (ControlNames.Contains(item.BrowseName))
                controls.Add(item.BrowseName, item);
            RegisterControls(item);
        }
    }

    private void WireCommands()
    {
        var commands = new (string Name, Action Action)[]
        {
            ("New", NewReport), ("Open", OpenReport), ("Save", SaveReport), ("SaveAs", SaveAsReport),
            ("Delete", DeleteReport), ("AddHeader", AddHeader), ("AddSections", AddSections), ("AddFooter", AddFooter),
            ("AddColumn", AddColumn), ("RemoveColumn", RemoveColumn),
            ("ColumnUp", ColumnUp), ("ColumnDown", ColumnDown), ("Generate", GeneratePdf),
            ("PropertyTab", ShowProperties), ("BindingTab", ShowBindings), ("DiscardInput", DiscardInput),
            ("ConfirmSave", ConfirmSave), ("ConfirmDiscard", ConfirmDiscard), ("ConfirmCancel", ConfirmCancel)
        };
        foreach (var command in commands)
        {
            var button = controls[command.Name] as Button
                ?? throw new InvalidOperationException("The command control must be a Button: " + command.Name);
            EventHandler<UAEventArgs> handler = (_, e) =>
            {
                if (e.EventType.IsSubTypeOf(FTOptix.UI.ObjectTypes.MouseClickEvent))
                    command.Action();
            };
            button.UAEvent += handler;
            unsubscribe.Add(() => button.UAEvent -= handler);
        }
    }

    private void Bind(string name, IEnumerable<(string Key, string Label)> items, string selected)
    {
        var combo = (ComboBox)controls[name];
        var model = InformationModel.MakeObject(name + "_" + Guid.NewGuid().ToString("N"));
        LogicObject.Add(model);
        int index = 0;
        foreach (var item in items)
        {
            var option = InformationModel.MakeObject("Option" + (index++).ToString("D4"));
            var label = InformationModel.MakeVariable("Label", OpcUa.DataTypes.LocalizedText);
            label.Value = new LocalizedText(item.Label, "en-US");
            var key = InformationModel.MakeVariable("Key", OpcUa.DataTypes.String);
            key.Value = item.Key;
            option.Add(label);
            option.Add(key);
            model.Add(option);
        }
        bool previousLoading = loading;
        loading = true;
        try
        {
            combo.Model = model.NodeId;
            if (options.TryGetValue(name, out var previous))
                previous.Delete();
            options[name] = model;
            Select(name, selected);
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void Select(string name, string key)
    {
        if (!options.TryGetValue(name, out var model))
            return;
        var item = model.Children.OfType<IUAObject>().FirstOrDefault(o => ReportTemplateCatalog.Text(o.GetVariable("Key")) == key);
        if (item == null && string.IsNullOrEmpty(key))
            item = model.Children.OfType<IUAObject>().FirstOrDefault();
        ReportDefinition.Require(item != null || string.IsNullOrEmpty(key), "The saved selection is no longer available. Reconfigure " + name + ": " + key);
        bool previousLoading = loading;
        loading = true;
        try
        {
            ((ComboBox)controls[name]).SelectedItem = item?.NodeId ?? NodeId.Empty;
            selectionKeys[name] = item == null ? "" : ReportTemplateCatalog.Text(item.GetVariable("Key"));
        }
        finally { loading = previousLoading; }
    }

    private string Selected(string name)
    {
        var combo = (ComboBox)controls[name];
        var selected = InformationModel.Get(combo.SelectedItem) ?? InformationModel.Get(combo.UISelectedItem);
        return selected?.GetVariable("Key") == null ? "" : ReportTemplateCatalog.Text(selected.GetVariable("Key"));
    }

    private void OnSelection(string name, Action action)
    {
        var combo = (ComboBox)controls[name];
        EventHandler<UAEventArgs> handler = (_, e) =>
        {
            if (!loading && e.EventType.BrowseName == "UserSelectionChanged")
                Run(() =>
                {
                    string previous = selectionKeys.TryGetValue(name, out var value) ? value : "";
                    try { action(); selectionKeys[name] = Selected(name); }
                    catch { Select(name, previous); throw; }
                });
        };
        combo.UAEvent += handler;
        unsubscribe.Add(() => combo.UAEvent -= handler);
    }

    private string Value(string name) => ((TextBox)controls[name]).Text;
    private void SetText(string name, string value)
    {
        bool previous = loading;
        loading = true;
        try { ((TextBox)controls[name]).Text = value; }
        finally { loading = previous; }
    }
    private bool Checked(string name) => ((CheckBox)controls[name]).Checked;
    private void SetChecked(string name, bool value)
    {
        bool previous = loading;
        loading = true;
        try { ((CheckBox)controls[name]).Checked = value; }
        finally { loading = previous; }
    }
    private int Integer(string name) => int.TryParse(Value(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
        ? value : throw new InvalidOperationException("Invalid integer: " + name);
    private double Number(string name) => double.TryParse(Value(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value) ? value : throw new InvalidOperationException("Invalid number: " + name);
    private static DateTimeOffset? ParseUtc(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        ReportDefinition.Require(text.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _),
            "UTC time must use ISO format and end with Z.");
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
    }

    private bool HasEdits() => pendingInputs.Count > 0 || ReportJson.ContentKey(draft) != savedContent;
    private void RequireComponent() => ReportDefinition.Require(component != null, "Add and select a component first.");
    private void Run(Action action)
    {
        if (busy || stopped || !initialized)
        {
            Message("A background operation is in progress. Please wait.");
            return;
        }
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Error(exception);
        }
    }

    private void Work(Action action)
    {
        busy = true;
        editor.Enabled = false;
        work?.Dispose();
        work = new LongRunningTask(() =>
        {
            try { action(); }
            catch (Exception exception) { Error(exception); }
            finally
            {
                if (!stopped)
                    editor.Enabled = true;
                busy = false;
            }
        }, LogicObject);
        work.Start();
    }

    private void Message(string text)
    {
        if (!stopped && status != null)
            status.Text = text;
    }

    private void Error(Exception exception)
    {
        Log.Error(nameof(ReportBuilderEditorLogic), exception.ToString());
        Message("Error: " + exception.Message);
    }
}
