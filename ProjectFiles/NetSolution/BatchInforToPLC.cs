#region Using directives
using System;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using FTOptix.Store;
using FTOptix.CoreBase;
using FTOptix.Core;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using FTOptix.Report;
using FTOptix.OPCUAClient;
using FTOptix.EventLogger;
#endregion

/// <summary>
/// 通过设计器配置的 <c>Batch</c>（NodeId）解析到 Controller Tags 下的 <c>Batch</c> UDT 根，缓存子标签引用并支持下载到 PLC。
/// </summary>
public class BatchInforToPLC : BaseNetLogic
{
    private const string LogCategory = nameof(BatchInforToPLC);

    /// <summary>下载后批次状态：与 PLC 程序约定一致时可改为其它枚举值。</summary>
    private const int PlcBatchStatusReady = 1;

    /// <summary>PLC <c>BatchID</c> 为 DINT；超出 Int32 时只保留十进制绝对值的末尾这么多位。</summary>
    private const int PlcBatchIdSuffixDigits = 9;

    /// <summary>最近一次成功下载到 PLC 的 Batch/Recipe 快照。</summary>
    private const string BatchDownloadToPlcDataPath = "Model/UIData/BatchesEditorData/BatchDownloadToPlcData";

    private IUAVariable _statusText;

    private RedeiptEditor.NetSolution.SimpleStateMachine _sm;
    private RedeiptEditor.NetSolution.SimpleStateMachine.State _stIdle;
    private RedeiptEditor.NetSolution.SimpleStateMachine.State _stDownload;
    private RedeiptEditor.NetSolution.SimpleStateMachine.State _stWriteRun;
    private RedeiptEditor.NetSolution.SimpleStateMachine.State _stWait;
    private RedeiptEditor.NetSolution.SimpleStateMachine.State _stFinish;

    private IUANode _batchRoot;
    private IUAVariable _plcBatchId;
    private IUAVariable _plcBatchStatus;
    private IUAVariable _plcEvtBatchDone;
    private IUAVariable _plcBatchName;
    private IUAVariable _plcBatchStart;
    private IUAVariable _plcBatchRecipeName;

    private IUANode _recipeRoot;
    private IUAVariable _plcRecipeName;
    private IUAVariable _plcRecipeId;
    private IUAVariable _plcRecipeNoOfOperations;

    private IUANode _op1Root;
    private IUAVariable _plcOp1Id;
    private IUAVariable _plcOp1Name;
    private IUAVariable _plcOp1NoOfPhases;

    private IUANode _phasesRoot;

    private IUAVariable _handshakeEvtDone;
    private IUAVariable _handshakeCmdStart;
    private IUAVariable _handshakeCmdSeq;
    private PeriodicTask _evtDoneTimer;
    private DelayedTask _cmdStartTask;
    private DelayedTask _nextOperationTask;
    private object _lastEvtDoneValue;
    private bool _hasLastEvtDoneValue;
    private bool _evtDoneHighConsumed;
    private bool _batchCleanupPending;
    private bool _batchDoneHandled;
    private bool _abortCleanupPending;
    private bool _abortCommandSent;

    private RecipeDatabaseTreeLoader.ReceiptNode _flowReceipt;
    private string _flowRecipeName;
    private BatchProcessDataLog.BatchContext _batchProcessContext;
    private int _flowOpCount;
    private int _flowCurrentOpIndex;
    private bool _flowActive;
    private string _flowPhaseWriteSummary;
    private readonly List<string> _downloadedTagValues = new List<string>();

    public override void Start()
    {
        _statusText = LogicObject.GetVariable("StatusText");
        SetStatus("Initializing...");

        InitStateMachine();
        SetStatus("State machine not started");

        if (!TryEnsureBatchTagReferences())
        {
            Log.Warning(LogCategory, "启动时未解析到 Batch 引用：请检查 NetLogic 上 Batch（NodeId）是否已绑定。");
            SetStatus("Batch (NodeId) not bound");
        }
        else
        {
            SetStatus("Ready (state machine not started)");
        }

        SetupEvtDoneTimer();
    }

    public override void Stop()
    {
        BatchProcessDataLog.DownloadedOperation = null;
        _batchProcessContext = null;
        _evtDoneTimer?.Dispose();
        _evtDoneTimer = null;
        _cmdStartTask?.Dispose();
        _cmdStartTask = null;
        _nextOperationTask?.Dispose();
        _nextOperationTask = null;
        _evtDoneHighConsumed = false;
        _batchCleanupPending = false;
        _batchDoneHandled = false;
        _abortCleanupPending = false;
        _abortCommandSent = false;
        SetStatus("Stopped");
        _statusText = null;

        _sm = null;
        _stIdle = null;
        _stDownload = null;
        _stWriteRun = null;
        _stWait = null;
        _stFinish = null;

        _batchRoot = null;
        _plcBatchId = null;
        _plcBatchStatus = null;
        _plcEvtBatchDone = null;
        _plcBatchName = null;
        _plcBatchStart = null;
        _plcBatchRecipeName = null;

        _recipeRoot = null;
        _plcRecipeName = null;
        _plcRecipeId = null;
        _plcRecipeNoOfOperations = null;

        _op1Root = null;
        _plcOp1Id = null;
        _plcOp1Name = null;
        _plcOp1NoOfPhases = null;

        _phasesRoot = null;

        _evtDoneTimer?.Dispose();
        _evtDoneTimer = null;
        _lastEvtDoneValue = null;
        _hasLastEvtDoneValue = false;
        _evtDoneHighConsumed = false;
        _handshakeEvtDone = null;
        _handshakeCmdStart = null;
        _handshakeCmdSeq = null;

        _flowReceipt = null;
        _flowRecipeName = null;
        _flowOpCount = 0;
        _flowCurrentOpIndex = 0;
        _flowActive = false;
    }


    /// <summary>
    /// 启动 Operation 全流程状态机：
    /// Download -> WriteRun -> Wait -> (EvtDone=1) -> Next/Finish
    /// </summary>
    [ExportMethod]
    public void StartRunFlow()
    {
        if (_batchCleanupPending)
        {
            SetStatus("Batch cleanup pending / 批次数据清理未完成");
            return;
        }
        if (_sm == null)
            InitStateMachine();
        if (_sm?.Current == null)
            _sm?.Start(_stIdle);

        if (_sm?.Current != _stIdle)
        {
            SetStatus($"Flow is already running: {_sm?.Current?.Name ?? "Unknown"}");
            return;
        }

        if (!TryInitializeRunFlowContext(out string err))
        {
            SetStatus(err);
            _flowActive = false;
            TryTransitionTo(_stIdle);
            return;
        }

        TryTransitionTo(_stDownload);
    }

    [ExportMethod]
    public void AbortBatchAndClearData()
    {
        if (!_abortCleanupPending)
        {
            BeginBatchCleanup(true);
            Log.Warning(LogCategory, "Abort requested: stopping automatic sequencing and immediately clearing downloaded PLC data / 请求中止：停止自动推进并立即清除已下发的 PLC 数据。");
        }
        HandleBatchDone();
    }

    [ExportMethod]
    public void RequestJumpOperation(int targetOperationIndex)
    {
        if (targetOperationIndex < 0)
        {
            ReportJumpFailure($"operation index out of range / Operation 索引越界: {targetOperationIndex}");
            return;
        }

        if (TryWriteJumpRequest(false, targetOperationIndex))
            SetStatus($"Jump Operation sent / Operation 跳转已发送: OpIndex={targetOperationIndex}");
    }

    [ExportMethod]
    public void RequestJumpPhase(int targetOperationIndex, int targetPhaseIndex)
    {
        if (targetOperationIndex < 0)
        {
            ReportJumpFailure($"operation index out of range / Operation 索引越界: {targetOperationIndex}");
            return;
        }

        if (targetPhaseIndex < 0)
        {
            ReportJumpFailure($"phase index out of range / Phase 索引越界: {targetPhaseIndex}");
            return;
        }

        if (TryWriteJumpRequest(true, targetPhaseIndex))
            SetStatus($"Jump Phase sent / Phase 跳转已发送: OpIndex={targetOperationIndex}, PhaseIndex={targetPhaseIndex}");
    }

