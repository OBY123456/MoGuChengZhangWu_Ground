using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Lean.Pool;
using DG.Tweening;

/// <summary>地面踩道具：按墙面布局显示、回传踩踏位置并播放反馈。</summary>
public class PirateCoinStepGameManager : BaseGameManager
{
    [Tooltip("左右格子，按各侧弹出顺序填写；格子不可重复或留空")]
    public RectTransform[] LeftCells = new RectTransform[20];
    public RectTransform[] RightCells = new RectTransform[20];

    [Tooltip("炸弹道具，按其 PirateCoinStepItem.Score 的绝对值扣分；Score 设为10即扣10分")]
    public GameObject Boom;

    [Tooltip("得分道具，每个道具按其 PirateCoinStepItem.Score 配置计分，不按拾取次数递增")]
    public GameObject[] ScoreItem;

    [Tooltip("道具生成父物体；自动换算格子坐标，不修改预制体宽高")]
    public RectTransform ItemParent;

    [Tooltip("每侧炸弹数量；最多为本侧格子数减1，至少保留一个得分道具")]
    [Min(0)] public int BombCount = 3;

    [Tooltip("相邻道具弹出的时间间隔，左右相同序号同时弹出")]
    [Min(0.01f)] public float PopInterval = 0.08f;

    [Tooltip("单个道具的弹出动画时长")]
    [Min(0.01f)] public float PopDuration = 0.3f;

    [Tooltip("炸弹踩中后的缩小退场时长；得分道具使用下方的飞行动画")]
    [Min(0.01f)] public float StepDuration = 0.2f;

    [Header("得分道具飞入分数")]
    [Tooltip("道具飞到本方分数文本中心的时长，到达回收后才计分")]
    [Min(0.1f)] public float ScoreFlyDuration = 0.8f;

    [Tooltip("弧线相对于起终点连线的向上抬升量，单位为屏幕像素")]
    [Min(0f)] public float ScoreArcHeight = 160f;

    [Tooltip("飞行过程中顺时针旋转的圈数，后半程逐渐缩小到零")]
    [Min(0f)] public float ScoreSpinTurns = 1f;

    private readonly List<PirateCoinStepItem> items = new List<PirateCoinStepItem>();

    private Sequence entrance;

    private int revision;
    private bool revealing, changing, ending;

    public void TryStep(PirateCoinStepItem item, Vector3 point) {
        if (ReplicaCanInput && replicaEnabled && item != null && item.Owner == this && !item.IsConsumed) SubmitLScreenInput(new CoinGameData { Revision = revision, Side = item.Side, Index = item.CellIndex });
    }

    private static Vector2 GetScreenCenter(RectTransform rect) {
        return RectTransformUtility.WorldToScreenPoint(PirateCoinStepItem.GetUICamera(rect), rect.TransformPoint(rect.rect.center));
    }

    private void LateUpdate() {
        if (!IsPreparing && !IsGameRunning) return;
        foreach (PirateCoinStepItem item in items) if (item != null) item.AlignToCell(ItemParent);
    }

    protected override void CleanupGame() { ClearBoard(); }

    private void ClearBoard() {
        revision++;
        revealing = false;
        if (entrance != null) entrance.Kill(false);
        entrance = null;
        foreach (PirateCoinStepItem item in new List<PirateCoinStepItem>(items))
        {
            if (item == null) continue;
            item.Release();
            if (Application.isPlaying) LeanPool.Despawn(item.gameObject);
        }
        items.Clear();
    }

    private int[] leftPlan, rightPlan;
    private bool replicaEnabled;
    public override int LScreenRevision { get { return revision; } }
    protected override System.Type LScreenDataType { get { return typeof(CoinGameData); } }

    protected override void PrepareLScreenReplica() {
        ClearBoard();
        ending = false;
        revision = -1;
        HideLScreenReplicaPresentation();
    }

