using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProbablyStolenTogether.Net;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 联机面板：用游戏自带的 CustomUIManager 窗口（和"模组设置"同一个模板 optionUIPrefab），
    /// 主菜单用 "menu" 层，店里用 "meta" 层。每换一页就重建一次窗口（同 id 会替换旧窗口）。
    /// 所有文字都在 Localization\zh.csv / en.csv 里，这里只写键名。
    /// </summary>
    internal static class CoopPanel
    {
        private enum Page { Main, PickSlot, PickTransport, JoinIp, JoinCode, Status }

        private const string WindowId = "probably_stolen_together:coop";
        private const float ButtonWidth = 260f;

        private static CustomUIWindow _window;
        private static Page _page = Page.Main;
        private static bool _rebuilding;
        private static int _pickedSlot = -1;
        private static string _pickedSlotName = "";
        private static string _portText = "";
        private static string _addressText = "";
        private static string _codeText = "";
        private static string _statusError;
        private static List<string> _localIps;
        private static SessionState _builtState;
        private static string _builtRoomCode = "";
        private static string _shownStatus, _shownPartner;

        public static bool IsOpen => _window != null && _window.IsAlive;

        public static void Open()
        {
            _statusError = null;
            _portText = Config.Port.Value.ToString();
            _addressText = Config.LastJoinAddress.Value;
            _localIps = null;
            bool showStatus = CoopSession.IsActive || CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed;
            Show(showStatus ? Page.Status : Page.Main);
        }

        public static void Close()
        {
            if (IsOpen) _window.Close();
            _window = null;
        }

        public static void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        /// <summary>每帧：状态页上的文字跟着会话状态刷新，状态类型变了就整页重建。</summary>
        public static void Update()
        {
            if (!IsOpen)
            {
                _window = null;
                return;
            }
            if (_page != Page.Status) return;
            // 状态类型变了，或者 Steam 房间刚建好（房间码出来了），都整页重建
            if (CoopSession.State != _builtState || CoopSession.RoomCode != _builtRoomCode)
            {
                Show(Page.Status);
                return;
            }
            string status = StatusText();
            if (status != _shownStatus) { _shownStatus = status; _window.Get("status")?.SetText(status); }
            string partner = PartnerText();
            if (partner != _shownPartner) { _shownPartner = partner; _window.Get("partner")?.SetText(partner); }
        }

        // ───────────── 建窗口 ─────────────

        private static void Show(Page page)
        {
            var ui = CustomUIManager.Instance;
            if (ui == null)
            {
                CoopLog.Error("场景里没有 CustomUIManager，无法打开联机面板");
                return;
            }
            _page = page;
            bool inStore = StoreUIManager.Instance != null;
            _rebuilding = true;
            CustomUIBuilder b;
            try
            {
                b = ui.CreateWindow(WindowId, L.T("panel_title"), inStore ? "meta" : "menu", ui.optionUIPrefab)
                      .SetCloseOnEscape(!inStore)
                      .OnClose(OnClosed);
            }
            finally { _rebuilding = false; }

            switch (page)
            {
                case Page.Main: BuildMain(b); break;
                case Page.PickSlot: BuildPickSlot(b); break;
                case Page.PickTransport: BuildPickTransport(b); break;
                case Page.JoinIp: BuildJoinIp(b); break;
                case Page.JoinCode: BuildJoinCode(b); break;
                case Page.Status: BuildStatus(b); break;
            }
            _window = b.Show();
        }

        private static void OnClosed()
        {
            if (_rebuilding) return; // 换页时旧窗口被替换，不算关闭
            _window = null;
            if (!CoopSession.IsActive) CoopSession.ClearStatus();
        }

        private static void Header(CustomUIBuilder b, string text)
        {
            b.AddHeader(text);
            b.AddSeparator(null, 2);
            b.AddSpace(6f);
        }

        private static void Button(CustomUIBuilder b, string text, Action onClick, bool enabled = true, string id = null)
        {
            b.AddButton(text, onClick ?? (() => { }), id);
            b.Last.SetFixedWidth(ButtonWidth);
            if (!enabled) b.Last.SetInteractable(false);
        }

        /// <summary>底部一行居中的按钮。</summary>
        private static void BottomRow(CustomUIBuilder b, params (string text, Action onClick)[] buttons)
        {
            b.AddFlexibleSpace();
            b.AddSeparator(null, 2);
            b.BeginRow(12f, TextAnchor.MiddleCenter);
            b.AddFlexibleSpace();
            foreach (var (text, onClick) in buttons) Button(b, text, onClick);
            b.AddFlexibleSpace();
            b.End();
        }

        private static void LabeledInput(CustomUIBuilder b, string label, string value, Action<string> set, float width)
        {
            b.BeginRow(8f, TextAnchor.MiddleLeft);
            b.AddLabel(label);
            b.Last.SetFixedWidth(140f);
            b.AddInput("", value, set, null, set);
            b.Last.SetFixedWidth(width);
            b.End();
        }

        // ───────────── 各页 ─────────────

        private static void BuildMain(CustomUIBuilder b)
        {
            bool inMenu = SceneManager.GetActiveScene().name == "EmporiumMenu";
            Header(b, L.T("main_header"));
            b.AddLabel(L.T("main_intro"));
            b.AddSpace(10f);
            if (!inMenu)
            {
                b.AddWarning(L.T("main_need_menu"));
                b.AddSpace(6f);
            }
            b.BeginColumn(8f, TextAnchor.UpperCenter);
            Button(b, L.T("main_host"), () => Show(Page.PickSlot), inMenu);
            Button(b, L.T("main_join_code"), () => Show(Page.JoinCode), inMenu);
            Button(b, L.T("main_join_ip"), () => Show(Page.JoinIp), inMenu);
            b.End();
            BottomRow(b, (L.T("btn_close"), Close));
        }

        private static void BuildPickSlot(CustomUIBuilder b)
        {
            Header(b, L.T("slot_header"));
            b.AddLabel(L.T("slot_intro"));
            b.AddSpace(6f);
            var slots = ListSlots();
            if (slots.Count == 0)
            {
                b.AddWarning(L.T("slot_none"));
            }
            else
            {
                b.BeginScrollFlexible(200f);
                foreach (var (id, label) in slots)
                {
                    int slot = id;
                    string name = label;
                    b.AddButton(label, () =>
                    {
                        _pickedSlot = slot;
                        _pickedSlotName = name;
                        Show(Page.PickTransport);
                    });
                }
                b.End();
            }
            BottomRow(b, (L.T("btn_back"), () => Show(Page.Main)));
        }

        private static void BuildPickTransport(CustomUIBuilder b)
        {
            Header(b, L.T("transport_header"));
            b.AddLabel(L.T("transport_save", _pickedSlotName));
            b.AddSpace(10f);

            // Steam 是主要方式，放在前面
            b.AddHeader(L.T("steam_header"));
            b.AddLabel(L.T("steam_desc"));
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("btn_host_steam"), HostSteam, enabled: SteamLobby.SteamReady);
            b.End();
            if (!SteamLobby.SteamReady) b.AddWarning(L.T("sess_steam_unavailable"));

            b.AddSpace(14f);
            b.AddHeader(L.T("ip_header"));
            b.AddLabel(L.T("ip_desc"));
            LabeledInput(b, L.T("label_port"), _portText, v => _portText = v, 160f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("btn_host_ip"), HostIp);
            b.End();

            BottomRow(b, (L.T("btn_back"), () => Show(Page.PickSlot)));
        }

        private static void BuildJoinIp(CustomUIBuilder b)
        {
            Header(b, L.T("join_header"));
            b.AddLabel(L.T("join_intro"));
            b.AddSpace(6f);
            LabeledInput(b, L.T("label_address"), _addressText, v => _addressText = v, 320f);
            LabeledInput(b, L.T("label_port"), _portText, v => _portText = v, 160f);
            b.AddSpace(8f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("btn_connect"), JoinIp);
            b.End();
            BottomRow(b, (L.T("btn_back"), () => Show(Page.Main)));
        }

        private static void BuildJoinCode(CustomUIBuilder b)
        {
            Header(b, L.T("code_header"));
            b.AddLabel(L.T("code_intro"));
            b.AddSpace(6f);
            LabeledInput(b, L.T("label_room_code"), _codeText, v => _codeText = v, 260f);
            b.AddSpace(8f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("btn_join_code"), JoinCode, enabled: SteamLobby.SteamReady);
            b.End();
            if (!SteamLobby.SteamReady) b.AddWarning(L.T("sess_steam_unavailable"));
            BottomRow(b, (L.T("btn_back"), () => Show(Page.Main)));
        }

        private static void BuildStatus(CustomUIBuilder b)
        {
            _builtState = CoopSession.State;
            _builtRoomCode = CoopSession.RoomCode;
            Header(b, L.T("status_header"));
            _shownStatus = StatusText();
            b.AddLabel(_shownStatus, "status");
            if (!string.IsNullOrEmpty(_statusError)) b.AddWarning(_statusError);

            // Steam 房间：房间码 + 邀请（邀请接口会被游戏拦截，所以是打开好友列表让对方"加入游戏"）
            if (CoopSession.IsHost && CoopSession.IsSteam && !string.IsNullOrEmpty(CoopSession.RoomCode))
            {
                b.AddSpace(8f);
                b.AddHeader(L.T("status_room_code", CoopSession.RoomCode));
                b.AddLabel(L.T("status_invite_hint"));
                b.BeginRow(12f, TextAnchor.MiddleCenter);
                Button(b, L.T("btn_copy_code"), CopyRoomCode);
                Button(b, L.T("btn_open_friends"), OpenFriendsList);
                b.End();
            }

            if (CoopSession.IsHost && !CoopSession.IsSteam)
            {
                b.AddSpace(8f);
                if (_localIps == null) _localIps = LocalIPv4();
                b.AddLabel(L.T("status_local_ips"));
                foreach (var ip in _localIps) b.AddLabel($"    {ip} : {Config.Port.Value}");
            }

            _shownPartner = PartnerText();
            b.AddSpace(6f);
            // 自己是谁（连上后左上角不再常驻显示，这里补上）；连接状态一变整页会重建，所以不用每帧刷新
            if (CoopSession.IsConnected)
                b.AddLabel(L.T("status_me", CoopSession.LocalPlayerNumber,
                    CoopSession.IsHost ? L.T("hud_role_host") : L.T("hud_role_client")));
            b.AddLabel(_shownPartner, "partner");

            if (CoopSession.IsConnected && CoopSession.IsClient)
            {
                b.AddSpace(6f);
                b.AddLabel(L.T("status_client_note"));
            }

            var reject = CoopSession.LastReject;
            if (reject != null) BuildReject(b, reject);

            if (CoopSession.IsActive)
                BottomRow(b,
                    (CoopSession.IsHost ? L.T("btn_close_room") : L.T("btn_disconnect"), () => CoopSession.Leave("user")),
                    (L.T("btn_close_panel"), Close));
            else
                BottomRow(b,
                    (L.T("btn_back"), () => { CoopSession.ClearStatus(); Show(Page.Main); }),
                    (L.T("btn_close_panel"), Close));
        }

        private static void BuildReject(CustomUIBuilder b, RejectInfo reject)
        {
            b.AddSpace(8f);
            switch (reject.Reason)
            {
                case RejectReason.GameVersionMismatch:
                    b.AddWarning(L.T("reject_game_version_detail"));
                    b.AddLabel(L.T("reject_host_line", reject.Host.GameText));
                    b.AddLabel(L.T("reject_you_line", reject.Local.GameText));
                    break;
                case RejectReason.ModVersionMismatch:
                case RejectReason.ProtocolMismatch:
                    b.AddWarning(L.T("reject_mod_version_detail"));
                    b.AddLabel(L.T("reject_host_line", L.T("mod_version_line", reject.Host.ModVersion, reject.Host.ProtocolVersion)));
                    b.AddLabel(L.T("reject_you_line", L.T("mod_version_line", reject.Local.ModVersion, reject.Local.ProtocolVersion)));
                    break;
                case RejectReason.ModListMismatch:
                    b.AddWarning(L.T("reject_mod_list_detail"));
                    b.BeginScrollFlexible(160f);
                    foreach (var d in reject.ModDiffs) BuildDiffRow(b, d);
                    b.End();
                    break;
            }
        }

        private static void BuildDiffRow(CustomUIBuilder b, ModDiff d)
        {
            var m = d.Any;
            string what;
            switch (d.Kind)
            {
                case ModDiffKind.MissingOnJoiner: what = L.T("diff_missing", m.Name, m.Version); break;
                case ModDiffKind.ExtraOnJoiner: what = L.T("diff_extra", m.Name, m.Version); break;
                default: what = L.T("diff_version", m.Name, d.Host.Version, d.Joiner.Version); break;
            }
            what += m.FromWorkshop ? L.T("diff_from_workshop") : L.T("diff_from_local");

            b.BeginRow(8f, TextAnchor.MiddleLeft);
            b.AddLabel(what);
            b.Last.SetFlexible(1f, 0f);
            var workshop = d.Host != null && d.Host.FromWorkshop ? d.Host : (d.Joiner != null && d.Joiner.FromWorkshop ? d.Joiner : null);
            if (workshop != null && workshop.WorkshopId != 0)
            {
                ulong wid = workshop.WorkshopId;
                b.AddButton(L.T("btn_workshop"), () => OpenWorkshopPage(wid));
                b.Last.SetFixedWidth(160f);
            }
            b.End();
        }

        // ───────────── 文字 ─────────────

        private static string StatusText()
        {
            string s = CoopSession.StatusDetail;
            if (string.IsNullOrEmpty(s))
                s = CoopSession.IsActive ? "" : L.T("status_not_connected");
            return s;
        }

        private static string PartnerText()
        {
            if (!CoopSession.IsConnected) return "";
            var r = CoopSession.Remote;
            return L.T("status_partner", r.PlayerNumber, r.Name, Sync.Presence.DescribeRemote(), CoopSession.PingMs);
        }

        // ───────────── 动作 ─────────────

        private static bool TryParsePort(out int port)
        {
            if (int.TryParse((_portText ?? "").Trim(), out port) && port >= 1024 && port <= 65535) return true;
            _statusError = L.T("err_port_range");
            return false;
        }

        private static void HostIp()
        {
            _statusError = null;
            if (!TryParsePort(out int port)) { Show(Page.Status); return; }
            Config.Port.Set(port);
            if (CoopSession.HostIp(port) && LoadSlot(_pickedSlot))
            {
                Close();
                return;
            }
            Show(Page.Status);
        }

        private static void HostSteam()
        {
            _statusError = null;
            int slot = _pickedSlot;
            // 大厅建好后才读档进店；建大厅期间面板显示"正在创建"
            CoopSession.HostSteam(() =>
            {
                if (LoadSlot(slot)) Close();
            });
            Show(Page.Status);
        }

        private static void JoinCode()
        {
            _statusError = null;
            if (!SteamLobby.TryDecodeRoomCode(_codeText, out var lobby))
            {
                _statusError = L.T("err_bad_code");
                Show(Page.Status);
                return;
            }
            CoopSession.JoinSteam(lobby);
            Show(Page.Status);
        }

        private static void CopyRoomCode()
        {
            GUIUtility.systemCopyBuffer = CoopSession.RoomCode;
            Overlay.Toast(L.T("toast_code_copied"), 2.5f);
        }

        private static void OpenFriendsList()
        {
            try { SteamFriends.ActivateGameOverlay("friends"); }
            catch (Exception e) { CoopLog.Warn("打开 Steam 好友列表失败: " + e.Message); }
        }

        private static void JoinIp()
        {
            _statusError = null;
            string addr = (_addressText ?? "").Trim();
            if (addr.Length == 0)
            {
                _statusError = L.T("err_need_address");
                Show(Page.Status);
                return;
            }
            if (!TryParsePort(out int port)) { Show(Page.Status); return; }
            Config.LastJoinAddress.Set(addr);
            Config.Port.Set(port);
            CoopSession.JoinIp(addr, port);
            Show(Page.Status);
        }

        private static List<(int id, string label)> ListSlots()
        {
            var list = new List<(int, string)>();
            try
            {
                foreach (int id in SaveUIManager.GetOrderedSlotIds())
                {
                    var p = SaveUIManager.GetPreview(id);
                    string name = p != null ? p.GetDisplayName() : L.T("slot_unnamed");
                    string label = p != null ? L.T("slot_label", name, p.dayCount, p.credit) : $"{name} #{id}";
                    list.Add((id, label));
                }
            }
            catch (Exception e)
            {
                CoopLog.Error("读取存档列表失败: " + e);
            }
            return list;
        }

        /// <summary>
        /// 按游戏自己的读档流程载入存档（和读档界面的 LoadSlot 一样：设置 NewGameData 后进入游戏场景）。
        /// 不做文件存在/完整性检查，因为 SaveFiles 整个类标了 [ModRestricted("files")]，而本 mod 不声明 files 能力。
        /// </summary>
        private static bool LoadSlot(int slotId)
        {
            try
            {
                NewGameData.Instance.saveSlot = slotId;
                NewGameData.Instance.saveFile = null;
                CoopLog.Info($"主机读档：槽位 {slotId}");
                MainMenuUIController.Instance.StartNewGameClick();
                return true;
            }
            catch (Exception e)
            {
                CoopLog.Error("读档失败: " + e);
                CoopSession.Leave("load failed");
                _statusError = L.T("err_load_failed", e.Message);
                return false;
            }
        }

        private static void OpenWorkshopPage(ulong workshopId)
        {
            string url = "https://steamcommunity.com/sharedfiles/filedetails/?id=" + workshopId;
            try
            {
                if (SteamManager.Initialized && SteamUtils.IsOverlayEnabled())
                {
                    SteamFriends.ActivateGameOverlayToWebPage(url, EActivateGameOverlayToWebPageMode.k_EActivateGameOverlayToWebPageMode_Default);
                    return;
                }
            }
            catch (Exception e)
            {
                CoopLog.Warn("打开 Steam 叠加层失败: " + e.Message);
            }
            // 官方 mod 不能自己开浏览器（带计算参数的 OpenURL 会被扫描器标记），叠加层不可用时只显示链接
            _statusError = L.T("err_overlay", url);
            Show(Page.Status);
        }

        private static List<string> LocalIPv4()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                            list.Add($"{addr.Address}  ({ni.Name})");
                }
            }
            catch (Exception e)
            {
                list.Add(L.T("err_ip_list", e.Message));
            }
            if (list.Count == 0) list.Add("127.0.0.1");
            return list.Distinct().ToList();
        }
    }
}
