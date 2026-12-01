using System;
using System.Collections.Generic;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 主机上白天会变、以前要等第二天快照才到客机的玩家状态：健康（伤口、成瘾、幸运）、开局天赋（思维重编程器）、
    /// 各派系声望、通缉海报状态、鉴定证书的屏蔽列表、拾荒次数和免伤次数。
    /// 主机每半秒用游戏自己的 ES3 把这几样序列化一次，和上次发的不一样就发给客机，客机整份替换。
    /// "使用"物品改由主机执行以后（绷带、药、酒、烟、注射器……），效果也靠这里回到客机。
    /// 另外：主机替客机执行操作时游戏弹出的提示（拾荒结果、彩票奖金……），以及声望变化的提示，也发给客机。
    /// </summary>
    internal static class PlayerMirror
    {
        internal enum Part : byte { Health = 1, Perks = 2, Reputation = 3, Wanted = 4, AppraisalBlacklist = 5, Counters = 6 }

        private const float Interval = 0.5f;
        private static float _next;
        private static readonly Dictionary<Part, uint> Sent = new Dictionary<Part, uint>();

        public static void Init()
        {
            CoopSession.On(MsgType.Mirror, m => ClientApply((MirrorMsg)m));
            CoopSession.RemoteLeft += _ => Sent.Clear();
        }

        /// <summary>主机：客机刚载入快照，下一轮全部重发。</summary>
        public static void OnRemoteWorldReady() => Sent.Clear();

        public static void Update()
        {
            if (!CoopWorld.HostActive) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Interval;
            var s = PlayerStore.Instance;
            if (s == null) return;
            SendIfChanged(Part.Health, () => ES3.Serialize<HealthData>(s.healthData));
            SendIfChanged(Part.Perks, () => ES3.Serialize<List<StartingPerk>>(s.startingPerks));
            SendIfChanged(Part.Reputation, () => ES3.Serialize<List<StoreReputation>>(s.storeReputations));
            SendIfChanged(Part.Wanted, () => ES3.Serialize<Dictionary<string, int>>(s.wantedStatus));
            SendIfChanged(Part.AppraisalBlacklist, () => ES3.Serialize<List<string>>(s.appraisalBlacklist));
            SendIfChanged(Part.Counters, () =>
            {
                var w = new NetWriter();
                w.Put(s.scavengingAttempts);
                w.Put(s.dumpingGroundMinorWoundImmunitySearchesLeft);
                w.Put(s.dumpingGroundMajorWoundImmunitySearchesLeft);
                w.Put(s.scratchersStartedTotal);
                var r = new byte[w.Length];
                Buffer.BlockCopy(w.Data, 0, r, 0, w.Length);
                return r;
            });
        }

        private static void SendIfChanged(Part part, Func<byte[]> build)
        {
            byte[] data;
            try { data = build(); }
            catch (Exception e) { CoopLog.Warn($"序列化 {part} 出错: {e.Message}"); return; }
            if (data == null) return;
            uint h = Hash(data);
            if (Sent.TryGetValue(part, out uint old) && old == h) return;
            Sent[part] = h;
            CoopSession.Send(new MirrorMsg { Part = (byte)part, Data = data }, Delivery.Reliable);
        }

        private static uint Hash(byte[] data)
        {
            uint h = 2166136261;
            foreach (byte b in data) { h ^= b; h *= 16777619; }
            return h;
        }

        private static void ClientApply(MirrorMsg m)
        {
            if (!CoopWorld.ClientActive || m.Data == null) return;
            var s = PlayerStore.Instance;
            if (s == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch ((Part)m.Part)
                    {
                        case Part.Health:
                            if (s.healthData == null) s.healthData = ES3.Deserialize<HealthData>(m.Data);
                            else ES3.DeserializeInto<HealthData>(m.Data, s.healthData);
                            break;
                        case Part.Perks:
                            s.startingPerks = ES3.Deserialize<List<StartingPerk>>(m.Data);
                            break;
                        case Part.Reputation:
                            s.storeReputations = ES3.Deserialize<List<StoreReputation>>(m.Data);
                            StoreReputation.UpdateReputation();
                            break;
                        case Part.Wanted:
                            s.wantedStatus = ES3.Deserialize<Dictionary<string, int>>(m.Data) ?? new Dictionary<string, int>();
                            break;
                        case Part.AppraisalBlacklist:
                            s.appraisalBlacklist = ES3.Deserialize<List<string>>(m.Data) ?? new List<string>();
                            break;
                        case Part.Counters:
                            var r = new NetReader(m.Data, 0, m.Data.Length);
                            s.scavengingAttempts = r.GetInt();
                            s.dumpingGroundMinorWoundImmunitySearchesLeft = r.GetInt();
                            s.dumpingGroundMajorWoundImmunitySearchesLeft = r.GetInt();
                            s.scratchersStartedTotal = r.GetInt();
                            break;
                    }
                }
            }
            catch (Exception e) { CoopLog.Warn($"应用主机的 {(Part)m.Part} 出错: {e.Message}"); }
        }

        // ───── 提示 ─────

        /// <summary>客机：显示主机发来的提示（主机替客机执行时游戏弹的，或者声望变化）。</summary>
        internal static void ClientNotify(string text, string color)
        {
            if (!CoopWorld.ClientActive || string.IsNullOrEmpty(text)) return;
            try { using (CoopWorld.Apply()) ReputationUIManager.Instance?.Notify(text, string.IsNullOrEmpty(color) ? "default" : color); }
            catch (Exception e) { CoopLog.Warn("显示主机的提示出错: " + e.Message); }
        }

        internal static void ClientNotifyReputation(string factionId, int value)
        {
            if (!CoopWorld.ClientActive || string.IsNullOrEmpty(factionId)) return;
            try { using (CoopWorld.Apply()) ReputationUIManager.Instance?.NotifyReputation(factionId, value); }
            catch (Exception e) { CoopLog.Warn("显示声望提示出错: " + e.Message); }
        }
    }

    /// <summary>
    /// 主机替客机执行操作时游戏弹的提示（拾荒找到了什么、受伤了、彩票中了多少……）以前只弹在主机上，客机看不到自己操作的结果。
    /// 现在这时的提示也发给客机（主机自己也照样看得到）。
    /// </summary>
    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.Notify))]
    internal static class Mirror_Notify
    {
        private static void Postfix(string message, string color)
        {
            if (CoopWorld.HostActive && CoopWorld.Actor == 2 && !string.IsNullOrEmpty(message))
                CoopWorld.SendEvent(EventKind.NotifyText, s: message, s2: color ?? "default");
        }
    }

    /// <summary>声望变化的提示（"声望 +N"）以前只在主机上弹。</summary>
    [HarmonyPatch(typeof(ReputationUIManager), nameof(ReputationUIManager.NotifyReputation))]
    internal static class Mirror_NotifyReputation
    {
        private static void Postfix(string factionId, int value)
        {
            // 主机替客机执行时也在 Apply 作用域里，所以这里不看 Applying；客机自己调用时 HostActive 为假，不会回发
            if (CoopWorld.HostActive)
                CoopWorld.SendEvent(EventKind.NotifyReputation, a: value, s: factionId ?? "");
        }
    }
}
