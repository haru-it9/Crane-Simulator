using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class TaskSwitchMethodCsvPair
{
    public TextAsset switchScheduleCsv;
    public TextAsset workConditionsCsv;
}

public partial class TaskSwitchExperimentManager
{
    [Header("SwitchMethod別CSV設定")]
    [Tooltip("ONにすると、選択したSwitch Methodに対応する2つのCSVを実験開始時に適用します。両方の登録が必要です。")]
    [SerializeField] private bool useSwitchMethodCsvPairs;
    [SerializeField] private TaskSwitchMethodCsvPair confirmAfterDisplaySwitchCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair countdownCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair phaseBoundaryCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair operatorInitiatedCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair countdownOperatorInitiatedCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair announcedPhaseBoundaryCsv = new TaskSwitchMethodCsvPair();
    [SerializeField] private TaskSwitchMethodCsvPair announcedPhaseBoundaryOperatorInitiatedCsv = new TaskSwitchMethodCsvPair();

    [Header("CSV作業条件（Source:サイクル / Target:切替番号）")]
    [Tooltip("role,index,pickupX,pickupZ,placementX,placementZ,pickupCount,placementCount。座標はワールドXZ[m]。")]
    [SerializeField] private TextAsset workConditionsCsv;
    [Tooltip("Pilot Experiment専用の作業条件です。")]
    [SerializeField] private TextAsset pilotWorkConditionsCsv;
    [Tooltip("短縮予備実験のTarget行を並べ替えるシード。同じ値で同じ順番になります。")]
    [SerializeField] private int pilotTargetOrderSeed;
    private int[] shortPilotTargetOrder;
    [SerializeField] private TaskSwitchTargetTaskPattern targetTaskPattern = TaskSwitchTargetTaskPattern.Move1ToLiftUp;
    private TaskSwitchTargetTaskPattern activeTargetTaskPattern;
    private TaskSwitchWorkCondition activeTargetWorkCondition;
    private List<TaskSwitchWorkCondition> experimentWorkConditions = new List<TaskSwitchWorkCondition>();
    private TextAsset runSwitchScheduleCsv, runWorkConditionsCsv;
    private bool runUseSwitchScheduleCsv, runCsvFilesLoaded;
    private bool HasActiveRunCsvFiles => runCsvFilesLoaded &&
        currentState != TaskSwitchExperimentState.Idle && currentState != TaskSwitchExperimentState.Completed;
    private TextAsset EffectiveSwitchScheduleCsv => pilotExperiment ? null : HasActiveRunCsvFiles ? runSwitchScheduleCsv :
        useSwitchMethodCsvPairs ? SelectedMethodCsvPair?.switchScheduleCsv : switchScheduleCsv;
    private TextAsset PilotWorkFile
    {
        get
        {
            if (UsesTimingWorkProtocol)
                return Resources.Load<TextAsset>("PilotSwitchTimingWorkConditions");

            int pattern = GetShortPilotWorkPattern();
            if (pattern != 0)
                return Resources.Load<TextAsset>("PilotWorkConditionsPattern" + pattern);

            return pilotWorkConditionsCsv != null ? pilotWorkConditionsCsv :
                Resources.Load<TextAsset>("TaskSwitchPilotWorkConditions");
        }
    }

    private int GetShortPilotWorkPattern()
    {
        if (!pilotShortRun) return 0;
        // Mode 7 changes only the arrow timing; share mode 2's 7-second work pattern.
        if (pilotCondition == PilotCondition.Condition7_Countdown7s_InputTriggeredFade) return 2;
        if ((int)pilotCondition >= 1 && (int)pilotCondition <= 6)
            return (int)pilotCondition;

        // Custom retains the previous automatic CSV mapping.
        if (Mathf.Approximately(pilotSwitchDeadlineSeconds, 7f))
        {
            if (switchMethod == TaskSwitchMethod.Countdown &&
                pilotDirectionDisplay == PilotDirectionDisplay.None) return 1;
            if (switchMethod != TaskSwitchMethod.CountdownOperatorInitiated) return 0;
            switch (pilotDirectionDisplay)
            {
                case PilotDirectionDisplay.None: return 2;
                case PilotDirectionDisplay.Temporary:
                case PilotDirectionDisplay.MovementPhaseTemporary: return 3;
                case PilotDirectionDisplay.Continuous: return 4;
            }
        }

        if (switchMethod == TaskSwitchMethod.CountdownOperatorInitiated &&
            pilotDirectionDisplay == PilotDirectionDisplay.None)
        {
            if (Mathf.Approximately(pilotSwitchDeadlineSeconds, 3f)) return 5;
            if (Mathf.Approximately(pilotSwitchDeadlineSeconds, 10f)) return 6;
        }
        return 0;
    }
    private TextAsset EffectiveWorkConditionsCsv => HasActiveRunCsvFiles ? runWorkConditionsCsv :
        pilotExperiment ? PilotWorkFile :
        useSwitchMethodCsvPairs ? SelectedMethodCsvPair?.workConditionsCsv : workConditionsCsv;
    private bool ShouldUseSwitchScheduleCsv => !pilotExperiment && (HasActiveRunCsvFiles ? runUseSwitchScheduleCsv :
        useSwitchMethodCsvPairs || useSwitchScheduleCsv);
    public string WorkConditionsCsvText => EffectiveWorkConditionsCsv != null ? EffectiveWorkConditionsCsv.text : "";
    public string ActiveTargetWorkConditionJson => activeTargetWorkCondition != null ? JsonUtility.ToJson(activeTargetWorkCondition) : "";
    public TaskSwitchTargetTaskPattern ActiveTargetTaskPattern => activeTargetTaskPattern;

