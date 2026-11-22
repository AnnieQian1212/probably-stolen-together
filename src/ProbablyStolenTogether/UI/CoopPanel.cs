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
    /// </summary>
    internal static class CoopPanel
    {
        private enum Page { Main, PickSlot, PickTransport, JoinIp, Status }

        private const string WindowId = "probably_stolen_together:coop";
        private const float ButtonWidth = 260f;

        private static CustomUIWindow _window;
        private static Page _page = Page.Main;
        private static bool _rebuilding;
        private static int _pickedSlot = -1;
        private static string _pickedSlotName = "";
        private static string _portText = "";
        private static string _addressText = "";
        private static string _statusError;
        private static List<string> _localIps;
        private static SessionState _builtState;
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
            if (CoopSession.State != _builtState)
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
                b = ui.CreateWindow(WindowId, L.T("联机", "Co-op"), inStore ? "meta" : "menu", ui.optionUIPrefab)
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
            Header(b, L.T("双人联机", "Two-player co-op"));
            b.AddLabel(L.T("和一位好友一起经营当铺。主机读取自己的存档，P2 加入后一起玩。",
                           "Run the shop together with a friend. The host loads one of their saves and P2 joins."));
            b.AddSpace(10f);
            if (!inMenu)
            {
                b.AddWarning(L.T("创建和加入房间请回到主菜单进行。", "Host or join from the main menu."));
                b.AddSpace(6f);
            }
            b.BeginColumn(8f, TextAnchor.UpperCenter);
            Button(b, L.T("创建房间", "Host a game"), () => Show(Page.PickSlot), inMenu);
            Button(b, L.T("IP 加入", "Join by IP"), () => Show(Page.JoinIp), inMenu);
            Button(b, L.T("Steam 好友（阶段 2）", "Steam friends (stage 2)"), null, enabled: false);
            b.End();
            BottomRow(b, (L.T("关闭", "Close"), Close));
        }

        private static void BuildPickSlot(CustomUIBuilder b)
        {
            Header(b, L.T("第 1 步：选择存档", "Step 1: choose a save"));
            b.AddLabel(L.T("主机读取这个存档，两人一起玩。", "The host loads this save and both of you play it."));
            b.AddSpace(6f);
            var slots = ListSlots();
            if (slots.Count == 0)
            {
                b.AddWarning(L.T("没有找到存档。请先在单人模式下开始一局游戏。", "No saves found. Start a game in single player first."));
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
            BottomRow(b, (L.T("返回", "Back"), () => Show(Page.Main)));
        }

        private static void BuildPickTransport(CustomUIBuilder b)
        {
            Header(b, L.T("第 2 步：选择联机方式", "Step 2: choose how to connect"));
            b.AddLabel(L.T("存档：", "Save: ") + _pickedSlotName);
            b.AddSpace(10f);

            b.AddHeader(L.T("IP 直连", "Direct IP"));
            b.AddLabel(L.T("适合同一局域网，或者主机做了 TCP 端口转发。", "For the same LAN, or when the host forwards the TCP port."));
            LabeledInput(b, L.T("端口", "Port"), _portText, v => _portText = v, 160f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("用 IP 创建房间", "Host via IP"), HostIp);
            b.End();

            b.AddSpace(14f);
            b.AddHeader(L.T("Steam 好友大厅", "Steam friends lobby"));
            b.AddLabel(L.T("异地联机，不需要端口转发（阶段 2 开放）。", "Play over the internet without port forwarding (coming in stage 2)."));
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("用 Steam 创建房间", "Host via Steam"), null, enabled: false);
            b.End();

            BottomRow(b, (L.T("返回", "Back"), () => Show(Page.PickSlot)));
        }

        private static void BuildJoinIp(CustomUIBuilder b)
        {
            Header(b, L.T("IP 加入", "Join by IP"));
            b.AddLabel(L.T("填写主机告诉你的地址和端口。", "Enter the address and port the host gave you."));
            b.AddSpace(6f);
            LabeledInput(b, L.T("地址", "Address"), _addressText, v => _addressText = v, 320f);
            LabeledInput(b, L.T("端口", "Port"), _portText, v => _portText = v, 160f);
            b.AddSpace(8f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            Button(b, L.T("连接", "Connect"), JoinIp);
            b.End();
            BottomRow(b, (L.T("返回", "Back"), () => Show(Page.Main)));
        }

        private static void BuildStatus(CustomUIBuilder b)
        {
            _builtState = CoopSession.State;
            Header(b, L.T("联机状态", "Co-op status"));
            _shownStatus = StatusText();
            b.AddLabel(_shownStatus, "status");
            if (!string.IsNullOrEmpty(_statusError)) b.AddWarning(_statusError);

            if (CoopSession.IsHost)
            {
                b.AddSpace(8f);
                if (_localIps == null) _localIps = LocalIPv4();
                b.AddLabel(L.T("本机地址（把其中一个告诉 P2）：", "This PC's addresses (give one to P2):"));
                foreach (var ip in _localIps) b.AddLabel($"    {ip} : {Config.Port.Value}");
            }

            _shownPartner = PartnerText();
            b.AddSpace(6f);
            b.AddLabel(_shownPartner, "partner");

            if (CoopSession.IsConnected && CoopSession.IsClient)
            {
                b.AddSpace(6f);
                b.AddLabel(L.T("阶段 1 只同步光标。你可以自己读一个存档进店里看对方的光标；联机期间客机不会写入存档。",
                               "Stage 1 only syncs cursors. Load any save to see your partner's cursor in the shop; the client never writes saves while connected."));
            }

            var reject = CoopSession.LastReject;
            if (reject != null) BuildReject(b, reject);

            if (CoopSession.IsActive)
                BottomRow(b,
                    (CoopSession.IsHost ? L.T("关闭房间", "Close room") : L.T("断开", "Disconnect"), () => CoopSession.Leave("user")),
                    (L.T("关闭面板", "Close panel"), Close));
            else
                BottomRow(b,
                    (L.T("返回", "Back"), () => { CoopSession.ClearStatus(); Show(Page.Main); }),
                    (L.T("关闭面板", "Close panel"), Close));
        }

        private static void BuildReject(CustomUIBuilder b, RejectInfo reject)
        {
            b.AddSpace(8f);
            switch (reject.Reason)
            {
                case RejectReason.GameVersionMismatch:
                    b.AddWarning(L.T("两边的游戏版本不同，请都更新到同一版本。", "Game versions differ; update both to the same version."));
                    b.AddLabel(L.T("主机：", "Host: ") + reject.Host.GameText);
                    b.AddLabel(L.T("你：", "You: ") + reject.Local.GameText);
                    break;
                case RejectReason.ModVersionMismatch:
                case RejectReason.ProtocolMismatch:
                    b.AddWarning(L.T("两边的联机 mod 版本不同。", "The co-op mod versions differ."));
                    b.AddLabel(L.T("主机：", "Host: ") + $"v{reject.Host.ModVersion}（{L.T("协议", "protocol")} {reject.Host.ProtocolVersion}）");
                    b.AddLabel(L.T("你：", "You: ") + $"v{reject.Local.ModVersion}（{L.T("协议", "protocol")} {reject.Local.ProtocolVersion}）");
                    break;
                case RejectReason.ModListMismatch:
                    b.AddWarning(L.T("两边的 mod 不一致。请装好或停用下面的 mod，重启游戏后再连接（本 mod 不会自动传输或安装任何 mod）。",
                                     "Your mods differ. Install or disable the mods below, restart the game, then reconnect (this mod never transfers or installs mods)."));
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
                case ModDiffKind.MissingOnJoiner: what = L.T($"你缺少：{m.Name} v{m.Version}", $"You are missing: {m.Name} v{m.Version}"); break;
                case ModDiffKind.ExtraOnJoiner: what = L.T($"主机没有：{m.Name} v{m.Version}（请停用）", $"Host doesn't have: {m.Name} v{m.Version} (disable it)"); break;
                default: what = L.T($"版本不同：{m.Name}（主机 v{d.Host.Version}，你 v{d.Joiner.Version}）", $"Version differs: {m.Name} (host v{d.Host.Version}, you v{d.Joiner.Version})"); break;
            }
            b.BeginRow(8f, TextAnchor.MiddleLeft);
            b.AddLabel(what);
            b.Last.SetFlexible(1f, 0f);
            var workshop = d.Host != null && d.Host.FromWorkshop ? d.Host : (d.Joiner != null && d.Joiner.FromWorkshop ? d.Joiner : null);
            if (workshop != null && workshop.WorkshopId != 0)
            {
                ulong wid = workshop.WorkshopId;
                b.AddButton(L.T("工坊页面", "Workshop"), () => OpenWorkshopPage(wid));
                b.Last.SetFixedWidth(160f);
            }
            b.End();
        }

        // ───────────── 文字 ─────────────

        private static string StatusText()
        {
            string s = CoopSession.StatusDetail;
            if (string.IsNullOrEmpty(s))
                s = CoopSession.IsActive ? "" : L.T("未联机", "Not connected");
            return s;
        }

        private static string PartnerText()
        {
            if (!CoopSession.IsConnected) return "";
            var r = CoopSession.Remote;
            return L.T($"对方：P{r.PlayerNumber} {r.Name}，在{Sync.Presence.DescribeRemote()}，延迟 {CoopSession.PingMs} ms",
                       $"Partner: P{r.PlayerNumber} {r.Name}, in {Sync.Presence.DescribeRemote()}, {CoopSession.PingMs} ms");
        }

        // ───────────── 动作 ─────────────

        private static bool TryParsePort(out int port)
        {
            if (int.TryParse((_portText ?? "").Trim(), out port) && port >= 1024 && port <= 65535) return true;
            _statusError = L.T("端口要在 1024 到 65535 之间。", "Port must be between 1024 and 65535.");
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

        private static void JoinIp()
        {
            _statusError = null;
            string addr = (_addressText ?? "").Trim();
            if (addr.Length == 0)
            {
                _statusError = L.T("请填写主机地址。", "Enter the host address.");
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
                    string name = p != null ? p.GetDisplayName() : L.T("存档", "Save");
                    string label = p != null
                        ? L.T($"{name} — 第 {p.dayCount} 天，{p.credit} 信用点", $"{name} — day {p.dayCount}, {p.credit} credits")
                        : $"{name} #{id}";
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
                _statusError = L.T("读档失败：", "Load failed: ") + e.Message;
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
            _statusError = L.T("Steam 叠加层不可用，请手动打开：", "Steam overlay unavailable; open manually: ") + url;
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
                list.Add(L.T("（读取失败：", "(failed: ") + e.Message + ")");
            }
            if (list.Count == 0) list.Add("127.0.0.1");
            return list.Distinct().ToList();
        }
    }
}
