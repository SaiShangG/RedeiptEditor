using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using ReportBuilderRuntime;

var temporary = Path.Combine(Path.GetTempPath(), "ReportBuilderTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
int passed = 0;
try
{
    var definition = new ReportDefinition
    {
        Name = "Report / display name does not become a path",
        Components = new List<ReportComponentDefinition>
        {
            new ReportComponentDefinition
            {
                TemplateKey = "project|g=test", Contract = "field-contract", TemplateName = "Header",
                Fields = new List<ReportFieldDefinition> { new ReportFieldDefinition { Path = "Rectangle1/Label1", Mode = ReportValueMode.StaticText } }
            }
        }
    };
    definition.ValidateShape();
    var pathDefinition = ReportJson.Clone(definition);
    pathDefinition.Components[0].Fields.Add(new ReportFieldDefinition { Path = "Rectangle2/Label1" });
    pathDefinition.ValidateShape();
    Check(true, "Same-named labels in different containers have distinct path identities");
    pathDefinition.Components[0].Fields[1].Path = "Rectangle1/Label1";
    ExpectFailure(pathDefinition.ValidateShape, "Duplicate relative Label paths are rejected");
    pathDefinition.Components[0].Fields[1].Path = " ";
    ExpectFailure(pathDefinition.ValidateShape, "Empty relative Label paths are rejected");
    var legacyFieldJson = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(definition, ReportJson.Options));
    legacyFieldJson["components"][0]["fields"][0]["fieldKey"] = "obsolete-manual-key";
    var pathOnly = ReportJson.Read(legacyFieldJson.ToJsonString());
    pathOnly.ValidateShape();
    Check(pathOnly.Components[0].Fields[0].Path == "Rectangle1/Label1"
        && !JsonSerializer.Serialize(pathOnly, ReportJson.Options).Contains("fieldKey"),
        "Obsolete JSON FieldKey values are ignored and are not written again");
    legacyFieldJson["components"][0]["fields"][0]["unknownFieldOption"] = true;
    ExpectFailure(() => ReportJson.Read(legacyFieldJson.ToJsonString()),
        "Discarding the obsolete key does not relax validation of other unknown field members");
    var contentDefinition = ReportJson.Clone(definition);
    contentDefinition.Revision = 7;
    var normalizedContent = ReportJson.Clone(contentDefinition);
    normalizedContent.Revision = 0;
    string contentKey = ReportJson.ContentKey(contentDefinition);
    Check(contentKey == JsonSerializer.Serialize(normalizedContent, ReportJson.Options),
        "Single-pass content keys remain compatible with existing session snapshots");
    Check(contentDefinition.Revision == 7, "Content comparisons do not mutate the definition revision");
    contentDefinition.Revision = 8;
    Check(ReportJson.ContentKey(contentDefinition) == contentKey, "Revision-only changes do not mark the draft as edited");
    using (var serializedContent = JsonDocument.Parse(JsonSerializer.Serialize(contentDefinition, ReportJson.Options)))
        Check(serializedContent.RootElement.GetProperty("revision").GetInt32() == 8,
            "Normal persistence serialization retains the real revision");
    contentDefinition.Components[0].Width = 46;
    Check(ReportJson.ContentKey(contentDefinition) != contentKey, "Dimension edits change the content key");
    contentKey = ReportJson.ContentKey(contentDefinition);
    contentDefinition.Components[0].Fields[0].Text = "Changed title";
    Check(ReportJson.ContentKey(contentDefinition) != contentKey, "Nested field edits change the content key");
    contentKey = ReportJson.ContentKey(contentDefinition);
    System.Threading.Tasks.Parallel.For(0, 32, _ =>
    {
        if (ReportJson.ContentKey(contentDefinition) != contentKey)
            throw new InvalidOperationException("Concurrent content comparisons must agree.");
    });
    Check(true, "Content serialization options support concurrent readers");
    Check(ReportJson.Clone(definition).Components[0].Fields[0].Text == "", "Empty text remains an explicit override");
    Check(ReportJson.Clone(definition).Components[0].Width == null
        && ReportJson.Clone(definition).Components[0].Height == null, "Existing definitions inherit template dimensions");
    var sized = ReportJson.Clone(definition);
    sized.Components[0].Width = 46;
    sized.Components[0].Height = 59;
    sized.ValidateShape();
    var sizedClone = ReportJson.Clone(sized);
    Check(sizedClone.Components[0].Width == 46 && sizedClone.Components[0].Height == 59,
        "Component dimensions survive JSON round-trip");
    var legacyDimensions = ReportJson.Read(JsonSerializer.Serialize(definition, ReportJson.Options)
        .Replace("\"width\": null,", "").Replace("\"height\": null,", ""));
    legacyDimensions.ValidateShape();
    Check(legacyDimensions.Components[0].Width == null && legacyDimensions.Components[0].Height == null,
        "Saved definitions without dimension members remain compatible");
    foreach (double invalidSize in new[] { 0.0, -1.0, 191.0, double.NaN, double.PositiveInfinity })
    {
        sized.Components[0].Width = invalidSize;
        ExpectFailure(sized.ValidateShape, "Invalid component widths are rejected");
    }
    sized.Components[0].Width = 46;
    foreach (double invalidSize in new[] { 0.0, -1.0, 278.0, double.NaN, double.PositiveInfinity })
    {
        sized.Components[0].Height = invalidSize;
        ExpectFailure(sized.ValidateShape, "Invalid component heights are rejected");
    }
    sized.Components[0].Width = 190;
    sized.Components[0].Height = 277;
    sized.ValidateShape();
    Check(true, "Maximum component dimensions are accepted");
    var spaced = ReportJson.Clone(definition);
    Check(spaced.Components[0].SpacingBefore == 0 && spaced.Components[0].SpacingAfter == 0,
        "Existing components default to no additional spacing");
    string unspacedContent = ReportJson.ContentKey(spaced);
    spaced.Components[0].SpacingBefore = 2.5;
    spaced.Components[0].SpacingAfter = 5;
    spaced.ValidateShape();
    var spacedClone = ReportJson.Clone(spaced);
    Check(spacedClone.Components[0].SpacingBefore == 2.5 && spacedClone.Components[0].SpacingAfter == 5,
        "Independent before and after spacing survives JSON round-trip");
    var spacingRepository = new ReportDefinitionRepository(Path.Combine(temporary, "spacing"));
    spacingRepository.Save(spaced);
    var reopenedSpacing = spacingRepository.LoadAll((_, error) => throw error).Single();
    Check(reopenedSpacing.Components[0].SpacingBefore == 2.5 && reopenedSpacing.Components[0].SpacingAfter == 5,
        "Spacing settings survive repository save and reopen");
    Check(ReportJson.ContentKey(spaced) != unspacedContent, "Spacing edits mark the report as changed");
    var legacySpacing = ReportJson.Read(JsonSerializer.Serialize(definition, ReportJson.Options)
        .Replace("\"spacingBefore\": 0,", "").Replace("\"spacingAfter\": 0,", ""));
    legacySpacing.ValidateShape();
    Check(legacySpacing.Components[0].SpacingBefore == 0 && legacySpacing.Components[0].SpacingAfter == 0,
        "Saved definitions without spacing members remain compatible");
    foreach (double invalidSpacing in new[] { -1.0, 100.1, double.NaN, double.PositiveInfinity })
    {
        spaced.Components[0].SpacingBefore = invalidSpacing;
        spaced.Components[0].SpacingAfter = 0;
        ExpectFailure(spaced.ValidateShape, "Invalid before spacing is rejected");
        spaced.Components[0].SpacingBefore = 0;
        spaced.Components[0].SpacingAfter = invalidSpacing;
        ExpectFailure(spaced.ValidateShape, "Invalid after spacing is rejected");
    }
    spaced.Components[0].SpacingBefore = 100;
    spaced.Components[0].SpacingAfter = 100;
    spaced.ValidateShape();
    Check(true, "Spacing boundaries are accepted");
    Check(ReportLayout.ResolveAxis(46, 23, 0, 0, 0) == (0, 23), "Left cell stays at the requested section origin");
    Check(ReportLayout.ResolveAxis(46, 23, 0, 0, 1) == (23, 23), "Right cell uses the requested 46 mm width, not the page width");
    Check(ReportLayout.ResolveAxis(46, 46, 0, 0, 3) == (0, 46), "Stretched header is fixed to the requested width");
    Check(ReportLayout.ResolveAxis(190, 23, 0, 0, 1) == (167, 23), "Unchanged page-width layout retains its original anchor");
    Check(ReportLayout.ResolveAxis(100, 10, 5, 15, 2) == (40, 10), "Centered items retain their margins");
    Check(ReportLayout.ResolveAxis(80, 7.5, 0, 0, 1) == (72.5, 7.5), "Bottom anchors use the requested height");
    Check(ReportLayout.ResolveAxis(80, 7.5, 5, 10, 3) == (5, 65), "Vertical stretch uses the requested height and margins");
    Check(ReportLayout.ResolveAxis(10, 20, 8, 8, 3) == (8, 0), "Stretched dimensions cannot become negative");
    ExpectFailure(() => ReportLayout.ResolveAxis(46, 23, 0, 0, 4), "Unknown layout alignments are rejected");
    var repository = new ReportDefinitionRepository(temporary);
    var saved = repository.Save(definition);
    Check(saved.Revision == 1 && definition.Revision == 0, "Save increments only the persisted clone");
    Check(File.Exists(Path.Combine(temporary, definition.ReportId.ToString("N") + ".json")), "Only the report ID controls the filename");
    ExpectFailure(() => repository.Save(definition), "Stale revisions cannot overwrite another session");
    var loaded = repository.LoadAll((_, error) => throw error).Single();
    Check(loaded.ReportId == saved.ReportId && loaded.Components[0].Fields[0].Text == "", "Definitions survive repository recreation");
    var next = repository.Save(saved);
    Check(next.Revision == 2, "Valid revisions atomically replace the file");
    ExpectFailure(() => repository.Delete(next.ReportId, 1), "Stale deletion cannot remove a newer definition");
    ExpectFailure(() => repository.Delete(Guid.Empty, 1), "Deletion requires an explicit valid report identity");
    ExpectFailure(() => repository.Delete(next.ReportId, 0), "An unsaved draft cannot delete a definition");
    Check(File.Exists(Path.Combine(temporary, next.ReportId.ToString("N") + ".json")), "Rejected deletions retain the definition");
    var historicalPdf = Path.Combine(temporary, next.ReportId.ToString("N") + "_history.pdf");
    File.WriteAllText(historicalPdf, "%PDF-test");
    repository.Delete(next.ReportId, next.Revision);
    Check(!File.Exists(Path.Combine(temporary, next.ReportId.ToString("N") + ".json")) && File.Exists(historicalPdf),
        "Deleting a definition retains historical PDFs");
    ExpectFailure(() => repository.Delete(next.ReportId, next.Revision), "Deleting an already deleted report is explicit");
    ExpectFailure(() => repository.Save(next), "A stale session cannot resurrect a deleted report");
    next = repository.Save(definition);
    File.WriteAllText(Path.Combine(temporary, Guid.NewGuid().ToString("N") + ".json"), "{");
    int errors = 0;
    Check(repository.LoadAll((_, _) => errors++).Count == 1 && errors == 1, "Corrupt definitions are explicitly reported");

    var invalid = ReportJson.Clone(next);
    invalid.SchemaVersion = 2;
    ExpectFailure(invalid.ValidateShape, "Unknown schema versions are rejected");
    invalid = ReportJson.Clone(next);
    invalid.Components.Add(ReportJson.Clone(next).Components[0]);
    ExpectFailure(invalid.ValidateShape, "Duplicate component identities are rejected");
    invalid = ReportJson.Clone(next);
    invalid.Components[0].Fields[0].Mode = ReportValueMode.ModelValue;
    ExpectFailure(invalid.ValidateShape, "Model bindings require a source identity");
    invalid = ReportJson.Clone(next);
    invalid.Components[0].Table = new ReportTableDefinition { TableName = "Data", MaxRows = 10001 };
    ExpectFailure(invalid.ValidateShape, "The exact maximum row limit is enforced");
    invalid.Components[0].Table.MaxRows = 10000;
    invalid.ValidateShape();
    Check(true, "The maximum accepted row limit is 10000");
    Check(ReportJson.Clone(invalid).Components[0].Table.SourceId == "",
        "Legacy table bindings retain an empty source identity for explicit migration");
    invalid.Components[0].Table.SourceId = "project|g=store-a";
    Check(ReportJson.Clone(invalid).Components[0].Table.SourceId == "project|g=store-a",
        "Database source identities survive JSON round-trip");
    string sourceContent = ReportJson.ContentKey(invalid);
    invalid.Components[0].Table.SourceId = "project|g=store-b";
    Check(ReportJson.ContentKey(invalid) != sourceContent, "Changing only the Store marks a report as edited");
    var legacySource = ReportJson.Read(JsonSerializer.Serialize(invalid, ReportJson.Options)
        .Replace("\"sourceId\": \"project|g=store-b\",", ""));
    Check(legacySource.Components[0].Table.SourceId == "", "Saved definitions without SourceId remain readable");
    var multiSource = ReportJson.Clone(invalid);
    multiSource.Revision = 0;
    var otherSourceComponent = ReportJson.Clone(invalid).Components[0];
    otherSourceComponent.InstanceId = Guid.NewGuid();
    otherSourceComponent.Table.SourceId = "project|g=store-a";
    multiSource.Components.Add(otherSourceComponent);
    var sourceRepository = new ReportDefinitionRepository(Path.Combine(temporary, "sources"));
    sourceRepository.Save(multiSource);
    var reloadedSources = sourceRepository.LoadAll((_, error) => throw error).Single();
    Check(reloadedSources.Components.Select(item => item.Table.TableName).Distinct().Count() == 1
        && reloadedSources.Components.Select(item => item.Table.SourceId).Distinct().Count() == 2,
        "Components using same-named tables in different Stores retain independent bindings after reopening");
    var rowLimit = new ReportTableDefinition { TableName = "ReportBuilder", MaxRows = 51, Descending = true };
    Check(rowLimit.ParseMaxRowsInput("") == 51 && rowLimit.ParseMaxRowsInput("  ") == 51
        && rowLimit.ParseMaxRowsInput(null) == 51, "Blank maximum-row input retains the component limit");
    Check(new ReportTableDefinition().MaxRows == 10
        && new ReportTableDefinition().ParseMaxRowsInput("") == 10,
        "New table bindings default to 10 rows, including blank input");
    Check(rowLimit.ParseMaxRowsInput(" 52 ") == 52 && rowLimit.ParseMaxRowsInput("1") == 1
        && rowLimit.ParseMaxRowsInput("10000") == 10000, "Valid row limits and surrounding whitespace are accepted");
    foreach (string input in new[] { "0", "-1", "10001", "1.5", "abc", "2147483648" })
        ExpectFailure(() => rowLimit.ParseMaxRowsInput(input), "Malformed or out-of-range row input is rejected");
    Check(rowLimit.MaxRows == 51, "Parsing row input does not mutate an uncommitted component");
    Check(rowLimit.LimitRowCount(51) == (51, null), "Exactly 51 rows are complete and have no partial-data warning");
    Check(rowLimit.LimitRowCount(50) == (50, null), "Fewer than 51 rows are not marked as partial");
    Check(rowLimit.LimitRowCount(1) == (1, null), "A single matching row is retained");
    ExpectFailure(() => rowLimit.LimitRowCount(0), "Empty query results retain their explicit failure");
    var limited = rowLimit.LimitRowCount(52);
    Check(limited.Count == 51, "The 52nd probe row is not exported when the limit is 51");
    Check(limited.Warning.Contains("ReportBuilder") && limited.Warning.Contains("at least 52")
        && limited.Warning.Contains("first 51") && limited.Warning.Contains("Timestamp DESC")
        && limited.Warning.All(character => character < 128) && limited.Warning.Contains("Partial data")
        && limited.Warning.Contains("remaining records are not included"),
        "English-only truncation feedback reports partial data, table, ordering, output count and excluded records");
    string descendingQuery = rowLimit.BuildQuery(new[] { "Timestamp", "Pressure" }, rowLimit.MaxRows + 1, false);
    Check(descendingQuery == "SELECT \"Timestamp\", \"Pressure\" FROM \"ReportBuilder\" ORDER BY \"Timestamp\" DESC LIMIT 52",
        "The actual table query sorts newest first before fetching 51 rows plus one overflow probe");
    rowLimit.Descending = false;
    Check(rowLimit.BuildQuery(new[] { "Pressure", "Pressure" }, 52, false)
        == "SELECT \"Pressure\" FROM \"ReportBuilder\" ORDER BY \"Timestamp\" ASC LIMIT 52",
        "Ascending selection takes the earliest rows and retains distinct source fields");
    Check(rowLimit.LimitRowCount(52).Warning.Contains("Timestamp ASC"),
        "The partial-data warning follows the selected ascending order");
    rowLimit.FromUtc = DateTimeOffset.Parse("2026-11-17T00:00:00Z");
    rowLimit.ToUtc = DateTimeOffset.Parse("2026-11-17T08:00:00Z");
    Check(rowLimit.BuildQuery(new[] { "Pressure" }, 52, false)
        == "SELECT \"Pressure\" FROM \"ReportBuilder\" WHERE \"Timestamp\" >= '2026-11-17T00:00:00.000'"
            + " AND \"Timestamp\" < '2026-11-17T08:00:00.000' ORDER BY \"Timestamp\" ASC LIMIT 52",
        "Time filtering remains inclusive at the start and exclusive at the end, before ordering and limiting");
    Check(rowLimit.BuildQuery(new[] { "Pressure" }, 2, true).EndsWith("ORDER BY \"Timestamp\" DESC LIMIT 2"),
        "Latest scalar queries remain descending regardless of the table's display order");
    rowLimit.TimeColumn = "";
    ExpectFailure(() => rowLimit.BuildQuery(new[] { "Pressure" }, 52, false),
        "Top-N exports require an explicit time field rather than unordered selection");
    rowLimit.TimeColumn = "Sample\"Time";
    rowLimit.TableName = "Process\"Data";
    Check(rowLimit.BuildQuery(new[] { "Value\"Raw" }, 52, false).StartsWith(
        "SELECT \"Value\"\"Raw\" FROM \"Process\"\"Data\" WHERE \"Sample\"\"Time\" >="),
        "Extracted query construction preserves identifier escaping");
    rowLimit.MaxRows = 1;
    Check(rowLimit.LimitRowCount(1) == (1, null) && rowLimit.LimitRowCount(2).Count == 1
        && rowLimit.LimitRowCount(2).Warning != null, "The minimum configured row limit is respected");
    rowLimit.MaxRows = 10000;
    Check(rowLimit.LimitRowCount(10000) == (10000, null), "Exactly 10000 rows remain a complete export");
    Check(rowLimit.LimitRowCount(10001).Count == 10000 && rowLimit.LimitRowCount(10001).Warning != null,
        "Overflow at the hard limit exports 10000 rows with an explicit partial-data warning");
    invalid.Components[0].Table.FromUtc = DateTimeOffset.Parse("2026-11-01T12:00:00Z");
    invalid.Components[0].Table.ToUtc = DateTimeOffset.Parse("2026-11-01T11:00:00Z");
    ExpectFailure(invalid.ValidateShape, "Reversed time windows are rejected");
    Check(ReportJson.FormatValue(null, "", "", CultureInfo.InvariantCulture) == "[NULL]"
        && ReportJson.FormatValue(0, "0.0", "", CultureInfo.InvariantCulture) == "0.0", "NULL and zero are not conflated");
    Check(ReportJson.FormatValue(56, "0.00", "C", CultureInfo.InvariantCulture) == "56.00 C", "Formats and units are applied");
    ExpectFailure(() => ReportJson.FormatValue(double.NaN, "", "", CultureInfo.InvariantCulture), "Non-finite source values are rejected");
    ExpectFailure(() => ReportJson.Read("{\"unexpected\":1}"), "Unknown JSON members are not silently ignored");
    var legacy = ReportJson.Read(JsonSerializer.Serialize(next, ReportJson.Options).Replace("\"kind\": \"Template\",", ""));
    Check(legacy.Components[0].Kind == ReportComponentKind.Template, "Definitions without kind remain compatible");
    invalid = ReportJson.Clone(next);
    invalid.Components[0].Kind = (ReportComponentKind)99;
    ExpectFailure(invalid.ValidateShape, "Unknown numeric component kinds are rejected");
    ExpectFailure(() => ReportJson.Read("{\"components\":[{\"kind\":\"Unknown\"}]}"), "Unknown string component kinds are rejected");
    var body = ReportJson.Clone(next).Components[0];
    body.Region = ReportRegion.Sections;
    var pageBreak = new ReportComponentDefinition { Region = ReportRegion.Sections, Kind = ReportComponentKind.PageBreak };
    var pagination = new ReportDefinition { Components = new List<ReportComponentDefinition> { pageBreak } };
    pagination.ValidateShape();
    ExpectFailure(pagination.ValidateForGeneration, "Page-break-only drafts cannot generate PDFs");
    pagination.Components = new List<ReportComponentDefinition> { pageBreak, body };
    ExpectFailure(pagination.ValidateForGeneration, "Leading page breaks are rejected");
    pagination.Components = new List<ReportComponentDefinition> { body, pageBreak };
    ExpectFailure(pagination.ValidateForGeneration, "Trailing page breaks are rejected");
    var secondBody = ReportJson.Clone(new ReportDefinition { Components = new List<ReportComponentDefinition> { body } }).Components[0];
    secondBody.InstanceId = Guid.NewGuid();
    pagination.Components = new List<ReportComponentDefinition> { body, pageBreak, secondBody };
    pagination.ValidateForGeneration();
    Check(ReportJson.Clone(pagination).Components[1].Kind == ReportComponentKind.PageBreak, "Valid pagination survives JSON round-trip");
    var consecutive = new ReportComponentDefinition { Region = ReportRegion.Sections, Kind = ReportComponentKind.PageBreak };
    pagination.Components.Insert(2, consecutive);
    ExpectFailure(pagination.ValidateForGeneration, "Consecutive page breaks are rejected");
    pageBreak.Region = ReportRegion.Header;
    ExpectFailure(pagination.ValidateShape, "Header and footer cannot contain page breaks");
    pageBreak.Region = ReportRegion.Sections;
    pageBreak.Fields.Add(new ReportFieldDefinition { Path = "not-a-page-break-field" });
    ExpectFailure(pagination.ValidateShape, "Page breaks reject ordinary fields");
    pageBreak.Fields.Clear();
    pageBreak.Table = new ReportTableDefinition { TableName = "Data" };
    ExpectFailure(pagination.ValidateShape, "Page breaks reject database bindings");
    pageBreak.Table = null;
    pageBreak.Width = 46;
    ExpectFailure(pagination.ValidateShape, "Page breaks reject component widths");
    pageBreak.Width = null;
    pageBreak.Height = 59;
    ExpectFailure(pagination.ValidateShape, "Page breaks reject component heights");
    pageBreak.Height = null;
    pageBreak.SpacingBefore = 5;
    ExpectFailure(pagination.ValidateShape, "Page breaks reject before spacing");
    pageBreak.SpacingBefore = 0;
    pageBreak.SpacingAfter = 5;
    ExpectFailure(pagination.ValidateShape, "Page breaks reject after spacing");
    pageBreak.SpacingAfter = 0;
    var lockFile = Path.Combine(temporary, next.ReportId.ToString("N") + ".json.lock");
    using (var heldLock = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        ExpectFailure(() => repository.Delete(next.ReportId, next.Revision), "Deletion respects the writer lock");
        ExpectFailure(() => repository.Save(next), "Saving respects the same writer lock");
    }
    var modes = ReportFieldDescriptor.ParseAllowedModes("StaticText, ModelValue");
    Check(modes.SequenceEqual(new[] { ReportValueMode.StaticText, ReportValueMode.ModelValue }), "CSV modes are parsed in declared order");
    ExpectFailure(() => ReportFieldDescriptor.ParseAllowedModes("0"), "Placeholder modes are rejected");
    ExpectFailure(() => ReportFieldDescriptor.ParseAllowedModes("StaticText,StaticText"), "Duplicate allowed modes are rejected");
    ExpectFailure(() => ReportFieldDescriptor.ParseAllowedModes("StaticText,Unknown"), "Unknown allowed modes are rejected");
    var descriptor = new ReportFieldDescriptor
    {
        Path = "Rectangle1/Label1",
        ParameterPath = "Label1",
        EditorName = "System title",
        Text = "ULTRAFILTRATION SYSTEM",
        Mode = ReportValueMode.StaticText,
        AllowedModes = new[] { ReportValueMode.StaticText },
        Required = true,
        ExpectedDataType = "String"
    };
    Check(descriptor.ResolveMode(ReportValueMode.Inherit) == ReportValueMode.StaticText, "Existing inherited configurations retain template defaults");
    ExpectFailure(() => descriptor.ResolveMode(ReportValueMode.ModelValue), "Restricted text fields cannot switch to a Tag source");
    ExpectFailure(() => descriptor.ValidateValue(""), "Required text cannot be empty");
    ExpectFailure(() => descriptor.ValidateValue(null), "Required values cannot be NULL");
    ExpectFailure(() => descriptor.ValidateValue(56), "String-only fields reject numeric source values");
    var firstInstance = descriptor.CreateDefinition();
    var secondInstance = descriptor.CreateDefinition();
    firstInstance.Text = "Changed instance";
    Check(secondInstance.Text == descriptor.Text, "Parameter definitions are instance-independent");
    Check(firstInstance.Path == "Rectangle1/Label1", "Label relative paths identify fields without a separate key");
    Check(!JsonSerializer.Serialize(firstInstance, ReportJson.Options).Contains("fieldKey"), "New field definitions do not persist FieldKey");
    Check(!JsonSerializer.Serialize(firstInstance, ReportJson.Options).Contains("outputText"), "Derived output is not persisted as an editable setting");
    descriptor.ExpectedDataType = "BaseDataType";
    descriptor.ValidateValue(0);
    Check(true, "A valid zero scalar is retained");
    ExpectFailure(() => descriptor.ValidateValue(new int[] { 1, 2 }), "Array sources must resolve an element before formatting");
    Console.WriteLine("PASS: " + passed + " report definition/persistence checks.");
}
finally
{
    Directory.Delete(temporary, true);
}

void Check(bool success, string name)
{
    if (!success)
        throw new InvalidOperationException("FAIL: " + name);
    passed++;
}

void ExpectFailure(Action action, string name)
{
    try { action(); }
    catch (Exception error) when (error is InvalidOperationException || error is JsonException || error is FormatException || error is IOException)
    {
        passed++;
        return;
    }
    throw new InvalidOperationException("FAIL: " + name);
}
