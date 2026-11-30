using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 2基間の切替タイミングだけを管理します。
/// 作業開始状態は既存のCraneInterventionScenarioManagerへ委譲します。
/// </summary>
[DisallowMultipleComponent]
public partial class TaskSwitchExperimentManager : MonoBehaviour
{
    [Serializable]
    private class ScheduledSwitchEntry
    {
        public int switchIndex;
        public int sourceCycle;
        public CraneStatusManager.WorkPhase sourcePhase;
        public float minimumDelaySeconds;
        public float maximumDelaySeconds;
        public bool triggered;
        public TaskSwitchTargetTaskPattern targetTaskPattern;
    }
    [Header("既存Manager参照")]
    [SerializeField] private CraneOperationManager craneOperationManager;
    [SerializeField] private CraneRegistry craneRegistry;
    [SerializeField]
    private CraneInterventionScenarioManager interventionScenarioManager;

    [Header("実験条件")]
    [SerializeField]
    private TaskSwitchMethod switchMethod =
        TaskSwitchMethod.ConfirmAfterDisplaySwitch;

    [SerializeField]
    private TaskSwitchCraneCondition sourceCondition =
        new TaskSwitchCraneCondition
        {
            craneIndex = 0,
            taskName = "Source Task",
            workPhase = CraneStatusManager.WorkPhase.Move1,
            errorType = CraneStatusManager.ErrorType.None
        };

    [SerializeField]
    private TaskSwitchCraneCondition targetCondition =
        new TaskSwitchCraneCondition
        {
            craneIndex = 1,
            taskName = "Target Task",
            workPhase = CraneStatusManager.WorkPhase.Place,
            errorType = CraneStatusManager.ErrorType.ErrorC
        };

    [Tooltip("カウントダウン式で使用する秒数です。")]
    [SerializeField]
    [Min(0f)]
    private float countdownSeconds = 5f;

    [Tooltip("カウントダウン＋作業者主導の期限です。既存のCountdown Secondsとは独立し、Pause中は進みません。")]
    [SerializeField]
    [Min(0f)]
    private float operatorSwitchDeadlineSeconds = 10f;

    public enum PilotDirectionDisplay { None, Temporary, Continuous, MovementPhaseTemporary, InputTriggeredFade }
    public enum PilotWorkOrder { Alternate, ShuffledPairs }
    public enum PilotCondition
    {
        Custom = 0,
        Condition1_Countdown3s_Temporary = 1,
        Condition2_Countdown7s_Temporary = 2,
        Condition3_Countdown10s_Temporary = 3,
        Condition4_AnnouncedBoundary_Temporary = 4,
        Condition5_Countdown7s_None = 5,
        Condition6_Countdown7s_Continuous = 6,
        Condition7_Countdown7s_InputTriggeredFade = 7,
        Timing1_Countdown3s = 8,
        Timing2_Countdown10s = 9,
        Timing3_DetailedBoundary = 10,
        Timing4_SingleAxis = 11,
        Timing5_Immediate = 12,
        Timing6_OperatorInitiated = 13,
        [InspectorName("A 強制（支援なし）")]
        MainImmediate_Unsupported = 14,
        [InspectorName("B 強制（支援あり）")]
        MainImmediate_Supported = 15,
        [InspectorName("C 任意（支援なし）")]
        MainOperatorInitiated_Unsupported = 16,
        [InspectorName("D 任意（支援あり）")]
        MainOperatorInitiated_Supported = 17,
        [InspectorName("E 3秒カウントダウン＋任意（支援なし）")]
        MainCountdown3s_Unsupported = 18,
        [InspectorName("F 3秒カウントダウン＋任意（支援あり）")]
        MainCountdown3s_Supported = 19,
        [InspectorName("G 片軸境界（支援なし）")]
        MainSingleAxis_Unsupported = 20,
        [InspectorName("H 片軸境界（支援あり）")]
        MainSingleAxis_Supported = 21,
        Practice = 22
    }

    [Header("予備実験・本検証")]
    [SerializeField, Tooltip("Custom条件で予備実験設定を使用する場合にオンにします。名前付きの実験条件は自動で有効になります。")]
    private bool pilotExperiment;
    [Tooltip("予備実験・本検証・練習の条件を選択。Practiceは2軸移動とつり上げの練習です。変更は実験終了後に行ってください。")]
    [SerializeField] private PilotCondition pilotCondition = PilotCondition.Custom;
    [SerializeField] private PilotDirectionDisplay pilotDirectionDisplay = PilotDirectionDisplay.None;
    [SerializeField, Min(0.1f)] private float pilotDisplaySeconds = 2f;
    [SerializeField, Min(0f)] private float pilotSwitchDeadlineSeconds = 7f;
    [SerializeField] private PilotWorkOrder pilotWorkOrder = PilotWorkOrder.ShuffledPairs;
    [SerializeField] private bool pilotLongFirst;
    [SerializeField] private int pilotOrderSeed;

    public bool IsPracticeConditionSelected => pilotCondition == PilotCondition.Practice;
    public bool HasNamedPilotCondition => pilotCondition != PilotCondition.Custom;
    public int PracticeSourceCraneIndex => sourceCondition != null ? sourceCondition.craneIndex : 0;

    public bool IsPilotExperiment => pilotExperiment;
    public PilotDirectionDisplay PilotSupport => pilotDirectionDisplay;
    public float PilotDisplaySeconds => pilotDisplaySeconds;

    private static readonly TaskSwitchMethod[] pilotTimingMethods =
    {
        TaskSwitchMethod.CountdownOperatorInitiated,
        TaskSwitchMethod.CountdownOperatorInitiated,
        TaskSwitchMethod.DetailedBoundaryOperatorInitiated,
        TaskSwitchMethod.SingleAxisBoundary,
        TaskSwitchMethod.Immediate,
        TaskSwitchMethod.OperatorInitiated
    };

    private int PilotTimingConditionNumber =>
        (int)pilotCondition >= (int)PilotCondition.Timing1_Countdown3s &&
        (int)pilotCondition <= (int)PilotCondition.Timing6_OperatorInitiated
            ? (int)pilotCondition - (int)PilotCondition.Timing1_Countdown3s + 1
            : 0;
    private int MainStudyConditionIndex => (int)pilotCondition - (int)PilotCondition.MainImmediate_Unsupported;
    public bool IsMainStudy => pilotExperiment && MainStudyConditionIndex >= 0 && MainStudyConditionIndex < 8;
    public bool MainStudySupportEnabled => IsMainStudy && MainStudyConditionIndex % 2 == 1;
    public bool UsesUnguidedPilotFeedback => pilotExperiment &&
        (PilotTimingConditionNumber != 0 || (IsMainStudy && !MainStudySupportEnabled));
    private bool UsesTimingWorkProtocol => IsMainStudy || (pilotExperiment && PilotTimingConditionNumber != 0);
    private int TimingSourceCycleLimit => IsMainStudy
        ? PilotRequiredSourceCycles + (UsesMainStudyOperatorQueue ? 1 : 0)
        : PilotTimingSourceCycleLimit;

    [Header("本検証の要請タイミング")]
    [SerializeField, Min(0f)] private float mainStudyMinimumRequestDelaySeconds = 1f;
    [SerializeField, Min(0f)] private float mainStudyMaximumRequestDelaySeconds = 5f;

    private void ApplyMainStudyCondition()
    {
        switch (MainStudyConditionIndex / 2)
        {
            case 0: switchMethod = TaskSwitchMethod.Immediate; break;
            case 1: switchMethod = TaskSwitchMethod.OperatorInitiated; break;
            case 2: switchMethod = TaskSwitchMethod.CountdownOperatorInitiated; break;
            case 3: switchMethod = TaskSwitchMethod.SingleAxisBoundary; break;
        }
        pilotSwitchDeadlineSeconds = MainStudyConditionIndex >= 4 ? 3f : 0f;
        pilotDirectionDisplay = MainStudySupportEnabled ? PilotDirectionDisplay.InputTriggeredFade : PilotDirectionDisplay.None;
        ApplyShortPilotDefaults();
    }

    private void ApplyPilotCondition()
    {
        if (!HasNamedPilotCondition || IsPracticeConditionSelected) return;
        pilotExperiment = true;
        if (IsMainStudy)
        {
            ApplyMainStudyCondition();
            return;
        }
        if (UsesTimingWorkProtocol)
        {
            switchMethod = pilotTimingMethods[PilotTimingConditionNumber - 1];
            switch (pilotCondition)
            {
                case PilotCondition.Timing1_Countdown3s:
                case PilotCondition.Timing4_SingleAxis:
                    pilotSwitchDeadlineSeconds = 3f;
                    break;
                case PilotCondition.Timing2_Countdown10s:
                    pilotSwitchDeadlineSeconds = 10f;
                    break;
                default:
                    pilotSwitchDeadlineSeconds = 0f;
                    break;
            }
            pilotDirectionDisplay = PilotDirectionDisplay.None;
            ApplyShortPilotDefaults();
            return;
        }
        switch (pilotCondition)
        {
            case PilotCondition.Condition1_Countdown3s_Temporary:
            case PilotCondition.Condition2_Countdown7s_Temporary:
            case PilotCondition.Condition3_Countdown10s_Temporary:
                switchMethod = TaskSwitchMethod.CountdownOperatorInitiated;
                pilotSwitchDeadlineSeconds = pilotCondition == PilotCondition.Condition1_Countdown3s_Temporary
                    ? 3f : pilotCondition == PilotCondition.Condition3_Countdown10s_Temporary ? 10f : 7f;
                pilotDirectionDisplay = PilotDirectionDisplay.Temporary;
                break;
            case PilotCondition.Condition4_AnnouncedBoundary_Temporary:
                switchMethod = TaskSwitchMethod.AnnouncedPhaseBoundaryOperatorInitiated;
                pilotSwitchDeadlineSeconds = 0f; // This policy has no time deadline.
                pilotDirectionDisplay = PilotDirectionDisplay.Temporary;
                break;
            case PilotCondition.Condition7_Countdown7s_InputTriggeredFade:
                switchMethod = TaskSwitchMethod.CountdownOperatorInitiated;
                pilotSwitchDeadlineSeconds = 7f;
                pilotDirectionDisplay = PilotDirectionDisplay.InputTriggeredFade;
                break;
            case PilotCondition.Condition5_Countdown7s_None:
            case PilotCondition.Condition6_Countdown7s_Continuous:
                switchMethod = TaskSwitchMethod.CountdownOperatorInitiated;
                pilotSwitchDeadlineSeconds = 7f;
                pilotDirectionDisplay = pilotCondition == PilotCondition.Condition5_Countdown7s_None
                    ? PilotDirectionDisplay.None : PilotDirectionDisplay.Continuous;
                break;
            default:
                return;
        }
        ApplyShortPilotDefaults();
    }

    private void ApplyShortPilotDefaults()
    {
        pilotShortRun = true;
        pilotWorkOrder = PilotWorkOrder.Alternate;
        // Apply the corrected range to existing serialized preset selections too.
        pilotMinimumWindowRequestDelaySeconds = 0f;
        pilotMaximumWindowRequestDelaySeconds = 15f;
    }

    private void OnValidate()
    {
        if (currentState == TaskSwitchExperimentState.Idle || currentState == TaskSwitchExperimentState.Completed)
            ApplyPilotCondition();
    }

    [Tooltip("旧6サイクル12切替モードの要請間隔。3サイクル6切替では2フェーズごとの枠を使います。")]
    [SerializeField, Min(0.1f)] private float pilotMinimumRequestIntervalSeconds = 10f;
    [SerializeField, Min(0.1f)] private float pilotMaximumRequestIntervalSeconds = 20f;
    [Tooltip("3サイクル6切替: 各2フェーズ区間の開始から要請までの最小秒数。切替先・確認待ち・Pauseは除外。")]
    [SerializeField, Min(0f)] private float pilotMinimumWindowRequestDelaySeconds = 0f;
    [SerializeField, Min(0f)] private float pilotMaximumWindowRequestDelaySeconds = 15f;

    [Tooltip("ON: Source 3サイクル・切替6回。切替が残る場合は4サイクル目の吊上げ完了まで延長。OFF: Source 6サイクル・切替12回。")]
    [SerializeField] private bool pilotShortRun;

    private const int PilotTimingSourceCycleLimit = 5;
    private int PilotRequiredSourceCycles => pilotShortRun ? 3 : 6;
    private int PilotRequiredSwitches => PilotRequiredSourceCycles * 2;
    [SerializeField] private int pilotRequestTimingSeed;

    private double pilotRequestDue = -1;
    private int mainStudyHeldSlot = -1;
    [Tooltip("Timing1〜6と本検証で使う要請6回の基準ステップID。各サイクルの前半・後半の順に指定します。")]
    [SerializeField] private string[] pilotTimingRequestSteps =
    {
        "Move1.PickupCoarseMove", "Place.PostPlacementRaising",
        "LiftUp.PickupLowering", "Move2.DestinationCoarseMove",
        "Move1.PickupCoarseMove", "Place.PlacementLowering"
    };

    // Each planned axis group draws once from each third of the 1–5 second range.
    private static readonly int[] pilotTimingDelayBands = { 0, 2, 0, 1, 2, 1 };

    private const double PilotTimingFirstRequestMinimumSourceSeconds = 5.0;
    private float PilotWindowDelayMin => IsMainStudy ? mainStudyMinimumRequestDelaySeconds :
        UsesTimingWorkProtocol ? 1f : pilotMinimumWindowRequestDelaySeconds;
    private float PilotWindowDelayMax => IsMainStudy ? mainStudyMaximumRequestDelaySeconds :
        UsesTimingWorkProtocol ? 5f : pilotMaximumWindowRequestDelaySeconds;

    private readonly double[] pilotRequestWindowStarts = new double[6];
    private readonly float[] pilotRequestWindowDelays = new float[6];
    private double pilotRequestClock;
    private double pilotRequestClockLastRealtime;
    private bool pilotRequestClockActive;
    private bool pilotSourceExtensionStarted;
    private bool pilotSourceExtensionCompleted;
    private bool pilotFullCycle;
    private bool PilotLiftOnly => pilotExperiment && !pilotFullCycle && !UsesTimingWorkProtocol;
    private string PilotWorkLabel => UsesTimingWorkProtocol ? "移動・吊上" : pilotFullCycle ? "1サイクル" : "吊上";
    private CraneStatusManager.WorkPhase TargetEndPhase => !pilotExperiment
        ? TaskSwitchConditionCsv.EndPhase(ActiveTargetTaskPattern)
        : pilotFullCycle && targetCycleController != null
            ? targetCycleController.PlacementPhase
            : CraneStatusManager.WorkPhase.LiftUp;

    private bool PilotFullCycleFor(int switchIndex)
    {
        if (UsesTimingWorkProtocol) return false;
        int index = switchIndex - 1;
        bool longFirst = pilotWorkOrder == PilotWorkOrder.Alternate
            ? pilotLongFirst
            : new System.Random(unchecked(pilotOrderSeed + index / 2 * 397)).Next(2) == 1;
        return longFirst == (index % 2 == 0);
    }

    [Header("Source終了条件")]
    [Tooltip(
        "Sourceがこのサイクル数を累積完了したら実験を終了します。" +
        "Targetへの切替を挟んでも完了数はリセットしません。"
    )]
    [SerializeField]
    [Min(1)]
    private int sourceTotalCycleCount = 5;

    [Header("CSV切替スケジュール")]
    [SerializeField]
    private bool useSwitchScheduleCsv = true;

