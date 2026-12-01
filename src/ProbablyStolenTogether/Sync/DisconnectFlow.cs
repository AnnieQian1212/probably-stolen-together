using ProbablyStolenTogether.Net;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 断线处理：
    /// - 客机掉线：主机弹出"xxx 掉线了 / 等待重连"窗口，挡住店里的操作、停下每秒的物品模拟（游戏没有暂停，用这个代替）。
    ///   一直等到客机重新加入，或者主机关掉这个窗口继续单人玩（用户 2026-11-23：不要倒计时和"不等了"按钮，关窗口就继续玩）。
    ///   客机之后再加入，和中途加入一样用完整快照恢复。
    /// - 主机掉线：客机提示后回主菜单（客机不写任何存档）。
    /// </summary>
    internal static class DisconnectFlow
    {
        private const string WindowId = "probably_stolen_together:wait";

        public static bool HostWaiting { get; private set; }
        private static bool _clientWasInWorld;
        private static string _partnerName = "";
        private static CustomUIWindow _window;
        private static bool _closingWindow;

        public static void Init()
        {
            CoopSession.RemoteLeft += OnRemoteLeft;
            CoopSession.Connected += () => { if (HostWaiting) StopWaiting(rejoined: true); };
        }

        public static void Update()
        {
            if (CoopSession.IsHost && CoopWorld.RemoteWorldReady) _clientWasInWorld = true;
            // 掉线时 Remote 已经清空了，平时记下对方的名字
            if (CoopSession.IsConnected && CoopSession.Remote != null) _partnerName = CoopSession.Remote.Name ?? "";
        }

        private static void OnRemoteLeft(string reason)
        {
            if (CoopSession.IsHost)
            {
                if (!_clientWasInWorld || !CoopWorld.InStoreScene) return;
                _clientWasInWorld = false;
                StartWaiting();
            }
            else if (CoopWorld.IsClientWorld)
            {
                UI.Overlay.Toast(L.T("toast_host_left_menu", UI.Overlay.Colored(string.IsNullOrEmpty(_partnerName) ? "P1" : _partnerName, CoopSession.HostColor)), 4f);
                CoopRunner.After(2.5f, () =>
                {
                    if (CoopWorld.IsClientWorld && !CoopSession.IsConnected)
                    {
                        CoopLog.Info("主机已断开，客机回到主菜单");
                        CoopWorld.LeaveHostWorld();
                        SceneManager.LoadScene("EmporiumMenu", LoadSceneMode.Single);
                    }
                });
            }
        }

        /// <summary>
        /// 回到主菜单时清掉"等待重连"。场景卸载时游戏只清理窗口、不调 OnClose，
        /// 以前等待窗口开着时出了结局、直接回主菜单，HostWaiting 会一直是真，之后单人游戏的每秒物品模拟全停。
        /// </summary>
        public static void ResetState()
        {
            if (HostWaiting) CoopLog.Info("回到主菜单，清掉等待重连的状态");
            HostWaiting = false;
            _window = null;
            _clientWasInWorld = false;
        }

        private static void StartWaiting()
        {
            HostWaiting = true;
            CoopLog.Info("P2 掉线，等待重连（主机关掉窗口就继续单人玩）");
            try { StoreUIManager.Instance?.EnableBackingBlock(); } catch { }
            var ui = CustomUIManager.Instance;
            if (ui == null) return;
            string name = string.IsNullOrEmpty(_partnerName) ? "P2" : _partnerName;
            // 最上面的 overlay 层，不会被店里的其他界面盖住
            var b = ui.CreateWindow(WindowId, L.T("panel_title"), CustomUIManager.LAYER_OVERLAY, ui.optionUIPrefab, CustomUIManager.Style.Meta)
                      .SetCloseOnEscape(true)
                      .OnClose(OnWindowClosed);
            b.AddHeader(L.T("wait_header", name));
            b.AddLabel(L.T("wait_reconnecting"));
            _window = b.Show();
            UI.TopMost.Apply(_window);
            UI.UiFocus.ClearSelection();
        }

        /// <summary>主机自己关掉窗口 = 不等了，继续单人玩。</summary>
        private static void OnWindowClosed()
        {
            _window = null;
            if (!_closingWindow && HostWaiting) StopWaiting(rejoined: false);
        }

        private static void StopWaiting(bool rejoined)
        {
            if (!HostWaiting) return;
            HostWaiting = false;
            CoopLog.Info(rejoined ? "P2 重新连上了" : "不再等待 P2，继续单人玩（P2 之后仍可重新加入）");
            try { StoreUIManager.Instance?.DisableBackingBlock(); } catch { }
            if (_window != null && _window.IsAlive)
            {
                _closingWindow = true;
                try { _window.Close(); }
                finally { _closingWindow = false; }
            }
            _window = null;
        }
    }
}
