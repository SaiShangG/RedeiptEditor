using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ReportBuilderRuntime
{
    public enum ReportRegion { Header, Sections, Footer }
    public enum ReportComponentKind { Template, PageBreak }
    public enum ReportValueMode { Inherit, StaticText, ModelValue, DatabaseScalar, PageNumber, PageCount, PrintDateTime }

    public sealed class ReportDefinition
    {
        public int SchemaVersion { get; set; } = 1;
        public Guid ReportId { get; set; } = Guid.NewGuid();
        public int Revision { get; set; }
        public string Name { get; set; } = "New report";
        public string LocaleId { get; set; } = "en-US";
        public List<ReportComponentDefinition> Components { get; set; } = new List<ReportComponentDefinition>();

        public void ValidateShape()
        {
            Require(SchemaVersion == 1, "Unsupported report schema version.");
            Require(ReportId != Guid.Empty && Revision >= 0, "Invalid report identity or revision.");
            Require(!string.IsNullOrWhiteSpace(Name) && Name.Length <= 200, "Report name must contain 1-200 characters.");
            Require(LocaleId == "en-US", "This project currently configures only the en-US locale.");
            Require(Components != null && Components.Count > 0, "Add at least one report component.");
            Require(Components.All(c => c != null) && Components.Select(c => c.InstanceId).Distinct().Count() == Components.Count,
                "Component identities must be unique.");
            foreach (var component in Components)
            {
                Require(component.InstanceId != Guid.Empty && Enum.IsDefined(component.Region) && Enum.IsDefined(component.Kind),
                    "Invalid component identity, region or kind.");
                Require(component.Width == null || double.IsFinite(component.Width.Value) && component.Width > 0 && component.Width <= 190,
                    "Component width must be greater than 0 and at most 190 mm.");
                Require(component.Height == null || double.IsFinite(component.Height.Value) && component.Height > 0 && component.Height <= 277,
                    "Component height must be greater than 0 and at most 277 mm.");
                Require(double.IsFinite(component.SpacingBefore) && component.SpacingBefore >= 0 && component.SpacingBefore <= 100
                    && double.IsFinite(component.SpacingAfter) && component.SpacingAfter >= 0 && component.SpacingAfter <= 100,
                    "Spacing before and after must be 0-100 mm.");
                if (component.Kind == ReportComponentKind.PageBreak)
                {
                    Require(component.Region == ReportRegion.Sections, "Page breaks belong only to body sections.");
                    Require(component.Fields != null && component.Fields.Count == 0 && component.Table == null
                        && component.Width == null && component.Height == null
                        && component.SpacingBefore == 0 && component.SpacingAfter == 0
                        && string.IsNullOrEmpty(component.TemplateKey) && string.IsNullOrEmpty(component.Contract),
                        "A page break cannot contain template fields or data bindings.");
                    continue;
                }
                Require(!string.IsNullOrEmpty(component.TemplateKey) && !string.IsNullOrEmpty(component.Contract),
                    "The component has no template identity.");
                Require(component.Fields != null && component.Fields.All(f => f != null), "Missing field definitions.");
                Require(component.Fields.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() == component.Fields.Count,
                    "Duplicate field identities.");
                foreach (var field in component.Fields)
                {
                    Require(!string.IsNullOrWhiteSpace(field.Path) && Enum.IsDefined(field.Mode), "Invalid field path or mode.");
                    Require(field.FontSize == null || double.IsFinite(field.FontSize.Value) && field.FontSize >= 6 && field.FontSize <= 36,
                        "Field font size must be 6-36 points.");
                    Require(field.ArrayIndex >= -1, "Array index must be -1 (scalar) or a nonnegative index.");
                    Require(field.Text != null && field.Format != null && field.Unit != null, "Field text, format and unit cannot be null.");
                    if (field.Mode == ReportValueMode.ModelValue)
                        Require(!string.IsNullOrEmpty(field.SourceKey), "Select a Model source.");
                    if (field.Mode == ReportValueMode.DatabaseScalar)
                        Require(!string.IsNullOrEmpty(field.SourceField) && component.Table != null, "Configure the database field and table.");
                }
                if (component.Table != null)
                {
                    var table = component.Table;
                    Require(!string.IsNullOrWhiteSpace(table.TableName), "Select a database table.");
                    Require(table.MaxRows >= 1 && table.MaxRows <= 10000, "Maximum output rows must be 1-10000.");
                    Require(table.FromUtc == null || table.FromUtc.Value.Offset == TimeSpan.Zero, "Start time must be UTC.");
                    Require(table.ToUtc == null || table.ToUtc.Value.Offset == TimeSpan.Zero, "End time must be UTC.");
                    Require(table.FromUtc == null || table.ToUtc == null || table.FromUtc < table.ToUtc,
                        "Start time must be earlier than end time.");
                    Require(table.FromUtc == null && table.ToUtc == null || !string.IsNullOrEmpty(table.TimeColumn),
                        "A time window requires a time column.");
                    Require(table.Columns != null && table.Columns.All(c => c != null), "Missing column mappings.");
                    Require(table.Columns.Select(c => c.ColumnId).Distinct().Count() == table.Columns.Count, "Duplicate column identities.");
                    foreach (var column in table.Columns)
                    {
                        Require(column.ColumnId != Guid.Empty && !string.IsNullOrEmpty(column.SourceField), "Select each mapped field.");
                        Require(column.Title != null && column.Format != null && column.Unit != null, "Column text cannot be null.");
                        Require(double.IsFinite(column.Width) && column.Width >= 10 && column.Width <= 190,
                            "Column width must be 10-190 mm.");
                    }
                }
            }
        }

        public void ValidateForGeneration()
        {
            ValidateShape();
            var sections = Components.Where(c => c.Region == ReportRegion.Sections).ToList();
            Require(sections.Any(c => c.Kind == ReportComponentKind.Template),
                "Add a body section before generating a complete PDF report.");
            for (int i = 0; i < sections.Count; i++)
                if (sections[i].Kind == ReportComponentKind.PageBreak)
                    Require(i > 0 && i < sections.Count - 1
                        && sections[i - 1].Kind != ReportComponentKind.PageBreak
                        && sections[i + 1].Kind != ReportComponentKind.PageBreak,
                        "Page break " + (i + 1) + " must be between two body sections, not first, last or consecutive.");
        }

        public static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }

    public sealed class ReportComponentDefinition
    {
        public Guid InstanceId { get; set; } = Guid.NewGuid();
        public ReportRegion Region { get; set; }
        public ReportComponentKind Kind { get; set; } = ReportComponentKind.Template;
        public string TemplateKey { get; set; }
        public string TemplateName { get; set; }
        public string Contract { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
        public double SpacingBefore { get; set; }
        public double SpacingAfter { get; set; }
        public List<ReportFieldDefinition> Fields { get; set; } = new List<ReportFieldDefinition>();
        public ReportTableDefinition Table { get; set; }
    }

    internal static class ReportLayout
    {
        public static (double Start, double Length) ResolveAxis(double parentLength, double length,
            double startMargin, double endMargin, int alignment) => alignment switch
            {
                0 => (startMargin, length),
                1 => (parentLength - endMargin - length, length),
                2 => ((parentLength - length + startMargin - endMargin) / 2, length),
                3 => (startMargin, Math.Max(0, parentLength - startMargin - endMargin)),
                _ => throw new InvalidOperationException("Unsupported report alignment.")
            };
    }

    public sealed class ReportFieldDefinition
    {
        public string Path { get; set; }
        public ReportValueMode Mode { get; set; }
        public string Text { get; set; } = "";
        public string SourceKey { get; set; } = "";
        public int ArrayIndex { get; set; } = -1;
        public string SourceField { get; set; } = "";
        public string Format { get; set; } = "";
        public string Unit { get; set; } = "";
        public double? FontSize { get; set; }
    }

    public sealed class ReportTableDefinition
    {
        public string SourceId { get; set; } = "";
        public string TableName { get; set; } = "";
        public string TimeColumn { get; set; } = "Timestamp";
        public DateTimeOffset? FromUtc { get; set; }
        public DateTimeOffset? ToUtc { get; set; }
        public bool Descending { get; set; }
        public int MaxRows { get; set; } = 10;
        public List<ReportColumnDefinition> Columns { get; set; } = new List<ReportColumnDefinition>();

        public int ParseMaxRowsInput(string text)
        {
            int value = MaxRows;
            bool valid = string.IsNullOrWhiteSpace(text)
                || int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            ReportDefinition.Require(valid && value >= 1 && value <= 10000,
                "Maximum output rows must be an integer from 1 to 10000. Input: '" + text + "'.");
            return value;
        }

        public (int Count, string Warning) LimitRowCount(int rowCount)
        {
            ReportDefinition.Require(rowCount > 0, "The database query returned no rows.");
            if (rowCount <= MaxRows)
                return (rowCount, null);
            string order = Descending ? "DESC" : "ASC";
            return (MaxRows,
                $"Partial data: table '{TableName}' matched at least {rowCount} rows. Only the first {MaxRows} rows ordered by {TimeColumn} {order} were exported; remaining records are not included.");
        }

        internal string BuildQuery(IEnumerable<string> fields, int limit, bool latest)
        {
            ReportDefinition.Require(!string.IsNullOrEmpty(TimeColumn), "Select a time field before exporting time-ordered rows.");
            string query = "SELECT " + string.Join(", ", fields.Distinct(StringComparer.Ordinal).Select(Quote))
                + " FROM " + Quote(TableName);
            var conditions = new List<string>();
            if (FromUtc.HasValue)
                conditions.Add(Quote(TimeColumn) + " >= " + DateLiteral(FromUtc.Value));
            if (ToUtc.HasValue)
                conditions.Add(Quote(TimeColumn) + " < " + DateLiteral(ToUtc.Value));
            if (conditions.Count > 0)
                query += " WHERE " + string.Join(" AND ", conditions);
            query += " ORDER BY " + Quote(TimeColumn) + (latest || Descending ? " DESC" : " ASC");
            return query + " LIMIT " + limit.ToString(CultureInfo.InvariantCulture);
        }

        private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
        private static string DateLiteral(DateTimeOffset time) => "'" + time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "'";
    }

    public sealed class ReportColumnDefinition
    {
        public Guid ColumnId { get; set; } = Guid.NewGuid();
        public string Title { get; set; } = "";
        public string SourceField { get; set; } = "";
        public string Format { get; set; } = "";
        public string Unit { get; set; } = "";
        public double Width { get; set; } = 40;
        public bool Visible { get; set; } = true;
    }

    public static class ReportJson
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            TypeInfoResolver = CreateFieldResolver(),
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly JsonSerializerOptions ContentOptions = CreateContentOptions();

        private static JsonSerializerOptions CreateContentOptions()
        {
            var resolver = CreateFieldResolver();
            resolver.Modifiers.Add(typeInfo =>
            {
                if (typeInfo.Type == typeof(ReportDefinition))
                    typeInfo.Properties.Single(property => property.Name == "revision").Get = _ => 0;
            });
            return new JsonSerializerOptions(Options) { TypeInfoResolver = resolver };
        }

        private static DefaultJsonTypeInfoResolver CreateFieldResolver()
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(typeInfo =>
            {
                if (typeInfo.Type != typeof(ReportFieldDefinition))
                    return;
                var obsoleteIdentity = typeInfo.CreateJsonPropertyInfo(typeof(JsonElement), "fieldKey");
                obsoleteIdentity.Set = (_, _) => { };
                obsoleteIdentity.ShouldSerialize = (_, _) => false;
                typeInfo.Properties.Add(obsoleteIdentity);
            });
            return resolver;
        }

        public static string ContentKey(ReportDefinition definition) => JsonSerializer.Serialize(definition, ContentOptions);

        public static ReportDefinition Clone(ReportDefinition definition) =>
            Read(JsonSerializer.Serialize(definition, Options));

        public static ReportDefinition Read(string json) =>
            JsonSerializer.Deserialize<ReportDefinition>(json, Options)
                ?? throw new InvalidOperationException("The report definition is null.");

        public static string FormatValue(object value, string format, string unit, CultureInfo culture)
        {
            if (value == null || value == DBNull.Value)
                return "[NULL]";
            if (value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f))
                throw new InvalidOperationException("The source value is not finite.");
            string text = value is IFormattable formattable
                ? formattable.ToString(string.IsNullOrEmpty(format) ? null : format, culture)
                : Convert.ToString(value, culture);
            return string.IsNullOrEmpty(unit) ? text : text + " " + unit;
        }
    }
}