    [Tooltip(
        "列: switchIndex,sourceCycle,sourcePhase," +
        "minimumDelaySeconds,maximumDelaySeconds,targetTaskPattern（Move1ToLiftUp / Move2ToPlace）"
    )]
    [SerializeField]
    private TextAsset switchScheduleCsv;

    [Header("フェーズ境界通知")]
    [SerializeField] private TaskSwitchPhaseTracker sourcePhaseTracker;
    [SerializeField] private TaskSwitchPhaseTracker targetPhaseTracker;

    [Header("実作業フェーズ境界")]
    [Tooltip(
        "Sourceクレーンの実位置・吸着状態から大フェーズ完了を判定するTrackerです。" +
        "未設定時はSource Crane Indexに対応するクレーンから自動取得します。"
    )]
    [SerializeField]
    private CraneWorkPhaseTracker sourceWorkPhaseTracker;

    [Tooltip(
        "Targetクレーンの実作業完了を判定するTrackerです。" +
        "未設定時はTarget Crane Indexに対応するクレーンから自動取得します。"
    )]
    [SerializeField]
    private CraneWorkPhaseTracker targetWorkPhaseTracker;

    [Header("作業サイクル連携")]
    [Tooltip(
        "Sourceのサイクル進行を管理するControllerです。" +
        "未設定時はSource Crane Indexから自動取得します。"
    )]
    [SerializeField]
    private CraneWorkCycleController sourceCycleController;

    [Tooltip(
        "TargetのMove1→LiftUp / Move2→Placeの進行を管理するControllerです。" +
        "未設定時はTarget Crane Indexから自動取得します。"
    )]
    [SerializeField]
    private CraneWorkCycleController targetCycleController;

    [Tooltip(
        "ONの場合、Task Switch開始時にSourceの実作業監視を自動開始し、" +
        "MajorPhaseCompletedをPhase Boundary切替へ使用します。"
    )]
    [SerializeField]
    private bool useRealWorkPhaseBoundary = true;

    [Tooltip(
        "ONの場合、従来のTaskSwitchPhaseTrackerと" +
        "NotifySourcePhaseBoundary()も確認用フォールバックとして残します。"
    )]
    [SerializeField]
    private bool allowLegacyPhaseBoundaryFallback = true;

    [Header("切替UI")]
    [SerializeField] private GameObject confirmationPanel;
    [SerializeField] private Button confirmationButton;
    [SerializeField] private Text confirmationButtonText;
    [SerializeField] private GameObject countdownPanel;
    [SerializeField] private Text countdownText;
    [SerializeField] private Text experimentStateText;

    [Header("フェーズ境界の予告表示")]
    [SerializeField, Min(1)] private int phaseBoundaryNoticeFontSize = 80;
    [SerializeField] private Vector2 phaseBoundaryNoticeSize = new Vector2(350f, 300f);
    [Tooltip("切替UIの親を基準にした予告位置です。既存の数字表示付近に表示します。")]
    [SerializeField] private Vector2 phaseBoundaryNoticePosition = new Vector2(425f, 0f);

    [Header("確認コントローラ入力")]
    [SerializeField]
    private string confirmationInputButton = "JoyStick2RedButton";

    [SerializeField]
    private string targetConfirmationReadyText =
        "赤ボタンで作業開始";

    [SerializeField]
    private string sourceConfirmationReadyText =
        "赤ボタンで作業再開";

    [SerializeField]
    private string confirmationStandbyText =
        "確認待機中";

    [SerializeField]
    private string confirmationAcceptedText =
        "確認入力を受け付けました";

    [SerializeField]
    private Color confirmationReadyColor =
        new Color(0.65f, 1f, 0.10f, 1f);

    [SerializeField]
    private Color confirmationStandbyColor =
        new Color(0.35f, 0.35f, 0.35f, 1f);

    [SerializeField]
    private Color confirmationAcceptedColor =
        new Color(0.20f, 0.85f, 1f, 1f);

    [SerializeField]
    [Min(0f)]
    private float confirmationAcceptedDisplaySeconds = 0.5f;

    [Header("このモード中に非表示にする自動操業UI")]
    [SerializeField]
    private GameObject[] objectsHiddenDuringExperiment =
        new GameObject[0];

    [Header("開始・終了設定")]
    [SerializeField]
    private bool initializeScenariosOnStartExperiment = true;

    [SerializeField]
    private bool clearScenariosOnExit = true;

    private readonly Dictionary<GameObject, bool> previousActiveStates =
        new Dictionary<GameObject, bool>();

    private TaskSwitchExperimentState currentState =
        TaskSwitchExperimentState.Idle;
    private float countdownRemaining;
    private float experimentStartRealtime;
    private bool realSourceBoundarySubscribed;
    private bool legacySourceBoundarySubscribed;
    private bool targetWorkPhaseSubscribed;
    private bool sourceSchedulePhaseSubscribed;
    private bool targetCycleSubscribed;
    private bool sourceCycleSubscribed;
    private bool sourceMajorPhaseCompleted;
    private string pendingTargetConfirmationDetail = "Confirmation";
    private bool pendingScheduledSwitch;
    private string pendingScheduledSwitchDetail = string.Empty;
    private bool scheduledSwitchCountdownActive;
    private bool scheduledSwitchAwaitingCarryoverPhase;
    private float scheduledSwitchDueRealtime;
    private float scheduledSwitchDelaySeconds;
    private int scheduledSwitchOriginCycle;
    private CraneStatusManager.WorkPhase scheduledSwitchOriginPhase;
    private readonly List<ScheduledSwitchEntry> scheduledSwitches =
        new List<ScheduledSwitchEntry>();
    private int activeCraneCountBeforeExperiment = -1;
    private bool pendingOperationInputUnlock;
    private float confirmationAcceptedUntilRealtime;
    private bool operatorDeadlinePending;
    private double operatorDeadlineActiveRealtime;
    private bool advanceNoticeActive;
    private bool advanceNoticeAllowsEarlySwitch;
    private bool noticeTextStyleCaptured;
    private bool originalNoticeBestFit;
    private int originalNoticeMinSize, originalNoticeMaxSize;
    private int originalNoticeFontSize;
    private RectTransform noticePanelRect;
    private Vector2 originalNoticePanelSize, originalNoticePanelPosition, originalNoticeTextSize;

    [Header("複数回切替（実行時確認用）")]
    [SerializeField]
    [Min(0)]
    private int currentSwitchIndex;

    [SerializeField]
    [Min(0)]
    private int completedSwitchCount;

    public string SwitchScheduleCsvText => EffectiveSwitchScheduleCsv != null ? EffectiveSwitchScheduleCsv.text : "";
    public int SourceTotalCycleCount => pilotExperiment ? PilotRequiredSourceCycles : sourceTotalCycleCount;
    public float CountdownSeconds => pilotExperiment ? pilotSwitchDeadlineSeconds : switchMethod == TaskSwitchMethod.CountdownOperatorInitiated
        ? operatorSwitchDeadlineSeconds : countdownSeconds;
    public float OperatorSwitchDeadlineSeconds => operatorSwitchDeadlineSeconds;
    public TaskSwitchMethod SwitchMethod => switchMethod;
    public TaskSwitchExperimentState CurrentState => currentState;
    public float CountdownRemaining => countdownRemaining;
    public TaskSwitchCraneCondition SourceCondition => sourceCondition;
    public TaskSwitchCraneCondition TargetCondition => targetCondition;
    public int CurrentSwitchIndex => currentSwitchIndex;
    public int CompletedSwitchCount => completedSwitchCount;
    public bool TargetRunsFullCycle => pilotExperiment && pilotFullCycle;
    public bool CanRequestSwitch =>
        !ExperimentPauseManager.IsPaused &&
        (!pilotExperiment || (completedSwitchCount < PilotRequiredSwitches && !pendingOperationInputUnlock)) &&
        (currentState == TaskSwitchExperimentState.OperatingSource ||
         currentState == TaskSwitchExperimentState.OperatingReturnedSource);

    public event Action<TaskSwitchEventData> ExperimentEventOccurred;

    /// <summary>Store support presentation changes in the existing events.csv stream.</summary>
    public void RecordCognitiveSupportEvent(string action, string detail)
    {
        EmitEvent("CognitiveSupport" + action, detail);
    }

    private void Awake()
    {
        ApplyPilotCondition();
        InitializeSecondaryTaskUi();
        FindReferences();
        ResolveConfirmationButtonReferences();
        HideTransitionPanels();
        UpdateStateText();
        UpdateConfirmationButtonVisual();
    }

    private void OnEnable()
    {
        SubscribeSecondaryPauseEvents();
        ResolveWorkPhaseTrackers();
        ResolveCycleControllers();
        SubscribeToWorkPhaseEvents();
        SubscribeToCycleEvents();
        SubscribeMainStudyMovementInput();
    }

    private void OnDisable()
    {
        UnsubscribeMainStudyMovementInput();
        StopSecondarySubtask("ManagerDisabled");
        UnsubscribeSecondaryPauseEvents();
        UnsubscribeFromWorkPhaseEvents();
        UnsubscribeFromCycleEvents();
    }

    private void OnDestroy()
    {
        DisposeSecondarySubtask();
        UnsubscribeFromCycleEvents();

        if (craneOperationManager != null &&
            craneOperationManager.IsTaskSwitchExperimentMode)
        {
            craneOperationManager.EndTaskSwitchExperimentMode();
        }

        RestoreActiveCraneCount();
        RestoreAutomaticOperationObjects();
        ReleasePreparedTargets();
        StopSourceWorkPhaseMonitoring();
        StopTargetWorkPhaseMonitoring();
    }

    private void Update()
    {
        UpdateSecondarySubtask();
        if (ExperimentPauseManager.IsPaused) return;

        if (SimulatorStartManager.IsPracticeActive && Input.GetButtonDown(confirmationInputButton))
        {
            var startManager = FindObjectOfType<SimulatorStartManager>();
            if (startManager != null && startManager.IsPracticeWaitingForStart)
                startManager.StartPracticeTrial(this);
            return;
        }

        if (UpdateMainStudyDeferredSwitch()) return;
        UpdatePilotRequestClock();
        UpdatePendingOperationInputUnlock();
        UpdatePilotRequestClock();
        if (UsesMainStudyOperatorQueue)
        {
            if (UpdateMainStudyOperatorRequests()) return;
        }
        else
        {
            if (IsMainStudy && UpdateMainStudyWindowEnd()) return;
            if (pilotExperiment && UpdatePilotRequestTimer()) return;
        }
        if (TryCompleteHorizontalAxisBoundary()) return;
        // Resolve the deadline before a simultaneous confirmation press. Public UI
        // callbacks perform the same check, so expiration never counts as early choice.
        if (TryCompleteOperatorDeadline()) return;
        if (operatorDeadlinePending)
        {
            countdownRemaining = Mathf.Max(0f,
                (float)(operatorDeadlineActiveRealtime - ExperimentPauseManager.ActiveRealtime));
            UpdateCountdownText();
        }
        UpdateConfirmationButtonVisual();

        if (CanAcceptConfirmationInput() &&
            Input.GetButtonDown(confirmationInputButton))
        {
            EmitEvent(
                "ConfirmationControllerButtonPressed",
                confirmationInputButton
            );
            ConfirmTargetTask();
            return;
        }

        if (scheduledSwitchCountdownActive &&
            !scheduledSwitchAwaitingCarryoverPhase &&
            CanRequestSwitch &&
            (float)ExperimentPauseManager.ActiveRealtime >= scheduledSwitchDueRealtime)
        {
            scheduledSwitchCountdownActive = false;
            pendingScheduledSwitch = true;

            int actualCycle =
                sourceCycleController != null &&
                sourceCycleController.IsRunning
                    ? sourceCycleController.CurrentCycleNumber
                    : scheduledSwitchOriginCycle;

            CraneStatusManager.WorkPhase actualPhase =
                sourceCycleController != null &&
                sourceCycleController.IsRunning
                    ? sourceCycleController.CurrentPhase
                    : sourceWorkPhaseTracker != null
                        ? sourceWorkPhaseTracker.CurrentMajorPhase
                        : scheduledSwitchOriginPhase;

            pendingScheduledSwitchDetail +=
                $";ActualCycle={actualCycle}" +
                $";ActualPhase={actualPhase}" +
                $";CarriedOver=" +
                $"{(actualCycle != scheduledSwitchOriginCycle || actualPhase != scheduledSwitchOriginPhase)}";

            EmitEvent(
                "SwitchRandomDelayCompleted",
                pendingScheduledSwitchDetail
            );
        }

        if (pendingScheduledSwitch && CanRequestSwitch)
        {
            pendingScheduledSwitch = false;
            EmitEvent(
                "ScheduledSwitchRequested",
                pendingScheduledSwitchDetail
            );
            RequestSwitch();
            return;
        }

        if (currentState == TaskSwitchExperimentState.OperatingTarget && targetCycleController != null &&
            !targetCycleController.IsRunning && targetCycleController.CompletedCycleCount >= targetCycleController.TotalCycleCount)
        {
            EmitEvent("TargetWorkCycleCompletionFallback", $"Pattern={ActiveTargetTaskPattern};CompletedSegments={targetCycleController.CompletedCycleCount}");
            ReturnControlToSource(targetCycleController.CurrentPhase);
            return;
        }

        if (currentState != TaskSwitchExperimentState.CountingDown || operatorDeadlinePending)
        {
            return;
        }

        countdownRemaining = Mathf.Max(
            0f,
            countdownRemaining - Time.deltaTime
        );
        UpdateCountdownText();

        if (countdownRemaining <= 0f)
        {
            EmitEvent("CountdownCompleted");
            if (pilotExperiment) EmitEvent("SwitchTriggerSelected", "Trigger=Deadline;Policy=Countdown");
            SwitchControlToTarget("Countdown");
        }
    }

