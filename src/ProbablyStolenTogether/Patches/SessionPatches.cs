using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Patches
{
    /// <summary>
    /// 联机期间不让游戏在失焦时把帧率降到 10fps（"最小化时限制帧率"选项），
    /// 否则主机切到后台时同步会变慢。只在调用期间临时关掉这个选项，不改玩家的设置。
    /// </summary>
    [HarmonyPatch(typeof(EmporiumOption), nameof(EmporiumOption.ApplyFpsCap))]
    internal static class FpsCapPatch
    {
        private static void Prefix(EmporiumOption __instance, out bool __state)
        {
            __state = __instance.fpsCapWhileMinimized;
            if (CoopSession.IsActive) __instance.fpsCapWhileMinimized = false;
        }

        private static void Postfix(EmporiumOption __instance, bool __state)
        {
            __instance.fpsCapWhileMinimized = __state;
        }
    }

    /// <summary>
    /// 客机存档保护（阶段 8 会完善）：联机期间客机不写入任何存档槽。
    /// 先在阶段 1 加上，因为测试时客机可能会读自己的存档进店面看光标。
    /// </summary>
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SaveGame))]
    internal static class ClientSaveGuard_SaveGame
    {
        private static bool Prefix()
        {
            if (!CoopSession.IsClient) return true;
            CoopLog.Info("客机联机中，跳过存档（PlayerStore.SaveGame）");
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.InitialSave))]
    internal static class ClientSaveGuard_InitialSave
    {
        private static bool Prefix()
        {
            if (!CoopSession.IsClient) return true;
            CoopLog.Info("客机联机中，跳过初始存档（PlayerStore.InitialSave）");
            return false;
        }
    }
}
