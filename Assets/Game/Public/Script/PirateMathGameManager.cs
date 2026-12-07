using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using DG.Tweening;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>地面数学：显示墙面同步的候选答案并回传选择。</summary>
public class PirateMathGameManager : BaseGameManager
{
    public Text QuestionText;
    public TouchUIButton[] LeftAnswerButtons = new TouchUIButton[3];
    public TouchUIButton[] RightAnswerButtons = new TouchUIButton[3];

    [Header("题目打字机与按钮同步出现")]
    [Tooltip("完整算式的打字时长，与第一枚答案按钮的出现动画同时开始")]
    [Min(0.01f)] public float TypewriterDuration = 0.65f;
    [Min(0.01f)] public float ButtonAppearDuration = 0.55f;
    [Min(0f)] public float WaveStaggerInterval = 0.13f;
    [Range(1f, 1.3f)] public float BouncePeakScale = 1.12f;
    [Min(1f)] public float BackOvershoot = 1.5f;

    [Header("选择答案反馈")]
    [Min(0.01f)] public float AnswerFeedbackDuration = 0.25f;
    [Range(1f, 1.3f)] public float AnswerFeedbackScale = 1.08f;

    private readonly Vector3[,] buttonScales = new Vector3[2, 3];
    private readonly TouchUIButton[,] boundButtons = new TouchUIButton[2, 3];
    private readonly UnityAction[,] buttonListeners = new UnityAction[2, 3];

    private Sequence entranceSequence;

    private int revision;

    private bool buttonsBound, changing, ending;

    protected override void Awake() {
        base.Awake();
        CacheButtonScales();
        BindButtons();
        DisableAllButtons();
        HideAnswerButtons();
        if (QuestionText != null) QuestionText.text = "";
    }

    private Sequence CreateBounceTween(RectTransform target, Vector3 finalScale, float duration) {
        Sequence bounce = DOTween.Sequence().SetAutoKill(true).SetRecyclable(false);
        bounce.Append(target.DOScale(finalScale * Mathf.Max(1f, BouncePeakScale), duration * 0.72f).SetEase(Ease.InOutSine));
        bounce.Append(target.DOScale(finalScale, duration * 0.28f).SetEase(Ease.OutBack, BackOvershoot));
        return bounce;
    }

    private void Choose(bool left, int index) {
        if (ReplicaCanInput && index >= 0 && index < 3 && (left ? replicaLeftEnabled : replicaRightEnabled)) SubmitLScreenInput(new MathGameData { Revision = revision, Side = left ? 0 : 1, Index = index });
    }

