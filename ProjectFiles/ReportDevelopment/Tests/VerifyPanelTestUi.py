from pathlib import Path
import json
import re
import yaml

root = Path(__file__).resolve().parents[3]
file = root / "Nodes" / "UI" / "Panels" / "RecipeEditorPanels" / "RecipeEditorPanels.yaml"
ui_text = file.read_text(encoding="utf-8-sig")
ui = yaml.safe_load(ui_text)
panel = next(node for node in ui["Children"] if node.get("Name") == "PanelTest")
assert panel["Id"] == "g=3cbe689df8dd72f9e8c11f1c8079a18e"
for node in ui["Children"]:
    if "Supertype" in node:
        assert node.get("Id"), f"Optix object type requires an Id: {node['Name']}"
for name in ("PanelTest", "ReportComponentRow"):
    section = re.search(rf"(?ms)^- Name: {name}\n.*?(?=^- Name: |\Z)", ui_text)
    assert section is not None, f"Missing UI type: {name}"
    for match in re.finditer(r"(?m)^\s+Value: (.+)$", section.group()):
        raw = match.group(1).strip()
        value = yaml.safe_load(raw)
        if isinstance(value, (str, dict)):
            assert json.loads(raw) == value, f"Optix Value must use JSON string/object syntax: {raw}"
editor = next(node for node in panel["Children"] if node.get("Name") == "ReportEditor")
logic = next(node for node in panel["Children"] if node.get("Name") == "ReportBuilderEditorLogic")
assert editor["Type"] == "Panel" and editor.get("ModellingRule") in {None, "Mandatory"}
assert logic["Type"] == "NetLogic"

paths = {}


def collect(node, path):
    if node.get("Type") in {"ComboBox", "TextBox", "Button", "CheckBox", "PdfViewer"} or node.get("Name") in {
        "FieldPreview", "PdfInfo", "EmptyState", "SelectedComponent", "ConfirmationMessage"
    }:
        assert node["Name"] not in paths, f"Duplicate editor control: {node['Name']}"
        paths[node["Name"]] = path
        assert node.get("ModellingRule") in {None, "Mandatory"}
    child_names = {child.get("Name") for child in node.get("Children", [])}
    if node.get("Type") == "ComboBox":
        assert {"Text", "Model", "SelectedValue", "SelectedItem", "UISelectedItem", "UISelectedValue", "Item"}.issubset(child_names)
        assert any(child.get("Target") == "ns=3;i=480" for child in node["Children"])
    if node.get("Type") == "ScrollView":
        assert {"ContentWidth", "ContentHeight", "ViewWidth", "ViewHeight", "ContentX", "ContentY"}.issubset(child_names)
        assert any(child.get("Target") == "ns=3;i=1394" for child in node["Children"])
    if node.get("Type") == "PdfViewer":
        assert {"Path", "CurrentPage"}.issubset(child_names)
    for child in node.get("Children", []):
        if child.get("Name") is not None:
            collect(child, path + "/" + child["Name"])


collect(editor, "PanelTest/ReportEditor")
code = root / "ProjectFiles" / "NetSolution" / "NetLogic" / "ReportLogic" / "ReportBuilderEditorLogic.cs"
source = "\n".join(p.read_text(encoding="utf-8-sig") for p in code.parent.glob("ReportBuilderEditorLogic*.cs"))
block = source.split("private static readonly HashSet<string> ControlNames", 1)[1].split("};", 1)[0]
required = set(re.findall(r'"([A-Za-z][A-Za-z0-9]*)"', block))
assert required.issubset(paths), f"Missing controls: {required - paths.keys()}"
assert paths["GeneratedPdf"] == "PanelTest/ReportEditor/Workspace/Preview/GeneratedPdf"
assert paths["FieldPreview"] == "PanelTest/ReportEditor/Workspace/Inspector/PropertiesScroll/Properties/FieldPreviewRow/FieldPreview"
assert paths["Generate"] == "PanelTest/ReportEditor/Workspace/Configuration/GenerationActions/Generate"
workspace = next(node for node in editor["Children"] if node.get("Name") == "Workspace")


