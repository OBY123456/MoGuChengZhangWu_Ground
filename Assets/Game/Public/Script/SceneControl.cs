using System;
using System.Collections;
using System.Collections.Generic;
using Coffee.UIEffects;
using DG.Tweening;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using LanguageSetting;

[Serializable]
public class SceneData
{
    public string GameName;
    public string[] SceneName = new string[5];
    public Sprite BG;
    public Sprite[] Logo = new Sprite[2];
    public string loadingPrompt;
    [Tooltip("墙面二级地图在 Resources 中的路径；留空使用 GameName。")]
    public string LevelMapPath;
    [Tooltip("仅地面加载页播放，0中文、1英文；每关过场都会等待播放结束。")]
    public AudioClip[] LoadingVoiceClip = new AudioClip[2];
}

[DefaultExecutionOrder(-8000)]
public class SceneControl : MonoBehaviour
{
    private static SceneControl instance;
    public static SceneControl Instance
    {
        get
        {
            if (instance != null) return instance;
            SceneControl existing = FindObjectOfType<SceneControl>();
            if (existing != null) return existing;
            GameObject prefab = Resources.Load<GameObject>("加载页面");
            if (prefab == null || prefab.GetComponent<SceneControl>() == null) { Debug.LogError("Resources/加载页面 必须包含 SceneControl。"); return null; }
            GameObject go = Instantiate(prefab);
            go.name = "加载页面";
            go.SetActive(true);
            return go.GetComponent<SceneControl>();
        }
    }

    public string HomeSceneName = "选择页";
    public List<SceneData> SceneDatas = new List<SceneData>();
    public Image LoadingTimerImage;
    public Text LoadingNumber, LoadingPromptText;
    public Image LogoImage, BackgroundImage;
    public CanvasGroup Myself;
    [Min(0f)] public float FadeDuration = 0.25f;
    public CanvasGroup[] HideObj;
    public UITransitionEffect BGHideEffct;
    public AudioSource LoadingVoiceSource;

    public bool IsLoading { get { return loading; } }
    public static bool IsReturningHome { get { return instance != null && instance.returningHome; } }
    public static bool IsTransitionInProgress { get { return instance != null && instance.loading; } }
    public SceneData CurrentGameData { get; private set; }
    public int CurrentLevelIndex { get; private set; } = -1;
    public string FlowId { get; private set; } = "";
    public int RoundId { get; private set; }
    public bool FloorVisualReady { get; private set; }
    public bool CanPlay { get { return LScreenLink.Instance != null && LScreenLink.Instance.Connected; } }

    private bool loading, returningHome, localReady, remoteReady, sceneReady, remoteSceneReady;
    private bool activationScheduled, prepareScheduled, startScheduled, startRequested;
    private bool transitionReadySent, sceneReadySent;
    private double activationAt, prepareAt, startAt;
    private int transitionVersion, remoteVisualRevision = int.MinValue;
    private AsyncOperation operation;
    private LScreenLoadData destination;
    private Coroutine transition;
    private BaseGameManager activeManager;
    private GameObject mapCanvas;
    private LevelMapPanel currentMap;
    private Tween pageTween;
    private readonly Dictionary<CanvasGroup, float> originalAlphas = new Dictionary<CanvasGroup, float>();

    private void Awake() {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;
        if (transform.parent != null) transform.SetParent(null, true);
        DontDestroyOnLoad(gameObject);
        if (Myself == null) Myself = GetComponentInChildren<CanvasGroup>(true);
        foreach (AudioSource source in GetComponentsInChildren<AudioSource>(true)) { source.Stop(); source.playOnAwake = false; }
        if (LoadingVoiceSource == null) LoadingVoiceSource = gameObject.AddComponent<AudioSource>();
        LoadingVoiceSource.playOnAwake = false;
        LoadingVoiceSource.loop = false;
        if (HideObj != null) foreach (CanvasGroup group in HideObj) if (group != null && !originalAlphas.ContainsKey(group)) originalAlphas.Add(group, group.alpha);
        SetLoadingPageVisible(false);
        if (LoadingTimerImage != null)
        {
            LoadingTimerImage.type = Image.Type.Filled;
            LoadingTimerImage.fillMethod = Image.FillMethod.Horizontal;
            LoadingTimerImage.fillOrigin = (int)Image.OriginHorizontal.Left;
        }
        if (LScreenLink.Instance != null)
        {
            LScreenLink.Instance.Received += OnMessage;
            LScreenLink.Instance.PeerRestarted += OnPeerRestarted;
        }
    }

