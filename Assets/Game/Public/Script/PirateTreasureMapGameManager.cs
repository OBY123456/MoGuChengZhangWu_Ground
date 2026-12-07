using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;
using Lean.Pool;

[System.Serializable]
public class JigsawQuestionData
{
    [Tooltip("中心挖空的题目图片")]
    public Sprite QuestionSprite;

    [Tooltip("四张碎片答案，固定使用下标 0、1、2、3")]
    public Sprite[] Answers = new Sprite[4];

    [Tooltip("正确答案下标，从 0 开始，例如第二张填 1")]
    public int Answer;
}

/// <summary>地面拼图：显示同步碎片与角度，回传换件、旋转和安装操作。</summary>
public class PirateTreasureMapGameManager : BaseGameManager
{
    [Header("题目数据")]
    public JigsawQuestionData[] jigsawQuestionDatas;
    public Image QuestionImage;

    [Tooltip("0 左边，1 右边；位置尺寸由场景里的 Image 决定")]
    public Image[] AnswerImage = new Image[2];

    [Header("操作按钮：换件、旋转、安装")]
    public TouchUIButton[] LeftBtn = new TouchUIButton[3];
    public TouchUIButton[] RightBtn = new TouchUIButton[3];

    [Header("缩放回弹动画")]
    [Min(0.01f)] public float QuestionAppearDuration = 0.85f;
    [Min(0.01f)] public float AnswerAppearDuration = 0.7f;
    [Min(0.01f)] public float AnswerSwitchDuration = 0.45f;
    [Min(0.01f)] public float AnswerRotateDuration = 0.22f;
    [Range(0.1f, 1f)] public float AppearStartScale = 0.6f;
    [Min(1f)] public float BackOvershoot = 1.5f;
    [Range(1f, 1.3f)] public float BouncePeakScale = 1.12f;

    [Header("首次出现：答案与按钮由左到右交错弹出")]
    [Min(0.01f)] public float ButtonAppearDuration = 0.55f;
    [Min(0.01f)] public float WaveStaggerInterval = 0.13f;
    [Range(0f, 0.9f)] public float WaveStartRatio = 0.45f;

    [Header("安装答案：飞向题目中心")]
    [Min(0.1f)] public float InstallFlyDuration = 0.65f;
    [Range(1f, 1.5f)] public float InstallFlyPeakScale = 1.15f;

    // 固定 10 分，避免 Unity 场景继续读取旧字段中序列化的 1 分。

    private readonly int[] answerIndices = new int[2];
    private readonly int[] answerAngles = new int[2];
    private readonly bool[] sideSolved = new bool[2];

    private readonly Tween[] sideTweens = new Tween[2];

    private readonly Vector3[] answerScales = new Vector3[2];
    private readonly Vector3[,] buttonScales = new Vector3[2, 3];
    private readonly List<EntranceItem> entranceItems = new List<EntranceItem>(8);

    private struct EntranceItem
    {
        public Transform Target;
        public Vector3 FinalScale;
        public Image Answer;
        public float ScreenX;
        public int Order;
    }

    private int questionIndex = -1;
    private bool inputEnabled, buttonsBound;
    private bool scalesCached;

    private Vector3 questionScale = Vector3.one;
    private Sequence entranceSequence;

    protected override void Awake() {
        base.Awake();
        CacheImageScales();
        BindButtons();
        DisableAllButtons();
        HideLScreenReplicaPresentation();
    }

    protected override void Start() {
        base.Start();
    }

    private Sequence CreateBounceTween(Transform target, Vector3 finalScale, float duration) {
        Sequence bounce = DOTween.Sequence();
        Vector3 peakScale = finalScale * Mathf.Max(1.08f, BouncePeakScale);
        bounce.Append(target.DOScale(peakScale, duration * 0.72f).SetEase(Ease.InOutSine));
        bounce.Append(target.DOScale(finalScale, duration * 0.28f).SetEase(Ease.OutBack, BackOvershoot));
        return bounce;
    }

    private void SetIntroButtonsScaleZero() {
        for (int side = 0; side < 2; side++)
        {
            for (int action = 0; action < 3; action++)
            {
                TouchUIButton button = GetButton(side, action);
                if (button != null) button.transform.localScale = Vector3.zero;
            }
        }
    }

    private void RestoreButtonScales() {
        for (int side = 0; side < 2; side++)
        {
            for (int action = 0; action < 3; action++)
            {
                TouchUIButton button = GetButton(side, action);
                if (button != null) button.transform.localScale = buttonScales[side, action];
            }
        }
    }

