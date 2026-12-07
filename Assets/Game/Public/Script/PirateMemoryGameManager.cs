using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Lean.Pool;
using DG.Tweening;

/// <summary>地面记忆：显示同步数字、锁定已答对按钮并回传选择。</summary>
public class PirateMemoryGameManager : BaseGameManager
{
    [Tooltip("左右答案按钮，子物体有Text，Text显示数字范围在1~6之间，顺序可以乱，左右数字和数字顺序要相同")]
    public PirateMemoryGameButton[] LeftAnswers = new PirateMemoryGameButton[5];
    public PirateMemoryGameButton[] RightAnswers = new PirateMemoryGameButton[5];

    [Tooltip("问题格子位置，用来给QuestionPrefab创建的位置信息")]
    public RectTransform[] QuestionCells = new RectTransform[6];

    [Tooltip("题目预制体，上面有Image组件，QuestionCells的格子是在布局组件下面，你创建QuestionPrefab的时候要注意UI坐标转换")]
    public GameObject QuestionPrefab;

    [Tooltip("数字图片，数字图片的数字要对应QuestionCells的顺序，比如数字1只能出现在下标为0的格子上面")]
    public Sprite[] sprites = new Sprite[6];

    [Tooltip("创建QuestionPrefab的父物体")]
    public RectTransform QuestionParent;

    [Header("记忆阵动画和分数")]
    [Min(0.01f)] public float ButtonAppearDuration = 0.55f;
    [Min(0.01f)] public float WaveStaggerInterval = 0.13f;
    [Min(0)] public int PointsPerCorrectAnswer = 10;

    private sealed class AnswerSlot
    {
        public PirateMemoryGameButton Button;
        public RectTransform Rect;
        public Text Label;
        public Vector3 Scale;
        public UnityAction Click;
        public int Number;
    }

    private readonly AnswerSlot[][] answers = { null, null };
    private readonly List<AnswerSlot> entranceOrder = new List<AnswerSlot>(12);

    private Sequence preparationEntrance;

    private bool inputEnabled;

    protected override void Awake() {
        base.Awake();
        BindAnswers(0, LeftAnswers);
        BindAnswers(1, RightAnswers);
        HideLScreenReplicaPresentation();
    }

    protected override void Start() {
        SetAnswerInput(false);
        base.Start();
    }

    private void BindAnswers(int side, PirateMemoryGameButton[] buttons) {
        if (buttons == null) return;
        answers[side] = new AnswerSlot[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            PirateMemoryGameButton button = buttons[i];
            if (button == null) continue;
            Vector3 scale = button.transform.localScale;
            AnswerSlot slot = new AnswerSlot { Button = button, Rect = (RectTransform)button.transform, Label = button.GetComponentInChildren<Text>(true), Scale = scale == Vector3.zero ? Vector3.one : scale };
            slot.Click = () => Choose(side, slot);
            answers[side][i] = slot;
            entranceOrder.Add(slot);
            button.AddListener(slot.Click);
        }
    }

    private float InsertButtonEntrance(Sequence timeline) {
        Canvas.ForceUpdateCanvases();
        entranceOrder.Sort((a, b) => GetScreenCenter(a.Rect).x.CompareTo(GetScreenCenter(b.Rect).x));
        float duration = Mathf.Max(0.45f, ButtonAppearDuration);
        float stagger = Mathf.Clamp(WaveStaggerInterval, 0.02f, duration * 0.65f);
        for (int i = 0; i < entranceOrder.Count; i++)
        {
            AnswerSlot slot = entranceOrder[i];
            slot.Rect.localScale = Vector3.zero;
            timeline.Insert(i * stagger, CreateBounce(slot.Rect, slot.Scale, duration));
        }

        return (entranceOrder.Count - 1) * stagger + duration;
    }

    private static Sequence CreateBounce(Transform target, Vector3 scale, float duration) {
        Sequence bounce = DOTween.Sequence().SetAutoKill(true);
        bounce.Append(target.DOScale(scale * 1.12f, duration * 0.72f).SetEase(Ease.InOutSine));
        bounce.Append(target.DOScale(scale, duration * 0.28f).SetEase(Ease.OutBack, 1.5f));
        return bounce;
    }

    private static Vector2 GetScreenCenter(RectTransform rect) {
        return RectTransformUtility.WorldToScreenPoint(GetCanvasCamera(rect), rect.TransformPoint(rect.rect.center));
    }

    private static Camera GetCanvasCamera(RectTransform rect) {
        Canvas canvas = rect.GetComponentInParent<Canvas>();
        Canvas root = canvas != null ? canvas.rootCanvas : null;
        if (root == null || root.renderMode == RenderMode.ScreenSpaceOverlay) return null;
        return root.worldCamera != null ? root.worldCamera : Camera.main;
    }

    private void Choose(int side, AnswerSlot slot) {
        if (ReplicaCanInput && !slot.Button.IsCorrectLocked && (side == 0 ? replicaLeftEnabled : replicaRightEnabled)) SubmitLScreenInput(new MemoryGameData { Revision = networkRevision, Side = side, Index = System.Array.IndexOf(answers[side], slot) });
    }

