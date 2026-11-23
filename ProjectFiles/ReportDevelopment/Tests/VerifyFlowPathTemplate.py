from pathlib import Path
from uuid import NAMESPACE_URL, uuid5
import yaml


def children(node):
    result = {child["Name"]: child for child in node.get("Children", []) if "Name" in child}
    assert len(result) == len([child for child in node.get("Children", []) if "Name" in child])
    return result


root = Path(__file__).resolve().parents[3]
data = yaml.safe_load((root / "Nodes" / "Reports" / "Reports.yaml").read_text(encoding="utf-8-sig"))
library = children(data)["ReportTemplates"]
sections = children(library)["Sections"]
assert sections["Type"] == "ReportColumnLayout"
template = children(sections)["FlowPathSection"]
identity_prefix = "RedeiptEditor/Reports/ReportTemplates/Sections/FlowPathSection/"
assert template["Id"] == "g=" + uuid5(NAMESPACE_URL, identity_prefix + "FlowPathSection").hex
assert template["Supertype"] == "PanelSection"
assert template["ReferenceType"] == "HasComponent"
props = children(template)
assert props["Width"]["Value"] == 46.0
assert props["Height"]["Value"] == 59.0
cells = [node for node in template["Children"] if node.get("Type") == "ReportRectangle"]
assert len(cells) == 15
assert set(props) == {"Width", "Height"} | {cell["Name"] for cell in cells}

rows = [
    ("XV101", "XV351"),
    ("XV401", "XV701"),
    ("XV402", "XV531"),
    ("XV201", "XV601"),
    ("XV602", "XV511"),
    ("XV521", "XV901"),
    ("XV301", ""),
]
expected = [("HeaderCell", "Title", "Flow Path", 0.0, 0.0, 46.0, 6.5)]
for row, values in enumerate(rows):
    for column, text in enumerate(values):
        name = text or "Empty"
        expected.append((name + "Cell", name, text, column * 23.0, 6.5 + row * 7.5, 23.0, 7.5))

keys = set()
for cell_name, identity, text, x, y, width, height in expected:
    cell = props[cell_name]
    assert cell["Type"] == "ReportRectangle"
    assert cell.get("ModellingRule") in {None, "Mandatory"}
    cell_props = children(cell)
    labels = [node for node in cell["Children"] if node.get("Type") == "ReportLabel"]
    assert len(labels) == 1
    assert all(node.get("Type") in {"BaseDataVariableType", "BaseVariableType", "ReportLabel"} for node in cell["Children"])
    for name, value in {"TopMargin": y, "Width": width, "Height": height}.items():
        assert cell_props[name].get("Value", 0) == value, (cell_name, name)
        assert cell_props[name]["DataType"] == "Size"
    alignment = cell_props["HorizontalAlignment"].get("Value", 0)
    assert alignment == (3 if identity == "Title" else 0 if x == 0 else 1)
    left = cell_props["LeftMargin"].get("Value", 0)
    right = cell_props.get("RightMargin", {}).get("Value", 0)
    actual_x = props["Width"]["Value"] - right - width if alignment == 1 else left
    assert actual_x == x, (cell_name, "horizontal position")
    if alignment == 3:
        assert props["Width"]["Value"] - left - right == width
    assert 0 <= x < x + width <= props["Width"]["Value"]
    assert 0 <= y < y + height <= props["Height"]["Value"]
    assert cell_props["BorderThickness"]["Value"] == 0.25
    assert cell_props["BorderColor"]["Value"] == "#000000"
    assert cell_props["FillColor"]["Value"] == ("#f5f5f5" if identity == "Title" else "#ffffff")
    label = labels[0]
    assert label.get("ModellingRule") in {None, "Mandatory"}
    label_props = children(label)
    assert label_props["Text"].get("Value", {"LocaleId": "en-US", "Text": ""}) == {"LocaleId": "en-US", "Text": text}
    assert label_props["Width"]["Value"] == width
    assert label_props["Height"]["Value"] == height
    assert label_props["TextHorizontalAlignment"]["Value"] == 1
    assert label_props["TextVerticalAlignment"]["Value"] == 1
    assert label_props["FontFamily"]["DataType"] == "Font"
    assert label_props["FontSize"]["Value"] == (9.0 if identity == "Title" else 10.0)
    emphasized = identity in {"Title", "XV401"}
    assert label_props["FontWeight"]["DataType"] == "FontWeightEnum"
    assert label_props["FontWeight"]["Value"] == (700 if emphasized else 400)
    assert label_props["TextColor"]["Value"] == "#000000"
    assert label_props["HorizontalAlignment"]["Value"] == 3
    assert label_props["VerticalAlignment"]["Value"] == 3
    assert label_props["WordWrap"].get("Value", False) is False
    key = label_props["FieldKey"]["Value"]
    assert key == str(uuid5(NAMESPACE_URL, identity_prefix + identity))
    assert key not in keys
    keys.add(key)

assert children(sections)["SectionTemplate1"]["Id"] == "g=9e9c92627a76357936670fff321cb385"
assert children(sections)["ProcessDataTable"]["Id"] == "g=3fa5ce59a934451385a87a18c1e4a25f"
print("PASS: FlowPathSection has 15 rectangle/label cells, the reference layout and styles, and unique stable field keys.")
