using System;
using ProbablyStolenTogether.Net;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>判断本机玩家当前在哪个画面，变化时通知对方。</summary>
    internal static class Presence
    {
        public static ScreenKind Screen { get; private set; } = ScreenKind.Unknown;
        public static string Detail { get; private set; } = "";

        private static ScreenKind _sentScreen = (ScreenKind)255;
        private static string _sentDetail;

        public static void Init()
        {
            CoopSession.On(MsgType.Presence, OnPresence);
            CoopSession.Connected += () => _sentScreen = (ScreenKind)255; // 连上后重发一次
        }

        public static void Update()
        {
            Detect(out var screen, out var detail);
            Screen = screen;
            Detail = detail;

            if (CoopSession.IsConnected && (screen != _sentScreen || detail != _sentDetail))
            {
                _sentScreen = screen;
                _sentDetail = detail;
                CoopSession.Send(new PresenceMsg { Screen = screen, Detail = detail }, Delivery.Reliable);
            }
        }

        private static void OnPresence(IMessage m)
        {
            var p = (PresenceMsg)m;
            var remote = CoopSession.Remote;
            if (remote == null) return;
            remote.Screen = p.Screen;
            remote.ScreenDetail = p.Detail;
        }

        private static void Detect(out ScreenKind screen, out string detail)
        {
            detail = "";
            string scene = SceneManager.GetActiveScene().name;
            if (scene == "EmporiumMenu") { screen = ScreenKind.MainMenu; return; }
            if (scene != "InventoryScene") { screen = ScreenKind.Loading; return; }

            try
            {
                var map = MapUIManager.Instance;
                if (map != null && map.Current != null)
                {
                    screen = ScreenKind.Outside;
                    detail = map.Current.GetTitle() ?? "";
                    return;
                }
                if (TransitUI.IsOpen || (map != null && map.IsInTransit)) { screen = ScreenKind.Map; return; }

                var store = StoreUIManager.Instance;
                if (store != null && store.isShootingMode) { screen = ScreenKind.Shooting; return; }
                if (store != null && store.isMagnifyingMode) { screen = ScreenKind.Magnifying; return; }

                var eod = EndOfDayUIManager.Instance;
                if (eod != null && eod.IsOpen) { screen = ScreenKind.EndOfDay; return; }
            }
            catch (Exception)
            {
                // 场景加载过程中单例可能还没就绪
            }
            screen = ScreenKind.Store;
        }

        /// <summary>两边是否在同一个画面（决定显示光标还是显示"P2 在 xxx"）。</summary>
        public static bool SameScreenAsRemote()
        {
            var r = CoopSession.Remote;
            if (r == null) return false;
            return r.Screen == Screen && (Screen != ScreenKind.Outside || r.ScreenDetail == Detail);
        }

        public static string DescribeRemote()
        {
            var r = CoopSession.Remote;
            if (r == null) return "";
            return Describe(r.Screen, r.ScreenDetail);
        }

        public static string Describe(ScreenKind s, string detail)
        {
            switch (s)
            {
                case ScreenKind.MainMenu: return L.T("主菜单", "the main menu");
                case ScreenKind.Loading: return L.T("加载中", "loading");
                case ScreenKind.Store: return L.T("店里", "the shop");
                case ScreenKind.Map: return L.T("地图", "the map");
                case ScreenKind.Outside: return string.IsNullOrEmpty(detail) ? L.T("外面", "outside") : detail;
                case ScreenKind.Shooting: return L.T("射击模式", "shooting mode");
                case ScreenKind.Magnifying: return L.T("放大镜看顾客", "magnifier view");
                case ScreenKind.EndOfDay: return L.T("结算平板", "the end-of-day tablet");
                default: return "?";
            }
        }
    }
}
