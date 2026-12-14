using System;
using System.Collections.Generic;
using System.Linq;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.Store;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;

public class CreateBatchProcessTable : BaseNetLogic
{
    private const string LogCategory = nameof(CreateBatchProcessTable);
    private const string PhaseTablePath = "DataStores/PhaseParametersDB/Tables/PhaseType1";
    private static readonly HashSet<string> ReservedPhaseColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "PhaseParameterInfoID", "PhaseTemplateTypeID", "TypeID"
    };

    [ExportMethod]
    public void GenerateColumns()
    {
        var targetTable = (LogicObject.Owner as Store)?.Tables.Get<Table>("BatchProcessLog");
        var targetColumns = targetTable?.GetObject("Columns");
        var phaseColumns = Project.Current.Get<Table>(PhaseTablePath)?.GetObject("Columns");
        if (targetColumns == null || phaseColumns == null)
        {
            Log.Error(LogCategory, "找不到 BatchProcessLog 或 PhaseType1 的 Columns，请检查项目配置。");
            return;
        }

        var parameters = phaseColumns.Children.OfType<StoreColumn>()
            .Where(column => !ReservedPhaseColumns.Contains(column.BrowseName))
            .ToList();
        if (parameters.Count == 0)
        {
            Log.Error(LogCategory, "PhaseType1 没有可复制的业务参数列。");
            return;
        }

        var expected = new List<(string Name, NodeId DataType)>
        {
            ("BatchID", OpcUa.DataTypes.Int32),
            ("BatchName", OpcUa.DataTypes.String),
            ("RecipeID", OpcUa.DataTypes.String),
            ("RecipeName", OpcUa.DataTypes.String),
            ("OperationName", OpcUa.DataTypes.String),
            ("PhaseName", OpcUa.DataTypes.String),
            ("TransitionTime", OpcUa.DataTypes.DateTime),
            ("SampleTime", OpcUa.DataTypes.DateTime)
        };
        expected.AddRange(parameters.Select(column => (column.BrowseName, BatchProcessDataLog.GetLogParameterType(column))));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<(string Name, NodeId DataType)>();
        var columnsToRetype = new List<(StoreColumn Column, NodeId DataType)>();
        foreach (var (name, dataType) in expected)
        {
            if (!seen.Add(name))
            {
                Log.Error(LogCategory, $"目标列名重复：{name}。未修改表结构。");
                return;
            }

            var existing = targetColumns.Children.FirstOrDefault(
                child => string.Equals(child.BrowseName, name, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
                missing.Add((name, dataType));
            else if (existing is StoreColumn legacy && legacy.BrowseName == name
                && ((name == "BatchID" && legacy.DataType == OpcUa.DataTypes.Int16)
                    || (dataType == OpcUa.DataTypes.Boolean && legacy.DataType == OpcUa.DataTypes.Int32)))
                columnsToRetype.Add((legacy, dataType));
            else if (existing is not StoreColumn column || column.BrowseName != name || column.DataType != dataType)
            {
                Log.Error(LogCategory, $"现有列 {existing.BrowseName} 与预期列 {name} 的名称或类型不匹配。未修改表结构。");
                return;
            }
        }

        foreach (var (column, dataType) in columnsToRetype)
        {
            column.DataType = dataType;
            Log.Info(LogCategory, $"已更新 BatchProcessLog.{column.BrowseName} 类型为 {dataType}。");
        }

        foreach (var (name, dataType) in missing)
        {
            var column = InformationModel.Make<StoreColumn>(name);
            column.DataType = dataType;
            targetColumns.Add(column);
        }

        Log.Info(LogCategory, $"BatchProcessLog：核对 {expected.Count} 列，新增 {missing.Count} 列。");
    }

    [ExportMethod]
    public void Method1()
    {
        // Insert code to be executed by the method
    }
}