    private bool IsBatchStartedForJump()
    {
        try
        {
            var pointer = LogicObject.GetVariable("Batch");
            var batchRoot = _batchRoot ?? (pointer == null ? null : InformationModel.Get(pointer.Value));
            var batchStart = batchRoot?.GetVariable("BatchStart");
            object value = batchStart?.Value?.Value;
            if (value == null)
            {
                ReportJumpFailure("BatchStart is unavailable / 无法读取 BatchStart");
                return false;
            }

            if (!Convert.ToBoolean(value, CultureInfo.InvariantCulture))
            {
                ReportJumpFailure("BatchStart=false / 批次未启动");
                return false;
            }

            Log.Info(LogCategory, "Jump permitted / 允许跳转: BatchStart=true");
            return true;
        }
        catch (Exception ex)
        {
            ReportJumpFailure($"BatchStart read failed / BatchStart 读取失败: {ex.Message}");
            return false;
        }
    }

    private bool TryGetJumpVariables(bool jumpPhase, out IUAVariable indexVariable, out IUAVariable commandVariable)
    {
        var pointer = LogicObject.GetVariable("Phases");
        var phasesRoot = _phasesRoot ?? (pointer == null ? null : InformationModel.Get(pointer.Value));
        var root = phasesRoot?.Owner;
        string commandName = jumpPhase ? "JumpPhase" : "JumpOperation";
        indexVariable = root?.GetVariable(commandName + "Index");
        commandVariable = root?.GetVariable(commandName);
        if (indexVariable != null && commandVariable != null)
            return true;

        ReportJumpFailure($"missing PLC tags beside Phases / Phases 同级缺少 PLC 标签: {commandName}Index, {commandName}");
        return false;
    }

    private bool TryWriteJumpRequest(bool jumpPhase, int targetIndex)
    {
        if (!IsBatchStartedForJump())
            return false;

        if (!TryGetJumpVariables(jumpPhase, out var indexVariable, out var commandVariable))
            return false;

        string commandName = jumpPhase ? "JumpPhase" : "JumpOperation";
        string tagName = commandName;
        string tagValue = "false";
        try
        {
            Log.Info(LogCategory, $"JumpToPLC requested / 请求跳转: {commandName}Index={targetIndex} (zero-based / 0 基).");
            commandVariable.RemoteWrite(false, 5000);
            Log.Info(LogCategory, $"JumpToPLC write completed / 写入完成: {commandName}=false");
            tagName = commandName + "Index";
            tagValue = targetIndex.ToString(CultureInfo.InvariantCulture);
            indexVariable.RemoteWrite(targetIndex, 5000);
            Log.Info(LogCategory, $"JumpToPLC write completed / 写入完成: {tagName}={tagValue}");
            tagName = commandName;
            tagValue = "true";
            commandVariable.RemoteWrite(true, 5000);
            Log.Info(LogCategory, $"JumpToPLC write completed / 写入完成: {commandName}=true; execution not confirmed / 尚未确认 PLC 执行结果.");
            return true;
        }
        catch (Exception ex)
        {
            ReportJumpFailure($"PLC write failed / PLC 写入失败: {tagName}={tagValue}; {ex.Message}; PLC state must be checked before retry / 重试前请核对 PLC 状态");
            return false;
        }
    }

    private void ReportJumpFailure(string message)
    {
        SetStatus("Jump failed: " + message);
        Log.Error(LogCategory, "Jump failed: " + message);
    }

    /// <summary>
    /// 将当前批次编辑器中的元数据写入 PLC <c>Batch</c>、<c>Recipe</c>、<c>Operation</c> 和第一个 Operation 的 Phases（不置启动沿）。
    /// </summary>
    [ExportMethod]
    public void DownloadBatchToPlc()
    {
        if (_batchCleanupPending)
        {
            SetStatus("Batch cleanup pending / 批次数据清理未完成");
            return;
        }
        _flowPhaseWriteSummary = "";
        BeginDownloadTagLog();
        SetStatus("Downloading...");
        TryTransitionTo(_stDownload);
        if (!TryEnsureBatchTagReferences())
        {
            Log.Error(LogCategory, "DownloadBatchToPlc：无法解析 Batch NodeId 或子标签。");
            SetStatus("Download failed: invalid Batch reference");
            TryTransitionTo(_stIdle);
            return;
        }
        if (!TryEnsureRecipeTagReferences())
        {
            Log.Error(LogCategory, "DownloadBatchToPlc：无法解析 Recipe NodeId 或子标签。");
            SetStatus("Download failed: invalid Recipe reference");
            TryTransitionTo(_stIdle);
            return;
        }
        if (!TryEnsureOp1TagReferences())
        {
            Log.Error(LogCategory, "DownloadBatchToPlc：无法解析 Operation NodeId 或子标签。");
            SetStatus("Download failed: invalid Operation reference");
            TryTransitionTo(_stIdle);
            return;
        }
        if (!TryEnsurePhasesTagReferences())
        {
            Log.Error(LogCategory, "DownloadBatchToPlc：无法解析 Phases NodeId。");
            SetStatus("Download failed: invalid Phases reference");
            TryTransitionTo(_stIdle);
            return;
        }

        var editor = GetBatchEditorDataNode();
        if (editor == null)
        {
            Log.Error(LogCategory, "DownloadBatchToPlc：未找到 Model/UIData/BatchesEditorData/BatchEditorData。");
            SetStatus("Download failed: BatchEditorData not found");
            TryTransitionTo(_stIdle);
            return;
        }

        string batchName = ReadStringVariable(editor, "Name");
        string recipeName = ReadStringVariable(editor, "Recipe");
        string comments = ReadStringVariable(editor, "Comments");

        if (string.IsNullOrWhiteSpace(batchName))
        {
            Log.Warning(LogCategory, "DownloadBatchToPlc：批次名称为空，已中止。");
            SetStatus("Download failed: batch name is empty");
            TryTransitionTo(_stIdle);
            return;
        }

        long rawId = ReadRawBatchId(batchName);
        int batchId = ToPlcDintId(rawId);

        var recipeNode = FindReceiptByName(recipeName);
        int recipeId = recipeNode?.ReceiptID ?? batchId;
        int noOfOperations = recipeNode?.Operations?.Count ?? 0;

        BatchProcessDataLog.DownloadedOperation = null;
        WriteDownloadInt32(_plcBatchId, batchId, "Batch.BatchID");
        WriteDownloadInt32(_plcBatchStatus, PlcBatchStatusReady, "Batch.BatchStatus");
        WriteDownloadBoolean(_plcEvtBatchDone, false, "Batch.EvtBatchDone");
        WriteDownloadString(_plcBatchName, batchName, "Batch.BatchName");
        WriteDownloadBoolean(_plcBatchStart, false, "Batch.BatchStart");
        WriteDownloadString(_plcBatchRecipeName, recipeName ?? "", "Batch.RecipeName");

        // 仅写入 Recipe 结构的目标字段：Name/ID/NoOfOperations（不写 RunningOperation / RecipeComplete）。
        WriteDownloadString(_plcRecipeName, recipeName ?? "", "Recipe.Name");
        WriteDownloadInt32(_plcRecipeId, recipeId, "Recipe.ID");
        WriteDownloadInt32(_plcRecipeNoOfOperations, noOfOperations, "Recipe.NoOfOperations");
        string defaultOperationName = WriteDefaultOperationToModel(recipeNode);

        var firstOperation = recipeNode?.Operations != null && recipeNode.Operations.Count > 0
            ? recipeNode.Operations[0]
            : null;
        _batchProcessContext = new BatchProcessDataLog.BatchContext(batchId, batchName, recipeId, recipeName);
        var phaseWrite = WriteOperationPhases(firstOperation, 0);

        SaveDownloadedBatchToPlcModel(batchName, recipeName, comments, batchId, PlcBatchStatusReady, recipeId, noOfOperations);
        SaveDownloadedDefaultOperationToModel(defaultOperationName);

        FlushDownloadTagLog("Batch download");
        Log.Info(LogCategory, $"DownloadBatchToPlc：已写入 BatchName='{batchName}', RecipeName='{recipeName}', BatchID={batchId}, Recipe.ID={recipeId}, Recipe.NoOfOperations={noOfOperations}, DefaultOperation='{defaultOperationName}', {phaseWrite.Summary}.");
        SetStatus("Download successful");
        TryTransitionTo(_stIdle);
    }

    private string WriteDefaultOperationToModel(RecipeDatabaseTreeLoader.ReceiptNode recipeNode)
    {
        int opId = 0;
        string opName = "";
        int noOfPhases = 0;

        if (recipeNode?.Operations != null && recipeNode.Operations.Count > 0)
        {
            var operation = recipeNode.Operations[0];
            opId = ToPlcDintId(operation?.OperationID ?? 0);
            opName = operation?.Name ?? "";
            noOfPhases = operation?.Phases?.Count ?? 0;
        }

        WriteDownloadInt32(_plcOp1Id, opId, "Operation.ID");
        WriteDownloadString(_plcOp1Name, opName, "Operation.Name");
        WriteDownloadInt32(_plcOp1NoOfPhases, noOfPhases, "Operation.NoOfPhases");
        TrySetInt32(LogicObject.GetVariable("RunningOpIndex"), 0);
        return opName;
    }


