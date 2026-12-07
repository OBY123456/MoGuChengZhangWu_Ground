using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using DG.Tweening;
using Lean.Pool;
using LanguageSetting;

public enum ResultType { 左边胜利 = 0, 右边胜利 = 1, 平局 = 2 }

/// <summary>地面五关共用：状态接收、答案入场、输入回传、反馈与比分滚动。</summary>
public abstract class BaseGameManager : MonoBehaviour
{
    [Header("音频")]
    public AudioSource BGM;
    public AudioSource PreparationVoiceSource;

    [Tooltip("准备语音：0为中文，1为英文，根据当前语言播放。未配置对应语音时跳过。")]
    public AudioClip[] PreparationVoiceClip = new AudioClip[2];

    public bool WaitForExternalPreparationVoice;

    [Header("时间")]
    [Min(1)] public float QuestionDuration = 10f;
    [Min(0)] public float NextQuestionInterval = 1f;

    public Text GameTimerText;
    public TextMeshProUGUI leftScoreText;
    public TextMeshProUGUI rightScoreText;

    [Header("分数滚动动画")]
    [Min(0)] public float ScoreRollDuration = 0.45f;
    public Ease ScoreRollEase = Ease.OutCubic;

    [Tooltip("答题倒计时：开始为满格，时间结束为0")]
    public Image QuestionTimerImage;

    public bool AutoReadyGoOnDirectSceneStart = true;

    public bool WasCancelledForSceneExit { get { return sceneExitRequested; } }
    public bool IsGameRunning { get; private set; }
    public bool IsPreparing { get; private set; }

    protected int leftScore, rightScore;
    private float remoteRemaining;
    protected float questionTimer;
    protected bool questionTimerRunning;

    private bool startupOwnedBySceneControl;
    private bool sceneExitRequested;

    private int displayedLeftScore, displayedRightScore;
    private int leftScoreTweenTarget, rightScoreTweenTarget;
    private Tween leftScoreTween, rightScoreTween;

    protected bool IsScoreRolling => (leftScoreTween != null && leftScoreTween.IsActive()) || (rightScoreTween != null && rightScoreTween.IsActive());

    private static int nextAnswerEffectOrder;

    public ReadyGoPanel readyGoPanel;

    [Header("0为答对特效，1为答错特效")]
    public GameObject[] AnswerEff = new GameObject[2];

    [Header("世界空间答题特效")]
    public Camera AnswerEffectCamera;
    public int AnswerEffectSortingOrder = 1000;
    [Min(0.01f)] public float AnswerEffectLifetime = 1f;

    protected virtual void Awake() {
        StopBGM();
        if (LScreenLink.Instance != null) LScreenLink.Instance.Received += OnLScreenMessage;
        SetDisplayedLeftScore(leftScore);
        SetDisplayedRightScore(rightScore);
        startupOwnedBySceneControl = SceneControl.TryRegisterGameManagerForStartup(this);
    }

    protected virtual void Start() {
        LScreenView.Apply(this);
        if (!IsPreparing && !IsGameRunning) HideLScreenReplicaPresentation();
        RefreshLocalizedScoreTexts();
    }

    public void BeginReadyGoFromSceneControl() {
        if (sceneExitRequested || SceneControl.IsTransitionInProgress)
            return;

        startupOwnedBySceneControl = false;

        if (isActiveAndEnabled)
            StartPreparation();
    }

    /// <summary>接收墙面的准备调度后展示答案；正式开始前保持输入锁定。</summary>
    public void StartPreparation() {
        SceneControl controller = SceneControl.Instance;
        if (controller == null || controller.RoundId <= 0) return;
        EnsureReplicaScope(controller);
        if (replicaRoundClosed || replicaPreparationInitialized || sceneExitRequested || startupOwnedBySceneControl || SceneControl.IsTransitionInProgress || IsGameRunning || IsPreparing) return;
        IsPreparing = true;
        replicaReportedRevision = int.MinValue;
        replicaPreparationInitialized = true;
        ResetRoundState();
        PrepareLScreenReplica();
        ApplyPendingReplicaState();
    }

    protected virtual void CleanupGame() { }

    public void BeginActualGame() {
        if (!replicaPreparationInitialized || replicaRoundClosed || sceneExitRequested || SceneControl.IsTransitionInProgress || IsGameRunning || !IsPreparing) return;
        IsPreparing = false;
        IsGameRunning = true;
        OnLScreenReplicaStarted();
    }

