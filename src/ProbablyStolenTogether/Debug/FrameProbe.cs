#if COOP_DEV
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProbablyStolenTogether.Debugging
{
    /// <summary>
    /// 开发版专用：某一帧特别长（超过 0.5 秒）时，在日志里列出这一帧本 mod 各部分花了多少时间，
    /// 用来区分卡顿是本 mod 造成的还是游戏自己的（物品界面、垃圾回收等）。
    /// </summary>
    internal static class FrameProbe
    {
        private static readonly Dictionary<string, double> Ms = new Dictionary<string, double>();
        private static readonly Dictionary<string, int> Count = new Dictionary<string, int>();
        private static readonly double TicksPerMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;

        public static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();

        public static void Add(string key, long startTicks)
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) / TicksPerMs;
            Ms.TryGetValue(key, out double sum);
            Ms[key] = sum + ms;
            Count.TryGetValue(key, out int n);
            Count[key] = n + 1;
        }

        /// <summary>每帧开头调用：上一帧太长就记一笔，然后清空。</summary>
        public static void BeginFrame()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.5f)
            {
                double ours = Ms.Where(kv => !kv.Key.StartsWith("msg ") && !kv.Key.StartsWith("apply.") && !kv.Key.StartsWith("res ")).Sum(kv => kv.Value);
                var top = Ms.Where(kv => !kv.Key.StartsWith("res ")).OrderByDescending(kv => kv.Value).Take(9).Select(kv => $"{kv.Key} {kv.Value:0}ms×{Count[kv.Key]}");
                var res = Count.Where(kv => kv.Key.StartsWith("res ")).OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key.Substring(4)}×{kv.Value}");
                if (res.Any()) top = top.Concat(new[] { "重发: " + string.Join(" ", res) });
                CoopLog.Info($"长帧 {dt:0.00}s（第 {Time.frameCount - 1} 帧），本 mod 共 {ours:0}ms：{string.Join("，", top)}");
            }
            Ms.Clear();
            Count.Clear();
        }
    }
}
#endif
