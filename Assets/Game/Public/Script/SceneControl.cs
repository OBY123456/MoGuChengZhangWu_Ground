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

    public string HomeSceneName = "待机页";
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
    public bool CanPlay { get { return LScreenLink.Instance != null && LScreenLink.Instance.Connected; } }

    private bool loading, returningHome, localReady, sceneReady;
    private bool activationScheduled, prepareScheduled, startScheduled;
    private bool transitionReadySent, sceneReadySent;
    private double activationAt, prepareAt, startAt;
    private int transitionVersion;
    private AsyncOperation operation;
    private LScreenLoadData destination;
    private Coroutine transition;
    private BaseGameManager activeManager;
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
        }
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

    public bool TryReturnHome() {
        if (CanPlay) LScreenLink.Instance.Send("HomeRequest", FlowId, RoundId);
        return false;
    }

    public void LoadScene(string sceneName) { LoadGameScene(sceneName); }
    public void LoadGameScene(string sceneName) { if (sceneName == HomeSceneName) TryReturnHome(); }
    public void Back() { TryReturnHome(); }

    private void OnMessage(LScreenFrame frame) {
        if (frame.Kind == "Load")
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
        if (frame.Flow != FlowId) return;
        if (frame.Kind == "Activate") { activationAt = frame.At; activationScheduled = true; }
        if (frame.Kind == "Prepare")
        {
            if (frame.Round <= RoundId) return;
            if (activeManager != null) activeManager.ResetForLScreenReplay();
            RoundId = frame.Round;
            prepareAt = frame.At;
            prepareScheduled = true;
        }
        if (frame.Kind == "Start" && frame.Round == RoundId) { startAt = frame.At; startScheduled = true; }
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
        localReady = sceneReady = false;
        transitionReadySent = sceneReadySent = false;
        activationScheduled = prepareScheduled = startScheduled = false;
        if (activeManager != null) activeManager.CancelForSceneExit();
        LoadingVoiceSource.Stop();
        if (pageTween != null) pageTween.Kill();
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
            ApplyLoadingContent(CurrentGameData);
            SetLoadingPageVisible(true);
            if (Myself != null) Myself.alpha = 1f;
            pageTween = DOVirtual.Float(0f, 1f, 2f, SetLoadingProgress).SetEase(Ease.InOutSine).SetUpdate(true);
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
            bool visual = data.Home || ((pageTween == null || !pageTween.IsActive() || pageTween.IsComplete()) && !LoadingVoiceSource.isPlaying);
            if (loaded && visual && LScreenLink.Instance.ClockReady) break;
            yield return null;
        }
        if (version != transitionVersion) yield break;
        localReady = true;
        transitionReadySent = LScreenLink.Instance.Send("TransitionReady", FlowId, RoundId);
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
            if (Myself != null)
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
        if (!data.Home) sceneReadySent = LScreenLink.Instance.Send("SceneReady", FlowId, RoundId);
    }

    private void Update() {
        if (!CanPlay) return;
        if (localReady && !activationScheduled && !transitionReadySent) transitionReadySent = LScreenLink.Instance.Send("TransitionReady", FlowId, RoundId);
        if (sceneReady && destination != null && !destination.Home && RoundId == 0 && !sceneReadySent) sceneReadySent = LScreenLink.Instance.Send("SceneReady", FlowId, RoundId);
        if (prepareScheduled && LScreenLink.Instance.WallTime >= prepareAt && activeManager != null && !loading)
        {
            prepareScheduled = false;
            activeManager.BeginReadyGoFromSceneControl();
        }
        if (startScheduled && LScreenLink.Instance.WallTime >= startAt && activeManager != null && !loading)
        {
            startScheduled = false;
            activeManager.BeginActualGame();
        }
    }

    public bool ReportVisualReady(int revision) {
        return CanPlay && LScreenLink.Instance.Send("VisualReady", FlowId, RoundId, revision);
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

    private void SetLoadingProgress(float value) {
        if (LoadingTimerImage != null) LoadingTimerImage.fillAmount = value;
        if (LoadingNumber != null) LoadingNumber.text = Mathf.FloorToInt(value * 100f) + "%";
    }

    private void SetLoadingPageVisible(bool visible) {
        if (Myself == null) return;
        if (!Myself.gameObject.activeSelf) Myself.gameObject.SetActive(true);
        Myself.alpha = visible ? 1f : 0f;
        Myself.interactable = false;
        Myself.blocksRaycasts = visible;
    }

    private bool CanLoadScene(string sceneName) {
        bool valid = !string.IsNullOrWhiteSpace(sceneName) && Application.CanStreamedLevelBeLoaded(sceneName);
        if (!valid) Debug.LogError("场景未加入 Build Settings：" + sceneName);
        return valid;
    }

    private void OnDestroy() {
        if (instance != this) return;
        if (LScreenLink.Instance != null) { LScreenLink.Instance.Received -= OnMessage; }
        if (pageTween != null) pageTween.Kill();
        instance = null;
    }
}
