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
            // 客机联机中，或者当前载入的是主机的世界（断线后也一样）：绝不写存档
            if (!CoopSession.IsClient && !Sync.CoopWorld.IsClientWorld) return true;
            CoopLog.Info("客机：跳过存档（PlayerStore.SaveGame）");
            return false;
        }

        private static void Postfix(bool __runOriginal)
        {
            // 记一笔存了第几天（查"存档天数倒退"用）
            if (__runOriginal)
            {
                try { CoopLog.Info($"存档：槽位 {PlayerStore.Instance.saveSlotId}，第 {StoreStation.Instance?.dayCounter} 天，信用点 {PlayerStore.Instance.playerCash}"); } catch { }
            }
            // 主机：夜间结算后的自动存档完成 → 把新的一天发给客机
            if (CoopSession.IsHost) Sync.StoreFlow.OnHostSaved();
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.InitialSave))]
    internal static class ClientSaveGuard_InitialSave
    {
        private static bool Prefix()
        {
            if (!CoopSession.IsClient && !Sync.CoopWorld.IsClientWorld) return true;
            CoopLog.Info("客机：跳过初始存档（PlayerStore.InitialSave）");
            return false;
        }

        // 主机：新游戏的初始存档写完 = 开局准备好了（新游戏不会触发 OnGameLoadedLate）
        private static void Postfix()
        {
            if (CoopSession.IsHost) Sync.Snapshot.OnHostWorldReady();
        }
    }
}
