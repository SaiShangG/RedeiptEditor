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
using FTOptix.Report;
using FTOptix.Store;
using UAManagedCore;

public class ReportP0Logic : BaseNetLogic
{
    private readonly object completionLock = new object();
    private LongRunningTask generationTask;
    private DelayedTask startupTask;
    private Report report;
    private Guid operationId;
    private (Guid Id, GeneratePdfCompletedResult Result)? earlyCompletion;
    private string outputFile;
    private string resultFile;
    private Dictionary<string, string> templateTexts;
    private bool running;

    public override void Start()
    {
        SetStatus("Ready");
        if ((bool)LogicObject.GetVariable("RunOnStart").Value)
        {
            startupTask = new DelayedTask(RunP0, 3000, LogicObject);
            startupTask.Start();
        }
    }

    public override void Stop()
    {
        startupTask?.Dispose();
        generationTask?.Dispose();
        if (report != null)
            report.OnGeneratePdfCompleted -= OnCompleted;
    }

    [ExportMethod]
    public void RunP0()
    {
        lock (completionLock)
        {
            if (running)
            {
                Log.Warning(nameof(ReportP0Logic), "A P0 generation is already running.");
                return;
            }
            running = true;
            operationId = Guid.Empty;
            earlyCompletion = null;
        }

        generationTask?.Dispose();
        generationTask = new LongRunningTask(Generate, LogicObject);
        generationTask.Start();
    }