    private void ResetRoundState() {
        KillScoreTweens();
        remoteRemaining = 0f;
        leftScore = rightScore = 0;
        SetDisplayedLeftScore(leftScore);
        SetDisplayedRightScore(rightScore);
        OnBattleScoreChanged(leftScore, rightScore);
    }

    protected virtual void Update() { TickLScreen(); }

    /// <summary>传入 UI 屏幕坐标，生成 Z=0 的世界空间 SpriteRenderer 特效。</summary>
    protected GameObject PlayAnswerEffect( bool correct, Vector2 screenPosition) {
        int index = correct ? 0 : 1;

        if (AnswerEff == null || index >= AnswerEff.Length || AnswerEff[index] == null)
        {
            return null;
        }

        Camera camera = AnswerEffectCamera != null ? AnswerEffectCamera : Camera.main;

        if (camera == null)
        {
            Debug.LogWarning( "答题特效：没有找到带 MainCamera 标签的相机。", this);
            return null;
        }

        Ray ray = camera.ScreenPointToRay(screenPosition);
        Plane plane = new Plane(Vector3.forward, Vector3.zero);

        if (!plane.Raycast(ray, out float distance))
            return null;

        Vector3 worldPosition = ray.GetPoint(distance);
        worldPosition.z = 0f;

        GameObject effect = LeanPool.Spawn(AnswerEff[index], worldPosition, Quaternion.identity, null);

        if (effect == null)
            return null;

        effect.transform.SetParent(null, true);
        effect.transform.position = worldPosition;

        int order = Mathf.Clamp(AnswerEffectSortingOrder, -20000, 10000) + (nextAnswerEffectOrder++ % 1000) * 16;

        SpriteRenderer[] renderers = effect.GetComponentsInChildren<SpriteRenderer>(true);

        for (int i = 0; i < renderers.Length; i++)
        {
            renderers[i].sortingOrder = Mathf.Clamp(order + i, -32768, 32767);
        }

        if (renderers.Length == 0)
        {
            Debug.LogWarning( "答题特效预制体没有 SpriteRenderer。", effect);
        }

        PlaySprite player = effect.GetComponentInChildren<PlaySprite>(true);

        if (player != null)
        {
            player.Reset();
            player.Play();
        }

        LeanPool.Despawn( effect, Mathf.Max(0.01f, AnswerEffectLifetime));

        return effect;
    }

    private void SetDisplayedLeftScore(int value) {
        displayedLeftScore = value;

        if (leftScoreText != null)
            leftScoreText.text = FormatScore(value);
    }

    private void SetDisplayedRightScore(int value) {
        displayedRightScore = value;

        if (rightScoreText != null)
            rightScoreText.text = FormatScore(value);
    }

    private static string FormatScore(int value) {
        string unit = LanguageManger.Instance != null? LanguageManger.Instance.GetValue("分"): "分";

        return value + " " + (string.IsNullOrWhiteSpace(unit) ? "分" : unit.Trim());
    }

    public void RefreshLocalizedScoreTexts() {
        SetDisplayedLeftScore(displayedLeftScore);
        SetDisplayedRightScore(displayedRightScore);
    }

    private void RefreshLeftScoreDisplay(bool animate) {
        if (animate && leftScoreTween != null && leftScoreTweenTarget == leftScore)
        {
            return;
        }

        if (leftScoreTween != null)
            leftScoreTween.Kill();

        leftScoreTween = null;
        leftScoreTweenTarget = leftScore;

        if (!animate || leftScoreText == null || ScoreRollDuration <= 0f || displayedLeftScore == leftScore)
        {
            SetDisplayedLeftScore(leftScore);
            return;
        }

        leftScoreTween = DOTween.To( () => displayedLeftScore, SetDisplayedLeftScore, leftScore, ScoreRollDuration) .SetEase(ScoreRollEase) .OnComplete(() => { SetDisplayedLeftScore(leftScore); leftScoreTween = null; });

        leftScoreTween.Play();
    }

    private void RefreshRightScoreDisplay(bool animate) {
        if (animate && rightScoreTween != null && rightScoreTweenTarget == rightScore)
        {
            return;
        }

        if (rightScoreTween != null)
            rightScoreTween.Kill();

        rightScoreTween = null;
        rightScoreTweenTarget = rightScore;

        if (!animate || rightScoreText == null || ScoreRollDuration <= 0f || displayedRightScore == rightScore)
        {
            SetDisplayedRightScore(rightScore);
            return;
        }

        rightScoreTween = DOTween.To( () => displayedRightScore, SetDisplayedRightScore, rightScore, ScoreRollDuration) .SetEase(ScoreRollEase) .OnComplete(() => { SetDisplayedRightScore(rightScore); rightScoreTween = null; });

        rightScoreTween.Play();
    }

