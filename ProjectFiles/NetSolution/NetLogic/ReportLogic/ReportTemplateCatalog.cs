using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FTOptix.Core;
using FTOptix.HMIProject;
using FTOptix.Report;
using FTOptix.Store;
using UAManagedCore;

namespace ReportBuilderRuntime
{
    public sealed class ReportTemplateInfo
    {
        public IUAObjectType Type { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public ReportRegion Region { get; set; }
        public string Contract { get; set; }
        public bool IsTable { get; set; }
        public string Error { get; set; }
        public List<ReportFieldDescriptor> Fields { get; set; }

        public ReportComponentDefinition CreateComponent()
        {
            ReportDefinition.Require(Error == null, Error);
            return new ReportComponentDefinition
            {
                Region = Region,
                TemplateKey = Key,
                TemplateName = Name,
                Contract = Contract,
                Fields = Fields.Select(f => f.CreateDefinition()).ToList(),
                Table = IsTable ? new ReportTableDefinition() : null
            };
        }
    }

    public sealed class ReportModelSource
    {
        public string Key { get; set; }
        public string Path { get; set; }
        public IUAVariable Variable { get; set; }
    }

    public sealed class ReportTemplateCatalog
    {
        private readonly IUAObject templates;
        private readonly IUAObject modelRoot;
        private readonly Lazy<IReadOnlyList<ReportTemplateInfo>> templateSnapshot;
        private readonly Func<IReadOnlyList<Store>> dataSources;
        public Store Store { get; }

        public ReportTemplateCatalog(IUAObject templates, IUAObject modelRoot, Store store,
            Func<IReadOnlyList<Store>> dataSources = null)
        {
            this.templates = templates;
            this.modelRoot = modelRoot;
            Store = store;
            this.dataSources = dataSources ?? (() => new[] { Store });
            templateSnapshot = new Lazy<IReadOnlyList<ReportTemplateInfo>>(ReadTemplates);
        }

        public IReadOnlyList<ReportTemplateInfo> Templates() => templateSnapshot.Value;

