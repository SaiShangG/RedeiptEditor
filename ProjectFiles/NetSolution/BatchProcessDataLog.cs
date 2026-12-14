using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.Store;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;

public class BatchProcessDataLog : BaseNetLogic
{
    private const string LogCategory = nameof(BatchProcessDataLog);
    private const int SampleIntervalMs = 3000;
    private const string TablePath = "ReceiptDB.BatchProcessLog";
    private static readonly string[] ContextColumns =
    {
        "BatchName", "RecipeID", "RecipeName",
        "OperationName", "PhaseName", "TransitionTime", "SampleTime"
    };
    private static readonly HashSet<string> BooleanParameterColumns = new(StringComparer.Ordinal)
    {
        "EC1Operator", "EC2Operator", "EC3Operator", "EC1Enable", "EC2Enable", "EC3Enable"
    };

    internal static NodeId GetLogParameterType(StoreColumn source) =>
        BooleanParameterColumns.Contains(source.BrowseName) ? OpcUa.DataTypes.Boolean : source.DataType;

    internal sealed record BatchContext(int Id, string Name, int RecipeId, string RecipeName);
    internal sealed record PhaseSnapshot(string Name, IReadOnlyDictionary<string, object> Parameters);
    internal sealed record OperationSnapshot(
        BatchContext Batch, int Index, string Name, IReadOnlyList<PhaseSnapshot> Phases);

    private static OperationSnapshot downloadedOperation;
    internal static OperationSnapshot DownloadedOperation
    {
        get => Volatile.Read(ref downloadedOperation);
        set => Volatile.Write(ref downloadedOperation, value);
    }

    private PeriodicTask sampleTask;
    private IUAVariable batchRunning;
    private IUAVariable operationIndex;
    private IUAVariable phaseIndex;
    private IUAVariable allowTestRecipeFallback;
    private Table table;
    private string[] columnNames;
    private StoreColumn[] parameterColumns;
    private OperationSnapshot lastOperation;
    private bool lastOperationWasTest;
    private int lastPhaseIndex = -1;
    private readonly object transitionLock = new();
    private int? observedOperation;
    private int? observedPhase;
    private DateTime operationTransitionTime;
    private DateTime? phaseTransitionTime;
    private bool phaseZeroObserved;
    private string lastError;
    private bool waitingForRunLogged;

    public override void Start()
    {
        batchRunning = LogicObject.GetVariable("IsBatchRunning");
        operationIndex = LogicObject.GetVariable("CurrentOperationIndex");
        phaseIndex = LogicObject.GetVariable("CurrentPhaseIndex");
        allowTestRecipeFallback = LogicObject.GetVariable("AllowTestRecipeFallback");
        const string tableNodePath = "DataStores/ReceiptDB/Tables/BatchProcessLog";
        table = Project.Current.Get<Table>(tableNodePath);
        var missing = new List<string>();
        if (batchRunning == null) missing.Add("IsBatchRunning");
        if (operationIndex == null) missing.Add("CurrentOperationIndex");
        if (phaseIndex == null) missing.Add("CurrentPhaseIndex");
        if (table == null) missing.Add(tableNodePath);
        if (missing.Count > 0)
        {
            Log.Error(LogCategory, $"缺少必要采样节点：{string.Join(", ", missing)}。未启动采样。");
            return;
        }
        if (allowTestRecipeFallback == null)
            Log.Warning(LogCategory, "缺少可选变量 AllowTestRecipeFallback，测试模式关闭；正常采样不受影响。");

        var sourceColumns = Project.Current.Get<Table>("DataStores/PhaseParametersDB/Tables/PhaseType1")
            ?.GetObject("Columns")?.Children.OfType<StoreColumn>()
            .Where(c => c.BrowseName != "PhaseParameterInfoID"
                && c.BrowseName != "PhaseTemplateTypeID" && c.BrowseName != "TypeID").ToArray();
        var targetColumns = table.GetObject("Columns");
        if (sourceColumns == null || sourceColumns.Length == 0 || targetColumns == null)
        {
            Log.Error(LogCategory, "找不到 PhaseType1 业务列或 BatchProcessLog 列定义，未启动采样。");
            return;
        }

        var contextTypes = new[]
        {
            OpcUa.DataTypes.String, OpcUa.DataTypes.String, OpcUa.DataTypes.String,
            OpcUa.DataTypes.String, OpcUa.DataTypes.String, OpcUa.DataTypes.DateTime, OpcUa.DataTypes.DateTime
        };
        foreach (var (name, type) in ContextColumns.Zip(contextTypes)
            .Concat(sourceColumns.Select(c => (c.BrowseName, GetLogParameterType(c)))))
        {
            if (targetColumns.Get(name) is not StoreColumn target)
            {
                Log.Error(LogCategory, $"{TablePath} 缺少 StoreColumn {name}，未启动采样。");
                return;
            }

            if (target.DataType != type)
            {
                Log.Error(LogCategory, $"{TablePath}.{name} 实际类型={target.DataType}，预期类型={type}，未启动采样。");
                return;
            }
        }

        parameterColumns = sourceColumns.Select(c => targetColumns.Get<StoreColumn>(c.BrowseName)).ToArray();
        columnNames = ContextColumns.Concat(parameterColumns.Select(c => c.BrowseName)).ToArray();
        batchRunning.VariableChange += OnTransitionSignalChanged;
        operationIndex.VariableChange += OnTransitionSignalChanged;
        phaseIndex.VariableChange += OnTransitionSignalChanged;
        sampleTask = new PeriodicTask(Sample, SampleIntervalMs, LogicObject);
        sampleTask.Start();
        Log.Info(LogCategory, $"采样已启动：目标={TablePath}，间隔={SampleIntervalMs} ms，写入列数={columnNames.Length}（跳过 BatchID）。");
    }

