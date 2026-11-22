using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProbablyStolenTogether.Net;
using Steamworks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 联机面板（IMGUI，阶段 1 的临时界面）：创建房间、IP 加入、显示连接状态和 mod 差异。
    /// 面板打开时禁用游戏的 EventSystem，避免点穿到下面的游戏按钮。
    /// </summary>
    internal static class CoopPanel
    {
        private enum Page { Main, PickSlot, PickTransport, JoinIp, Status }

        public static bool IsOpen { get; private set; }

        private static Page _page = Page.Main;
        private static Rect _window;
        private static Vector2 _scroll;
        private static int _pickedSlot = -1;
        private static string _pickedSlotName = "";
        private static string _portText;
        private static string _addressText;
        private static List<SlotRow> _slots = new List<SlotRow>();
        private static List<string> _localIps;
        private static EventSystem _blockedEventSystem;
        private static GUIStyle _title, _wrap, _small;

        private struct SlotRow
        {
            public int Id;
            public string Label;
        }

        public static void Open()
        {
            IsOpen = true;
            _statusError = null;
            _portText = Config.Port.Value.ToString();
            _addressText = Config.LastJoinAddress.Value;
            _page = CoopSession.IsActive || CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed
                ? Page.Status : Page.Main;
            _localIps = null;
        }

        public static void Close()
        {
            IsOpen = false;
            if (CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed)
                CoopSession.ClearStatus();
        }

        public static void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        public static void Update()
        {
            // 面板打开时挡住游戏输入
            var es = EventSystem.current;
            if (IsOpen)
            {
                if (es != null && es.enabled)
                {
                    es.enabled = false;
                    _blockedEventSystem = es;
                }
            }
            else if (_blockedEventSystem != null)
            {
                _blockedEventSystem.enabled = true;
                _blockedEventSystem = null;
            }
        }

        public static void OnGUI()
        {
            if (!IsOpen) return;
            EnsureStyles();
            float s = Overlay.UiScale;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1));
            float vw = Screen.width / s, vh = Screen.height / s;

            // 半透明遮罩
            var oldColor = GUI.color;
            GUI.color = new Color(0, 0, 0, 0.55f);
            GUI.DrawTexture(new Rect(0, 0, vw, vh), Texture2D.whiteTexture);
            GUI.color = oldColor;

            float w = 560, h = 520;
            _window = new Rect((vw - w) / 2, (vh - h) / 2, w, h);
            GUI.Window(0x504754, _window, DrawWindow, ModInfo.Name + "  v" + ModInfo.Version);
            GUI.matrix = oldMatrix;
        }

        private static void DrawWindow(int id)
        {
            GUILayout.Space(6);
            switch (_page)
            {
                case Page.Main: DrawMain(); break;
                case Page.PickSlot: DrawPickSlot(); break;
                case Page.PickTransport: DrawPickTransport(); break;
                case Page.JoinIp: DrawJoinIp(); break;
                case Page.Status: DrawStatus(); break;
            }
        }

        // ───────────── 页面 ─────────────

        private static void DrawMain()
        {
            bool inMenu = SceneManager.GetActiveScene().name == "EmporiumMenu";
            GUILayout.Label(L.T("联机", "Co-op"), _title);
            GUILayout.Space(8);

            GUI.enabled = inMenu;
            if (GUILayout.Button(L.T("创建房间", "Host a game"), GUILayout.Height(40)))
            {
                RefreshSlots();
                _page = Page.PickSlot;
            }
            if (GUILayout.Button(L.T("IP 加入", "Join by IP"), GUILayout.Height(40)))
                _page = Page.JoinIp;
            GUI.enabled = false;
            GUILayout.Button(L.T("Steam 好友（阶段 2）", "Steam friends (stage 2)"), GUILayout.Height(40));
            GUI.enabled = true;

            if (!inMenu)
                GUILayout.Label(L.T("创建和加入房间请在主菜单进行。", "Host or join from the main menu."), _wrap);

            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("关闭", "Close"), GUILayout.Height(30))) Close();
        }

        private static void DrawPickSlot()
        {
            GUILayout.Label(L.T("第 1 步：选择存档", "Step 1: choose a save"), _title);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            if (_slots.Count == 0)
                GUILayout.Label(L.T("没有找到存档。请先在单人模式下开始一局游戏。", "No saves found. Start a game in single player first."), _wrap);
            foreach (var row in _slots)
            {
                if (GUILayout.Button(row.Label, GUILayout.Height(34)))
                {
                    _pickedSlot = row.Id;
                    _pickedSlotName = row.Label;
                    _page = Page.PickTransport;
                }
            }
            GUILayout.EndScrollView();
            if (GUILayout.Button(L.T("返回", "Back"), GUILayout.Height(30))) _page = Page.Main;
        }

        private static void DrawPickTransport()
        {
            GUILayout.Label(L.T("第 2 步：选择联机方式", "Step 2: choose connection type"), _title);
            GUILayout.Label(L.T("存档：", "Save: ") + _pickedSlotName, _wrap);
            GUILayout.Space(8);

            GUILayout.Label(L.T("IP 直连（同一局域网，或主机做了端口转发）", "Direct IP (same LAN, or host has port forwarding)"), _wrap);
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("端口", "Port"), GUILayout.Width(60));
            _portText = GUILayout.TextField(_portText ?? "", 6, GUILayout.Width(100));
            GUILayout.EndHorizontal();
            if (GUILayout.Button(L.T("用 IP 创建房间并读档", "Host via IP and load the save"), GUILayout.Height(40)))
            {
                if (int.TryParse(_portText, out int port) && port > 0 && port < 65536)
                {
                    Config.Port.Value = port;
                    Config.Save();
                    if (CoopSession.HostIp(port))
                    {
                        if (LoadSlot(_pickedSlot)) Close();
                        else _page = Page.Status;
                    }
                    else _page = Page.Status;
                }
            }

            GUILayout.Space(12);
            GUI.enabled = false;
            GUILayout.Button(L.T("用 Steam 创建房间（阶段 2）", "Host via Steam (stage 2)"), GUILayout.Height(40));
            GUI.enabled = true;

            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("返回", "Back"), GUILayout.Height(30))) _page = Page.PickSlot;
        }

        private static void DrawJoinIp()
        {
            GUILayout.Label(L.T("IP 加入", "Join by IP"), _title);
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("地址", "Address"), GUILayout.Width(60));
            _addressText = GUILayout.TextField(_addressText ?? "", 100);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("端口", "Port"), GUILayout.Width(60));
            _portText = GUILayout.TextField(_portText ?? "", 6, GUILayout.Width(100));
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            if (GUILayout.Button(L.T("连接", "Connect"), GUILayout.Height(40)))
            {
                string addr = (_addressText ?? "").Trim();
                if (addr.Length > 0 && int.TryParse(_portText, out int port) && port > 0 && port < 65536)
                {
                    Config.LastJoinAddress.Value = addr;
                    Config.Port.Value = port;
                    Config.Save();
                    CoopSession.JoinIp(addr, port);
                    _page = Page.Status;
                }
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("返回", "Back"), GUILayout.Height(30))) _page = Page.Main;
        }

        private static void DrawStatus()
        {
            GUILayout.Label(L.T("联机状态", "Co-op status"), _title);
            GUILayout.Label(CoopSession.StatusDetail, _wrap);
            if (!string.IsNullOrEmpty(_statusError)) GUILayout.Label(_statusError, _wrap);
            GUILayout.Space(6);

            if (CoopSession.IsHost)
            {
                if (_localIps == null) _localIps = LocalIPv4();
                GUILayout.Label(L.T("本机地址（告诉 P2 填这个）：", "This PC's addresses (give one to P2):"), _wrap);
                foreach (var ip in _localIps) GUILayout.Label($"   {ip} : {Config.Port.Value}", _wrap);
            }

            if (CoopSession.IsConnected)
            {
                var r = CoopSession.Remote;
                GUILayout.Label(L.T($"对方：P{r.PlayerNumber} {r.Name}，在{Sync.Presence.DescribeRemote()}，延迟 {CoopSession.PingMs} ms",
                                    $"Partner: P{r.PlayerNumber} {r.Name}, in {Sync.Presence.DescribeRemote()}, {CoopSession.PingMs} ms"), _wrap);
                if (CoopSession.IsClient)
                    GUILayout.Label(L.T("阶段 1 只同步光标。你可以自己读一个存档进入店面来看对方的光标；联机期间客机不会写入存档。",
                                        "Stage 1 only syncs cursors. You may load any save to see the partner's cursor in the shop; the client never writes saves while connected."), _small);
            }

            var reject = CoopSession.LastReject;
            if (reject != null) DrawReject(reject);

            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (CoopSession.IsActive)
            {
                if (GUILayout.Button(CoopSession.IsHost ? L.T("关闭房间", "Close room") : L.T("断开", "Disconnect"), GUILayout.Height(30)))
                    CoopSession.Leave("user");
            }
            else if (GUILayout.Button(L.T("返回", "Back"), GUILayout.Height(30)))
            {
                CoopSession.ClearStatus();
                _page = Page.Main;
            }
            if (GUILayout.Button(L.T("关闭面板", "Close panel"), GUILayout.Height(30))) Close();
            GUILayout.EndHorizontal();
        }

        private static void DrawReject(RejectInfo reject)
        {
            switch (reject.Reason)
            {
                case RejectReason.GameVersionMismatch:
                    GUILayout.Label(L.T($"主机的游戏版本：{reject.Host.GameText}\n你的游戏版本：{reject.Local.GameText}\n请两边都更新到同一版本。",
                                        $"Host game: {reject.Host.GameText}\nYour game: {reject.Local.GameText}\nUpdate both to the same version."), _wrap);
                    break;
                case RejectReason.ModVersionMismatch:
                case RejectReason.ProtocolMismatch:
                    GUILayout.Label(L.T($"主机的联机 mod：v{reject.Host.ModVersion}（协议 {reject.Host.ProtocolVersion}）\n你的联机 mod：v{reject.Local.ModVersion}（协议 {reject.Local.ProtocolVersion}）",
                                        $"Host co-op mod: v{reject.Host.ModVersion} (protocol {reject.Host.ProtocolVersion})\nYour co-op mod: v{reject.Local.ModVersion} (protocol {reject.Local.ProtocolVersion})"), _wrap);
                    break;
                case RejectReason.ModListMismatch:
                    GUILayout.Label(L.T("两边的 mod 不一致。请装好或移除下面的 mod，重启游戏后再连接（本 mod 不会自动传输或安装任何 mod）：",
                                        "Mods differ. Install or remove the mods below, restart the game, then reconnect (this mod never transfers or installs mods):"), _wrap);
                    _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(220));
                    foreach (var d in reject.ModDiffs) DrawDiffRow(d);
                    GUILayout.EndScrollView();
                    break;
            }
        }

        private static void DrawDiffRow(ModDiff d)
        {
            var m = d.Any;
            string what;
            switch (d.Kind)
            {
                case ModDiffKind.MissingOnJoiner: what = L.T($"你缺少：{m.Name} v{m.Version}", $"You are missing: {m.Name} v{m.Version}"); break;
                case ModDiffKind.ExtraOnJoiner: what = L.T($"主机没有：{m.Name} v{m.Version}（请移除或禁用）", $"Host doesn't have: {m.Name} v{m.Version} (remove/disable it)"); break;
                default: what = L.T($"版本不同：{m.Name}（主机 v{d.Host.Version}，你 v{d.Joiner.Version}）", $"Version differs: {m.Name} (host v{d.Host.Version}, you v{d.Joiner.Version})"); break;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label($"[{ModInventory.KindLabel(m.Kind)}] {what}", _wrap);
            var workshop = d.Host != null && d.Host.FromWorkshop ? d.Host : (d.Joiner != null && d.Joiner.FromWorkshop ? d.Joiner : null);
            if (workshop != null && workshop.WorkshopId != 0)
            {
                if (GUILayout.Button(L.T("工坊页面", "Workshop"), GUILayout.Width(90))) OpenWorkshopPage(workshop.WorkshopId);
            }
            GUILayout.EndHorizontal();
        }

        // ───────────── 动作 ─────────────

        private static void RefreshSlots()
        {
            _slots = new List<SlotRow>();
            try
            {
                foreach (int id in SaveUIManager.GetOrderedSlotIds())
                {
                    var p = SaveUIManager.GetPreview(id);
                    string name = p != null ? p.GetDisplayName() : L.T("存档", "Save");
                    string label = p != null
                        ? L.T($"{name} — 第 {p.dayCount} 天，{p.credit} 信用点", $"{name} — day {p.dayCount}, {p.credit} credits")
                        : $"{name} #{id}";
                    _slots.Add(new SlotRow { Id = id, Label = label });
                }
            }
            catch (Exception e)
            {
                CoopLog.Error("读取存档列表失败: " + e);
            }
        }

        /// <summary>按游戏自己的读档流程载入存档（和读档界面的 LoadSlot 一样）。</summary>
        private static bool LoadSlot(int slotId)
        {
            try
            {
                string rel = SaveFiles.Slot(slotId);
                string abs = SaveFiles.AbsolutePath(rel);
                if (!File.Exists(abs))
                {
                    CoopSession.Leave("save missing");
                    SetStatusError(L.T("存档文件不存在。", "Save file not found."));
                    return false;
                }
                if (!SaveFiles.IsSaveFileIntact(abs, out string reason))
                {
                    CoopSession.Leave("save damaged");
                    SetStatusError(L.T("存档已损坏，请先在单人模式的读档界面里处理：", "Save is damaged; open it from the normal Load menu first: ") + reason);
                    return false;
                }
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
                SetStatusError(L.T("读档失败：", "Load failed: ") + e.Message);
                return false;
            }
        }

        private static string _statusError;
        private static void SetStatusError(string msg)
        {
            _statusError = msg;
            CoopLog.Warn(msg);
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
            Application.OpenURL(url);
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
                list.Add(L.T("（读取失败：", "(failed: ") + e.Message + ")");
            }
            if (list.Count == 0) list.Add("127.0.0.1");
            return list.Distinct().ToList();
        }

        private static void EnsureStyles()
        {
            if (_title != null) return;
            _title = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
            _wrap = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14 };
            _small = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 12 };
        }
    }
}
