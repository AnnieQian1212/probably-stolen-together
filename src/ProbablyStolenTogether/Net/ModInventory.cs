using System;
using System.Collections.Generic;
using System.Linq;

namespace ProbablyStolenTogether.Net
{
    public enum ModDiffKind
    {
        /// <summary>主机有、加入方没有</summary>
        MissingOnJoiner,
        VersionMismatch,
    }

    public sealed class ModDiff
    {
        public ModDiffKind Kind;
        public ModEntry Host;
        public ModEntry Joiner;
        public ModEntry Any => Host ?? Joiner;
    }

    /// <summary>
    /// 收集本机正在运行的官方 mod（不含本 mod，本 mod 的版本单独校验），并比较两边差异。
    /// 规则（用户 2026-11-23）：主机有的，加入方必须有而且版本一样；加入方多装的不管——玩的是主机的存档，不影响。
    /// </summary>
    public static class ModInventory
    {
        public static List<ModEntry> CollectLocal()
        {
            var list = new List<ModEntry>();
            try
            {
                foreach (var m in ModLoader.Mods)
                {
                    if (!m.IsEnabled || m.Manifest == null) continue; // 只比较正在运行的
                    if (m.Manifest.ID == ModInfo.Id) continue;
                    list.Add(new ModEntry
                    {
                        Kind = ModKind.Official,
                        Id = m.Manifest.ID ?? "",
                        Name = string.IsNullOrEmpty(m.Manifest.Name) ? m.Manifest.ID : m.Manifest.Name,
                        Version = m.Manifest.ModVersion ?? "",
                        FromWorkshop = m.Source == ModSource.Workshop,
                        WorkshopId = m.WorkshopId,
                    });
                }
            }
            catch (Exception e)
            {
                CoopLog.Warn("读取官方 mod 列表失败: " + e.Message);
            }
            return list.OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
        }

        public static List<ModDiff> Compare(List<ModEntry> host, List<ModEntry> joiner)
        {
            var diffs = new List<ModDiff>();
            var hostMap = host.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());
            var joinMap = joiner.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());

            foreach (var kv in hostMap)
            {
                if (!joinMap.TryGetValue(kv.Key, out var j))
                    diffs.Add(new ModDiff { Kind = ModDiffKind.MissingOnJoiner, Host = kv.Value });
                else if (j.Version != kv.Value.Version)
                    diffs.Add(new ModDiff { Kind = ModDiffKind.VersionMismatch, Host = kv.Value, Joiner = j });
            }
            return diffs;
        }
    }
}
