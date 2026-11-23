using HarmonyLib;
using ProbablyStolenTogether.Sync;

namespace ProbablyStolenTogether.Patches
{
    /// <summary>
    /// 主机权威：客机在主机的世界里时，关掉所有会改变游戏状态或用到随机数的本地逻辑，结果全部以主机为准
    /// （物品、金钱、阶段由 ItemSync/StoreFlow 同步，换日用整店快照）。
    /// 这些拦截不看 CoopWorld.Applying：应用主机状态时也不需要它们。
    /// </summary>
    internal static class Client
    {
        public static bool InHostWorld => CoopWorld.IsClientWorld;
    }

    // 每秒的物品模拟（冰箱、加热、化学反应……）：把计时器清零，循环永远不会触发
    [HarmonyPatch(typeof(EmporiumEntry), "Update")]
    internal static class Suppress_OneSecondItemFuncs
    {
        private static void Prefix(ref float ___oneSecondTimer)
        {
            if (Client.InHostWorld || DisconnectFlow.HostWaiting) ___oneSecondTimer = 0f;
        }
    }

    // 顾客生成
    [HarmonyPatch(typeof(StoreClientManager), nameof(StoreClientManager.GenerateClient))]
    internal static class Suppress_GenerateClient
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.HandleFutureClientQueue))]
    internal static class Suppress_HandleFutureClientQueue
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 开店时的犯罪检查、顾客生成、已售物品处理
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnShutterOpened))]
    internal static class Suppress_OnShutterOpened
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 开店时的早间赠品、分红、报纸等（会加物品、加钱）
    [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnShutterDoorOpenMorning))]
    internal static class Suppress_OnShutterDoorOpenMorning
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 开店后的特殊顾客（mob、sec、hitman……）
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnLateShutterOpen))]
    internal static class Suppress_OnLateShutterOpen
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 顾客到店时的犯罪检查（通缉等）
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnCriminalVisit))]
    internal static class Suppress_OnCriminalVisit
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 关店时删除柜台上不属于玩家的物品（由主机删，结果同步过来）
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.RemoveNotOwnedItemFromTable))]
    internal static class Suppress_RemoveNotOwnedItemFromTable
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 关店：客机只改阶段，其余逻辑由主机做
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndDay))]
    internal static class Suppress_EndDay
    {
        private static bool Prefix(PlayerStore __instance)
        {
            if (!Client.InHostWorld) return true;
            __instance.storeState = PlayerStore.StoreState.CLOSED;
            return false;
        }
    }

    // 夜间结算、换日、事件
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
    internal static class Suppress_EndNight
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
    internal static class Suppress_BeginDay
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(StoreStation), nameof(StoreStation.StartDay))]
    internal static class Suppress_StartDay
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.OnDayStart))]
    internal static class Suppress_EventsOnDayStart
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.OnDayEnd))]
    internal static class Suppress_EventsOnDayEnd
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(AfterhourEvents), nameof(AfterhourEvents.OnNewDay))]
    internal static class Suppress_AfterhourEventsOnNewDay
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // ── 霰弹枪和安全官：客机只播画面（由 StoreCombat 照主机的事件调用），后续的游戏逻辑只在主机做 ──

    // 顾客倒地后安全官进店处理（改状态、叫安全官）
    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.StartShootoutSequence))]
    internal static class Suppress_StartShootoutSequence
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 安全官走到柜台后：开始逮捕或枪战的对话（里面有随机结果）
    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.OnGenericArrived))]
    internal static class Suppress_OnGenericArrived
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 安全官离开后：开玻璃门、执行举报后的回调（玻璃门由主机的状态位同步）
    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.OnGenericLeft))]
    internal static class Suppress_OnGenericLeft
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 举枪时顾客随机说一句反应：主机说的那句会同步过来，客机不自己再抽一句
    [HarmonyPatch(typeof(AugHelper), nameof(AugHelper.GetClientReactionUnholster))]
    internal static class Suppress_ClientReactionUnholster
    {
        private static bool Prefix(ref Dialogue __result)
        {
            if (!Client.InHostWorld) return true;
            __result = null;
            return false;
        }
    }

    // 开枪时的成就计数、取消顾客的化学品反馈：只在主机做
    [HarmonyPatch(typeof(AchievementTracker), nameof(AchievementTracker.CheckAugHunter))]
    internal static class Suppress_CheckAugHunter
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    [HarmonyPatch(typeof(ChemicalFeedbackHelper), nameof(ChemicalFeedbackHelper.CancelFeedbackForShotClient))]
    internal static class Suppress_CancelFeedbackForShotClient
    {
        private static bool Prefix() => !Client.InHostWorld;
    }

    // 早上的夜间报告：显示照常，但"执行夜间动作"只在主机做
    [HarmonyPatch(typeof(StartOfDayUIManager), nameof(StartOfDayUIManager.InitPanel))]
    internal static class Suppress_NightlyActions
    {
        private static void Prefix()
        {
            if (Client.InHostWorld && PlayerStore.HasInstance) PlayerStore.Instance.nightlyAction?.Clear();
        }
    }
}
