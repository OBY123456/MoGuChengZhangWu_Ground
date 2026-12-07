using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using Lean.Pool;
using UnityEngine;
using UnityEngine.UI;
using Random = UnityEngine.Random;

/// <summary>地面迷宫：显示方向按钮并回传两侧独立地图版本下的移动指令。</summary>
public class PirateMazeGameManager : BaseGameManager
{
    [System.Serializable]
    public class SideBoard
    {
        [Tooltip("填写全部格子；长度必须等于Columns×Rows，运行时按布局实际位置校正为从左上逐行排列。")]
        public RectTransform[] Cells = new RectTransform[20];
        public TouchUIButton UpButton, DownButton, LeftButton, RightButton;
    }

    [Header("左右迷宫")]
    public SideBoard LeftBoard = new SideBoard();
    public SideBoard RightBoard = new SideBoard();
    [Min(4)] public int Columns = 4;
    [Min(4)] public int Rows = 5;

    [Tooltip("玩家预制体，0 左边，1 右边；Image 默认朝右，零旋转。")]
    public GameObject[] Player = new GameObject[2];
    [Tooltip("得分道具预制体；保留预制体Width和Height，随机选取，常驻时呼吸，拾取后飞入本方分数再加10分。可留空。")]
    public GameObject[] ScoreItem;
    [Tooltip("障碍物预制体；禁止通过，每张地图至少生成每种障碍物一次。")]
    public GameObject[] ObstacleItem;
    [Tooltip("终点预制体；弧线飞向本方分数，旋转并在后半程缩小；到达后加100分。")]
    public GameObject Goal;
    [Tooltip("起点和终点背景预制体；位于玩家、宝箱和其他道具下方。")]
    public GameObject BG;
    [Tooltip("全部生成物体的公共UI父物体；不能带布局组件，也不能放在会裁切宝箱飞行的Mask内。")]
    public RectTransform Parent;

    [Header("地图生成")]
    [Tooltip("每侧障碍数量；实际值至少等于障碍种类数，且不会占用保证可通行的路径。")]
    [Min(0)] public int ObstaclesPerBoard = 6;
    [Tooltip("每侧得分道具数量；只放在玩家能够到达的空格上。")]
    [Min(0)] public int ScoreItemsPerBoard = 3;
    [Tooltip("期望的最短通路步数；优先生成需要绕行的障碍屏障，空间不足时自动降低。")]
    [Min(2)] public int MinimumPathSteps = 5;

    [Header("生成物体相对格子的尺寸")]
    [Range(0.1f, 1f)] public float PlayerCellRatio = 0.84f;
    [Range(0.1f, 1f)] public float GoalCellRatio = 0.85f;
    [Range(0.1f, 1f)] public float ObstacleCellRatio = 0.86f;

    [Header("移动：先转向，再前进一步")]
    [Min(0.01f)] public float TurnDuration = 0.16f;
    [Min(0.01f)] public float MoveDuration = 0.22f;
    [Min(0.01f)] public float BlockedFeedbackDuration = 0.16f;

    [Header("入场：参考藏宝图关卡的由左到右交错回弹")]
    [Min(0.01f)] public float BoardAppearDuration = 0.85f;
    [Min(0.01f)] public float ButtonAppearDuration = 0.55f;
    [Min(0.01f)] public float WaveStaggerInterval = 0.13f;
    [Range(0f, 0.9f)] public float WaveStartRatio = 0.45f;
    [Range(0.1f, 1f)] public float AppearStartScale = 0.6f;
    [Range(1f, 1.3f)] public float BouncePeakScale = 1.12f;
    [Min(1f)] public float BackOvershoot = 1.5f;

    [Header("得分道具呼吸")]
    [Min(0.1f)] public float ScoreBreathDuration = 0.9f;
    [Range(0f, 0.2f)] public float ScoreBreathAmplitude = 0.08f;

    [Header("普通得分道具与宝箱飞入分数")]
    [Min(0.1f)] public float GoalFlyDuration = 0.8f;
    [Tooltip("弧线相对于画面起终点连线的向上抬升量，以屏幕像素计。")]
    [Min(0f)] public float GoalArcHeight = 160f;
    [Min(0f)] public float GoalSpinTurns = 1f;

