using System;
using System.Collections;
using System.Linq;
using MelonLoader;
using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>
    /// 启动诊断：确认 MelonLoader 与官方 mod 系统共存的情况（0Harmony 绑定、官方 mod 列表、ModSteamGuard）。
    /// 只读，不改游戏状态。
    /// </summary>
    internal static class Diagnostics
    {
        private static bool _logged;

        public static void OnSceneInitialized(string sceneName)
        {
            if (_logged || sceneName != "EmporiumMenu") return;
            _logged = true;
            MelonCoroutines.Start(LogAfterDelay());
        }

        private static IEnumerator LogAfterDelay()
        {
            // 等官方 ModLoader 加载完它的 mod
            yield return new WaitForSeconds(2f);
            try { LogAll(); }
            catch (Exception e) { CoopLog.Error("诊断失败: " + e); }
        }

        private static void LogAll()
        {
            CoopLog.Info("===== 诊断开始 =====");
            CoopLog.Info($"Application.version = {Application.version}");
            CoopLog.Info($"PlayerStore.VERSION_NUMBER = {GameVersion.InternalVersion}");

            var harmonyAsm = typeof(HarmonyLib.Harmony).Assembly;
            CoopLog.Info($"HarmonyLib 绑定到: {harmonyAsm.FullName} @ {SafeLocation(harmonyAsm)}");
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "0Harmony"))
                CoopLog.Info($"  已加载的 0Harmony: {asm.FullName} @ {SafeLocation(asm)}");

            var mods = ModLoader.Mods;
            CoopLog.Info($"官方 mod: {mods.Count} 个");
            foreach (var m in mods)
            {
                var mf = m.Manifest;
                CoopLog.Info($"  {mf?.ID} v{mf?.ModVersion} 来源={m.Source} 工坊ID={m.WorkshopId} 运行中={m.IsEnabled}" +
                             (string.IsNullOrEmpty(m.LoadError) ? "" : $" 错误={m.LoadError}"));
            }
            CoopLog.Info($"ModSteamGuard 已守护的方法数 = {ModSteamGuard.GuardedCount}（>0 表示 Steam 邀请接口会被拦截）");

            CoopLog.Info($"MelonLoader mod: {MelonMod.RegisteredMelons.Count} 个");
            foreach (var melon in MelonMod.RegisteredMelons)
                CoopLog.Info($"  {melon.Info.Name} v{melon.Info.Version}");
            CoopLog.Info("===== 诊断结束 =====");
        }

        private static string SafeLocation(System.Reflection.Assembly asm)
        {
            try { return string.IsNullOrEmpty(asm.Location) ? "(动态/内存)" : asm.Location; }
            catch { return "(未知)"; }
        }
    }

    internal static class GameVersion
    {
        /// <summary>运行时读取，避免 const 在编译时被内联成旧值。</summary>
        public static string InternalVersion =>
            typeof(PlayerStore).GetField("VERSION_NUMBER")?.GetRawConstantValue() as string ?? "?";
    }
}
