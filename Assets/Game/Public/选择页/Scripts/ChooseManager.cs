using DG.Tweening;
using UnityEngine;
using UnityEngine.Events;
using LanguageSetting;

public class ChooseManager : MonoBehaviour
{
    public TouchUIButton BackBtn, ConfirmBtn;
    public CanvasGroup ChoosePanel;
    public ChooseBtn[] chooseBtns = new ChooseBtn[4];
    public Transform LevelMapParent;
    public string[] LoadPaths = new string[4] { "益智海盗", "森林侦探", "太空工程师", "海洋守护队" };
    public string[] audioPath_cn = new string[4];
    public string[] audioPath_en = new string[4];
    private UnityAction[] actions;
    private int selectedIndex = -1;
    private float selectionDeadline;
    private Tween breath;
    private Vector3 confirmScale;

    private void Awake() {
        actions = new UnityAction[chooseBtns.Length];
        for (int i = 0; i < actions.Length; i++) { int index = i; actions[i] = () => SelectGame(index); }
        if (ConfirmBtn != null) confirmScale = ConfirmBtn.transform.localScale;
        if (!LScreenBuild.IsWall) { if (ChoosePanel != null) LScreenView.Hide(ChoosePanel.transform); enabled = false; }
    }

    private void OnEnable() {
        if (!LScreenBuild.IsWall) return;
        for (int i = 0; i < actions.Length; i++) if (chooseBtns[i] != null) chooseBtns[i].AddListener(actions[i]);
        if (ConfirmBtn != null)
        {
            ConfirmBtn.AddListener(ConfirmSelection);
            breath = ConfirmBtn.transform.DOScale(confirmScale * 1.05f, 0.7f).SetEase(Ease.InOutSine).SetLoops(-1, LoopType.Yoyo).SetUpdate(true);
        }
        if (BackBtn != null) BackBtn.gameObject.SetActive(false);
        if (ChoosePanel != null) { ChoosePanel.alpha = 1f; ChoosePanel.interactable = true; ChoosePanel.blocksRaycasts = true; }
    }

    private void SelectGame(int index) {
        if (index < 0 || index >= chooseBtns.Length || SceneControl.Instance.IsLoading) return;
        ClearSelection(true);
        selectedIndex = index;
        selectionDeadline = Time.unscaledTime + 10f;
        chooseBtns[index].SetSelected(true);
        bool english = LanguageManger.Instance.GetLanguageType() == LanguageType.英文;
        string[] paths = english ? audioPath_en : audioPath_cn;
        if (paths != null && index < paths.Length && !string.IsNullOrWhiteSpace(paths[index])) AudioManager.PlayAudio(paths[index], null, MTFrame.MTAudio.AudioEnunType.Speech);
    }

    private void ConfirmSelection() {
        if (selectedIndex < 0 || Time.unscaledTime >= selectionDeadline) return;
        SceneControl controller = SceneControl.Instance;
        if (controller == null || controller.IsLoading) return;
        string gameName = chooseBtns[selectedIndex].gameObject.name;
        SceneData data = controller.SceneDatas.Find(item => item != null && item.GameName == gameName);
        if (data != null && selectedIndex < LoadPaths.Length && !string.IsNullOrWhiteSpace(LoadPaths[selectedIndex])) data.LevelMapPath = LoadPaths[selectedIndex];
        if (!controller.TryLoadFirstGameScene(gameName)) { Debug.LogWarning("等待另一端连接，或检查主题场景配置。"); return; }
        ClearSelection(false);
        if (ChoosePanel != null) { ChoosePanel.interactable = false; ChoosePanel.blocksRaycasts = false; }
    }

    private void Update() { if (selectedIndex >= 0 && Time.unscaledTime >= selectionDeadline) ClearSelection(true); }
    private void ClearSelection(bool animate) {
        if (selectedIndex >= 0 && chooseBtns[selectedIndex] != null) chooseBtns[selectedIndex].SetSelected(false, animate);
        selectedIndex = -1;
    }

    private void OnDisable() {
        if (actions != null) for (int i = 0; i < actions.Length; i++) if (chooseBtns[i] != null) chooseBtns[i].RemoveListener(actions[i]);
        if (ConfirmBtn != null) ConfirmBtn.RemoveListener(ConfirmSelection);
        if (breath != null) breath.Kill();
        if (ConfirmBtn != null) ConfirmBtn.transform.localScale = confirmScale;
        ClearSelection(false);
    }
}