    public override void Stop()
    {
        sampleTask?.Dispose();
        sampleTask = null;
        if (batchRunning != null) batchRunning.VariableChange -= OnTransitionSignalChanged;
        if (operationIndex != null) operationIndex.VariableChange -= OnTransitionSignalChanged;
        if (phaseIndex != null) phaseIndex.VariableChange -= OnTransitionSignalChanged;
        lock (transitionLock)
            observedOperation = null;
        lastOperation = null;
        lastPhaseIndex = -1;
        lastError = null;
        waitingForRunLogged = false;
    }

    private void Sample()
    {
        var downloaded = DownloadedOperation;
        var operation = downloaded;
        string insertContext = null;
        try
        {
            var (runningValue, operationValue, phaseValue, transitionTime) = ObserveTransition();
            Log.Info(LogCategory, $"采样信号：IsBatchRunning={runningValue ?? "<不可用>"}，"
                + $"CurrentOperationIndex={operationValue ?? "<不可用>"}，CurrentPhaseIndex={phaseValue ?? "<不可用>"}。");

            if (!RequireSignal<bool>(batchRunning, runningValue))
            {
                lastOperation = null;
                lastError = null;
                if (!waitingForRunLogged)
                {
                    Log.Info(LogCategory, "IsBatchRunning=false，等待批次运行，暂不写入。");
                    waitingForRunLogged = true;
                }
                return;
            }

            waitingForRunLogged = false;
            int op = RequireSignal<int>(operationIndex, operationValue);
            int phase = RequireSignal<int>(phaseIndex, phaseValue);
            bool testSample = downloaded != null && op != downloaded.Index
                && IsTestRecipeFallbackEnabled();
            if (testSample)
                operation = ResolveTestOperation(downloaded.Batch, op);

            if (operation == null || op != operation.Index || phase < 0 || phase >= operation.Phases.Count
                || operation.Phases[phase] is not PhaseSnapshot current)
            {
                lastOperation = null;
                string source = testSample ? "测试配方" : "下发快照";
                ReportError($"运行步骤与{source}不匹配（Operation={op}，Phase={phase}），跳过采样。");
                return;
            }

            if (transitionTime == null)
            {
                ReportError($"Operation={op} 已切换，等待 Phase 索引更新，跳过采样。");
                return;
            }

            var now = DateTime.UtcNow;
            lastOperation = operation;
            lastOperationWasTest = testSample;
            lastPhaseIndex = phase;

            var batch = operation.Batch;
            var values = new object[1, columnNames.Length];
            values[0, 0] = batch.Name;
            values[0, 1] = batch.RecipeId.ToString(CultureInfo.InvariantCulture);
            values[0, 2] = batch.RecipeName;
            values[0, 3] = operation.Name;
            values[0, 4] = current.Name;
            values[0, 5] = transitionTime.Value;
            values[0, 6] = now;
            for (int i = 0; i < parameterColumns.Length; i++)
            {
                var column = parameterColumns[i];
                if (!current.Parameters.TryGetValue(column.BrowseName, out var value)
                    || value == null || value == DBNull.Value)
                    throw new InvalidOperationException($"参数快照缺少 {column.BrowseName}。");
                values[0, ContextColumns.Length + i] = ConvertParameter(column, value);
            }

            var (latestRunning, latestOperation, latestPhase, latestTransition) = ObserveTransition();
            if (!ReferenceEquals(downloaded, DownloadedOperation) || !RequireSignal<bool>(batchRunning, latestRunning)
                || (testSample && !IsTestRecipeFallbackEnabled())
                || op != RequireSignal<int>(operationIndex, latestOperation)
                || phase != RequireSignal<int>(phaseIndex, latestPhase) || transitionTime != latestTransition)
            {
                lastOperation = null;
                ReportError("采样期间批次或步骤发生变化，跳过该行。");
                return;
            }

            insertContext = $"{TablePath}，BatchID={batch.Id}，Operation={operation.Name} [{op}]，"
                + $"Phase={current.Name} [{phase}]，SampleTime={now:O}";
            if (testSample)
                insertContext += "，来源=测试配方设定值（未下发）";
            table.Insert(columnNames, values);
            lastError = null;
            Log.Info(LogCategory, $"写入成功（1 行）：{insertContext}");
        }
        catch (Exception ex)
        {
            if (insertContext != null)
                Log.Error(LogCategory, $"写入失败：{insertContext}；{ex.Message}");
            else
                ReportError($"采样失败：BatchID={operation?.Batch.Id}，Operation={operation?.Name}，PhaseIndex={lastPhaseIndex}；{ex.Message}");
        }
    }

