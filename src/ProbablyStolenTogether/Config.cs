using MelonLoader;
using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>MelonPreferences：保存在 UserData/MelonPreferences.cfg 的 [ProbablyStolenTogether] 段。</summary>
    internal static class Config
    {
        private static MelonPreferences_Category _cat;

        public static MelonPreferences_Entry<int> Port;
        public static MelonPreferences_Entry<string> LastJoinAddress;
        public static MelonPreferences_Entry<KeyCode> DumpKey;
        public static MelonPreferences_Entry<KeyCode> PanelKey;
        public static MelonPreferences_Entry<int> CursorSendRate;

        public static void Init()
        {
            _cat = MelonPreferences.CreateCategory("ProbablyStolenTogether", "Probably Stolen Together");
            Port = _cat.CreateEntry("Port", 7777, "IP 直连端口 / IP port");
            LastJoinAddress = _cat.CreateEntry("LastJoinAddress", "127.0.0.1", "上次加入的地址 / Last join address");
            DumpKey = _cat.CreateEntry("DumpKey", KeyCode.F8, "导出状态的按键 / State dump key");
            PanelKey = _cat.CreateEntry("PanelKey", KeyCode.F7, "打开联机面板的按键 / Co-op panel key");
            CursorSendRate = _cat.CreateEntry("CursorSendRate", 20, "光标每秒同步次数 / Cursor updates per second");
        }

        public static void Save() => _cat?.SaveToFile(false);
    }
}
