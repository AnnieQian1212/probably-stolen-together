using System;
using System.Collections.Generic;
using System.Linq;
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
        private enum Page { Main, PickSlot, JoinCode, Status }

        private const string WindowId = "probably_stolen_together:coop";
        private const float ButtonWidth = 260f;

        private static CustomUIWindow _window;
        private static Page _page = Page.Main;
        private static bool _rebuilding;
        private static string _codeText = "";
        private static string _statusError;
        private static SessionState _builtState;
        private static string _builtRoomCode = "";
        private static string _shownStatus, _shownPartner;

        public static bool IsOpen => _window != null && _window.IsAlive;

        public static void Open()
        {
            _statusError = null;
            bool showStatus = CoopSession.IsActive || CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed;
            Show(showStatus ? Page.Status : Page.Main);
        }

        public static void Close()
        {
            if (IsOpen) _window.Close();
            _window = null;
        }

#if COOP_DEV
        /// <summary>自动测试用：直接打开选存档那一页（开窗口测试时给人看格式）。</summary>
        internal static void DevShowPickSlot()
        {
            Open();
            Show(Page.PickSlot);
        }
#endif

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
            b.AddSpace(10f);
            b.BeginColumn(8f, TextAnchor.UpperCenter);
            Button(b, L.T("main_host"), () => Show(Page.PickSlot), inMenu);
            Button(b, L.T("main_join_code"), () => Show(Page.JoinCode), inMenu);
            b.End();
            BottomRow(b, (L.T("btn_close"), Close));
        }

        private static void BuildPickSlot(CustomUIBuilder b)
        {
            Header(b, L.T("slot_header"));
            // 选好存档就直接建 Steam 房间（联机只走 Steam，用户 2026-11-23 决定删掉 IP 直连）
            if (!SteamLobby.SteamReady) b.AddWarning(L.T("sess_steam_unavailable"));
            var slots = ListSlotIds();
            if (slots.Count == 0)
            {
                b.AddWarning(L.T("slot_none"));
            }
            else
            {
                b.BeginScrollFlexible(200f);
                foreach (int id in slots) SlotRow(b, id);
                b.End();
            }
            BottomRow(b, (L.T("btn_back"), () => Show(Page.Main)));
        }

        /// <summary>
        /// 一个存档一行，内容和格式照游戏自己的读档界面（LoadGameUI 的存档条）：
        /// 开局图标、存档名、"第 X 天 | ₵信用点"、存档时间、版本，右边是游戏自己的"读取"按钮。文字和颜色都用游戏的。
        /// </summary>
        private static void SlotRow(CustomUIBuilder b, int slot)
        {
            SavePreviewData p = null;
            try { p = SaveUIManager.GetPreview(slot); } catch (Exception e) { CoopLog.Warn($"读取存档 {slot} 的预览失败: {e.Message}"); }
            string name = p != null ? p.GetDisplayName() : $"{L.T("slot_unnamed")} #{slot}";
            Action pick = () => HostSteam(slot);

            b.BeginPanel(-1f, -1f, TextAnchor.MiddleLeft, 8f, 0f);
            b.BeginRow(12f, TextAnchor.MiddleLeft);
            Sprite icon = p != null ? SlotIcon(p) : null;
            if (icon != null) b.AddImage(icon, 38f, 38f);

            b.BeginColumn(2f, TextAnchor.MiddleLeft);
            b.AddHeader(name);
            b.Last.SetTextColor(NewGameStyle.LOAD_TITLE_COLOR);
            if (p != null)
            {
                b.AddLabel(SlotDayAndMoney(p));
                b.Last.SetTextColor(NewGameStyle.LOAD_INFO_COLOR);
            }
            b.End();

            b.AddFlexibleSpace();
            if (p != null)
            {
                b.BeginColumn(2f, TextAnchor.MiddleRight);
                b.AddLabel(p.lastSaveDateTime.ToString("dd/MM/yyyy - HH:mm:ss"));
                b.Last.SetTextColor(NewGameStyle.LOAD_DATE_COLOR);
                b.AddLabel(SlotVersion(p));
                b.Last.SetTextColor(NewGameStyle.LOAD_VERSION_COLOR);
                b.End();
            }
            b.AddButton(SlotLoadLabel(), pick);
            b.Last.SetFixedWidth(160f);
            if (!SteamLobby.SteamReady) b.Last.SetInteractable(false);
            b.End();
            b.End();
        }

        // 下面几个和 LoadGameUI 里的写法一样；游戏的文字表出错时退回简单写法，不让整页建不出来
        private static string SlotDayAndMoney(SavePreviewData p)
        {
            try { return LocHelper.GetLocalizedMechanic("mech_day_label", p.dayCount) + " | " + LocHelper.GetLocalizedUI("network_ui_cost", p.credit); }
            catch { return $"{p.dayCount} | {p.credit}"; }
        }

        private static string SlotVersion(SavePreviewData p)
        {
            try { return LocHelper.GetLocalizedOrDefault("MainMenu", "load_version", "Version: {0}", p.version); }
            catch { return p.version ?? ""; }
        }

        private static string SlotLoadLabel()
        {
            try { return LocHelper.GetLocalizedMainMenu("load_button"); }
            catch { return "Load"; }
        }

        private static Sprite SlotIcon(SavePreviewData p)
        {
            try
            {
                Sprite sprite = IconProvider.Instance != null ? IconProvider.Instance.GetIcon(p.startType, p.startScenarioId) : null;
                if (sprite == null && p.startType == NewGameData.StartType.MODDED)
                {
                    var scenario = StartingScenario.Get(p.startScenarioId);
                    if (scenario != null && !string.IsNullOrEmpty(scenario.iconKey) && CustomUIManager.Instance != null)
                        sprite = CustomUIManager.Instance.GetSprite(scenario.iconKey);
                }
                return sprite;
            }
            catch { return null; }
        }

        private static void BuildJoinCode(CustomUIBuilder b)
        {
            Header(b, L.T("code_header"));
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
                b.BeginRow(12f, TextAnchor.MiddleCenter);
                Button(b, L.T("btn_copy_code"), CopyRoomCode);
                Button(b, L.T("btn_open_friends"), OpenFriendsList);
                b.End();
            }

            _shownPartner = PartnerText();
            b.AddSpace(6f);
            // 自己是谁；连接状态一变整页会重建，所以不用每帧刷新
            if (CoopSession.IsConnected)
                b.AddLabel(L.T("status_me", CoopSession.LocalPlayerNumber,
                    CoopSession.IsHost ? L.T("hud_role_host") : L.T("hud_role_client")));
            b.AddLabel(_shownPartner, "partner");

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

        /// <summary>被拒绝时的细节（拒绝原因本身在上面的状态行里）。</summary>
        private static void BuildReject(CustomUIBuilder b, RejectInfo reject)
        {
            b.AddSpace(8f);
            switch (reject.Reason)
            {
                case RejectReason.GameVersionMismatch:
                    b.AddLabel(L.T("reject_host_line", reject.Host.GameText));
                    b.AddLabel(L.T("reject_you_line", reject.Local.GameText));
                    break;
                case RejectReason.ModVersionMismatch:
                case RejectReason.ProtocolMismatch:
                    b.AddLabel(L.T("reject_host_line", L.T("mod_version_line", reject.Host.ModVersion, reject.Host.ProtocolVersion)));
                    b.AddLabel(L.T("reject_you_line", L.T("mod_version_line", reject.Local.ModVersion, reject.Local.ProtocolVersion)));
                    break;
                case RejectReason.ModListMismatch:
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
            return L.T("status_partner", r.PlayerNumber, r.Name, CoopSession.PingMs);
        }

        // ───────────── 动作 ─────────────

        private static void HostSteam(int slot)
        {
            _statusError = null;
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

        /// <summary>存档列表，顺序和游戏的读档界面一样（最近存的在前）。</summary>
        private static List<int> ListSlotIds()
        {
            try { return SaveUIManager.GetOrderedSlotIds().ToList(); }
            catch (Exception e)
            {
                CoopLog.Error("读取存档列表失败: " + e);
                return new List<int>();
            }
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
    }
}
