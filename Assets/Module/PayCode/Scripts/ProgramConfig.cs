using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Sirenix.OdinInspector;
using UnityEngine;

namespace Config
{
    [Serializable]
    public class ProgramData
    {
        public bool 是否显示鼠标 = true;
        public int 分辨率X = 1920;
        public int 分辨率Y = 1080;
        public PaymentModel 收费模式;
        public float 费用 = 0.01f;
        public int WallPort = 7061;
        public int FloorPort = 7060;
    }

    public enum PaymentModel { 免费模式, 付费模式 }

    // 地面只接收和保存端口配置，不提供运行时设置UI或游戏计时设置。
    [DefaultExecutionOrder(-11000)]
    public class ProgramConfig : MonoSingle<ProgramConfig>
    {
        public ProgramData programData = new ProgramData();
        public int WallPort { get { return programData.WallPort; } }
        public int FloorPort { get { return programData.FloorPort; } }
        public string ConfigPath { get { return AESEncryption.GetFilePath(File_name); } }
        private const string File_name = "ProgramConfig.txt";
        private bool savedConfiguration;
        private readonly string configurationSender = Guid.NewGuid().ToString("N");
        private long configurationPacketId;

        // 仅解码端口；墙面附带的其余字段只在原始Json回执里原样带回。
        private sealed class PortSettings
        {
            public int Version;
            public string Revision;
            public int WallPort, FloorPort;
        }

        protected override void Awake()
        {
            base.Awake();
            if (Instance != this) return;
            DontDestroyOnLoad(gameObject);
            try
            {
                string text = AESEncryption.ReadAllText(File_name);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    ProgramData loaded = JsonConvert.DeserializeObject<ProgramData>(text);
                    Validate(loaded);
                    programData = loaded;
                    savedConfiguration = true;
                }
                else
                {
#if UNITY_STANDALONE_WIN
                    string legacyPath = System.IO.Path.Combine(Application.streamingAssetsPath, File_name);
#else
                    string legacyPath = System.IO.Path.Combine(Application.persistentDataPath, File_name);
#endif
                    if (File.Exists(legacyPath))
                    {
                        ProgramData loaded = FileHandle.DeserializeObject<ProgramData>(FileHandle.ReadAllText(legacyPath), true);
                        Validate(loaded);
                        programData = loaded;
                    }
                    Persist(programData);
                    savedConfiguration = true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[ProgramConfig] 读取或保存地面配置失败，暂用当前默认值：" + ex.Message, this);
            }
        }

        private void Start()
        {
#if UNITY_STANDALONE_WIN
            Screen.SetResolution(programData.分辨率X, programData.分辨率Y, FullScreenMode.FullScreenWindow);
#endif
        }

        private static void Validate(ProgramData data)
        {
            if (data == null) throw new ArgumentException("配置不能为空。");
            if (data.WallPort < 1 || data.WallPort > 65535 || data.FloorPort < 1 || data.FloorPort > 65535) throw new ArgumentException("端口必须是1～65535的整数。");
        }

        private static void Persist(ProgramData data)
        {
            Validate(data);
            AESEncryption.WriteAllText(File_name, JsonConvert.SerializeObject(data, Formatting.Indented));
        }

        // 保留原有编辑器保存入口；不添加OnGUI。
        [Button("保存")]
        public void SaveData()
        {
            ProgramData candidate = JsonConvert.DeserializeObject<ProgramData>(JsonConvert.SerializeObject(programData));
            ApplyPorts(candidate, true);
        }

        private bool ApplyPorts(ProgramData candidate, bool forceSave = false)
        {
            UDPReceive receiver = UDPReceive.Instance;
            UDPSend sender = UDPSend.Instance;
            int oldFloorPort = receiver != null ? receiver.ListenPort : FloorPort;
            int oldWallPort = sender != null ? sender.ServerPort : WallPort;
            string peerIp = receiver != null ? receiver.ConnectedClientIp : null;
            try
            {
                Validate(candidate);
                bool portsUnchanged = candidate.WallPort == WallPort && candidate.FloorPort == FloorPort;
                if (!forceSave && savedConfiguration && portsUnchanged && receiver != null && receiver.IsListening && sender != null && sender.IsReady) return true;
                if (receiver != null && (receiver.ListenPort != candidate.FloorPort || !receiver.IsListening) && !receiver.RestartOnPort(candidate.FloorPort)) throw new IOException("地面监听端口不可用，已尝试恢复原端口。");
                if (sender != null && (sender.ServerPort != candidate.WallPort || !sender.IsReady) && !sender.RestartOnPort(candidate.WallPort)) throw new IOException("地面发送Socket重启失败。");
                Persist(candidate);
                programData = candidate;
                savedConfiguration = true;
                if (receiver != null && !string.IsNullOrEmpty(peerIp)) receiver.RememberClientIp(peerIp);
                return true;
            }
            catch (Exception ex)
            {
                if (receiver != null && receiver.ListenPort != oldFloorPort) receiver.RestartOnPort(oldFloorPort);
                if (sender != null && sender.ServerPort != oldWallPort) sender.RestartOnPort(oldWallPort);
                if (receiver != null && !string.IsNullOrEmpty(peerIp)) receiver.RememberClientIp(peerIp);
                Debug.LogWarning("[ProgramConfig] 地面端口配置未成功应用，不发送成功确认：" + ex.Message, this);
                return false;
            }
        }

        // 由UDPReceive在主线程完成配置分片重组后调用。
        public void ReceiveWallPortSettings(string json, string sourceIp)
        {
            try
            {
                PortSettings settings = JsonConvert.DeserializeObject<PortSettings>(json);
                if (settings == null || settings.Version != 1 || string.IsNullOrWhiteSpace(settings.Revision)) return;
                UDPReceive receiver = UDPReceive.Instance;
                UDPSend sender = UDPSend.Instance;
                if (receiver == null || sender == null || !receiver.isActiveAndEnabled || !sender.isActiveAndEnabled) return;
                ProgramData candidate = JsonConvert.DeserializeObject<ProgramData>(JsonConvert.SerializeObject(programData));
                candidate.WallPort = settings.WallPort;
                candidate.FloorPort = settings.FloorPort;
                if (!ApplyPorts(candidate) || !receiver.IsListening || !sender.IsReady) return;
                receiver.RememberClientIp(sourceIp);
                SendConfirmation(json, settings.WallPort, sourceIp);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[ProgramConfig] 忽略无效的墙面配置：" + ex.Message, this);
            }
        }

        private void SendConfirmation(string json, int wallPort, string sourceIp)
        {
            UDPSend sender = UDPSend.Instance;
            if (sender == null) return;
            string text = JsonConvert.SerializeObject(new { Kind = "SettingsApplied", Flow = "", Round = 0, Json = json, At = 0d, Stamp = 0 });
            int count = (text.Length + 95) / 96;
            if (count < 1 || count > 128) return;
            long id = ++configurationPacketId;
            for (int i = 0; i < count; i++)
            {
                int length = Math.Min(96, text.Length - i * 96);
                LScreenPacket packet = new LScreenPacket { Sender = configurationSender, Target = "", Id = id, Sequence = 0, Ack = 0, Part = i, Count = count, Text = text.Substring(i * 96, length) };
                sender.SendToPort(packet, wallPort, sourceIp);
            }
        }
    }
}