    private void Start() {
        // 单独运行某个游戏场景时也走同步过场；正常从首页启动不触发。
        if (LScreenBuild.IsWall && !loading && TryFindGameScene(SceneManager.GetActiveScene().name, out SceneData data, out int level)) StartCoroutine(StartDirectScene(data, level));
    }

    private IEnumerator StartDirectScene(SceneData data, int level) {
        while (!CanPlay) yield return null;
        if (!loading && string.IsNullOrEmpty(FlowId)) RequestLevel(data, level);
    }

    public static bool TryRegisterGameManagerForStartup(BaseGameManager manager) {
        SceneControl controller = Instance;
        if (controller == null) return false;
        controller.activeManager = manager;
        return true;
    }

    public static void UnregisterGameManagerForStartup(BaseGameManager manager) {
        if (instance != null && instance.activeManager == manager) instance.activeManager = null;
    }

    public bool TryLoadFirstGameScene(string gameName) {
        if (!LScreenBuild.IsWall || loading || !CanPlay) return false;
        SceneData found = SceneDatas.Find(data => data != null && data.GameName == gameName);
        return found != null && RequestLevel(found, 0);
    }

    public bool TryLoadNextGameScene() {
        if (!LScreenBuild.IsWall || loading || !CanPlay || CurrentGameData == null) return false;
        int next = CurrentLevelIndex + 1;
        while (next < CurrentGameData.SceneName.Length && string.IsNullOrWhiteSpace(CurrentGameData.SceneName[next])) next++;
        return next >= CurrentGameData.SceneName.Length ? TryReturnHome() : RequestLevel(CurrentGameData, next);
    }

    private bool RequestLevel(SceneData game, int level) {
        if (game == null || game.SceneName == null || level < 0 || level >= game.SceneName.Length) return false;
        string sceneName = game.SceneName[level];
        string mapPath = string.IsNullOrWhiteSpace(game.LevelMapPath) ? game.GameName : game.LevelMapPath;
        if (!CanLoadScene(sceneName) || Resources.Load<GameObject>(mapPath) == null) { Debug.LogError("请检查关卡场景和二级地图 Resources 路径：" + mapPath); return false; }
        string flow = Guid.NewGuid().ToString("N");
        LScreenLoadData data = new LScreenLoadData { GameName = game.GameName, SceneName = sceneName, MapPath = mapPath, Level = level };
        if (!LScreenLink.Instance.Send("Load", flow, 0, data)) return false;
        BeginTransition(flow, data);
        return true;
    }

    public bool TryReturnHome() {
        if (!LScreenBuild.IsWall) { if (CanPlay) LScreenLink.Instance.Send("HomeRequest", FlowId, RoundId); return false; }
        if (returningHome) return true;
        if (!CanPlay || !CanLoadScene(HomeSceneName)) return false;
        string flow = Guid.NewGuid().ToString("N");
        LScreenLoadData data = new LScreenLoadData { Home = true, SceneName = HomeSceneName, Level = -1 };
        if (!LScreenLink.Instance.Send("Load", flow, 0, data)) return false;
        BeginTransition(flow, data);
        return true;
    }

    public void LoadScene(string sceneName) { LoadGameScene(sceneName); }
    public void LoadGameScene(string sceneName) {
        if (sceneName == HomeSceneName) { TryReturnHome(); return; }
        if (LScreenBuild.IsWall && !loading && CanPlay && TryFindGameScene(sceneName, out SceneData game, out int level)) RequestLevel(game, level);
    }
    public void Back() { TryReturnHome(); }

    private void OnPeerRestarted() {
        // 对端进程重启后放弃旧题，双方重新回到首页，避免旧输入污染新局。
        if (LScreenBuild.IsWall) { returningHome = false; TryReturnHome(); }
    }