    /// <summary>
    /// Preview the selected run's CSV goal without applying it to the crane/display.
    /// This also handles a Source return at a pending phase boundary before confirmation.
    /// </summary>
    public bool TryGetCognitiveSupportTargetPosition(
        int craneIndex, CraneStatusManager.WorkPhase phase,
        out float targetX, out float targetZ)
    {
        TaskSwitchWorkCondition condition = null;
        if (targetCondition != null && craneIndex == targetCondition.craneIndex)
            condition = activeTargetWorkCondition;
        else if (sourceCondition != null && craneIndex == sourceCondition.craneIndex)
            condition = SourceWorkCondition(sourceCycleController != null
                ? sourceCycleController.CurrentCycleNumber : 1);

        targetX = targetZ = 0f;
        if (condition == null) return false;
        bool pickup = phase == CraneStatusManager.WorkPhase.Move1 ||
            phase == CraneStatusManager.WorkPhase.LiftUp;
        targetX = pickup ? condition.pickupX : condition.placementX;
        targetZ = pickup ? condition.pickupZ : condition.placementZ;
        return true;
    }

    /// <summary>Read the selected CSV pickup weight without applying targets or changing the load plan.</summary>
    public bool TryGetCognitiveSupportPickupTargetWeightKg(int craneIndex, out float targetWeightKg)
    {
        targetWeightKg = 0f;
        TaskSwitchWorkCondition condition = null;
        if (targetCondition != null && craneIndex == targetCondition.craneIndex) condition = activeTargetWorkCondition;
        else if (sourceCondition != null && craneIndex == sourceCondition.craneIndex)
            condition = SourceWorkCondition(sourceCycleController != null ? sourceCycleController.CurrentCycleNumber : 1);
        CraneInstance crane = craneRegistry != null ? craneRegistry.GetCraneByRuntimeIndex(craneIndex) : null;
        BoardGenerator generator = crane != null ? crane.BoardGenerator : null;
        if (generator == null && crane != null) generator = crane.GetComponentInChildren<BoardGenerator>(true);
        if (condition == null || generator == null) return false;
        int count, spawn;
        return generator.TryGetPickupTargetWeightKg(condition.pickupX, condition.pickupZ, condition.pickupCount,
            out targetWeightKg, out count, out spawn);
    }

    private TaskSwitchMethodCsvPair SelectedMethodCsvPair
    {
        get
        {
            switch (switchMethod)
            {
                case TaskSwitchMethod.ConfirmAfterDisplaySwitch: return confirmAfterDisplaySwitchCsv;
                case TaskSwitchMethod.Countdown: return countdownCsv;
                case TaskSwitchMethod.PhaseBoundary: return phaseBoundaryCsv;
                case TaskSwitchMethod.OperatorInitiated: return operatorInitiatedCsv;
                case TaskSwitchMethod.CountdownOperatorInitiated: return countdownOperatorInitiatedCsv;
                case TaskSwitchMethod.AnnouncedPhaseBoundary: return announcedPhaseBoundaryCsv;
                case TaskSwitchMethod.AnnouncedPhaseBoundaryOperatorInitiated: return announcedPhaseBoundaryOperatorInitiatedCsv;
                default: return null;
            }
        }
    }

