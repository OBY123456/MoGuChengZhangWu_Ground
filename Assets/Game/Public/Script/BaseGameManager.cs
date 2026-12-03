using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using MTFrame.MTEvent;
using TMPro;
using DG.Tweening;
using Lean.Pool;
using LanguageSetting;

public enum ResultType { 左边胜利 = 0, 右边胜利 = 1, 平局 = 2 }

/// <summary>五关共用：准备语音、ReadyGo、游戏/答题倒计时、双方计分、切题间隔和结算。</summary>
public abstract class BaseGameManager : MonoBehaviour
{
    [Header("音频")]
    public AudioSource BGM;
    public AudioSource PreparationVoiceSource;

    [Tooltip("准备语音：0为中文，1为英文，根据当前语言播放。未配置对应语音时跳过。")]
    public AudioClip[] PreparationVoiceClip = new AudioClip[2];

    public bool WaitForExternalPreparationVoice;

    [Header("时间")]
    [Min(1)] private float GameDuration = 20f;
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
    protected float gameTimer, questionTimer;
    protected bool questionTimerRunning, questionResolved;

    private bool startupOwnedBySceneControl, readyGoStarted;
    private bool sceneExitRequested;
    private Coroutine preparationRoutine, nextQuestionRoutine;
    private Action externalVoiceFinished;
    private int displayedLeftScore, displayedRightScore;
    private int leftScoreTweenTarget, rightScoreTweenTarget;
    private Tween leftScoreTween, rightScoreTween;

    protected bool IsScoreRolling => (leftScoreTween != null && leftScoreTween.IsActive()) || (rightScoreTween != null && rightScoreTween.IsActive());