    /// <summary>
    /// 既存の介入開始状態を2基分生成し、切替元の操作を開始します。
    /// </summary>
    public void StartExperiment()
    {
        if (ExperimentPauseManager.IsPaused) return;
        if (IsPracticeConditionSelected)
        {
            var startManager = FindObjectOfType<SimulatorStartManager>();
            if (startManager != null) startManager.StartPracticeTrial(this);
            else Debug.LogError("練習の開始に必要なSimulatorStartManagerが見つかりません。", this);
            return;
        }
        if (SimulatorStartManager.IsPracticeActive) return;

        ApplyPilotCondition();
        FindReferences();
        SubscribeMainStudyMovementInput();
        ResolveWorkPhaseTrackers();
        ResolveCycleControllers();
        SubscribeToWorkPhaseEvents();
        SubscribeToCycleEvents();

        if (pilotExperiment && !UsesTimingWorkProtocol && switchMethod != TaskSwitchMethod.Countdown &&
            switchMethod != TaskSwitchMethod.CountdownOperatorInitiated &&
            switchMethod != TaskSwitchMethod.AnnouncedPhaseBoundaryOperatorInitiated)
        {
            Debug.LogError("予備実験では Countdown / CountdownOperatorInitiated / AnnouncedPhaseBoundaryOperatorInitiated を選択してください。", this);
            return;
        }
        float requestMinimum = pilotShortRun ? PilotWindowDelayMin : pilotMinimumRequestIntervalSeconds;
        float requestMaximum = pilotShortRun ? PilotWindowDelayMax : pilotMaximumRequestIntervalSeconds;
        if (pilotExperiment && (sourceCycleController == null || !useRealWorkPhaseBoundary ||
            !(pilotShortRun ? requestMinimum >= 0f : requestMinimum > 0f) ||
            !(requestMaximum >= requestMinimum) || float.IsInfinity(requestMaximum)))
        {
            Debug.LogError("予備実験にはSourceサイクル監視と正しい要請間隔の範囲が必要です。", this);
            return;
        }
        if (!LoadExperimentConditions()) return;
        ApplyTargetCycleStartCondition();

        if (sourceCycleController != null)
        {
            sourceCycleController.SetTotalCycleCount(
                UsesTimingWorkProtocol ? TimingSourceCycleLimit :
                pilotExperiment ? (pilotShortRun ? PilotRequiredSourceCycles + 1 : int.MaxValue) : sourceTotalCycleCount
            );
        }

        if (!ValidateConfiguration() || !ValidatePilotTimingRequestSteps())
        {
            return;
        }

        if (sourceCycleController != null && sourceCycleController.IsRunning) sourceCycleController.StopCycleAndTracker();
        StopTargetWorkPhaseMonitoring();
        StopSecondarySubtask("ExperimentRestarted");
        ResetSecondaryExperiment();
        EmitEvent("ExperimentPreparing");
        experimentStartRealtime = Time.realtimeSinceStartup;

        sourceMajorPhaseCompleted = false;
        ResetAdvanceNotice();
        pendingScheduledSwitch = false;
        pendingScheduledSwitchDetail = string.Empty;
        scheduledSwitchCountdownActive = false;
        scheduledSwitchAwaitingCarryoverPhase = false;
        scheduledSwitchDueRealtime = 0f;
        scheduledSwitchDelaySeconds = 0f;
        currentSwitchIndex = 0;
        pilotRequestDue = -1;
        pilotRequestClock = 0;
        pilotRequestClockLastRealtime = ExperimentPauseManager.ActiveRealtime;
        pilotRequestClockActive = false;
        mainStudyHeldSlot = -1;
        mainStudyOperatorRequests.Clear();
        mainStudyOperatorBacklogAtCycleLimit = false;
        mainStudyOperatorPostReturnPhases = 0;
        for (int window = 0; window < pilotRequestWindowStarts.Length; window++)
        {
            pilotRequestWindowStarts[window] = -1;
            var random = new System.Random(unchecked(pilotRequestTimingSeed + window * 397));
            float fraction = (float)random.NextDouble();
            if (UsesTimingWorkProtocol)
                fraction = (pilotTimingDelayBands[window] + fraction) / 3f;
            pilotRequestWindowDelays[window] = MainStudyUsesMovementAnchor
                ? GetMainStudyMovementDelay(window, fraction)
                : Mathf.Lerp(PilotWindowDelayMin, PilotWindowDelayMax, fraction);
        }
        pilotSourceExtensionStarted = false;
        pilotSourceExtensionCompleted = false;
        completedSwitchCount = 0;
        EmitEvent("SwitchScheduleLoaded", $"Count={scheduledSwitches.Count};File={(runSwitchScheduleCsv!=null?runSwitchScheduleCsv.name:"")};BySwitchMethod={useSwitchMethodCsvPairs}");
        EmitEvent("WorkConditionsLoaded", $"Count={experimentWorkConditions.Count};SourceCycles={SourceTotalCycleCount};File={(runWorkConditionsCsv!=null?runWorkConditionsCsv.name:"")};BySwitchMethod={useSwitchMethodCsvPairs}");
        pendingOperationInputUnlock = false;
        confirmationAcceptedUntilRealtime = 0f;
        HideAutomaticOperationObjects();
        HideTransitionPanels();

        activeCraneCountBeforeExperiment = craneRegistry.ActiveCraneCount;

        int requiredCraneCount = Mathf.Max(
            sourceCondition.craneIndex,
            targetCondition.craneIndex
        ) + 1;

        // 通常管理モードで設定済みの基数は減らしません。
        // 指定クレーンが現在の有効範囲外の場合だけ一時的に増やします。
        if (activeCraneCountBeforeExperiment < requiredCraneCount)
        {
            craneRegistry.SetActiveCraneCount(requiredCraneCount);
        }

        craneOperationManager.BeginTaskSwitchExperimentMode(UsesUnguidedPilotFeedback);

        if (initializeScenariosOnStartExperiment)
        {
            if (!PrepareCondition(sourceCondition, sourcePhaseTracker) ||
                !PrepareCondition(targetCondition, targetPhaseTracker) ||
                !ValidatePilotWorkAvailability())
            {
                craneOperationManager.EndTaskSwitchExperimentMode();
                ClearPreparedScenarios();
                ReleasePreparedTargets();
                RestoreActiveCraneCount();
                RestoreAutomaticOperationObjects();
                return;
            }
        }

        if (!craneOperationManager.SelectCraneForTaskSwitch(
                sourceCondition.craneIndex
            ))
        {
            craneOperationManager.EndTaskSwitchExperimentMode();
            ClearPreparedScenarios();
            ReleasePreparedTargets();
            RestoreActiveCraneCount();
            RestoreAutomaticOperationObjects();
            return;
        }

        craneOperationManager.SetTaskSwitchOperationInputLocked(false);
        SetState(TaskSwitchExperimentState.OperatingSource);
        SetPanelActive(confirmationPanel, true);

        StartSourceWorkPhaseMonitoring();

        EmitEvent("ExperimentStarted");
        if (pilotExperiment)
        {
            if (IsMainStudy)
                EmitEvent("MainStudyConfigured",
                    $"Condition={pilotCondition};Method={switchMethod};Support={MainStudySupportEnabled};SourceCycles={PilotRequiredSourceCycles};Switches={PilotRequiredSwitches};Target=Move1ToLiftUp;WindowEndFallback=True");
            string targetRows = shortPilotTargetOrder == null ? "Sequential" : string.Join(",", shortPilotTargetOrder);
            EmitEvent("PilotRunConfigured", FormattableString.Invariant(
                $"PilotCondition={pilotCondition};TimingCondition={PilotTimingConditionNumber};NeutralCoordinateWeightAndCurrentText={UsesUnguidedPilotFeedback};SwitchMethod={switchMethod};ShortRun={pilotShortRun};SourceCycles={PilotRequiredSourceCycles};Switches={PilotRequiredSwitches};DeadlineApplies={switchMethod == TaskSwitchMethod.Countdown || switchMethod == TaskSwitchMethod.CountdownOperatorInitiated};DeadlineSeconds={CountdownSeconds};DeadlineIfAlreadySingleAxis={switchMethod == TaskSwitchMethod.SingleAxisBoundary};Support={pilotDirectionDisplay};DisplaySeconds={pilotDisplaySeconds};RequestIntervalMin={pilotMinimumRequestIntervalSeconds};RequestIntervalMax={pilotMaximumRequestIntervalSeconds};TimingSeed={pilotRequestTimingSeed};RequestDistribution={(pilotShortRun ? "OneRequestPerTwoPhases" : "RandomIntervalsAcrossPhases")};RequestWindowDelayMin={PilotWindowDelayMin};RequestWindowDelayMax={PilotWindowDelayMax};RequestAnchorSteps={(UsesTimingWorkProtocol ? string.Join(",", pilotTimingRequestSteps) : "")};SourceCycleLimit={(UsesTimingWorkProtocol ? TimingSourceCycleLimit.ToString() : "")};SourceExtension={(UsesMainStudyOperatorQueue ? "DrainQueueThenTwoMajorPhases" : IsMainStudy ? "None" : UsesTimingWorkProtocol ? "WaitThroughFifthCycle" : "FourthCycleThroughLiftUpIfSwitchesPending")};WorkOrder={pilotWorkOrder};WorkOrderSeed={pilotOrderSeed};LongFirst={pilotLongFirst};TargetOrderSeed={pilotTargetOrderSeed};TargetRows={targetRows};WorkCsv={runWorkConditionsCsv?.name}"));
        }
        StartSecondarySubtask();
        EmitEvent("SourceOperationStarted");
    }

    private void UpdatePilotRequestClock()
    {
        if (!pilotExperiment || !pilotShortRun) return;
        double now = ExperimentPauseManager.ActiveRealtime;
        if (pilotRequestClockActive)
            pilotRequestClock += System.Math.Max(0, now - pilotRequestClockLastRealtime);
        pilotRequestClockLastRealtime = now;
        bool sourceState = currentState == TaskSwitchExperimentState.OperatingSource ||
            currentState == TaskSwitchExperimentState.OperatingReturnedSource ||
            currentState == TaskSwitchExperimentState.CountingDown ||
            currentState == TaskSwitchExperimentState.WaitingForOperatorSwitch ||
            currentState == TaskSwitchExperimentState.WaitingForPhaseBoundary;
        pilotRequestClockActive = sourceState && craneOperationManager != null &&
            !craneOperationManager.IsOperationInputLocked && sourceCycleController != null &&
            !sourceCycleController.IsPaused && (sourceCycleController.IsRunning || pilotSourceExtensionCompleted);
    }

    private void RecordPilotRequestWindowStart(CraneStatusManager.WorkPhase phase, int cycle)
    {
        if (!pilotExperiment || !pilotShortRun || cycle < 1 || cycle > PilotRequiredSourceCycles ||
            (phase != CraneStatusManager.WorkPhase.Move1 && phase != CraneStatusManager.WorkPhase.Move2)) return;
        int window = (cycle - 1) * 2 + (phase == CraneStatusManager.WorkPhase.Move1 ? 0 : 1);
        RecordPilotRequestAnchor(window, cycle, phase.ToString());
    }

    private bool ValidatePilotTimingRequestSteps()
    {
        if (!UsesTimingWorkProtocol || MainStudyUsesMovementAnchor) return true;
        if (pilotTimingRequestSteps != null && pilotTimingRequestSteps.Length == PilotRequiredSwitches)
        {
            for (int window = 0; window < pilotTimingRequestSteps.Length; window++)
            {
                string step = pilotTimingRequestSteps[window];
                bool valid = window % 2 == 0
                    ? step == "Move1.PickupCoarseMove" || step == "Move1.PickupFineAlign" ||
                      step == "LiftUp.PickupLowering" || step == "LiftUp.LoadAcquisition" || step == "LiftUp.LoadedRaising"
                    : step == "Move2.DestinationCoarseMove" || step == "Move2.DestinationFineAlign" ||
                      step == "Place.PlacementLowering" || step == "Place.LoadRelease" || step == "Place.PostPlacementRaising";
                if (valid) continue;
                Debug.LogError($"切替要請{window + 1}の詳細フェーズ指定が不正です。Step={step}", this);
                return false;
            }
            return true;
        }
        Debug.LogError("Pilot Timing Request Stepsには6つの詳細フェーズを指定してください。", this);
        return false;
    }

    private void HandlePilotRequestStepStarted(CraneWorkPhaseTracker tracker, CraneStatusManager.WorkPhase phase, string step)
    {
        if (MainStudyUsesMovementAnchor || !UsesTimingWorkProtocol || tracker != sourceWorkPhaseTracker ||
            sourceCycleController == null || !sourceCycleController.IsRunning) return;
        int cycle = sourceCycleController.CurrentCycleNumber;
        if (cycle < 1 || cycle > PilotRequiredSourceCycles) return;
        int window = (cycle - 1) * 2 + (phase == CraneStatusManager.WorkPhase.Move1 ||
            phase == CraneStatusManager.WorkPhase.LiftUp ? 0 : 1);
        if (step == pilotTimingRequestSteps[window])
            RecordPilotRequestAnchor(window, cycle, step);
    }

    private void RecordPilotRequestAnchor(int window, int cycle, string step)
    {
        if (pilotRequestWindowStarts[window] >= 0) return; // A rollback must not restart the clock.
        UpdatePilotRequestClock();
        pilotRequestWindowStarts[window] = pilotRequestClock;
        EmitEvent("PilotRequestWindowStarted", FormattableString.Invariant(
            $"SwitchIndex={window + 1};WindowCycle={cycle};AnchorStep={step};Window={(window % 2 == 0 ? "Move1LiftUp" : "Move2Place")};StartSourceClockSeconds={pilotRequestClock:F3};DelaySeconds={pilotRequestWindowDelays[window]:F3};Seed={pilotRequestTimingSeed}"));
    }

    // If a phase ends before its timer is due, reserve the outstanding request
    // at that boundary so that the next window cannot consume its place.
    private void HoldMainStudyWindowEnd(CraneWorkCycleController controller,
        CraneStatusManager.WorkPhase phase, int cycleNumber)
    {
        if (!IsMainStudy || controller != sourceCycleController ||
            cycleNumber < 1 || cycleNumber > PilotRequiredSourceCycles) return;
        int slot = (cycleNumber - 1) * 2;
        if (IsPlacementPhase(phase))
            slot++;
        else if (phase != CraneStatusManager.WorkPhase.LiftUp)
            return;

        if (UsesMainStudyOperatorQueue)
        {
            QueueMainStudyOperatorRequest(slot, "MainStudyWindowEnd");
            return;
        }

        if (completedSwitchCount != slot) return;
        mainStudyHeldSlot = slot;
        string detail = $"SwitchIndex={slot + 1};Cycle={cycleNumber};Phase={phase}";
        controller.RequestHoldAfterCurrentPhase();
        EmitEvent("MainStudyWindowHeld", detail);
    }

    private bool UpdateMainStudyWindowEnd()
    {
        if (mainStudyHeldSlot != completedSwitchCount) return false;
        if (IsWaitingForPilotTimingBoundary)
        {
            CompletePhaseBoundarySwitch("MainStudyWindowEnd");
            return true;
        }
        if (!CanRequestSwitch) return false;

        RequestSwitchCore($"RequestTrigger=MainStudyWindowEnd;NominalSlotCycle={mainStudyHeldSlot / 2 + 1};PlannedHorizontalAxes={MainStudyPlannedAxes(mainStudyHeldSlot)};HorizontalAxesAtRequest={ReadSourceHorizontalAxes()}");
        return true;
    }