    private void BindButtons() {
        if (buttonsBound) return;
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                int capturedSide = side;
                int capturedIndex = index;
                TouchUIButton button = GetButton(side, index);
                if (button == null) continue;
                UnityAction callback = () => Choose(capturedSide == 0, capturedIndex);
                buttonListeners[side, index] = callback;
                boundButtons[side, index] = button;
                button.AddListener(callback);
            }
        }
        buttonsBound = true;
    }

    private void UnbindButtons() {
        if (!buttonsBound) return;
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                if (boundButtons[side, index] != null && buttonListeners[side, index] != null) boundButtons[side, index].RemoveListener(buttonListeners[side, index]);
                boundButtons[side, index] = null;
                buttonListeners[side, index] = null;
            }
        }
        buttonsBound = false;
    }

    private TouchUIButton GetButton(int side, int index) {
        TouchUIButton[] buttons = side == 0 ? LeftAnswerButtons : RightAnswerButtons;
        return buttons != null && index < buttons.Length ? buttons[index] : null;
    }

    private void CacheButtonScales() {
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                TouchUIButton button = GetButton(side, index);
                Vector3 scale = button != null ? button.transform.localScale : Vector3.one;
                buttonScales[side, index] = scale == Vector3.zero ? Vector3.one : scale;
            }
        }
    }

    private void HideAnswerButtons() {
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                TouchUIButton button = GetButton(side, index);
                if (button != null) button.transform.localScale = Vector3.zero;
            }
        }
    }

    private void RestoreButtonScales() {
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                TouchUIButton button = GetButton(side, index);
                if (button != null) button.transform.localScale = buttonScales[side, index];
            }
        }
    }

    private void DisableAllButtons() {
        for (int side = 0; side < 2; side++)
        {
            for (int index = 0; index < 3; index++)
            {
                TouchUIButton button = GetButton(side, index);
                if (button != null) button.interactable = false;
            }
        }
    }

    private static Camera GetUICamera(RectTransform rect) {
        Canvas canvas = rect.GetComponentInParent<Canvas>();
        if (canvas == null) return null;
        Canvas root = canvas.rootCanvas;
        if (root.renderMode == RenderMode.ScreenSpaceOverlay) return null;
        return root.worldCamera != null ? root.worldCamera : Camera.main;
    }

    private static Vector2 GetScreenCenter(RectTransform rect) {
        return RectTransformUtility.WorldToScreenPoint(GetUICamera(rect), rect.TransformPoint(rect.rect.center));
    }

    private void KillMathTweens() {
        if (entranceSequence != null) entranceSequence.Kill(false);
        entranceSequence = null;
    }

    protected override void CleanupGame() {
        KillMathTweens();
        DisableAllButtons();
        RestoreButtonScales();
    }

    protected override void OnDestroy() {
        UnbindButtons();
        base.OnDestroy();
    }
    public override int LScreenRevision { get { return revision; } }
    protected override System.Type LScreenDataType { get { return typeof(MathGameData); } }

    protected override void PrepareLScreenReplica() {
        ending = false;
        changing = false;
        ReplicaVisualReady = false;
        KillMathTweens();
        HideLScreenReplicaPresentation();
        revision = -1;
    }

    protected override void ApplyLScreenState(LScreenGameData value) {
        MathGameData data = (MathGameData)value;
        if (data.LeftAnswers == null || data.RightAnswers == null || data.LeftAnswers.Length != 3 || data.RightAnswers.Length != 3) return;
        if (revision != data.Revision)
        {
            bool animate = BeginLScreenReplicaQuestionPresentation();
            revision = data.Revision;
            ReplicaVisualReady = !animate;
            KillMathTweens();
            Sequence sequence = animate ? DOTween.Sequence().SetUpdate(true).Pause() : null;
            entranceSequence = sequence;
            for (int side = 0; side < 2; side++)
            {
                int[] values = side == 0 ? data.LeftAnswers : data.RightAnswers;
                for (int i = 0; i < 3; i++)
                {
                    TouchUIButton button = GetButton(side, i);
                    Text label = button.GetComponentInChildren<Text>(true);
                    if (label != null) label.text = values[i].ToString();
                    button.transform.localScale = animate ? Vector3.zero : buttonScales[side, i];
                    if (animate) sequence.Insert((side * 3 + i) * WaveStaggerInterval, CreateBounceTween(button.transform as RectTransform, buttonScales[side, i], ButtonAppearDuration));
                }
            }
            if (animate)
            {
                int generation = ReplicaPresentationGeneration;
                int expectedRevision = LScreenRevision;
                sequence.OnComplete(() => { if (!IsReplicaPresentationCurrent(generation) || LScreenRevision != expectedRevision) return; entranceSequence = null; ReplicaVisualReady = true; RefreshLScreenReplicaButtons(); });
                sequence.Play();
            }
        }
        replicaLeftEnabled = data.LeftEnabled;
        replicaRightEnabled = data.RightEnabled;
        RefreshLScreenReplicaButtons();
    }

    private bool replicaLeftEnabled, replicaRightEnabled;
    private void RefreshLScreenReplicaButtons() {
        for (int side = 0; side < 2; side++) for (int i = 0; i < 3; i++) GetButton(side, i).interactable = ReplicaCanInput && (side == 0 ? replicaLeftEnabled : replicaRightEnabled);
    }

    protected override void OnLScreenReplicaStarted() { RefreshLScreenReplicaButtons(); }

    protected override void HandleLScreenFeedback(LScreenGameData data) {
        if (data.Revision != revision || data.Side < 0 || data.Side > 1 || data.Index < 0 || data.Index > 2) return;
        TouchUIButton button = GetButton(data.Side, data.Index);
        PlayAnswerEffect(data.Correct, GetScreenCenter(button.transform as RectTransform));
    }

    public override void CollectLScreenViews(List<Transform> wall, List<Transform> floor) {
        LScreenView.Add(wall, QuestionText);
        foreach (TouchUIButton button in LeftAnswerButtons) LScreenView.Add(floor, button);
        foreach (TouchUIButton button in RightAnswerButtons) LScreenView.Add(floor, button);
    }

    protected override void OnLScreenReplicaStopped() {
        DisableAllButtons();
        KillMathTweens();
    }

    protected override void HideLScreenReplicaPresentation() {
        ReplicaVisualReady = false;
        DisableAllButtons();
        HideAnswerButtons();
    }

}
