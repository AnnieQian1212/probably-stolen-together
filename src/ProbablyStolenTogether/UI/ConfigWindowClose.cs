using HarmonyLib;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 游戏的模组设置窗口点"应用"后，本 mod 的设置窗口直接关掉（用户 2026-11-23）。别的 mod 的设置窗口不受影响。
    /// </summary>
    [HarmonyPatch(typeof(ModConfigWindow), "Apply")]
    internal static class ConfigWindowClose
    {
        private static void Postfix(CustomUIWindow window, ModConfig config)
        {
            if (config == null || config.ModId != ModInfo.Id || window == null) return;
            try { window.Close(); }
            catch (System.Exception e) { CoopLog.Warn("关闭设置窗口出错: " + e.Message); }
        }
    }
}