def values(node):
    defaults = {"Size": 0.0, "Boolean": False, "HorizontalAlignment": 0, "VerticalAlignment": 0}
    return {item.get("Name"): item.get("Value", defaults.get(item.get("DataType"))) for item in node.get("Children", [])}


def child(node, name):
    return next(n for n in node["Children"] if n.get("Name") == name)


columns = [child(workspace, name) for name in ("Configuration", "Preview", "Inspector")]
configuration, preview, inspector = columns
assert values(configuration)["Width"] == 250.0 and values(inspector)["Width"] == 280.0
assert [values(n)["HorizontalAlignment"] for n in columns] == [0, 3, 0]
assert values(workspace)["HorizontalAlignment"] == 3
assert sum(values(n)["Width"] for n in columns) + 2 * values(workspace)["HorizontalGap"] == values(workspace)["Width"]
for column_panel in columns:
    graphical = [node for node in column_panel["Children"] if "DataType" not in node]
    background = graphical[0]
    assert background["Name"] == "Background" and background["Type"] == "Rectangle"
    assert values(background)["FillColor"].lower() == "#ffffff"
    assert values(background)["BorderThickness"] == 1.0
    assert values(background)["HitTestVisible"] is False
    assert values(background)["HorizontalAlignment"] == values(background)["VerticalAlignment"] == 3
    assert values(column_panel)["VerticalAlignment"] == 3
    for item in graphical[1:]:
        geometry = values(item)
        assert geometry["LeftMargin"] == geometry["RightMargin"] == 5.0
        assert geometry["Width"] + geometry["LeftMargin"] + geometry["RightMargin"] <= values(column_panel)["Width"]
        if column_panel is preview:
            assert geometry["HorizontalAlignment"] == 3
toolbar = child(configuration, "ReportActions")
assert [n["Name"] for n in toolbar["Children"] if n.get("Type") == "Button"] == ["New", "Open", "Save", "SaveAs", "Delete"]
scroll = child(configuration, "ComponentsScroll")
generate = child(configuration, "GenerationActions")
assert values(scroll)["ScrollAxesEnabled"] == 2 and values(scroll)["BottomMargin"] >= values(generate)["Height"]
assert values(generate)["VerticalAlignment"] == 1 and values(generate)["BottomMargin"] == 5.0
groups = child(scroll, "Components")
for region in ("Header", "Sections", "Footer"):
    group = child(groups, region + "Group")
    selector = child(group, region + "Selector")
    assert child(selector, region + "Template")["Type"] == "ComboBox"
    assert child(selector, "Add" + region)["Type"] == "Button"
    assert child(group, "InstanceRows")["Type"] == "ColumnLayout"
assert child(inspector, "Selectors")["Type"] == "ColumnLayout"
assert child(child(inspector, "Selectors"), "FieldRow")["Type"] == "RowLayout"
assert child(child(inspector, "Selectors"), "ColumnRow")["Type"] == "RowLayout"
assert child(child(inspector, "InspectorTabs"), "PropertyTab")["Type"] == "Button"
assert child(child(inspector, "InspectorTabs"), "BindingTab")["Type"] == "Button"
for name, form in (("PropertiesScroll", "Properties"), ("BindingsScroll", "Bindings")):
    page = child(inspector, name)
    assert values(page)["ScrollAxesEnabled"] == 2
    content = child(page, form)
    assert values(content)["Width"] <= values(page)["Width"]
    assert all(values(row)["Width"] <= values(content)["Width"] for row in content["Children"] if row.get("Type") == "RowLayout")
    for row in content["Children"]:
        if row.get("Type") == "RowLayout":
            controls_in_row = [item for item in row["Children"] if "DataType" not in item]
            used_width = sum(values(item)["Width"] for item in controls_in_row)
            used_width += max(0, len(controls_in_row) - 1) * values(row).get("HorizontalGap", 0)
            assert used_width <= values(row)["Width"], f"Inspector controls exceed row width: {row['Name']}"