    private int pilotSourceRows;
    private TaskSwitchWorkCondition SourceWorkCondition(int cycle)
    {
        int index = pilotExperiment && pilotSourceRows > 0 ? (cycle - 1) % pilotSourceRows + 1 : cycle;
        return experimentWorkConditions.Find(c => c.role == "Source" && c.index == index);
    }
    private void SelectTargetCondition(int switchIndex)
    {
        var entry=scheduledSwitches.Find(e=>e.switchIndex==switchIndex);
        activeTargetTaskPattern=entry!=null ? entry.targetTaskPattern : targetTaskPattern;
        if (pilotExperiment)
        {
            activeTargetTaskPattern = TaskSwitchTargetTaskPattern.Move1ToLiftUp;
            pilotFullCycle = PilotFullCycleFor(switchIndex);
        }
        int targetRowIndex = shortPilotTargetOrder != null &&
            switchIndex > 0 && switchIndex <= shortPilotTargetOrder.Length
            ? shortPilotTargetOrder[switchIndex - 1] : switchIndex;
        activeTargetWorkCondition = experimentWorkConditions.Find(c => c.role == "Target" && c.index == targetRowIndex);
    }
    private int[] BuildShortPilotTargetOrder()
    {
        var order = new int[PilotRequiredSwitches];
        for (int i = 0; i < order.Length; i++) order[i] = i + 1;
        var random = new System.Random(pilotTargetOrderSeed);
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            int row = order[i];
            order[i] = order[j];
            order[j] = row;
        }
        if (PilotTimingConditionNumber == 0) return order;