    private void KillScoreTweens() {
        if (leftScoreTween != null)
            leftScoreTween.Kill();

        if (rightScoreTween != null)
            rightScoreTween.Kill();

        leftScoreTween = null;
        rightScoreTween = null;
    }

    protected virtual void OnBattleScoreChanged(int left, int right) { }

    public int GetLeftScore() => leftScore;
    public int GetRightScore() => rightScore;

    public float GetRemainingTime() { return Mathf.Max(0f, remoteRemaining); }

    /// <summary>安全停止背景音乐，供 Awake 和准备流程调用。</summary>
    private void StopBGM() {
        if (BGM != null)
            BGM.Stop();
    }

    public virtual void CancelForSceneExit() {
        InvalidateReplicaPresentation();
        if (sceneExitRequested) return;
        sceneExitRequested = true;
        IsGameRunning = IsPreparing = false;
        KillScoreTweens();
        if (readyGoPanel != null) readyGoPanel.CancelCountdown();
        CleanupGame();
        HideLScreenReplicaPresentation();
        StopBGM();
        if (PreparationVoiceSource != null) PreparationVoiceSource.Stop();
    }

    protected virtual void OnDestroy() {
        if (LScreenLink.Instance != null) LScreenLink.Instance.Received -= OnLScreenMessage;
        CancelForSceneExit();
        SceneControl.UnregisterGameManagerForStartup(this);
    }

    private int lastStateStamp;
    private int replicaReportedRevision = int.MinValue;

    private bool replicaServerRunning;
    protected bool ReplicaVisualReady;
    protected bool ReplicaCanInput { get { return replicaPreparationInitialized && !replicaRoundClosed && IsGameRunning && replicaServerRunning && ReplicaVisualReady && SceneControl.Instance.CanPlay; } }
    public virtual int LScreenRevision { get { return 1; } }
    protected virtual Type LScreenDataType { get { return typeof(MathGameData); } }
    protected virtual void ApplyLScreenState(LScreenGameData data) { }
    protected virtual void HandleLScreenFeedback(LScreenGameData data) { }
    protected virtual void PrepareLScreenReplica() { ReplicaVisualReady = false; }
    protected virtual void HideLScreenReplicaPresentation() { }
    protected virtual void OnLScreenReplicaStarted() { }
    protected virtual void OnLScreenReplicaStopped() { }
    public virtual void CollectLScreenViews(System.Collections.Generic.List<Transform> wall, System.Collections.Generic.List<Transform> floor) { }

    private void TickLScreen() {
        SceneControl controller = SceneControl.Instance;
        if (controller == null || controller.RoundId <= 0 || sceneExitRequested) return;
        if (replicaPreparationInitialized && !replicaRoundClosed && ReplicaVisualReady && replicaReportedRevision != LScreenRevision && controller.CanPlay)
        {
            if (controller.ReportVisualReady(LScreenRevision)) replicaReportedRevision = LScreenRevision;
        }
    }

    protected void SubmitLScreenInput(LScreenGameData data) {
        if (!ReplicaCanInput) return;
        SceneControl controller = SceneControl.Instance;
        LScreenLink.Instance.Send("Input:" + GetType().Name, controller.FlowId, controller.RoundId, data);
    }

    private void OnLScreenMessage(LScreenFrame frame) {
        SceneControl controller = SceneControl.Instance;
        if (controller == null || sceneExitRequested || controller.IsLoading || frame.Flow != controller.FlowId || frame.Round != controller.RoundId || frame.Round <= 0) return;
        string suffix = ":" + GetType().Name;
        if (frame.Kind != "State" + suffix && frame.Kind != "Feedback" + suffix) return;
        LScreenGameData data;
        try { data = Newtonsoft.Json.JsonConvert.DeserializeObject(frame.Json, LScreenDataType) as LScreenGameData; }
        catch (Exception exception) { Debug.LogWarning("L幕玩法消息解析失败：" + exception.Message); return; }
        if (data == null) return;
        EnsureReplicaScope(controller);
        if (frame.Kind == "Feedback" + suffix)
        {
            if (replicaPreparationInitialized && !replicaRoundClosed) HandleLScreenFeedback(data);
            return;
        }
        if (frame.Kind != "State" + suffix || frame.Stamp <= lastStateStamp || replicaRoundClosed) return;
        lastStateStamp = frame.Stamp;
        if (!data.Running && !data.Preparing)
        {
            StopReplicaRound(data);
            return;
        }
        // 快照可能比约定的 Prepare 时间先到；只保留最新一份，不能抢先创建答案。
        if (!replicaPreparationInitialized)
        {
            pendingReplicaState = data;
            return;
        }
        ApplyReplicaState(data);
    }