    private void SetAnswerInput(bool enabled) {
        inputEnabled = enabled;
        foreach (AnswerSlot slot in entranceOrder) if (slot.Button != null) slot.Button.interactable = enabled && !slot.Button.IsCorrectLocked;
    }

    protected override void CleanupGame() {
        SetAnswerInput(false);
        Sequence entrance = preparationEntrance;
        preparationEntrance = null;
        if (entrance != null) entrance.Kill(false);
        foreach (AnswerSlot slot in entranceOrder) if (slot.Rect != null) slot.Rect.localScale = slot.Scale;
    }

    private void OnDisable() {
        CancelForSceneExit();
    }

    protected override void OnDestroy() {
        foreach (AnswerSlot slot in entranceOrder) if (slot.Button != null) slot.Button.RemoveListener(slot.Click);
        base.OnDestroy();
    }
    private int networkRevision;
    private bool replicaLeftEnabled, replicaRightEnabled;
    public override int LScreenRevision { get { return networkRevision; } }
    protected override System.Type LScreenDataType { get { return typeof(MemoryGameData); } }

    protected override void PrepareLScreenReplica() {
        CleanupGame();
        networkRevision = -1;
        HideLScreenReplicaPresentation();
    }

    protected override void ApplyLScreenState(LScreenGameData value) {
        MemoryGameData data = (MemoryGameData)value;
        if (answers[0] == null || answers[1] == null || data.Numbers == null || data.LeftLocked == null || data.RightLocked == null || data.Numbers.Length != answers[0].Length || data.LeftLocked.Length != answers[0].Length || data.RightLocked.Length != answers[1].Length) return;
        if (networkRevision != data.Revision)
        {
            bool animate = BeginLScreenReplicaQuestionPresentation();
            CleanupGame();
            networkRevision = data.Revision;
            ReplicaVisualReady = !animate;
            for (int side = 0; side < 2; side++) for (int i = 0; i < data.Numbers.Length; i++)
            {
                answers[side][i].Number = data.Numbers[i];
                answers[side][i].Label.text = data.Numbers[i].ToString();
                answers[side][i].Button.ResetForQuestion();
            }
            if (animate)
            {
                Sequence sequence = DOTween.Sequence().SetUpdate(true).Pause();
                preparationEntrance = sequence;
                InsertButtonEntrance(sequence);
                int generation = ReplicaPresentationGeneration;
                int expectedRevision = LScreenRevision;
                sequence.OnComplete(() => { if (!IsReplicaPresentationCurrent(generation) || LScreenRevision != expectedRevision) return; preparationEntrance = null; ReplicaVisualReady = true; RefreshLScreenReplicaButtons(); });
                sequence.Play();
            }
            else
            {
                foreach (AnswerSlot slot in entranceOrder) slot.Rect.localScale = slot.Scale;
            }
        }
        replicaLeftEnabled = data.LeftEnabled;
        replicaRightEnabled = data.RightEnabled;
        for (int side = 0; side < 2; side++) for (int i = 0; i < data.Numbers.Length; i++) if (side == 0 ? data.LeftLocked[i] : data.RightLocked[i]) answers[side][i].Button.LockCorrect();
        RefreshLScreenReplicaButtons();
    }

    private void RefreshLScreenReplicaButtons() {
        for (int side = 0; side < 2; side++) if (answers[side] != null) foreach (AnswerSlot slot in answers[side]) slot.Button.interactable = ReplicaCanInput && !slot.Button.IsCorrectLocked && (side == 0 ? replicaLeftEnabled : replicaRightEnabled);
    }

    protected override void OnLScreenReplicaStarted() { RefreshLScreenReplicaButtons(); }

    protected override void HandleLScreenFeedback(LScreenGameData data) {
        if (data.Revision != networkRevision || data.Side < 0 || data.Side > 1 || data.Index < 0 || data.Index >= answers[data.Side].Length) return;
        AnswerSlot slot = answers[data.Side][data.Index];
        if (data.Correct) slot.Button.LockCorrect();
        PlayAnswerEffect(data.Correct, GetScreenCenter(slot.Rect));
    }

    public override void CollectLScreenViews(List<Transform> wall, List<Transform> floor) {
        LScreenView.Add(wall, QuestionParent);
        foreach (RectTransform cell in QuestionCells) LScreenView.Add(wall, cell);
        foreach (PirateMemoryGameButton button in LeftAnswers) LScreenView.Add(floor, button);
        foreach (PirateMemoryGameButton button in RightAnswers) LScreenView.Add(floor, button);
    }

    protected override void OnLScreenReplicaStopped() {
        SetAnswerInput(false);
        if (preparationEntrance != null) preparationEntrance.Kill(false);
        preparationEntrance = null;
    }

    protected override void HideLScreenReplicaPresentation() {
        ReplicaVisualReady = false;
        SetAnswerInput(false);
        foreach (AnswerSlot slot in entranceOrder) if (slot.Rect != null) slot.Rect.localScale = Vector3.zero;
    }

}
