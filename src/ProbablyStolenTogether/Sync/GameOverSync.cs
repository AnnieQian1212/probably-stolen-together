using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 结局（游戏结束）同步。游戏里有二十来处会调 PlayerStore.ExecuteGameOver（早上的黑帮、安全官、杀手、卡特尔，
    /// 逮捕、买断、收房、夜里的反应堆和 aug……），以前只有主机看到结局画面，客机还在一局已经结束的店里；
    /// 夜里出结局时游戏不存档，换日快照也不会发，客机一直停在"正在结束这一天"。
    /// 现在主机出结局时把结局 id 发给客机，客机显示同一个结局画面（结局画面的"回主菜单"照原版走）。
    /// </summary>
    internal static class GameOverSync
    {
        /// <summary>客机：显示主机的结局。</summary>
        internal static void ClientShow(string ending)
        {
            if (!CoopWorld.IsClientWorld) return;
            try
            {
                if (GameOverUIManager.Instance == null || GameOverUIManager.Instance.IsShowing) return;
                CoopLog.Info("主机出了结局: " + ending);
                using (CoopWorld.Apply()) PlayerStore.Instance.ExecuteGameOver(string.IsNullOrEmpty(ending) ? "rent" : ending);
            }
            catch (System.Exception e) { CoopLog.Warn("显示结局出错: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.ExecuteGameOver))]
    internal static class GameOver_Execute
    {
        private static void Postfix(string ending)
        {
            if (!CoopSession.IsHost || !CoopSession.IsConnected) return;
            StoreFlow.ClearNightPending();
            CoopLog.Info($"结局 {ending}，通知 P2");
            CoopWorld.SendEvent(EventKind.GameOver, s: ending ?? "rent");
        }
    }

    /// <summary>
    /// 1.0 的结局表：其他 mod 注册的结局可以带"触发时执行"的动作（原版结局没有）。客机照着显示结局时不再执行一次，
    /// 动作的结果由主机同步过来。
    /// </summary>
    [HarmonyPatch(typeof(GameEnding), nameof(GameEnding.RunOnTriggered))]
    internal static class GameOver_OnTriggered
    {
        private static bool Prefix() => !CoopWorld.IsClientWorld;
    }

    /// <summary>客机照着显示结局时不再上报一次统计（主机已经报过了）。</summary>
    [HarmonyPatch(typeof(EmporiumAnalytics), nameof(EmporiumAnalytics.TrackGameOver))]
    internal static class GameOver_Analytics
    {
        private static bool Prefix() => !CoopWorld.IsClientWorld;
    }
}
