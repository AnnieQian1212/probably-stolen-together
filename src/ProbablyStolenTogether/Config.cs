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

        public static ConfigEntry<int> CursorSendRate;
        /// <summary>对方打开物品窗口时，这边也打开同一个窗口；关着时只在物品上画对方颜色的小标记（用户 2026-11-23）。</summary>
        public static ConfigEntry<bool> SyncWindows;
        public static ConfigEntry<KeyCode> HudKey;
        /// <summary>左上角显示联机的两个人和延迟（HudKey 切换，记住上次的选择）。</summary>
        public static ConfigEntry<bool> ShowHud;
#if COOP_DEV
        /// <summary>测试功能，只在开发版里有。</summary>
        public static ConfigEntry<KeyCode> DumpKey;
#endif

        public static void Init()
        {
            var cfg = ModConfig.For(ModInfo.Id);
            CursorSendRate = cfg.Define("cursor_rate", 30, Section, () => L.T("cfg_cursor_rate"), 5, 60);
            // 默认打开（用户 2026-11-27）
            SyncWindows = cfg.Define("sync_windows", true, Section, () => L.T("cfg_sync_windows"));
            // 游戏自己用了 F2、F9
            HudKey = cfg.DefineEnum("hud_key", KeyCode.F6, KeysSection, () => L.T("cfg_hud_key"));
            ShowHud = cfg.Define("show_hud", true, KeysSection, () => L.T("cfg_show_hud"));
#if COOP_DEV
            DumpKey = cfg.DefineEnum("dump_key", KeyCode.F8, KeysSection, () => L.T("cfg_dump_key"));
#endif
        }
    }
}