tabs = child(inspector, "InspectorTabs")
assert sum(values(child(tabs, name))["Width"] for name in ("PropertyTab", "BindingTab")) + values(tabs)["HorizontalGap"] <= values(tabs)["Width"]
assert values(child(inspector, "BindingsScroll"))["Visible"] is False
bindings = child(child(inspector, "BindingsScroll"), "Bindings")
binding_rows = [node["Name"] for node in bindings["Children"] if node.get("Type") == "RowLayout"]
assert binding_rows.index("DataSourceRow") < binding_rows.index("TableRow") < binding_rows.index("TimeColumnRow")
assert paths["DataSource"] == "PanelTest/ReportEditor/Workspace/Inspector/BindingsScroll/Bindings/DataSourceRow/DataSource"
source_caption = child(child(bindings, "DataSourceRow"), "Caption")
assert values(source_caption)["Text"] == {"NamespaceIndex": 7, "TextId": "ReportDataSource"}
translations = yaml.safe_load((root / "Nodes" / "Translations" / "Translations.yaml").read_text(encoding="utf-8-sig"))
dictionary = child(translations, "ReportEditorDimensionsDictionary")["Value"]
assert len(dictionary["Body"]) == dictionary["Dimensions"][0] * dictionary["Dimensions"][1]
caption_index = dictionary["Body"].index("ReportDataSource")
assert dictionary["Body"][caption_index + 1] == "Data Source"
assert dictionary["Body"][caption_index + 2] == "\u6570\u636e\u6e90"
for name, example in (
    ("FromUtc", "2026-11-17T00:00:00Z"),
    ("ToUtc", "2026-11-17T08:00:00Z"),
):
    textbox = child(child(bindings, name + "Row"), name)
    placeholder = child(textbox, "PlaceholderText")
    assert placeholder["Type"] == "BaseDataVariableType"
    assert placeholder["DataType"] == "LocalizedText"
    assert placeholder["Value"] == {"LocaleId": "en-US", "Text": example}
    assert values(textbox)["Text"] == {"LocaleId": "en-US", "Text": ""}, (
        "UTC examples must remain placeholders, not actual filter values."
    )
overlay = child(editor, "Confirmation")
assert values(overlay)["Visible"] is False
assert {"ConfirmSave", "ConfirmDiscard", "ConfirmCancel"}.issubset(paths)
row_type = child(ui, "ReportComponentRow")
assert row_type["Supertype"] == "RowLayout"
assert row_type["Id"] == "g=2f88392edabe442d8983e4ac4d1e278d"
assert len(re.findall(rf"(?m)^\s*Id: {re.escape(row_type['Id'])}$", ui_text)) == 1
assert {n["Name"] for n in row_type["Children"] if n.get("Type") == "Button"} == {"Select", "Down", "Up", "Remove"}
assert not {"Select", "Down", "Up", "Remove"} & required
assert values(row_type)["Width"] >= sum(values(n)["Width"] for n in row_type["Children"] if n.get("Type") == "Button") + 3 * values(row_type)["HorizontalGap"]
configurator = next(node for node in ui["Children"] if node.get("Name") == "BatchConfigurator")
background = next(node for node in configurator["Children"] if node.get("Name") == "Background")
layout = next(node for node in background["Children"] if node.get("Name") == "VerticalLayout1")
navigation = next(node for node in layout["Children"] if node.get("Name") == "NavigationPanel1")
assert values(navigation).get("BottomMargin") in {None, 0}
assert 'MakeObject<RowLayout>("Instance_"' in source and 'MakeObject<TextBox>' not in source
methods = {node["Name"] for node in logic["Children"] if node.get("Class") == "Method"}
assert set(re.findall(r"\[ExportMethod\]\s*public void (\w+)", source)) == methods
assert {"AddHeader", "AddSections", "AddFooter", "DeleteReport", "ShowProperties", "ShowBindings", "ConfirmSave"}.issubset(methods)
assert methods.isdisjoint({"DiscardDraft", "AddComponent", "RemoveComponent", "MoveUp", "MoveDown", "ApplyField", "ApplyTable", "ApplyColumn"})
assert not re.search(r"\b(dirty|Snapshot|CommitField|CommitTable|CommitColumn|UpdateResult)\b", source)
assert "private Guid jobId" not in source
properties = child(child(inspector, "PropertiesScroll"), "Properties")
for name in ("ComponentWidth", "ComponentHeight", "ComponentSpacingBefore", "ComponentSpacingAfter"):
    row = child(properties, name + "Row")
    assert child(row, name)["Type"] == "TextBox" and name in required
    assert f'Value("{name}")' in source and f'SetText("{name}"' in source