    private void OnMessage(LScreenFrame frame) {
        if (frame.Kind == "Load" && !LScreenBuild.IsWall)
        {
            LScreenLoadData data = LScreenLink.Decode<LScreenLoadData>(frame.Json);
            if (data == null || frame.Flow == FlowId) return;
            string localScene = data.Home ? HomeSceneName : data.SceneName;
            if (!CanLoadScene(localScene)) { Debug.LogError("地面缺少对应场景：" + localScene); return; }
            if (!data.Home && SceneDatas.Find(item => item != null && item.GameName == data.GameName) == null) { Debug.LogError("地面 SceneDatas 缺少主题：" + data.GameName); return; }
            data.SceneName = localScene;
            BeginTransition(frame.Flow, data);
            return;
        }
        if (frame.Kind == "HomeRequest" && LScreenBuild.IsWall && frame.Flow == FlowId && frame.Round == RoundId) { TryReturnHome(); return; }
        if (frame.Flow != FlowId) return;
        if (frame.Kind == "TransitionReady" && LScreenBuild.IsWall) remoteReady = true;
        if (frame.Kind == "Activate" && !LScreenBuild.IsWall) { activationAt = frame.At; activationScheduled = true; }
        if (frame.Kind == "SceneReady" && LScreenBuild.IsWall) remoteSceneReady = true;
        if (frame.Kind == "Prepare" && !LScreenBuild.IsWall)
        {
            if (frame.Round <= RoundId) return;
            if (activeManager != null) activeManager.ResetForLScreenReplay();
            RoundId = frame.Round;
            prepareAt = frame.At;
            prepareScheduled = true;
            FloorVisualReady = false;
        }
        if (frame.Kind == "VisualReady" && LScreenBuild.IsWall && frame.Round == RoundId)
        {
            remoteVisualRevision = LScreenLink.Decode<int>(frame.Json);
            FloorVisualReady = true;
        }
        if (frame.Kind == "Start" && !LScreenBuild.IsWall && frame.Round == RoundId) { startAt = frame.At; startScheduled = true; }
    }

    private void BeginTransition(string flow, LScreenLoadData data) {
        transitionVersion++;
        if (transition != null) StopCoroutine(transition);
        if (operation != null && !operation.isDone)
        {
            // Unity 不支持取消异步加载；先放行旧任务，随后顺序加载新目标。
            operation.allowSceneActivation = true;
        }
        FlowId = flow;
        RoundId = 0;
        destination = data;
        loading = true;
        returningHome = data.Home;
        localReady = remoteReady = sceneReady = remoteSceneReady = false;
        transitionReadySent = sceneReadySent = false;
        activationScheduled = prepareScheduled = startScheduled = startRequested = false;
        FloorVisualReady = false;
        remoteVisualRevision = int.MinValue;
        if (activeManager != null) activeManager.CancelForSceneExit();
        EndPanel.CancelForSceneExit();
        LoadingVoiceSource.Stop();
        if (pageTween != null) pageTween.Kill();
        DestroyMap();
        SetLoadingPageVisible(false);
        transition = StartCoroutine(Transition(data, transitionVersion));
    }

