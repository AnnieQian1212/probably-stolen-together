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
        private const string WindowId = "probably_stolen_together:coop";
        private const float ButtonWidth = 260f;

        private static CustomUIWindow _window;
        private static bool _rebuilding;
        private static string _statusError;
        private static SessionState _builtState;
        private static string _builtRoomCode = "";
        private static string _shownStatus, _shownPartner;

        public static bool IsOpen => _window != null && _window.IsAlive;

        /// <summary>
        /// 主菜单"联机"按钮。已经在联机（或刚失败、被拒）就显示状态页；
        /// 否则显示"加入房间""创建房间"两个按钮（用户 2026-11-27）。
        /// </summary>
        public static void Open()
        {
            _statusError = null;
            bool showStatus = CoopSession.IsActive || CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed;
            if (showStatus) { ShowStatus(); return; }
            if (SceneManager.GetActiveScene().name != "EmporiumMenu") return;
            if (!SteamLobby.SteamReady)
            {
                _statusError = L.T("sess_steam_unavailable");
                ShowStatus();
                return;
            }
            ShowMain();
        }

        // 首页开着（不是状态页）：每帧的状态刷新不碰它
        private static bool _mainShown;

#if COOP_DEV
        internal static bool DevMainShown => _mainShown && IsOpen;
        /// <summary>自动测试用：点"创建房间"。</summary>
        internal static void DevShowPickSlot() => OpenGameLoadScreen();
