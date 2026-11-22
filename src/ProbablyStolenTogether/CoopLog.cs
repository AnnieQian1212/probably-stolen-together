using MelonLoader;

namespace ProbablyStolenTogether
{
    /// <summary>所有日志统一加 [Coop] 前缀，方便在 MelonLoader/Latest.log 里筛选。</summary>
    public static class CoopLog
    {
        private const string Prefix = "[Coop] ";
        private static MelonLogger.Instance _logger;

        public static void Init(MelonLogger.Instance logger) => _logger = logger;

        public static void Info(string msg) => _logger?.Msg(Prefix + msg);
        public static void Warn(string msg) => _logger?.Warning(Prefix + msg);
        public static void Error(string msg) => _logger?.Error(Prefix + msg);
    }
}
