using System;
using System.Text;
using Steamworks;

namespace ProbablyStolenTogether.Net
{
    /// <summary>
    /// Steam 大厅：仅好友可见，最多 2 人。主机创建，客机加入后通过大厅拿到主机的 SteamID 再建 P2P 连接。
    /// 好友在 Steam 好友列表里点"加入游戏"：
    ///   - 游戏开着 → GameLobbyJoinRequested_t / GameRichPresenceJoinRequested_t → <see cref="JoinRequested"/>
    ///   - 游戏没开 → Steam 带着 "+connect_lobby &lt;id&gt;" 启动游戏 → <see cref="TryGetLaunchLobby"/>
    /// 用到的接口都不在 ModSteamGuard 的拦截名单里（邀请接口 InviteUserToLobby / ActivateGameOverlayInviteDialog 绝不调用）。
    /// </summary>
    internal static class SteamLobby
    {
        private const string DataKey = "pst";           // 标记这是本 mod 的房间
        private const string ConnectPrefix = "+connect_lobby";

        public static CSteamID Current { get; private set; } = CSteamID.Nil;
        public static bool InLobby => Current.m_SteamID != 0;
        public static string RoomCode { get; private set; } = "";

        /// <summary>从好友列表"加入游戏"或别的 Steam 途径收到的加入请求（参数是大厅 ID）。</summary>
        public static event Action<CSteamID> JoinRequested;

        private static Callback<GameLobbyJoinRequested_t> _lobbyJoinRequested;
        private static Callback<GameRichPresenceJoinRequested_t> _richPresenceJoinRequested;
        private static CallResult<LobbyCreated_t> _createResult;
        private static CallResult<LobbyEnter_t> _enterResult;
        private static Action<CSteamID> _onCreated;
        private static Action<CSteamID> _onEntered;
        private static Action<string> _onFailed;
        private static CSteamID _joining = CSteamID.Nil;

        public static bool SteamReady
        {
            get
            {
                try { return SteamManager.Initialized; }
                catch { return false; }
            }
        }

        /// <summary>注册"加入游戏"回调。Steam 初始化后调用一次即可。</summary>
        public static void Init()
        {
            if (_lobbyJoinRequested != null || !SteamReady) return;
            _lobbyJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(r =>
            {
                CoopLog.Info($"收到加入请求：好友 {r.m_steamIDFriend.m_SteamID} 的大厅 {r.m_steamIDLobby.m_SteamID}");
                JoinRequested?.Invoke(r.m_steamIDLobby);
            });
            _richPresenceJoinRequested = Callback<GameRichPresenceJoinRequested_t>.Create(r =>
            {
                string connect = r.m_rgchConnect;
                CoopLog.Info($"收到 rich presence 加入请求：好友 {r.m_steamIDFriend.m_SteamID}，connect = {connect}");
                if (TryParseConnect(connect, out var lobby)) JoinRequested?.Invoke(lobby);
            });
        }

        // ───────────── 主机：创建 ─────────────

        public static void Create(Action<CSteamID> onCreated, Action<string> onFailed)
        {
            Leave();
            _onCreated = onCreated;
            _onFailed = onFailed;
            var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 2);
            _createResult = CallResult<LobbyCreated_t>.Create(OnCreated);
            _createResult.Set(call);
            CoopLog.Info("正在创建 Steam 大厅（仅好友可见，2 人）");
        }