    protected override void ApplyLScreenState(LScreenGameData value) {
        CoinGameData data = (CoinGameData)value;
        if (!ValidReplicaPlan(data.LeftPlan, LeftCells) || !ValidReplicaPlan(data.RightPlan, RightCells) || data.LeftVisible == null || data.RightVisible == null || data.LeftVisible.Length != LeftCells.Length || data.RightVisible.Length != RightCells.Length) return;
        if (revision != data.Revision)
        {
            bool animate = BeginLScreenReplicaQuestionPresentation();
            ClearBoard();
            revision = data.Revision;
            ending = false;
            changing = false;
            revealing = true;
            ReplicaVisualReady = false;
            leftPlan = data.LeftPlan;
            rightPlan = data.RightPlan;
            Canvas.ForceUpdateCanvases();
            entrance = DOTween.Sequence().SetUpdate(true).Pause();
            SpawnReplicaSide(LeftCells, leftPlan, 0, animate);
            SpawnReplicaSide(RightCells, rightPlan, 1, animate);
            revealing = animate;
            ReplicaVisualReady = !animate;
            int generation = ReplicaPresentationGeneration;
            int expectedRevision = LScreenRevision;
            entrance.OnComplete(() => { if (!IsReplicaPresentationCurrent(generation) || LScreenRevision != expectedRevision) return; entrance = null; revealing = false; ReplicaVisualReady = true; RefreshLScreenReplicaItems(); });
            entrance.Play();
        }
        replicaEnabled = data.Enabled;
        foreach (PirateCoinStepItem item in new List<PirateCoinStepItem>(items))
        {
            if (item == null || item.IsConsumed) continue;
            bool visible = item.Side == 0 ? data.LeftVisible[item.CellIndex] : data.RightVisible[item.CellIndex];
            if (visible) continue;
            if (!item.TryClaim())
            {
                item.SetTouchable(true);
                if (!item.TryClaim()) continue;
            }
            item.PlayLScreenTouchEffect();
            PirateCoinStepItem captured = item;
            item.PlayStep(StepDuration, 0f, () => { items.Remove(captured); if (captured != null) LeanPool.Despawn(captured.gameObject); });
        }
        RefreshLScreenReplicaItems();
    }

    private bool ValidReplicaPlan(int[] plan, RectTransform[] cells) {
        if (plan == null || cells == null || plan.Length != cells.Length || ItemParent == null || ScoreItem == null) return false;
        foreach (int item in plan) if (item < -1 || item >= ScoreItem.Length || (item == -1 && Boom == null)) return false;
        return true;
    }

    private void SpawnReplicaSide(RectTransform[] cells, int[] plan, int side, bool animate) {
        for (int i = 0; i < cells.Length; i++)
        {
            GameObject prefab = plan[i] < 0 ? Boom : ScoreItem[plan[i]];
            GameObject clone = LeanPool.Spawn(prefab, ItemParent, false);
            PirateCoinStepItem item = clone.GetComponent<PirateCoinStepItem>();
            items.Add(item);
            item.Initialize(this, cells[i], prefab.GetComponent<RectTransform>(), side, revision, plan[i] < 0);
            item.CellIndex = i;
            if (!animate) item.transform.localScale = prefab.transform.localScale;
            // 当前首题也播放正常弹出；保留 animate 参数兼容本方法原有调用结构。
            item.InsertEntrance(entrance, animate ? i * PopInterval : 0f, animate ? PopDuration : 0f);
        }
    }

    private void RefreshLScreenReplicaItems() {
        foreach (PirateCoinStepItem item in items) if (item != null) item.SetTouchable(ReplicaCanInput && replicaEnabled && !revealing);
    }

    protected override void OnLScreenReplicaStarted() { RefreshLScreenReplicaItems(); }

    protected override void HandleLScreenFeedback(LScreenGameData data) {
        if (data.Revision != revision || data.Side < 0 || data.Side > 1) return;
        RectTransform[] cells = data.Side == 0 ? LeftCells : RightCells;
        if (data.Index < 0 || data.Index >= cells.Length) return;
        PlayAnswerEffect(data.Correct, GetScreenCenter(cells[data.Index]));
    }

    public override void CollectLScreenViews(List<Transform> wall, List<Transform> floor) {
        LScreenView.Add(floor, ItemParent);
        foreach (RectTransform cell in LeftCells) LScreenView.Add(floor, cell);
        foreach (RectTransform cell in RightCells) LScreenView.Add(floor, cell);
    }

    protected override void OnLScreenReplicaStopped() {
        replicaEnabled = false;
        if (entrance != null) entrance.Kill(false);
        entrance = null;
        foreach (PirateCoinStepItem item in items) if (item != null) item.SetTouchable(false);
    }

    protected override void HideLScreenReplicaPresentation() {
        ReplicaVisualReady = false;
        replicaEnabled = false;
        foreach (PirateCoinStepItem item in items) if (item != null) { item.SetTouchable(false); item.transform.localScale = Vector3.zero; }
    }

}