#endif

        private static void ShowMain()
        {
            var ui = CustomUIManager.Instance;
            if (ui == null) return;
            _rebuilding = true;
            CustomUIBuilder b;
            try
            {
                b = ui.CreateWindow(WindowId, L.T("panel_title"), "menu", ui.optionUIPrefab)
                      .SetCloseOnEscape(true)
                      .OnClose(OnClosed);
            }
            finally { _rebuilding = false; }
            b.AddSpace(10f);
            // 两个按钮并排（用户 2026-11-27）；说明写在下面
            b.BeginRow(16f, TextAnchor.MiddleCenter);
            b.AddFlexibleSpace();
            // 加入房间：打开 Steam 好友列表，从好友那里"加入游戏"（邀请接口会被游戏拦截，只能这样）
            Button(b, L.T("main_join"), () => { Close(); OpenFriendsList(); });
            Button(b, L.T("main_host"), OpenGameLoadScreen);
            b.AddFlexibleSpace();
            b.End();
            b.AddSpace(10f);
            b.AddLabel(L.T("main_host_note"));
            BottomRow(b, (L.T("btn_close"), Close));
            _window = b.Show();
            _mainShown = true;
        }

        public static void Close()
        {
            if (IsOpen) _window.Close();
            _window = null;
        }

        // ───────────── 创建房间：借用游戏自己的读档界面选存档 ─────────────

        /// <summary>
        /// 正在用游戏的读档界面给"创建房间"选存档。这期间在读档界面里点"读取"，
        /// 会先建 Steam 房间、建好后再按游戏原来的方式读档（见 HostPick_LoadSlot 补丁）。
        /// </summary>
        internal static bool PickingSaveForRoom { get; private set; }

        /// <summary>
        /// 打开游戏自己的读档界面（和主菜单"读取存档"一模一样，用户 2026-11-23 要求存档列表格式和官方一致）。
        /// 游戏自己的检查（存档丢了、损坏、语言不同、试玩版存档）照常进行，只换掉最后读档的那一步。
        /// </summary>
        private static void OpenGameLoadScreen()
        {
            Close();
            PickingSaveForRoom = true;
            LoadGameUI.Open();
            if (!LoadGameUI.IsOpen)
            {
                PickingSaveForRoom = false;
                CoopLog.Warn("读档界面没打开");
            }
        }

        /// <summary>读档界面里选好了存档（补丁调用）。返回 true = 已经接手，游戏不要自己读档。</summary>
        internal static bool OnGameLoadPicked(int slotId, string file)
        {
            if (!PickingSaveForRoom) return false;
            // 点的是展开后某一天那一行（备份），不是最上面的"载入最新"：先问一下。
            // 用户 2026-11-24、11-27 两次发现存档天数倒退，查下来都是开房间时读进了较早一天的备份
            if (file != null && ShowDialogMethod != null)
            {
                int backupDay = DayOfBackup(file);
                int latestDay = -1;
                try { latestDay = SaveUIManager.GetPreview(slotId)?.dayCount ?? -1; } catch { }
                string body = L.T("load_backup_confirm", backupDay >= 0 ? backupDay.ToString() : "?", latestDay >= 0 ? latestDay.ToString() : "?");
                Action go = () => StartHosting(slotId, file);
                try
                {
                    ShowDialogMethod.Invoke(null, new object[] { L.T("main_host"), body, go, true });
                    return true;
                }
                catch (Exception e) { CoopLog.Warn("弹出备份确认框出错: " + e.Message); }
            }
            StartHosting(slotId, file);
            return true;
        }

        private static void StartHosting(int slotId, string file)
        {
            if (!PickingSaveForRoom) return;
            PickingSaveForRoom = false;
            LoadGameUI.Close();
            HostSteam(slotId, file);
        }

        // 读档界面自己的确认框（私有静态方法，名字写死）
        private static readonly System.Reflection.MethodInfo ShowDialogMethod = HarmonyLib.AccessTools.Method(typeof(LoadGameUI), "ShowDialog");

        /// <summary>备份文件名里的天数："save_3_day197_20261127-192552.es3" → 197。</summary>
        internal static int DayOfBackup(string file)
        {
            var m = System.Text.RegularExpressions.Regex.Match(file ?? "", @"_day(\d+)_");
            return m.Success && int.TryParse(m.Groups[1].Value, out int d) ? d : -1;
        }

        /// <summary>
        /// 读档界面打开时设标题：从"创建房间"打开的就叫"创建房间"（用户 2026-11-23），平常从主菜单打开的还是游戏原来的"载入游戏"。
        /// 游戏会复用同一个窗口，所以每次打开都要设一遍。
        /// </summary>
        internal static void ApplyLoadScreenTitle(LoadGameFrame frame)
        {
            if (frame == null || frame.headerTitle == null) return;
            try { frame.headerTitle.text = PickingSaveForRoom ? L.T("main_host") : LocHelper.GetLocalizedMainMenu("load_game"); }
            catch (Exception e) { CoopLog.Warn("设读档界面标题出错: " + e.Message); }
        }

        /// <summary>读档界面关掉了，没选存档：回到联机首页（加入房间 / 创建房间）。</summary>
        internal static void OnGameLoadScreenClosed()
        {
            if (!PickingSaveForRoom) return;
            PickingSaveForRoom = false;
            if (!CoopSession.IsActive) ShowMain();
        }

        /// <summary>每帧：状态页上的文字跟着会话状态刷新，状态类型变了就整页重建。</summary>
        public static void Update()
        {
            if (!IsOpen)
            {
                _window = null;
                return;
            }
            if (_mainShown) return;
            // 状态类型变了，或者 Steam 房间刚建好（房间码出来了），都整页重建
            if (CoopSession.State != _builtState || CoopSession.RoomCode != _builtRoomCode)
            {
                ShowStatus();
                return;
            }
            string status = StatusText();
            if (status != _shownStatus) { _shownStatus = status; _window.Get("status")?.SetText(status); }
            string partner = PartnerText();
            if (partner != _shownPartner) { _shownPartner = partner; _window.Get("partner")?.SetText(partner); }
        }

        // ───────────── 建窗口 ─────────────

        private static void ShowStatus()
        {
            var ui = CustomUIManager.Instance;
            if (ui == null)
            {
                CoopLog.Error("场景里没有 CustomUIManager，无法打开联机面板");
                return;
            }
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

            BuildStatus(b);
            _window = b.Show();
            _mainShown = false;
        }

        private static void OnClosed()
        {
            if (_rebuilding) return; // 换页时旧窗口被替换，不算关闭
            _window = null;
            _mainShown = false;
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

        // ───────────── 各页 ─────────────

        private static void BuildStatus(CustomUIBuilder b)
        {
            _builtState = CoopSession.State;
            _builtRoomCode = CoopSession.RoomCode;
            Header(b, L.T("status_header"));
            _shownStatus = StatusText();
            b.AddLabel(_shownStatus, "status");
            if (!string.IsNullOrEmpty(_statusError)) b.AddWarning(_statusError);

            // Steam 房间建好后：打开好友列表让对方"加入游戏"（邀请接口会被游戏拦截）。房间码加入已删掉（用户 2026-11-23）
            if (CoopSession.IsHost && CoopSession.IsSteam && !string.IsNullOrEmpty(CoopSession.RoomCode))
            {
                b.AddSpace(8f);
                b.BeginRow(12f, TextAnchor.MiddleCenter);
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
                BottomRow(b, (L.T("btn_close"), Close));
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

        private static void HostSteam(int slot, string file)
        {
            _statusError = null;
            // 大厅建好后才读档进店；建大厅期间面板显示"正在创建"
            CoopSession.HostSteam(() =>
            {
                if (LoadSlot(slot, file)) Close();
            });
            ShowStatus();
        }

        private static void OpenFriendsList()
        {
            try { SteamFriends.ActivateGameOverlay("friends"); }
            catch (Exception e) { CoopLog.Warn("打开 Steam 好友列表失败: " + e.Message); }
        }

        /// <summary>
        /// 按游戏自己的读档流程载入存档（和读档界面的 LoadSlot 一样：设置 NewGameData 后进入游戏场景）。
        /// 不做文件存在/完整性检查，因为 SaveFiles 整个类标了 [ModRestricted("files")]，而本 mod 不声明 files 能力。
        /// </summary>
        private static bool LoadSlot(int slotId, string file)
        {
            try
            {
                NewGameData.Instance.saveSlot = slotId;
                NewGameData.Instance.saveFile = file;
                CoopLog.Info($"主机读档：槽位 {slotId}，{(file == null ? "最新存档" : "备份 " + file)}");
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
            ShowStatus();
        }
    }

    // 创建房间时借用游戏的读档界面：最后读档的那一步换成"先建 Steam 房间再读档"
    [HarmonyLib.HarmonyPatch(typeof(LoadGameUI), "LoadSlot")]
    internal static class HostPick_LoadSlot
    {
        private static bool Prefix(int slotId, string file) => !CoopPanel.OnGameLoadPicked(slotId, file);
    }

    [HarmonyLib.HarmonyPatch(typeof(LoadGameUI), nameof(LoadGameUI.Open))]
    internal static class HostPick_Title
    {
        // 读档界面的框架对象是私有静态字段，名字写死（游戏的扫描器要求反射目标能静态确定）
        private static readonly System.Reflection.FieldInfo FrameField = HarmonyLib.AccessTools.Field(typeof(LoadGameUI), "frame");

        private static void Postfix() => CoopPanel.ApplyLoadScreenTitle(FrameField?.GetValue(null) as LoadGameFrame);
    }

    [HarmonyLib.HarmonyPatch(typeof(LoadGameUI), "OnWindowClosed")]
    internal static class HostPick_Closed
    {
        private static void Postfix() => CoopPanel.OnGameLoadScreenClosed();
    }
}
