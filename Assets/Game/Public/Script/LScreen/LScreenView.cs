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
        Add(wall, manager.QuestionTimerImage);
        Add(wall, manager.readyGoPanel);
        manager.CollectLScreenViews(wall, floor);
        List<Transform> hidden = wall;
        List<Transform> kept = floor;
        // 分数是两端共用的显示，不再归入仅墙面显示的内容。
        Add(kept, manager.leftScoreText);
        Add(kept, manager.rightScoreText);
        KeepSharedHeaders(manager, hidden, kept);
        ExpandPresentationRoots(hidden, kept, manager);
        foreach (Transform target in hidden)
        {
            if (target == null) continue;
            Transform root = target;
            // 只向上合并不包含另一端内容的分支；不跨 Canvas 或管理器边界。
            while (root.parent != null && root.parent.GetComponent<Canvas>() == null && root.parent != manager.transform && !ContainsAny(root.parent, kept))
            {
                // 未被玩法引用的图像可能是 LOGO 或标题，不能随公共父节点一起隐藏。
                if (HasUnrelatedGraphics(root.parent, hidden)) break;
                root = root.parent;
            }
            if (ContainsAny(root, kept)) root = target;
            if (ContainsAny(root, kept)) { Debug.LogWarning("L幕显示引用交叉，请把题目区和答案区放在独立父节点。", manager); continue; }
            Hide(root);
        }
        foreach (GameObject root in manager.gameObject.scene.GetRootGameObjects()) foreach (AudioSource source in root.GetComponentsInChildren<AudioSource>(true)) { source.Stop(); source.mute = true; }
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

    private static bool IsInsideAny(Transform target, List<Transform> roots) {
        foreach (Transform root in roots) if (root != null && (target == root || target.IsChildOf(root))) return true;
        return false;
    }

    private static string NormalizeName(Transform target) {
        return target.name.Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();
    }

    private static bool IsSharedHeader(Transform target) {
        string name = NormalizeName(target);
        return name.Contains("logo") || name == "title" || name.Contains("maintitle") || name.Contains("subtitle") || name == "标题" || name.Contains("大标题") || name.Contains("主标题") || name.Contains("副标题");
    }

    private static void KeepSharedHeaders(BaseGameManager manager, List<Transform> hidden, List<Transform> kept) {
        foreach (GameObject sceneRoot in manager.gameObject.scene.GetRootGameObjects())
        {
            foreach (Transform target in sceneRoot.GetComponentsInChildren<Transform>(true))
            {
                if (!IsSharedHeader(target) || IsInsideAny(target, hidden) || ContainsAny(target, hidden)) continue;
                Add(kept, target);
            }
        }
    }

    private static bool IsPresentationBranch(Transform target) {
        string name = NormalizeName(target);
        return name.Contains("倒计时") || name.Contains("计时") || name.Contains("timer") || name.Contains("countdown") || name.Contains("readygo") || name.Contains("题目") || name.Contains("question");
    }

    private static void ExpandPresentationRoots(List<Transform> hidden, List<Transform> kept, BaseGameManager manager) {
        int count = hidden.Count;
        for (int i = 0; i < count; i++)
        {
            Transform target = hidden[i];
            if (target == null) continue;
            Transform parent = target.parent;
            while (parent != null && parent.GetComponent<Canvas>() == null && parent != manager.transform && !ContainsAny(parent, kept))
            {
                // 有明确用途的容器连同自己的边框、图标一起隐藏。
                if (IsPresentationBranch(parent)) Add(hidden, parent);
                parent = parent.parent;
            }
        }
    }

    private static bool HasUnrelatedGraphics(Transform root, List<Transform> hidden) {
        foreach (Graphic graphic in root.GetComponentsInChildren<Graphic>(true))
        {
            Transform target = graphic.transform;
            if (!IsInsideAny(target, hidden) && !ContainsAny(target, hidden)) return true;
        }
        return false;
    }
}
