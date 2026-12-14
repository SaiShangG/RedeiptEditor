from pathlib import Path
import yaml

root = Path(__file__).resolve().parents[3]
data = yaml.safe_load((root / "Nodes" / "Reports" / "Reports.yaml").read_text(encoding="utf-8-sig"))
library = next(node for node in data["Children"] if node.get("Name") == "ReportTemplates")
header = next(node for node in library["Children"] if node.get("Name") == "Header")
template = next(node for node in header["Children"] if node.get("Name") == "HeaderT4")
assert template["Id"] == "g=97e94155f3041d9c2cd3097b4be74b80"
rectangle = next(node for node in template["Children"] if node.get("Name") == "Rectangle1")
paths = set()
expected_names = ["\u7cfb\u7edf\u540d\u79f0", "\u90e8\u95e8\u540d\u79f0", "\u62a5\u8868\u6807\u9898", "\u8bbe\u5907\u7f16\u53f7"]
for index in range(1, 5):
    parameter = next(node for node in template["Children"] if node.get("Name") == f"Label{index}")
    label = next(node for node in rectangle["Children"] if node.get("Name") == f"Label{index}")
    props = {node["Name"]: node for node in parameter["Children"]}
    graphic = {node["Name"]: node for node in label["Children"]}
    path = f"{rectangle['Name']}/{label['Name']}"
    assert path not in paths
    paths.add(path)
    assert props["EditorName"]["Value"] == expected_names[index - 1]
    assert props["AllowedModes"]["Value"] == ("StaticText,ModelValue" if index == 4 else "StaticText")
    assert props["SourceMode"]["Value"] == "StaticText"
    assert props["OutputText"]["Value"] == props["StaticText"]["Value"]
    assert props["OutputText"].get("AccessLevel") in {None, "Read"}
    assert props["SourceTag"]["DataType"] == "NodeId"
    assert parameter.get("ModellingRule") in {None, "Mandatory"}
    assert all(node.get("ModellingRule") in {None, "Mandatory"} for node in props.values())
    assert any(node.get("Value") == f"../../../Label{index}/OutputText@Value" for node in graphic["Text"]["Children"])
catalog_source = (root / "ProjectFiles" / "NetSolution" / "NetLogic" / "ReportLogic" / "ReportTemplateCatalog.cs").read_text(encoding="utf-8-sig")
assert 'IUANode origin = label.TextVariable;' in catalog_source
assert 'while (path.StartsWith("../", StringComparison.Ordinal))' in catalog_source
assert 'origin = origin.Owner;' in catalog_source
assert 'return origin.GetVariable(path);' in catalog_source

for template_name, parameter_count in [("HeaderT4", 4), ("HeaderT3", 2)]:
    template = next(node for node in header["Children"] if node.get("Name") == template_name)
    parents = {}
    labels = []

    def collect(node, parent=None):
        parents[id(node)] = parent
        if node.get("Type") == "ReportLabel":
            labels.append(node)
        for child in node.get("Children", []):
            collect(child, node)

    def linked_output(label):
        text = next((node for node in label.get("Children", []) if node["Name"] == "Text"), None)
        if text is None:
            return None
        link = next((node for node in text.get("Children", []) if node["Name"] == "DynamicLink"), None)
        if link is None:
            return None
        path = link["Value"].removesuffix("@Value")
        origin = text
        while path.startswith("../"):
            origin = parents[id(origin)]
            assert origin is not None, (template_name, label["Name"], path)
            path = path[3:]
        for name in path.split("/"):
            origin = next((node for node in origin.get("Children", []) if node["Name"] == name), None)
            if origin is None:
                return None
        return origin

    collect(template)
    parameters = [node for node in template["Children"] if any(
        child["Name"] in {"StaticText", "OutputText"} for child in node.get("Children", []))]
    assert len(parameters) == parameter_count
    for parameter in parameters:
        props = {node["Name"]: node for node in parameter["Children"]}
        assert props["EditorName"].get("Value", "").strip() not in {"", "0"}
        allowed = {value.strip() for value in props["AllowedModes"]["Value"].split(",")}
        assert allowed <= {"StaticText", "ModelValue"} and allowed
        assert props["SourceMode"]["Value"] in allowed
        assert props["OutputText"].get("Value", "") == props["StaticText"].get("Value", "")
        targets = [label for label in labels if linked_output(label) is props["OutputText"]]
        assert len(targets) == 1, (template_name, parameter["Name"], len(targets))

print("PASS: HeaderT4 and HeaderT3 parameter metadata and unique relative OutputText links; owner traversal handles both @Value and nested labels without manual field keys.")
