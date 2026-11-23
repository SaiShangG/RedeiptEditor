from pathlib import Path
import yaml

root = Path(__file__).resolve().parents[3]
data = yaml.safe_load((root / "Nodes" / "Reports" / "Reports.yaml").read_text(encoding="utf-8-sig"))
library = next(node for node in data["Children"] if node.get("Name") == "ReportTemplates")
header = next(node for node in library["Children"] if node.get("Name") == "Header")
template = next(node for node in header["Children"] if node.get("Name") == "HeaderT4")
assert template["Id"] == "g=97e94155f3041d9c2cd3097b4be74b80"
rectangle = next(node for node in template["Children"] if node.get("Name") == "Rectangle1")
keys = set()
expected_names = ["\u7cfb\u7edf\u540d\u79f0", "\u90e8\u95e8\u540d\u79f0", "\u62a5\u8868\u6807\u9898", "\u8bbe\u5907\u7f16\u53f7"]
for index in range(1, 5):
    parameter = next(node for node in template["Children"] if node.get("Name") == f"Label{index}")
    label = next(node for node in rectangle["Children"] if node.get("Name") == f"Label{index}")
    props = {node["Name"]: node for node in parameter["Children"]}
    graphic = {node["Name"]: node for node in label["Children"]}
    key = props["FieldKey"]["Value"]
    assert key != "0" and key not in keys and key == graphic["FieldKey"]["Value"]
    keys.add(key)
    assert props["EditorName"]["Value"] == expected_names[index - 1]
    assert props["AllowedModes"]["Value"] == ("StaticText,ModelValue" if index == 4 else "StaticText")
    assert props["SourceMode"]["Value"] == "StaticText"
    assert props["OutputText"]["Value"] == props["StaticText"]["Value"]
    assert props["OutputText"].get("AccessLevel") in {None, "Read"}
    assert props["SourceTag"]["DataType"] == "NodeId"
    assert parameter.get("ModellingRule") in {None, "Mandatory"}
    assert all(node.get("ModellingRule") in {None, "Mandatory"} for node in props.values())
    assert any(node.get("Value") == f"../../../Label{index}/OutputText@Value" for node in graphic["Text"]["Children"])
print("PASS: HeaderT4 has four named parameters, stable matching keys, allowed modes, Tag references and instance-local output links.")