    public void ResetForLScreenReplay() {
        ResetReplicaSynchronization();
        KillScoreTweens();
        if (readyGoPanel != null) readyGoPanel.CancelCountdown();
        if (PreparationVoiceSource != null) PreparationVoiceSource.Stop();
        StopBGM();
        CleanupGame();
        HideLScreenReplicaPresentation();
        IsGameRunning = IsPreparing = false;
        startupOwnedBySceneControl = false;
        sceneExitRequested = false;
        ReplicaVisualReady = false;
        replicaServerRunning = false;
        replicaReportedRevision = int.MinValue;
        lastStateStamp = 0;
    }

    private string replicaFlow = "";
    private int replicaRound = -1;
    private bool replicaPreparationInitialized, replicaRoundClosed;
    private LScreenGameData pendingReplicaState;
    private int replicaPresentationGeneration;
    protected int ReplicaPresentationGeneration { get { return replicaPresentationGeneration; } }

    protected bool IsReplicaPresentationCurrent(int generation) {
        return !sceneExitRequested && replicaPreparationInitialized && !replicaRoundClosed && generation == replicaPresentationGeneration;
    }

    private void EnsureReplicaScope(SceneControl controller) {
        if (replicaFlow == controller.FlowId && replicaRound == controller.RoundId) return;
        ResetReplicaSynchronization();
        replicaFlow = controller.FlowId;
        replicaRound = controller.RoundId;
        IsGameRunning = IsPreparing = false;
    }

    private void ResetReplicaSynchronization() {
        InvalidateReplicaPresentation();
        replicaFlow = "";
        replicaRound = -1;
        replicaPreparationInitialized = false;
        replicaRoundClosed = false;
        lastStateStamp = 0;
        replicaServerRunning = false;
        replicaReportedRevision = int.MinValue;
    }

    private void InvalidateReplicaPresentation() {
        replicaPresentationGeneration++;
        pendingReplicaState = null;
        ReplicaVisualReady = false;
    }

    private void ApplyPendingReplicaState() {
        LScreenGameData pending = pendingReplicaState;
        pendingReplicaState = null;
        if (pending != null && !replicaRoundClosed) ApplyReplicaState(pending);
    }

    private void ApplyReplicaState(LScreenGameData data) {
        replicaServerRunning = data.Running;
        remoteRemaining = data.Remaining;
        questionTimer = data.QuestionRemaining;
        questionTimerRunning = data.TimerRunning;
        ApplyReplicaScores(data, data.Running && IsGameRunning);
        ApplyLScreenState(data);
    }

    private void ApplyReplicaScores(LScreenGameData data, bool animate) {
        int nextLeft = Mathf.Max(0, data.LeftScore);
        int nextRight = Mathf.Max(0, data.RightScore);
        bool changed = leftScore != nextLeft || rightScore != nextRight;
        leftScore = nextLeft;
        rightScore = nextRight;
        RefreshLeftScoreDisplay(animate);
        RefreshRightScoreDisplay(animate);
        if (changed) OnBattleScoreChanged(leftScore, rightScore);
    }

    private void StopReplicaRound(LScreenGameData data) {
        replicaRoundClosed = true;
        remoteRemaining = data.Remaining;
        replicaServerRunning = false;
        // 在清除运行状态之前刷新末次比分，保留最后一次加减分的滚动动画。
        ApplyReplicaScores(data, IsGameRunning || IsScoreRolling);
        IsGameRunning = IsPreparing = false;
        questionTimer = data.QuestionRemaining;
        questionTimerRunning = false;
        InvalidateReplicaPresentation();
        // 结算快照的版本可能已变化：只锁输入，不再进入各玩法的建题/入场分支。
        OnLScreenReplicaStopped();
    }

    // 首题与后续真实新题均播放入场；同题快照去重仍由原同步流程负责。
    protected bool BeginLScreenReplicaQuestionPresentation() { return true; }

}
