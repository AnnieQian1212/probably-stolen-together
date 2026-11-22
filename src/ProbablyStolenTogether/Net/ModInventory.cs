using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;

namespace ProbablyStolenTogether.Net
{
    public enum ModDiffKind
    {
        /// <summary>主机有、加入方没有</summary>
        MissingOnJoiner,
        /// <summary>加入方有、主机没有</summary>
        ExtraOnJoiner,
        VersionMismatch,
    }

    public sealed class ModDiff
    {
        public ModDiffKind Kind;
        public ModEntry Host;
        public ModEntry Joiner;
        public ModEntry Any => Host ?? Joiner;
    }

    /// <summary>收集本机的 mod 列表（MelonLoader mod/plugin + 正在运行的官方 mod），并比较两边差异。</summary>
    public static class ModInventory
    {
        public static List<ModEntry> CollectLocal()
        {
            var list = new List<ModEntry>();

            foreach (var melon in MelonMod.RegisteredMelons)
            {
                if (melon.Info.Name == ModInfo.Name) continue; // 本 mod 的版本单独校验
                list.Add(new ModEntry { Kind = ModKind.MelonMod, Id = melon.Info.Name, Name = melon.Info.Name, Version = melon.Info.Version });
            }
            foreach (var plugin in MelonPlugin.RegisteredMelons)
                list.Add(new ModEntry { Kind = ModKind.MelonPlugin, Id = plugin.Info.Name, Name = plugin.Info.Name, Version = plugin.Info.Version });

            try
            {
                foreach (var m in ModLoader.Mods)
                {
                    if (!m.IsEnabled || m.Manifest == null) continue; // 只比较正在运行的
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
            foreach (var kv in joinMap)
            {
                if (!hostMap.ContainsKey(kv.Key))
                    diffs.Add(new ModDiff { Kind = ModDiffKind.ExtraOnJoiner, Joiner = kv.Value });
            }
            return diffs;
        }

        public static string KindLabel(ModKind k)
        {
            switch (k)
            {
                case ModKind.MelonMod: return "MelonLoader";
                case ModKind.MelonPlugin: return "MelonLoader Plugin";
                default: return L.T("官方", "Official");
            }
        }
    }
}