        private static void OnCreated(LobbyCreated_t r, bool ioFailure)
        {
            var onCreated = _onCreated;
            var onFailed = _onFailed;
            _onCreated = null;
            _onFailed = null;
            if (ioFailure || r.m_eResult != EResult.k_EResultOK)
            {
                string why = ioFailure ? "IOFailure" : r.m_eResult.ToString();
                CoopLog.Error("创建 Steam 大厅失败: " + why);
                onFailed?.Invoke(why);
                return;
            }
            Current = new CSteamID(r.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyData(Current, DataKey, "1");
            SteamMatchmaking.SetLobbyData(Current, "pst_proto", Protocol.Version.ToString());
            SteamMatchmaking.SetLobbyData(Current, "pst_mod", ModInfo.Version);
            SteamFriends.SetRichPresence("connect", ConnectPrefix + " " + Current.m_SteamID);
            RoomCode = EncodeRoomCode(Current);
            CoopLog.Info($"Steam 大厅已创建: {Current.m_SteamID}，房间码 {RoomCode}");
            onCreated?.Invoke(Current);
        }

        // ───────────── 客机：加入 ─────────────

        public static void Join(CSteamID lobby, Action<CSteamID> onEnteredWithOwner, Action<string> onFailed)
        {
            Leave();
            _joining = lobby;
            _onEntered = onEnteredWithOwner;
            _onFailed = onFailed;
            var call = SteamMatchmaking.JoinLobby(lobby);
            _enterResult = CallResult<LobbyEnter_t>.Create(OnEntered);
            _enterResult.Set(call);
            CoopLog.Info($"正在加入 Steam 大厅 {lobby.m_SteamID}");
        }

        private static void OnEntered(LobbyEnter_t r, bool ioFailure)
        {
            var onEntered = _onEntered;
            var onFailed = _onFailed;
            _onEntered = null;
            _onFailed = null;
            var lobby = new CSteamID(r.m_ulSteamIDLobby);
            var response = (EChatRoomEnterResponse)r.m_EChatRoomEnterResponse;
            if (ioFailure || response != EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                CoopLog.Warn($"加入 Steam 大厅失败: {(ioFailure ? "IOFailure" : response.ToString())}");
                onFailed?.Invoke(DescribeEnterFailure(ioFailure, response));
                return;
            }
            Current = lobby;
            if (SteamMatchmaking.GetLobbyData(lobby, DataKey) != "1")
            {
                CoopLog.Warn("加入的大厅不是本 mod 的联机房间");
                Leave();
                onFailed?.Invoke(L.T("lobby_not_coop"));
                return;
            }
            var owner = SteamMatchmaking.GetLobbyOwner(lobby);
            CoopLog.Info($"已进入 Steam 大厅 {lobby.m_SteamID}，主机 {owner.m_SteamID}");
            onEntered?.Invoke(owner);
        }

        private static string DescribeEnterFailure(bool ioFailure, EChatRoomEnterResponse r)
        {
            if (ioFailure) return L.T("lobby_error", "IOFailure");
            switch (r)
            {
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseFull: return L.T("lobby_full");
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseDoesntExist: return L.T("lobby_gone");
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseNotAllowed: return L.T("lobby_not_allowed");
                default: return L.T("lobby_error", r.ToString());
            }
        }

        // ───────────── 离开 ─────────────

        public static void Leave()
        {
            _onCreated = _onEntered = null;
            _onFailed = null;
            _createResult?.Cancel();
            _enterResult?.Cancel();
            if (!SteamReady) { Current = CSteamID.Nil; RoomCode = ""; return; }
            if (InLobby)
            {
                SteamMatchmaking.LeaveLobby(Current);
                CoopLog.Info($"离开 Steam 大厅 {Current.m_SteamID}");
            }
            Current = CSteamID.Nil;
            RoomCode = "";
            SteamFriends.ClearRichPresence();
        }

        /// <summary>主机用：这个 SteamID 是否在我的大厅里（只接受大厅成员的 P2P 连接）。</summary>
        public static bool IsMember(CSteamID id)
        {
            if (!InLobby) return false;
            int n = SteamMatchmaking.GetNumLobbyMembers(Current);
            for (int i = 0; i < n; i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(Current, i) == id) return true;
            return false;
        }

        // ───────────── 启动参数和 connect 字符串 ─────────────

        /// <summary>游戏是被 Steam "加入游戏"启动的话，命令行里会有 +connect_lobby &lt;id&gt;。</summary>
        public static bool TryGetLaunchLobby(out CSteamID lobby)
        {
            lobby = CSteamID.Nil;
            string[] args;
            try { args = Environment.GetCommandLineArgs(); }
            catch { return false; }
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], ConnectPrefix, StringComparison.OrdinalIgnoreCase) && ulong.TryParse(args[i + 1], out ulong id) && id != 0)
                {
                    lobby = new CSteamID(id);
                    return true;
                }
            }
            return false;
        }

        private static bool TryParseConnect(string connect, out CSteamID lobby)
        {
            lobby = CSteamID.Nil;
            if (string.IsNullOrEmpty(connect)) return false;
            var parts = connect.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] == ConnectPrefix && ulong.TryParse(parts[i + 1], out ulong id) && id != 0)
                {
                    lobby = new CSteamID(id);
                    return true;
                }
            }
            return false;
        }

        // ───────────── 房间码 ─────────────

        private const string Alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // 去掉了 I 和 O，避免和 1、0 搞混

        /// <summary>
        /// 大厅 ID 的低 32 位是账号号，其余部分对所有公网大厅都一样，所以只编码低 32 位，大约 7 位字符。
        /// 如果解码回来对不上（理论上不会），就退回用完整的十进制 ID。
        /// </summary>
        public static string EncodeRoomCode(CSteamID lobby)
        {
            uint account = lobby.GetAccountID().m_AccountID;
            var sb = new StringBuilder();
            do
            {
                sb.Insert(0, Alphabet[(int)(account % (uint)Alphabet.Length)]);
                account /= (uint)Alphabet.Length;
            } while (account > 0);
            string code = sb.ToString();
            if (TryDecodeRoomCode(code, out var back) && back == lobby) return code;
            return lobby.m_SteamID.ToString();
        }

        public static bool TryDecodeRoomCode(string input, out CSteamID lobby)
        {
            lobby = CSteamID.Nil;
            if (string.IsNullOrWhiteSpace(input)) return false;
            string s = input.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant().Replace('O', '0').Replace('I', '1');

            // 完整的十进制大厅 ID
            if (s.Length >= 15 && ulong.TryParse(s, out ulong full))
            {
                lobby = new CSteamID(full);
                return lobby.IsLobby();
            }

            ulong account = 0;
            foreach (char c in s)
            {
                int d = Alphabet.IndexOf(c);
                if (d < 0) return false;
                account = account * (ulong)Alphabet.Length + (ulong)d;
                if (account > uint.MaxValue) return false;
            }
            if (s.Length == 0) return false;
            lobby = new CSteamID(new AccountID_t((uint)account),
                (uint)EChatSteamIDInstanceFlags.k_EChatInstanceFlagLobby,
                EUniverse.k_EUniversePublic,
                EAccountType.k_EAccountTypeChat);
            return true;
        }
    }
}
