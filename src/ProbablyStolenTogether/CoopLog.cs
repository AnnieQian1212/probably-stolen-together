using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>所有日志统一加 [Coop] 前缀，写进游戏自己的 Player.log（LocalLow\Questing Goose Studio\Probably Stolen\）。</summary>
    public static class CoopLog
    {
        private const string Prefix = "[Coop] ";

        public static void Info(string msg) => Debug.Log(Prefix + msg);
        public static void Warn(string msg) => Debug.LogWarning(Prefix + msg);
        public static void Error(string msg) => Debug.LogError(Prefix + msg);
    }
}
