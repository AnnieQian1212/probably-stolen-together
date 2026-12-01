using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProbablyStolenTogether.Net
{
    public enum Role { None, Host, Client }

    public enum SessionState
    {
        Idle,
        Hosting,        // 主机：等待 P2 加入
        Connecting,     // 客机：正在连接 / 握手
        Connected,      // 双方握手完成
        Rejected,       // 客机：被主机拒绝（看 LastReject）
        Failed,         // 客机：连接失败或断开（看 StatusDetail）
    }

    public sealed class RemotePlayer
    {
        public int PeerId;
        public string Name = "";
        public ulong SteamId;
        public int PlayerNumber; // 1 = 主机，2 = 客机
        public Color Color;
        public ScreenKind Screen = ScreenKind.Unknown;
        public string ScreenDetail = "";
    }

    /// <summary>被拒绝时客机这边要显示的信息。</summary>
    public sealed class RejectInfo
    {
        public RejectReason Reason;
        public VersionInfo Host;
        public VersionInfo Local;
        public List<ModDiff> ModDiffs = new List<ModDiff>();
    }

    /// <summary>
    /// 联机会话：管理角色、传输层、握手和消息分发。最多 2 人。
    /// 功能模块用 <see cref="On"/> 订阅消息，用 <see cref="Send"/> 发消息。
    /// </summary>
    public static class CoopSession
    {
        public static readonly Color HostColor = new Color(1f, 0.62f, 0.2f);   // P1 橙色
        public static readonly Color ClientColor = new Color(0.3f, 0.75f, 1f); // P2 蓝色

        public static Role Role { get; private set; } = Role.None;
        public static SessionState State { get; private set; } = SessionState.Idle;
        public static string StatusDetail { get; private set; } = "";
        public static RejectInfo LastReject { get; private set; }
        public static RemotePlayer Remote { get; private set; }
        public static ITransport Transport { get; private set; }

        public static bool IsActive => Role != Role.None;
        public static bool IsConnected => State == SessionState.Connected && Remote != null;
        public static bool IsHost => Role == Role.Host;
        public static bool IsClient => Role == Role.Client;

        public static string LocalName => LocalIdentity.Name;
        public static Color LocalColor => IsClient ? ClientColor : HostColor;
        public static int LocalPlayerNumber => IsClient ? 2 : 1;
        public static int PingMs { get; private set; } = -1;

        // 延迟提示：超过 200ms 开始计时，连续高 6 秒才算网络卡，降到 150ms 以下才解除。
        // 一方载入画面时主线程会卡十几秒，积压的 Ping 会一起回来、算出几秒的延迟，
        // 但紧接着下一次就恢复正常，不会连续 6 秒，所以不会误报。
        private const int LagHighMs = 200, LagLowMs = 150;
        private const float LagSustainSeconds = 6f;
        private static float _lagSince = -1f;

        /// <summary>网络延迟持续偏高（左上角提示用）。</summary>
        public static bool Laggy => IsConnected && _lagSince >= 0f && Time.unscaledTime - _lagSince >= LagSustainSeconds;

        private static void OnPingSample(int ms)
        {
            PingMs = ms;
            if (ms > LagHighMs) { if (_lagSince < 0f) _lagSince = Time.unscaledTime; }
            else if (ms < LagLowMs) _lagSince = -1f;
        }

        /// <summary>握手完成（双方）。</summary>
        public static event Action Connected;
        /// <summary>对方断开（双方），参数是原因。</summary>
        public static event Action<string> RemoteLeft;

        private static readonly Dictionary<MsgType, Action<IMessage>> Handlers = new Dictionary<MsgType, Action<IMessage>>();
        private static readonly NetWriter Writer = new NetWriter();

        // 主机：已连上但还没完成握手的 peer → 连上的时间
        private static readonly Dictionary<int, float> PendingPeers = new Dictionary<int, float>();
        private static readonly List<int> PeersToDrop = new List<int>();
        private static float _nextPing;
        // 主机读大存档时主线程会卡十几秒，客机的握手要等得够久
        private const float HandshakeTimeoutSeconds = 45f;
        private static bool _prevRunInBackground;

        public static void On(MsgType type, Action<IMessage> handler)
        {
            Handlers.TryGetValue(type, out var existing);
            Handlers[type] = existing + handler;
        }

        // ───────────── 开始 / 结束 ─────────────

#if COOP_DEV
        // IP 直连只留在开发版里给自动测试用：同一台电脑上的两个测试实例用的是同一个 Steam 账号，
        // Steam 房间连不了自己。正式版只有 Steam 房间（用户 2026-11-23 决定删掉 IP 加入）。
        public static bool HostIp(int port)
        {
            if (IsActive) Leave("restart");
            var t = new TcpTransport();
            if (!t.StartHost(port))
            {
                StatusDetail = L.T("sess_listen_failed", port);
                return false;
            }
            Begin(Role.Host, t);
            State = SessionState.Hosting;
            StatusDetail = L.T("sess_waiting", port);
            CoopLog.Info($"作为主机开始监听，端口 {port}");
            return true;
        }

        public static bool JoinIp(string address, int port)
        {
            if (IsActive) Leave("restart");
            var t = new TcpTransport();
            Begin(Role.Client, t);
            State = SessionState.Connecting;
            StatusDetail = L.T("sess_connecting", address, port);
            CoopLog.Info($"作为客机连接 {address}:{port}");
            if (!t.Connect(address, port))
            {
                Fail(L.T("sess_net_init_failed"));
                return false;
            }
            return true;
        }
#endif

        // ───────────── Steam ─────────────

        public static bool IsSteam => Transport is SteamP2PTransport;
        public static string RoomCode => SteamLobby.RoomCode;

        /// <summary>主机：创建仅好友可见的 Steam 大厅。大厅建好后调用 <paramref name="onLobbyReady"/>（例如读档进店）。</summary>
        public static bool HostSteam(Action onLobbyReady)
        {
            if (IsActive) Leave("restart");
            if (!SteamLobby.SteamReady)
            {
                FailIdle(L.T("sess_steam_unavailable"));
                return false;
            }
            var t = new SteamP2PTransport { AcceptFrom = SteamLobby.IsMember };
            Begin(Role.Host, t);
            t.StartHost();
            State = SessionState.Hosting;
            StatusDetail = L.T("sess_lobby_creating");
            CoopLog.Info("作为主机创建 Steam 房间");
            SteamLobby.Create(
                lobby =>
                {
                    if (Transport != t) { SteamLobby.Leave(); return; } // 会话已经结束
                    StatusDetail = L.T("sess_waiting_steam", SteamLobby.RoomCode);
                    onLobbyReady?.Invoke();
                },
                why => CoopRunner.After(0f, () =>
                {
                    if (Transport == t) Fail(L.T("sess_lobby_failed", why));
                }));
            return true;
        }

        /// <summary>客机：加入 Steam 大厅，进去后和大厅主人建立 P2P 连接，然后走正常握手。</summary>
        public static bool JoinSteam(Steamworks.CSteamID lobby)
        {
            if (IsActive) Leave("restart");
            if (!SteamLobby.SteamReady)
            {
                FailIdle(L.T("sess_steam_unavailable"));
                return false;
            }
            var t = new SteamP2PTransport();
            Begin(Role.Client, t);
            State = SessionState.Connecting;
            StatusDetail = L.T("sess_lobby_joining");
            CoopLog.Info($"作为客机加入 Steam 房间 {lobby.m_SteamID}");
            SteamLobby.Join(lobby,
                owner =>
                {
                    if (Transport != t) { SteamLobby.Leave(); return; }
                    if (owner.m_SteamID == LocalIdentity.SteamId)
                    {
                        CoopRunner.After(0f, () => { if (Transport == t) Fail(L.T("sess_own_room")); });
                        return;
                    }
                    string hostName = Steamworks.SteamFriends.GetFriendPersonaName(owner);
                    StatusDetail = L.T("sess_connecting_steam", hostName);
                    t.Connect(owner);
                },
                why => CoopRunner.After(0f, () =>
                {
                    if (Transport == t) Fail(L.T("sess_lobby_join_failed", why));
                }));
            return true;
        }

        /// <summary>没有会话时直接显示一条失败信息（例如 Steam 没运行）。</summary>
        private static void FailIdle(string detail)
        {
            State = SessionState.Failed;
            StatusDetail = detail;
            LastReject = null;
        }

        private static void Begin(Role role, ITransport transport)
        {
            Role = role;
            Transport = transport;
            Remote = null;
            LastReject = null;
            PendingPeers.Clear();
            transport.PeerConnected += OnPeerConnected;
            transport.PeerDisconnected += OnPeerDisconnected;
            transport.DataReceived += OnData;

            // 联机期间后台也要保持运行和正常帧率（主机切到后台时同步不能变慢）
            _prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            try { EmporiumOption.Instance?.ApplyFpsCap(); } catch { }
        }

        // 网络事件回调里不能直接关闭传输层，推迟到这一轮 Poll 结束后再关
        private static bool _inPoll;
        private static string _pendingLeaveReason;
        private static SessionState? _pendingFinalState;
        private static string _pendingFinalDetail;

        /// <summary>主动离开或关闭房间。</summary>
        public static void Leave(string reason = "user")
        {
            if (!IsActive) return;
            if (_inPoll)
            {
                _pendingLeaveReason = reason;
                return;
            }
            CoopLog.Info($"结束联机会话（{reason}）");
            Sync.CoopWorld.ResetSessionFlags();
            var t = Transport;
            Transport = null;
            Role = Role.None;
            State = SessionState.Idle;
            Remote = null;
            PendingPeers.Clear();
            PingMs = -1;
            _lagSince = -1f;
            if (t != null)
            {
                t.PeerConnected -= OnPeerConnected;
                t.PeerDisconnected -= OnPeerDisconnected;
                t.DataReceived -= OnData;
                try { t.Shutdown(); } catch (Exception e) { CoopLog.Warn("关闭网络时出错: " + e.Message); }
                if (t is SteamP2PTransport)
                {
                    try { SteamLobby.Leave(); } catch (Exception e) { CoopLog.Warn("离开 Steam 大厅时出错: " + e.Message); }
                }
            }
            Application.runInBackground = _prevRunInBackground;
            try { EmporiumOption.Instance?.ApplyFpsCap(); } catch { }

            if (_pendingFinalState.HasValue)
            {
                State = _pendingFinalState.Value;
                StatusDetail = _pendingFinalDetail ?? "";
            }
            _pendingFinalState = null;
            _pendingFinalDetail = null;
        }

        /// <summary>客机：结束会话，但保留失败/拒绝信息给界面显示（LastReject 不清空）。</summary>
        private static void Fail(string detail)
        {
            _pendingFinalState = LastReject != null ? SessionState.Rejected : SessionState.Failed;
            _pendingFinalDetail = detail;
            StatusDetail = detail;
            Leave("failed");
        }

        public static void ClearStatus()
        {
            if (IsActive) return;
            State = SessionState.Idle;
            StatusDetail = "";
            LastReject = null;
        }

        // ───────────── 每帧 ─────────────

        public static void Update()
        {
            if (Transport == null) return;
            _inPoll = true;
            try { Transport.Poll(); }
            catch (Exception e) { CoopLog.Error("网络轮询出错: " + e); }
            finally { _inPoll = false; }
            if (_pendingLeaveReason != null)
            {
                string r = _pendingLeaveReason;
                _pendingLeaveReason = null;
                Leave(r);
                return;
            }

            float now = Time.unscaledTime;

            // 主机：握手超时
            if (IsHost && PendingPeers.Count > 0)
            {
                PeersToDrop.Clear();
                foreach (var kv in PendingPeers)
                    if (now - kv.Value > HandshakeTimeoutSeconds) PeersToDrop.Add(kv.Key);
                foreach (int peer in PeersToDrop)
                {
                    CoopLog.Warn($"peer {peer} {HandshakeTimeoutSeconds} 秒内没有完成握手，断开");
                    PendingPeers.Remove(peer);
                    Transport.DisconnectPeer(peer);
                }
            }

            if (IsConnected && now >= _nextPing)
            {
                _nextPing = now + 2f;
                Send(new PingMsg { SentAt = Time.realtimeSinceStartupAsDouble }, Delivery.Unreliable);
                int transportPing = Transport.GetPing(Remote.PeerId);
                if (transportPing >= 0) OnPingSample(transportPing);
            }
        }

        // ───────────── 发送 ─────────────

        /// <summary>发给对方（主机发给客机，客机发给主机）。</summary>
        /// <summary>
        /// 接下来主线程会卡住一阵（载入大存档、夜间结算、生成快照）：先告诉对方，免得对方 30 秒收不到包就按掉线处理。
        /// </summary>
        public static void NotifyBusy(int seconds)
        {
            if (!IsConnected || Transport == null) return;
            try { Transport.SendBusy(Remote.PeerId, seconds); }
            catch (Exception e) { CoopLog.Warn("发送忙碌通知失败: " + e.Message); }
        }

        public static void Send(IMessage msg, Delivery delivery)
        {
            if (Transport == null || Remote == null) return;
            SendTo(Remote.PeerId, msg, delivery);
        }

        private static void SendTo(int peerId, IMessage msg, Delivery delivery)
        {
            Writer.Reset();
            Writer.Put((byte)msg.Type);
            msg.Write(Writer);
            Transport.Send(peerId, Writer.Data, 0, Writer.Length, delivery);
        }

        // ───────────── 传输层事件 ─────────────

        private static void OnPeerConnected(int peerId)
        {
            if (IsHost)
            {
                CoopLog.Info($"peer {peerId} 已连接，等待握手");
                PendingPeers[peerId] = Time.unscaledTime;
            }
            else
            {
                CoopLog.Info("已连上主机，发送握手");
                StatusDetail = L.T("sess_checking");
                SendTo(peerId, BuildHello(), Delivery.Reliable);
            }
        }

        private static void OnPeerDisconnected(int peerId, string reason)
        {
            if (IsHost)
            {
                PendingPeers.Remove(peerId);
                if (Remote != null && Remote.PeerId == peerId)
                {
                    string name = Remote.Name;
                    CoopLog.Warn($"P2 {name} 断开: {reason}");
                    Remote = null;
                    State = SessionState.Hosting;
                    StatusDetail = L.T("sess_p2_left", name, reason);
                    RemoteLeft?.Invoke(reason);
                }
            }
            else
            {
                bool wasConnected = IsConnected;
                CoopLog.Warn($"与主机的连接断开: {reason}");
                if (wasConnected) RemoteLeft?.Invoke(reason);
                if (State == SessionState.Rejected || LastReject != null)
                    Fail(StatusDetail);
                else if (wasConnected)
                    Fail(L.T("sess_host_left", reason));
                else
                    Fail(L.T("sess_connect_failed", reason));
            }
        }

        private static void OnData(int peerId, byte[] data, int offset, int length)
        {
            if (length < 1) return;
            var reader = new NetReader(data, offset, length);
            var type = (MsgType)reader.GetByte();
            var msg = Protocol.Create(type);
            if (msg == null)
            {
                CoopLog.Warn($"收到未知消息类型 {(byte)type}，忽略");
                return;
            }
            try { msg.Read(reader); }
            catch (Exception e)
            {
                CoopLog.Error($"解析消息 {type} 失败: {e.Message}");
                return;
            }

            switch (type)
            {
                case MsgType.Hello: if (IsHost) HandleHello(peerId, (HelloMsg)msg); return;
                case MsgType.Welcome: if (IsClient) HandleWelcome(peerId, (WelcomeMsg)msg); return;
                case MsgType.Reject: if (IsClient) HandleReject((RejectMsg)msg); return;
                case MsgType.Ping: SendTo(peerId, new PongMsg { SentAt = ((PingMsg)msg).SentAt }, Delivery.Unreliable); return;
                case MsgType.Pong: OnPingSample((int)((Time.realtimeSinceStartupAsDouble - ((PongMsg)msg).SentAt) * 1000)); return;
            }

            // 握手完成之前不处理其他消息
            if (!IsConnected || peerId != Remote.PeerId) return;
            if (Handlers.TryGetValue(type, out var handler))
            {
#if COOP_DEV
                long t0 = Debugging.FrameProbe.Now();
#endif
                try { handler(msg); }
                catch (Exception e) { CoopLog.Error($"处理消息 {type} 出错: {e}"); }
#if COOP_DEV
                Debugging.FrameProbe.Add("msg " + type, t0);
#endif
            }
        }

        // ───────────── 握手 ─────────────

        public static VersionInfo LocalVersions() => new VersionInfo
        {
            ProtocolVersion = Protocol.Version,
            ModVersion = ModInfo.Version,
            GameVersion = Application.version,
            InternalVersion = PlayerStore.VERSION,
        };

        private static HelloMsg BuildHello() => new HelloMsg
        {
            Versions = LocalVersions(),
            PlayerName = LocalIdentity.Name,
            SteamId = LocalIdentity.SteamId,
            Mods = ModInventory.CollectLocal(),
            Language = LocalLanguage(),
        };

        private static string LocalLanguage()
        {
            try { return LocHelper.GetCurrentLocaleCode() ?? ""; } catch { return ""; }
        }

        /// <summary>两边游戏语言不同：对话、电话、提示是主机按主机的语言生成的整句文字，客机看到的会是主机的语言。提示一下。</summary>
        private static void WarnIfLanguageDiffers(string remote)
        {
            string local = LocalLanguage();
            if (string.IsNullOrEmpty(remote) || string.IsNullOrEmpty(local) || remote == local) return;
            CoopLog.Info($"两边游戏语言不同：本机 {local}，对方 {remote}");
            CoopRunner.After(3f, () => UI.Overlay.Toast(L.T("toast_lang_differs"), 6f));
        }

        private static void HandleHello(int peerId, HelloMsg hello)
        {
            PendingPeers.Remove(peerId);
            var local = LocalVersions();
            var hostMods = ModInventory.CollectLocal();
            RejectReason? reason = null;

            // 同一个人掉线后马上重进：主机这边还没发现旧连接已经断了（新的握手落在旧连接上，或者 Steam ID 一样）。
            // 以前会提示"房间已满"，要再试一次才进得来。现在先按掉线处理旧的，再接受这次握手。
            if (Remote != null && (Remote.PeerId == peerId || (hello.SteamId != 0 && Remote.SteamId == hello.SteamId)))
            {
                string oldName = Remote.Name;
                CoopLog.Warn($"P2 {oldName} 重新握手，按掉线后重连处理");
                Remote = null;
                State = SessionState.Hosting;
                RemoteLeft?.Invoke("Rejoin");
            }

            if (Remote != null) reason = RejectReason.RoomFull;
            else if (hello.Versions.ProtocolVersion != Protocol.Version) reason = RejectReason.ProtocolMismatch;
            else if (hello.Versions.ModVersion != local.ModVersion) reason = RejectReason.ModVersionMismatch;
            else if (hello.Versions.GameVersion != local.GameVersion || hello.Versions.InternalVersion != local.InternalVersion) reason = RejectReason.GameVersionMismatch;
            else
            {
                var diffs = ModInventory.Compare(hostMods, hello.Mods);
                if (diffs.Count > 0)
                {
                    reason = RejectReason.ModListMismatch;
                    CoopLog.Warn($"{hello.PlayerName} 的 mod 列表和主机不同（{diffs.Count} 处差异）:");
                    foreach (var d in diffs) CoopLog.Warn($"  {d.Kind}: {d.Any}");
                }
            }

            if (reason.HasValue)
            {
                CoopLog.Warn($"拒绝 {hello.PlayerName}（peer {peerId}）: {reason.Value}；对方游戏 {hello.Versions.GameText}，mod v{hello.Versions.ModVersion}，协议 {hello.Versions.ProtocolVersion}");
                SendTo(peerId, new RejectMsg { Reason = reason.Value, HostVersions = local, HostMods = hostMods }, Delivery.Reliable);
                // 给对方一点时间收到拒绝消息再断开
                var transportAtReject = Transport;
                CoopRunner.After(1.5f, () =>
                {
                    if (Transport != null && Transport == transportAtReject && (Remote == null || Remote.PeerId != peerId))
                        Transport.DisconnectPeer(peerId);
                });
                if (Remote == null)
                    StatusDetail = L.T("sess_rejected_someone", hello.PlayerName, RejectText(reason.Value));
                return;
            }

            Remote = new RemotePlayer
            {
                PeerId = peerId,
                Name = string.IsNullOrEmpty(hello.PlayerName) ? "P2" : hello.PlayerName,
                SteamId = hello.SteamId,
                PlayerNumber = 2,
                Color = ClientColor,
            };
            State = SessionState.Connected;
            StatusDetail = L.T("sess_p2_joined", Remote.Name);
            CoopLog.Info($"P2 {Remote.Name} 握手完成（peer {peerId}，SteamID {hello.SteamId}）");
            SendTo(peerId, new WelcomeMsg { HostName = LocalIdentity.Name, HostSteamId = LocalIdentity.SteamId, Language = LocalLanguage() }, Delivery.Reliable);
            WarnIfLanguageDiffers(hello.Language);
            Connected?.Invoke();
        }

        private static void HandleWelcome(int peerId, WelcomeMsg welcome)
        {
            Remote = new RemotePlayer
            {
                PeerId = peerId,
                Name = string.IsNullOrEmpty(welcome.HostName) ? "P1" : welcome.HostName,
                SteamId = welcome.HostSteamId,
                PlayerNumber = 1,
                Color = HostColor,
            };
            State = SessionState.Connected;
            StatusDetail = L.T("sess_joined", Remote.Name);
            CoopLog.Info($"握手完成，主机是 {Remote.Name}（SteamID {welcome.HostSteamId}）");
            WarnIfLanguageDiffers(welcome.Language);
            Connected?.Invoke();
        }

        private static void HandleReject(RejectMsg reject)
        {
            var info = new RejectInfo { Reason = reject.Reason, Host = reject.HostVersions, Local = LocalVersions() };
            if (reject.Reason == RejectReason.ModListMismatch)
                info.ModDiffs = ModInventory.Compare(reject.HostMods, ModInventory.CollectLocal());
            CoopLog.Warn($"被主机拒绝: {reject.Reason}；主机游戏 {reject.HostVersions.GameText}，mod v{reject.HostVersions.ModVersion}");
            foreach (var d in info.ModDiffs) CoopLog.Warn($"  {d.Kind}: {d.Any}");
            LastReject = info;
            Fail(RejectText(reject.Reason));
        }

        public static string RejectText(RejectReason r)
        {
            switch (r)
            {
                case RejectReason.RoomFull: return L.T("reject_room_full");
                case RejectReason.ProtocolMismatch: return L.T("reject_protocol");
                case RejectReason.ModVersionMismatch: return L.T("reject_mod_version");
                case RejectReason.GameVersionMismatch: return L.T("reject_game_version");
                case RejectReason.ModListMismatch: return L.T("reject_mod_list");
                case RejectReason.HandshakeTimeout: return L.T("reject_timeout");
                default: return r.ToString();
            }
        }
    }
}
