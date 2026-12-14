using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FTOptix.Core;
using FTOptix.CoreBase;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.Report;
using FTOptix.Store;
using ReportBuilderRuntime;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;

public class ReportGenerationLogic : BaseNetLogic
{
    public sealed class Job
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string State { get; internal set; } = "Queued";
        public string Message { get; internal set; } = "";
        public string Output { get; internal set; } = "";
        internal ReportDefinition Definition;
        internal Report Report;
        internal Guid OperationId;
        internal (Guid Id, GeneratePdfCompletedResult Result)? EarlyCompletion;
        internal DateTime Started;
        internal EventHandler<GeneratePdfCompletedEvent> Handler;
        internal string Warning = "";
    }

    private readonly object gate = new object();
    private readonly Dictionary<Guid, ReportDefinition> definitions = new Dictionary<Guid, ReportDefinition>();
    private readonly Dictionary<Guid, Job> jobs = new Dictionary<Guid, Job>();
    private readonly Queue<Job> queue = new Queue<Job>();
    private readonly Queue<Guid> completedJobs = new Queue<Guid>();
    private const int CompletedJobLimit = 100;
    private ReportDefinitionRepository repository;
    private IUAObject savedReports;
    private IUAObject renderJobs;
    private LongRunningTask startup;
    private PeriodicTask pump;
    private LongRunningTask worker;
    private Job active;
    private volatile bool ready;
    private volatile bool stopping;
    public static ReportGenerationLogic Current { get; private set; }
    public bool IsReady => ready;
    public ReportTemplateCatalog Catalog { get; private set; }

    public override void Start()
    {
        stopping = false;
        Log.Info(nameof(ReportGenerationLogic), "Starting report service.");
        Current = this;
        SetServiceStatus("Initializing");
        startup = new LongRunningTask(Initialize, LogicObject);
        startup.Start();
    }

    private void Initialize()
    {
        try
        {
            Catalog = new ReportTemplateCatalog(Pointer<IUAObject>("Templates"), Pointer<IUAObject>("ModelRoot"), Pointer<Store>("Store"), ReadDataSources);
            Catalog.DataSources();
            repository = new ReportDefinitionRepository(DirectoryUri("Definitions").Uri);
            var reports = Project.Current.GetObject("Reports");
            savedReports = EnsureFolder(reports, "GeneratedReports");
            renderJobs = EnsureFolder(LogicObject, "RenderJobs");
            int invalid = 0;
            foreach (var definition in repository.LoadAll((file, exception) =>
            {
                invalid++;
                Log.Error(nameof(ReportGenerationLogic), "Cannot load " + file + ": " + exception);
            }))
            {
                if (stopping)
                    return;
                try
                {
                    bool migrateSources = definition.Components.Any(c => c.Table != null && string.IsNullOrEmpty(c.Table.SourceId));
                    Validate(definition);
                    var restored = migrateSources ? repository.Save(definition) : definition;
                    savedReports.Add(BuildReport(restored, "Report_" + restored.ReportId.ToString("N"), false));
                    lock (gate)
                        definitions.Add(restored.ReportId, restored);
                }
                catch (Exception exception)
                {
                    invalid++;
                    Log.Error(nameof(ReportGenerationLogic), "Cannot rebuild " + definition.Name + ": " + exception);
                }
            }
            lock (gate)
            {
                if (stopping)
                    return;
                ready = true;
                SetServiceStatus(invalid == 0 ? "Ready" : "Ready; " + invalid + " definition(s) require repair. See Runtime log.");
                Log.Info(nameof(ReportGenerationLogic), "Report service ready; restored " + definitions.Count + " definitions.");
                pump = new PeriodicTask(Pump, 250, LogicObject);
                pump.Start();
            }
        }
        catch (Exception exception)
        {
            if (!stopping)
                SetServiceStatus("Initialization failed: " + exception.Message);
            Log.Error(nameof(ReportGenerationLogic), exception.ToString());
        }
    }

    public override void Stop()
    {
        lock (gate)
        {
            stopping = true;
            ready = false;
        }
        startup?.Dispose();
        pump?.Dispose();
        worker?.Dispose();
        lock (gate)
        {
            if (active?.Report != null && active.Handler != null)
                active.Report.OnGeneratePdfCompleted -= active.Handler;
            active = null;
            queue.Clear();
            completedJobs.Clear();
            jobs.Clear();
        }
        if (Current == this)
            Current = null;
    }

    public IReadOnlyList<ReportDefinition> List()
    {
        RequireReady();
        lock (gate)
            return definitions.Values.OrderBy(d => d.Name, StringComparer.Ordinal).Select(ReportJson.Clone).ToList();
    }

    public ReportDefinition Save(ReportDefinition definition)
    {
        RequireReady();
        Validate(definition);
        var replacement = BuildReport(definition, "Report_" + definition.ReportId.ToString("N"), false);
        try
        {
            lock (gate)
            {
                var saved = repository.Save(definition);
                savedReports.Get(replacement.BrowseName)?.Delete();
                savedReports.Add(replacement);
                definitions[saved.ReportId] = saved;
                Log.Info(nameof(ReportGenerationLogic), "Saved " + saved.Name + " revision " + saved.Revision);
                return ReportJson.Clone(saved);
            }
        }
        catch
        {
            if (replacement.Owner == null)
                replacement.Delete();
            throw;
        }
    }

    public Guid Generate(ReportDefinition definition)
    {
        RequireReady();
        Validate(definition);
        definition.ValidateForGeneration();
        lock (gate)
        {
            RequireReady();
            ReportDefinition.Require(queue.Count < 10, "The generation queue is full. Wait for earlier jobs.");
            var job = new Job { Definition = ReportJson.Clone(definition) };
            jobs.Add(job.Id, job);
            queue.Enqueue(job);
            return job.Id;
        }
    }

    public (string State, string Message, string Output, bool IsPartial) Result(Guid id)
    {
        lock (gate)
        {
            ReportDefinition.Require(jobs.TryGetValue(id, out var job), "The generation job no longer exists.");
            return (job.State, job.Message, job.Output, !string.IsNullOrEmpty(job.Warning));
        }
    }

    public void Delete(Guid reportId, int expectedRevision)
    {
        RequireReady();
        lock (gate)
        {
            ReportDefinition.Require(definitions.TryGetValue(reportId, out var definition), "The report was deleted. Reopen the report list.");
            ReportDefinition.Require(definition.Revision == expectedRevision, "The report changed. Reopen it before deleting.");
            ReportDefinition.Require(active?.Definition?.ReportId != reportId
                && !queue.Any(j => j.Definition.ReportId == reportId), "This report has a pending generation task. Wait before deleting.");
            repository.Delete(reportId, expectedRevision);
            definitions.Remove(reportId);
            try
            {
                savedReports.Get("Report_" + reportId.ToString("N"))?.Delete();
            }
            catch (Exception exception)
            {
                Log.Error(nameof(ReportGenerationLogic), "Definition deleted; node cleanup failed. Report=" + reportId + " " + exception);
                throw new InvalidOperationException("The definition was deleted, but its Runtime node could not be removed. Check the Runtime log.", exception);
            }
            Log.Info(nameof(ReportGenerationLogic), "Deleted report definition " + reportId + "; historical PDFs retained.");
        }
    }

    public void Validate(ReportDefinition definition)
    {
        definition.ValidateShape();
        foreach (var component in definition.Components)
        {
            if (component.Kind == ReportComponentKind.PageBreak)
                continue;
            var template = Catalog.Resolve(component);
            if (template.IsTable)
            {
                ReportDefinition.Require(component.Table != null && component.Table.Columns.Any(c => c.Visible),
                    "Map at least one visible table column.");
                ReportDefinition.Require(!string.IsNullOrEmpty(component.Table.TimeColumn),
                    "Select a time field before exporting time-ordered table rows.");
            }
            if (component.Table != null)
            {
                var store = Catalog.ResolveStore(component.Table.SourceId);
                component.Table.SourceId = ReportTemplateCatalog.StableId(store);
                var columns = Catalog.Columns(component.Table.SourceId, component.Table.TableName);
                foreach (string field in component.Table.Columns.Select(c => c.SourceField)
                    .Concat(component.Fields.Where(f => f.Mode == ReportValueMode.DatabaseScalar).Select(f => f.SourceField)))
                    ReportDefinition.Require(columns.Contains(field), "The database field no longer exists: " + field);
                if (!string.IsNullOrEmpty(component.Table.TimeColumn))
                    ReportDefinition.Require(columns.Contains(component.Table.TimeColumn), "The time column no longer exists.");
                ReportDefinition.Require(component.Table.Columns.Where(c => c.Visible).Sum(c => c.Width) <= (component.Width ?? 190),
                    "Visible table columns exceed the component width.");
            }
            foreach (var field in component.Fields)
            {
                var descriptor = template.Fields.Single(f => f.Path == field.Path);
                var mode = descriptor.ResolveMode(field.Mode);
                if (mode == ReportValueMode.ModelValue)
                    Catalog.ReadModelValue(field, descriptor);
                else if (mode == ReportValueMode.StaticText || mode == ReportValueMode.Inherit)
                    descriptor.ValidateValue(field.Mode == ReportValueMode.Inherit ? descriptor.Text : field.Text);
                else if (mode == ReportValueMode.DatabaseScalar)
                    ReportDefinition.Require(component.Table != null && !string.IsNullOrEmpty(field.SourceField),
                        descriptor.EditorName + ": select a database table and field.");
            }
        }
    }

    public string PreviewField(ReportComponentDefinition component, ReportFieldDefinition field)
    {
        var descriptor = Catalog.Resolve(component).Fields.Single(f => f.Path == field.Path);
        var mode = descriptor.ResolveMode(field.Mode);
        if (mode == ReportValueMode.DatabaseScalar)
            return "Database values will be read during generation.";
        if (mode == ReportValueMode.PageNumber || mode == ReportValueMode.PageCount || mode == ReportValueMode.PrintDateTime)
            return "Automatically generated by the current report.";
        object value = mode == ReportValueMode.ModelValue ? Catalog.ReadModelValue(field, descriptor)
            : field.Mode == ReportValueMode.Inherit ? descriptor.Text : field.Text;
        descriptor.ValidateValue(value);
        return ReportJson.FormatValue(value, field.Format, field.Unit, CultureInfo.GetCultureInfo("en-US"));
    }

    private void Pump()
    {
        LongRunningTask previous;
        Job job;
        lock (gate)
        {
            if (stopping || !ready)
                return;
            if (active != null)
            {
                if (active.State == "Generating" && DateTime.UtcNow - active.Started > TimeSpan.FromMinutes(2))
                {
                    active.State = "ResultUnknown";
                    active.Message = "Generation exceeded 120 seconds. The native task is not cancelled; the queue waits for its completion.";
                    Log.Error(nameof(ReportGenerationLogic), active.Message + " Job=" + active.Id);
                }
                return;
            }
            if (queue.Count == 0)
                return;
            active = queue.Dequeue();
            active.State = "Preparing";
            previous = worker;
            worker = null;
            job = active;
        }
        previous?.Dispose();
        lock (gate)
        {
            if (stopping)
                return;
            worker = new LongRunningTask(() => RunJob(job), LogicObject);
            worker.Start();
        }
    }

    private void RunJob(Job job)
    {
        try
        {
            var warnings = new List<string>();
            job.Report = BuildReport(job.Definition, "Job_" + job.Id.ToString("N"), true, warnings);
            renderJobs.Add(job.Report);
            var output = DirectoryUri("Output/" + job.Definition.ReportId.ToString("N") + "_" + job.Id.ToString("N") + ".pdf");
            Directory.CreateDirectory(Path.GetDirectoryName(output.Uri));
            job.Handler = (_, arguments) => Completion(job, arguments.OperationId, arguments.Result);
            job.Report.OnGeneratePdfCompleted += job.Handler;
            lock (gate)
            {
                job.Warning = string.Join("\n", warnings);
                job.Message = job.Warning;
                job.State = "Generating";
                job.Started = DateTime.UtcNow;
                job.Output = output.Uri;
            }
            job.Report.GeneratePdf(output, job.Definition.LocaleId, out Guid operationId);
            (Guid Id, GeneratePdfCompletedResult Result)? early;
            lock (gate)
            {
                job.OperationId = operationId;
                early = job.EarlyCompletion;
                job.EarlyCompletion = null;
            }
            if (early.HasValue)
                Completion(job, early.Value.Id, early.Value.Result);
        }
        catch (Exception exception)
        {
            Finish(job, exception);
        }
    }

    private void Completion(Job job, Guid id, GeneratePdfCompletedResult result)
    {
        lock (gate)
        {
            if (stopping || active != job)
                return;
            if (job.OperationId == Guid.Empty)
            {
                job.EarlyCompletion = (id, result);
                return;
            }
        }
        try
        {
            ReportDefinition.Require(id == job.OperationId, "Unexpected PDF completion OperationId.");
            ReportDefinition.Require((int)result == 0, "GeneratePdf failed: " + result + " (" + (int)result + ").");
            using (var stream = File.Open(job.Output, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] signature = new byte[5];
                ReportDefinition.Require(stream.Read(signature, 0, signature.Length) == 5
                    && System.Text.Encoding.ASCII.GetString(signature) == "%PDF-", "The generated file is not a readable PDF.");
            }
            Finish(job, null);
        }
        catch (Exception exception)
        {
            Finish(job, exception);
        }
    }

    private void Finish(Job job, Exception failure)
    {
        lock (gate)
        {
            if (active != job)
                return;
            if (job.Report != null)
            {
                if (job.Handler != null)
                    job.Report.OnGeneratePdfCompleted -= job.Handler;
                try
                {
                    job.Report.Delete();
                }
                catch (Exception exception)
                {
                    failure = failure == null ? exception : new AggregateException(failure, exception);
                }
            }
            job.State = failure == null ? "Succeeded" : "Failed";
            job.Message = failure?.Message ?? ("PDF generated."
                + (string.IsNullOrEmpty(job.Warning) ? "" : "\n" + job.Warning));
            if (failure != null)
            {
                job.Output = "";
                Log.Error(nameof(ReportGenerationLogic), "Job=" + job.Id + " " + failure);
            }
            else
            {
                Log.Info(nameof(ReportGenerationLogic), "Job=" + job.Id + " PDF=" + job.Output);
                if (!string.IsNullOrEmpty(job.Warning))
                    Log.Warning(nameof(ReportGenerationLogic), "Job=" + job.Id + " " + job.Warning);
            }
            job.Definition = null;
            job.Report = null;
            job.Handler = null;
            job.EarlyCompletion = null;
            completedJobs.Enqueue(job.Id);
            while (completedJobs.Count > CompletedJobLimit)
                jobs.Remove(completedJobs.Dequeue());
            active = null;
        }
    }

    private static void ApplySectionContentSize(IUAObject section, float width, float height)
    {
        foreach (var item in section.Children.OfType<FTOptix.UI.Item>())
        {
            var horizontal = ReportLayout.ResolveAxis(width, item.Width, item.LeftMargin, item.RightMargin,
                (int)item.HorizontalAlignment);
            var vertical = ReportLayout.ResolveAxis(height, item.Height, item.TopMargin, item.BottomMargin,
                (int)item.VerticalAlignment);
            foreach (string property in new[] { "Width", "Height", "LeftMargin", "RightMargin", "TopMargin", "BottomMargin",
                "HorizontalAlignment", "VerticalAlignment" })
                item.GetVariable(property)?.ResetDynamicLink();
            item.HorizontalAlignment = (FTOptix.UI.HorizontalAlignment)0;
            item.VerticalAlignment = (FTOptix.UI.VerticalAlignment)0;
            item.LeftMargin = (float)horizontal.Start;
            item.RightMargin = 0;
            item.TopMargin = (float)vertical.Start;
            item.BottomMargin = 0;
            item.Width = (float)horizontal.Length;
            item.Height = (float)vertical.Length;
        }
    }

    private Report BuildReport(ReportDefinition definition, string name, bool readValues, ICollection<string> warnings = null)
    {
        var report = InformationModel.MakeObject<Report>(name);
        try
        {
            report.PageSize = (PageSize)2;
            report.PageWidth = 210;
            report.PageHeight = 297;
            report.LeftMargin = 10;
            report.RightMargin = 10;
            report.TopMargin = 5;
            report.BottomMargin = 5;
            report.StyleSheet = Pointer<FTOptix.UI.StyleSheet>("StyleSheet").NodeId;
            var header = report.Get<FTOptix.UI.Panel>("Header");
            var footer = report.Get<FTOptix.UI.Panel>("Footer");
            var sections = report.GetObject("Sections");
            var data = EnsureFolder((IUAObject)report, "ReportData");
            var partialWarnings = new List<string>();
            float headerHeight = 0, footerHeight = 0;
            foreach (var component in definition.Components)
            {
                if (component.Kind == ReportComponentKind.PageBreak)
                {
                    sections.Add(InformationModel.MakeObject<PageBreak>("PageBreak_" + component.InstanceId.ToString("N")));
                    continue;
                }
                var template = Catalog.Resolve(component);
                string instanceName = "Component_" + component.InstanceId.ToString("N");
                IUAObject instance = template.IsTable
                    ? InformationModel.MakeObject<DataGridSection>(instanceName, template.Type.NodeId)
                    : component.Region == ReportRegion.Sections
                        ? InformationModel.MakeObject<PanelSection>(instanceName, template.Type.NodeId)
                        : InformationModel.MakeObject<ReportPanel>(instanceName, template.Type.NodeId);
                var owner = component.Region == ReportRegion.Header ? (IUAObject)header
                    : component.Region == ReportRegion.Footer ? footer : sections;
                owner.Add(instance);
                var templateHeight = template.Type.GetVariable("Height")
                    ?? throw new InvalidOperationException("The template has no Height: " + template.Name);
                float height = component.Height.HasValue ? (float)component.Height.Value
                    : Convert.ToSingle(templateHeight.Value.Value, CultureInfo.InvariantCulture);
                ReportDefinition.Require(float.IsFinite(height) && height > 0 && height <= 277,
                    "The template requires a fixed positive height: " + template.Name);
                if (component.Width.HasValue)
                {
                    var widthVariable = instance.GetVariable("Width")
                        ?? throw new InvalidOperationException("The component has no Width: " + template.Name);
                    widthVariable.Value = (float)component.Width.Value;
                    var alignmentVariable = instance.GetVariable("HorizontalAlignment");
                    if (alignmentVariable != null)
                        alignmentVariable.Value = 0;
                }
                if (instance is ReportPanel panel)
                {
                    panel.Height = height;
                    panel.LeftMargin = 0;
                    panel.RightMargin = 0;
                    panel.Width = (float)(component.Width ?? 190);
                    panel.TopMargin = (component.Region == ReportRegion.Header ? headerHeight
                        : component.Region == ReportRegion.Footer ? footerHeight : 0) + (float)component.SpacingBefore;
                }
                else if (instance is PanelSection panelSection)
                {
                    panelSection.Height = height;
                    panelSection.TopMargin += (float)component.SpacingBefore;
                }
                else if (instance is DataGridSection tableSection)
                {
                    tableSection.Height = height;
                    tableSection.TopMargin += (float)component.SpacingBefore;
                }
                if (component.Region == ReportRegion.Sections && component.SpacingAfter > 0)
                {
                    var spacing = InformationModel.MakeObject<PanelSection>("SpacingAfter_" + component.InstanceId.ToString("N"));
                    spacing.Height = (float)component.SpacingAfter;
                    sections.Add(spacing);
                }
                if (instance is PanelSection && (component.Width.HasValue || component.Height.HasValue))
                    ApplySectionContentSize(instance, (float)(component.Width ?? 190), height);
                if (component.Region == ReportRegion.Header)
                    headerHeight += height + 2 + (float)(component.SpacingBefore + component.SpacingAfter);
                else if (component.Region == ReportRegion.Footer)
                    footerHeight += height + 2 + (float)(component.SpacingBefore + component.SpacingAfter);
                if (instance is DataGridSection grid)
                {
                    string warning = RenderTable(grid, component.Table, data, readValues);
                    if (warning != null)
                        partialWarnings.Add(warning);
                }
                ReportDefinition.Require(ReportTemplateCatalog.Labels(instance).Count() == template.Fields.Count,
                    "The instance omitted template labels.");
                foreach (var field in component.Fields)
                {
                    var descriptor = template.Fields.Single(f => f.Path == field.Path);
                    var label = instance.Get<ReportLabel>(descriptor.Path)
                        ?? throw new InvalidOperationException("The instance omitted Label: " + descriptor.Path);
                    label.FontFamily = "Microsoft YaHei UI";
                    if (field.FontSize.HasValue)
                        label.FontSize = (float)field.FontSize.Value;
                    var mode = descriptor.ResolveMode(field.Mode);
                    if (mode == ReportValueMode.PageNumber || mode == ReportValueMode.PageCount || mode == ReportValueMode.PrintDateTime)
                    {
                        var source = report.GetVariable(mode.ToString());
                        ReportDefinition.Require(source != null, "Missing report system field: " + mode);
                        label.TextVariable.SetDynamicLink(source, DynamicLinkMode.Read);
                    }
                    else
                    {
                        object value = mode == ReportValueMode.ModelValue
                            ? readValues ? Catalog.ReadModelValue(field, descriptor) : "[Model]"
                            : mode == ReportValueMode.DatabaseScalar
                                ? readValues ? ReadScalar(component.Table, field.SourceField) : "[Database]"
                                : field.Mode == ReportValueMode.Inherit ? descriptor.Text : field.Text;
                        if (readValues || mode == ReportValueMode.StaticText || mode == ReportValueMode.Inherit)
                            descriptor.ValidateValue(value);
                        string output = ReportJson.FormatValue(value, field.Format, field.Unit, CultureInfo.GetCultureInfo(definition.LocaleId));
                        if (descriptor.ParameterPath != null)
                        {
                            var parameter = instance.GetVariable(descriptor.ParameterPath)
                                ?? throw new InvalidOperationException("The instance omitted parameter: " + descriptor.ParameterPath);
                            var outputVariable = parameter.GetVariable("OutputText")
                                ?? throw new InvalidOperationException("The instance omitted OutputText: " + descriptor.EditorName);
                            var staticText = parameter.GetVariable("StaticText")
                                ?? throw new InvalidOperationException("The instance omitted StaticText: " + descriptor.EditorName);
                            var sourceMode = parameter.GetVariable("SourceMode")
                                ?? throw new InvalidOperationException("The instance omitted SourceMode: " + descriptor.EditorName);
                            staticText.Value = field.Mode == ReportValueMode.Inherit ? descriptor.Text : field.Text;
                            sourceMode.Value = mode.ToString();
                            if (parameter.GetVariable("Format") is IUAVariable formatVariable)
                                formatVariable.Value = field.Format;
                            if (parameter.GetVariable("Unit") is IUAVariable unitVariable)
                                unitVariable.Value = field.Unit;
                            var sourceTag = parameter.GetVariable("SourceTag");
                            if (sourceTag != null)
                                sourceTag.Value = mode == ReportValueMode.ModelValue ? Catalog.ResolveModel(field.SourceKey).NodeId : NodeId.Empty;
                            ReportDefinition.Require(parameter.Owner?.NodeId == instance.NodeId
                                && outputVariable.Owner?.NodeId == parameter.NodeId,
                                "The output must belong to the newly created report component.");
                            // Template outputs may be read-only. Render results use a fresh instance-owned buffer.
                            outputVariable.Delete();
                            var renderOutput = InformationModel.MakeVariable("OutputText", OpcUa.DataTypes.String);
                            renderOutput.Value = output;
                            parameter.Add(renderOutput);
                            outputVariable = renderOutput;
                            label.TextVariable.SetDynamicLink(outputVariable, DynamicLinkMode.Read);
                        }
                        else
                        {
                            label.TextVariable.ResetDynamicLink();
                            label.Text = output;
                        }
                    }
                }
            }
            header.Height = headerHeight;
            footer.Height = footerHeight;
            header.Visible = headerHeight > 0;
            footer.Visible = footerHeight > 0;
            float body = 287 - headerHeight - footerHeight;
            ReportDefinition.Require(body > 0, "Header and Footer leave no printable body.");
            foreach (var instance in sections.Children.OfType<IUAObject>())
                if (instance is PanelSection section)
                    ReportDefinition.Require(section.Height + section.TopMargin <= body,
                        "A panel section including its spacing exceeds the printable body.");
            if (warnings != null)
                foreach (string warning in partialWarnings)
                    warnings.Add(warning);
            return report;
        }
        catch
        {
            report.Delete();
            throw;
        }
    }

    private string RenderTable(DataGridSection grid, ReportTableDefinition specification, IUAObject data, bool readValues)
    {
        var rows = EnsureFolder(data, "Rows_" + Guid.NewGuid().ToString("N"));
        grid.Model = rows.NodeId;
        grid.Query = "";
        var columns = grid.GetObject("Columns");
        foreach (var old in columns.Children.ToList())
            old.Delete();
        var visible = specification.Columns.Where(c => c.Visible).ToList();
        for (int i = 0; i < visible.Count; i++)
        {
            var column = InformationModel.MakeObject<ReportDataGridColumn>("Column" + i);
            column.Title = visible[i].Title;
            column.Width = (float)visible[i].Width;
            column.Get("DataItemTemplate")?.Delete();
            var cell = InformationModel.MakeObject<ReportDataGridLabelItemTemplate>("DataItemTemplate");
            var link = InformationModel.MakeVariable("DynamicLink", FTOptix.Core.DataTypes.NodePath, FTOptix.CoreBase.VariableTypes.DynamicLink);
            link.Value = "{Item}/Value" + i;
            cell.TextVariable.Add(link);
            column.Add(cell);
            columns.Add(column);
        }
        if (!readValues)
            return null;
        Query(specification, visible.Select(c => c.SourceField), specification.MaxRows + 1, false, out var names, out var values);
        var selection = specification.LimitRowCount(values.GetLength(0));
        for (int r = 0; r < selection.Count; r++)
        {
            var row = InformationModel.MakeObject("Row" + r.ToString("D5"));
            for (int c = 0; c < visible.Count; c++)
            {
                var value = InformationModel.MakeVariable("Value" + c, OpcUa.DataTypes.String);
                value.Value = ReportJson.FormatValue(values[r, Array.IndexOf(names, visible[c].SourceField)],
                    visible[c].Format, visible[c].Unit, CultureInfo.GetCultureInfo("en-US"));
                row.Add(value);
            }
            rows.Add(row);
        }
        return selection.Warning;
    }

    private object ReadScalar(ReportTableDefinition specification, string field)
    {
        ReportDefinition.Require(!string.IsNullOrEmpty(specification.TimeColumn), "Latest database values require a time column.");
        Query(specification, new[] { field, specification.TimeColumn }, 2, true, out var names, out var values);
        ReportDefinition.Require(values.GetLength(0) > 0, "The database scalar query returned no rows.");
        int time = Array.IndexOf(names, specification.TimeColumn);
        ReportDefinition.Require(values.GetLength(0) == 1 || !Equals(values[0, time], values[1, time]),
            "The latest time has multiple rows; a unique sampling key is required.");
        return values[0, Array.IndexOf(names, field)];
    }

    private void Query(ReportTableDefinition specification, IEnumerable<string> fields, int limit, bool latest,
        out string[] names, out object[,] values)
    {
        var store = Catalog.ResolveStore(specification.SourceId);
        var allowed = Catalog.Columns(specification.SourceId, specification.TableName);
        var requested = fields.Distinct(StringComparer.Ordinal).ToList();
        ReportDefinition.Require(requested.All(allowed.Contains), "An unknown database field was selected.");
        string query = specification.BuildQuery(requested, limit, latest);
        store.Query(query, out names, out values);
        ReportDefinition.Require(values != null && names != null && names.Length == values.GetLength(1)
            && requested.All(names.Contains), "The database returned an unexpected result shape.");
    }

    private IReadOnlyList<Store> ReadDataSources()
    {
        var variable = LogicObject.GetVariable("DataSources");
        if (variable == null)
            return new[] { Pointer<Store>("Store") };
        var values = variable.Value?.Value as Array;
        ReportDefinition.Require(values != null && values.Rank == 1,
            "DataSources must be a one-dimensional NodeId array.");
        var sources = new List<Store>();
        foreach (object value in values)
        {
            if (value == null)
                continue;
            ReportDefinition.Require(value is NodeId, "Each DataSources element must be a NodeId.");
            var id = (NodeId)value;
            if (id.IsEmpty)
                continue;
            var store = InformationModel.Get(id) as Store;
            ReportDefinition.Require(store != null,
                "DataSources contains a missing or non-Store node: " + id);
            if (sources.All(source => source.NodeId != store.NodeId))
                sources.Add(store);
        }
        ReportDefinition.Require(sources.Count > 0,
            "DataSources must reference at least one Store.");
        return sources;
    }

    private T Pointer<T>(string name) where T : class, IUANode
    {
        var variable = LogicObject.GetVariable(name) ?? throw new InvalidOperationException("Missing configuration: " + name);
        var node = InformationModel.Get((NodeId)variable.Value);
        return node as T ?? throw new InvalidOperationException("Invalid configuration pointer: " + name
            + "; target=" + (node?.BrowseName ?? "(missing)") + "; expected=" + typeof(T).FullName
            + "; actual=" + (node?.GetType().FullName ?? "(missing)"));
    }

    private ResourceUri DirectoryUri(string relative) =>
        ResourceUri.FromApplicationRelativePath("ReportBuilder/" + relative);

    private static IUAObject EnsureFolder(IUAObject owner, string name)
    {
        var existing = owner.GetObject(name);
        if (existing != null)
            return existing;
        var folder = InformationModel.MakeObject<Folder>(name);
        owner.Add(folder);
        return folder;
    }

    private void RequireReady() => ReportDefinition.Require(ready && !stopping, "The report service is not ready. Check its Status and Runtime log.");
    private void SetServiceStatus(string value) => LogicObject.GetVariable("Status").Value = value;
}
