using System;
using System.Collections;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;

/// <summary>地面保留原倒计时组件引用，仅隐藏界面和停止音频，不播放或调度开局。</summary>
public class ReadyGoPanel : MonoBehaviour
{
    public CanvasGroup Myself;
    public AudioSource audioSource;

    [Tooltip("顺序：3、2、1、GO")]
    public AudioClip[] audioClips = new AudioClip[4];

    [Tooltip("显示 3、2、1、GO 的 Image")]
    public Image image;

    [Tooltip("顺序：3、2、1、GO")]
    public Sprite[] sprites = new Sprite[4];

    [Header("倒计时动画")]
    [Min(0.01f)] public float NumberHoldDuration = 0.85f;
    [Min(0.01f)] public float GoHoldDuration = 0.7f;
    [Min(0.01f)] public float ScaleDuration = 0.55f;
    [Min(1f)] public float StartScale = 1.65f;
    [Min(1f)] public float BackOvershoot = 1.45f;

    public bool IsCountingDown { get { return false; } }

    private Vector3 normalScale = Vector3.one;

    private void Awake() {
        if (Myself == null) Myself = GetComponent<CanvasGroup>();
        if (audioSource != null)
        {
            audioSource.playOnAwake = false;
            audioSource.Stop();
        }
        if (image != null)
        {
            normalScale = image.rectTransform.localScale;
            image.raycastTarget = false;
        }
        Hide();
    }

    /// <summary>兼容旧引用：地面不执行倒计时，也不调用开局回调。</summary>
    public void PlayCountdown(Action onComplete) { CancelCountdown(); }

    public void CancelCountdown() {
        if (audioSource != null) audioSource.Stop();
        Hide();
    }

    private void Hide() {
        if (Myself != null)
        {
            Myself.alpha = 0f;
            Myself.blocksRaycasts = false;
            Myself.interactable = false;
        }
        if (image != null)
        {
            image.rectTransform.localScale = normalScale;
            image.enabled = false;
        }
    }

    private void OnDisable() {
        CancelCountdown();
    }
}