    private readonly Vector3[,] buttonScales = new Vector3[2, 4];

    private bool scalesCached, buttonsBound;

    protected override void Awake() {
        base.Awake();
        CacheButtonScales();
        BindButtons();
        DisableAllButtons();
        HideIntroButtons();
    }

    private SideBoard GetBoard(int side) => side == 0 ? LeftBoard : RightBoard;

    private Sequence CreateBounceTween(RectTransform target, Vector3 scale, float duration) {
        Sequence bounce = DOTween.Sequence().SetAutoKill(true);
        bounce.Append(target.DOScale(scale * Mathf.Max(1.08f, BouncePeakScale), duration * 0.72f).SetEase(Ease.InOutSine));
        bounce.Append(target.DOScale(scale, duration * 0.28f).SetEase(Ease.OutBack, BackOvershoot));
        return bounce;
    }

    private void Move(bool left, Vector2Int delta) {
        int action = delta == Vector2Int.up ? 0 : delta == Vector2Int.down ? 1 : delta == Vector2Int.left ? 2 : 3;
        if (ReplicaCanInput && (left ? replicaLeftEnabled : replicaRightEnabled)) SubmitLScreenInput(new MazeGameData { Revision = left ? replicaLeftVersion : replicaRightVersion, Side = left ? 0 : 1, Index = action });
    }


    private void CacheButtonScales() {
        if (scalesCached) return;
        for (int side = 0; side < 2; side++)
        {
            for (int action = 0; action < 4; action++)
            {
                TouchUIButton button = GetButton(side, action);
                Vector3 scale = button != null ? button.transform.localScale : Vector3.one;
                buttonScales[side, action] = scale == Vector3.zero ? Vector3.one : scale;
            }
        }
        scalesCached = true;
    }

    private void HideIntroButtons() {
        HideSideButtons(0);
        HideSideButtons(1);
    }

    private void HideSideButtons(int side) {
        for (int action = 0; action < 4; action++)
        {
            TouchUIButton button = GetButton(side, action);
            if (button != null) button.transform.localScale = Vector3.zero;
        }
    }

    private TouchUIButton GetButton(int side, int action) {
        SideBoard board = GetBoard(side);
        if (board == null) return null;
        switch (action)
        {
            case 0: return board.UpButton;
            case 1: return board.DownButton;
            case 2: return board.LeftButton;
            case 3: return board.RightButton;
            default: return null;
        }
    }

    private void DisableAllButtons() {
        for (int side = 0; side < 2; side++)
        {
            for (int action = 0; action < 4; action++)
            {
                TouchUIButton button = GetButton(side, action);
                if (button != null) button.interactable = false;
            }
        }
    }

    private void BindButtons() {
        if (buttonsBound) return;
        if (GetButton(0, 0) != null) GetButton(0, 0).AddListener(OnLeftUp);
        if (GetButton(0, 1) != null) GetButton(0, 1).AddListener(OnLeftDown);
        if (GetButton(0, 2) != null) GetButton(0, 2).AddListener(OnLeftLeft);
        if (GetButton(0, 3) != null) GetButton(0, 3).AddListener(OnLeftRight);
        if (GetButton(1, 0) != null) GetButton(1, 0).AddListener(OnRightUp);
        if (GetButton(1, 1) != null) GetButton(1, 1).AddListener(OnRightDown);
        if (GetButton(1, 2) != null) GetButton(1, 2).AddListener(OnRightLeft);
        if (GetButton(1, 3) != null) GetButton(1, 3).AddListener(OnRightRight);
        buttonsBound = true;
    }

    private void UnbindButtons() {
        if (!buttonsBound) return;
        if (GetButton(0, 0) != null) GetButton(0, 0).RemoveListener(OnLeftUp);
        if (GetButton(0, 1) != null) GetButton(0, 1).RemoveListener(OnLeftDown);
        if (GetButton(0, 2) != null) GetButton(0, 2).RemoveListener(OnLeftLeft);
        if (GetButton(0, 3) != null) GetButton(0, 3).RemoveListener(OnLeftRight);
        if (GetButton(1, 0) != null) GetButton(1, 0).RemoveListener(OnRightUp);
        if (GetButton(1, 1) != null) GetButton(1, 1).RemoveListener(OnRightDown);
        if (GetButton(1, 2) != null) GetButton(1, 2).RemoveListener(OnRightLeft);
        if (GetButton(1, 3) != null) GetButton(1, 3).RemoveListener(OnRightRight);
        buttonsBound = false;
    }

