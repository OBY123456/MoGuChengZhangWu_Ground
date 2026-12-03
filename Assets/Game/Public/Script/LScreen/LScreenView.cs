using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 使用已有管理器的序列化引用推导显示分支，不要求逐个关卡添加配置。
public static class LScreenView
{
    public static void Apply(BaseGameManager manager) {
        List<Transform> wall = new List<Transform>();
        List<Transform> floor = new List<Transform>();
        Add(wall, manager.GameTimerText);
        Add(wall, manager.leftScoreText);
        Add(wall, manager.rightScoreText);
        Add(wall, manager.QuestionTimerImage);
        Add(wall, manager.readyGoPanel);
        manager.CollectLScreenViews(wall, floor);
        List<Transform> hidden = LScreenBuild.IsWall ? floor : wall;
        List<Transform> kept = LScreenBuild.IsWall ? wall : floor;
        foreach (Transform target in hidden)
        {
            if (target == null) continue;
            Transform root = target;
            // 只向上合并不包含另一端内容的分支；不跨 Canvas 或管理器边界。
            while (root.parent != null && root.parent.GetComponent<Canvas>() == null && root.parent != manager.transform && !ContainsAny(root.parent, kept)) root = root.parent;
            if (ContainsAny(root, kept)) root = target;
            if (ContainsAny(root, kept)) { Debug.LogWarning("L幕显示引用交叉，请把题目区和答案区放在独立父节点。", manager); continue; }
            Hide(root);
        }
        if (!LScreenBuild.IsWall)
        {
            foreach (GameObject root in manager.gameObject.scene.GetRootGameObjects()) foreach (AudioSource source in root.GetComponentsInChildren<AudioSource>(true)) { source.Stop(); source.mute = true; }
        }
    }

    public static void Add(List<Transform> targets, Component value) { if (value != null && !targets.Contains(value.transform)) targets.Add(value.transform); }
    public static void Add(List<Transform> targets, GameObject value) { if (value != null && !targets.Contains(value.transform)) targets.Add(value.transform); }
    public static void Hide(Transform root) {
        if (root == null) return;
        CanvasGroup group = root.GetComponent<CanvasGroup>();
        if (group == null) group = root.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
        // 防止子 CanvasGroup.ignoreParentGroups 使隐藏父物体下的答案仍可命中。
        foreach (Graphic graphic in root.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }

    private static bool ContainsAny(Transform root, List<Transform> values) {
        foreach (Transform value in values) if (value != null && (value == root || value.IsChildOf(root))) return true;
        return false;
    }
}