    private void OnTransitionSignalChanged(object sender, VariableChangeEventArgs args) => ObserveTransition();

    private (object Running, object Operation, object Phase, DateTime? Transition) ObserveTransition()
    {
        lock (transitionLock)
        {
            var running = batchRunning.Value?.Value;
            var operation = operationIndex.Value?.Value;
            var phase = phaseIndex.Value?.Value;
            if (running is not true || operation is not int op || op < 0)
            {
                observedOperation = null;
                return (running, operation, phase, null);
            }

            int? index = phase is int current && current >= 0 ? current : null;
            var now = DateTime.UtcNow;
            if (observedOperation != op)
            {
                bool firstObservation = observedOperation == null;
                observedOperation = op;
                observedPhase = index;
                operationTransitionTime = now;
                phaseZeroObserved = index == 0;
                // A nonzero phase may still belong to the previous operation.
                phaseTransitionTime = phaseZeroObserved || (firstObservation && index.HasValue) ? now : null;
            }
            else if (observedPhase != index)
            {
                observedPhase = index;
                phaseTransitionTime = index == 0 && !phaseZeroObserved ? operationTransitionTime
                    : index.HasValue ? now : null;
                phaseZeroObserved |= index == 0;
            }

            return (running, operation, phase, phaseTransitionTime);
        }
    }

    private OperationSnapshot ResolveTestOperation(BatchContext batch, int index)
    {
        if (lastOperationWasTest && lastOperation?.Index == index && ReferenceEquals(lastOperation.Batch, batch))
            return lastOperation;

        var loader = RecipeDatabaseTreeLoader.Instance;
        if (loader == null || !loader.ReceiptById.TryGetValue(batch.RecipeId, out var recipe)
            || !string.Equals(recipe.Name, batch.RecipeName, StringComparison.OrdinalIgnoreCase)
            || recipe.Operations == null || index < 0 || index >= recipe.Operations.Count
            || recipe.Operations[index] is not { Phases: not null } operation)
            return null;

        var phases = operation.Phases.Select(phase =>
        {
            if (phase == null)
                return null;
            var parameters = new Dictionary<string, object>(phase.Columns, StringComparer.OrdinalIgnoreCase);
            loader.ApplyResolvedParameter123ToColumnCopy(phase, parameters);
            return new PhaseSnapshot(phase.Name, parameters);
        }).ToArray();
        return new OperationSnapshot(batch, index, operation.Name, phases);
    }

    private bool IsTestRecipeFallbackEnabled() =>
        allowTestRecipeFallback != null && RequireSignal<bool>(allowTestRecipeFallback, allowTestRecipeFallback.Value?.Value);

    private static T RequireSignal<T>(IUAVariable variable, object raw) =>
        raw is T value ? value
            : throw new InvalidOperationException($"PLC 信号 {variable.BrowseName} 不可用或类型不匹配。");

    private static object ConvertParameter(StoreColumn column, object value)
    {
        if (column.DataType == OpcUa.DataTypes.Boolean)
        {
            if (value is bool boolean)
                return boolean;
            if (decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out decimal number) && (number == 0 || number == 1))
                return number == 1;
            throw new InvalidOperationException($"参数列 {column.BrowseName} 需要 Boolean 值或 0/1，实际值为 {value}。");
        }

        if (column.DataType.Equals(OpcUa.DataTypes.String))
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        if (column.DataType.Equals(OpcUa.DataTypes.Int32))
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        if (column.DataType.Equals(OpcUa.DataTypes.Float))
            return Convert.ToSingle(value, CultureInfo.InvariantCulture);
        throw new InvalidOperationException($"参数列 {column.BrowseName} 的类型不受支持。");
    }

    private void ReportError(string message)
    {
        if (lastError == message)
            return;
        lastError = message;
        Log.Error(LogCategory, message);
    }
}
