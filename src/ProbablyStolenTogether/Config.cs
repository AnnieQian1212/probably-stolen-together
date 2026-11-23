using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>
    /// 设置：用游戏自带的 ModConfig，出现在"模组"菜单里本 mod 的设置中，
    /// 保存在 LocalLow\...\ModConfigs\probably_stolen_together.json。
    /// </summary>
    internal static class Config
    {
        private const string Section = "network";
        private const string KeysSection = "keys";

        public static ConfigEntry<int> Port;
        public static ConfigEntry<string> LastJoinAddress;
        public static ConfigEntry<int> CursorSendRate;
        public static ConfigEntry<KeyCode> PanelKey;
#if COOP_DEV
        /// <summary>测试功能，只在开发版里有。</summary>
        public static ConfigEntry<KeyCode> DumpKey;
#endif

        public static void Init()
        {
            var cfg = ModConfig.For(ModInfo.Id);
            Port = cfg.Define("port", 7777, Section, () => L.T("IP 直连端口（TCP）", "Direct IP port (TCP)"), 1024, 65535);
            LastJoinAddress = cfg.Define("last_join_address", "127.0.0.1", Section, () => L.T("上次加入的地址", "Last join address"));
            CursorSendRate = cfg.Define("cursor_rate", 20, Section, () => L.T("光标每秒同步次数", "Cursor updates per second"), 5, 60);
            PanelKey = cfg.DefineEnum("panel_key", KeyCode.F7, KeysSection, () => L.T("打开联机面板", "Open co-op panel"));
#if COOP_DEV
            DumpKey = cfg.DefineEnum("dump_key", KeyCode.F8, KeysSection, () => L.T("导出联机状态（开发版）", "Dump co-op state (dev build)"));
#endif
        }
    }
}
