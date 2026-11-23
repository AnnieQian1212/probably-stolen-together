using ProbablyStolenTogether.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 断线处理：
    /// - 客机掉线：主机显示"等待 P2 重连"窗口和 60 秒倒计时，挡住店里的操作、停下每秒的物品模拟（游戏没有暂停，用这个代替）。
    ///   主机可以随时点"不等了"继续单人玩；客机在倒计时内或之后重新加入，都用完整快照恢复。
    /// - 主机掉线：客机提示后回主菜单（客机不写任何存档）。
    /// </summary>
    internal static class DisconnectFlow
    {
        private const float WaitSeconds = 60f;
        private const string WindowId = "probably_stolen_together:wait";

        public static bool HostWaiting { get; private set; }
        private static float _waitUntil;
        private static bool _clientWasInWorld;
        private static CustomUIWindow _window;
        private static int _shownSeconds = -1;

        public static void Init()
        {
            CoopSession.RemoteLeft += OnRemoteLeft;
            CoopSession.Connected += () => { if (HostWaiting) StopWaiting(rejoined: true); };
        }

        public static void Update()
        {
            if (CoopSession.IsHost && CoopWorld.RemoteWorldReady) _clientWasInWorld = true;
            if (!HostWaiting) return;
            float left = _waitUntil - Time.unscaledTime;
            if (left <= 0f) { StopWaiting(rejoined: false); return; }
            int secs = Mathf.CeilToInt(left);
            if (secs != _shownSeconds && _window != null && _window.IsAlive)
            {
                _shownSeconds = secs;
                _window.Get("countdown")?.SetText(L.T("wait_countdown", secs));
            }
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
                UI.Overlay.Toast(L.T("toast_host_left_menu"), 4f);
                CoopRunner.After(2.5f, () =>
                {
                    if (CoopWorld.IsClientWorld && !CoopSession.IsConnected)
                    {
                        CoopLog.Info("主机已断开，客机回到主菜单");
                        CoopWorld.ResetSessionFlags();
                        SceneManager.LoadScene("EmporiumMenu", LoadSceneMode.Single);
                    }
                });
            }
        }

        private static void StartWaiting()
        {
            HostWaiting = true;
            _waitUntil = Time.unscaledTime + WaitSeconds;
            _shownSeconds = -1;
            CoopLog.Info("P2 掉线，等待重连 60 秒");
            try { StoreUIManager.Instance?.EnableBackingBlock(); } catch { }
            var ui = CustomUIManager.Instance;
            if (ui == null) return;
            var b = ui.CreateWindow(WindowId, L.T("wait_title"), "meta", ui.optionUIPrefab).SetCloseOnEscape(false);
            b.AddHeader(L.T("wait_header"));
            b.AddLabel(L.T("wait_countdown", (int)WaitSeconds), "countdown");
            b.AddSpace(10f);
            b.BeginRow(0f, TextAnchor.MiddleCenter);
            b.AddFlexibleSpace();
            b.AddButton(L.T("btn_stop_waiting"), () => StopWaiting(rejoined: false));
            b.Last.SetFixedWidth(300f);
            b.AddFlexibleSpace();
            b.End();
            _window = b.Show();
        }

        private static void StopWaiting(bool rejoined)
        {
            if (!HostWaiting) return;
            HostWaiting = false;
            CoopLog.Info(rejoined ? "P2 重新连上了" : "不再等待 P2，继续单人玩（P2 之后仍可重新加入）");
            try { StoreUIManager.Instance?.DisableBackingBlock(); } catch { }
            if (_window != null && _window.IsAlive) _window.Close();
            _window = null;
            if (!rejoined) UI.Overlay.Toast(L.T("toast_continue_solo"), 3f);
        }
    }
}