    private bool UpdatePilotRequestTimer()
    {
        if (!CanRequestSwitch || sourceCycleController == null ||
            (!sourceCycleController.IsRunning && !pilotSourceExtensionCompleted))
            return false;

        int cycle = sourceCycleController.CurrentCycleNumber;
        int nominalCycle = completedSwitchCount / 2 + 1;
        double now;
        if (pilotShortRun)
        {
            int window = completedSwitchCount;
            if (pilotRequestWindowStarts[window] < 0) return false;
            pilotRequestDue = pilotRequestWindowStarts[window] + pilotRequestWindowDelays[window];
            if (UsesTimingWorkProtocol && !MainStudyUsesMovementAnchor && window == 0)
                pilotRequestDue = System.Math.Max(pilotRequestDue, PilotTimingFirstRequestMinimumSourceSeconds);
            now = pilotRequestClock;
        }
        else
        {
            // Preserve the interval schedule for the existing 6-cycle mode.
            if (cycle < nominalCycle) return false;
            now = ExperimentPauseManager.ActiveRealtime;
            if (pilotRequestDue < 0)
            {
                int seed = unchecked(pilotRequestTimingSeed + completedSwitchCount * 397);
                float interval = Mathf.Lerp(pilotMinimumRequestIntervalSeconds,
                    pilotMaximumRequestIntervalSeconds, (float)new System.Random(seed).NextDouble());
                pilotRequestDue = now + interval;
                EmitEvent("PilotRequestTimerStarted",
                    $"Cycle={cycle};Slot={completedSwitchCount + 1};IntervalSeconds={interval:F3};Seed={pilotRequestTimingSeed}");
            }
        }
        if (now < pilotRequestDue) return false;
        if (!pilotSourceExtensionCompleted && (sourceCycleController.HasPendingNextPhase ||
            sourceCycleController.IsWaitingAtBoundary || sourceWorkPhaseTracker == null ||
            sourceWorkPhaseTracker.IsMajorPhaseCompleted || !sourceWorkPhaseTracker.IsMonitoring))
            return false;

        if (IsMainStudy && switchMethod != TaskSwitchMethod.OperatorInitiated &&
            IsCurrentControlStep(sourceWorkPhaseTracker?.CurrentStepId)) return false;

        string axisDetail = string.Empty;
        if (UsesTimingWorkProtocol)
        {
            int horizontalAxes = ReadSourceHorizontalAxes();
            int requiredAxes = SourceNeedsSingleAxis(horizontalAxes) ? 1 : horizontalAxes;
            if (MainStudyUsesMovementAnchor)
                axisDetail = $";RequiredMovementAxes={requiredAxes};HorizontalAxesAtRequest={horizontalAxes};PlannedHorizontalAxes={MainStudyPlannedAxes(completedSwitchCount)};Anchor=AcceptedHorizontalMovement;PlannedDelaySeconds={pilotRequestWindowDelays[completedSwitchCount]:F3}";
            else
                axisDetail = $";RequiredMovementAxes={requiredAxes};AnchorStep={pilotTimingRequestSteps[completedSwitchCount]}";
        }
        double timerOffset = now - pilotRequestDue;
        pilotRequestDue = -1;
        RequestSwitchCore(FormattableString.Invariant(
            $"RequestTrigger={(pilotShortRun ? "TwoPhaseWindow" : "RandomTimer")};RequestTimerOffsetSeconds={timerOffset:F3};SourceSlotCycle={cycle};NominalSlotCycle={nominalCycle};SourcePhase={sourceCycleController.CurrentPhase};SourceStep={sourceWorkPhaseTracker?.CurrentStepId}{axisDetail}"));
        return true;
    }

    private static bool IsPlacementPhase(CraneStatusManager.WorkPhase phase)
    {
        return phase == CraneStatusManager.WorkPhase.Place ||
            phase == CraneStatusManager.WorkPhase.PlaceToTrack;
    }

    private void HandleSourcePilotExtensionPhaseCompleted(
        CraneWorkCycleController controller, CraneStatusManager.WorkPhase phase, int cycleNumber)
    {
        HoldMainStudyWindowEnd(controller, phase, cycleNumber);
        if (UsesMainStudyOperatorQueue && controller == sourceCycleController &&
            mainStudyOperatorBacklogAtCycleLimit && completedSwitchCount == PilotRequiredSwitches &&
            cycleNumber > PilotRequiredSourceCycles)
        {
            mainStudyOperatorPostReturnPhases++;
            if (mainStudyOperatorPostReturnPhases == 2) CompleteExperiment();
            return;
        }
        if (!pilotExperiment || !pilotShortRun || !pilotSourceExtensionStarted ||
            controller != sourceCycleController || cycleNumber != PilotRequiredSourceCycles + 1 ||
            phase != CraneStatusManager.WorkPhase.LiftUp)
            return;
        // The extension is one extra pickup, not a fourth complete cycle.
        // Do not shorten an outstanding countdown, even if the pickup finishes first.
        pilotSourceExtensionCompleted = true;
        controller.StopCycleAndTracker();
        EmitEvent("PilotSourceExtensionCompleted", "Cycle=4;EndPhase=LiftUp;CompletedFullCycles=3");
        if (IsWaitingForPilotTimingBoundary)
        {
            if (switchMethod == TaskSwitchMethod.DetailedBoundaryOperatorInitiated)
                CompletePhaseBoundarySwitch("RealWork:LiftUp");
            else
                SwitchAtPilotSourceEnd();
        }
        TryCompletePilotExperiment();
    }

    private void TryCompletePilotExperiment()
    {
        if (UsesMainStudyOperatorQueue && mainStudyOperatorBacklogAtCycleLimit) return;

        if (UsesTimingWorkProtocol && sourceCycleController != null)
        {
            int cycles = sourceCycleController.CompletedCycleCount;
            if ((!IsMainStudy && cycles >= TimingSourceCycleLimit) ||
                (cycles >= PilotRequiredSourceCycles && completedSwitchCount >= PilotRequiredSwitches))
                CompleteExperiment();
            return;
        }

        if (pilotExperiment && completedSwitchCount >= PilotRequiredSwitches &&
            sourceCycleController != null &&
            sourceCycleController.CompletedCycleCount >= PilotRequiredSourceCycles &&
            (!pilotShortRun || (pilotSourceExtensionStarted ? pilotSourceExtensionCompleted :
                IsPlacementPhase(sourceCycleController.CurrentPhase))))
            CompleteExperiment();
    }

    private void HandleSourceCycleCompleted(CraneWorkCycleController controller, int completedCycles)
    {
        if (controller != sourceCycleController) return;
        if (UsesMainStudyOperatorQueue && completedCycles == PilotRequiredSourceCycles &&
            completedSwitchCount < PilotRequiredSwitches)
        {
            mainStudyOperatorBacklogAtCycleLimit = true;
            controller.RequestHoldAfterCurrentPhase();
            craneOperationManager.SetTaskSwitchOperationInputLocked(true);
            EmitEvent("MainStudyOperatorBacklogAtCycleLimit",
                $"Pending={PilotRequiredSwitches - completedSwitchCount}");
        }
        if (pilotExperiment && pilotShortRun && !UsesTimingWorkProtocol &&
            completedCycles == PilotRequiredSourceCycles && completedSwitchCount < PilotRequiredSwitches)
        {
            pilotSourceExtensionStarted = true;
            EmitEvent("PilotSourceExtensionScheduled",
                $"CompletedFullCycles={completedCycles};CompletedSwitches={completedSwitchCount};ExtensionCycle=4;EndPhase=LiftUp;CsvSourceIndex={SourceWorkCondition(4)?.index}");
        }
        TryCompletePilotExperiment();
    }

    public void RequestSwitch()
    {
        if (!pilotExperiment) RequestSwitchCore();
    }

    private void RequestSwitchCore(string pilotRequestDetail = "")
    {
        if (!CanRequestSwitch)
        {
            Debug.LogWarning(
                $"現在の状態では切替要求を受け付けません: {currentState}"
            );
            return;
        }

        int nextSwitchIndex = (pilotExperiment ? completedSwitchCount : currentSwitchIndex) + 1;
        if (pilotExperiment) pilotRequestDue = -1;

        // 手動要求またはCSVタイマー発火のどちらでも、
        // 進行中の予約タイマーをここで終了します。
        scheduledSwitchCountdownActive = false;
        scheduledSwitchAwaitingCarryoverPhase = false;

        SelectTargetCondition(nextSwitchIndex);
        if (EffectiveWorkConditionsCsv != null && activeTargetWorkCondition == null)
        {
            EmitEvent("NextTargetPreparationFailed", $"Missing Target CSV row: {nextSwitchIndex}");
            return;
        }
        ApplyTargetCycleStartCondition();

        // Each request prepares its own pattern/condition before changing source control.
        if (initializeScenariosOnStartExperiment &&
            !PrepareCondition(targetCondition, targetPhaseTracker))
        {
            EmitEvent(
                "NextTargetPreparationFailed",
                $"SwitchIndex={nextSwitchIndex}"
            );
            return;
        }

        currentSwitchIndex = nextSwitchIndex;
        sourceMajorPhaseCompleted = false;
        ResetAdvanceNotice();

        // 旧版でSource復帰後に使用していた状態から要求された場合も、
        // 以降の判定を通常のSource操作状態へ統一します。
        if (currentState ==
            TaskSwitchExperimentState.OperatingReturnedSource)
        {
            SetState(TaskSwitchExperimentState.OperatingSource);
        }

        EmitEvent(
            "SwitchRequested",
            pilotExperiment
                ? $"SwitchIndex={currentSwitchIndex};PilotWork={(UsesTimingWorkProtocol ? "Move1ToLiftUp" : pilotFullCycle ? "FullCycle" : "OneMajorPhase")};PilotSupport={pilotDirectionDisplay};PilotDisplaySeconds={pilotDisplaySeconds};PilotOrder={pilotWorkOrder};PilotSeed={pilotOrderSeed};TargetCsvIndex={activeTargetWorkCondition?.index};{pilotRequestDetail}"
                : $"SwitchIndex={currentSwitchIndex}"
        );

        switch (switchMethod)
        {
            case TaskSwitchMethod.ConfirmAfterDisplaySwitch:
                StartConfirmationSwitch();
                break;
            case TaskSwitchMethod.Countdown:
                StartCountdownSwitch();
                break;
            case TaskSwitchMethod.PhaseBoundary:
                StartPhaseBoundarySwitch();
                break;
            case TaskSwitchMethod.OperatorInitiated:
                SetState(TaskSwitchExperimentState.WaitingForOperatorSwitch);
                SetPanelActive(confirmationPanel, true);
                EmitEvent("OperatorSwitchAvailable");
                break;
            case TaskSwitchMethod.CountdownOperatorInitiated:
                StartOperatorDeadlineSwitch();
                break;
            case TaskSwitchMethod.AnnouncedPhaseBoundary:
                StartAnnouncedPhaseBoundarySwitch(false);
                break;
            case TaskSwitchMethod.AnnouncedPhaseBoundaryOperatorInitiated:
                StartAnnouncedPhaseBoundarySwitch(true);
                break;
            case TaskSwitchMethod.DetailedBoundaryOperatorInitiated:
            case TaskSwitchMethod.SingleAxisBoundary:
                StartPilotTimingBoundary();
                break;
            case TaskSwitchMethod.Immediate:
                EmitEvent("SwitchTriggerSelected", "Trigger=Immediate;Policy=Immediate");
                SwitchControlToTarget("Immediate");
                break;
        }
    }

    public void ConfirmTargetTask()
    {
        if (TryCompleteOperatorDeadline()) return;
        // 既存のUI ButtonとJoyStick2RedButtonの両方から呼び出します。
        if (!CanAcceptConfirmationInput())
        {
            return;
        }

        if (CanChooseOperatorSwitch())
        {
            AcceptOperatorSwitch();
            return;
        }

        ShowConfirmationAcceptedFeedback();
        ScheduleOperationInputUnlockAfterButtonRelease();

        if (currentState ==
            TaskSwitchExperimentState.WaitingForSourceConfirmation)
        {
            EmitEvent("SourceReturnConfirmationPressed");
            CompleteSourceReturnAfterConfirmation();
            return;
        }

        string confirmationDetail =
            string.IsNullOrEmpty(pendingTargetConfirmationDetail)
                ? "Confirmation"
                : pendingTargetConfirmationDetail;

        EmitEvent("ConfirmationPressed", confirmationDetail);
        SetState(TaskSwitchExperimentState.OperatingTarget);

        if (!StartTargetOperation())
        {
            RecoverAfterFailedTargetOperationStart(
                confirmationDetail
            );
            return;
        }

        pendingTargetConfirmationDetail = string.Empty;
        EmitEvent(
            "TargetOperationStarted",
            confirmationDetail
        );
    }

    public void NotifySourcePhaseBoundary()
    {
        if (ExperimentPauseManager.IsPaused) return;
        if (IsWaitingForPilotTimingBoundary) return;
        if (!allowLegacyPhaseBoundaryFallback)
        {
            Debug.LogWarning(
                "旧フェーズ境界フォールバックが無効なため、" +
                "手動境界通知は使用できません。"
            );
            return;
        }

        CompletePhaseBoundarySwitch("ManualNotification");
    }

    public void CompleteExperiment()
    {
        if (currentState == TaskSwitchExperimentState.Idle ||
            currentState == TaskSwitchExperimentState.Completed)
        {
            return;
        }

        StopSecondarySubtask("ExperimentCompleted");
        ResetAdvanceNotice();
        pendingOperationInputUnlock = false;
        craneOperationManager.SetTaskSwitchOperationInputLocked(true);
        StopSourceWorkPhaseMonitoring();
        if (sourceCycleController != null && sourceCycleController.IsRunning) sourceCycleController.StopCycleAndTracker();
        StopTargetWorkPhaseMonitoring();
        EmitEvent(
            "ExperimentCompleted",
            $"Requested={currentSwitchIndex};" +
            $"Completed={completedSwitchCount}" +
            (UsesTimingWorkProtocol ? $";EndReason={(sourceCycleController.CompletedCycleCount >= TimingSourceCycleLimit && completedSwitchCount < PilotRequiredSwitches ? "SourceCycleLimitReached" : "Completed")}" : "") +
            (pilotExperiment ? $";SourceCycles={sourceCycleController.CompletedCycleCount};ExtensionStarted={pilotSourceExtensionStarted};ExtensionCompleted={pilotSourceExtensionCompleted}" : "")
        );
        SetState(TaskSwitchExperimentState.Completed);
        HideTransitionPanels();
    }

    public void ExitExperimentMode()
    {
        StopSecondarySubtask("ExperimentExited");
        ResetAdvanceNotice();
        pendingOperationInputUnlock = false;
        HideTransitionPanels();
        StopSourceWorkPhaseMonitoring();
        StopTargetWorkPhaseMonitoring();
        if (sourceCycleController != null && sourceCycleController.IsRunning) sourceCycleController.StopCycleAndTracker();
        ClearExperimentWorkConditions();

        if (craneOperationManager != null &&
            craneOperationManager.IsTaskSwitchExperimentMode)
        {
            craneOperationManager.EndTaskSwitchExperimentMode();
        }

        if (clearScenariosOnExit)
        {
            ClearPreparedScenarios();
        }

        ReleasePreparedTargets();

        RestoreActiveCraneCount();

        RestoreAutomaticOperationObjects();
        SetState(TaskSwitchExperimentState.Idle);
    }

    public void SetSwitchMethod(int methodIndex)
    {
        int maxIndex = Enum.GetValues(typeof(TaskSwitchMethod)).Length - 1;
        switchMethod = (TaskSwitchMethod)Mathf.Clamp(
            methodIndex,
            0,
            maxIndex
        );
        UpdateStateText();
    }

    public void SetCountdownSeconds(float seconds)
    {
        countdownSeconds = Mathf.Max(0f, seconds);
    }