    private void Generate()
    {
        try
        {
            SetStatus("Preparing");
            var templates = RequireObject("Reports/ReportTemplates");
            var headerType = templates.Get("Header/HeaderT3") as IUAObjectType
                ?? throw new InvalidOperationException("HeaderT3 must be an ObjectType.");
            var sectionType = templates.Get("Sections/SectionTemplate") as IUAObjectType
                ?? throw new InvalidOperationException("SectionTemplate must be an ObjectType.");
            templateTexts = Labels(headerType).ToDictionary(item => item.Path, item => ReadText(item.Label));
            if (templateTexts.Count == 0)
                throw new InvalidOperationException("HeaderT3 contains no report labels.");

            var pressure = RequireVariable("Model/ReportBuilder/ReportBuilder/Pressure");
            var temperature = RequireVariable("Model/ReportBuilder/ReportBuilder/Temp");
            var store = Project.Current.Get<Store>("DataStores/ReportBuilder")
                ?? throw new InvalidOperationException("ReportBuilder Store is missing.");
            var table = store.Tables.Get<Table>("ReportBuilder")
                ?? throw new InvalidOperationException("ReportBuilder table is missing.");
            var columns = table.GetObject("Columns")
                ?? throw new InvalidOperationException("ReportBuilder table metadata is missing.");
            foreach (var name in new[] { "Timestamp", "Temp", "Pressure" })
                if (columns.Get(name) == null)
                    throw new InvalidOperationException("Missing database field: " + name);

            store.Query("SELECT \"Temp\", \"Pressure\" FROM \"ReportBuilder\" ORDER BY \"Timestamp\" DESC LIMIT 5",
                out string[] headers, out object[,] values);
            if (values == null || values.GetLength(0) == 0 || headers.Length != 2)
                throw new InvalidOperationException("The test logger has not produced any readable rows.");

            var jobId = Guid.NewGuid().ToString("N");
            var uri = ResourceUri.FromApplicationRelativePath("ReportBuilder/P0/" + jobId + ".pdf");
            outputFile = uri.Uri;
            Directory.CreateDirectory(Path.GetDirectoryName(outputFile));
            resultFile = Path.Combine(Path.GetDirectoryName(outputFile), "p0-result.json");
            report = InformationModel.MakeObject<Report>("P0_" + jobId);
            Project.Current.GetObject("Reports").Add(report);
            report.PageSize = (PageSize)2;
            report.PageWidth = 210.0f;
            report.PageHeight = 297.0f;
            report.LeftMargin = 10.0f;
            report.RightMargin = 10.0f;

            var header = report.Get<FTOptix.UI.Panel>("Header")
                ?? throw new InvalidOperationException("Dynamic Report has no Header.");
            header.Height = 60.0f;
            var first = InformationModel.MakeObject<ReportPanel>("FirstHeader", headerType.NodeId);
            var second = InformationModel.MakeObject<ReportPanel>("SecondHeader", headerType.NodeId);
            header.Add(first);
            header.Add(second);
            first.TopMargin = 0.0f;
            second.TopMargin = 29.0f;
            first.Width = 190.0f;
            second.Width = 190.0f;
            var firstLabels = Labels(first).ToList();
            var secondLabels = Labels(second).ToList();
            if (firstLabels.Count != templateTexts.Count || secondLabels.Count != templateTexts.Count)
                throw new InvalidOperationException("Instantiated HeaderT3 labels differ from the template.");
            SetLiteral(firstLabels[0].Label, "P0 INSTANCE A TEMP " + temperature.Value);
            SetLiteral(secondLabels[0].Label, "P0 INSTANCE B PRESSURE " + pressure.Value);

            var sections = report.GetObject("Sections")
                ?? throw new InvalidOperationException("Dynamic Report has no Sections.");
            var summary = InformationModel.MakeObject("Summary", sectionType.NodeId);
            sections.Add(summary);
            var summaryLabels = Labels(summary).ToList();
            if (summaryLabels.Count == 0)
                throw new InvalidOperationException("SectionTemplate labels were not instantiated.");
            SetLiteral(summaryLabels[0].Label, "P0 MODEL TEMP " + temperature.Value);
            if (summaryLabels.Count > 1)
                SetLiteral(summaryLabels[1].Label, "P0 MODEL PRESSURE " + pressure.Value);

            var grid = InformationModel.MakeObject<DataGridSection>("ProcessData");
            grid.Model = store.NodeId;
            grid.Query = "SELECT \"Temp\", \"Pressure\" FROM \"ReportBuilder\" ORDER BY \"Timestamp\" DESC LIMIT 5";
            grid.Height = 40.0f;
            AddColumn(grid, "Temperature", "温度", "Temp");
            AddColumn(grid, "Pressure", "压力", "Pressure");
            sections.Add(grid);
            sections.Add(InformationModel.MakeObject<PageBreak>("SecondPage"));
            var finalSection = InformationModel.MakeObject<PanelSection>("FinalSection");
            finalSection.Height = 20.0f;
            finalSection.Add(MakeLabel("Verification", "P0 SECOND PAGE VERIFIED", 170.0f));
            sections.Add(finalSection);

            var footer = report.Get<FTOptix.UI.Panel>("Footer")
                ?? throw new InvalidOperationException("Dynamic Report has no Footer.");
            footer.Height = 10.0f;
            var footerPanel = InformationModel.MakeObject<ReportPanel>("PageFooter");
            footerPanel.Width = 190.0f;
            footerPanel.Height = 8.0f;
            var page = MakeLabel("Page", "", 40.0f);
            page.TextVariable.SetDynamicLink(report.GetVariable("PageNumber"), DynamicLinkMode.Read);
            footerPanel.Add(page);
            footer.Add(footerPanel);

            if (!templateTexts.OrderBy(item => item.Key).SequenceEqual(
                Labels(headerType).ToDictionary(item => item.Path, item => ReadText(item.Label)).OrderBy(item => item.Key)))
                throw new InvalidOperationException("The prototype unexpectedly modified the template.");
            if (ReadText(firstLabels[0].Label) == ReadText(secondLabels[0].Label))
                throw new InvalidOperationException("Header instance overrides are not isolated.");

            var proof = new
            {
                status = "Generating",
                version = "1.7.1.46",
                outputFile,
                headerLabels = templateTexts.Count,
                sectionLabels = summaryLabels.Count,
                modelTemp = temperature.Value.Value,
                modelPressure = pressure.Value.Value,
                databaseRows = values.GetLength(0),
                firstDatabaseTemp = values[0, 0],
                firstDatabasePressure = values[0, 1],
                templateUnchanged = true,
                separateInstances = true
            };
            File.WriteAllText(resultFile, JsonSerializer.Serialize(proof, new JsonSerializerOptions { WriteIndented = true }));
            SetStatus("Generating");
            report.OnGeneratePdfCompleted += OnCompleted;
            report.GeneratePdf(uri, "en-US", out Guid id);
            (Guid Id, GeneratePdfCompletedResult Result)? pending;
            lock (completionLock)
            {
                operationId = id;
                pending = earlyCompletion;
                earlyCompletion = null;
            }
            if (pending.HasValue)
                Complete(pending.Value.Id, pending.Value.Result);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void OnCompleted(object sender, GeneratePdfCompletedEvent arguments)
    {
        lock (completionLock)
        {
            if (operationId == Guid.Empty)
            {
                earlyCompletion = (arguments.OperationId, arguments.Result);
                return;
            }
        }
        Complete(arguments.OperationId, arguments.Result);
    }

    private void Complete(Guid id, GeneratePdfCompletedResult result)
    {
        try
        {
            if (id != operationId)
                throw new InvalidOperationException("PDF completion has an unexpected OperationId.");
            if ((int)result != 0)
                throw new InvalidOperationException("GeneratePdf failed with result " + result);
            if (!File.Exists(outputFile) || new FileInfo(outputFile).Length == 0)
                throw new IOException("The PDF success event did not produce a readable file.");
            using (var stream = File.OpenRead(outputFile))
                if (stream.ReadByte() != '%')
                    throw new IOException("The output does not have a PDF signature.");
            LogicObject.GetVariable("LastOutput").Value = new ResourceUri(outputFile);
            var proof = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(resultFile));
            proof["status"] = "Succeeded";
            proof["operationId"] = id;
            proof["result"] = (int)result;
            ReleaseReport();
            File.WriteAllText(resultFile, JsonSerializer.Serialize(proof, new JsonSerializerOptions { WriteIndented = true }));
            SetStatus("Succeeded");
            Log.Info(nameof(ReportP0Logic), "P0 PDF generated: " + outputFile);
            lock (completionLock)
                running = false;
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void Fail(Exception exception)
    {
        Log.Error(nameof(ReportP0Logic), exception.ToString());
        LogicObject.GetVariable("Details").Value = exception.Message;
        SetStatus("Failed");
        try { ReleaseReport(); }
        catch (Exception cleanupException)
        {
            Log.Error(nameof(ReportP0Logic), "Cannot remove the P0 report: " + cleanupException);
        }
        lock (completionLock)
            running = false;
    }

    private void ReleaseReport()
    {
        var completed = report;
        report = null;
        if (completed == null)
            return;
        completed.OnGeneratePdfCompleted -= OnCompleted;
        completed.Delete();
    }

    private void SetStatus(string status)
    {
        LogicObject.GetVariable("Status").Value = status;
        Log.Info(nameof(ReportP0Logic), status);
    }

    private static void AddColumn(DataGridSection grid, string name, string title, string field)
    {
        var column = InformationModel.MakeObject<ReportDataGridColumn>(name);
        column.Title = title;
        column.Width = 80.0f;
        column.Get("DataItemTemplate")?.Delete();
        var cell = InformationModel.MakeObject<ReportDataGridLabelItemTemplate>("DataItemTemplate");
        var link = InformationModel.MakeVariable("DynamicLink", FTOptix.Core.DataTypes.NodePath,
            FTOptix.CoreBase.VariableTypes.DynamicLink);
        link.Value = "{Item}/" + field;
        cell.TextVariable.Add(link);
        column.Add(cell);
        grid.GetObject("Columns").Add(column);
    }

    private static ReportLabel MakeLabel(string name, string text, float width)
    {
        var label = InformationModel.MakeObject<ReportLabel>(name);
        label.Text = text;
        label.Width = width;
        label.Height = 7.0f;
        label.FontSize = 10.0f;
        return label;
    }

    private static void SetLiteral(ReportLabel label, string value)
    {
        label.TextVariable.ResetDynamicLink();
        label.Text = value;
    }

    private static string ReadText(ReportLabel label) =>
        Convert.ToString(label.TextVariable.Value.Value, CultureInfo.InvariantCulture);

    private static IEnumerable<(string Path, ReportLabel Label)> Labels(IUANode parent, string path = "")
    {
        foreach (var child in parent.Children)
        {
            string childPath = path.Length == 0 ? child.BrowseName : path + "/" + child.BrowseName;
            if (child is ReportLabel label)
                yield return (childPath, label);
            if (child is IUAObject && child is not IUAObjectType)
                foreach (var result in Labels(child, childPath))
                    yield return result;
        }
    }

    private static IUAObject RequireObject(string path) => Project.Current.GetObject(path)
        ?? throw new InvalidOperationException("Missing object: " + path);

    private static IUAVariable RequireVariable(string path) => Project.Current.GetVariable(path)
        ?? throw new InvalidOperationException("Missing variable: " + path);
}