    private bool IsValidQuestion(int index) {
        JigsawQuestionData data = jigsawQuestionDatas[index];
        if (data == null) return false;
        if (data.Answers == null || data.Answers.Length < 4) return false;
        for (int i = 0; i < 4; i++)
        {
            if (data.Answers[i] == null) return false;
        }
        return true;
    }

    private static Vector3 GetEuler(int angle) {
        return new Vector3(0f, 0f, -angle);
    }

    private Image GetAnswerImage(int side) {
        if (AnswerImage == null || side >= AnswerImage.Length) return null;
        return AnswerImage[side];
    }

    private Transform GetAnswerRotationRoot(int side) {
        Image answerImage = GetAnswerImage(side);
        if (answerImage == null) return null;
        return answerImage.transform.parent;
    }

    private void SetAnswerRotation(int side, int angle) {
        Image answerImage = GetAnswerImage(side);
        if (answerImage == null) return;
        Transform root = GetAnswerRotationRoot(side);
        if (root == null)
        {
            Debug.LogError("藏宝图：答案 Image 缺少独立父物体，无法旋转。", this);
            return;
        }
        answerImage.rectTransform.localEulerAngles = Vector3.zero;
        root.localEulerAngles = GetEuler(angle);
    }

    private TouchUIButton GetButton(int side, int action) {
        TouchUIButton[] buttons = side == 0 ? LeftBtn : RightBtn;
        return buttons != null && action < buttons.Length ? buttons[action] : null;
    }

    private void ChangeAnswer(int side) { SubmitPuzzleAction(side, 0); }

    private void RotateAnswer(int side) { SubmitPuzzleAction(side, 1); }

    private void InstallAnswer(int side) { SubmitPuzzleAction(side, 2); }

    private static Camera GetUiCamera(Image image) {
        Canvas canvas = image != null ? image.canvas : null;
        if (canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay) return null;
        return canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
    }

    private static Vector2 GetUiScreenPosition(Image image) {
        if (image == null) return Vector2.zero;
        RectTransform rect = image.rectTransform;
        return RectTransformUtility.WorldToScreenPoint(GetUiCamera(image), rect.TransformPoint(rect.rect.center));
    }

    private void DisableAllButtons() {
        for (int side = 0; side < 2; side++)
        {
            for (int action = 0; action < 3; action++)
            {
                TouchUIButton button = GetButton(side, action);
                if (button != null) button.interactable = false;
            }
        }
    }

    private void CacheImageScales() {
        if (scalesCached) return;
        if (QuestionImage != null) questionScale = QuestionImage.rectTransform.localScale;
        for (int side = 0; side < 2; side++)
        {
            Transform answerRoot = GetAnswerRotationRoot(side);
            answerScales[side] = answerRoot != null ? answerRoot.localScale : Vector3.one;
            for (int action = 0; action < 3; action++)
            {
                TouchUIButton button = GetButton(side, action);
                Vector3 original = button != null ? button.transform.localScale : Vector3.one;
                buttonScales[side, action] = original == Vector3.zero ? Vector3.one : original;
            }
        }
        scalesCached = true;
    }

    private void RestoreAnswerScales() {
        for (int side = 0; side < 2; side++)
        {
            Transform answerRoot = GetAnswerRotationRoot(side);
            if (answerRoot != null) answerRoot.localScale = answerScales[side];
        }
    }

    private void BindButtons() {
        if (buttonsBound) return;
        AddButtonListener(0, 0, OnLeftChange);
        AddButtonListener(0, 1, OnLeftRotate);
        AddButtonListener(0, 2, OnLeftInstall);
        AddButtonListener(1, 0, OnRightChange);
        AddButtonListener(1, 1, OnRightRotate);
        AddButtonListener(1, 2, OnRightInstall);
        buttonsBound = true;
    }

    private void AddButtonListener(int side, int action, UnityEngine.Events.UnityAction callback) {
        TouchUIButton button = GetButton(side, action);
        if (button != null) button.AddListener(callback);
    }

    private void RemoveButtonListener(int side, int action, UnityEngine.Events.UnityAction callback) {
        TouchUIButton button = GetButton(side, action);
        if (button != null) button.RemoveListener(callback);
    }

    private void UnbindButtons() {
        if (!buttonsBound) return;
        RemoveButtonListener(0, 0, OnLeftChange);
        RemoveButtonListener(0, 1, OnLeftRotate);
        RemoveButtonListener(0, 2, OnLeftInstall);
        RemoveButtonListener(1, 0, OnRightChange);
        RemoveButtonListener(1, 1, OnRightRotate);
        RemoveButtonListener(1, 2, OnRightInstall);
        buttonsBound = false;
    }

