using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace ProbablyStolenTogether.Net
{
    /// <summary>
    /// Steam P2P 传输层：ISteamNetworking（SendP2PPacket / ReadP2PPacket），允许走 Steam 中转，不需要端口转发。
    /// 选这套老接口是因为它直接收发 byte[]；新的 SteamNetworkingSockets 收消息要用 Marshal，会被游戏的 mod 扫描器归为 native 能力。
    ///
    /// 每个包第一个字节是包类型：Hello/HelloAck 建立连接（相当于 TCP 的魔数交换），Data 承载会话消息，Bye 主动断开。
    /// 主机只接受 <see cref="AcceptFrom"/> 允许的 SteamID（也就是自己大厅里的成员）。
    /// 注意：可靠包最大约 1MB，不可靠包约 1200 字节。更大的消息由这一层自动拆成多个 Fragment 包，对方收齐后再交给会话层。
    /// </summary>
    public sealed class SteamP2PTransport : ITransport
    {
        private const int Channel = 0;
        // 对方读大存档、载入场景时会十几秒收不到任何消息，不能当成掉线
        private const float TimeoutSeconds = 30f;
        private const float HelloRetrySeconds = 1f;
        private const float ConnectTimeoutSeconds = 45f;
        public const int MaxReliablePayload = 1000 * 1024;

        // 分片：一片最多 512KB；整条消息最多 64MB（防止对方发来离谱的长度占满内存）
        private const int FragmentSize = 512 * 1024;
        private const int MaxMessageBytes = 64 * 1024 * 1024;
        private const int FragmentHeader = 9; // 包类型 1 + 总长度 4 + 本片起点 4

        private enum PacketKind : byte { Hello = 1, HelloAck = 2, Data = 3, Bye = 4, Fragment = 5, Busy = 6 }

        private sealed class Peer
        {
            public int Id;
            public CSteamID SteamId;
            public bool Connected;
            public float LastReceive;
            public float StartedAt;
            public float NextHello;
            /// <summary>对方说它要忙一阵（载入场景、夜间结算），在这之前不按超时断开。</summary>
            public float GraceUntil;
            // 正在接收的大消息
            public byte[] Frag;
            public int FragGot;
        }

        private readonly Dictionary<ulong, Peer> _bySteam = new Dictionary<ulong, Peer>();
        private readonly Dictionary<int, Peer> _byId = new Dictionary<int, Peer>();
        private readonly List<Peer> _scratch = new List<Peer>();
        private byte[] _rx = new byte[64 * 1024];
        private byte[] _tx = new byte[64 * 1024];
        private Callback<P2PSessionRequest_t> _sessionRequest;
        private Callback<P2PSessionConnectFail_t> _sessionFail;
        private bool _isServer;
        private bool _active;
        private int _nextId = 1;

        /// <summary>主机：判断是否接受某个 SteamID 的连接（通常是"是否在我的大厅里"）。</summary>
        public Func<CSteamID, bool> AcceptFrom;

        public string Name => "Steam P2P";
        public bool IsActive => _active;

        public event Action<int> PeerConnected;
        public event Action<int, string> PeerDisconnected;
        public event Action<int, byte[], int, int> DataReceived;

        public static ulong SteamIdOf(ITransport t, int peerId) =>
            t is SteamP2PTransport s && s._byId.TryGetValue(peerId, out var p) ? p.SteamId.m_SteamID : 0;

        private void Begin()
        {
            SteamNetworking.AllowP2PPacketRelay(true);
            _sessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
            _sessionFail = Callback<P2PSessionConnectFail_t>.Create(OnSessionFail);
            _active = true;
        }

        public void StartHost()
        {
            _isServer = true;
            Begin();
        }

        public void Connect(CSteamID host)
        {
            _isServer = false;
            Begin();
            float now = Time.unscaledTime;
            var p = new Peer { Id = 0, SteamId = host, StartedAt = now, LastReceive = now, NextHello = now };
            _bySteam[host.m_SteamID] = p;
            InUse.Add(host.m_SteamID);
            _byId[0] = p;
        }

        // ───────────── Steam 回调 ─────────────

        private void OnSessionRequest(P2PSessionRequest_t req)
        {
            if (!_active) return;
            var remote = req.m_steamIDRemote;
            bool known = _bySteam.ContainsKey(remote.m_SteamID);
            bool allowed = known || (_isServer && (AcceptFrom == null || AcceptFrom(remote)));
            if (allowed)
            {
                SteamNetworking.AcceptP2PSessionWithUser(remote);
            }
            else
            {
                CoopLog.Warn($"拒绝了不在房间里的 SteamID {remote.m_SteamID} 的 P2P 请求");
            }
        }

        // Steam 回调是在 SteamAPI.RunCallbacks 里触发的，不在回调里直接断开（会连带销毁回调对象），留到下一次 Poll 处理
        private readonly List<(ulong steamId, string reason)> _pendingFailures = new List<(ulong, string)>();

        private void OnSessionFail(P2PSessionConnectFail_t fail)
        {
            if (!_active) return;
            _pendingFailures.Add((fail.m_steamIDRemote.m_SteamID, "P2PSessionFailed(" + fail.m_eP2PSessionError + ")"));
        }

        // ───────────── 每帧 ─────────────

        public void Poll()
        {
            if (!_active) return;
            float now = Time.unscaledTime;

            if (_pendingFailures.Count > 0)
            {
                var failures = _pendingFailures.ToArray();
                _pendingFailures.Clear();
                foreach (var (steamId, reason) in failures)
                    if (_bySteam.TryGetValue(steamId, out var failed)) Drop(failed, reason, sendBye: false);
                if (!_active) return;
            }

            // 收包
            while (_active && SteamNetworking.IsP2PPacketAvailable(out uint size, Channel))
            {
                if (size > _rx.Length) _rx = new byte[Math.Max((int)size, _rx.Length * 2)];
                if (!SteamNetworking.ReadP2PPacket(_rx, (uint)_rx.Length, out uint got, out CSteamID from, Channel)) break;
                if (got < 1) continue;
                HandlePacket(from, (int)got, now);
            }
            if (!_active) return;

            // 客机：重发 Hello 直到主机回应；超时
            _scratch.Clear();
            _scratch.AddRange(_byId.Values);
            foreach (var p in _scratch)
            {
                if (!p.Connected)
                {
                    if (now - p.StartedAt > ConnectTimeoutSeconds) { Drop(p, "Timeout", sendBye: false); continue; }
                    if (!_isServer && now >= p.NextHello)
                    {
                        p.NextHello = now + HelloRetrySeconds;
                        SendControl(p.SteamId, PacketKind.Hello);
                    }
                }
                else if (now - p.LastReceive > TimeoutSeconds && now > p.GraceUntil)
                {
                    Drop(p, "Timeout", sendBye: false);
                }
            }
        }

        private void HandlePacket(CSteamID from, int length, float now)
        {
            var kind = (PacketKind)_rx[0];
            _bySteam.TryGetValue(from.m_SteamID, out var p);

            switch (kind)
            {
                case PacketKind.Hello:
                    // 协议版本（第 2 个字节）不同时仍然建立连接，让会话层用 Hello 消息报出具体版本
                    if (!_isServer) return;
                    if (p == null)
                    {
                        if (AcceptFrom != null && !AcceptFrom(from)) return;
                        p = new Peer { Id = _nextId++, SteamId = from, StartedAt = now };
                        _bySteam[from.m_SteamID] = p;
                        InUse.Add(from.m_SteamID);
                        _byId[p.Id] = p;
                    }
                    p.LastReceive = now;
                    SendControl(from, PacketKind.HelloAck);
                    if (!p.Connected)
                    {
                        p.Connected = true;
                        PeerConnected?.Invoke(p.Id);
                    }
                    return;

                case PacketKind.HelloAck:
                    if (_isServer || p == null) return;
                    p.LastReceive = now;
                    if (!p.Connected)
                    {
                        p.Connected = true;
                        PeerConnected?.Invoke(p.Id);
                    }
                    return;

                case PacketKind.Data:
                    if (p == null || !p.Connected) return;
                    p.LastReceive = now;
                    DataReceived?.Invoke(p.Id, _rx, 1, length - 1);
                    return;

                case PacketKind.Fragment:
                    if (p == null || !p.Connected || length <= FragmentHeader) return;
                    p.LastReceive = now;
                    ReceiveFragment(p, length);
                    return;

                case PacketKind.Bye:
                    if (p != null) Drop(p, "RemoteConnectionClose", sendBye: false);
                    return;

                case PacketKind.Busy:
                    // [Busy, 协议版本, 秒数]：对方接下来主线程会卡住一阵（载入大存档、夜间结算），这段时间收不到包也不算掉线
                    if (p == null || !p.Connected || length < 3) return;
                    p.LastReceive = now;
                    p.GraceUntil = Math.Max(p.GraceUntil, now + _rx[2]);
                    return;
            }
        }

        /// <summary>
        /// 收一片大消息。同一通道的可靠包按顺序到达，所以只接受"正好接在已收部分后面"的一片；
        /// 顺序不对（例如中途有一片发送失败）就丢掉整条，不把拼错的数据交给会话层。
        /// </summary>
        private void ReceiveFragment(Peer p, int length)
        {
            int total = ReadInt(_rx, 1);
            int at = ReadInt(_rx, 5);
            int n = length - FragmentHeader;
            if (at == 0)
            {
                p.Frag = total > 0 && total <= MaxMessageBytes ? new byte[total] : null;
                p.FragGot = 0;
            }
            if (p.Frag == null || p.Frag.Length != total || at != p.FragGot || at + n > total)
            {
                CoopLog.Warn($"大消息分片不连续（总长 {total}，起点 {at}，已收 {p.FragGot}），丢弃这条消息");
                p.Frag = null;
                p.FragGot = 0;
                return;
            }
            Buffer.BlockCopy(_rx, FragmentHeader, p.Frag, at, n);
            p.FragGot += n;
            if (p.FragGot < total) return;
            var whole = p.Frag;
            p.Frag = null;
            p.FragGot = 0;
            DataReceived?.Invoke(p.Id, whole, 0, total);
        }

        private static int ReadInt(byte[] b, int at) => b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24);

        private static void WriteInt(byte[] b, int at, int v)
        {
            b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16); b[at + 3] = (byte)(v >> 24);
        }

        // ───────────── 发送 ─────────────

        private readonly byte[] _ctrl = new byte[2];

        private readonly byte[] _busy = new byte[3];

        /// <summary>告诉对方：我接下来最多 seconds 秒可能收发不了包（主线程要卡住），别按超时断开。</summary>
        public void SendBusy(int peerId, int seconds)
        {
            if (!_byId.TryGetValue(peerId, out var p) || !p.Connected) return;
            _busy[0] = (byte)PacketKind.Busy;
            _busy[1] = (byte)Protocol.Version;
            _busy[2] = (byte)Math.Max(1, Math.Min(250, seconds));
            SteamNetworking.SendP2PPacket(p.SteamId, _busy, 3, EP2PSendReliable(), Channel);
        }

        private static EP2PSend EP2PSendReliable() => EP2PSend.k_EP2PSendReliable;

        private void SendControl(CSteamID to, PacketKind kind)
        {
            _ctrl[0] = (byte)kind;
            _ctrl[1] = (byte)Protocol.Version;
            SteamNetworking.SendP2PPacket(to, _ctrl, 2, EP2PSend.k_EP2PSendReliable, Channel);
        }

        public void Send(int peerId, byte[] data, int offset, int length, Delivery delivery)
        {
            if (!_byId.TryGetValue(peerId, out var p) || !p.Connected) return;
            if (length + 1 > MaxReliablePayload)
            {
                SendFragmented(p, data, offset, length);
                return;
            }
            if (_tx.Length < length + 1) _tx = new byte[Math.Max(length + 1, _tx.Length * 2)];
            _tx[0] = (byte)PacketKind.Data;
            Buffer.BlockCopy(data, offset, _tx, 1, length);
            // 不可靠包超过约 1200 字节会被 Steam 拒收，大的自动改走可靠通道
            var mode = delivery == Delivery.Reliable || length + 1 > 1100 ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
            if (!SteamNetworking.SendP2PPacket(p.SteamId, _tx, (uint)(length + 1), mode, Channel))
                CoopLog.Warn($"SendP2PPacket 失败（{length} 字节）");
        }

        /// <summary>超过约 1MB 的消息拆成多个可靠包发送（2026-11-23 实测：加入后有 1~2MB 的物品消息被 Steam 拒收，客机就缺了东西）。</summary>
        private void SendFragmented(Peer p, byte[] data, int offset, int length)
        {
            if (length > MaxMessageBytes)
            {
                CoopLog.Error($"消息太大（{length} 字节），超过 {MaxMessageBytes} 字节上限，没有发送");
                return;
            }
            if (_tx.Length < FragmentSize + FragmentHeader) _tx = new byte[FragmentSize + FragmentHeader];
            int pieces = 0;
            for (int at = 0; at < length; at += FragmentSize)
            {
                int n = Math.Min(FragmentSize, length - at);
                _tx[0] = (byte)PacketKind.Fragment;
                WriteInt(_tx, 1, length);
                WriteInt(_tx, 5, at);
                Buffer.BlockCopy(data, offset + at, _tx, FragmentHeader, n);
                if (!SteamNetworking.SendP2PPacket(p.SteamId, _tx, (uint)(n + FragmentHeader), EP2PSend.k_EP2PSendReliable, Channel))
                {
                    CoopLog.Warn($"SendP2PPacket 失败（大消息第 {pieces + 1} 片，共 {length} 字节）");
                    return;
                }
                pieces++;
            }
            CoopLog.Info($"大消息（类型 {(data.Length > offset ? data[offset] : 0)}，{length} 字节）分 {pieces} 片发送");
        }

        public void DisconnectPeer(int peerId)
        {
            if (_byId.TryGetValue(peerId, out var p)) Drop(p, "LocalDisconnect", sendBye: true);
        }

        private void Drop(Peer p, string reason, bool sendBye)
        {
            if (!_byId.Remove(p.Id)) return;
            _bySteam.Remove(p.SteamId.m_SteamID);
            InUse.Remove(p.SteamId.m_SteamID);
            if (sendBye)
            {
                // 先发 Bye，过一会儿再关会话，避免 Bye 还没发出去会话就被关掉
                SendControl(p.SteamId, PacketKind.Bye);
                CloseSessionLater(p.SteamId);
            }
            else
            {
                SteamNetworking.CloseP2PSessionWithUser(p.SteamId);
            }
            // 客机：没连上也要通知（连接失败）；主机：只通知已经连上的
            if (p.Connected || !_isServer) PeerDisconnected?.Invoke(_isServer ? p.Id : -1, reason);
        }

        /// <summary>所有传输实例当前正在用的远端 SteamID，延迟关会话前检查，避免把刚重连的新会话关掉。</summary>
        private static readonly HashSet<ulong> InUse = new HashSet<ulong>();

        private static void CloseSessionLater(CSteamID id)
        {
            CoopRunner.After(1.5f, () =>
            {
                if (InUse.Contains(id.m_SteamID)) return;
                try { SteamNetworking.CloseP2PSessionWithUser(id); } catch { }
            });
        }

        public int GetPing(int peerId) => -1;

        public void Shutdown()
        {
            if (!_active) return;
            foreach (var p in new List<Peer>(_byId.Values))
            {
                SendControl(p.SteamId, PacketKind.Bye);
                CloseSessionLater(p.SteamId);
            }
            _byId.Clear();
            foreach (var id in _bySteam.Keys) InUse.Remove(id);
            _bySteam.Clear();
            _sessionRequest?.Dispose();
            _sessionFail?.Dispose();
            _sessionRequest = null;
            _sessionFail = null;
            _active = false;
        }
    }
}