    private IEnumerator Transition(LScreenLoadData data, int version) {
        AsyncOperation previous = operation;
        if (previous != null && !previous.isDone) yield return previous;
        if (version != transitionVersion) yield break;
        CurrentGameData = data.Home ? null : SceneDatas.Find(item => item != null && item.GameName == data.GameName);
        CurrentLevelIndex = data.Level;
        if (!data.Home)
        {
            if (LScreenBuild.IsWall)
            {
                if (!CreateMap(data)) yield break;
            }
            else
            {
                ApplyLoadingContent(CurrentGameData);
                SetLoadingPageVisible(true);
                if (Myself != null) Myself.alpha = 1f;
                PlayLoadingVoice(CurrentGameData);
                pageTween = DOVirtual.Float(0f, 1f, 2f, SetLoadingProgress).SetEase(Ease.InOutSine).SetUpdate(true);
            }
        }
        if (SceneManager.GetActiveScene().name == data.SceneName)
        {
            operation = null;
        }
        else
        {
            operation = SceneManager.LoadSceneAsync(data.SceneName, LoadSceneMode.Single);
            operation.allowSceneActivation = false;
        }
        while (version == transitionVersion)
        {
            bool loaded = operation == null || operation.progress >= 0.9f;
            bool visual = data.Home || (LScreenBuild.IsWall ? currentMap != null && !currentMap.IsAnimating : (pageTween == null || !pageTween.IsActive() || pageTween.IsComplete()) && !LoadingVoiceSource.isPlaying);
            if (loaded && visual && LScreenLink.Instance.ClockReady) break;
            yield return null;
        }
        if (version != transitionVersion) yield break;
        localReady = true;
        if (!LScreenBuild.IsWall) transitionReadySent = LScreenLink.Instance.Send("TransitionReady", FlowId, RoundId);
        while (version == transitionVersion && (!activationScheduled || LScreenLink.Instance.WallTime < activationAt || !CanPlay)) yield return null;
        if (version != transitionVersion) yield break;
        if (operation != null)
        {
            operation.allowSceneActivation = true;
            yield return operation;
        }
        if (version != transitionVersion) yield break;
        operation = null;
        yield return null;
        if (activeManager != null && activeManager.WasCancelledForSceneExit) activeManager.ResetForLScreenReplay();
        if (!data.Home)
        {
            if (LScreenBuild.IsWall && currentMap != null)
            {
                bool hidden = false;
                currentMap.Hide(() => hidden = true);
                while (!hidden && version == transitionVersion) yield return null;
                DestroyMap();
            }
            else if (Myself != null)
            {
                if (BGHideEffct != null && BGHideEffct.isActiveAndEnabled)
                {
                    Sequence content = DOTween.Sequence().SetUpdate(true);
                    foreach (CanvasGroup group in originalAlphas.Keys) if (group != null && group != Myself) content.Join(group.DOFade(0f, 0.2f));
                    if (content.Duration() > 0f) yield return content.WaitForCompletion();
                    bool hidden = false;
                    BGHideEffct.Hide(() => hidden = true);
                    while (!hidden && version == transitionVersion) yield return null;
                }
                else
                {
                    pageTween = Myself.DOFade(0f, FadeDuration).SetUpdate(true);
                    yield return pageTween.WaitForCompletion();
                }
                SetLoadingPageVisible(false);
            }
        }
        if (version != transitionVersion) yield break;
        loading = false;
        returningHome = false;
        sceneReady = true;
        transition = null;
        if (!LScreenBuild.IsWall && !data.Home) sceneReadySent = LScreenLink.Instance.Send("SceneReady", FlowId, RoundId);
    }

    private void Update() {
        if (!CanPlay) return;
        if (!LScreenBuild.IsWall && localReady && !activationScheduled && !transitionReadySent) transitionReadySent = LScreenLink.Instance.Send("TransitionReady", FlowId, RoundId);
        if (!LScreenBuild.IsWall && sceneReady && destination != null && !destination.Home && RoundId == 0 && !sceneReadySent) sceneReadySent = LScreenLink.Instance.Send("SceneReady", FlowId, RoundId);
        if (LScreenBuild.IsWall && loading && localReady && remoteReady && !activationScheduled)
        {
            activationAt = LScreenLink.Instance.WallTime + 0.8d;
            if (LScreenLink.Instance.Send("Activate", FlowId, RoundId, null, true, activationAt)) activationScheduled = true;
        }
        if (LScreenBuild.IsWall && sceneReady && remoteSceneReady && destination != null && !destination.Home && RoundId == 0 && activeManager != null) SchedulePreparation();
        if (prepareScheduled && LScreenLink.Instance.WallTime >= prepareAt && activeManager != null && !loading)
        {
            prepareScheduled = false;
            activeManager.BeginReadyGoFromSceneControl();
        }
        if (LScreenBuild.IsWall && startRequested && !startScheduled) TryScheduleGameStart();
        if (startScheduled && LScreenLink.Instance.WallTime >= startAt && activeManager != null && !loading)
        {
            startScheduled = false;
            activeManager.BeginActualGame();
        }
    }

    private void SchedulePreparation() {
        int nextRound = RoundId + 1;
        double at = LScreenLink.Instance.WallTime + 0.4d;
        if (!LScreenLink.Instance.Send("Prepare", FlowId, nextRound, null, true, at)) return;
        RoundId = nextRound;
        prepareAt = at;
        prepareScheduled = true;
        FloorVisualReady = false;
        remoteVisualRevision = int.MinValue;
    }

    public void Replay() {
        if (!LScreenBuild.IsWall || loading || activeManager == null || !CanPlay) return;
        activeManager.ResetForLScreenReplay();
        SchedulePreparation();
    }

    public void ScheduleGameStart() {
        if (!LScreenBuild.IsWall) return;
        startRequested = true;
        TryScheduleGameStart();
    }

    private void TryScheduleGameStart() {
        if (!CanPlay || startScheduled || !startRequested) return;
        startAt = LScreenLink.Instance.WallTime + 0.6d;
        if (!LScreenLink.Instance.Send("Start", FlowId, RoundId, null, true, startAt)) return;
        startScheduled = true;
        startRequested = false;
    }