    private bool TryInitializeRunFlowContext(out string errorStatus)
    {
        errorStatus = "";
        if (!TryEnsureBatchTagReferences())
        {
            errorStatus = "Start failed: invalid Batch reference";
            return false;
        }
        if (!TryEnsureOp1TagReferences())
        {
            errorStatus = "Start failed: invalid Operation reference";
            return false;
        }
        if (!TryEnsurePhasesTagReferences())
        {
            errorStatus = "Start failed: invalid Phases reference";
            return false;
        }
        if (!TryEnsureOperationHandshakeReferences())
        {
            errorStatus = "Start failed: invalid OperationHandshake reference";
            return false;
        }

        string recipeName = ReadStringVariableValue(_plcBatchRecipeName);
        if (string.IsNullOrWhiteSpace(recipeName))
        {
            errorStatus = "Start failed: PLC RecipeName is empty";
            return false;
        }
        if (!TryReadRunningOpIndex(out int runningIndex))
        {
            errorStatus = "Start failed: invalid RunningOpIndex";
            return false;
        }

        var loader = RecipeDatabaseTreeLoader.Instance;
        if (loader == null)
        {
            errorStatus = "Start failed: TreeLoader not started";
            return false;
        }

        RecipeDatabaseTreeLoader.ReceiptNode receipt = null;
        foreach (var r in loader.Tree)
        {
            if (string.Equals(r?.Name, recipeName, StringComparison.OrdinalIgnoreCase))
            {
                receipt = r;
                break;
            }
        }
        if (receipt == null)
        {
            errorStatus = $"Start failed: recipe not found: {recipeName}";
            return false;
        }

        int opCount = receipt.Operations?.Count ?? 0;
        if (opCount == 0)
        {
            errorStatus = $"Start failed: {recipeName} has no Operation";
            return false;
        }
        if (runningIndex >= opCount)
        {
            errorStatus = $"Start failed: index {runningIndex} out of range";
            return false;
        }

        _flowReceipt = receipt;
        _flowRecipeName = recipeName;
        _flowOpCount = opCount;
        _flowCurrentOpIndex = runningIndex;
        _flowActive = true;
        _flowPhaseWriteSummary = "";
        TrySetInt32(LogicObject.GetVariable("RunningOpIndex"), _flowCurrentOpIndex);
        return true;
    }

    private bool ExecuteDownloadCurrentOperation()
    {
        if (_flowReceipt == null || _flowCurrentOpIndex < 0 || _flowCurrentOpIndex >= _flowOpCount)
        {
            SetStatus("Download failed: invalid flow context");
            _flowActive = false;
            TryTransitionTo(_stIdle);
            return false;
        }

        var loader = RecipeDatabaseTreeLoader.Instance;
        var op = _flowReceipt.Operations[_flowCurrentOpIndex];
        int opId = ToPlcDintId(op?.OperationID ?? 0);
        string opName = op?.Name ?? "";
        int noOfPhases = op?.Phases?.Count ?? 0;
        BeginDownloadTagLog();
        BatchProcessDataLog.DownloadedOperation = null;

        // 先写 Operation 头信息
        WriteDownloadInt32(_plcOp1Id, opId, "Operation.ID");
        WriteDownloadString(_plcOp1Name, opName, "Operation.Name");
        WriteDownloadInt32(_plcOp1NoOfPhases, noOfPhases, "Operation.NoOfPhases");

        var phaseWrite = WriteOperationPhases(op, _flowCurrentOpIndex);
        FlushDownloadTagLog($"Operation download, OpIndex={_flowCurrentOpIndex}");
        _flowPhaseWriteSummary = phaseWrite.Summary;
        Log.Info(LogCategory, $"FlowDownload：Recipe='{_flowRecipeName}', OpIndex={_flowCurrentOpIndex}, OP1.ID={opId}, OP1.Name='{opName}', OP1.NoOfPhases={noOfPhases}, {_flowPhaseWriteSummary}.");
        if (_flowActive)
            SetFlowStatus(opName, "Downloading");
        else
            SetStatus("Download successful");
        TryTransitionTo(_stWriteRun);
        return true;
    }

    private (int LoadedPhases, int NoOfPhases, int TotalWritten, string Summary) WriteOperationPhases(
        RecipeDatabaseTreeLoader.OperationNode operation, int operationIndex)
    {
        var batchContext = _batchProcessContext;
        int noOfPhases = operation?.Phases?.Count ?? 0;
        int totalWritten = 0;
        int loadedPhases = 0;
        var loader = RecipeDatabaseTreeLoader.Instance;
        var phases = new BatchProcessDataLog.PhaseSnapshot[noOfPhases];

        for (int i = 0; i < noOfPhases; i++)
        {
            var phase = operation.Phases[i];
            if (phase == null) continue;
            var targetPhaseNode = GetPlcPhaseNodeByIndex(i);
            if (targetPhaseNode == null) break;

            loader?.LoadPhaseParametersToUdtTemplateBuffer(phase.PhaseID);
            var resolvedCols = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (phase.Columns != null)
            {
                foreach (var kv in phase.Columns)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    resolvedCols[kv.Key] = kv.Value;
                }
            }
            loader?.ApplyResolvedParameter123ToColumnCopy(phase, resolvedCols);
            totalWritten += WritePhaseColumnsToPlcPhaseNode(targetPhaseNode, resolvedCols);
            string phaseName = phase.Name ?? "";
            if (TrySetString(targetPhaseNode.GetVariable("Name"), phaseName))
            {
                _downloadedTagValues.Add($"Phases[{i}].Name=" + FormatDownloadLogValue(phaseName));
                totalWritten++;
            }
            phases[i] = new BatchProcessDataLog.PhaseSnapshot(phaseName, resolvedCols);
            loadedPhases++;
        }

        if (batchContext != null && loadedPhases > 0)
            BatchProcessDataLog.DownloadedOperation = new BatchProcessDataLog.OperationSnapshot(
                batchContext, operationIndex, operation.Name, phases);