        private IReadOnlyList<ReportTemplateInfo> ReadTemplates()
        {
            var result = new List<ReportTemplateInfo>();
            foreach (ReportRegion region in Enum.GetValues<ReportRegion>())
            {
                var container = templates.GetObject(region.ToString())
                    ?? throw new InvalidOperationException("Missing template region: " + region);
                foreach (var type in container.Children.OfType<IUAObjectType>())
                {
                    bool table = type.IsSubTypeOf(FTOptix.Report.ObjectTypes.DataGridSection);
                    bool compatible = region == ReportRegion.Sections
                        ? table || type.IsSubTypeOf(FTOptix.Report.ObjectTypes.PanelSection)
                        : type.IsSubTypeOf(FTOptix.Report.ObjectTypes.ReportPanel);
                    ReportDefinition.Require(compatible, "Incompatible report template: " + type.BrowseName);
                    var info = new ReportTemplateInfo
                    {
                        Type = type,
                        Key = StableId(type),
                        Name = type.BrowseName,
                        Region = region,
                        IsTable = table,
                        Fields = new List<ReportFieldDescriptor>()
                    };
                    try
                    {
                        info.Fields = ReadFields(type);
                        info.Contract = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                            StableId(type) + "|" + table + "|" + string.Join("|", info.Fields.OrderBy(f => f.FieldKey)
                                .Select(f => f.FieldKey + ":" + f.Path)))));
                    }
                    catch (InvalidOperationException exception)
                    {
                        info.Error = type.BrowseName + ": " + exception.Message;
                        Log.Warning(nameof(ReportTemplateCatalog), info.Error);
                    }
                    result.Add(info);
                }
            }
            return result.AsReadOnly();
        }

        public ReportTemplateInfo Resolve(ReportComponentDefinition component)
        {
            var template = Templates().SingleOrDefault(t => t.Key == component.TemplateKey && t.Region == component.Region)
                ?? throw new InvalidOperationException("The saved template no longer exists: " + component.TemplateName);
            ReportDefinition.Require(template.Error == null, template.Error);
            ReportDefinition.Require(template.Contract == component.Contract, "The template fields changed. Re-add or migrate: " + template.Name);
            ReportDefinition.Require(template.Fields.Select(f => f.FieldKey).OrderBy(k => k).SequenceEqual(
                component.Fields.Select(f => f.FieldKey).OrderBy(k => k)), "The component fields do not match the template.");
            return template;
        }

        private static List<ReportFieldDescriptor> ReadFields(IUAObjectType type)
        {
            var labels = Labels(type).ToList();
            var result = labels.Select(item =>
            {
                string key = Convert.ToString(RawValue(item.Label.GetVariable("FieldKey")), CultureInfo.InvariantCulture);
                ReportDefinition.Require(!string.IsNullOrWhiteSpace(key) && key != "0", "Invalid graphic Label FieldKey: " + item.Path);
                string system = Convert.ToString(RawValue(item.Label.GetVariable("SystemValue")), CultureInfo.InvariantCulture);
                ReportValueMode mode = ReportValueMode.Inherit;
                if (!string.IsNullOrEmpty(system))
                    ReportDefinition.Require(Enum.TryParse(system, false, out mode) && Enum.IsDefined(mode), "Invalid SystemValue: " + item.Path);
                return new ReportFieldDescriptor { FieldKey = key, Path = item.Path, EditorName = item.Path, Text = Text(item.Label.TextVariable), Mode = mode };
            }).ToList();
            ReportDefinition.Require(result.Select(f => f.FieldKey).Distinct().Count() == result.Count, "Duplicate graphic Label FieldKey.");
            var parameterKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parameter in type.Children.OfType<IUAVariable>().Where(v =>
                v.GetVariable("StaticText") != null || v.GetVariable("OutputText") != null))
            {
                string key = StringProperty(parameter, "FieldKey");
                ReportDefinition.Require(key != "0" && parameterKeys.Add(key), parameter.BrowseName + ": FieldKey must be unique and not 0.");
                var target = result.SingleOrDefault(f => f.FieldKey == key)
                    ?? throw new InvalidOperationException(parameter.BrowseName + ": FieldKey does not match a graphic Label.");
                string editorName = StringProperty(parameter, "EditorName");
                ReportDefinition.Require(editorName != "0", parameter.BrowseName + ": EditorName must describe the field.");
                var allowed = ReportFieldDescriptor.ParseAllowedModes(StringProperty(parameter, "AllowedModes"));
                string sourceMode = StringProperty(parameter, "SourceMode");
                ReportDefinition.Require(Enum.TryParse(sourceMode, false, out ReportValueMode mode)
                    && Enum.IsDefined(mode) && allowed.Contains(mode), parameter.BrowseName + ": invalid default SourceMode.");
                string expected = OptionalString(parameter, "ExpectedDataType", "BaseDataType");
                ReportDefinition.Require(new[] { "BaseDataType", "String", "Numeric", "DateTime", "Boolean" }.Contains(expected),
                    parameter.BrowseName + ": unsupported ExpectedDataType.");
                StringProperty(parameter, "OutputText", true);
                string sourceKey = "";
                var sourceTag = parameter.GetVariable("SourceTag");
                if (RawValue(sourceTag) is object rawPointer)
                {
                    ReportDefinition.Require(rawPointer is NodeId, parameter.BrowseName + ": SourceTag must contain a NodeId.");
                    var id = (NodeId)rawPointer;
                    if (!id.IsEmpty)
                    {
                        var variable = InformationModel.Get(id) as IUAVariable
                            ?? throw new InvalidOperationException(parameter.BrowseName + ": SourceTag is not a variable.");
                        sourceKey = StableId(variable);
                    }
                }
                var requiredVariable = parameter.GetVariable("Required");
                ReportDefinition.Require(requiredVariable == null || RawValue(requiredVariable) is bool,
                    parameter.BrowseName + ": Required must contain a Boolean.");
                result[result.IndexOf(target)] = new ReportFieldDescriptor
                {
                    FieldKey = key,
                    Path = target.Path,
                    ParameterPath = NodePath.EscapeNodePathBrowseName(parameter.BrowseName),
                    EditorName = editorName,
                    Text = StringProperty(parameter, "StaticText", true),
                    Mode = mode,
                    AllowedModes = allowed,
                    SourceKey = sourceKey,
                    ExpectedDataType = expected,
                    Required = requiredVariable != null && (bool)RawValue(requiredVariable),
                    Format = OptionalString(parameter, "Format", ""),
                    Unit = OptionalString(parameter, "Unit", "")
                };
            }
            return result;
        }

        private static string StringProperty(IUANode parent, string name, bool allowEmpty = false)
        {
            var variable = parent.GetVariable(name);
            object raw = RawValue(variable);
            ReportDefinition.Require(raw is string, parent.BrowseName + ": missing String parameter " + name);
            string value = (string)raw;
            ReportDefinition.Require(allowEmpty || !string.IsNullOrWhiteSpace(value), parent.BrowseName + ": empty " + name);
            return value;
        }

        private static string OptionalString(IUANode parent, string name, string defaultValue) =>
            parent.GetVariable(name) == null ? defaultValue : StringProperty(parent, name, true);

        private static object RawValue(IUAVariable variable) => variable?.Value?.Value;

        public IReadOnlyList<ReportModelSource> ModelSources()
        {
            var result = new List<ReportModelSource>();
            CollectModel(modelRoot, modelRoot.BrowseName, result);
            return result;
        }

        private static void CollectModel(IUANode node, string path, List<ReportModelSource> result)
        {
            if (node is IUAVariable variable)
            {
                result.Add(new ReportModelSource { Key = StableId(variable), Path = path, Variable = variable });
                return;
            }
            foreach (var child in node.Children.Where(n => n is IUAObject || n is IUAVariable))
                CollectModel(child, path + "/" + child.BrowseName, result);
        }

        public IUAVariable ResolveModel(string key) => ModelSources().SingleOrDefault(s => s.Key == key)?.Variable
            ?? throw new InvalidOperationException("The selected Model source no longer exists.");

        public object ReadModelValue(ReportFieldDefinition field, ReportFieldDescriptor descriptor)
        {
            var variable = ResolveModel(field.SourceKey);
            object value = RawValue(variable);
            if (value is Array array)
            {
                ReportDefinition.Require(array.Rank == 1 && field.ArrayIndex >= 0 && field.ArrayIndex < array.Length,
                    descriptor.EditorName + ": select a valid one-dimensional array index.");
                value = array.GetValue(field.ArrayIndex);
            }
            else
                ReportDefinition.Require(field.ArrayIndex == -1, descriptor.EditorName + ": a scalar source must not have an array index.");
            if (value is LocalizedText localized)
                value = localized.Text;
            descriptor.ValidateValue(value);
            return value;
        }

        public string DefaultSourceId => StableId(Store);

        public IReadOnlyList<Store> DataSources() => dataSources();

        public Store ResolveStore(string sourceId)
        {
            string key = string.IsNullOrEmpty(sourceId) ? DefaultSourceId : sourceId;
            return DataSources().SingleOrDefault(source => StableId(source) == key)
                ?? throw new InvalidOperationException("所选数据库不存在或未在 DataSources 中开放。 / Store missing or not allowed by DataSources: " + key);
        }

        public Table ResolveTable(string sourceId, string name) => ResolveStore(sourceId).Tables.Get<Table>(NodePath.EscapeNodePathBrowseName(name))
            ?? throw new InvalidOperationException("The selected database table no longer exists: " + name);

        public IReadOnlyList<string> Columns(string sourceId, string table) => ResolveTable(sourceId, table).GetObject("Columns").Children
            .OfType<IUAVariable>().Select(v => v.BrowseName).ToList();

        public static string StableId(IUANode node) => node.Context.GetNamespaceUri(node.NodeId.NamespaceIndex)
            + "|" + node.NodeId.IdTypeShortString + "=" + Convert.ToString(node.NodeId.Id, CultureInfo.InvariantCulture);

        public static string Text(IUAVariable variable) => RawValue(variable) is LocalizedText localized
            ? localized.Text : Convert.ToString(RawValue(variable), CultureInfo.InvariantCulture);

        public static IEnumerable<(string Path, ReportLabel Label)> Labels(IUANode root, string prefix = "")
        {
            foreach (var child in root.Children)
            {
                string path = prefix + NodePath.EscapeNodePathBrowseName(child.BrowseName);
                if (child is ReportLabel label)
                    yield return (path, label);
                if (child is IUAObject && child is not IUAObjectType)
                    foreach (var nested in Labels(child, path + "/"))
                        yield return nested;
            }
        }
    }
}