    public bool ReportVisualReady(int revision) {
        return !LScreenBuild.IsWall && CanPlay && LScreenLink.Instance.Send("VisualReady", FlowId, RoundId, revision);
    }

    public bool IsFloorReady(int revision) { return FloorVisualReady && remoteVisualRevision == revision; }

    private bool CreateMap(LScreenLoadData data) {
        GameObject prefab = Resources.Load<GameObject>(data.MapPath);
        if (prefab == null || prefab.GetComponent<LevelMapPanel>() == null) { Debug.LogError("二级地图根节点必须包含 LevelMapPanel：" + data.MapPath); return false; }
        mapCanvas = new GameObject("LScreenLevelMap", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        DontDestroyOnLoad(mapCanvas);
        Canvas canvas = mapCanvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30000;
        CanvasScaler scaler = mapCanvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1200f);
        scaler.matchWidthOrHeight = 0.5f;
        GameObject clone = Instantiate(prefab, mapCanvas.transform, false);
        currentMap = clone.GetComponent<LevelMapPanel>();
        clone.SetActive(true);
        currentMap.SetProgress(data.Level + 1);
        return true;
    }

    private void DestroyMap() {
        if (mapCanvas != null) Destroy(mapCanvas);
        mapCanvas = null;
        currentMap = null;
    }

    private void ApplyLoadingContent(SceneData data) {
        if (data == null) return;
        bool english = LanguageManger.Instance.GetLanguageType() == LanguageType.英文;
        if (BackgroundImage != null) BackgroundImage.sprite = data.BG;
        if (LogoImage != null && data.Logo != null && data.Logo.Length > 0) LogoImage.sprite = data.Logo[Math.Min(english ? 1 : 0, data.Logo.Length - 1)];
        if (LogoImage != null && LogoImage.sprite != null) LogoImage.SetNativeSize();
        if (LoadingPromptText != null) LoadingPromptText.text = LanguageManger.Instance.GetValue(data.loadingPrompt ?? "");
        foreach (KeyValuePair<CanvasGroup, float> item in originalAlphas) if (item.Key != null) item.Key.alpha = item.Value;
        if (BGHideEffct != null) BGHideEffct.ResetEffectFactor();
        SetLoadingProgress(0f);
    }

    private void PlayLoadingVoice(SceneData data) {
        int index = LanguageManger.Instance.GetLanguageType() == LanguageType.英文 ? 1 : 0;
        AudioClip clip = data != null && data.LoadingVoiceClip != null && index < data.LoadingVoiceClip.Length ? data.LoadingVoiceClip[index] : null;
        if (clip == null) return;
        LoadingVoiceSource.clip = clip;
        LoadingVoiceSource.Play();
    }

    private void SetLoadingProgress(float value) {
        if (LoadingTimerImage != null) LoadingTimerImage.fillAmount = value;
        if (LoadingNumber != null) LoadingNumber.text = Mathf.FloorToInt(value * 100f) + "%";
    }

    private void SetLoadingPageVisible(bool visible) {
        if (Myself == null) return;
        if (!Myself.gameObject.activeSelf) Myself.gameObject.SetActive(true);
        Myself.alpha = visible && !LScreenBuild.IsWall ? 1f : 0f;
        Myself.interactable = false;
        Myself.blocksRaycasts = visible;
    }

    private bool CanLoadScene(string sceneName) {
        bool valid = !string.IsNullOrWhiteSpace(sceneName) && Application.CanStreamedLevelBeLoaded(sceneName);
        if (!valid) Debug.LogError("场景未加入 Build Settings：" + sceneName);
        return valid;
    }

    private bool TryFindGameScene(string name, out SceneData game, out int level) {
        game = null;
        level = -1;
        foreach (SceneData data in SceneDatas)
        {
            if (data == null || data.SceneName == null) continue;
            int index = Array.IndexOf(data.SceneName, name);
            if (index < 0) continue;
            game = data;
            level = index;
            return true;
        }
        return false;
    }

    private void OnDestroy() {
        if (instance != this) return;
        if (LScreenLink.Instance != null) { LScreenLink.Instance.Received -= OnMessage; LScreenLink.Instance.PeerRestarted -= OnPeerRestarted; }
        DestroyMap();
        if (pageTween != null) pageTween.Kill();
        instance = null;
    }
}