        return (loadedPhases, noOfPhases, totalWritten, BuildPhaseWriteSummary(loadedPhases, noOfPhases, totalWritten));
    }

    private void InitStateMachine()
    {
        if (_sm != null)
            return;

        _sm = new RedeiptEditor.NetSolution.SimpleStateMachine("BatchInforToPLC");

        _stIdle = new RedeiptEditor.NetSolution.SimpleStateMachine.State(
            "IDLE",
            onEnter: _ => SetStatus("Idle"),
            onExit: _ => { },
            onRun: _ => { });

        _stDownload = new RedeiptEditor.NetSolution.SimpleStateMachine.State(
            "Download",
            onEnter: _ =>
            {
                if (_flowActive)
                    ExecuteDownloadCurrentOperation();
                else
                    SetStatus("Download state");
            },
            onExit: _ => { },
            onRun: _ => { });

        _stWriteRun = new RedeiptEditor.NetSolution.SimpleStateMachine.State(
            "WriteRun",
            onEnter: _ =>
            {
                if (_flowActive)
                    ExecuteWriteRunStep();
                else
                    SetStatus("Write-and-run state");
            },
            onExit: _ => { },
            onRun: _ => { });

        _stWait = new RedeiptEditor.NetSolution.SimpleStateMachine.State(
            "Wait",
            onEnter: _ =>
            {
                if (_flowActive)
                    SetFlowStatus(GetCurrentFlowOpName(), "Running, waiting for completion");
                else
                    SetStatus("Waiting state");
            },
            onExit: _ => { },
            onRun: _ => { });

        _stFinish = new RedeiptEditor.NetSolution.SimpleStateMachine.State(
            "Finish",
            onEnter: _ =>
            {
                _flowActive = false;
                SetStatus("Run finished");
                PublishFlowSnapshot(-1, -1, "", "", false);
            },
            onExit: _ => { },
            onRun: _ => { });

        _sm.AddState(_stIdle);
        _sm.AddState(_stDownload);
        _sm.AddState(_stWriteRun);
        _sm.AddState(_stWait);
        _sm.AddState(_stFinish);
    }

    private void TryTransitionTo(RedeiptEditor.NetSolution.SimpleStateMachine.State next)
    {
        if (_sm == null || next == null)
            return;
        try
        {
            _sm.TransitionTo(next);
        }
        catch
        {
            // 状态机不应影响主流程
        }
    }

    /// <summary>从脚本对象读取 <c>Batch</c> 指针并缓存 UDT 下业务子标签（跳过 SymbolName、BlockRead 等元数据）。</summary>
    private bool TryEnsureBatchTagReferences()
    {
        if (_batchRoot != null && _plcBatchName != null)
            return true;

        var batchPtr = LogicObject.GetVariable("Batch");
        if (batchPtr == null)
        {
            Log.Error(LogCategory, "未找到脚本变量 Batch。");
            return false;
        }

        var node = InformationModel.Get(batchPtr.Value);
        if (node == null)
        {
            Log.Error(LogCategory, "Batch 指针解析失败（InformationModel.Get 返回 null）。");
            return false;
        }

        _batchRoot = node;
        _plcBatchId = node.GetVariable("BatchID");
        _plcBatchStatus = node.GetVariable("BatchStatus");
        _plcEvtBatchDone = node.GetVariable("EvtBatchDone");
        _plcBatchName = node.GetVariable("BatchName");
        _plcBatchStart = node.GetVariable("BatchStart");
        _plcBatchRecipeName = node.GetVariable("RecipeName");

        if (_plcBatchName == null || _plcBatchId == null)
        {
            Log.Error(LogCategory, "Batch 根节点下缺少 BatchName 或 BatchID 子变量，请核对 Controller Tags 结构。");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 从脚本对象读取 <c>Operation</c> 指针并缓存 OP1 下业务子标签。
    /// </summary>
    private bool TryEnsureOp1TagReferences()
    {
        if (_op1Root != null && _plcOp1Id != null && _plcOp1Name != null && _plcOp1NoOfPhases != null)
            return true;

        var opPtr = LogicObject.GetVariable("Operation");
        if (opPtr == null)
        {
            Log.Error(LogCategory, "未找到脚本变量 Operation。");
            return false;
        }

        var node = InformationModel.Get(opPtr.Value);
        if (node == null)
        {
            Log.Error(LogCategory, "Operation 指针解析失败（InformationModel.Get 返回 null）。");
            return false;
        }

        _op1Root = node;
        _plcOp1Id = node.GetVariable("ID") ?? node.GetVariable("OperationID");
        _plcOp1Name = node.GetVariable("Name") ?? node.GetVariable("OperationName");
        _plcOp1NoOfPhases = node.GetVariable("NoOfPhases");

        if (_plcOp1Id == null || _plcOp1Name == null || _plcOp1NoOfPhases == null)
        {
            Log.Error(LogCategory, "OP1 根节点下缺少 ID/Name/NoOfPhases 子变量，请核对 Controller Tags 结构。");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 从脚本对象读取 <c>Phases</c> 指针并缓存 PLC 根节点。
    /// </summary>
    private bool TryEnsurePhasesTagReferences()
    {
        if (_phasesRoot != null)
            return true;

        var phasesPtr = LogicObject.GetVariable("Phases");
        if (phasesPtr == null)
        {
            Log.Error(LogCategory, "未找到脚本变量 Phases。");
            return false;
        }

        var node = InformationModel.Get(phasesPtr.Value);
        if (node == null)
        {
            Log.Error(LogCategory, "Phases 指针解析失败（InformationModel.Get 返回 null）。");
            return false;
        }

        _phasesRoot = node;
        return true;
    }

    /// <summary>
    /// 从脚本对象读取 <c>Recipe</c> 指针并缓存下载时需要写入的子标签。
    /// </summary>
    private bool TryEnsureRecipeTagReferences()
    {
        if (_recipeRoot != null
            && _plcRecipeName != null
            && _plcRecipeId != null
            && _plcRecipeNoOfOperations != null)
            return true;

        var recipePtr = LogicObject.GetVariable("Recipe");
        if (recipePtr == null)
        {
            Log.Error(LogCategory, "未找到脚本变量 Recipe。");
            return false;
        }

        var node = InformationModel.Get(recipePtr.Value);
        if (node == null)
        {
            Log.Error(LogCategory, "Recipe 指针解析失败（InformationModel.Get 返回 null）。");
            return false;
        }

        _recipeRoot = node;
        _plcRecipeName = node.GetVariable("Name") ?? node.GetVariable("RecipeName");
        _plcRecipeId = node.GetVariable("ID") ?? node.GetVariable("RecipeID");
        _plcRecipeNoOfOperations = node.GetVariable("NoOfOperations");

        if (_plcRecipeName == null || _plcRecipeId == null || _plcRecipeNoOfOperations == null)
        {
            Log.Error(LogCategory, "Recipe 根节点下缺少 Name/ID/NoOfOperations 子变量，请核对 Controller Tags 结构。");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 从脚本对象读取 <c>OperationHandshake</c> 指针并缓存中间 Model 的握手子变量。
    /// </summary>
    private bool TryEnsureOperationHandshakeReferences()
    {
        if (_handshakeEvtDone != null && _handshakeCmdStart != null)
            return true;

        var handshakePtr = LogicObject.GetVariable("OperationHandshake");
        if (handshakePtr == null)
        {
            Log.Error(LogCategory, "未找到脚本变量 OperationHandshake。");
            return false;
        }

        var node = InformationModel.Get(handshakePtr.Value);
        if (node == null)
        {
            Log.Error(LogCategory, "OperationHandshake 指针解析失败（InformationModel.Get 返回 null）。");
            return false;
        }

        _handshakeEvtDone = GetOperationHandshakeVariable(node, "EvtDone", "OperationHandshakeEvtDone", "OperationHandShakeEvtDone");
        _handshakeCmdStart = GetOperationHandshakeVariable(node, "CmdStart", "OperationHandshakeCmdStart", "OperationHandShakeCmdStart");
        _handshakeCmdSeq = GetOperationHandshakeVariable(node, "CmdSeq", "OperationHandshakeCmdSeq", "OperationHandShakeCmdSeq");

        if (_handshakeEvtDone == null)
        {
            Log.Error(LogCategory, "OperationHandshake 根节点下缺少 EvtDone 子变量。");
            return false;
        }
        if (_handshakeCmdStart == null)
        {
            Log.Error(LogCategory, "OperationHandshake 根节点下缺少 CmdStart 子变量。");
            return false;
        }

        return true;
    }

    private static IUAVariable GetOperationHandshakeVariable(IUANode node, params string[] names)
    {
        if (node == null || names == null)
            return null;

        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var variable = node.GetVariable(name);
            if (variable != null)
                return variable;
        }

        return null;
    }

    private void SetupEvtDoneTimer()
    {
        _evtDoneTimer?.Dispose();
        _evtDoneTimer = null;
        _lastEvtDoneValue = null;
        _hasLastEvtDoneValue = false;
        _evtDoneHighConsumed = false;

        TryEnsureOperationHandshakeReferences();
        _evtDoneTimer = new PeriodicTask(PollEvtDoneValue, 1000, LogicObject);
        _evtDoneTimer.Start();
    }

    private void PollEvtDoneValue()
    {
        if (HandleBatchDone())
            return;
        if (_handshakeEvtDone == null) return;
        object current = null;
        try { current = _handshakeEvtDone.Value?.Value; } catch { return; }

        if (!_hasLastEvtDoneValue)
        {
            _lastEvtDoneValue = current;
            _hasLastEvtDoneValue = true;
        }

        bool same = (_lastEvtDoneValue == null && current == null)
                    || (_lastEvtDoneValue != null && _lastEvtDoneValue.Equals(current));
        if (!same)
        {
            string oldText = _lastEvtDoneValue?.ToString() ?? "<null>";
            string newText = current?.ToString() ?? "<null>";
            Log.Info(LogCategory, $"EvtDone 值变化：{oldText} -> {newText}");
            _lastEvtDoneValue = current;
        }

        UpdateFlowSnapshotFromCmdSeqCurrentZeroBased();

        // 仅在 Wait 状态消费 EvtDone=1 事件推进流程
        if (_sm?.Current != _stWait)
            return;

        bool isDone = false;
        try
        {
            if (current is bool b) isDone = b;
            else if (current is sbyte sb) isDone = sb != 0;
            else if (current is byte by) isDone = by != 0;
            else if (current is short s) isDone = s != 0;
            else if (current is ushort us) isDone = us != 0;
            else if (current is int i) isDone = i != 0;
            else if (current is uint ui) isDone = ui != 0;
            else if (current is long l) isDone = l != 0;
            else if (current is ulong ul) isDone = ul != 0;
            else if (current != null) isDone = string.Equals(current.ToString(), "1", StringComparison.OrdinalIgnoreCase)
                                              || string.Equals(current.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch { isDone = false; }

        if (!isDone)
        {
            _evtDoneHighConsumed = false;
            return;
        }

        if (_evtDoneHighConsumed)
            return;

        if (!TryWriteHandshakeBoolean(_handshakeCmdStart, false, "CmdStart acknowledge completion")
            || !TryWriteHandshakeBoolean(_handshakeEvtDone, false, "EvtDone acknowledge completion"))
        {
            SetStatus("Next operation waiting: handshake acknowledge failed / 下一 Operation 等待中：握手确认失败");
            Log.Error(LogCategory, "EvtDone=1 received, but the handshake could not be reset before the next Operation download / 已收到 EvtDone=1，但下载下一 Operation 前无法复位握手。");
            return;
        }

        _evtDoneHighConsumed = true;
        _nextOperationTask?.Dispose();
        _nextOperationTask = new DelayedTask(AdvanceToNextOperation, 300, LogicObject);
        _nextOperationTask.Start();
    }

    private void AdvanceToNextOperation()
    {
        _nextOperationTask = null;
        if (!_flowActive || _sm?.Current != _stWait)
        {
            Log.Warning(LogCategory, $"Next Operation download skipped / 已跳过下一 Operation 下载: FlowActive={_flowActive}, State='{_sm?.Current?.Name ?? "None"}'.");
            return;
        }

        _flowCurrentOpIndex++;
        TrySetInt32(LogicObject.GetVariable("RunningOpIndex"), _flowCurrentOpIndex);

        if (_flowCurrentOpIndex < _flowOpCount)
        {
            TryTransitionTo(_stDownload);
            return;
        }

        TryTransitionTo(_stFinish);
    }

    private bool HandleBatchDone()
    {
        try
        {
            if (!_batchCleanupPending)
            {
                if (!TryEnsureBatchTagReferences() || _plcEvtBatchDone == null)
                    return false;

                object current = _plcEvtBatchDone.Value?.Value;
                bool isDone = current is bool done
                    ? done
                    : current != null && Convert.ToInt32(current, CultureInfo.InvariantCulture) == 1;
                if (!isDone)
                {
                    _batchDoneHandled = false;
                    return false;
                }
                if (_batchDoneHandled)
                    return true;

                BeginBatchCleanup(false);
            }

            if (_abortCleanupPending && !_abortCommandSent)
            {
                if (!TryEnsureBatchTagReferences()
                    || !WriteCleanupValue(_batchRoot.GetVariable("BatchAbort"), true, true))
                {
                    ReportBatchCleanupFailure("BatchAbort write failed");
                    return true;
                }
                _abortCommandSent = true;
            }

            if (!TryClearCompletedBatchData(_abortCleanupPending))
            {
                ReportBatchCleanupFailure("Downloaded data could not be cleared");
                return true;
            }

            if (_abortCleanupPending
                && !WriteCleanupValue(_batchRoot.GetVariable("BatchIdle"), true, true))
            {
                ReportBatchCleanupFailure("BatchIdle write failed");
                return true;
            }

            bool aborted = _abortCleanupPending;
            _batchCleanupPending = false;
            _batchDoneHandled = true;
            _abortCleanupPending = false;
            _abortCommandSent = false;
            _flowReceipt = null;
            _flowRecipeName = null;
            _flowOpCount = 0;
            _flowCurrentOpIndex = 0;
            _flowPhaseWriteSummary = "";
            TrySetInt32(LogicObject.GetVariable("RunningOpIndex"), 0);
            PublishFlowSnapshot(-1, -1, "", "", false);
            TryTransitionTo(_stIdle);
            string status = aborted
                ? "Batch aborted, PLC data cleared / 批次已中止，PLC 数据已清空"
                : "Batch finished, PLC data cleared / 批次执行完成，PLC 数据已清空";
            SetStatus(status);
            Log.Info(LogCategory, status);
            return true;
        }
        catch (Exception ex)
        {
            ReportBatchCleanupFailure(ex.Message);
            return true;
        }
    }

    private void BeginBatchCleanup(bool aborted)
    {
        BatchProcessDataLog.DownloadedOperation = null;
        _batchProcessContext = null;
        _batchCleanupPending = true;
        _abortCleanupPending = aborted;
        _abortCommandSent = false;
        _flowActive = false;
        _cmdStartTask?.Dispose();
        _cmdStartTask = null;
        _nextOperationTask?.Dispose();
        _nextOperationTask = null;
        TryTransitionTo(_stFinish);
    }

    private void ReportBatchCleanupFailure(string detail)
    {
        string status = _abortCleanupPending
            ? "Abort cleanup failed, retrying / 中止数据清理失败，正在重试"
            : "Batch cleanup failed, retrying / 批次数据清理失败，正在重试";
        SetStatus(status);
        Log.Error(LogCategory, status + ": " + detail);
    }

    private bool TryClearCompletedBatchData(bool remoteWrite = false)
    {
        if (!TryEnsureBatchTagReferences() || !TryEnsureRecipeTagReferences()
            || !TryEnsureOp1TagReferences() || !TryEnsurePhasesTagReferences()
            || !TryEnsureOperationHandshakeReferences())
            return false;

        bool cleared = WriteCleanupValue(_plcBatchStart, false, remoteWrite);
        cleared &= WriteCleanupValue(_handshakeCmdStart, false, remoteWrite);
        if (!cleared)
            return false;

        cleared &= WriteCleanupValue(_plcBatchId, 0, remoteWrite);
        cleared &= WriteCleanupValue(_plcBatchStatus, 0, remoteWrite);
        cleared &= WriteCleanupValue(_plcBatchName, "", remoteWrite);
        cleared &= WriteCleanupValue(_plcBatchRecipeName, "", remoteWrite);
        cleared &= WriteCleanupValue(_plcRecipeName, "", remoteWrite);
        cleared &= WriteCleanupValue(_plcRecipeId, 0, remoteWrite);
        cleared &= WriteCleanupValue(_plcRecipeNoOfOperations, 0, remoteWrite);
        cleared &= WriteCleanupValue(_plcOp1Id, 0, remoteWrite);
        cleared &= WriteCleanupValue(_plcOp1Name, "", remoteWrite);
        cleared &= WriteCleanupValue(_plcOp1NoOfPhases, 0, remoteWrite);
        if (_phasesRoot is not IUAVariable phasesVariable
            || phasesVariable.ArrayDimensions == null
            || phasesVariable.ArrayDimensions.Length != 1
            || phasesVariable.ArrayDimensions[0] == 0)
            return false;

        for (int phaseIndex = 0; phaseIndex < phasesVariable.ArrayDimensions[0]; phaseIndex++)
            cleared &= TryClearPhaseData(GetPlcPhaseNodeByIndex(phaseIndex), remoteWrite);
        cleared &= WriteCleanupValue(_handshakeEvtDone, false, remoteWrite);
        if (_handshakeCmdSeq != null)
            cleared &= WriteCleanupValue(_handshakeCmdSeq, 0, remoteWrite);

        return cleared && WriteCleanupValue(_plcEvtBatchDone, false, remoteWrite);
    }

    private static bool WriteCleanupValue(IUAVariable variable, object value, bool remoteWrite)
    {
        if (!remoteWrite)
            return TrySetVariable(variable, value);
        if (variable == null)
            throw new InvalidOperationException("Required PLC cleanup variable is missing / 缺少必需的 PLC 清理变量。");
        try
        {
            variable.RemoteWrite(new UAValue(value), 5000);
            return true;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"PLC cleanup write failed / PLC 清理写入失败: {variable.BrowseName}: {ex.Message}", ex);
        }
    }

    private static bool TryClearPhaseData(IUANode node, bool remoteWrite = false)
    {
        if (node == null)
            return false;
        if (IsPhaseMetaFieldName(node.BrowseName))
            return true;

        if (node is IUAVariable variable)
        {
            NodeId dataType = variable.DataType;
            bool isScalarType = dataType == OpcUa.DataTypes.String || dataType == OpcUa.DataTypes.Boolean
                || dataType == OpcUa.DataTypes.Int16 || dataType == OpcUa.DataTypes.Int32
                || dataType == OpcUa.DataTypes.Int64 || dataType == OpcUa.DataTypes.UInt16
                || dataType == OpcUa.DataTypes.UInt32 || dataType == OpcUa.DataTypes.UInt64
                || dataType == OpcUa.DataTypes.Float || dataType == OpcUa.DataTypes.Double;
            if (isScalarType)
            {
                object emptyValue = ConvertScalarByDataType(variable,
                    dataType == OpcUa.DataTypes.String ? (object)"" : 0);
                var dimensions = variable.ArrayDimensions;
                if (dimensions != null && dimensions.Length > 0)
                {
                    if (dimensions.Length != 1 || dimensions[0] == 0)
                        return false;
                    var values = Array.CreateInstance(emptyValue.GetType(), checked((int)dimensions[0]));
                    if (emptyValue is string)
                    {
                        for (int index = 0; index < values.Length; index++)
                            values.SetValue("", index);
                    }
                    return WriteCleanupValue(variable, values, remoteWrite);
                }
                return WriteCleanupValue(variable, emptyValue, remoteWrite);
            }
        }

        bool cleared = true;
        foreach (var child in node.Children)
            cleared &= TryClearPhaseData(child, remoteWrite);
        return cleared;
    }

    /// <summary>
    /// 将 PLC 握手中的 CmdSeq（0 基，表示当前执行 phase）映射为 Phase 名称并更新流程快照。
    /// </summary>
    private void UpdateFlowSnapshotFromCmdSeqCurrentZeroBased()
    {
        if (_plcBatchRecipeName == null || _handshakeCmdSeq == null)
            return;

        string recipeName = ReadStringVariableValue(_plcBatchRecipeName);
        if (string.IsNullOrWhiteSpace(recipeName))
            return;

        if (!TryReadRunningOpIndex(out int opIndex))
            return;

        int phaseIndex;
        try
        {
            object raw = _handshakeCmdSeq.Value?.Value;
            if (raw == null)
                return;
            phaseIndex = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        }
        catch
        {
            return;
        }

        var loader = RecipeDatabaseTreeLoader.Instance;
        if (loader?.Tree == null)
            return;

        RecipeDatabaseTreeLoader.ReceiptNode receipt = null;
        foreach (var r in loader.Tree)
        {
            if (string.Equals(r?.Name, recipeName, StringComparison.OrdinalIgnoreCase))
            {
                receipt = r;
                break;
            }
        }

        if (receipt?.Operations == null || opIndex < 0 || opIndex >= receipt.Operations.Count)
            return;

        var op = receipt.Operations[opIndex];
        if (op?.Phases == null)
            return;

        if (phaseIndex < 0 || phaseIndex >= op.Phases.Count)
            return;

        string phaseName = op.Phases[phaseIndex]?.Name ?? "";
        string opName = op?.Name ?? "";
        PublishFlowSnapshot(opIndex, phaseIndex, opName, phaseName, true);
    }

    private void ExecuteWriteRunStep()
    {
        if (!TryEnsureOperationHandshakeReferences())
        {
            SetStatus("WriteRun failed: invalid OperationHandshake reference");
            _flowActive = false;
            TryTransitionTo(_stIdle);
            return;
        }

        _cmdStartTask?.Dispose();
        _cmdStartTask = null;

        bool resetOk = TryWriteHandshakeBoolean(_handshakeCmdStart, false, "CmdStart reset");
        resetOk &= TryWriteHandshakeBoolean(_handshakeEvtDone, false, "EvtDone reset");
        if (!resetOk)
        {
            SetStatus("WriteRun failed: handshake reset failed");
            _flowActive = false;
            TryTransitionTo(_stIdle);
            return;
        }

        SetFlowStatus(GetCurrentFlowOpName(), "Handshake reset, waiting to start");
        _cmdStartTask = new DelayedTask(() =>
        {
            _cmdStartTask = null;
            if (!_flowActive || _sm?.Current != _stWriteRun)
                return;

            if (!TryWriteHandshakeBoolean(_handshakeCmdStart, true, "CmdStart start"))
            {
                SetStatus("WriteRun failed: CmdStart write failed");
                _flowActive = false;
                TryTransitionTo(_stIdle);
                return;
            }

            SetFlowStatus(GetCurrentFlowOpName(), "Running, waiting for completion");
            TryTransitionTo(_stWait);
        }, 300, LogicObject);
        _cmdStartTask.Start();
    }

    private string GetCurrentFlowOpName()
    {
        try
        {
            if (_flowReceipt?.Operations == null) return "";
            if (_flowCurrentOpIndex < 0 || _flowCurrentOpIndex >= _flowReceipt.Operations.Count) return "";
            return _flowReceipt.Operations[_flowCurrentOpIndex]?.Name ?? "";
        }
        catch
        {
            return "";
        }
    }

    private void SetFlowStatus(string opName, string actionText)
    {
        int n = _flowCurrentOpIndex + 1;
        int m = _flowOpCount;
        string safeName = string.IsNullOrWhiteSpace(opName) ? "-" : opName;
        string phaseWriteText = string.IsNullOrWhiteSpace(_flowPhaseWriteSummary) ? "" : $" | {_flowPhaseWriteSummary}";
        SetStatus($"[OP {n}/{m}] [{safeName}] {actionText}{phaseWriteText}");

        string phaseName = "";
        if (_flowReceipt?.Operations != null
            && _flowCurrentOpIndex >= 0
            && _flowCurrentOpIndex < _flowReceipt.Operations.Count)
        {
            var op = _flowReceipt.Operations[_flowCurrentOpIndex];
            if (op?.Phases != null && op.Phases.Count > 0)
                phaseName = op.Phases[0]?.Name ?? "";
        }
        bool running = actionText.IndexOf("Running", StringComparison.OrdinalIgnoreCase) >= 0;
        PublishFlowSnapshot(_flowCurrentOpIndex, 0, safeName, phaseName, running);
    }

    private static string BuildPhaseWriteSummary(int loadedPhases, int noOfPhases, int totalWritten)
    {
        if (noOfPhases <= 0)
            return "Phase write: no phases";

        string result;
        if (loadedPhases >= noOfPhases && totalWritten > 0)
            result = "OK";
        else if (loadedPhases >= noOfPhases)
            result = "NO FIELDS";
        else if (loadedPhases > 0)
            result = "PARTIAL";
        else
            result = "NOT WRITTEN";

        return $"Phase write: {result} ({loadedPhases}/{noOfPhases}), Fields={totalWritten}";
    }

    private IUANode GetPlcPhaseNodeByIndex(int index)
    {
        if (_phasesRoot == null || index < 0)
            return null;
        try
        {
            return _phasesRoot.Get(index.ToString(CultureInfo.InvariantCulture)) as IUANode;
        }
        catch
        {
            return null;
        }
    }

    private static IUAObject GetBatchEditorDataNode()
        => Project.Current?.GetObject("Model/UIData/BatchesEditorData/BatchEditorData") as IUAObject;

    private static IUAObject GetBatchDownloadToPlcDataNode()
        => Project.Current?.GetObject(BatchDownloadToPlcDataPath) as IUAObject;

    /// <summary>将本次实际写入 PLC 的 Batch/Recipe 信息保存到中间 Model，供 UI 或其它逻辑读取。</summary>
    private static void SaveDownloadedBatchToPlcModel(
        string batchName,
        string recipeName,
        string comments,
        int batchId,
        int batchStatus,
        int recipeId,
        int noOfOperations)
    {
        var snapshot = GetBatchDownloadToPlcDataNode();
        if (snapshot == null)
        {
            Log.Warning(LogCategory, $"SaveDownloadedBatchToPlcModel：未找到 {BatchDownloadToPlcDataPath}。");
            return;
        }

        TrySetString(snapshot.GetVariable("Name"), batchName ?? "");
        TrySetString(snapshot.GetVariable("Recipe"), recipeName ?? "");
        TrySetString(snapshot.GetVariable("Comments"), comments ?? "");
        TrySetInt32(snapshot.GetVariable("BatchID"), batchId);
        TrySetInt32(snapshot.GetVariable("BatchStatus"), batchStatus);
        TrySetInt32(snapshot.GetVariable("RecipeID"), recipeId);
        TrySetInt32(snapshot.GetVariable("NoOfOperations"), noOfOperations);
        TrySetString(snapshot.GetVariable("DownloadDateTime"), RecipeDatabaseTreeLoader.FormatStoredCreatedDateTimeNow());
        TrySetString(snapshot.GetVariable("DownloadedBy"), ResolveDownloadUserBrowseName());
        TrySetBoolean(snapshot.GetVariable("FlowBatchFinished"), false);
        BumpFlowRefreshTick(snapshot);
    }

    private static void SaveDownloadedDefaultOperationToModel(string operationName)
    {
        var snapshot = GetBatchDownloadToPlcDataNode();
        if (snapshot == null)
            return;

        bool hasOperation = !string.IsNullOrWhiteSpace(operationName);
        TrySetString(snapshot.GetVariable("OperationName"), operationName ?? "");
        TrySetString(snapshot.GetVariable("PhaseName"), "");
        TrySetInt32(snapshot.GetVariable("RunningOpIndex"), hasOperation ? 0 : -1);
        TrySetInt32(snapshot.GetVariable("RunningPhaseIndex"), -1);
        TrySetBoolean(snapshot.GetVariable("FlowIsRunning"), false);
        TrySetBoolean(snapshot.GetVariable("FlowBatchFinished"), false);
        BumpFlowRefreshTick(snapshot);
    }

    private static void BumpFlowRefreshTick(IUAObject snapshot)
    {
        var tickVar = snapshot?.GetVariable("FlowRefreshTick") ?? snapshot?.GetVariable("RecipeRefreshTick");
        if (tickVar == null) return;
        int tick = 0;
        try
        {
            if (tickVar.Value?.Value != null)
                tick = Convert.ToInt32(tickVar.Value.Value, CultureInfo.InvariantCulture);
        }
        catch { }
        TrySetInt32(tickVar, tick + 1);
    }

    private static string ResolveDownloadUserBrowseName()
    {
        string fromLogin = LoginButtonLogic.CurrentLoginUserBrowseName;
        if (!string.IsNullOrWhiteSpace(fromLogin))
            return fromLogin.Trim();

        string fromManager = RecipeDatabaseManager.TryGetInstanceUserBrowseName();
        if (!string.IsNullOrEmpty(fromManager))
            return fromManager;

        return "";
    }

    private static string ReadStringVariable(IUAObject owner, string browseName)
    {
        var v = owner?.GetVariable(browseName);
        if (v?.Value == null)
            return "";
        object val = v.Value.Value;
        if (val == null)
            return "";
        if (val is LocalizedText lt)
            return lt.Text ?? "";
        return val.ToString() ?? "";
    }

    private bool TryReadRunningOpIndex(out int index)
    {
        index = 0;
        var v = LogicObject.GetVariable("RunningOpIndex");
        if (v == null)
        {
            // 未配置时使用默认第一个（0 基）。
            return true;
        }

        try
        {
            object raw = v.Value?.Value;
            if (raw == null)
                return true;

            index = Convert.ToInt32(raw);
            if (index < 0)
            {
                Log.Error(LogCategory, $"RunningOpIndex 不能小于 0，当前值={index}。");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(LogCategory, $"RunningOpIndex 解析失败：{ex.Message}");
            return false;
        }
    }

    private static string ReadStringVariableValue(IUAVariable v)
    {
        if (v?.Value == null)
            return "";
        object val = v.Value.Value;
        if (val == null)
            return "";
        if (val is LocalizedText lt)
            return lt.Text ?? "";
        return val.ToString() ?? "";
    }

    private static RecipeDatabaseTreeLoader.ReceiptNode FindReceiptByName(string recipeName)
    {
        if (string.IsNullOrWhiteSpace(recipeName))
            return null;
        var loader = RecipeDatabaseTreeLoader.Instance;
        if (loader?.Tree == null)
            return null;

        foreach (var r in loader.Tree)
        {
            if (string.Equals(r?.Name, recipeName, StringComparison.OrdinalIgnoreCase))
                return r;
        }
        return null;
    }

    private int WritePhaseColumnsToPlcPhaseNode(IUANode phaseNode, Dictionary<string, object> cols)
    {
        if (phaseNode == null || cols == null || cols.Count == 0)
            return 0;

        int written = 0;
        WritePhaseColumnsRecursive(phaseNode, cols, "", ref written);
        return written;
    }

    private void WritePhaseColumnsRecursive(IUANode node, Dictionary<string, object> cols, string parentPath, ref int written)
    {
        if (node == null)
            return;

        string nodePath = string.IsNullOrEmpty(parentPath)
            ? node.BrowseName
            : parentPath + "." + node.BrowseName;

        if (node is IUAVariable v)
        {
            string key = v.BrowseName;
            if (!string.IsNullOrEmpty(key)
                && !IsPhaseMetaFieldName(key)
                && cols.TryGetValue(key, out var raw)
                && TryConvertPhaseColumnValueForVariable(v, raw, out object converted))
            {
                if (TrySetVariable(v, converted))
                {
                    string tagValue = nodePath + "=" + FormatDownloadLogValue(converted);
                    _downloadedTagValues.Add(tagValue);
                    written++;
                }
            }
        }

        if (node.Children == null)
            return;
        foreach (var child in node.Children)
        {
            if (child == null || IsPhaseMetaFieldName(child.BrowseName))
                continue;
            WritePhaseColumnsRecursive(child, cols, nodePath, ref written);
        }
    }

    private void BeginDownloadTagLog()
    {
        _downloadedTagValues.Clear();
    }

    private void WriteDownloadInt32(IUAVariable variable, int value, string tagPath)
    {
        if (TrySetInt32(variable, value))
            _downloadedTagValues.Add(tagPath + "=" + FormatDownloadLogValue(value));
    }

    private void WriteDownloadBoolean(IUAVariable variable, bool value, string tagPath)
    {
        if (TrySetBoolean(variable, value))
            _downloadedTagValues.Add(tagPath + "=" + FormatDownloadLogValue(value));
    }

    private void WriteDownloadString(IUAVariable variable, string value, string tagPath)
    {
        string normalizedValue = value ?? "";
        if (TrySetString(variable, normalizedValue))
            _downloadedTagValues.Add(tagPath + "=" + FormatDownloadLogValue(normalizedValue));
    }

    private void FlushDownloadTagLog(string context)
    {
        for (int index = 0; index < _downloadedTagValues.Count; index++)
            Log.Info(LogCategory, $"DownloadToPLC TAG [{index + 1}/{_downloadedTagValues.Count}] {_downloadedTagValues[index]}");
        Log.Info(LogCategory, $"DownloadToPLC TAG summary: Context='{context}', Total={_downloadedTagValues.Count}.");
    }

    private static string FormatDownloadLogValue(object value)
    {
        if (value == null) return "<null>";
        if (value is LocalizedText localizedText) return localizedText.Text ?? string.Empty;
        if (value is Array array)
        {
            var values = new string[array.Length];
            for (int index = 0; index < array.Length; index++)
                values[index] = Convert.ToString(array.GetValue(index), CultureInfo.InvariantCulture) ?? string.Empty;
            return "[" + string.Join(",", values) + "]";
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static bool IsPhaseMetaFieldName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return true;
        return string.Equals(name, "Description", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "SymbolName", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "BlockRead", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryConvertPhaseColumnValueForVariable(IUAVariable v, object raw, out object converted)
    {
        converted = null;
        if (v == null)
            return false;
        if (raw == null || raw == DBNull.Value)
            return false;

        try
        {
            if (TryGetRankOneTemplateArray(v, out var template))
            {
                converted = CoerceRawToRankOneArray(raw, template);
                return converted != null;
            }

            if (raw is LocalizedText lt)
            {
                converted = lt.Text ?? "";
                return true;
            }
            if (raw is bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or string)
            {
                converted = ConvertScalarByDataType(v, raw);
                return true;
            }

            converted = raw.ToString() ?? "";
            return true;
        }
        catch
        {
            return TryParseJsonArray(raw, out converted);
        }
    }

    private static bool TryGetRankOneTemplateArray(IUAVariable v, out Array template)
    {
        template = null;
        if (v == null)
            return false;
        try
        {
            object current = v.Value?.Value;
            if (current is Array arr && arr.Rank == 1 && arr.Length > 0)
            {
                template = arr;
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static Array CoerceRawToRankOneArray(object raw, Array template)
    {
        if (raw == null || raw == DBNull.Value || template == null || template.Length <= 0)
            return null;

        int len = template.Length;
        Type elementType = template.GetValue(0)?.GetType() ?? typeof(string);

        // 若源值本身就是一维数组，按目标长度与元素类型拷贝/补齐。
        if (raw is Array srcArr && srcArr.Rank == 1)
        {
            Array result = Array.CreateInstance(elementType, len);
            int copy = Math.Min(len, srcArr.Length);
            for (int i = 0; i < copy; i++)
                result.SetValue(ConvertArrayElement(srcArr.GetValue(i), elementType), i);
            for (int i = copy; i < len; i++)
                result.SetValue(ConvertArrayElement("0", elementType), i);
            return result;
        }

        string s = raw.ToString()?.Trim() ?? "";
        if (s.Length == 0)
            s = "0";

        if (s.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                if (elementType == typeof(bool))
                {
                    var parsed = JsonSerializer.Deserialize<bool[]>(s);
                    return parsed == null ? null : PadOrTrimBoolArray(parsed, len);
                }
                if (elementType == typeof(float))
                {
                    var parsed = JsonSerializer.Deserialize<double[]>(s);
                    return parsed == null ? null : PadOrTrimFloatArray(parsed, len);
                }
                if (elementType == typeof(double))
                {
                    var parsed = JsonSerializer.Deserialize<double[]>(s);
                    return parsed == null ? null : PadOrTrimDoubleArray(parsed, len);
                }
                if (elementType == typeof(int))
                {
                    var parsed = JsonSerializer.Deserialize<int[]>(s);
                    return parsed == null ? null : PadOrTrimIntArray(parsed, len);
                }
                if (elementType == typeof(long))
                {
                    var parsed = JsonSerializer.Deserialize<long[]>(s);
                    return parsed == null ? null : PadOrTrimLongArray(parsed, len);
                }
                if (elementType == typeof(string))
                {
                    var parsed = JsonSerializer.Deserialize<string[]>(s);
                    return parsed == null ? null : PadOrTrimStringArray(parsed, len);
                }
            }
            catch
            {
            }
        }

        // 兼容历史格式：以 ';' 分隔，未提供位数则按 0 补齐。
        var parts = s.Split(';');
        Array fallback = Array.CreateInstance(elementType, len);
        for (int i = 0; i < len; i++)
        {
            string p = i < parts.Length ? parts[i].Trim() : "0";
            fallback.SetValue(ConvertArrayElement(p, elementType), i);
        }
        return fallback;
    }

    private static object ConvertArrayElement(object raw, Type elementType)
    {
        string s = raw?.ToString()?.Trim() ?? "0";
        if (elementType == typeof(bool))
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        if (elementType == typeof(float))
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f;
        if (elementType == typeof(double))
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0.0;
        if (elementType == typeof(int))
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0;
        if (elementType == typeof(long))
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0L;
        if (elementType == typeof(uint))
            return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) ? u : 0u;
        if (elementType == typeof(string))
            return raw?.ToString() ?? "";
        return Convert.ChangeType(0, elementType, CultureInfo.InvariantCulture);
    }

    private static Array PadOrTrimBoolArray(bool[] src, int len)
    {
        var result = new bool[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length && src[i];
        return result;
    }

    private static Array PadOrTrimFloatArray(double[] src, int len)
    {
        var result = new float[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length ? (float)src[i] : 0f;
        return result;
    }

    private static Array PadOrTrimDoubleArray(double[] src, int len)
    {
        var result = new double[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length ? src[i] : 0.0;
        return result;
    }

    private static Array PadOrTrimIntArray(int[] src, int len)
    {
        var result = new int[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length ? src[i] : 0;
        return result;
    }

    private static Array PadOrTrimLongArray(long[] src, int len)
    {
        var result = new long[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length ? src[i] : 0L;
        return result;
    }

    private static Array PadOrTrimStringArray(string[] src, int len)
    {
        var result = new string[len];
        for (int i = 0; i < len; i++)
            result[i] = i < src.Length ? (src[i] ?? "") : "";
        return result;
    }

    private static object ConvertScalarByDataType(IUAVariable v, object raw)
    {
        NodeId t = v.DataType;
        if (t == OpcUa.DataTypes.Boolean) return Convert.ToBoolean(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.Int16) return Convert.ToInt16(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.Int32) return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.Int64) return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.UInt16) return Convert.ToUInt16(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.UInt32) return Convert.ToUInt32(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.UInt64) return Convert.ToUInt64(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.Float) return Convert.ToSingle(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.Double) return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
        if (t == OpcUa.DataTypes.String) return raw.ToString() ?? "";
        return raw;
    }

    private static bool TryParseJsonArray(object raw, out object arr)
    {
        arr = null;
        string s = raw?.ToString()?.Trim();
        if (string.IsNullOrEmpty(s) || s[0] != '[')
            return false;

        try { arr = JsonSerializer.Deserialize<bool[]>(s); if (arr != null) return true; } catch { }
        try { arr = JsonSerializer.Deserialize<int[]>(s); if (arr != null) return true; } catch { }
        try { arr = JsonSerializer.Deserialize<double[]>(s); if (arr != null) return true; } catch { }
        try { arr = JsonSerializer.Deserialize<string[]>(s); if (arr != null) return true; } catch { }
        return false;
    }

    private static bool TrySetVariable(IUAVariable v, object value)
    {
        if (v == null) return false;
        try
        {
            v.Value = new UAValue(value);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(LogCategory, $"写入变量（{v.BrowseName}）失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>从库读 BatchID，失败则用批次名哈希（long，不做 DINT 裁剪）。</summary>
    private static long ReadRawBatchId(string batchName)
    {
        if (string.IsNullOrEmpty(batchName))
            return 0;

        try
        {
            var store = Project.Current?.GetObject("DataStores")?.Get<Store>("ReceiptDB");
            if (store == null)
                return batchName.GetHashCode();

            store.Query($"SELECT BatchID FROM Batches WHERE Name='{EscapeSql(batchName)}'", out _, out object[,] rows);
            if (rows == null || rows.GetLength(0) == 0)
                return batchName.GetHashCode();

            object cell = rows[0, 0];
            if (cell == null || cell == DBNull.Value)
                return batchName.GetHashCode();

            return Convert.ToInt64(cell);
        }
        catch (Exception ex)
        {
            Log.Warning(LogCategory, $"读取 BatchID 失败，使用哈希：{ex.Message}");
            return batchName.GetHashCode();
        }
    }

    /// <summary>仅用于写入 PLC 的 BatchID：落在 Int32 内则原值，否则取绝对值十进制末尾 <see cref="PlcBatchIdSuffixDigits"/> 位。</summary>
    private static int ToPlcDintId(long raw)
    {
        if (raw >= int.MinValue && raw <= int.MaxValue)
            return (int)raw;

        ulong magnitude = raw == long.MinValue
            ? (ulong)long.MaxValue + 1UL
            : (ulong)(raw < 0 ? -raw : raw);

        string s = magnitude.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (s.Length > PlcBatchIdSuffixDigits)
            s = s.Substring(s.Length - PlcBatchIdSuffixDigits);

        if (!long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long tail))
            return 0;
        return tail > int.MaxValue ? int.MaxValue : (int)tail;
    }

    private static string EscapeSql(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        return s.Replace("'", "''");
    }

    private static bool TrySetInt32(IUAVariable v, int value)
    {
        if (v == null) return false;
        try
        {
            v.Value = value;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(LogCategory, $"写入 Int32（{v.BrowseName}）失败：{ex.Message}");
            return false;
        }
    }

    private static bool TrySetBoolean(IUAVariable v, bool value)
    {
        if (v == null) return false;
        try
        {
            v.Value = value;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(LogCategory, $"写入 Boolean（{v.BrowseName}）失败：{ex.Message}");
            return false;
        }
    }

    private static bool TryWriteHandshakeBoolean(IUAVariable variable, bool value, string description)
    {
        if (variable == null)
        {
            Log.Warning(LogCategory, $"写入 OperationHandshake Model Boolean（{description}）失败：变量为空。");
            return false;
        }

        if (!TrySetBoolean(variable, value))
            return false;
        Log.Info(LogCategory, $"OperationHandshake Model Boolean 写入：{description}, Variable='{variable.BrowseName}', Value={value}.");
        return true;
    }

    private static bool TrySetString(IUAVariable v, string value)
    {
        if (v == null) return false;
        try
        {
            v.Value = value ?? "";
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(LogCategory, $"写入 String（{v.BrowseName}）失败：{ex.Message}");
            return false;
        }
    }

    private void SetStatus(string text)
    {
        if (_statusText == null)
            return;
        try
        {
            _statusText.Value = text ?? "";
        }
        catch
        {
            // 状态文本不应影响主流程
        }
    }

    private void PublishFlowSnapshot(int opIndex, int phaseIndex, string opName, string phaseName, bool isRunning)
    {
        var snapshot = GetBatchDownloadToPlcDataNode();
        if (snapshot == null) return;
        TrySetString(snapshot.GetVariable("OperationName"), opName ?? "");
        TrySetString(snapshot.GetVariable("PhaseName"), phaseName ?? "");
        if (opIndex >= 0)
            TrySetInt32(snapshot.GetVariable("RunningOpIndex"), opIndex);
        if (phaseIndex >= 0)
            TrySetInt32(snapshot.GetVariable("RunningPhaseIndex"), phaseIndex);
        TrySetBoolean(snapshot.GetVariable("FlowIsRunning"), isRunning);
        if (!isRunning && opIndex < 0)
        {
            TrySetInt32(snapshot.GetVariable("RunningOpIndex"), -1);
            TrySetInt32(snapshot.GetVariable("RunningPhaseIndex"), -1);
            TrySetBoolean(snapshot.GetVariable("FlowBatchFinished"), true);
        }
        else if (isRunning)
            TrySetBoolean(snapshot.GetVariable("FlowBatchFinished"), false);
        BumpFlowRefreshTick(snapshot);
    }
}
