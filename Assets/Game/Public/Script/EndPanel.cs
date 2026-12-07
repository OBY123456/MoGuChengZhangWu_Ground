using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using LanguageSetting;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;

/// <summary>地面兼容旧结算组件引用：不创建结算页，误放入场景时立即销毁。</summary>
public class EndPanel : MonoBehaviour
{

    public static EndPanel Instance { get { return null; } }

    [Header("结算显示容器：只包含结算 UI，不能拖入整个游戏 Canvas")]
    public CanvasGroup Myself;

    [Header("按钮：只使用 TouchUIButton")]
    public TouchUIButton NextBtn;
    public TouchUIButton AgainBtn;

    [Header("自动下一关")]
    public Text CountDownText;
    [SerializeField, Min(1f)] private float autoNextCountDown = 5f;

    [Header("结算声音（0 胜利，1 平局）")]
    public AudioSource _audioSource;
    public AudioClip[] audioClip = new AudioClip[2];

    [Header("胜利装饰（可选：建议拖结算面板内部的 UI 对象）")]
    public GameObject VectorEff;

    [Header("结算背景（0 左胜，1 右胜，2 平局）")]
    public Image EndPanelImage;
    public Sprite[] EndPanelSprite = new Sprite[3];

    [Header("结算文字")]
    public Text ResultText;
    public Text EncouragementText;

    [Header("比分与胜负标记")]
    public GameObject EqualSign;
    public GameObject[] CheckmarkBackground = new GameObject[2];
    public GameObject[] CheckmarkIcon = new GameObject[2];

    [Tooltip("当不是最后一关的时候显示：进入下一关，当已经是最后一关的时候显示：返回首页")]
    public Text NextLevelText;

    [Header("入场与离场速度（使用真实时间，不受暂停影响）")]
    [Min(0.1f)] public float BackgroundDuration = 0.48f;
    [Min(0.1f)] public float ElementDuration = 0.38f;
    [Min(0.05f)] public float ExitDuration = 0.20f;
    [Range(0.5f, 1f)] public float BackgroundStartScale = 0.88f;

    [Header("对应SceneControl里面的SceneDatas的顺序，第五关结算的时候，先播放胜利/失败音效，再播放这个语音，这个语音播放完成才开始倒计时返回首页")]
    public AudioClip[] audioClips_cn = new AudioClip[4];
    public AudioClip[] audioClips_en = new AudioClip[4];

    private void Awake() { Destroy(gameObject); }

    public static void Preload() { }

    // 保留旧外部引用的空接口，不执行墙面结算逻辑。
    public static void CancelForSceneExit() { }

    public void ShowResult(ResultType result, int leftScore, int rightScore) { }

}
