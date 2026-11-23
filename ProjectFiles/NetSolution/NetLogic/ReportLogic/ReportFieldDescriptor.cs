using System;
using System.Collections.Generic;
using System.Linq;

namespace ReportBuilderRuntime
{
    public sealed class ReportFieldDescriptor
    {
        public string FieldKey { get; set; }
        public string Path { get; set; }
        public string ParameterPath { get; set; }
        public string EditorName { get; set; }
        public string Text { get; set; } = "";
        public ReportValueMode Mode { get; set; } = ReportValueMode.Inherit;
        public IReadOnlyList<ReportValueMode> AllowedModes { get; set; } = Enum.GetValues<ReportValueMode>();
        public string SourceKey { get; set; } = "";
        public int ArrayIndex { get; set; } = -1;
        public string Format { get; set; } = "";
        public string Unit { get; set; } = "";
        public bool Required { get; set; }
        public string ExpectedDataType { get; set; } = "BaseDataType";

        public ReportFieldDefinition CreateDefinition() => new ReportFieldDefinition
        {
            FieldKey = FieldKey, Path = Path, Text = Text, Mode = Mode, SourceKey = SourceKey,
            ArrayIndex = ArrayIndex, Format = Format, Unit = Unit
        };

        public ReportValueMode ResolveMode(ReportValueMode configured)
        {
            var mode = configured == ReportValueMode.Inherit ? Mode : configured;
            ReportDefinition.Require(AllowedModes.Contains(mode), EditorName + ": the source mode is not allowed by this template.");
            return mode;
        }

        public void ValidateValue(object value)
        {
            if (value == null || value == DBNull.Value)
            {
                ReportDefinition.Require(!Required, EditorName + ": the required source has no value.");
                return;
            }
            ReportDefinition.Require(!Required || value is not string text || !string.IsNullOrWhiteSpace(text),
                EditorName + ": the required text is empty.");
            bool number = value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
            bool valid = ExpectedDataType switch
            {
                "String" => value is string,
                "Numeric" => number,
                "DateTime" => value is DateTime or DateTimeOffset,
                "Boolean" => value is bool,
                "BaseDataType" => value is string or bool or DateTime or DateTimeOffset or Guid || number,
                _ => false
            };
            ReportDefinition.Require(valid, EditorName + ": expected " + ExpectedDataType + ", received " + value.GetType().Name + ".");
        }

        public static IReadOnlyList<ReportValueMode> ParseAllowedModes(string text)
        {
            ReportDefinition.Require(!string.IsNullOrWhiteSpace(text), "AllowedModes must not be empty.");
            var result = new List<ReportValueMode>();
            foreach (string token in text.Split(',').Select(t => t.Trim()))
            {
                ReportDefinition.Require(Enum.TryParse(token, false, out ReportValueMode mode)
                    && Enum.IsDefined(mode) && token == mode.ToString() && mode != ReportValueMode.Inherit,
                    "Invalid AllowedModes entry: " + token);
                ReportDefinition.Require(!result.Contains(mode), "Duplicate AllowedModes entry: " + token);
                result.Add(mode);
            }
            return result;
        }
    }
}