    private void OnLeftUp() { Move(true, Vector2Int.up); }
    private void OnLeftDown() { Move(true, Vector2Int.down); }
    private void OnLeftLeft() { Move(true, Vector2Int.left); }
    private void OnLeftRight() { Move(true, Vector2Int.right); }
    private void OnRightUp() { Move(false, Vector2Int.up); }
    private void OnRightDown() { Move(false, Vector2Int.down); }
    private void OnRightLeft() { Move(false, Vector2Int.left); }
    private void OnRightRight() { Move(false, Vector2Int.right); }

    protected override void CleanupGame() {
        if (replicaEntrance != null) replicaEntrance.Kill(false);
        replicaEntrance = null;
        replicaLeftEnabled = replicaRightEnabled = false;
        DisableAllButtons();
    }

    protected override void OnDestroy() {
        UnbindButtons();
        base.OnDestroy();
    }
    private bool replicaLeftEnabled, replicaRightEnabled;
    private int replicaLeftVersion, replicaRightVersion;
    private Sequence replicaEntrance;
    protected override System.Type LScreenDataType { get { return typeof(MazeGameData); } }

    protected override void PrepareLScreenReplica() {
        if (replicaEntrance != null) replicaEntrance.Kill(false);
        replicaEntrance = null;
        replicaLeftEnabled = replicaRightEnabled = false;
        HideLScreenReplicaPresentation();
        replicaEntrance = DOTween.Sequence().SetUpdate(true).Pause();
        for (int side = 0; side < 2; side++) for (int action = 0; action < 4; action++)
        {
            TouchUIButton button = GetButton(side, action);
            button.transform.localScale = Vector3.zero;
            replicaEntrance.Insert((side * 4 + action) * WaveStaggerInterval, CreateBounceTween(button.transform as RectTransform, buttonScales[side, action], ButtonAppearDuration));
        }
        int generation = ReplicaPresentationGeneration;
        replicaEntrance.OnComplete(() => { if (!IsReplicaPresentationCurrent(generation)) return; replicaEntrance = null; ReplicaVisualReady = true; RefreshLScreenReplicaButtons(); });
        replicaEntrance.Play();
    }

    protected override void ApplyLScreenState(LScreenGameData value) {
        MazeGameData data = (MazeGameData)value;
        replicaLeftEnabled = data.LeftEnabled;
        replicaRightEnabled = data.RightEnabled;
        replicaLeftVersion = data.LeftVersion;
        replicaRightVersion = data.RightVersion;
        RefreshLScreenReplicaButtons();
    }

    private void RefreshLScreenReplicaButtons() {
        for (int side = 0; side < 2; side++) for (int action = 0; action < 4; action++) GetButton(side, action).interactable = ReplicaCanInput && (side == 0 ? replicaLeftEnabled : replicaRightEnabled);
    }

    protected override void OnLScreenReplicaStarted() { RefreshLScreenReplicaButtons(); }

    public override void CollectLScreenViews(List<Transform> wall, List<Transform> floor) {
        LScreenView.Add(wall, Parent);
        for (int side = 0; side < 2; side++)
        {
            SideBoard board = GetBoard(side);
            foreach (RectTransform cell in board.Cells) LScreenView.Add(wall, cell);
            for (int action = 0; action < 4; action++) LScreenView.Add(floor, GetButton(side, action));
        }
    }

    protected override void OnLScreenReplicaStopped() {
        replicaLeftEnabled = replicaRightEnabled = false;
        DisableAllButtons();
        if (replicaEntrance != null) replicaEntrance.Kill(false);
        replicaEntrance = null;
    }

    protected override void HideLScreenReplicaPresentation() {
        ReplicaVisualReady = false;
        DisableAllButtons();
        HideIntroButtons();
    }

}