        // A Williams design balances both position and adjacent patterns across six conditions.
        int[] offsets = { 0, 1, 5, 2, 4, 3 };
        int[] balancedOrder = new int[order.Length];
        for (int i = 0; i < balancedOrder.Length; i++)
            balancedOrder[i] = order[(PilotTimingConditionNumber - 1 + offsets[i]) % order.Length];
        return balancedOrder;
    }

    private string BuildMainStudyWorkCsv(TextAsset sharedWorkFile)
    {
        const string routeResource = "MainStudySourceRoutes";
        TextAsset routes = Resources.Load<TextAsset>(routeResource);
        if (routes == null || sharedWorkFile == null)
            throw new FormatException("本検証には MainStudySourceRoutes と共有の切替先作業CSVが必要です。");

        string[] sharedLines = sharedWorkFile.text.Split('\n');
        var selected = new List<string> { sharedLines[0].Trim() };
        string prefix = pilotCondition.ToString() + ",";
        foreach (string rawLine in routes.text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                selected.Add(line.Substring(prefix.Length));
        }

        if (selected.Count != TimingSourceCycleLimit + 1)
            throw new FormatException($"{routeResource}: {pilotCondition} のSource経路は{TimingSourceCycleLimit}サイクル必要です。");

        foreach (string rawLine in sharedLines)
        {
            string line = rawLine.Trim();
            if (line.StartsWith("Target,", StringComparison.Ordinal)) selected.Add(line);
        }

        return string.Join("\n", selected);
    }

    private bool LoadExperimentConditions()
    {
        try
        {
            // Resolve from Inspector for this start, not from the previous run's snapshot.
            var pair = SelectedMethodCsvPair;
            if(!pilotExperiment && useSwitchMethodCsvPairs && (pair==null || pair.switchScheduleCsv==null || pair.workConditionsCsv==null))
                throw new FormatException($"{switchMethod}: SwitchMethod別設定のSwitch Schedule CSVとWork Conditions CSVを両方登録してください。");
            TextAsset scheduleFile = pilotExperiment ? null : useSwitchMethodCsvPairs ? pair.switchScheduleCsv : switchScheduleCsv;
            TextAsset workFile = pilotExperiment ? PilotWorkFile : useSwitchMethodCsvPairs ? pair.workConditionsCsv : workConditionsCsv;
            bool scheduleEnabled = !pilotExperiment && (useSwitchMethodCsvPairs || useSwitchScheduleCsv);
            var schedule=scheduleEnabled && scheduleFile!=null
                ? TaskSwitchConditionCsv.ParseSchedule(scheduleFile.text,targetTaskPattern,sourceTotalCycleCount)
                : new List<TaskSwitchScheduleRow>();
            string workCsv = IsMainStudy ? BuildMainStudyWorkCsv(workFile) : workFile != null ? workFile.text : null;
            int sourceRouteCount = IsMainStudy ? TimingSourceCycleLimit : SourceTotalCycleCount;
            var work = workCsv != null ? TaskSwitchConditionCsv.ParseWork(workCsv, sourceRouteCount, pilotExperiment)
                : new List<TaskSwitchWorkCondition>();
            if (IsMainStudy)
            {
                for (int cycle = 1; cycle <= sourceRouteCount; cycle++)
                {
                    var route = work.Find(c => c.role == "Source" && c.index == cycle);
                    if (route == null) throw new FormatException($"MainStudySourceRoutes: {pilotCondition} のSource {cycle} がありません。");
                    EmitEvent("MainStudySourceRouteAssigned", FormattableString.Invariant(
                        $"Condition={pilotCondition};Cycle={cycle};PickupX={route.pickupX};PickupZ={route.pickupZ};PlacementX={route.placementX};PlacementZ={route.placementZ};PickupCount={route.pickupCount};PlacementCount={route.placementCount}"));
                }
            }
            pilotSourceRows = pilotExperiment ? work.FindAll(c => c.role == "Source").Count : 0;
            if (pilotExperiment)
            {
                if (workFile == null) throw new FormatException("予備実験には Pilot Work Conditions CSV が必要です。");
                for (int i = 1; i <= PilotRequiredSwitches; i++)
                    if (!work.Exists(c => c.role == "Target" && c.index == i))
                        throw new FormatException("Missing Target work condition: " + i);
            }
            if(workFile!=null)
            {
                foreach(var e in schedule) if(!work.Exists(c=>c.role=="Target" && c.index==e.switchIndex)) throw new FormatException("Missing Target work condition: " + e.switchIndex);
            }
            else if(schedule.Exists(e=>e.targetTaskPattern==TaskSwitchTargetTaskPattern.Move2ToPlace) || targetTaskPattern==TaskSwitchTargetTaskPattern.Move2ToPlace)
                throw new FormatException("Move2ToPlace requires Work Conditions CSV to specify the preloaded boards");
            work.Sort((a,b)=>a.index.CompareTo(b.index));
            runSwitchScheduleCsv=scheduleFile; runWorkConditionsCsv=workFile;
            runUseSwitchScheduleCsv=scheduleEnabled; runCsvFilesLoaded=true;
            experimentWorkConditions=work;
            shortPilotTargetOrder = pilotExperiment && pilotShortRun ? BuildShortPilotTargetOrder() : null;
            if(workFile!=null) sourceCondition.workPhase=CraneStatusManager.WorkPhase.Move1;
            scheduledSwitches.Clear();
            foreach(var e in schedule) scheduledSwitches.Add(new ScheduledSwitchEntry { switchIndex=e.switchIndex,sourceCycle=e.sourceCycle,sourcePhase=e.sourcePhase,
                minimumDelaySeconds=e.minimumDelaySeconds,maximumDelaySeconds=e.maximumDelaySeconds,targetTaskPattern=e.targetTaskPattern });
            SelectTargetCondition(1);
            if(sourceCycleController!=null) sourceCycleController.SetExperimentConditions(work.FindAll(c=>c.role=="Source").ToArray(), pilotExperiment);
            return true;
        }
        catch(Exception e) { Debug.LogError("TaskSwitch CSV: " + e.Message,this);return false; }
    }
    private bool ValidatePilotWorkAvailability()
    {
        if (!pilotExperiment || pilotCondition == PilotCondition.Custom) return true;
        foreach (var work in experimentWorkConditions)
        {
            bool source = work.role == "Source";
            var crane = craneRegistry.GetCraneByRuntimeIndex(source ? sourceCondition.craneIndex : targetCondition.craneIndex);
            var generator = crane != null ? crane.BoardGenerator : null;
            int required = work.pickupCount;
            // Source stocks persist; Target stocks are reset for every request.
            if (source)
            {
                required = 0;
                if (!UsesTimingWorkProtocol)
                    foreach (var row in experimentWorkConditions)
                        if (row.role == "Source" && row.pickupX == work.pickupX && row.pickupZ == work.pickupZ)
                            required += row.pickupCount;

                int firstCycle = UsesTimingWorkProtocol ? 1 : PilotRequiredSourceCycles + 1;
                int lastCycle = UsesTimingWorkProtocol ? TimingSourceCycleLimit :
                    pilotShortRun ? PilotRequiredSourceCycles + 1 : PilotRequiredSourceCycles;
                for (int cycle = firstCycle; cycle <= lastCycle; cycle++)
                {
                    var plannedWork = SourceWorkCondition(cycle);
                    if (plannedWork != null && plannedWork.pickupX == work.pickupX && plannedWork.pickupZ == work.pickupZ)
                        required += plannedWork.pickupCount;
                }
            }
            float weight; int count, spawn;
            if (generator != null && generator.TryGetPickupTargetWeightKg(
                work.pickupX, work.pickupZ, required, out weight, out count, out spawn)) continue;
            Debug.LogError($"Pilot CSV {runWorkConditionsCsv?.name}: {work.role},{work.index} の置場({work.pickupX},{work.pickupZ})に必要な板{required}枚を確認できません。開始を中止します。", this);
            return false;
        }
        return true;
    }

    private static void ApplyCsvTarget(CraneWorkTargetManager manager,CraneStatusManager.WorkPhase phase,TaskSwitchWorkCondition condition)
    {
        bool pickup=phase==CraneStatusManager.WorkPhase.Move1 || phase==CraneStatusManager.WorkPhase.LiftUp;
        manager.SetFixedTarget(pickup?condition.pickupX:condition.placementX,pickup?condition.pickupZ:condition.placementZ,-1,
            pickup?CraneWorkTargetKind.Pickup:CraneWorkTargetKind.NormalPlacement,CraneWorkTargetSource.ExperimentCondition);
    }
    private bool PrepareCsvWorkCondition(TaskSwitchCraneCondition condition,CraneInstance crane)
    {
        var work=condition==sourceCondition ? SourceWorkCondition(1) : activeTargetWorkCondition;
        if(work==null) return true;
        var load=crane.GetComponentInChildren<CraneWorkLoadPlanManager>(true);
        var generator=crane.GetComponentInChildren<BoardGenerator>(true);
        if(generator==null) generator=interventionScenarioManager.GetBoardGeneratorForCrane(condition.craneIndex);
        if(load==null || generator==null) { Debug.LogError("CSV work requires LoadPlanManager and BoardGenerator",this);return false; }
        List<GameObject> boards;float weight;int spawn;
        if(!generator.TryGetPickupBoards(work.pickupX,work.pickupZ,work.pickupCount,out boards,out weight,out spawn))
        { Debug.LogError($"CSV work {work.role}:{work.index}: not enough boards at pickup ({work.pickupX},{work.pickupZ})",this);return false; }
        load.ClearPlacementRuntimeState();
        load.SetExperimentBoardCounts(work.pickupCount,work.placementCount);
        load.SetPickupTargetWeightKg(weight);
        if(condition==targetCondition && ActiveTargetTaskPattern==TaskSwitchTargetTaskPattern.Move2ToPlace)
        {
            if(crane.LifMagSystem==null) { Debug.LogError("Move2ToPlace requires LifMagSystem",this);return false; }
            // Use the real boards and their CSV weights, rather than resizing a synthetic single plate.
            if(!crane.LifMagSystem.TryPreloadTaskSwitchBoards(boards))
            { Debug.LogError("Move2ToPlace: magnet contact surface or pickup board geometry is missing",this);return false; }
            if(crane.LifMagSystem.AttachedBoards.Count!=boards.Count)
            { Debug.LogError("Move2ToPlace: pickup boards were not attached to the lifting magnet",this);return false; }
            for(int i=0;i<boards.Count;i++)
                if(crane.LifMagSystem.AttachedBoards[i]!=boards[i])
                { Debug.LogError("Move2ToPlace: attached boards differ from the CSV pickup boards",this);return false; }
            load.PreparePlacementPlan(crane.LifMagSystem.GetAttachedTotalWeightKgForDisplay());
        }
        EmitEvent("WorkConditionPrepared", $"Role={work.role};Index={work.index};PickupX={work.pickupX};PickupZ={work.pickupZ};PlacementX={work.placementX};PlacementZ={work.placementZ};PickupCount={work.pickupCount};PlacementCount={work.placementCount};PickupWeightKg={weight}");
        return true;
    }
    private void AcceptOperatorSwitch()
    {
        // The source continues until this click, then switches and starts the target with one confirmation.
        string policy = switchMethod.ToString();
        EmitEvent("OperatorSwitchConfirmationPressed", policy);
        EmitEvent("SwitchTriggerSelected", "Trigger=Operator;Policy=" + policy);
        SwitchControlToTarget(policy, confirmWhenDeferred: true);
        if(currentState==TaskSwitchExperimentState.WaitingForConfirmation) ConfirmTargetTask();
    }
    private void ClearExperimentWorkConditions()
    {
        if(sourceCycleController!=null) sourceCycleController.SetExperimentConditions(null);
        if(targetCycleController!=null) targetCycleController.SetExperimentConditions(null);
        foreach(int index in new[]{sourceCondition.craneIndex,targetCondition.craneIndex})
        {
            var crane=craneRegistry.GetCraneByRuntimeIndex(index);
            var load=crane!=null ? crane.GetComponentInChildren<CraneWorkLoadPlanManager>(true) : null;
            if(load!=null) load.ClearExperimentBoardCounts();
        }
    }
}
