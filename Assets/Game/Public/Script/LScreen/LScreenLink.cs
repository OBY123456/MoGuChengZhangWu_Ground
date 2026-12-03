using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

// 只在主线程调用；底层继续使用项目原有 UDPSend / UDPReceive。
[DefaultExecutionOrder(-10000)]
public sealed class LScreenLink : MonoBehaviour
{
    private sealed class Pending
    {
        public List<LScreenPacket> Packets;
        public float LastSent;
    }

    private sealed class Assembly
    {
        public string[] Parts;
        public long Sequence;
        public float Created;
        public int Received;
    }

    public static LScreenLink Instance { get; private set; }
    public event Action<LScreenFrame> Received;
    public event Action PeerRestarted;
    public bool Connected { get { return !string.IsNullOrEmpty(peerId) && UDPSend.Instance != null && UDPSend.Instance.IsConnected; } }
    public double WallTime { get { return Time.realtimeSinceStartup + (LScreenBuild.IsWall ? 0d : clockOffset); } }
    public bool ClockReady { get { return LScreenBuild.IsWall || clockReady; } }

    private readonly string bootId = Guid.NewGuid().ToString("N");
    private readonly SortedDictionary<long, Pending> pending = new SortedDictionary<long, Pending>();
    private readonly Dictionary<string, Assembly> assemblies = new Dictionary<string, Assembly>();
    private readonly SortedDictionary<long, LScreenFrame> ordered = new SortedDictionary<long, LScreenFrame>();
    private string peerId;
    private long packetId, nextSequence, expectedSequence = 1;
    private float nextHello, nextPing, nextCleanup;
    private double clockOffset, bestRtt = double.MaxValue;
    private bool clockReady;
    private const int ChunkCharacters = 96;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)] private static void Bootstrap() {
        if (Instance != null) return;
        new GameObject("LScreenLink").AddComponent<LScreenLink>();
    }

    private void Awake() {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    private void Start() {
        // 让已存在于首页的网络组件优先完成 Awake，再补齐缺少的组件。
        SceneControl controller = SceneControl.Instance;
        if (UDPReceive.Instance == null) gameObject.AddComponent<UDPReceive>();
        if (UDPSend.Instance == null) gameObject.AddComponent<UDPSend>();
    }

    public static string Encode(object value) { return JsonConvert.SerializeObject(value); }
    public static T Decode<T>(string value) { return JsonConvert.DeserializeObject<T>(value); }

    public bool Send(string kind, string flow, int round, object body = null, bool reliable = true, double at = 0d, int stamp = 0) {
        if (!Connected && kind != "Hello") return false;
        LScreenFrame frame = new LScreenFrame { Kind = kind, Flow = flow, Round = round, Json = body == null ? "" : Encode(body), At = at, Stamp = stamp };
        string text = Encode(frame);
        int count = Math.Max(1, (text.Length + ChunkCharacters - 1) / ChunkCharacters);
        if (count > 128) { Debug.LogError("L幕消息过大，请检查题目配置。"); return false; }
        long sequence = reliable ? ++nextSequence : 0;
        long id = ++packetId;
        List<LScreenPacket> packets = new List<LScreenPacket>(count);
        for (int i = 0; i < count; i++)
        {
            int length = Math.Min(ChunkCharacters, text.Length - i * ChunkCharacters);
            packets.Add(new LScreenPacket { Sender = bootId, Target = kind == "Hello" ? "" : peerId, Id = id, Sequence = sequence, Part = i, Count = count, Text = text.Substring(i * ChunkCharacters, length) });
        }
        if (reliable)
        {
            if (pending.Count >= 256) { Debug.LogError("L幕可靠消息积压，暂停本次发送。"); nextSequence--; return false; }
            pending.Add(sequence, new Pending { Packets = packets, LastSent = Time.realtimeSinceStartup });
        }
        foreach (LScreenPacket packet in packets) Transmit(packet);
        return true;
    }

    private void Transmit(LScreenPacket packet) {
        if (UDPSend.Instance != null) UDPSend.Instance.TrySend(ClassEnum.LScreenPacket, packet);
    }

    public void ReceivePacket(LScreenPacket packet) {
        if (packet == null || string.IsNullOrEmpty(packet.Sender) || packet.Sender == bootId) return;
        if (!string.IsNullOrEmpty(packet.Target) && packet.Target != bootId) return;
        if (packet.Ack > 0)
        {
            if (packet.Sender == peerId) pending.Remove(packet.Ack);
            return;
        }
        if (packet.Count < 1 || packet.Count > 128 || packet.Part < 0 || packet.Part >= packet.Count || packet.Text == null || packet.Text.Length > ChunkCharacters) return;
        // 非握手消息必须来自已经确认的对端；重启前的旧包不能进入新会话。
        bool handshake = string.IsNullOrEmpty(packet.Target) && packet.Sequence == 0;
        if (!handshake && packet.Sender != peerId) return;
        if (packet.Sequence > 0 && packet.Sequence < expectedSequence) { Acknowledge(packet.Sequence); return; }
        string assemblyId = packet.Sender + ":" + packet.Id;
        if (!assemblies.TryGetValue(assemblyId, out Assembly assembly))
        {
            if (assemblies.Count >= 256) return;
            assembly = new Assembly { Parts = new string[packet.Count], Sequence = packet.Sequence, Created = Time.realtimeSinceStartup };
            assemblies.Add(assemblyId, assembly);
        }
        if (assembly.Parts.Length != packet.Count || assembly.Sequence != packet.Sequence) return;
        if (assembly.Parts[packet.Part] == null) { assembly.Parts[packet.Part] = packet.Text; assembly.Received++; }
        if (assembly.Received != packet.Count) return;
        assemblies.Remove(assemblyId);
        LScreenFrame frame;
        try { frame = Decode<LScreenFrame>(string.Concat(assembly.Parts)); }
        catch (Exception) { return; }
        if (frame == null || string.IsNullOrEmpty(frame.Kind)) return;
        if (handshake)
        {
            if (frame.Kind != "Hello") return;
            string role = Decode<string>(frame.Json);
            if (role == LScreenBuild.Role) { Debug.LogWarning("检测到同角色设备，请分别安装墙面端与地面端程序。"); return; }
            if (role != "Wall" && role != "Floor") return;
            if (peerId != packet.Sender)
            {
                bool restarted = !string.IsNullOrEmpty(peerId);
                peerId = packet.Sender;
                pending.Clear();
                ordered.Clear();
                assemblies.Clear();
                nextSequence = 0;
                expectedSequence = 1;
                clockReady = false;
                bestRtt = double.MaxValue;
                if (restarted) PeerRestarted?.Invoke();
            }
            return;
        }
        if (packet.Sequence == 0) { Deliver(frame); return; }
        if (packet.Sequence - expectedSequence > 256) return;
        Acknowledge(packet.Sequence);
        if (!ordered.ContainsKey(packet.Sequence)) ordered.Add(packet.Sequence, frame);
        while (ordered.TryGetValue(expectedSequence, out LScreenFrame next))
        {
            ordered.Remove(expectedSequence++);
            Deliver(next);
        }
    }

    private void Acknowledge(long sequence) {
        Transmit(new LScreenPacket { Sender = bootId, Target = peerId, Ack = sequence });
    }

    private void Deliver(LScreenFrame frame) {
        if (frame.Kind == "ClockPing" && LScreenBuild.IsWall) { Send("ClockPong", "", 0, frame.At, false, WallTime); return; }
        if (frame.Kind == "ClockPong" && !LScreenBuild.IsWall)
        {
            double sent = Decode<double>(frame.Json);
            double now = Time.realtimeSinceStartup;
            double rtt = now - sent;
            if (rtt >= 0d && rtt < bestRtt + 0.005d)
            {
                bestRtt = Math.Min(bestRtt, rtt);
                clockOffset = frame.At - (sent + now) * 0.5d;
                clockReady = true;
            }
            return;
        }
        Received?.Invoke(frame);
    }

    private void Update() {
        float now = Time.realtimeSinceStartup;
        if (now >= nextHello && UDPSend.Instance != null && UDPSend.Instance.IsConnected)
        {
            nextHello = now + 0.5f;
            Send("Hello", "", 0, LScreenBuild.Role, false);
        }
        if (!Connected) return;
        if (!LScreenBuild.IsWall && now >= nextPing)
        {
            nextPing = now + 0.5f;
            Send("ClockPing", "", 0, null, false, now);
        }
        foreach (Pending message in new List<Pending>(pending.Values))
        {
            if (now - message.LastSent < 0.25f) continue;
            message.LastSent = now;
            foreach (LScreenPacket packet in message.Packets) Transmit(packet);
        }
        if (now < nextCleanup) return;
        nextCleanup = now + 1f;
        foreach (string id in new List<string>(assemblies.Keys)) if (now - assemblies[id].Created > 5f) assemblies.Remove(id);
    }

    private void OnDestroy() { if (Instance == this) Instance = null; }
}