    private int pendingGameplayActions;
    private bool gameEndRequested;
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
        if (LScreenBuild.IsWall) EndPanel.Preload();
        if (LScreenLink.Instance != null) LScreenLink.Instance.Received += OnLScreenMessage;
        questionTimer = QuestionDuration;
        ConfigureQuestionTimerImage();
        SetDisplayedLeftScore(leftScore);
        SetDisplayedRightScore(rightScore);
        EventManager.AddListener(GenericEventEnumType.Generic, "Again", AgainCallback);
        startupOwnedBySceneControl = SceneControl.TryRegisterGameManagerForStartup(this);
    }

    protected virtual void Start() {
        LScreenView.Apply(this);
        if (!LScreenBuild.IsWall && !IsPreparing && !IsGameRunning) HideLScreenReplicaPresentation();
        RefreshTimerUI();
        RefreshLocalizedScoreTexts();

        if (readyGoStarted) return;

        if (!startupOwnedBySceneControl && AutoReadyGoOnDirectSceneStart)
            StartPreparation();
    }

    private void AgainCallback(EventParamete data) {
        if (LScreenBuild.IsWall && !sceneExitRequested && !IsGameRunning && !IsPreparing) SceneControl.Instance.Replay();
    }

    public void BeginReadyGoFromSceneControl() {
        if (sceneExitRequested || SceneControl.IsTransitionInProgress)
            return;

        startupOwnedBySceneControl = false;

        if (isActiveAndEnabled)
            StartPreparation();
    }

    /// <summary>先生成题目/棋盘，再播准备语音；准备阶段不计时、不接收游戏输入。</summary>
    public void StartPreparation() {
        if (!LScreenBuild.IsWall)
        {
            SceneControl controller = SceneControl.Instance;
            if (controller == null || controller.RoundId <= 0) return;
            EnsureReplicaScope(controller);
            if (replicaRoundClosed || replicaPreparationInitialized) return;
        }
        if (sceneExitRequested || startupOwnedBySceneControl || SceneControl.IsTransitionInProgress || IsGameRunning || IsPreparing || readyGoStarted)
        {
            return;
        }

        IsPreparing = true;
        replicaReportedRevision = int.MinValue;
        if (!LScreenBuild.IsWall)
        {
            replicaPreparationInitialized = true;
            ResetRoundState();
            PrepareLScreenReplica();
            ApplyPendingReplicaState();
            return;
        }
        StopBGM();

        if (nextQuestionRoutine != null)
            StopCoroutine(nextQuestionRoutine);

        nextQuestionRoutine = null;

        if (readyGoPanel != null)
            readyGoPanel.CancelCountdown();

        ResetRoundState();

        // 准备阶段先创建题目并启动动画，随后同步播放 NPC 语音。
        PrepareGameForReadyGo();

        if (preparationRoutine != null)
            StopCoroutine(preparationRoutine);

        preparationRoutine = StartCoroutine(PreparationFlow());
    }

    private IEnumerator PreparationFlow() {
        AudioClip preparationClip = GetPreparationVoiceClip();

        if (WaitForExternalPreparationVoice)
        {
            bool done = false;
            externalVoiceFinished = () => done = true;

            yield return new WaitUntil(() => done || !IsPreparing);

            externalVoiceFinished = null;

            if (!IsPreparing)
                yield break;
        }
        else if (PreparationVoiceSource != null && preparationClip != null)
        {
            PreparationVoiceSource.Stop();
            PreparationVoiceSource.loop = false;
            PreparationVoiceSource.clip = preparationClip;
            PreparationVoiceSource.Play();

            // 音频暂停时 isPlaying 也会是 false，
            // 至少等待当前语言语音本身的时长。
            yield return new WaitForSecondsRealtime(preparationClip.length);

            yield return new WaitWhile(() => PreparationVoiceSource != null && PreparationVoiceSource.isPlaying && IsPreparing);

            if (!IsPreparing)
                yield break;
        }

        // 语音结束时通知子类；本关的首题动画已在语音期间启动。
        if (!IsPreparing)
            yield break;

        OnPreparationVoiceEnded();

        // 语音和首题动画都结束后，再留 1 秒才开始倒计时。
        yield return new WaitUntil(() => !IsPreparing || (IsPreparationVisualReady() && SceneControl.Instance.CanPlay && SceneControl.Instance.IsFloorReady(LScreenRevision)));

        if (!IsPreparing)
            yield break;

        yield return new WaitForSecondsRealtime(1f);

        if (!IsPreparing)
            yield break;

        readyGoStarted = true;

        if (readyGoPanel != null && readyGoPanel.isActiveAndEnabled)
        {
            readyGoPanel.PlayCountdown(() => SceneControl.Instance.ScheduleGameStart());
            yield break;
        }

        SceneControl.Instance.ScheduleGameStart();
    }

    private AudioClip GetPreparationVoiceClip() {
        int index = LanguageManger.Instance != null && LanguageManger.Instance.GetLanguageType() == LanguageType.英文 ? 1 : 0;

        if (PreparationVoiceClip == null || index >= PreparationVoiceClip.Length)
        {
            return null;
        }

        return PreparationVoiceClip[index];
    }

    public void NotifyPreparationVoiceFinished() {
        externalVoiceFinished?.Invoke();
    }

    protected virtual void PrepareGameForReadyGo() { }
    protected virtual void OnPreparationVoiceEnded() { }
    protected virtual bool IsPreparationVisualReady() { return true; }
    protected abstract void InitGame();
    protected virtual void CleanupGame() { }
    protected virtual void CreateNextQuestion() { }

    public void BeginActualGame() {
        if (!LScreenBuild.IsWall && (!replicaPreparationInitialized || replicaRoundClosed)) return;
        if (sceneExitRequested || SceneControl.IsTransitionInProgress || IsGameRunning || !IsPreparing || (LScreenBuild.IsWall && !readyGoStarted))
        {
            return;
        }

        IsPreparing = false;
        readyGoStarted = false;
        preparationRoutine = null;

        if (LScreenBuild.IsWall) ResetRoundState();
        IsGameRunning = true;
        if (LScreenBuild.IsWall) InitGame();
        else OnLScreenReplicaStarted();
        RefreshTimerUI();

        if (LScreenBuild.IsWall && IsGameRunning && BGM != null)
        {
            BGM.Stop();
            BGM.Play();
        }
    }

    private void ResetRoundState() {
        KillScoreTweens();
        pendingGameplayActions = 0;
        gameEndRequested = false;
        gameTimer = 0;
        questionTimer = QuestionDuration;
        questionTimerRunning = false;
        questionResolved = false;
        leftScore = rightScore = 0;
        SetDisplayedLeftScore(leftScore);
        SetDisplayedRightScore(rightScore);
        RefreshTimerUI();
        OnBattleScoreChanged(leftScore, rightScore);
    }

    protected virtual void Update() {
        TickLScreen();
        if (!LScreenBuild.IsWall || SceneControl.Instance == null || !SceneControl.Instance.CanPlay) return;
        if (!IsGameRunning)
            return;

        if (gameEndRequested)
        {
            RefreshTimerUI();
            return;
        }

        gameTimer = Mathf.Min(GameDuration, gameTimer + Time.deltaTime);

        if (gameTimer >= GameDuration)
        {
            GameEnd(DetermineResult());
            RefreshTimerUI();
            return;
        }

        if (questionTimerRunning && !questionResolved)
        {
            questionTimer -= Time.deltaTime;

            if (questionTimer <= 0)
            {
                questionTimer = 0;
                questionTimerRunning = false;
                questionResolved = true;
                OnQuestionTimeout();
            }
        }

        RefreshTimerUI();
    }

    protected void StartQuestionTimer() {
        if (LScreenBuild.IsWall && !SceneControl.Instance.IsFloorReady(LScreenRevision))
        {
            deferredQuestionRevision = LScreenRevision;
            questionTimerRunning = false;
            return;
        }
        deferredQuestionRevision = int.MinValue;
        questionTimer = QuestionDuration;
        questionTimerRunning = true;
        questionResolved = false;
        RefreshTimerUI();
    }

    protected void StopQuestionTimer() {
        questionTimerRunning = false;
        RefreshTimerUI();
    }

    /// <summary>开始一个必须完成的操作，例如答案飞行及其判定。</summary>
    protected void BeginProtectedAction() {
        pendingGameplayActions++;
    }

    /// <summary>所有已开始的操作结束后，才允许真正结算整局。</summary>
    protected void EndProtectedAction() {
        pendingGameplayActions = Mathf.Max(0, pendingGameplayActions - 1);

        if (pendingGameplayActions == 0 && gameEndRequested && IsGameRunning)
        {
            gameEndRequested = false;
            GameEnd(DetermineResult());
        }
    }

    protected virtual void OnGameEndWaitingForActions() { }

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

    protected void ScheduleNextQuestion(Action action) {
        if (gameEndRequested)
            return;

        if (nextQuestionRoutine != null)
            StopCoroutine(nextQuestionRoutine);

        nextQuestionRoutine = StartCoroutine(NextQuestionFlow(action));
    }

    private IEnumerator NextQuestionFlow(Action action) {
        StopQuestionTimer();

        yield return new WaitForSeconds(NextQuestionInterval);
        yield return new WaitUntil(() => pendingGameplayActions == 0 || !IsGameRunning);

        nextQuestionRoutine = null;

        if (IsGameRunning && !gameEndRequested)
            action?.Invoke();
    }

    protected virtual void OnQuestionTimeout() {
        ScheduleNextQuestion(CreateNextQuestion);
    }

    protected virtual void RefreshTimerUI() {
        if (QuestionTimerImage != null)
        {
            QuestionTimerImage.fillAmount = Mathf.Clamp01(questionTimer / Mathf.Max(0.01f, QuestionDuration));
        }

        if (GameTimerText != null)
        {
            int s = Mathf.CeilToInt( Mathf.Max(0, GameDuration - gameTimer));

            GameTimerText.text = $"{s / 60:00}:{s % 60:00}";
        }
    }

    public virtual void AddLeftScore(int points) {
        if (!IsGameRunning)
            return;

        leftScore = (int)Math.Min( int.MaxValue, Math.Max(0L, (long)leftScore + points));

        RefreshLeftScoreDisplay(true);
        OnBattleScoreChanged(leftScore, rightScore);
    }

    public virtual void AddRightScore(int points) {
        if (!IsGameRunning)
            return;

        rightScore = (int)Math.Min( int.MaxValue, Math.Max(0L, (long)rightScore + points));

        RefreshRightScoreDisplay(true);
        OnBattleScoreChanged(leftScore, rightScore);
    }

    public void SetBattleScores(int left, int right) {
        leftScore = Mathf.Max(0, left);
        rightScore = Mathf.Max(0, right);

        RefreshLeftScoreDisplay(IsGameRunning);
        RefreshRightScoreDisplay(IsGameRunning);
        OnBattleScoreChanged(leftScore, rightScore);
    }

    private void ConfigureQuestionTimerImage() {
        if (QuestionTimerImage == null)
            return;

        QuestionTimerImage.type = Image.Type.Filled;
        QuestionTimerImage.fillMethod = Image.FillMethod.Horizontal;
        QuestionTimerImage.fillOrigin = (int)Image.OriginHorizontal.Left;
        QuestionTimerImage.fillAmount = 1f;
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

    public float GetRemainingTime() => Mathf.Max(0, GameDuration - gameTimer);

    protected virtual ResultType DetermineResult() {
        if (leftScore > rightScore)
            return ResultType.左边胜利;

        if (rightScore > leftScore)
            return ResultType.右边胜利;

        return ResultType.平局;
    }

    public virtual void GameEnd(ResultType result) {
        if (!IsGameRunning)
            return;

        if (pendingGameplayActions > 0)
        {
            if (!gameEndRequested)
                OnGameEndWaitingForActions();

            gameEndRequested = true;
            StopQuestionTimer();
            return;
        }

        gameEndRequested = false;
        IsGameRunning = false;
        StopQuestionTimer();

        if (nextQuestionRoutine != null)
            StopCoroutine(nextQuestionRoutine);

        nextQuestionRoutine = null;
        CleanupGame();

        if (BGM != null)
            BGM.Stop();

        PublishLScreenState(true);
        if (LScreenBuild.IsWall && EndPanel.Instance != null) EndPanel.Instance.ShowResult(result, leftScore, rightScore);
    }

    public void GameEndBattle(int left, int right) {
        SetBattleScores(left, right);
        GameEnd(DetermineResult());
    }

    public void ForceEndGame() {
        if (IsGameRunning)
            GameEnd(DetermineResult());
    }

    /// <summary>安全停止背景音乐，供 Awake 和准备流程调用。</summary>
    private void StopBGM() {
        if (BGM != null)
            BGM.Stop();
    }

    public virtual void CancelForSceneExit() {
        if (!LScreenBuild.IsWall) InvalidateReplicaPresentation();
        if (sceneExitRequested)
            return;

        sceneExitRequested = true;
        IsGameRunning = IsPreparing = false;
        readyGoStarted = false;
        pendingGameplayActions = 0;
        gameEndRequested = false;
        KillScoreTweens();

        if (preparationRoutine != null)
            StopCoroutine(preparationRoutine);

        if (nextQuestionRoutine != null)
            StopCoroutine(nextQuestionRoutine);

        preparationRoutine = null;
        nextQuestionRoutine = null;
        externalVoiceFinished = null;

        if (readyGoPanel != null)
            readyGoPanel.CancelCountdown();

        CleanupGame();
        if (!LScreenBuild.IsWall) HideLScreenReplicaPresentation();

        if (BGM != null)
            BGM.Stop();

        if (PreparationVoiceSource != null)
            PreparationVoiceSource.Stop();
    }

    protected virtual void OnDestroy() {
        if (LScreenLink.Instance != null) LScreenLink.Instance.Received -= OnLScreenMessage;
        CancelForSceneExit();
        SceneControl.UnregisterGameManagerForStartup(this);
        EventManager.RemoveListener(GenericEventEnumType.Generic, "Again", AgainCallback);
    }

    void OnValidate() {
        // 无论面板怎么改，只要长度不是2，就强制改成2
        if (PreparationVoiceClip == null || PreparationVoiceClip.Length != 2)
        {
            System.Array.Resize(ref PreparationVoiceClip, 2);
        }
    }
    private float nextNetworkSnapshot;
    private int snapshotStamp, lastStateStamp;
    private int replicaReportedRevision = int.MinValue;
    private int deferredQuestionRevision = int.MinValue;
    private bool replicaServerRunning;
    protected bool ReplicaVisualReady;
    protected bool ReplicaCanInput { get { return !LScreenBuild.IsWall && replicaPreparationInitialized && !replicaRoundClosed && IsGameRunning && replicaServerRunning && ReplicaVisualReady && SceneControl.Instance.CanPlay; } }
    public virtual int LScreenRevision { get { return 1; } }
    protected virtual Type LScreenDataType { get { return typeof(MathGameData); } }
    protected virtual LScreenGameData CaptureLScreenState() { return null; }
    protected virtual void ApplyLScreenState(LScreenGameData data) { }
    protected virtual void HandleLScreenInput(LScreenGameData data) { }
    protected virtual void HandleLScreenFeedback(LScreenGameData data) { }
    protected virtual void PrepareLScreenReplica() { ReplicaVisualReady = false; }
    protected virtual void HideLScreenReplicaPresentation() { }
    protected virtual void OnLScreenReplicaStarted() { }
    protected virtual void OnLScreenReplicaStopped() { }
    public virtual void CollectLScreenViews(System.Collections.Generic.List<Transform> wall, System.Collections.Generic.List<Transform> floor) { }

    private void TickLScreen() {
        SceneControl controller = SceneControl.Instance;
        if (controller == null || controller.RoundId <= 0 || sceneExitRequested) return;
        if (LScreenBuild.IsWall)
        {
            if (deferredQuestionRevision == LScreenRevision && IsGameRunning && controller.IsFloorReady(LScreenRevision)) StartQuestionTimer();
            if ((IsPreparing || IsGameRunning) && Time.unscaledTime >= nextNetworkSnapshot)
            {
                nextNetworkSnapshot = Time.unscaledTime + 0.1f;
                PublishLScreenState();
            }
        }
        else if (replicaPreparationInitialized && !replicaRoundClosed && ReplicaVisualReady && replicaReportedRevision != LScreenRevision && controller.CanPlay)
        {
            if (controller.ReportVisualReady(LScreenRevision)) replicaReportedRevision = LScreenRevision;
        }
    }

    protected void PublishLScreenState(bool reliable = false) {
        SceneControl controller = SceneControl.Instance;
        if (!LScreenBuild.IsWall || controller == null || controller.RoundId <= 0 || !controller.CanPlay) return;
        LScreenGameData data = CaptureLScreenState();
        if (data == null) return;
        data.Revision = LScreenRevision;
        data.LeftScore = leftScore;
        data.RightScore = rightScore;
        data.Running = IsGameRunning;
        data.Preparing = IsPreparing;
        data.Remaining = GetRemainingTime();
        data.QuestionRemaining = questionTimer;
        data.TimerRunning = questionTimerRunning;
        LScreenLink.Instance.Send("State:" + GetType().Name, controller.FlowId, controller.RoundId, data, reliable, 0d, ++snapshotStamp);
    }

    protected void SubmitLScreenInput(LScreenGameData data) {
        if (!ReplicaCanInput) return;
        SceneControl controller = SceneControl.Instance;
        LScreenLink.Instance.Send("Input:" + GetType().Name, controller.FlowId, controller.RoundId, data);
    }

    protected void SendLScreenFeedback(LScreenGameData data) {
        SceneControl controller = SceneControl.Instance;
        LScreenLink.Instance.Send("Feedback:" + GetType().Name, controller.FlowId, controller.RoundId, data);
    }

    private void OnLScreenMessage(LScreenFrame frame) {
        SceneControl controller = SceneControl.Instance;
        if (controller == null || sceneExitRequested || controller.IsLoading || frame.Flow != controller.FlowId || frame.Round != controller.RoundId || frame.Round <= 0) return;
        string suffix = ":" + GetType().Name;
        if (frame.Kind != "State" + suffix && frame.Kind != "Input" + suffix && frame.Kind != "Feedback" + suffix) return;
        LScreenGameData data;
        try { data = Newtonsoft.Json.JsonConvert.DeserializeObject(frame.Json, LScreenDataType) as LScreenGameData; }
        catch (Exception exception) { Debug.LogWarning("L幕玩法消息解析失败：" + exception.Message); return; }
        if (data == null) return;
        if (LScreenBuild.IsWall)
        {
            if (frame.Kind == "Input" + suffix && IsGameRunning && controller.CanPlay) HandleLScreenInput(data);
            return;
        }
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
        if (!LScreenBuild.IsWall) ResetReplicaSynchronization();
        if (preparationRoutine != null) StopCoroutine(preparationRoutine);
        if (nextQuestionRoutine != null) StopCoroutine(nextQuestionRoutine);
        preparationRoutine = nextQuestionRoutine = null;
        if (readyGoPanel != null) readyGoPanel.CancelCountdown();
        if (PreparationVoiceSource != null) PreparationVoiceSource.Stop();
        StopBGM();
        CleanupGame();
        if (!LScreenBuild.IsWall) HideLScreenReplicaPresentation();
        IsGameRunning = IsPreparing = false;
        readyGoStarted = false;
        startupOwnedBySceneControl = false;
        sceneExitRequested = false;
        deferredQuestionRevision = int.MinValue;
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
        return !LScreenBuild.IsWall && !sceneExitRequested && replicaPreparationInitialized && !replicaRoundClosed && generation == replicaPresentationGeneration;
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
        questionTimer = data.QuestionRemaining;
        questionTimerRunning = data.TimerRunning;
        leftScore = data.LeftScore;
        rightScore = data.RightScore;
        ApplyLScreenState(data);
    }

    private void StopReplicaRound(LScreenGameData data) {
        replicaRoundClosed = true;
        replicaServerRunning = false;
        IsGameRunning = IsPreparing = false;
        questionTimer = data.QuestionRemaining;
        questionTimerRunning = false;
        leftScore = data.LeftScore;
        rightScore = data.RightScore;
        InvalidateReplicaPresentation();
        // 结算快照的版本可能已变化：只锁输入，不再进入各玩法的建题/入场分支。
        OnLScreenReplicaStopped();
    }

    // 首题与后续真实新题均播放入场；同题快照去重仍由原同步流程负责。
    protected bool BeginLScreenReplicaQuestionPresentation() { return true; }

}