    private void OnLeftChange() { ChangeAnswer(0); }
    private void OnLeftRotate() { RotateAnswer(0); }
    private void OnLeftInstall() { InstallAnswer(0); }
    private void OnRightChange() { ChangeAnswer(1); }
    private void OnRightRotate() { RotateAnswer(1); }
    private void OnRightInstall() { InstallAnswer(1); }

    private void KillPuzzleTweens() {
        if (entranceSequence != null) entranceSequence.Kill(false);
        entranceSequence = null;
        for (int side = 0; side < 2; side++)
        {
            if (sideTweens[side] != null) sideTweens[side].Kill(false);
            sideTweens[side] = null;
        }
        RestoreAnswerScales();
    }

    protected override void CleanupGame() {
        KillPuzzleTweens();
        RestoreButtonScales();
        DisableAllButtons();
    }

    protected override void OnDestroy() {
        UnbindButtons();
        base.OnDestroy();
    }
    private int networkRevision;
    private readonly bool[] replicaAllowed = new bool[2];
    public override int LScreenRevision { get { return networkRevision; } }
    protected override System.Type LScreenDataType { get { return typeof(PuzzleGameData); } }

    protected override void PrepareLScreenReplica() {
        CleanupGame();
        networkRevision = -1;
        questionIndex = -1;
        HideLScreenReplicaPresentation();
    }

    protected override void ApplyLScreenState(LScreenGameData value) {
        PuzzleGameData data = (PuzzleGameData)value;
        if (!IsValidReplicaQuestion(data)) return;
        bool changed = networkRevision != data.Revision;
        if (changed)
        {
            bool animate = BeginLScreenReplicaQuestionPresentation();
            CleanupGame();
            networkRevision = data.Revision;
            questionIndex = data.QuestionIndex;
            ReplicaVisualReady = !animate;
            Sequence sequence = animate ? DOTween.Sequence().SetUpdate(true).Pause() : null;
            entranceSequence = sequence;
            entranceItems.Clear();
            // 先恢复最终尺寸以测量真实屏幕位置，再统一从零缩放入场。
            for (int side = 0; side < 2; side++)
            {
                Image image = GetAnswerImage(side);
                answerIndices[side] = data.AnswerIndices[side];
                answerAngles[side] = data.AnswerAngles[side];
                image.sprite = jigsawQuestionDatas[questionIndex].Answers[answerIndices[side]];
                image.enabled = true;
                SetAnswerRotation(side, answerAngles[side]);
                Transform root = GetAnswerRotationRoot(side);
                root.localScale = answerScales[side];
                entranceItems.Add(new EntranceItem { Target = root, FinalScale = answerScales[side], Answer = image, Order = side == 0 ? 3 : 4 });
                for (int action = 0; action < 3; action++)
                {
                    Transform button = GetButton(side, action).transform;
                    button.localScale = buttonScales[side, action];
                    entranceItems.Add(new EntranceItem { Target = button, FinalScale = buttonScales[side, action], Order = side == 0 ? action : 7 - action });
                }
            }
            Canvas.ForceUpdateCanvases();
            for (int i = 0; i < entranceItems.Count; i++)
            {
                EntranceItem item = entranceItems[i];
                item.ScreenX = GetReplicaEntranceScreenX(item.Answer != null ? item.Answer.transform : item.Target);
                entranceItems[i] = item;
            }
            entranceItems.Sort((a, b) => a.ScreenX != b.ScreenX ? a.ScreenX.CompareTo(b.ScreenX) : a.Order.CompareTo(b.Order));
            float stagger = Mathf.Max(0f, WaveStaggerInterval);
            for (int i = 0; i < entranceItems.Count; i++)
            {
                EntranceItem item = entranceItems[i];
                item.Target.localScale = animate ? Vector3.zero : item.FinalScale;
                float duration = Mathf.Max(0.01f, item.Answer != null ? AnswerAppearDuration : ButtonAppearDuration);
                if (animate) sequence.Insert(i * stagger, CreateBounceTween(item.Target, item.FinalScale, duration));
            }
            if (animate)
            {
                int generation = ReplicaPresentationGeneration;
                int expectedRevision = LScreenRevision;
                sequence.OnComplete(() => { if (!IsReplicaPresentationCurrent(generation) || LScreenRevision != expectedRevision) return; entranceSequence = null; ReplicaVisualReady = true; RefreshLScreenReplicaButtons(); });
                sequence.Play();
            }
        }
        for (int side = 0; side < 2; side++)
        {
            replicaAllowed[side] = data.Enabled[side];
            sideSolved[side] = data.Solved[side];
            if (!changed && (answerIndices[side] != data.AnswerIndices[side] || answerAngles[side] != data.AnswerAngles[side]))
            {
                bool differentPiece = answerIndices[side] != data.AnswerIndices[side];
                answerIndices[side] = data.AnswerIndices[side];
                int previous = answerAngles[side];
                answerAngles[side] = data.AnswerAngles[side];
                Image image = GetAnswerImage(side);
                image.sprite = jigsawQuestionDatas[questionIndex].Answers[answerIndices[side]];
                Transform root = GetAnswerRotationRoot(side);
                if (sideTweens[side] != null) sideTweens[side].Kill();
                if (differentPiece)
                {
                    SetAnswerRotation(side, answerAngles[side]);
                    root.localScale = answerScales[side] * AppearStartScale;
                    int captured = side;
                    sideTweens[side] = CreateBounceTween(root, answerScales[side], AnswerSwitchDuration).OnComplete(() => { sideTweens[captured] = null; RefreshLScreenReplicaButtons(); });
                }
                else
                {
                    int next = answerAngles[side] == 0 && previous == 270 ? 360 : answerAngles[side];
                    int captured = side;
                    sideTweens[side] = root.DOLocalRotate(GetEuler(next), AnswerRotateDuration, RotateMode.FastBeyond360).OnComplete(() => { sideTweens[captured] = null; SetAnswerRotation(captured, answerAngles[captured]); RefreshLScreenReplicaButtons(); });
                }
            }
        }
        RefreshLScreenReplicaButtons();
    }