for suffix, chinese in (("Before", "\u6bb5\u524d\u95f4\u8ddd (mm)"), ("After", "\u6bb5\u540e\u95f4\u8ddd (mm)")):
    name = "ComponentSpacing" + suffix
    row = child(properties, name + "Row")
    assert values(child(row, name))["Text"] == {"LocaleId": "en-US", "Text": "0"}
    key = "ReportSpacing" + suffix
    assert values(child(row, "Caption"))["Text"] == {"NamespaceIndex": 7, "TextId": key}
    translation_index = dictionary["Body"].index(key)
    assert dictionary["Body"][translation_index + 1:translation_index + 3] == ["Space " + suffix + " (mm)", chinese]
    assert f'EditorRow("{name}Row").Visible = template' in source
service_source = (code.parent / "ReportGenerationLogic.cs").read_text(encoding="utf-8-sig")
assert 'panelSection.TopMargin += (float)component.SpacingBefore' in service_source
assert 'tableSection.TopMargin += (float)component.SpacingBefore' in service_source
assert 'MakeObject<PanelSection>("SpacingAfter_"' in service_source
assert 'spacing.Height = (float)component.SpacingAfter' in service_source
assert service_source.count('height + 2 + (float)(component.SpacingBefore + component.SpacingAfter)') == 2
assert not re.search(r'(panelSection|tableSection)\.BottomMargin\s*\+?=', service_source)
catalog_source = (code.parent / "ReportTemplateCatalog.cs").read_text(encoding="utf-8-sig")
assert not any("FieldKey" in file.read_text(encoding="utf-8-sig") for file in code.parent.glob("*.cs"))
assert 'LinkedOutput(item.Label)?.NodeId == output?.NodeId' in catalog_source
assert 'origin = origin.Owner;' in catalog_source
assert 'return origin.GetVariable(path);' in catalog_source
assert 'OnSelection("DataSource", () => ChangeDatabaseBinding(true))' in source
assert 'OnSelection("Table", () => ChangeDatabaseBinding(false))' in source
assert 'SourceId = Selected("DataSource")' in source
assert 'Catalog.Columns(Selected("DataSource"), table)' in source
assert 'Catalog.ResolveStore(specification.SourceId)' in service_source
assert 'store.Query(query, out names, out values)' in service_source and 'Catalog.Store.Query(' not in service_source
assert 'LogicObject.GetVariable("DataSources")' in service_source and 'values.Rank == 1' in service_source
assert 'if (value == null)' in service_source and 'if (id.IsEmpty)' in service_source
assert 'migrateSources ? repository.Save(definition)' in service_source
assert 'ResolveStore(sourceId).Tables.Get<Table>' in catalog_source
assert 'component.Table.Columns.Clear()' in source and 'ShowConfirmation(' in source
restore = source.split('private void RestoreSessionDraft()', 1)[1]
assert restore.index('Select("DataSource", sourceId)') < restore.index('RefreshTables(') < restore.index('foreach (var pair in state.Inputs)')
stop = service_source.split("public override void Stop()", 1)[1].split("public IReadOnlyList<ReportDefinition> List()", 1)[0]
assert stop.index("stopping = true") < stop.index("startup?.Dispose()") < stop.index("pump?.Dispose()") < stop.index("worker?.Dispose()")
assert "job.Definition = null;" in service_source and "job.Handler = null;" in service_source
assert "jobs.Remove(completedJobs.Dequeue())" in service_source
assert "TrimEditorJobs();" in source and 'job.State = "Unavailable"' in source
assert all(path.startswith("PanelTest/ReportEditor/") for path in paths.values())
print(f"PASS: {len(required)} controls; layout, bilingual source/spacing controls, spacing render wiring, source/query wiring, migration guards, UTC placeholders and task lifecycle guards; panel identity preserved.")