    public void SetOperatorSwitchDeadlineSeconds(float seconds)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds)) return;
        operatorSwitchDeadlineSeconds = Mathf.Max(0f, seconds);
    }

    public void SetSourceCraneIndex(int craneIndex)
    {
        sourceCondition.craneIndex = Mathf.Max(0, craneIndex);
    }

    public void SetTargetCraneIndex(int craneIndex)
    {
        targetCondition.craneIndex = Mathf.Max(0, craneIndex);
    }

    public void SetSourcePhase(int phaseIndex)
    {
        sourceCondition.workPhase = ToWorkPhase(phaseIndex);
        UpdateStateText();
    }

    public void SetTargetPhase(int phaseIndex)
    {
        targetCondition.workPhase = ToWorkPhase(phaseIndex);
        UpdateStateText();
    }

    public void SetSourceErrorType(int errorTypeIndex)
    {
        sourceCondition.errorType = ToErrorType(errorTypeIndex);
        UpdateStateText();
    }

    public void SetTargetErrorType(int errorTypeIndex)
    {
        targetCondition.errorType = ToErrorType(errorTypeIndex);
        UpdateStateText();
    }

    public void SetSourceTaskName(string taskName)
    {
        sourceCondition.taskName = string.IsNullOrWhiteSpace(taskName)
            ? "Source Task"
            : taskName;
        UpdateStateText();
    }

    public void SetTargetTaskName(string taskName)
    {
        targetCondition.taskName = string.IsNullOrWhiteSpace(taskName)
            ? "Target Task"
            : taskName;
        UpdateStateText();
    }

    private void StartConfirmationSwitch()
    {
        craneOperationManager.SetTaskSwitchOperationInputLocked(true);
        PauseSourceWorkForSwitch();

        if (!craneOperationManager.SelectCraneForTaskSwitch(
                targetCondition.craneIndex
            ))
        {
            RecoverAfterFailedTargetSelection("Confirmation");
            return;
        }

        pendingTargetConfirmationDetail = "Confirmation";
        SetState(TaskSwitchExperimentState.WaitingForConfirmation);
        SetPanelActive(confirmationPanel, true);
        EmitEvent("TargetDisplaySwitched", "Confirmation");
        EmitEvent("ConfirmationDisplayed", "Confirmation");
    }

    private void StartCountdownSwitch()
    {
        countdownRemaining = CountdownSeconds;
        SetState(TaskSwitchExperimentState.CountingDown);
        SetPanelActive(countdownPanel, true);
        UpdateCountdownText();
        EmitEvent("CountdownStarted", countdownRemaining.ToString("F2"));

        if (countdownRemaining <= 0f)
        {
            EmitEvent("CountdownCompleted");
            if (pilotExperiment) EmitEvent("SwitchTriggerSelected", "Trigger=Deadline;Policy=Countdown");
            SwitchControlToTarget("Countdown");
        }
    }

    private void StartOperatorDeadlineSwitch()
    {
        operatorDeadlinePending = true;
        advanceNoticeActive = true;
        advanceNoticeAllowsEarlySwitch = true;
        countdownRemaining = Mathf.Max(0f, CountdownSeconds);
        operatorDeadlineActiveRealtime = ExperimentPauseManager.ActiveRealtime + countdownRemaining;
        SetState(TaskSwitchExperimentState.CountingDown);
        SetPanelActive(confirmationPanel, true);
        SetPanelActive(countdownPanel, true);
        UpdateCountdownText();
        EmitEvent("CountdownStarted", countdownRemaining.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        EmitEvent("OperatorDeadlineStarted", "DurationSeconds=" +
            countdownRemaining.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
        EmitEvent("OperatorSwitchAvailable", "UntilDeadline");
        TryCompleteOperatorDeadline();
    }

    private bool TryCompleteOperatorDeadline()
    {
        if (ExperimentPauseManager.IsPaused || !operatorDeadlinePending ||
            currentState != TaskSwitchExperimentState.CountingDown ||
            ExperimentPauseManager.ActiveRealtime < operatorDeadlineActiveRealtime)
            return false;
        countdownRemaining = 0f;
        EmitEvent("OperatorDeadlineReached");
        EmitEvent("CountdownCompleted", "OperatorDeadline");
        EmitEvent("SwitchTriggerSelected", "Trigger=Deadline;Policy=" + switchMethod);
        SwitchControlToTarget("OperatorDeadline");
        return true;
    }

    private void StartAnnouncedPhaseBoundarySwitch(bool allowEarlySwitch)
    {
        advanceNoticeActive = true;
        advanceNoticeAllowsEarlySwitch = allowEarlySwitch;
        StartPhaseBoundarySwitch();
        if (currentState != TaskSwitchExperimentState.WaitingForPhaseBoundary) return;
        SetPanelActive(countdownPanel, true);
        SetPanelActive(confirmationPanel, true);
        ShowAdvanceNoticeText("フェーズ\n終了後");
        EmitEvent("PhaseBoundaryAdvanceNoticeShown", "AllowEarlySwitch=" + allowEarlySwitch);
        if (allowEarlySwitch) EmitEvent("OperatorSwitchAvailable", "UntilPhaseBoundary");
        // A request can arrive after completion but before the deferred next phase.
        if ((sourceWorkPhaseTracker != null && sourceWorkPhaseTracker.IsMajorPhaseCompleted) ||
            (sourceCycleController != null && (sourceCycleController.IsWaitingAtBoundary || sourceCycleController.HasPendingNextPhase)))
        {
            sourceMajorPhaseCompleted = true;
            CompletePhaseBoundarySwitch("AlreadyCompletedAtRequest");
        }
    }

    private bool CanChooseOperatorSwitch()
    {
        if (currentState == TaskSwitchExperimentState.WaitingForOperatorSwitch) return true;
        return advanceNoticeAllowsEarlySwitch &&
            ((currentState == TaskSwitchExperimentState.CountingDown && operatorDeadlinePending &&
              ExperimentPauseManager.ActiveRealtime < operatorDeadlineActiveRealtime) ||
             currentState == TaskSwitchExperimentState.WaitingForPhaseBoundary);
    }

    private void ShowAdvanceNoticeText(string message, bool fitText = false)
    {
        if (countdownText == null) return;
        if (!noticeTextStyleCaptured)
        {
            originalNoticeBestFit = countdownText.resizeTextForBestFit;
            originalNoticeMinSize = countdownText.resizeTextMinSize;
            originalNoticeMaxSize = countdownText.resizeTextMaxSize;
            originalNoticeFontSize = countdownText.fontSize;
            originalNoticeTextSize = countdownText.rectTransform.sizeDelta;
            noticePanelRect = countdownPanel != null ? countdownPanel.GetComponent<RectTransform>() : null;
            if (noticePanelRect != null)
            {
                originalNoticePanelSize = noticePanelRect.sizeDelta;
                originalNoticePanelPosition = noticePanelRect.anchoredPosition;
            }
            noticeTextStyleCaptured = true;
        }
        // Keep the two-line notice large in the countdown area. The slightly wider
        // box fits four Japanese characters without covering the confirmation button.
        countdownText.fontSize = Mathf.Max(1, phaseBoundaryNoticeFontSize);
        countdownText.resizeTextForBestFit = fitText;
        if (fitText)
        {
            countdownText.resizeTextMinSize = 1;
            countdownText.resizeTextMaxSize = countdownText.fontSize;
        }
        countdownText.rectTransform.sizeDelta = phaseBoundaryNoticeSize;
        if (noticePanelRect != null)
        {
            noticePanelRect.sizeDelta = phaseBoundaryNoticeSize;
            noticePanelRect.anchoredPosition = phaseBoundaryNoticePosition;
        }
        countdownText.text = message;
    }

    private void ResetAdvanceNotice()
    {
        mainStudyDeferredSwitchDetail = null;
        mainStudyDeferredOperatorConfirmation = false;
        operatorDeadlinePending = false;
        operatorDeadlineActiveRealtime = 0;
        advanceNoticeActive = false;
        advanceNoticeAllowsEarlySwitch = false;
        previousHorizontalAxes = -1;
        if (noticeTextStyleCaptured && countdownText != null)
        {
            countdownText.resizeTextForBestFit = originalNoticeBestFit;
            countdownText.resizeTextMinSize = originalNoticeMinSize;
            countdownText.resizeTextMaxSize = originalNoticeMaxSize;
            countdownText.fontSize = originalNoticeFontSize;
            countdownText.rectTransform.sizeDelta = originalNoticeTextSize;
        }
        if (noticeTextStyleCaptured && noticePanelRect != null)
        {
            noticePanelRect.sizeDelta = originalNoticePanelSize;
            noticePanelRect.anchoredPosition = originalNoticePanelPosition;
        }
        noticePanelRect = null;
        noticeTextStyleCaptured = false;
    }

    private void StartPhaseBoundarySwitch()
    {
        if (sourceCycleController != null &&
            sourceCycleController.IsRunning)
        {
            sourceCycleController.RequestHoldAfterCurrentPhase();
        }

        SetState(TaskSwitchExperimentState.WaitingForPhaseBoundary);
        EmitEvent("WaitingForSourcePhaseBoundary");

        // 切替要求より先に大フェーズが完了していた場合は、
        // すでに到達済みの境界を使用して直ちに切り替えます。
        if (sourceMajorPhaseCompleted)
        {
            CompletePhaseBoundarySwitch("RealWorkAlreadyCompleted");
        }
    }

    private void SwitchControlToTarget(string detail, bool confirmWhenDeferred = false)
    {
        if (mainStudyDeferredSwitchDetail != null) return;
        if (IsMainStudy && (switchMethod == TaskSwitchMethod.CountdownOperatorInitiated ||
            switchMethod == TaskSwitchMethod.SingleAxisBoundary) &&
            IsCurrentControlStep(sourceWorkPhaseTracker?.CurrentStepId))
        {
            mainStudyDeferredSwitchDetail = detail;
            mainStudyDeferredOperatorConfirmation = confirmWhenDeferred;
            EmitEvent("MainStudySwitchDeferredForCurrentControl",
                $"Trigger={detail};SourceStep={sourceWorkPhaseTracker.CurrentStepId}");
            return;
        }

        craneOperationManager.SetTaskSwitchOperationInputLocked(true);
        PauseSourceWorkForSwitch();
        // An early choice cancels only the future hold request. Do not advance a
        // pending/completed boundary while the source is being suspended.
        if (advanceNoticeAllowsEarlySwitch && currentState == TaskSwitchExperimentState.WaitingForPhaseBoundary &&
            sourceCycleController != null &&
            !sourceCycleController.IsWaitingAtBoundary && !sourceCycleController.HasPendingNextPhase)
            sourceCycleController.CancelBoundaryHoldRequest();
        ResetAdvanceNotice();

        if (!craneOperationManager.SelectCraneForTaskSwitch(
                targetCondition.craneIndex
            ))
        {
            RecoverAfterFailedTargetSelection(detail);
            return;
        }

        SetPanelActive(countdownPanel, false);
        EmitEvent("TargetDisplaySwitched", detail);

        // Countdown / PhaseBoundaryでも、表示切替直後には
        // Target作業を開始せず、確認ボタン入力を待ちます。
        pendingTargetConfirmationDetail = detail;
        SetState(TaskSwitchExperimentState.WaitingForConfirmation);
        SetPanelActive(confirmationPanel, true);
        EmitEvent("ConfirmationDisplayed", detail);
    }

    /// <summary>
    /// 位置・板・人・トレーラの処理を既存Managerへ一括委譲します。
    /// </summary>
    private bool PrepareCondition(
        TaskSwitchCraneCondition condition,
        TaskSwitchPhaseTracker phaseTracker
    )
    {
        CraneInstance craneInstance =
            craneRegistry.GetCraneByRuntimeIndex(condition.craneIndex);

        if (craneInstance == null || craneInstance.CraneUnit == null)
        {
            Debug.LogWarning(
                $"Crane {condition.craneIndex + 1} の開始条件を" +
                "適用できませんでした。"
            );
            return false;
        }

        if (!PrepareFixedWorkTarget(condition, craneInstance))
        {
            return false;
        }

        float? interventionStartLocalZ = null;

        if (condition.useSchematicStartZ &&
            craneOperationManager.TryGetInterventionStartLocalZ(
                condition.craneIndex,
                out float schematicLocalZ
            ))
        {
            interventionStartLocalZ = schematicLocalZ;
        }

        interventionScenarioManager.ClearScenarioByCraneIndex(
            condition.craneIndex
        );

        interventionScenarioManager.SetupInterventionState(
            craneInstance.CraneUnit,
            condition.workPhase,
            condition.errorType,
            condition.craneIndex,
            interventionStartLocalZ,
            !(condition == targetCondition && activeTargetWorkCondition != null &&
              (PilotLiftOnly || ActiveTargetTaskPattern == TaskSwitchTargetTaskPattern.Move2ToPlace))
        );

        if (UsesTimingWorkProtocol)
        {
            if (!SetPilotTimingStartPose(condition, craneInstance)) return false;
        }
        else if (condition == targetCondition && PilotLiftOnly && activeTargetWorkCondition != null &&
            !craneInstance.CraneUnit.TryAlignInterventionPickup(
                craneInstance.InformationTarget, activeTargetWorkCondition.pickupX, activeTargetWorkCondition.pickupZ))
        {
            Debug.LogError($"Target {activeTargetWorkCondition.index}: 吊上開始位置が操作範囲外、または座標参照が未設定です。", this);
            return false;
        }

        if (!PrepareCsvWorkCondition(condition, craneInstance)) return false;

        if (phaseTracker != null)
        {
            phaseTracker.Configure(
                condition.craneIndex,
                condition.taskName,
                condition.workPhase
            );
        }

        return true;
    }

    /// <summary>
    /// Task Switchでは自動フェーズを進めず、開始時に決めた目標を固定します。
    /// 座標計算は既存模式図と共通のCraneWorkCoordinateUtilityを使用します。
    /// </summary>
    private bool PrepareFixedWorkTarget(
        TaskSwitchCraneCondition condition,
        CraneInstance craneInstance
    )
    {
        CraneWorkTargetManager targetManager =
            craneInstance.GetComponent<CraneWorkTargetManager>();

        if (targetManager == null)
        {
            targetManager =
                craneInstance.GetComponentInChildren<
                    CraneWorkTargetManager
                >(true);
        }

        if (targetManager == null)
        {
            Debug.LogError(
                $"Crane {condition.craneIndex + 1}に" +
                "CraneWorkTargetManagerがありません。",
                craneInstance
            );
            return false;
        }

        int pointIndex = ResolveTargetPointIndex(condition);
        CraneWorkTargetKind targetKind =
            GetTargetKind(pointIndex);

        TaskSwitchWorkCondition csvCondition = condition == sourceCondition ? SourceWorkCondition(1) : activeTargetWorkCondition;
        if (csvCondition != null)
        {
            ApplyCsvTarget(targetManager, condition.workPhase, csvCondition);
            return true;
        }

        return targetManager.SetFixedTargetFromPoint(
            pointIndex,
            condition.targetXSelection,
            targetKind,
            CraneWorkTargetSource.ExperimentCondition
        );
    }

    private int ResolveTargetPointIndex(
        TaskSwitchCraneCondition condition
    )
    {
        int configuredPoint = Mathf.Clamp(
            condition.targetPointIndex,
            0,
            CraneWorkCoordinateUtility.PointCount - 1
        );

        if (!condition.useDefaultTargetPointForPhase)
        {
            return configuredPoint;
        }

        switch (condition.workPhase)
        {
            case CraneStatusManager.WorkPhase.Move1:
            case CraneStatusManager.WorkPhase.LiftUp:
                return 0;

            case CraneStatusManager.WorkPhase.PlaceToTrack:
                return CraneWorkCoordinateUtility.PointCount - 1;

            case CraneStatusManager.WorkPhase.Move2:
            case CraneStatusManager.WorkPhase.Place:
                return condition.errorType ==
                       CraneStatusManager.ErrorType.ErrorC
                    ? CraneWorkCoordinateUtility.PointCount - 1
                    : configuredPoint;

            default:
                return configuredPoint;
        }
    }

    private CraneWorkTargetKind GetTargetKind(int pointIndex)
    {
        if (pointIndex == 0)
        {
            return CraneWorkTargetKind.Pickup;
        }

        if (pointIndex ==
            CraneWorkCoordinateUtility.PointCount - 1)
        {
            return CraneWorkTargetKind.Trailer;
        }

        return CraneWorkTargetKind.NormalPlacement;
    }

    private void ReleasePreparedTargets()
    {
        ReleaseTargetForCrane(sourceCondition.craneIndex);

        if (targetCondition.craneIndex != sourceCondition.craneIndex)
        {
            ReleaseTargetForCrane(targetCondition.craneIndex);
        }
    }

    private void ReleaseTargetForCrane(int craneIndex)
    {
        if (craneRegistry == null)
        {
            return;
        }

        CraneInstance craneInstance =
            craneRegistry.GetCraneByRuntimeIndex(craneIndex);

        if (craneInstance == null)
        {
            return;
        }

        CraneWorkTargetManager targetManager =
            craneInstance.GetComponent<CraneWorkTargetManager>();

        if (targetManager == null)
        {
            targetManager =
                craneInstance.GetComponentInChildren<
                    CraneWorkTargetManager
                >(true);
        }

        if (targetManager != null)
        {
            targetManager.ReleaseFixedTarget(true);
        }
    }

    private void ClearPreparedScenarios()
    {
        if (interventionScenarioManager == null)
        {
            return;
        }

        interventionScenarioManager.ClearScenarioByCraneIndex(
            sourceCondition.craneIndex
        );

        if (targetCondition.craneIndex != sourceCondition.craneIndex)
        {
            interventionScenarioManager.ClearScenarioByCraneIndex(
                targetCondition.craneIndex
            );
        }
    }

    private void RestoreActiveCraneCount()
    {
        if (craneRegistry == null || activeCraneCountBeforeExperiment < 0)
        {
            return;
        }

        if (craneRegistry.ActiveCraneCount !=
            activeCraneCountBeforeExperiment)
        {
            craneRegistry.SetActiveCraneCount(
                activeCraneCountBeforeExperiment
            );
        }

        activeCraneCountBeforeExperiment = -1;
    }

    private void SubscribeToWorkPhaseEvents()
    {
        if (useRealWorkPhaseBoundary &&
            !realSourceBoundarySubscribed &&
            sourceWorkPhaseTracker != null)
        {
            sourceWorkPhaseTracker.MajorPhaseCompleted +=
                HandleSourceMajorPhaseCompleted;
            sourceWorkPhaseTracker.DetailBoundaryReached += HandleSourceDetailBoundary;
            sourceWorkPhaseTracker.StepStarted += HandlePilotRequestStepStarted;
            realSourceBoundarySubscribed = true;
        }

        if (allowLegacyPhaseBoundaryFallback &&
            !legacySourceBoundarySubscribed &&
            sourcePhaseTracker != null)
        {
            sourcePhaseTracker.PhaseBoundaryReached +=
                HandleLegacySourcePhaseBoundary;
            legacySourceBoundarySubscribed = true;
        }

        if (!targetWorkPhaseSubscribed &&
            targetWorkPhaseTracker != null)
        {
            targetWorkPhaseTracker.MajorPhaseCompleted +=
                HandleTargetMajorPhaseCompleted;
            targetWorkPhaseSubscribed = true;
        }
    }

    private void UnsubscribeFromWorkPhaseEvents()
    {
        if (realSourceBoundarySubscribed &&
            sourceWorkPhaseTracker != null)
        {
            sourceWorkPhaseTracker.MajorPhaseCompleted -=
                HandleSourceMajorPhaseCompleted;
            sourceWorkPhaseTracker.DetailBoundaryReached -= HandleSourceDetailBoundary;
            sourceWorkPhaseTracker.StepStarted -= HandlePilotRequestStepStarted;
        }

        if (legacySourceBoundarySubscribed &&
            sourcePhaseTracker != null)
        {
            sourcePhaseTracker.PhaseBoundaryReached -=
                HandleLegacySourcePhaseBoundary;
        }

        if (targetWorkPhaseSubscribed &&
            targetWorkPhaseTracker != null)
        {
            targetWorkPhaseTracker.MajorPhaseCompleted -=
                HandleTargetMajorPhaseCompleted;
        }

        realSourceBoundarySubscribed = false;
        legacySourceBoundarySubscribed = false;
        targetWorkPhaseSubscribed = false;
    }

    private void HandleSourceSchedulePhaseStarted(
        CraneWorkCycleController controller,
        CraneStatusManager.WorkPhase phase,
        int cycleNumber
    )
    {
        if (controller == sourceCycleController)
        {
            if (UsesTimingWorkProtocol && sourceWorkPhaseTracker != null)
                HandlePilotRequestStepStarted(sourceWorkPhaseTracker, phase, sourceWorkPhaseTracker.CurrentStepId);
            else
                RecordPilotRequestWindowStart(phase, cycleNumber);
            NotifyPilotSupportPhaseStarted(phase, cycleNumber);
            if (IsWaitingForPilotTimingBoundary && switchMethod == TaskSwitchMethod.SingleAxisBoundary)
            {
                // The new phase has its own target, so classify its actual initial operation.
                previousHorizontalAxes = ReadSourceHorizontalAxes(requireNeutralInput: true);
                if (SourceNeedsSingleAxis(previousHorizontalAxes))
                    CompletePhaseBoundarySwitch($"NextMajorPhase:{phase};NextStep={sourceWorkPhaseTracker.CurrentStepId}");
            }
        }

        if (!ShouldUseSwitchScheduleCsv ||
            controller != sourceCycleController ||
            scheduledSwitches.Count == 0)
        {
            return;
        }

        if (scheduledSwitchCountdownActive)
        {
            scheduledSwitchAwaitingCarryoverPhase = false;

            float remainingSeconds = Mathf.Max(
                0f,
                scheduledSwitchDueRealtime -
                    (float)ExperimentPauseManager.ActiveRealtime
            );

            if (cycleNumber != scheduledSwitchOriginCycle ||
                phase != scheduledSwitchOriginPhase)
            {
                EmitEvent(
                    "SwitchScheduleCarriedOver",
                    $"ScheduledCycle={scheduledSwitchOriginCycle};" +
                    $"ScheduledPhase={scheduledSwitchOriginPhase};" +
                    $"CurrentCycle={cycleNumber};" +
                    $"CurrentPhase={phase};" +
                    $"RemainingSeconds={remainingSeconds:F3}"
                );
            }

            return;
        }

        if (pendingScheduledSwitch)
        {
            return;
        }

        if (!CanRequestSwitch) return;

        foreach (ScheduledSwitchEntry entry in scheduledSwitches)
        {
            if (entry.triggered ||
                entry.switchIndex <= currentSwitchIndex)
            {
                continue;
            }

            if (entry.switchIndex != currentSwitchIndex + 1 ||
                entry.sourceCycle != cycleNumber ||
                entry.sourcePhase != phase)
            {
                continue;
            }

            entry.triggered = true;

            float minimumDelay = Mathf.Max(
                0f,
                entry.minimumDelaySeconds
            );
            float maximumDelay = Mathf.Max(
                minimumDelay,
                entry.maximumDelaySeconds
            );

            scheduledSwitchDelaySeconds =
                Mathf.Approximately(minimumDelay, maximumDelay)
                    ? minimumDelay
                    : UnityEngine.Random.Range(
                        minimumDelay,
                        maximumDelay
                    );

            scheduledSwitchOriginCycle = cycleNumber;
            scheduledSwitchOriginPhase = phase;
            scheduledSwitchDueRealtime =
                (float)ExperimentPauseManager.ActiveRealtime +
                scheduledSwitchDelaySeconds;
            scheduledSwitchCountdownActive = true;
            scheduledSwitchAwaitingCarryoverPhase = false;

            pendingScheduledSwitchDetail =
                $"SwitchIndex={entry.switchIndex};" +
                $"ScheduledCycle={cycleNumber};" +
                $"ScheduledPhase={phase};" +
                $"RandomDelaySeconds=" +
                $"{scheduledSwitchDelaySeconds:F3}";

            EmitEvent(
                "SwitchScheduleMatched",
                pendingScheduledSwitchDetail
            );
            EmitEvent(
                "SwitchRandomDelayStarted",
                pendingScheduledSwitchDetail
            );
            break;
        }
    }

    private void HandleSourceMajorPhaseCompleted(
        CraneWorkPhaseTracker tracker,
        CraneStatusManager.WorkPhase completedPhase
    )
    {
        if (tracker == sourceWorkPhaseTracker &&
            scheduledSwitchCountdownActive)
        {
            scheduledSwitchAwaitingCarryoverPhase = true;

            float remainingSeconds = Mathf.Max(
                0f,
                scheduledSwitchDueRealtime -
                    (float)ExperimentPauseManager.ActiveRealtime
            );

            EmitEvent(
                "SwitchScheduleWaitingForCarryoverPhase",
                $"ScheduledCycle={scheduledSwitchOriginCycle};" +
                $"ScheduledPhase={scheduledSwitchOriginPhase};" +
                $"CompletedPhase={completedPhase};" +
                $"RemainingSeconds={remainingSeconds:F3}"
            );
        }
        if (tracker != sourceWorkPhaseTracker)
        {
            return;
        }

        if (currentState ==
            TaskSwitchExperimentState.OperatingReturnedSource)
        {
            EmitEvent(
                "ReturnedSourceMajorPhaseCompleted",
                completedPhase.ToString()
            );
            return;
        }

        // Phase Boundary方式では、切替要求を受けた時点で
        // 実行中だった大フェーズの完了を直近境界として使用します。
        // InspectorのSource Conditionに残っている開始フェーズとは
        // 比較しません。
        if (currentState ==
            TaskSwitchExperimentState.WaitingForPhaseBoundary)
        {
            sourceMajorPhaseCompleted = true;
            sourceCondition.workPhase = completedPhase;

            EmitEvent(
                "SourceMajorPhaseCompleted",
                completedPhase.ToString()
            );

            // Single-axis timing checks the next phase after its target is applied.
            if (switchMethod != TaskSwitchMethod.SingleAxisBoundary)
                CompletePhaseBoundarySwitch($"RealWork:{completedPhase}");
            return;
        }

        if (completedPhase != sourceCondition.workPhase)
        {
            return;
        }

        sourceMajorPhaseCompleted = true;
        EmitEvent(
            "SourceMajorPhaseCompleted",
            completedPhase.ToString()
        );
    }

    private void NotifyPilotSupportPhaseStarted(CraneStatusManager.WorkPhase phase, int cycleNumber)
    {
        if (!pilotExperiment || (pilotDirectionDisplay != PilotDirectionDisplay.Temporary &&
            pilotDirectionDisplay != PilotDirectionDisplay.MovementPhaseTemporary &&
            pilotDirectionDisplay != PilotDirectionDisplay.InputTriggeredFade))
            return;

        EmitEvent("PilotMajorPhaseStarted",
            $"Phase={phase};Cycle={cycleNumber}");
    }

    private void HandleTargetPhaseStarted(
        CraneWorkCycleController controller,
        CraneStatusManager.WorkPhase phase,
        int cycleNumber)
    {
        if (controller == targetCycleController)
            NotifyPilotSupportPhaseStarted(phase, cycleNumber);

        if (!pilotExperiment || controller != targetCycleController ||
            currentState != TaskSwitchExperimentState.OperatingTarget || phase != TargetEndPhase)
            return;

        string phaseLabel;
        switch (phase)
        {
            case CraneStatusManager.WorkPhase.Move1:
            case CraneStatusManager.WorkPhase.Move2:
                phaseLabel = "移動";
                break;
            case CraneStatusManager.WorkPhase.LiftUp:
                phaseLabel = "吊上";
                break;
            case CraneStatusManager.WorkPhase.Place:
            case CraneStatusManager.WorkPhase.PlaceToTrack:
                phaseLabel = "配置";
                break;
            default:
                return;
        }

        ShowAdvanceNoticeText($"{phaseLabel}\n後に復帰");
        SetPanelActive(countdownPanel, true);
    }

    private void HandleTargetMajorPhaseCompleted(
        CraneWorkPhaseTracker tracker,
        CraneStatusManager.WorkPhase completedPhase
    )
    {
        if (tracker != targetWorkPhaseTracker ||
            currentState != TaskSwitchExperimentState.OperatingTarget)
        {
            return;
        }

        if (completedPhase != TargetEndPhase) return;
        EmitEvent("TargetMajorPhaseCompleted", $"Pattern={ActiveTargetTaskPattern};EndPhase={completedPhase}");
        // The cycle controller closes its segment and emits completion before we stop it.
        // Avoid stopping it from the tracker callback before its cycle counters/CSV are updated.
    }

    private void HandleSourceAllCyclesCompleted(
        CraneWorkCycleController controller,
        int completedCycles
    )
    {
        if (controller != sourceCycleController ||
            currentState == TaskSwitchExperimentState.Idle ||
            currentState == TaskSwitchExperimentState.Completed)
        {
            return;
        }

        EmitEvent(
            "SourceAllCyclesCompleted",
            $"CompletedCycles={completedCycles};" +
            $"TargetCycles={SourceTotalCycleCount}"
        );
        if (pilotExperiment)
        {
            TryCompletePilotExperiment();
            return;
        }
        CompleteExperiment();
    }

    private void HandleTargetAllCyclesCompleted(
        CraneWorkCycleController controller,
        int completedCycles
    )
    {
        if (controller != targetCycleController ||
            currentState != TaskSwitchExperimentState.OperatingTarget)
        {
            return;
        }

        EmitEvent(
            "TargetWorkCycleCompleted",
            $"CompletedSegments={completedCycles};Pattern={ActiveTargetTaskPattern};EndPhase={controller.CurrentPhase}"
        );

        ReturnControlToSource(controller.CurrentPhase);
    }

    private void HandleLegacySourcePhaseBoundary(
        TaskSwitchPhaseTracker tracker,
        CraneStatusManager.WorkPhase previousPhase,
        CraneStatusManager.WorkPhase newPhase
    )
    {
        if (IsWaitingForPilotTimingBoundary) return;
        CompletePhaseBoundarySwitch(
            $"Legacy:{previousPhase}->{newPhase}"
        );
    }

    private void CompletePhaseBoundarySwitch(string detail)
    {
        if (currentState !=
            TaskSwitchExperimentState.WaitingForPhaseBoundary)
        {
            return;
        }

        EmitEvent("SourcePhaseBoundaryReached", detail);
        if (advanceNoticeActive || IsWaitingForPilotTimingBoundary)
            EmitEvent("SwitchTriggerSelected", "Trigger=PhaseBoundary;Policy=" + switchMethod);
        SwitchControlToTarget(advanceNoticeActive ? switchMethod.ToString() : "PhaseBoundary");
    }

    private void StartSourceWorkPhaseMonitoring()
    {
        if (!useRealWorkPhaseBoundary)
        {
            return;
        }

        if (sourceWorkPhaseTracker == null)
        {
            Debug.LogWarning(
                "SourceのCraneWorkPhaseTrackerが見つからないため、" +
                "実作業フェーズ境界の監視を開始できません。"
            );
            return;
        }

        if (!sourceWorkPhaseTracker.ConfigurePhase(
                sourceCondition.workPhase,
                true
            ))
        {
            Debug.LogWarning(
                $"Sourceの実作業監視を開始できませんでした: " +
                $"{sourceCondition.workPhase}"
            );
            return;
        }

        EmitEvent(
            "SourceWorkPhaseMonitoringStarted",
            sourceCondition.workPhase.ToString()
        );

        if (sourceCycleController != null &&
            !sourceCycleController.IsRunning)
        {
            sourceCycleController.AdoptRunningTrackerAsCycleStart();
        }
    }

    private void PauseSourceWorkForSwitch()
    {
        if (sourceCycleController != null &&
            sourceCycleController.IsRunning)
        {
            // Phase Boundaryで既に境界待機中なら、保留状態を維持します。
            if (!sourceCycleController.IsWaitingAtBoundary &&
                !sourceCycleController.HasPendingNextPhase)
            {
                sourceCycleController.PauseCycle();
            }

            EmitEvent("SourceWorkSuspended");
            return;
        }

        StopSourceWorkPhaseMonitoring();
        EmitEvent("SourceWorkSuspended");
    }

    private void StopSourceWorkPhaseMonitoring()
    {
        if (sourceWorkPhaseTracker != null &&
            sourceWorkPhaseTracker.IsMonitoring)
        {
            sourceWorkPhaseTracker.StopMonitoring();
        }
    }

    private void StartTargetWorkPhaseMonitoring()
    {
        if (targetWorkPhaseTracker == null)
        {
            Debug.LogWarning(
                "TargetのCraneWorkPhaseTrackerが見つからないため、" +
                "Target完了後のSource復帰を実行できません。"
            );
            return;
        }

        if (!targetWorkPhaseTracker.ConfigurePhase(
                targetCondition.workPhase,
                true
            ))
        {
            Debug.LogWarning(
                $"Targetの実作業監視を開始できませんでした: " +
                $"{targetCondition.workPhase}"
            );
            return;
        }

        EmitEvent(
            "TargetWorkPhaseMonitoringStarted",
            targetCondition.workPhase.ToString()
        );
    }

    private bool StartTargetOperation()
    {
        if (targetCycleController == null) return false;
        if (targetCycleController.IsRunning) targetCycleController.StopCycleAndTracker();
        ApplyTargetCycleStartCondition();
        targetCycleController.SetExperimentConditions(activeTargetWorkCondition == null ? null : new [] { activeTargetWorkCondition });
        bool started = targetCycleController.StartTaskSegment(
            targetCondition.workPhase, TargetEndPhase);
        if (!started) return false;
        if (activeTargetWorkCondition == null && ActiveTargetTaskPattern == TaskSwitchTargetTaskPattern.Move1ToLiftUp && !PrepareTargetFullCycleLoadPlan())
        {
            targetCycleController.StopCycleAndTracker();
            return false;
        }
        EmitEvent("TargetTaskSegmentStarted", $"Pattern={ActiveTargetTaskPattern};StartPhase={targetCondition.workPhase};EndPhase={TargetEndPhase}");
        return true;
    }

    private void StopTargetWorkPhaseMonitoring()
    {
        if (targetCycleController != null &&
            targetCycleController.IsRunning)
        {
            targetCycleController.StopCycleAndTracker();
            return;
        }

        if (targetWorkPhaseTracker != null &&
            targetWorkPhaseTracker.IsMonitoring)
        {
            targetWorkPhaseTracker.StopMonitoring();
        }
    }

    private void ReturnControlToSource(
        CraneStatusManager.WorkPhase completedTargetPhase
    )
    {
        if (pilotExperiment)
        {
            ResetAdvanceNotice();
            SetPanelActive(countdownPanel, false);
        }
        craneOperationManager.SetTaskSwitchOperationInputLocked(true);
        StopTargetWorkPhaseMonitoring();
        SetState(TaskSwitchExperimentState.ReturningToSource);
        EmitEvent(
            "ReturningToSource",
            completedTargetPhase.ToString()
        );

        if (!craneOperationManager.SelectCraneForTaskSwitch(
                sourceCondition.craneIndex
            ))
        {
            Debug.LogError(
                "Sourceクレーンへ操作を戻せませんでした。"
            );

            // 選択失敗時に入力ロック状態で取り残さないよう、
            // Target側の操作状態へ戻します。実験は手動終了できます。
            craneOperationManager.SetTaskSwitchOperationInputLocked(false);
            SetState(TaskSwitchExperimentState.OperatingTarget);
            EmitEvent(
                "SourceReturnFailed",
                completedTargetPhase.ToString()
            );
            return;
        }

        EmitEvent("SourceDisplayRestored");

        // Source画面へ戻した後も入力ロックを維持し、
        // 確認ボタンが押されるまで中断作業を再開しません。
        SetState(
            TaskSwitchExperimentState.WaitingForSourceConfirmation
        );
        SetPanelActive(confirmationPanel, true);
        EmitEvent(
            "SourceReturnConfirmationDisplayed",
            completedTargetPhase.ToString()
        );
    }

    private void CompleteSourceReturnAfterConfirmation()
    {
        if (currentState !=
            TaskSwitchExperimentState.WaitingForSourceConfirmation)
        {
            return;
        }

        // A scheduled extension remains resumable until its LiftUp completes.
        // Once finished, confirmation closes the switch without starting Move2.
        bool sourceAlreadyComplete = !UsesMainStudyOperatorQueue &&
            pilotExperiment && pilotShortRun && sourceCycleController != null &&
            (!UsesTimingWorkProtocol || currentSwitchIndex >= PilotRequiredSwitches) &&
            (pilotSourceExtensionCompleted || (!pilotSourceExtensionStarted &&
                sourceCycleController.CompletedCycleCount >= PilotRequiredSourceCycles));
        string resumeDetail = pilotSourceExtensionCompleted ? "SourceExtensionCompleted" : "SourceCyclesAlreadyCompleted";
        bool keepSourceAtBoundary = UsesMainStudyOperatorQueue && mainStudyOperatorBacklogAtCycleLimit &&
            currentSwitchIndex < PilotRequiredSwitches && sourceCycleController.IsWaitingAtBoundary;
        if (keepSourceAtBoundary) resumeDetail = "WaitingForRemainingSwitchRequests";
        if (!sourceAlreadyComplete && !keepSourceAtBoundary && !TryResumeSourceWorkAfterReturn(out resumeDetail))
        {
            pendingOperationInputUnlock = false;
            confirmationAcceptedUntilRealtime = 0f;
            craneOperationManager.SetTaskSwitchOperationInputLocked(true);
            SetState(TaskSwitchExperimentState.WaitingForSourceConfirmation);
            EmitEvent("SourceReturnResumeFailed", resumeDetail);
            return;
        }

        completedSwitchCount = Mathf.Max(
            completedSwitchCount,
            currentSwitchIndex
        );
        SetState(TaskSwitchExperimentState.OperatingSource);
        EmitEvent(
            sourceAlreadyComplete ? "SourceFinalReturnConfirmed" : "SourceOperationResumed",
            $"SwitchIndex={currentSwitchIndex};{resumeDetail}"
        );
        EmitEvent(
            "SwitchCompleted",
            $"SwitchIndex={currentSwitchIndex}"
        );
        TryCompletePilotExperiment();
    }

    private void RecoverAfterFailedTargetSelection(string detail)
    {
        SetPanelActive(confirmationPanel, true);
        SetPanelActive(countdownPanel, false);

        bool resumed = TryResumeSourceWorkAfterReturn(out string resumeDetail);
        ScheduleOperationInputUnlockAfterButtonRelease();
        if (!resumed) pendingOperationInputUnlock = false;
        SetState(resumed ? TaskSwitchExperimentState.OperatingSource : TaskSwitchExperimentState.WaitingForSourceConfirmation);
        EmitEvent(
            "TargetSelectionFailed",
            $"{detail};{resumeDetail}"
        );
    }

    private void RecoverAfterFailedTargetOperationStart(string detail)
    {
        EmitEvent("TargetOperationStartFailed", detail);
        SetPanelActive(confirmationPanel, true);
        SetPanelActive(countdownPanel, false);

        if (!craneOperationManager.SelectCraneForTaskSwitch(
                sourceCondition.craneIndex
            ))
        {
            craneOperationManager.SetTaskSwitchOperationInputLocked(false);
            EmitEvent("SourceReturnFailed", "TargetStartFailure");
            return;
        }

        bool resumed = TryResumeSourceWorkAfterReturn(out string resumeDetail);
        ScheduleOperationInputUnlockAfterButtonRelease();
        if (!resumed) pendingOperationInputUnlock = false;
        SetState(resumed ? TaskSwitchExperimentState.OperatingSource : TaskSwitchExperimentState.WaitingForSourceConfirmation);
        EmitEvent(
            resumed ? "SourceOperationResumed" : "SourceReturnResumeFailed",
            $"TargetStartFailure;{resumeDetail}"
        );
    }

    private bool TryResumeSourceWorkAfterReturn(out string resumeDetail)
    {
        if (sourceCycleController != null &&
            sourceCycleController.IsRunning)
        {
            bool resumed;
            string resumeKind;

            if (sourceCycleController.IsWaitingAtBoundary ||
                sourceCycleController.HasPendingNextPhase)
            {
                var previousPhase = sourceCycleController.CurrentPhase;
                resumed = sourceCycleController.ContinueAfterBoundary();
                resumeKind = resumed && sourceCycleController.CurrentPhase == previousPhase
                    ? "ResumeFineAlignment" : "ContinueAfterBoundary";
            }
            else
            {
                resumed = sourceCycleController.ResumeCycle();
                resumeKind = "ResumeCycle";
            }

            if (resumed)
            {
                sourceMajorPhaseCompleted = false;
                sourceCondition.workPhase = sourceCycleController.CurrentPhase;
                if (resumeKind == "ResumeFineAlignment")
                    EmitEvent("SourceMovementBoundaryReopened", sourceCycleController.CurrentPhase.ToString());
            }

            resumeDetail = resumed
                ? $"{resumeKind}:" +
                  $"{sourceCycleController.CurrentPhase}/" +
                  $"Cycle={sourceCycleController.CurrentCycleNumber}"
                : $"{resumeKind}Failed";
            return resumed;
        }

        if (sourceWorkPhaseTracker == null)
        {
            resumeDetail = "TrackerUnavailable";
            return false;
        }

        // Confirm・Countdownなど、フェーズ途中で切り替えた場合は
        // 詳細ステップと吸着基準高さを保持したまま再開します。
        // 連続安定時間だけはTracker側で0へ戻します。
        if (!sourceMajorPhaseCompleted && !sourceWorkPhaseTracker.IsMajorPhaseCompleted)
        {
            bool resumed = sourceWorkPhaseTracker.ResumeMonitoring();
            resumeDetail = resumed
                ? $"ResumeSamePhase:{sourceWorkPhaseTracker.CurrentMajorPhase}/" +
                  $"{sourceWorkPhaseTracker.CurrentStepId}"
                : "ResumeSamePhaseFailed";
            return resumed;
        }

        if (!sourceWorkPhaseTracker.TryRevalidateCompletedMovement(out bool alignmentReopened))
        {
            resumeDetail = "MovementBoundaryValidationFailed";
            return false;
        }
        if (alignmentReopened)
        {
            sourceMajorPhaseCompleted = false;
            sourceCondition.workPhase = sourceWorkPhaseTracker.CurrentMajorPhase;
            resumeDetail = $"ResumeFineAlignment:{sourceWorkPhaseTracker.CurrentMajorPhase}/{sourceWorkPhaseTracker.CurrentStepId}";
            EmitEvent("SourceMovementBoundaryReopened", sourceWorkPhaseTracker.CurrentMajorPhase.ToString());
            return true;
        }

        // PhaseBoundaryなど、Sourceフェーズ完了後に切り替えた場合は
        // 作業サイクル上の次フェーズへ進めます。
        CraneStatusManager.WorkPhase nextPhase =
            GetNextWorkPhase(
                sourceWorkPhaseTracker.CurrentMajorPhase,
                sourceCondition.errorType
            );

        sourceCondition.workPhase = nextPhase;

        if (sourcePhaseTracker != null)
        {
            sourcePhaseTracker.Configure(
                sourceCondition.craneIndex,
                sourceCondition.taskName,
                nextPhase
            );
        }

        CraneInstance sourceCrane =
            craneRegistry.GetCraneByRuntimeIndex(
                sourceCondition.craneIndex
            );

        if (sourceCrane != null)
        {
            PrepareFixedWorkTarget(sourceCondition, sourceCrane);
        }

        sourceMajorPhaseCompleted = false;

        bool configured = sourceWorkPhaseTracker.ConfigurePhase(
            nextPhase,
            true
        );

        resumeDetail = configured
            ? $"StartNextPhase:{nextPhase}"
            : $"StartNextPhaseFailed:{nextPhase}";
        return configured;
    }

    private static CraneStatusManager.WorkPhase GetNextWorkPhase(
        CraneStatusManager.WorkPhase completedPhase,
        CraneStatusManager.ErrorType errorType
    )
    {
        switch (completedPhase)
        {
            case CraneStatusManager.WorkPhase.Move1:
                return CraneStatusManager.WorkPhase.LiftUp;

            case CraneStatusManager.WorkPhase.LiftUp:
                return CraneStatusManager.WorkPhase.Move2;

            case CraneStatusManager.WorkPhase.Move2:
                return errorType == CraneStatusManager.ErrorType.ErrorC
                    ? CraneStatusManager.WorkPhase.PlaceToTrack
                    : CraneStatusManager.WorkPhase.Place;

            case CraneStatusManager.WorkPhase.Place:
            case CraneStatusManager.WorkPhase.PlaceToTrack:
            default:
                return CraneStatusManager.WorkPhase.Move1;
        }
    }

    private void ApplyTargetCycleStartCondition()
    {
        targetCondition.workPhase = PilotLiftOnly ? CraneStatusManager.WorkPhase.LiftUp :
            TaskSwitchConditionCsv.StartPhase(ActiveTargetTaskPattern);
        // CSV conditions preload actual generated boards for Move2; no synthetic ErrorC board.
        targetCondition.errorType = CraneStatusManager.ErrorType.None;
    }

    private bool PrepareTargetFullCycleLoadPlan()
    {
        CraneInstance targetCrane =
            craneRegistry.GetCraneByRuntimeIndex(
                targetCondition.craneIndex
            );

        if (targetCrane == null)
        {
            Debug.LogError(
                "Targetクレーンを取得できないため、" +
                "重量計画を設定できません。",
                this
            );
            return false;
        }

        CraneWorkLoadPlanManager targetLoadPlan =
            targetCrane.GetComponent<CraneWorkLoadPlanManager>();

        if (targetLoadPlan == null)
        {
            targetLoadPlan =
                targetCrane.GetComponentInChildren<
                    CraneWorkLoadPlanManager
                >(true);
        }

        if (targetLoadPlan == null)
        {
            Debug.LogError(
                $"Crane {targetCondition.craneIndex + 1}に" +
                "CraneWorkLoadPlanManagerがありません。",
                targetCrane
            );
            return false;
        }

        if (!targetLoadPlan.RefreshPickupTargetFromCurrentTarget())
        {
            Debug.LogError(
                "Targetの選択座標にある板のCSV重量を" +
                "取得できないため、吊り上げ作業を開始できません。" +
                "BoardGeneratorのCSV、Spawn Positions、" +
                "Default Pickup Countを確認してください。",
                targetCrane
            );
            return false;
        }

        targetLoadPlan.SetTargetRemainingWeightKg(0f);

        EmitEvent(
            "TargetFullCycleLoadPlanPrepared",
            $"Pickup={targetLoadPlan.PickupTargetWeightKg:F1}kg;" +
            "RemainingAfterPlacement=0.0kg;Source=BoardCsv"
        );

        return true;
    }

    private void ResolveCycleControllers()
    {
        if (craneRegistry == null ||
            sourceCondition == null ||
            targetCondition == null)
        {
            return;
        }

        CraneWorkCycleController resolvedSource =
            FindCycleController(sourceCondition.craneIndex);
        CraneWorkCycleController resolvedTarget =
            FindCycleController(targetCondition.craneIndex);

        bool sourceChanged =
            resolvedSource != null &&
            resolvedSource != sourceCycleController;
        bool targetChanged =
            resolvedTarget != null &&
            resolvedTarget != targetCycleController;

        if (!sourceChanged && !targetChanged)
        {
            return;
        }

        UnsubscribeFromCycleEvents();

        if (sourceChanged)
        {
            sourceCycleController = resolvedSource;
        }

        if (targetChanged)
        {
            targetCycleController = resolvedTarget;
        }

        SubscribeToCycleEvents();
    }

    private CraneWorkCycleController FindCycleController(int craneIndex)
    {
        CraneInstance crane =
            craneRegistry.GetCraneByRuntimeIndex(craneIndex);

        if (crane == null)
        {
            return null;
        }

        CraneWorkCycleController controller =
            crane.GetComponent<CraneWorkCycleController>();

        if (controller == null)
        {
            controller =
                crane.GetComponentInChildren<
                    CraneWorkCycleController
                >(true);
        }

        return controller;
    }

    private void SubscribeToCycleEvents()
    {
        if (!sourceCycleSubscribed &&
            sourceCycleController != null)
        {
            sourceCycleController.AllCyclesCompleted +=
                HandleSourceAllCyclesCompleted;
            sourceCycleController.CycleCompleted += HandleSourceCycleCompleted;
            sourceCycleController.PhaseCompleted += HandleSourcePilotExtensionPhaseCompleted;
            sourceCycleSubscribed = true;
        }

        if (!sourceSchedulePhaseSubscribed &&
            sourceCycleController != null)
        {
            sourceCycleController.PhaseStarted +=
                HandleSourceSchedulePhaseStarted;
            sourceSchedulePhaseSubscribed = true;
        }

        if (!targetCycleSubscribed &&
            targetCycleController != null)
        {
            targetCycleController.AllCyclesCompleted +=
                HandleTargetAllCyclesCompleted;
            targetCycleController.PhaseStarted += HandleTargetPhaseStarted;
            targetCycleSubscribed = true;
        }
    }

    private void UnsubscribeFromCycleEvents()
    {
        if (sourceCycleSubscribed &&
            sourceCycleController != null)
        {
            sourceCycleController.AllCyclesCompleted -=
                HandleSourceAllCyclesCompleted;
            sourceCycleController.CycleCompleted -= HandleSourceCycleCompleted;
            sourceCycleController.PhaseCompleted -= HandleSourcePilotExtensionPhaseCompleted;
        }

        if (sourceSchedulePhaseSubscribed &&
            sourceCycleController != null)
        {
            sourceCycleController.PhaseStarted -=
                HandleSourceSchedulePhaseStarted;
        }

        if (targetCycleSubscribed &&
            targetCycleController != null)
        {
            targetCycleController.AllCyclesCompleted -=
                HandleTargetAllCyclesCompleted;
            targetCycleController.PhaseStarted -= HandleTargetPhaseStarted;
        }

        sourceCycleSubscribed = false;
        sourceSchedulePhaseSubscribed = false;
        targetCycleSubscribed = false;
    }

    private void ResolveWorkPhaseTrackers()
    {
        if (craneRegistry == null ||
            sourceCondition == null ||
            targetCondition == null)
        {
            return;
        }

        CraneWorkPhaseTracker resolvedSource =
            FindWorkPhaseTracker(sourceCondition.craneIndex);
        CraneWorkPhaseTracker resolvedTarget =
            FindWorkPhaseTracker(targetCondition.craneIndex);

        bool sourceChanged =
            resolvedSource != null &&
            resolvedSource != sourceWorkPhaseTracker;
        bool targetChanged =
            resolvedTarget != null &&
            resolvedTarget != targetWorkPhaseTracker;

        if (!sourceChanged && !targetChanged)
        {
            return;
        }

        UnsubscribeFromWorkPhaseEvents();

        if (sourceChanged)
        {
            sourceWorkPhaseTracker = resolvedSource;
        }

        if (targetChanged)
        {
            targetWorkPhaseTracker = resolvedTarget;
        }

        SubscribeToWorkPhaseEvents();
    }

    private CraneWorkPhaseTracker FindWorkPhaseTracker(int craneIndex)
    {
        CraneInstance crane =
            craneRegistry.GetCraneByRuntimeIndex(craneIndex);

        if (crane == null)
        {
            return null;
        }

        CraneWorkPhaseTracker resolvedTracker =
            crane.GetComponent<CraneWorkPhaseTracker>();

        if (resolvedTracker == null)
        {
            resolvedTracker =
                crane.GetComponentInChildren<
                    CraneWorkPhaseTracker
                >(true);
        }

        return resolvedTracker;
    }

    private void HideAutomaticOperationObjects()
    {
        previousActiveStates.Clear();

        if (objectsHiddenDuringExperiment == null)
        {
            return;
        }

        foreach (GameObject target in objectsHiddenDuringExperiment)
        {
            if (target == null || previousActiveStates.ContainsKey(target))
            {
                continue;
            }

            previousActiveStates.Add(target, target.activeSelf);
            target.SetActive(false);
        }
    }

    private void RestoreAutomaticOperationObjects()
    {
        foreach (KeyValuePair<GameObject, bool> pair in previousActiveStates)
        {
            if (pair.Key != null)
            {
                pair.Key.SetActive(pair.Value);
            }
        }

        previousActiveStates.Clear();
    }

    private void HideTransitionPanels()
    {
        SetPanelActive(confirmationPanel, false);
        SetPanelActive(countdownPanel, false);
    }

    private static void SetPanelActive(GameObject panel, bool active)
    {
        if (panel != null)
        {
            panel.SetActive(active);
        }
    }

    private void UpdateCountdownText()
    {
        if (countdownText != null)
        {
            countdownText.text = pilotExperiment
                ? $"{Mathf.CeilToInt(countdownRemaining)}\n<size=32>{PilotWorkLabel}</size>"
                : Mathf.CeilToInt(countdownRemaining).ToString();
        }
    }

    private void SetState(TaskSwitchExperimentState newState)
    {
        UpdatePilotRequestClock();
        currentState = newState;
        UpdatePilotRequestClock();

        if (CanAcceptConfirmationInput())
        {
            confirmationAcceptedUntilRealtime = 0f;
        }

        UpdateStateText();
        UpdateConfirmationButtonVisual();
    }

    private bool CanAcceptConfirmationInput()
    {
        return !ExperimentPauseManager.IsPaused &&
            (CanChooseOperatorSwitch() ||
             currentState == TaskSwitchExperimentState.WaitingForConfirmation ||
             currentState == TaskSwitchExperimentState.WaitingForSourceConfirmation);
    }

    private void ScheduleOperationInputUnlockAfterButtonRelease()
    {
        pendingOperationInputUnlock = true;

        if (craneOperationManager != null)
        {
            craneOperationManager.SetTaskSwitchOperationInputLocked(true);
        }
    }

    private void UpdatePendingOperationInputUnlock()
    {
        if (!pendingOperationInputUnlock)
        {
            return;
        }

        if (!Input.GetButton(confirmationInputButton) && !IsSourceReturnInputHeld())
        {
            pendingOperationInputUnlock = false;
            if (UsesMainStudyOperatorQueue && mainStudyOperatorBacklogAtCycleLimit &&
                currentState == TaskSwitchExperimentState.OperatingSource &&
                completedSwitchCount < PilotRequiredSwitches)
                return;

            if (craneOperationManager != null)
            {
                craneOperationManager.SetTaskSwitchOperationInputLocked(
                    false
                );
                EmitEvent(craneOperationManager.CurrentCraneIndex == sourceCondition.craneIndex
                    ? "SourceInputUnlocked" : "TargetInputUnlocked");
            }
        }
    }

    private bool IsSourceReturnInputHeld()
    {
        if (craneOperationManager == null ||
            craneOperationManager.CurrentCraneIndex != sourceCondition.craneIndex) return false;
        Vector3 command = craneOperationManager.ReadMovementCommand();
        return command.sqrMagnitude > 0f ||
               Mathf.Abs(craneOperationManager.ReadSpreadCommand()) > craneOperationManager.MovementDeadZone;
    }

    private void ShowConfirmationAcceptedFeedback()
    {
        confirmationAcceptedUntilRealtime =
            (float)ExperimentPauseManager.ActiveRealtime +
            Mathf.Max(0f, confirmationAcceptedDisplaySeconds);

        UpdateConfirmationButtonVisual();
    }

    private void ResolveConfirmationButtonReferences()
    {
        if (confirmationPanel == null)
        {
            return;
        }

        if (confirmationButton == null)
        {
            confirmationButton =
                confirmationPanel.GetComponent<Button>();

            if (confirmationButton == null)
            {
                confirmationButton =
                    confirmationPanel.GetComponentInChildren<Button>(
                        true
                    );
            }
        }

        if (confirmationButtonText == null &&
            confirmationButton != null)
        {
            confirmationButtonText =
                confirmationButton.GetComponentInChildren<Text>(true);
        }
    }

    private void UpdateConfirmationButtonVisual()
    {
        ResolveConfirmationButtonReferences();

        bool acceptedFeedbackActive =
            (float)ExperimentPauseManager.ActiveRealtime <
            confirmationAcceptedUntilRealtime;

        bool confirmationAvailable =
            CanAcceptConfirmationInput();

        string displayText;
        Color displayColor;
        bool interactable;

        if (pendingOperationInputUnlock && IsSourceReturnInputHeld())
        {
            displayText = "操作入力を中立へ";
            displayColor = confirmationStandbyColor;
            interactable = false;
        }
        else if (acceptedFeedbackActive)
        {
            displayText = confirmationAcceptedText;
            displayColor = confirmationAcceptedColor;
            interactable = false;
        }
        else if (CanChooseOperatorSwitch())
        {
            displayText = advanceNoticeAllowsEarlySwitch ? "確認ボタンで切替" : "赤ボタンで作業切替";
            displayColor = confirmationReadyColor;
            interactable = confirmationAvailable;
        }
        else if (currentState ==
                 TaskSwitchExperimentState.WaitingForConfirmation)
        {
            displayText = targetConfirmationReadyText;
            displayColor = confirmationReadyColor;
            interactable = true;
        }
        else if (currentState ==
                 TaskSwitchExperimentState.WaitingForSourceConfirmation)
        {
            displayText = sourceConfirmationReadyText;
            displayColor = confirmationReadyColor;
            interactable = true;
        }
        else
        {
            displayText = confirmationStandbyText;
            displayColor = confirmationStandbyColor;
            interactable = false;
        }

        if (confirmationButtonText != null)
        {
            confirmationButtonText.text = displayText;
        }

        if (confirmationButton == null)
        {
            return;
        }

        ColorBlock colors = confirmationButton.colors;
        colors.normalColor = displayColor;
        colors.highlightedColor = displayColor;
        colors.selectedColor = displayColor;
        colors.pressedColor = confirmationAcceptedColor;
        colors.disabledColor = displayColor;
        confirmationButton.colors = colors;
        confirmationButton.interactable = interactable && confirmationAvailable;

        if (confirmationButton.targetGraphic != null)
        {
            confirmationButton.targetGraphic.color = displayColor;
        }
    }

    private void UpdateStateText()
    {
        if (experimentStateText == null)
        {
            return;
        }

        experimentStateText.text =
            $"{switchMethod} / {currentState}\n" +
            $"Switch: {currentSwitchIndex}  " +
            $"Completed: {completedSwitchCount}\n" +
            (UsesMainStudyOperatorQueue
                ? $"Pending: {Mathf.Max(0, mainStudyOperatorRequests.Count - completedSwitchCount)}\n"
                : "") +
            $"Source: {sourceCondition.workPhase}, " +
            $"{sourceCondition.errorType}  ->  " +
            $"Target: " +
            $"{ActiveTargetTaskPattern}, " +
            $"{targetCondition.errorType}";
    }

    private void EmitEvent(string eventName, string detail = "")
    {
        TaskSwitchEventData eventData = new TaskSwitchEventData
        {
            eventName = eventName,
            switchMethod = switchMethod,
            state = currentState,
            sourceCraneIndex = sourceCondition.craneIndex,
            targetCraneIndex = targetCondition.craneIndex,
            sourcePhase = sourceWorkPhaseTracker != null
                ? sourceWorkPhaseTracker.CurrentMajorPhase
                : sourcePhaseTracker != null
                    ? sourcePhaseTracker.CurrentPhase
                : sourceCondition.workPhase,
            targetPhase = targetWorkPhaseTracker != null
                ? targetWorkPhaseTracker.CurrentMajorPhase
                : targetPhaseTracker != null
                    ? targetPhaseTracker.CurrentPhase
                : targetCondition.workPhase,
            sourceErrorType = sourceCondition.errorType,
            targetErrorType = targetCondition.errorType,
            realtimeSinceExperimentStart =
                Time.realtimeSinceStartup - experimentStartRealtime,
            detail = detail
        };

        ExperimentEventOccurred?.Invoke(eventData);

        Debug.Log(
            $"TaskSwitch: {eventName}, Method={switchMethod}, " +
            $"State={currentState}, Switch={currentSwitchIndex}, " +
            $"Source={sourceCondition.craneIndex + 1}" +
            $"({eventData.sourcePhase}/{sourceCondition.errorType}), " +
            $"Target={targetCondition.craneIndex + 1}" +
            $"({eventData.targetPhase}/{targetCondition.errorType}), " +
            $"Time={eventData.realtimeSinceExperimentStart:F3}, " +
            $"Detail={detail}"
        );
    }

    private bool ValidateConfiguration()
    {
        if (craneOperationManager == null || craneRegistry == null ||
            interventionScenarioManager == null)
        {
            Debug.LogError(
                "TaskSwitchExperimentManagerの既存Manager参照が不足しています。"
            );
            return false;
        }

        if (sourceCondition == null || targetCondition == null)
        {
            Debug.LogError("Source/Target Conditionが設定されていません。");
            return false;
        }

        if (sourceCondition.craneIndex == targetCondition.craneIndex)
        {
            Debug.LogError("切替元と切替先には別のクレーンを指定してください。");
            return false;
        }

        if (targetCycleController == null)
        {
            Debug.LogError(
                "Targetの部分作業に必要な" +
                "CraneWorkCycleControllerがありません。",
                this
            );
            return false;
        }

        if (sourceCycleController == null)
        {
            Debug.LogError("Sourceの5サイクル進行にCraneWorkCycleControllerが必要です。", this);
            return false;
        }

        if (switchMethod == TaskSwitchMethod.CountdownOperatorInitiated &&
            (float.IsNaN(operatorSwitchDeadlineSeconds) || float.IsInfinity(operatorSwitchDeadlineSeconds) || operatorSwitchDeadlineSeconds < 0f))
        {
            Debug.LogError("Operator Switch Deadline Secondsには0以上の有限値を指定してください。", this);
            return false;
        }

        return true;
    }

    private void FindReferences()
    {
        if (craneOperationManager == null)
        {
            craneOperationManager =
                FindObjectOfType<CraneOperationManager>(true);
        }

        if (craneRegistry == null)
        {
            craneRegistry = FindObjectOfType<CraneRegistry>(true);
        }

        if (interventionScenarioManager == null)
        {
            interventionScenarioManager =
                FindObjectOfType<CraneInterventionScenarioManager>(true);
        }
    }

    private static CraneStatusManager.WorkPhase ToWorkPhase(int index)
    {
        int maxIndex =
            Enum.GetValues(typeof(CraneStatusManager.WorkPhase)).Length - 1;
        return (CraneStatusManager.WorkPhase)Mathf.Clamp(index, 0, maxIndex);
    }

    private static CraneStatusManager.ErrorType ToErrorType(int index)
    {
        int maxIndex =
            Enum.GetValues(typeof(CraneStatusManager.ErrorType)).Length - 1;
        return (CraneStatusManager.ErrorType)Mathf.Clamp(index, 0, maxIndex);
    }
}