    private bool IsValidReplicaQuestion(PuzzleGameData data) {
        if (data.QuestionIndex < 0 || jigsawQuestionDatas == null || data.QuestionIndex >= jigsawQuestionDatas.Length || !IsValidQuestion(data.QuestionIndex)) return false;
        if (data.AnswerIndices == null || data.AnswerAngles == null || data.Enabled == null || data.Solved == null || data.AnswerIndices.Length != 2 || data.AnswerAngles.Length != 2 || data.Enabled.Length != 2 || data.Solved.Length != 2) return false;
        return data.AnswerIndices[0] >= 0 && data.AnswerIndices[0] < 4 && data.AnswerIndices[1] >= 0 && data.AnswerIndices[1] < 4;
    }

    private void RefreshLScreenReplicaButtons() {
        for (int side = 0; side < 2; side++) for (int action = 0; action < 3; action++) GetButton(side, action).interactable = ReplicaCanInput && replicaAllowed[side] && !sideSolved[side] && sideTweens[side] == null;
    }

    private void SubmitPuzzleAction(int side, int action) {
        if (!ReplicaCanInput || side < 0 || side > 1 || !replicaAllowed[side] || sideSolved[side] || sideTweens[side] != null) return;
        SubmitLScreenInput(new PuzzleGameData { Revision = networkRevision, Side = side, Index = action });
    }

    protected override void OnLScreenReplicaStarted() { RefreshLScreenReplicaButtons(); }

    protected override void HandleLScreenFeedback(LScreenGameData data) {
        if (data.Revision != networkRevision || data.Side < 0 || data.Side > 1) return;
        PlayAnswerEffect(data.Correct, GetUiScreenPosition(GetAnswerImage(data.Side)));
    }

    public override void CollectLScreenViews(List<Transform> wall, List<Transform> floor) {
        LScreenView.Add(wall, QuestionImage);
        foreach (Image image in AnswerImage) LScreenView.Add(floor, image != null ? image.transform.parent : null);
        foreach (TouchUIButton button in LeftBtn) LScreenView.Add(floor, button);
        foreach (TouchUIButton button in RightBtn) LScreenView.Add(floor, button);
    }

    private static float GetReplicaEntranceScreenX(Transform target) {
        RectTransform rect = target as RectTransform;
        Canvas canvas = target.GetComponentInParent<Canvas>();
        Canvas root = canvas != null ? canvas.rootCanvas : null;
        Camera camera = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera != null ? root.worldCamera : Camera.main;
        Vector3 center = rect != null ? rect.TransformPoint(rect.rect.center) : target.position;
        return RectTransformUtility.WorldToScreenPoint(camera, center).x;
    }

    protected override void OnLScreenReplicaStopped() {
        inputEnabled = false;
        DisableAllButtons();
        if (entranceSequence != null) entranceSequence.Kill(false);
        entranceSequence = null;
        for (int side = 0; side < 2; side++) { if (sideTweens[side] != null) sideTweens[side].Kill(false); sideTweens[side] = null; }
    }

    protected override void HideLScreenReplicaPresentation() {
        ReplicaVisualReady = false;
        DisableAllButtons();
        SetIntroButtonsScaleZero();
        for (int side = 0; side < 2; side++) { Transform root = GetAnswerRotationRoot(side); if (root != null) root.localScale = Vector3.zero; }
    }

}
