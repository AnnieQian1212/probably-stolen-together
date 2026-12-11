using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 物品同步（主机权威 + 状态收敛）：
    /// 主机：定期扫描所有格子（含容器），格子内容变了就发 InvState；新物品或内部状态（数量、标签、特征）变了就发 ItemData。
    /// 客机：按 InvState 把物品挪到主机的位置；缺的物品向主机要；主机那里已经没有的物品删掉。
    ///      客机自己的拖放不直接移动物品，而是发请求给主机，主机用游戏自己的格子规则校验后执行。
    /// 抓取物品先向主机申请锁定（先到先得）；有人掉线时他锁定的物品自动释放（物品在拖动时本来就没离开原位）。
    /// </summary>
    internal static class ItemSync
    {
        private const float SweepInterval = 0.4f;
        private const float OrphanGrace = 1.5f;

        // ───── 主机 ─────
        private static readonly Dictionary<InvRef, uint> SentInvHash = new Dictionary<InvRef, uint>();
        private static readonly Dictionary<int, uint> SentItemHash = new Dictionary<int, uint>();
        private static float _nextSweep, _lastSweepAt;
        /// <summary>主机：谁拿着哪件物品（物品 uniqueId → 玩家编号）。</summary>
        private static readonly Dictionary<int, int> Holders = new Dictionary<int, int>();

        // ───── 客机 ─────
        private struct HostLoc { public InvRef Inv; public ItemSlot Slot; }
        private static readonly Dictionary<int, HostLoc> HostLocations = new Dictionary<int, HostLoc>();
        private static readonly Dictionary<int, float> Orphans = new Dictionary<int, float>();
        private static readonly Dictionary<InvRef, InvStateMsg> PendingInv = new Dictionary<InvRef, InvStateMsg>();
        private static readonly Dictionary<int, GameItem> Parked = new Dictionary<int, GameItem>();
        private static readonly HashSet<int> Requested = new HashSet<int>();
        private static readonly List<int> RequestQueue = new List<int>();
        private static float _nextOrphanCheck;
        private static float _lastItemMsgAt;

        /// <summary>客机：物品同步此刻是否"安静"（没有等待删除或移动的物品、没有排队的请求、最近 1.5 秒没收到物品消息）。校验值只在安静时比较才有意义。</summary>
        internal static bool ClientSettled => Orphans.Count == 0 && PendingInv.Count == 0 && RequestQueue.Count == 0 && Time.unscaledTime - _lastItemMsgAt > 1.5f;

        // ───── 双方：手上拿着的物品 ─────
        public static GameItem LocalHeld { get; private set; }
        private static ItemMouseDragHandler _dragHandler;
        public static int RemoteHeldId { get; private set; }
        public static string RemoteHeldLabel { get; private set; } = "";
        private static float _nextHeldSend;

        public static void Init()
        {
            CoopSession.On(MsgType.InvState, m => ClientApplyInv((InvStateMsg)m));
            CoopSession.On(MsgType.ItemData, m => ClientApplyItem((ItemDataMsg)m));
            CoopSession.On(MsgType.ItemRequest, m => HostSendItems(((ItemRequestMsg)m).Ids));
            CoopSession.On(MsgType.LockResult, m => ClientLockResult((LockResultMsg)m));
            CoopSession.On(MsgType.HeldItem, m =>
            {
                var h = (HeldItemMsg)m;
                RemoteHeldId = h.UniqueId;
                RemoteHeldLabel = h.Label ?? "";
            });
            CoopSession.RemoteLeft += _ =>
            {
                // 掉线方手里的物品：主机释放锁定（物品没离开原位，自动"回到原来的位置"）
                foreach (var id in Holders.Where(kv => kv.Value != CoopWorld.LocalPlayer).Select(kv => kv.Key).ToList()) Holders.Remove(id);
                RemoteHeldId = 0;
            };
            CoopSession.Connected += () => { RemoteHeldId = 0; Holders.Clear(); };
        }

        public static void Update()
        {
            if (CoopWorld.HostActive) HostUpdate();
            else if (CoopWorld.ClientActive) ClientUpdate();
            SendHeld();
        }

        // ═════════════ 主机 ═════════════

        public static void OnRemoteWorldReady()
        {
            // 客机刚从快照载入：认为它和我此刻一致，记下当前的格子和物品状态，之后只发变化
            SentInvHash.Clear();
            SentItemHash.Clear();
            Holders.Clear();
            try
            {
                CoopWorld.ForEachItem((item, inv, r) => SentItemHash[item.uniqueId] = StateHash(item));
            }
            catch (Exception e) { CoopLog.Warn("记录物品状态失败: " + e.Message); }
            _nextSweep = 0f; // 下一帧做一次完整的格子发送，纠正快照生成后到现在的变化
        }

        private static void HostUpdate()
        {
            if (DirtyInvs.Count > 0)
            {
                try { FlushDirty(); }
                catch (Exception e) { CoopLog.Error("发送变了的格子出错: " + e); }
            }
            float now = Time.unscaledTime;
            if (now < _nextSweep) return;
            _nextSweep = now + SweepInterval;
            _lastSweepAt = now;
            try { Sweep(); }
            catch (Exception e) { CoopLog.Error("物品同步扫描出错: " + e); }
        }

        private static void Sweep()
        {
            var byInv = new Dictionary<InvRef, List<ItemSlot>>();
            var newOrChanged = new List<GameItem>();
            var seenIds = new HashSet<int>();

            foreach (var (r, inv) in CoopWorld.FixedInventories())
                if (inv != null && !byInv.ContainsKey(r)) byInv[r] = new List<ItemSlot>();

            CoopWorld.ForEachItem((item, inv, r) =>
            {
                if (!byInv.TryGetValue(r, out var list)) byInv[r] = list = new List<ItemSlot>();
                CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
                uint h = StateHash(item);
                list.Add(new ItemSlot { UniqueId = item.uniqueId, X = (short)x, Y = (short)y, Orientation = (byte)o, Flipped = f, Count = item.unitCount, StateHash = h, Identifier = item.identifier });
                seenIds.Add(item.uniqueId);
                if (!SentItemHash.TryGetValue(item.uniqueId, out uint sent) || sent != h) newOrChanged.Add(item);
            });

            // 新物品：发完整数据（容器连同里面的东西一起编码，所以祖先已经要发的新物品不再单独发）。
            // 客机已经有的物品只是自己的状态变了：只发它自己，不带里面的东西
            var newIds = new HashSet<int>(newOrChanged.Where(i => !SentItemHash.ContainsKey(i.uniqueId)).Select(i => i.uniqueId));
            foreach (var item in newOrChanged)
            {
                SentItemHash[item.uniqueId] = StateHash(item);
                if (!newIds.Contains(item.uniqueId)) { SendItemState(item); continue; }
                if (HasAncestorIn(item, newIds)) continue;
                SendItem(item);
            }

            // 格子内容变了就发
            foreach (var kv in byInv)
            {
                uint h = InvHash(kv.Value);
                if (SentInvHash.TryGetValue(kv.Key, out uint sent) && sent == h) continue;
                SentInvHash[kv.Key] = h;
                CoopSession.Send(new InvStateMsg { Inv = kv.Key, Items = kv.Value }, Delivery.Reliable);
            }

            // 容器被销毁时，它的格子从扫描里消失：发一个空列表让客机清掉
            foreach (var r in SentInvHash.Keys.ToList())
            {
                if (byInv.ContainsKey(r)) continue;
                SentInvHash.Remove(r);
                if (r.IsContainer)
                    CoopSession.Send(new InvStateMsg { Inv = r, Items = new List<ItemSlot>() }, Delivery.Reliable);
            }
            foreach (int id in SentItemHash.Keys.ToList())
                if (!seenIds.Contains(id)) SentItemHash.Remove(id);
        }

        // ───── 快速通道：知道哪几个格子变了（挪东西、执行客机请求），当帧只发这几个格子，不等全店扫描 ─────
        // 全店扫描要遍历约 1250 件物品，所以以前挪东西后最少等 0.05～0.15 秒、平时 0.4 秒才发。定时的全店扫描保留做兜底

        private static readonly HashSet<GameInventory> DirtyInvs = new HashSet<GameInventory>();

        internal static void MarkDirty(GameInventory inv)
        {
            if (inv != null && CoopWorld.HostActive) DirtyInvs.Add(inv);
        }

        /// <summary>主机：这件物品所在的格子和它自己的格子都算变了。</summary>
        internal static void MarkDirty(GameItem item)
        {
            if (item == null || !CoopWorld.HostActive) return;
            MarkDirty(item.parentInventory);
            foreach (var inv in CoopWorld.ContentsOf(item)) MarkDirty(inv);
        }

        private static readonly List<GameInventory> FlushList = new List<GameInventory>();

        private static void FlushDirty()
        {
            FlushList.Clear();
            FlushList.AddRange(DirtyInvs);
            DirtyInvs.Clear();
            foreach (var inv in FlushList)
            {
                var r = CoopWorld.RefOf(inv);
                if (!r.IsValid) continue;
                List<GameItem> items;
                try { items = inv.childItems; } catch { continue; }
                var list = new List<ItemSlot>(items.Count);
                foreach (var item in items)
                {
                    if (item == null) continue;
                    CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
                    uint h = StateHash(item);
                    list.Add(new ItemSlot { UniqueId = item.uniqueId, X = (short)x, Y = (short)y, Orientation = (byte)o, Flipped = f, Count = item.unitCount, StateHash = h, Identifier = item.identifier });
                    if (SentItemHash.TryGetValue(item.uniqueId, out uint sent) && sent == h) continue;
                    bool isNew = !SentItemHash.ContainsKey(item.uniqueId);
                    if (isNew) { SendItem(item); MarkSentRecursive(item); }
                    else { SentItemHash[item.uniqueId] = h; SendItemState(item); }
                }
                uint ih = InvHash(list);
                if (SentInvHash.TryGetValue(r, out uint sentInv) && sentInv == ih) continue;
                SentInvHash[r] = ih;
                CoopSession.Send(new InvStateMsg { Inv = r, Items = list }, Delivery.Reliable);
            }
        }

        /// <summary>整件发过去的物品连同里面的东西都记成已发（免得全店扫描时再单独发一遍）。</summary>
        private static void MarkSentRecursive(GameItem item, int depth = 0)
        {
            if (item == null || depth > 8) return;
            SentItemHash[item.uniqueId] = StateHash(item);
            foreach (var inv in CoopWorld.ContentsOf(item))
            {
                List<GameItem> kids;
                try { kids = inv.childItems; } catch { continue; }
                foreach (var k in kids) MarkSentRecursive(k, depth + 1);
            }
        }

        /// <summary>主机执行客机请求前：记下请求涉及的物品现在在哪些格子（执行后它们可能被挪走、用掉）。</summary>
        internal static List<GameInventory> TouchedBy(RequestMsg req)
        {
            var list = new List<GameInventory>();
            foreach (int id in new[] { req.A, req.B })
            {
                if (id <= 0) continue;
                var it = CoopWorld.FindItem(id);
                if (it == null) continue;
                if (it.parentInventory != null) list.Add(it.parentInventory);
                list.AddRange(CoopWorld.ContentsOf(it));
            }
            return list;
        }

        /// <summary>主机执行完客机请求：执行前、执行后涉及的格子都当帧发。</summary>
        internal static void AfterClientRequest(RequestMsg req, List<GameInventory> before)
        {
            if (!CoopWorld.HostActive) return;
            foreach (var inv in before) MarkDirty(inv);
            foreach (var inv in TouchedBy(req)) MarkDirty(inv);
            if (req.Kind == RequestKind.MoveItem || req.Kind == RequestKind.AutoPlace || req.Kind == RequestKind.GroupPlace || req.Kind == RequestKind.SortInv)
                MarkDirty(CoopWorld.Resolve(new InvRef((byte)req.B, req.C)));
        }

        private static bool HasAncestorIn(GameItem item, HashSet<int> ids)
        {
            var inv = item.parentInventory;
            for (int depth = 0; inv != null && depth < 10; depth++)
            {
                var owner = GraphUtils.FindParentType<GameItem>(inv);
                if (owner == null || owner == item) return false;
                if (ids.Contains(owner.uniqueId)) return true;
                inv = owner.parentInventory;
            }
            return false;
        }

        private static void HostSendItems(List<int> ids)
        {
            if (!CoopSession.IsHost) return;
            var index = CoopWorld.BuildIndex();
            foreach (int id in ids)
                if (index.TryGetValue(id, out var item)) SendItem(item);
        }

        /// <summary>用游戏自己的 EncodeItem 编码物品（含容器内容），物品特征另外用 ES3 序列化。</summary>
        private static void SendItem(GameItem item)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store.savedItemFeatureList == null) store.savedItemFeatureList = new List<ItemFeature>();
                int before = store.savedItemFeatureList.Count;
                string json = store.EncodeItem(item);
                var features = store.savedItemFeatureList.Skip(before).ToList();
                store.savedItemFeatureList.RemoveRange(before, store.savedItemFeatureList.Count - before);
                byte[] fbytes = features.Count > 0 ? ES3.Serialize<List<ItemFeature>>(features) : new byte[0];
                CoopSession.Send(new ItemDataMsg { UniqueId = item.uniqueId, Json = json, Features = fbytes, InvCount = CoopWorld.ContentsOf(item).Count }, Delivery.Reliable);
            }
            catch (Exception e)
            {
                CoopLog.Warn($"编码物品 {item?.identifier}#{item?.uniqueId} 失败: {e.Message}");
            }
        }

        /// <summary>只发物品本身（不带里面的东西），客机原地更新。</summary>
        private static void SendItemState(GameItem item)
        {
            try
            {
                var store = PlayerStore.Instance;
                if (store.savedItemFeatureList == null) store.savedItemFeatureList = new List<ItemFeature>();
                int before = store.savedItemFeatureList.Count;
                string json = store.EncodeItem(item);
                var features = store.savedItemFeatureList.Skip(before).Where(f => f != null && f.parentItemUniqueId == item.uniqueId).ToList();
                store.savedItemFeatureList.RemoveRange(before, store.savedItemFeatureList.Count - before);
                var state = JsonUtility.FromJson<SaveState>(json);
                if (state?.saveItems == null || state.saveItems.Count == 0) { SendItem(item); return; }
                state.saveItems = new List<SaveItemNode> { state.saveItems[0] };
                byte[] fbytes = features.Count > 0 ? ES3.Serialize<List<ItemFeature>>(features) : new byte[0];
                CoopSession.Send(new ItemDataMsg
                {
                    UniqueId = item.uniqueId, Json = JsonUtility.ToJson(state), Features = fbytes,
                    StateOnly = true, InvCount = CoopWorld.ContentsOf(item).Count,
                }, Delivery.Reliable);
            }
            catch (Exception e)
            {
                CoopLog.Warn($"编码物品状态 {item?.identifier}#{item?.uniqueId} 失败，改发完整的: {e.Message}");
                SendItem(item);
            }
        }

        /// <summary>主机本地刚挪了物品：不等下一次定时扫描，马上发（拖东西时对方看到的延迟少 0.4 秒）。</summary>
        internal static void SweepSoon()
        {
            // 连续挪很多东西时（例如结算）最多每 0.15 秒扫一次，扫描本身要遍历店里所有物品
            if (CoopWorld.HostActive) _nextSweep = Mathf.Min(_nextSweep, Mathf.Max(Time.unscaledTime + 0.05f, _lastSweepAt + 0.15f));
        }

        // ───── 校验值 ─────

        // 不用泛型的 FieldRefAccess<T, bool>：游戏的扫描器会把泛型参数 bool 当成"反射系统类型"而拒绝加载
        private static readonly System.Reflection.FieldInfo FeatureExposedField = AccessTools.Field(typeof(ItemFeature), "isFeatureExposed");
        private static readonly System.Reflection.FieldInfo FeatureDiscoveredField = AccessTools.Field(typeof(ItemFeature), "isFeatureDiscovered");
        private static bool FeatureExposed(ItemFeature f) => FeatureExposedField != null && (bool)FeatureExposedField.GetValue(f);
        private static bool FeatureDiscovered(ItemFeature f) => FeatureDiscoveredField != null && (bool)FeatureDiscoveredField.GetValue(f);

        public static bool IsFeatureDiscovered(ItemFeature f) => FeatureDiscovered(f);
        public static void SetFeatureDiscovered(ItemFeature f, bool v) => FeatureDiscoveredField?.SetValue(f, v);

        /// <summary>物品自身的状态（不含位置，不含容器内容）：标识、数量、标签、特征。</summary>
        public static uint StateHash(GameItem item)
        {
            uint h = 2166136261;
            h = Fnv(h, item.identifier);
            h = Fnv(h, item.unitCount);
            // 物品价值（试纸用过、刮刮乐刮开后会改成 0，中奖后改成奖金）
            h = Fnv(h, item.unitValue.GetHashCode());
            string name = item.name, desc = item.shortDescription, flavor = item.flavorText;
            if (CoopSession.IsClient && HostTexts.TryGetValue(item.uniqueId, out var ht)) { name = ht.name; desc = ht.desc; flavor = ht.flavor; }
            h = Fnv(h, name ?? "");
            h = Fnv(h, desc ?? "");
            h = Fnv(h, flavor ?? "");
            try
            {
                var dict = item.state?.dict;
                if (dict != null)
                {
                    foreach (var kv in dict.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        var t = kv.Value;
                        if (t == null) continue;
                        // 每个人自己上次看的是哪个标签页（关窗口时写），不算物品状态
                        if (kv.Key == "CONTENT_TABS_STRING") continue;
                        h = Fnv(h, kv.Key);
                        h = Fnv(h, t.valueEnabled ? 1 : 0);
                        h = Fnv(h, t.valueInt);
                        h = Fnv(h, t.valueLong.GetHashCode());
                        h = Fnv(h, t.valueFloat.GetHashCode());
                        // 温度（加热板、冰箱、放凉中的容器）只写在 double 里，以前没算进来，客机的温度一直不动。
                        // 按 0.5 取整，免得每秒都因为很小的变化重发
                        h = Fnv(h, ((long)Math.Round(t.valueDouble * 2)).GetHashCode());
                        h = Fnv(h, t.valueBool ? 1 : 0);
                        h = Fnv(h, t.GetString());
                    }
                }
                var feats = item.itemFeatures;
                if (feats != null)
                {
                    h = Fnv(h, feats.Count);
                    foreach (var f in feats)
                    {
                        if (f == null) continue;
                        h = Fnv(h, f.identifier);
                        h = Fnv(h, (int)f.featureType);
                        h = Fnv(h, (int)f.valueStage);
                        h = Fnv(h, FeatureExposed(f) ? 1 : 0);
                        h = Fnv(h, FeatureDiscovered(f) ? 1 : 0);
                        h = Fnv(h, f.isExposing ? 1 : 0);
                        h = Fnv(h, f.isDisabled ? 1 : 0);
                        h = Fnv(h, f.customIntValue1);
                        // 标签机"重复上次标签"只改假成色；扫描仪匹配会同时改真假成色和"已匹配"
                        h = Fnv(h, f.fakeCondition?.identifier ?? "");
                        h = Fnv(h, f.realCondition?.identifier ?? "");
                        h = Fnv(h, f.isFeatureMatch ? 1 : 0);
                    }
                }
            }
            catch { }
            return h;
        }

        private static uint InvHash(List<ItemSlot> items)
        {
            uint h = 2166136261;
            foreach (var s in items.OrderBy(i => i.UniqueId))
            {
                h = Fnv(h, s.UniqueId); h = Fnv(h, s.X); h = Fnv(h, s.Y); h = Fnv(h, s.Orientation);
                h = Fnv(h, s.Flipped ? 1 : 0); h = Fnv(h, s.Count); h = Fnv(h, (int)s.StateHash);
            }
            return h;
        }

        internal static uint Fnv(uint h, int v)
        {
            unchecked
            {
                for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (i * 8)); h *= 16777619; }
            }
            return h;
        }

        internal static uint Fnv(uint h, string s)
        {
            if (s == null) return Fnv(h, -1);
            unchecked
            {
                foreach (char c in s) { h ^= c; h *= 16777619; }
            }
            return Fnv(h, s.Length);
        }

        /// <summary>整店物品的校验值（调试用）：所有物品的 id、所在格子、位置、数量。</summary>
        public static uint WorldItemsHash()
        {
            var entries = new List<(int id, InvRef r, int x, int y, int o, bool f, int c)>();
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
                entries.Add((item.uniqueId, r, x, y, o, f, item.unitCount));
            });
            uint h = 2166136261;
            foreach (var e in entries.OrderBy(e => e.id))
            {
                h = Fnv(h, e.id); h = Fnv(h, e.r.Kind); h = Fnv(h, e.r.Owner); h = Fnv(h, e.x); h = Fnv(h, e.y); h = Fnv(h, e.o); h = Fnv(h, e.f ? 1 : 0); h = Fnv(h, e.c);
            }
            return h;
        }

        // ───── 主机：执行客机的移动请求 ─────

        public static void HostHandleRequest(RequestMsg req)
        {
            switch (req.Kind)
            {
                case RequestKind.MoveItem: HostMove(req); break;
                case RequestKind.StackItem: HostStack(req); break;
                case RequestKind.GrabItem: HostGrab(req.A); break;
                case RequestKind.ReleaseItem: if (Holders.TryGetValue(req.A, out int p) && p == 2) Holders.Remove(req.A); break;
                case RequestKind.UseOnItem: HostUseOnItem(req.A, req.B); break;
                case RequestKind.AutoPlace: HostAutoPlace(req); break;
            }
        }

        /// <summary>
        /// 主机：多选拖放的一件。客机按自己的格子给每件算位置，因为本地并没有真的放，几件会算到同一个空位，
        /// 主机放了第一件后其余的都被挡回去（用户 2026-11-27：熔炉没法多选矿石拖进去）。所以这里由主机自己找位置，和单人时一样。
        /// </summary>
        private static void HostAutoPlace(RequestMsg req)
        {
            var item = CoopWorld.FindItem(req.A);
            var inv = CoopWorld.Resolve(new InvRef((byte)req.B, req.C));
            if (item == null || inv == null)
            {
                CoopLog.Warn($"P2 的放置请求无效：物品 {req.A} 或格子 {req.B}:{req.C} 不存在");
                ForceResend(item);
                return;
            }
            if (Holders.TryGetValue(item.uniqueId, out int holder) && holder != 2)
            {
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_item_held");
                ForceResend(item);
                return;
            }
            int placed = 0;
            try
            {
                using (CoopWorld.Apply()) placed = GraphUtils.TryAcceptAll(inv, item, req.E > 0 ? req.E : -1);
            }
            catch (Exception e) { CoopLog.Warn($"替 P2 放 {item.identifier} 出错: {e.Message}"); }
            if (placed <= 0) ForceResend(item);
        }

        /// <summary>
        /// 主机：替客机"把物品 A 用在物品 B 上"。和游戏自己的流程一样：先过一遍 ItemBehaviourManager，再检查一次能不能用，然后 GameItem.Target。
        /// 结果（老鼠死了、被宰成肉、鱼子罐、鱼的状态……）由平常的物品同步发回客机。
        /// </summary>
        private static void HostUseOnItem(int toolId, int targetId)
        {
            var tool = CoopWorld.FindItem(toolId);
            var target = CoopWorld.FindItem(targetId);
            if (tool == null || target == null)
            {
                CoopLog.Warn($"P2 的使用请求无效：物品 {toolId} 或 {targetId} 不存在");
                ForceResend(tool);
                ForceResend(target);
                return;
            }
            try
            {
                using (CoopWorld.Apply())
                {
                    if (!tool.MayTarget(target) || !tool.CanTarget(target))
                    {
                        CoopLog.Info($"P2 把 {tool.identifier} 用在 {target.identifier} 上：主机这边不允许");
                        ForceResend(tool);
                        ForceResend(target);
                        return;
                    }
                    ItemBehaviourManager.current?.Target(tool, target);
                    if (tool.MayTarget(target) && tool.CanTarget(target)) tool.Target(target);
                    CoopLog.Info($"P2 把 {tool.identifier}#{tool.uniqueId} 用在 {target.identifier}#{target.uniqueId} 上");
                }
            }
            catch (Exception e) { CoopLog.Error($"执行 P2 的使用请求出错（{tool.identifier} → {target.identifier}）: {e}"); }
        }

        private static void HostMove(RequestMsg req)
        {
            var item = CoopWorld.FindItem(req.A);
            var inv = CoopWorld.Resolve(new InvRef((byte)req.B, req.C));
            RequestMsg.UnpackPos(req.D, out int x, out int y, out int o, out bool f);
            int amount = req.E;
            if (item == null || inv == null)
            {
                CoopLog.Warn($"P2 的移动请求无效：物品 {req.A} 或格子 {req.B}:{req.C} 不存在");
                ForceResend(item);
                return;
            }
            // 客机发来的物品种类对不上：客机那件是本地生成、编号碰巧和主机的另一件物品一样，不能把主机这件挪走
            if (!string.IsNullOrEmpty(req.S) && item.identifier != req.S)
            {
                CoopLog.Warn($"P2 的移动请求物品对不上：编号 {req.A} 在主机是 {item.identifier}，客机是 {req.S}，忽略");
                return;
            }
            if (Holders.TryGetValue(item.uniqueId, out int holder) && holder != 2)
            {
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_item_held");
                ForceResend(item);
                return;
            }
            // 已经在目标位置（客机把东西拖到容器图标上时同一个请求会连发几十次）：不再取出放回，免得格子钩子反复跑
            try
            {
                if (ReferenceEquals(item.parentInventory, inv) && (amount <= 0 || amount >= item.unitCount))
                {
                    CoopWorld.ReadPos(item, out int x0, out int y0, out int o0, out bool f0);
                    if (x0 == x && y0 == y && o0 == o && f0 == f) return;
                }
            }
            catch { }
            try
            {
                var shape = new GridShapeBuilder(item.modifiedShape).SetTransform(x, y, f, o).Build();
                if (amount <= 0) amount = item.unitCount;
                var marker = inv.TryInventorySlot(item, amount, shape, null);
                if (marker == null || !marker.IsValid())
                {
                    // 放不下（例如被先到的人占了格子）：物品留在原位
                    ForceResend(item);
                    return;
                }
                using (CoopWorld.AsActor(2))
                    marker.TryAcceptOnce(amount);
            }
            catch (Exception e)
            {
                CoopLog.Error($"执行 P2 的移动请求出错: {e}");
                ForceResend(item);
            }
        }

        private static void HostStack(RequestMsg req)
        {
            var item = CoopWorld.FindItem(req.A);
            var target = CoopWorld.FindItem(req.B);
            if (item == null || target == null || item == target || item.identifier != target.identifier) { ForceResend(item); return; }
            int amount = req.E <= 0 ? item.unitCount : Math.Min(req.E, item.unitCount);
            using (CoopWorld.AsActor(2))
                SlotMarker.StackItemUnchecked(item, target, amount);
        }

        private static void HostGrab(int id)
        {
            bool granted = !Holders.TryGetValue(id, out int holder) || holder == 2;
            if (granted) Holders[id] = 2;
            CoopSession.Send(new LockResultMsg { UniqueId = id, Granted = granted, Holder = granted ? 2 : holder }, Delivery.Reliable);
        }

        /// <summary>主机：两边物品不一致，下一次扫描把所有格子重发一遍（客机按校验值发现不同的物品会再要完整数据）。</summary>
        internal static void HostResyncAll()
        {
            SentInvHash.Clear();
            _nextSweep = 0f;
        }

        /// <summary>请求没执行成功：让下一次扫描重新发这个物品所在的格子，客机那边会被纠正回原位。</summary>
        private static void ForceResend(GameItem item)
        {
            if (item == null) { SentInvHash.Clear(); return; }
            var r = CoopWorld.RefOf(item.parentInventory);
            if (r.IsValid) SentInvHash.Remove(r);
            _nextSweep = 0f;
        }

        /// <summary>主机本地开始拖动：如果 P2 正拿着它，不让拖。</summary>
        internal static bool HostMayGrab(GameItem item)
        {
            if (item == null || !CoopWorld.HostActive) return true;
            if (Holders.TryGetValue(item.uniqueId, out int holder) && holder == 2)
            {
                UI.Overlay.Toast(L.T("toast_item_held_by", UI.Overlay.Partner()), 2f);
                return false;
            }
            Holders[item.uniqueId] = 1;
            return true;
        }

        internal static void HostReleased(GameItem item)
        {
            if (item != null && Holders.TryGetValue(item.uniqueId, out int h) && h == 1) Holders.Remove(item.uniqueId);
        }

        // ═════════════ 客机 ═════════════

        public static void OnLocalWorldLoaded()
        {
            HostTexts.Clear();
            HostLocations.Clear();
            Orphans.Clear();
            PendingInv.Clear();
            Parked.Clear();
            Requested.Clear();
            RequestQueue.Clear();
            LocalHeld = null;
        }

        private static void ClientUpdate()
        {
            float now = Time.unscaledTime;
            // 同一帧里要的合成一条，当帧就发（以前攒 0.05 秒）
            if (RequestQueue.Count > 0)
            {
                CoopSession.Send(new ItemRequestMsg { Ids = new List<int>(RequestQueue) }, Delivery.Reliable);
                RequestQueue.Clear();
            }
            ExpirePredictions(now);
            if (now >= _nextOrphanCheck)
            {
                _nextOrphanCheck = now + 0.5f;
                try { CleanupOrphans(now); }
                catch (Exception e) { CoopLog.Warn("清理多余物品出错: " + e.Message); }
            }
        }

        private static void RequestItem(int id)
        {
            if (Requested.Add(id)) RequestQueue.Add(id);
        }

        private static void ClientApplyInv(InvStateMsg m)
        {
            if (!CoopSession.IsClient || !CoopWorld.WorldLoaded) return;
            _lastItemMsgAt = Time.unscaledTime;
            var index = CoopWorld.BuildIndex();
            var inv = CoopWorld.Resolve(m.Inv, index);
            if (inv == null)
            {
                // 容器还没到：先记下，等容器物品到了再应用
                if (m.Inv.IsContainer) { PendingInv[m.Inv] = m; RequestItem(m.Inv.Owner); }
                return;
            }
            PendingInv.Remove(m.Inv);
            StoreFlow.MarkTabletDirty();
            float now = Time.unscaledTime;
            var listed = new HashSet<int>();

            using (CoopWorld.Apply())
            {
                foreach (var slot in m.Items)
                {
                    listed.Add(slot.UniqueId);
                    HostLocations[slot.UniqueId] = new HostLoc { Inv = m.Inv, Slot = slot };
                    Orphans.Remove(slot.UniqueId);
                    if (!index.TryGetValue(slot.UniqueId, out var item) && !Parked.TryGetValue(slot.UniqueId, out item))
                    {
                        RequestItem(slot.UniqueId);
                        continue;
                    }
                    bool needsMove = NeedsMove(item, inv, slot);
                    // 客机刚预先挪过、主机的确认还没到：这条可能是主机执行请求之前发的旧状态，先不拉回去（过时限后再按主机的放）
                    if (needsMove && IsPredicted(slot.UniqueId) && !Parked.ContainsKey(slot.UniqueId)) needsMove = false;
                    else if (!needsMove) Predicted.Remove(slot.UniqueId);
                    if (Parked.Remove(slot.UniqueId) || needsMove) MoveLocal(item, inv, slot);
                    if (item.unitCount != slot.Count)
                    {
                        item.unitCount = slot.Count;
                        try { item.Validate(); } catch { }
                    }
                    if (StateHash(item) != slot.StateHash) RequestItem(slot.UniqueId);
                }
            }

            // 这个格子里有、但主机列表里没有的物品：等一会儿，看它是不是被挪去别的格子了
            List<GameItem> current;
            try { current = inv.childItems; } catch { current = new List<GameItem>(); }
            foreach (var item in current)
            {
                if (item == null || listed.Contains(item.uniqueId) || IsPredicted(item.uniqueId)) continue;
                if (!Orphans.ContainsKey(item.uniqueId)) Orphans[item.uniqueId] = now;
                if (HostLocations.TryGetValue(item.uniqueId, out var loc) && loc.Inv.Equals(m.Inv)) HostLocations.Remove(item.uniqueId);
            }
        }

        private static bool NeedsMove(GameItem item, GameInventory inv, ItemSlot slot)
        {
            if (!ReferenceEquals(item.parentInventory, inv)) return true;
            CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
            return x != slot.X || y != slot.Y || o != slot.Orientation || f != slot.Flipped;
        }

        private static void MoveLocal(GameItem item, GameInventory inv, ItemSlot slot)
        {
            try
            {
                item.parentInventory?.Expel(item);
                item.modifiedShape = new GridShapeBuilder(item.modifiedShape).SetTransform(slot.X, slot.Y, slot.Flipped, slot.Orientation);
                if (!inv.UncheckedAccept(item))
                {
                    CoopLog.Warn($"客机放置物品失败: {item.identifier}#{item.uniqueId} → {CoopWorld.RefOf(inv)} ({slot.X},{slot.Y})");
                    Parked[item.uniqueId] = item;
                }
            }
            catch (Exception e)
            {
                CoopLog.Warn($"客机移动物品出错 {item?.identifier}#{item?.uniqueId}: {e.Message}");
            }
        }

        private static void ClientApplyItem(ItemDataMsg m)
        {
            if (!CoopSession.IsClient || !CoopWorld.WorldLoaded) return;
            _lastItemMsgAt = Time.unscaledTime;
            Requested.Remove(m.UniqueId);
            StoreFlow.MarkTabletDirty();
            using (CoopWorld.Apply())
            {
#if COOP_DEV
                long p0 = Debugging.FrameProbe.Now();
#endif
                var index = CoopWorld.BuildIndex();
#if COOP_DEV
                Debugging.FrameProbe.Add("apply.index", p0); p0 = Debugging.FrameProbe.Now();
#endif
                GameInventory oldInv = null;
                ItemSlot? oldSlot = null;
                if (m.StateOnly)
                {
                    // 只有物品本身：客机有这件物品就原地改，没有或者对不上就要完整的
                    if (!(index.TryGetValue(m.UniqueId, out var self) || Parked.TryGetValue(m.UniqueId, out self)) || !ApplyRootState(m, self))
                        RequestItem(m.UniqueId);
                    return;
                }
                if (index.TryGetValue(m.UniqueId, out var existing) || Parked.TryGetValue(m.UniqueId, out existing))
                {
                    // 只是状态变了（结构没变）：直接改现有的物品，不删了重建（重建一件大约要一百多毫秒，
                    // 一直在变的物品——比如活的动物——每隔几秒就会重发一批，重建会让客机一卡一卡的）
                    bool inPlace = false;
                    try { inPlace = TryUpdateInPlace(m, existing); }
                    catch (Exception e) { CoopLog.Warn($"原地更新物品 #{m.UniqueId} 出错，改为重建: {e.Message}"); }
#if COOP_DEV
                    Debugging.FrameProbe.Add(inPlace ? "apply.inplace" : "apply.inplace-miss", p0); p0 = Debugging.FrameProbe.Now();
                    if (inPlace) Debugging.FrameProbe.Add("res " + existing.identifier + "(原地)", Debugging.FrameProbe.Now());
#endif
                    if (inPlace) return;
                    oldInv = existing.parentInventory;
                    CoopWorld.ReadPos(existing, out int ox, out int oy, out int oo, out bool of);
                    oldSlot = new ItemSlot { UniqueId = m.UniqueId, X = (short)ox, Y = (short)oy, Orientation = (byte)oo, Flipped = of, Count = existing.unitCount };
                    DestroyLocal(existing, alsoChildren: true);
                    Parked.Remove(m.UniqueId);
                }
#if COOP_DEV
                Debugging.FrameProbe.Add("apply.destroy", p0); p0 = Debugging.FrameProbe.Now();
#endif

                GameItem item;
                try { item = Decode(m); }
                catch (Exception e)
                {
                    CoopLog.Warn($"解码物品 #{m.UniqueId} 失败: {e.Message}");
                    return;
                }
                if (item == null) return;
#if COOP_DEV
                Debugging.FrameProbe.Add("apply.decode", p0); p0 = Debugging.FrameProbe.Now();
                Debugging.FrameProbe.Add("res " + item.identifier, Debugging.FrameProbe.Now());
#endif

                if (HostLocations.TryGetValue(m.UniqueId, out var loc))
                {
                    var inv = CoopWorld.Resolve(loc.Inv);
                    if (inv != null) { MoveLocal(item, inv, loc.Slot); }
                    else Parked[m.UniqueId] = item;
                }
                else if (oldInv != null && oldSlot.HasValue)
                {
                    MoveLocal(item, oldInv, oldSlot.Value);
                }
                else
                {
                    Parked[m.UniqueId] = item;
                }

#if COOP_DEV
                Debugging.FrameProbe.Add("apply.place", p0); p0 = Debugging.FrameProbe.Now();
#endif
                // 容器带进来的子物品如果在别处已经有同 id 的旧副本，删掉旧的
                RemoveDuplicatesOf(item);
#if COOP_DEV
                Debugging.FrameProbe.Add("apply.dups", p0);
#endif

                // 这件物品有格子：之前没法应用的格子状态现在可以应用了（机器有好几个格子）
                foreach (var pending in PendingInv.Where(kv => kv.Key.IsContainer && kv.Key.Owner == m.UniqueId).Select(kv => kv.Value).ToList())
                    ClientApplyInv(pending);
            }
        }

        /// <summary>
        /// 收到的物品和本地现有的结构完全一样（同样的物品 id、同样的父子关系）时，把数量、标签、价值、特征直接写到现有物品上，
        /// 再像游戏改标签时一样调用 ValidateShapeState 刷新。结构不一样返回 false，由调用方删了重建。
        /// </summary>
        private static bool TryUpdateInPlace(ItemDataMsg m, GameItem existing)
        {
            var nodes = JsonUtility.FromJson<SaveState>(m.Json)?.saveItems;
            if (nodes == null || nodes.Count == 0 || nodes[0].uniqueId != existing.uniqueId) return false;
            // 格子数变了（例如储物舱装了扩展包多出标签页）：结构变了，删了重建
            if (CoopWorld.ContentsOf(existing).Count != m.InvCount) return false;

            // 本地：这件物品和它里面所有的物品，以及每件的父物品
            var local = new Dictionary<int, GameItem> { [existing.uniqueId] = existing };
            var localParent = new Dictionary<int, int>();
            foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(existing))
            {
                if (it == existing) continue;
                if (local.ContainsKey(it.uniqueId)) return false;
                local[it.uniqueId] = it;
                var owner = GraphUtils.FindParentType<GameItem>(it.parentInventory);
                localParent[it.uniqueId] = owner != null ? owner.uniqueId : 0;
            }
            if (local.Count != nodes.Count) return false;

            // 收到的：同样的物品、同样的父子关系
            var uidByUuid = new Dictionary<long, int>();
            foreach (var n in nodes) uidByUuid[n.uuid] = n.uniqueId;
            var remoteParent = new Dictionary<int, int>();
            foreach (var n in nodes)
            {
                if (!local.TryGetValue(n.uniqueId, out var it) || it.identifier != n.identifier) return false;
                foreach (long c in n.childItems)
                    if (uidByUuid.TryGetValue(c, out int cuid)) remoteParent[cuid] = n.uniqueId; else return false;
            }
            foreach (var kv in localParent)
                if (!remoteParent.TryGetValue(kv.Key, out int p) || p != kv.Value) return false;

            var before = new Dictionary<int, uint>();
            foreach (var kv in local) before[kv.Key] = StateHash(kv.Value);

            foreach (var n in nodes)
            {
                var it = local[n.uniqueId];
                it.unitCount = n.unitCount;
                it.state = n.itemState.Clone();
                it.unitBaseValue = n.unitBaseValue;
                it.unitValue = n.unitValue;
                it.lateUnitValue = n.lateUnitValue;
                it.backupUnitValue = n.backupUnitValue;
                CopyTexts(n, it);
                if (!string.IsNullOrEmpty(n.spritePath) && (n.spritePath != it.spritePath || n.spriteAtlasPath != it.spriteAtlasPath))
                    ApplySprite(it, n);
            }

            // 特征以主机为准：先清掉，再按 uniqueId 挂回去
            foreach (var it in local.Values) it.RemoveAllFeature();
            if (m.Features != null && m.Features.Length > 0)
                foreach (var f in ES3.Deserialize<List<ItemFeature>>(m.Features))
                    if (f != null && local.TryGetValue(f.parentItemUniqueId, out var owner)) owner.itemFeatures.Add(f);

            // 只刷新真的变了的物品（里面的先刷，外面的后刷）
            foreach (var n in Enumerable.Reverse(nodes))
            {
                var it = local[n.uniqueId];
                if (StateHash(it) != before[n.uniqueId])
                {
                    it.ValidateShapeState();
                    MachineSync.AfterStateApplied(it);
                }
            }
            return true;
        }

        /// <summary>只更新物品本身（数量、标签、价值、图、特征）。格子数和主机不一样（结构变了，例如加了扩展包）返回 false。</summary>
        private static bool ApplyRootState(ItemDataMsg m, GameItem existing)
        {
            var nodes = JsonUtility.FromJson<SaveState>(m.Json)?.saveItems;
            if (nodes == null || nodes.Count == 0) return false;
            var n = nodes[0];
            if (n.uniqueId != existing.uniqueId || n.identifier != existing.identifier) return false;
            if (CoopWorld.ContentsOf(existing).Count != m.InvCount) return false;
            uint before = StateHash(existing);
            existing.unitCount = n.unitCount;
            existing.state = n.itemState.Clone();
            existing.unitBaseValue = n.unitBaseValue;
            existing.unitValue = n.unitValue;
            existing.lateUnitValue = n.lateUnitValue;
            existing.backupUnitValue = n.backupUnitValue;
            CopyTexts(n, existing);
            if (!string.IsNullOrEmpty(n.spritePath) && (n.spritePath != existing.spritePath || n.spriteAtlasPath != existing.spriteAtlasPath))
                ApplySprite(existing, n);
            existing.RemoveAllFeature();
            if (m.Features != null && m.Features.Length > 0)
                foreach (var f in ES3.Deserialize<List<ItemFeature>>(m.Features))
                    if (f != null && f.parentItemUniqueId == existing.uniqueId) existing.itemFeatures.Add(f);
            if (StateHash(existing) != before)
            {
                existing.ValidateShapeState();
                MachineSync.AfterStateApplied(existing);
            }
            return true;
        }

        /// <summary>名字、简介、说明（例如警报模块切换、葡萄酒瓶倒空后会改），和游戏读档时一样处理缺失的翻译。</summary>
        /// <summary>
        /// 换成主机的图，形状也跟主机：游戏改外观时（老鼠被杀或长大、鱼长大）用的是 SetSpriteAndShape，
        /// 以前客机只换图，占的格子还是旧尺寸，拖放判断和主机不一致。
        /// </summary>
        private static void ApplySprite(GameItem it, SaveItemNode n)
        {
            it.SetSprite(n.spriteAtlasPath, n.spritePath);
            try { if (n.itemShape != null) it.SetShape(n.itemShape.Build()); }
            catch (Exception e) { CoopLog.Warn($"按主机设置 {it.identifier} 的形状出错: {e.Message}"); }
        }

        /// <summary>
        /// 客机：主机发来的物品原文（名字、简介、风味文字）。客机会把"缺翻译"的占位文字换成自己语言的文字，
        /// 两边语言不同时，按显示的文字算校验值永远对不上，那件物品每次同步都会被整件重建。客机算校验值时用主机的原文。
        /// </summary>
        private static readonly Dictionary<int, (string name, string desc, string flavor)> HostTexts = new Dictionary<int, (string, string, string)>();

        private static void CopyTexts(SaveItemNode n, GameItem it)
        {
            HostTexts[it.uniqueId] = (n.name ?? it.name, n.shortDescription ?? it.shortDescription, n.flavorText ?? it.flavorText);
            if (n.name != null) it.name = LocHelper.RelocalizeIfMissing(n.name);
            if (n.shortDescription != null) it.shortDescription = LocHelper.RelocalizeIfMissing(n.shortDescription);
            if (n.flavorText != null) it.flavorText = LocHelper.RelocalizeIfMissing(n.flavorText);
        }

        /// <summary>和 PlayerStore.DecodeSaveItem 一样的解码和读档修复步骤，再把物品特征挂回去。</summary>
        private static GameItem Decode(ItemDataMsg m)
        {
            var root = SaveManager.DecodeNodes(JsonUtility.FromJson<SaveState>(m.Json).saveItems);
            if (root == null) return null;
            foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(root))
            {
                MachineHelper.LoadUpgrade(it);
                SpriteHelper.UpdateWaterContainerSprite(it);
                GeneralHelper.LoadLockItem(it);
                PlantTraitList.LoadEdibleProduce(it);
                PlantTraitList.LoadTasteFeature(it);
                GeneralHelper.LoadNonOwnedToolTag(it);
                GeneralHelper.LoadImportantStoryItemTag(it);
                GeneralHelper.LoadHazardousWasteTag(it);
                ScavHelper.LoadScavTokenTag(it);
                LockHelper.LoadLockedContainer(it);
                MachineBrokenHelper.LoadBrokenMachine(it);
                MachineHelper.OnLoad(it);
                MachineTurboBoosterAdv.LoadTurboBoostEligibleTag(it);
                CurrentConverterHelper.OnLoad(it);
                it.onLoaded?.Invoke(it);
            }
            if (m.Features != null && m.Features.Length > 0)
            {
                var features = ES3.Deserialize<List<ItemFeature>>(m.Features);
                var byId = new Dictionary<int, GameItem>();
                foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(root))
                    if (!byId.ContainsKey(it.uniqueId)) byId[it.uniqueId] = it;
                if (!byId.ContainsKey(root.uniqueId)) byId[root.uniqueId] = root;
                foreach (var it in byId.Values) it.RemoveAllFeature();
                foreach (var f in features)
                    if (f != null && byId.TryGetValue(f.parentItemUniqueId, out var owner)) owner.itemFeatures.Add(f);
            }
            return root;
        }

        private static void RemoveDuplicatesOf(GameItem root)
        {
            var mine = new HashSet<GameItem>();
            var ids = new HashSet<int>();
            mine.Add(root);
            ids.Add(root.uniqueId);
            foreach (var it in GraphUtils.FindAllChildrenType<GameItem>(root)) { mine.Add(it); ids.Add(it.uniqueId); }
            var extras = new List<GameItem>();
            CoopWorld.ForEachItem((it, inv, r) => { if (ids.Contains(it.uniqueId) && !mine.Contains(it)) extras.Add(it); });
            foreach (var it in Parked.Values) if (ids.Contains(it.uniqueId) && !mine.Contains(it)) extras.Add(it);
            foreach (var it in extras)
            {
                CoopLog.Info($"删除重复的物品副本 {it.identifier}#{it.uniqueId}");
                Parked.Remove(it.uniqueId);
                DestroyLocal(it, alsoChildren: true);
            }
        }

        private static void DestroyLocal(GameItem item, bool alsoChildren)
        {
            try
            {
                item.parentInventory?.Expel(item);
                item.Destroy();
            }
            catch (Exception e)
            {
                CoopLog.Warn($"客机删除物品出错 {item?.identifier}#{item?.uniqueId}: {e.Message}");
            }
        }

        private static void CleanupOrphans(float now)
        {
            if (Orphans.Count == 0) return;
            var index = CoopWorld.BuildIndex();
            using (CoopWorld.Apply())
            {
                foreach (var kv in Orphans.ToList())
                {
                    if (now - kv.Value < OrphanGrace) continue;
                    if (LocalHeld != null && LocalHeld.uniqueId == kv.Key) continue;
                    Orphans.Remove(kv.Key);
                    if (!index.TryGetValue(kv.Key, out var item)) continue;
                    if (HostLocations.TryGetValue(kv.Key, out var loc))
                    {
                        var inv = CoopWorld.Resolve(loc.Inv, index);
                        if (inv != null && NeedsMove(item, inv, loc.Slot)) MoveLocal(item, inv, loc.Slot);
                    }
                    else
                    {
                        // 主机那里已经没有这件物品了（卖掉、用掉，或者是客机本地误生成的）
                        DestroyLocal(item, alsoChildren: true);
                    }
                }
            }
        }

        // ───── 客机：把拖放变成请求 ─────

        internal static bool ClientInterceptsMoves => CoopWorld.ClientActive && !CoopWorld.Applying && !Snapshot.ClientLoading;

        internal static void ClientRequestMove(GameItem item, GameInventory target, GridShapeBuilder shape, int amount)
        {
            var r = CoopWorld.RefOf(target);
            if (item == null || !r.IsValid)
            {
                CoopLog.Warn($"客机移动请求无法定位格子：{item?.identifier} → {target}");
                return;
            }
            // 主机从没告诉过客机的物品 = 客机自己的游戏逻辑刚生成的（主机那边没有）。记一次是什么东西，方便查是哪段逻辑在客机上偷偷跑了
            if (!HostLocations.ContainsKey(item.uniqueId) && LoggedLocalOnly.Add(item.uniqueId))
                CoopLog.Warn($"客机想移动一件主机没有的物品：{item.identifier}#{item.uniqueId} → {r}（可能是客机本地生成的）\n" + StackTraceUtility.ExtractStackTrace());
            int pos = RequestMsg.PackPos(shape.minX, shape.minY, shape.orientation, shape.flipped);
            if (IsRepeat(RequestKind.MoveItem, item.uniqueId, r.Kind, r.Owner, pos)) return;
            CoopWorld.SendRequest(RequestKind.MoveItem, a: item.uniqueId, b: r.Kind, c: r.Owner, d: pos, e: amount, s: item.identifier ?? "");
        }

        // 同一帧里完全一样的请求（拖到容器图标上放下时，游戏的循环靠返回值退出，客机拦下后返回 0，会连发 40 次）只发一次
        private static int _lastReqFrame = -1;
        private static (RequestKind, int, int, int, int) _lastReq;

        private static bool IsRepeat(RequestKind kind, int a, int b, int c, int d)
        {
            var key = (kind, a, b, c, d);
            if (_lastReqFrame == Time.frameCount && _lastReq.Equals(key)) return true;
            _lastReqFrame = Time.frameCount;
            _lastReq = key;
            return false;
        }

        private static readonly HashSet<int> LoggedLocalOnly = new HashSet<int>();

        /// <summary>
        /// 客机把一个物品用在另一个物品上（拖到它上面、选中后点它）：只发请求，本地不执行。
        /// 本地执行的话，效果只在客机这边（杀死的老鼠在主机那边还活着），生成的肉、鱼子罐主机也没有，会被删掉（用户 2026-11-23 实测）。
        /// </summary>
        internal static void ClientRequestUse(GameItem tool, GameItem target)
        {
            if (tool == null || target == null) return;
            CoopWorld.SendRequest(RequestKind.UseOnItem, a: tool.uniqueId, b: target.uniqueId);
            // 本机先播一下工具的使用声音（游戏自己的 Target 最后也是播这个），结果等主机的同步
            try { AudioManager.Instance?.TryPlayOne(tool.soundUse); } catch { }
        }

        // ───── 客机预先执行（只对普通格子里挪整件东西） ─────

        private const float PredictWindow = 1.5f;
        private static readonly Dictionary<int, float> Predicted = new Dictionary<int, float>();
        private static readonly List<int> PredictExpired = new List<int>();

        /// <summary>
        /// 这次移动能不能先在本地做：整件移动；来源和目标都是同步的格子；格子和物品都没有"放进/拿出时"的钩子
        /// （机器、垃圾桶、下水口这类放进去会有效果的格子仍然等主机）；后柜台的钩子在客机上只刷新界面，算普通格子。
        /// </summary>
        internal static bool CanPredict(GameItem item, GameInventory target, int amount)
        {
            string why = WhyNotPredict(item, target, amount);
            if (why == null) return true;
            if (LoggedPredictReasons.Add(why)) CoopLog.Info("这次移动不在客机本地先放（等主机执行）：" + why);
            return false;
        }

        private static readonly HashSet<string> LoggedPredictReasons = new HashSet<string>();

        /// <summary>不能先在本地放的原因；能放返回 null。</summary>
        internal static string WhyNotPredict(GameItem item, GameInventory target, int amount)
        {
            if (item == null || target == null) return "没有物品或格子";
            if (amount < item.unitCount) return "拆分数量";
            var from = item.parentInventory;
            var rt = CoopWorld.RefOf(target);
            var rf = CoopWorld.RefOf(from);
            if (!rt.IsValid || !rf.IsValid) return "格子不同步";
            if (!PredictableInv(target, rt) || !PredictableInv(from, rf)) return "格子不在可先放的名单里 " + rf + "→" + rt;
            if (!HostLocations.ContainsKey(item.uniqueId)) return "主机还没告诉过这件物品的位置";
            // 每件物品创建时都带一个默认的"放入"钩子（在柜台上加/去临时价格特征，主机的状态到了会整个替换），不算；
            // 机器、模块这类在它之外又挂了钩子的，或者有"拿出"钩子的，等主机
            var add = item.onSlotAddItemFunc;
            if ((add != null && add.GetInvocationList().Length > 1) || item.onSlotRemoveItemFunc != null) return "物品有额外的放入/拿出钩子 " + item.identifier;
            return null;
        }

        /// <summary>
        /// 能先在客机本地放的格子：店里的主背包、前后柜台、展示柜、暗格，以及普通容器（储物箱、背包……）里的格子。
        /// 这些格子的钩子只做记账和界面（教程提示、刷新顾客面板、临时价格特征、容器总价值加减），结果确定，主机的状态到了也以主机为准。
        /// 机器里的格子、插槽式格子（电池槽这类）、垃圾桶/下水口/售货机这些放进去有效果的格子仍然等主机。
        /// </summary>
        private static bool PredictableInv(GameInventory inv, InvRef r)
        {
            if (inv == null) return false;
            if (!r.IsContainer)
            {
                switch (r.Kind)
                {
                    case CoopWorld.InvMain: case CoopWorld.InvBack: case CoopWorld.InvFront: case CoopWorld.InvShowcase:
                    case CoopWorld.InvHidden: case CoopWorld.InvBackCounter:
                        return true;
                }
                return false;
            }
            if (!(inv is GameGridInventory)) return false;
            var owner = GraphUtils.FindParentType<GameItem>(inv);
            if (owner == null) return false;
            try { if (owner.contentWindow?.childElement is MachineryPanelRow) return false; } catch { return false; }
            return true;
        }

        internal static void BeginPredict(GameItem item) => Predicted[item.uniqueId] = Time.unscaledTime + PredictWindow;

        private static bool IsPredicted(int id) => Predicted.TryGetValue(id, out float until) && Time.unscaledTime < until;

        /// <summary>预先执行过了时限：主机说的位置和本地不一样（主机拒绝了），按主机的放回去。</summary>
        private static void ExpirePredictions(float now)
        {
            if (Predicted.Count == 0) return;
            PredictExpired.Clear();
            foreach (var kv in Predicted) if (now >= kv.Value) PredictExpired.Add(kv.Key);
            if (PredictExpired.Count == 0) return;
            var index = CoopWorld.BuildIndex();
            using (CoopWorld.Apply())
            {
                foreach (int id in PredictExpired)
                {
                    Predicted.Remove(id);
                    if (!index.TryGetValue(id, out var item) || !HostLocations.TryGetValue(id, out var loc)) continue;
                    var inv = CoopWorld.Resolve(loc.Inv, index);
                    if (inv != null && NeedsMove(item, inv, loc.Slot))
                    {
                        CoopLog.Info($"主机没有照客机预先挪的放 {item.identifier}#{id}，放回主机的位置");
                        MoveLocal(item, inv, loc.Slot);
                    }
                }
            }
        }

        internal static void ClientRequestAutoPlace(GameItem item, GameInventory target, int amount)
        {
            var r = CoopWorld.RefOf(target);
            if (item != null && IsRepeat(RequestKind.AutoPlace, item.uniqueId, r.Kind, r.Owner, 0)) return;
            if (item == null || !r.IsValid) return;
            CoopWorld.SendRequest(RequestKind.AutoPlace, a: item.uniqueId, b: r.Kind, c: r.Owner, e: amount);
        }

        internal static void ClientRequestStack(GameItem item, GameItem target, int amount)
        {
            if (item == null || target == null) return;
            CoopWorld.SendRequest(RequestKind.StackItem, a: item.uniqueId, b: target.uniqueId, e: amount);
        }

        // ───── 拿在手上的物品 ─────

        internal static void OnLocalDragStart(ItemMouseDragHandler handler, GameItem item)
        {
            LocalHeld = item;
            _dragHandler = handler;
            if (CoopWorld.ClientActive && item != null) CoopWorld.SendRequest(RequestKind.GrabItem, a: item.uniqueId);
        }

        // ───── 整组平移、整理 ─────
        // 游戏的做法是先把一组物品全部移出，再一件件放到新位置。以前客机把这拆成一件件的移动请求，主机逐件检查时被同组里
        // 还没挪走的物品挡住，只挪了一部分；客机这边移出的物品又被当成幽灵删掉、整件重建，会卡一下。现在整组交给主机做。

        /// <param name="target">游戏算出的每件物品的新形状（1.0 起整组可以旋转，见 ItemMultiSelectHandler.FormationShape）；算不出来时按平移算</param>
        internal static void ClientGroupPlace(GameInventory inv, List<GameItemElement> items, int dx, int dy, Func<GameItemElement, GridShape> target)
        {
            var r = CoopWorld.RefOf(inv);
            if (!r.IsValid || items == null) return;
            var parts = new List<string>();
            foreach (var it in items)
            {
                if (it == null || it.IsDestroyed()) continue;
                GridShape shape = null;
                try { shape = target?.Invoke(it); } catch { }
                int x, y, o; bool f;
                if (shape != null)
                {
                    var b = new GridShapeBuilder(shape);
                    x = b.minX; y = b.minY; o = b.orientation; f = b.flipped;
                }
                else
                {
                    CoopWorld.ReadPos(it, out x, out y, out o, out f);
                    x += dx; y += dy;
                }
                parts.Add(it.uniqueId + "," + RequestMsg.PackPos(x, y, o, f));
            }
            if (parts.Count > 0) CoopWorld.SendRequest(RequestKind.GroupPlace, b: r.Kind, c: r.Owner, s: string.Join(";", parts));
        }

        internal static void HostGroupPlace(RequestMsg req)
        {
            var inv = CoopWorld.Resolve(new InvRef((byte)req.B, req.C));
            if (inv == null || string.IsNullOrEmpty(req.S)) return;
            var moves = new List<(GameItem item, GridShape shape, GameInventory fromInv, GridShape fromShape)>();
            foreach (var part in req.S.Split(';'))
            {
                var p = part.Split(',');
                if (p.Length < 2 || !int.TryParse(p[0], out int id) || !int.TryParse(p[1], out int packed)) continue;
                var item = CoopWorld.FindItem(id);
                if (item == null || (Holders.TryGetValue(id, out int h) && h != 2)) { ForceResend(item); return; }
                RequestMsg.UnpackPos(packed, out int x, out int y, out int o, out bool f);
                moves.Add((item, new GridShapeBuilder(item.modifiedShape).SetTransform(x, y, f, o).Build(), item.parentInventory, item.modifiedShape));
            }
            if (moves.Count == 0) return;
            using (CoopWorld.Apply())
            using (CoopWorld.AsActor(2))
            {
                foreach (var m in moves) m.item.parentInventory?.Expel(m.item);
                int placed = 0;
                bool ok = true;
                foreach (var m in moves)
                {
                    var marker = inv.TryInventorySlot(m.item, m.item.unitCount, m.shape, null);
                    if (marker == null || !marker.IsValid()) { ok = false; break; }
                    m.item.modifiedShape = m.shape;
                    inv.UncheckedAccept(m.item);
                    placed++;
                }
                if (!ok)
                {
                    // 放不下（主机这边格子不一样）：全部放回原位
                    for (int i = 0; i < placed; i++) inv.Expel(moves[i].item);
                    foreach (var m in moves)
                    {
                        m.item.modifiedShape = m.fromShape;
                        m.fromInv?.UncheckedAccept(m.item);
                    }
                    CoopLog.Info("P2 的整组平移放不下，物品留在原位");
                }
            }
            ForceResend(null);
        }

        internal static void ClientSort(GameGridInventory inv, bool bigFirst, bool fromEnd, bool undo)
        {
            var r = CoopWorld.RefOf(inv);
            if (!r.IsValid) return;
            CoopWorld.SendRequest(RequestKind.SortInv, a: (bigFirst ? 1 : 0) | (fromEnd ? 2 : 0) | (undo ? 4 : 0), b: r.Kind, c: r.Owner);
        }

        internal static void HostSort(RequestMsg req)
        {
            var inv = CoopWorld.Resolve(new InvRef((byte)req.B, req.C)) as GameGridInventory;
            if (inv == null) return;
            using (CoopWorld.Apply())
            using (CoopWorld.AsActor(2))
            {
                if ((req.A & 4) != 0) { if (InventorySortHelper.CanUndo(inv)) InventorySortHelper.Undo(inv); }
                else if (InventorySortHelper.CanSort(inv)) InventorySortHelper.Sort(inv, (req.A & 1) != 0, (req.A & 2) != 0);
            }
            ForceResend(null);
        }

        /// <summary>多选拖动开始/结束：客机申请/释放每一件的锁；主机把每一件记成自己拿着。</summary>
        internal static void OnGroupDrag<T>(List<T> items, bool start) where T : GameItem
        {
            if (items == null || !CoopSession.IsConnected) return;
            foreach (var it in items)
            {
                if (it == null) continue;
                if (CoopWorld.ClientActive) CoopWorld.SendRequest(start ? RequestKind.GrabItem : RequestKind.ReleaseItem, a: it.uniqueId);
                else if (CoopSession.IsHost)
                {
                    if (start) { if (!Holders.TryGetValue(it.uniqueId, out int h) || h != 2) Holders[it.uniqueId] = 1; }
                    else HostReleased(it);
                }
            }
        }

        internal static void OnLocalDragEnd(GameItem item)
        {
            if (CoopWorld.ClientActive && item != null) CoopWorld.SendRequest(RequestKind.ReleaseItem, a: item.uniqueId);
            if (CoopSession.IsHost) HostReleased(item);
            LocalHeld = null;
            _dragHandler = null;
        }

        private static readonly System.Reflection.MethodInfo EndDragMethod = AccessTools.Method(typeof(ItemMouseDragHandler), "EndDrag");

        private static void ClientLockResult(LockResultMsg m)
        {
            if (m.Granted || LocalHeld == null || LocalHeld.uniqueId != m.UniqueId) return;
            // 被对方先抓到了：取消本地的拖动
            UI.Overlay.Toast(L.T("toast_item_held_by", UI.Overlay.Partner()), 2f);
            try
            {
                if (_dragHandler != null) EndDragMethod?.Invoke(_dragHandler, new object[] { true });
            }
            catch (Exception e) { CoopLog.Warn("取消拖动失败: " + e.Message); }
            LocalHeld = null;
        }

        private static int _lastHeldSent = -1;

        private static void SendHeld()
        {
            if (!CoopSession.IsConnected) return;
            float now = Time.unscaledTime;
            int id = LocalHeld != null ? LocalHeld.uniqueId : 0;
            if (id == _lastHeldSent && now < _nextHeldSend) return;
            _nextHeldSend = now + 0.25f;
            _lastHeldSent = id;
            string label = "";
            if (LocalHeld != null)
            {
                try { label = LocalHeld.GetDisplayName(); } catch { label = LocalHeld.identifier; }
            }
            CoopSession.Send(new HeldItemMsg { UniqueId = id, Label = label }, Delivery.Unreliable);
        }
    }

    // ═════════════ 补丁 ═════════════

    // 客机：拖放/快速转移等最终都会走 SlotMarker.TryAcceptOnce → 改成请求
    [HarmonyPatch(typeof(SlotMarker), nameof(SlotMarker.TryAcceptOnce))]
    internal static class Items_TryAcceptOnce
    {
        private static bool Prefix(SlotMarker __instance, int amount, ref int __result, out bool __state)
        {
            __state = false;
            if (!ItemSync.ClientInterceptsMoves || __instance.item == null) return true;
            int n = amount < 0 ? __instance.numTransfer : Math.Min(amount, __instance.numTransfer);
            if (__instance.targetItem != null)
                ItemSync.ClientRequestStack(__instance.item, __instance.targetItem, n);
            else if (__instance.inventory != null && ItemMultiSelectHandler.current != null && ItemMultiSelectHandler.current.IsGroupDragging)
                ItemSync.ClientRequestAutoPlace(__instance.item, __instance.inventory, n);   // 多选拖放：位置由主机找
            else if (__instance.inventory != null && __instance.itemGridShape != null)
            {
                var shape = new GridShapeBuilder(__instance.item.modifiedShape).SetTransform(__instance.itemGridShape);
                ItemSync.ClientRequestMove(__instance.item, __instance.inventory, shape, n);
                // 普通格子里挪整件东西：本地先放好（点了马上有反应），主机确认后不再动；主机拒绝时过一会儿放回去
                if (ItemSync.CanPredict(__instance.item, __instance.inventory, n))
                {
                    ItemSync.BeginPredict(__instance.item);
                    CoopWorld.EnterApply();
                    __state = true;
                    return true;
                }
            }
            __result = 0;
            return false;
        }

        // 本地预先执行时进了 Apply 作用域（期间其他客机拦截放行）：不管原方法是否出错都要退出
        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) CoopWorld.ExitApply();
            return __exception;
        }
    }

    // 客机："把物品用在物品上"（刀、手术工具、螺丝刀……）所有入口（拖放、选中后点击、多选拖放）最后都调 GameItem.Target → 改成请求
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.Target))]
    internal static class Items_Target
    {
        private static bool Prefix(GameItem __instance, GameItem targetItem)
        {
            if (!ItemSync.ClientInterceptsMoves || targetItem == null) return true;
            // 打开界面的工具（放大镜、标签机、扫描仪、分析仪、试纸）在客机本地执行，界面开在客机上；
            // 界面里改状态的那一步另外转给主机（见 ItemUse）。以前整个交给主机，界面弹在主机屏幕上
            if (ItemUse.TargetLocally(__instance, targetItem, out bool alsoOnHost))
            {
                if (alsoOnHost) CoopWorld.SendRequest(RequestKind.UseOnItem, a: __instance.uniqueId, b: targetItem.uniqueId);
                return true;
            }
            ItemSync.ClientRequestUse(__instance, targetItem);
            return false;
        }

        // 主机自己把物品用在物品上（刀、螺丝刀……）：两件所在的格子当帧发给客机
        private static void Postfix(GameItem __instance, GameItem targetItem, bool __runOriginal)
        {
            if (!__runOriginal || !CoopSession.IsHost || CoopWorld.Applying) return;
            ItemSync.MarkDirty(__instance);
            ItemSync.MarkDirty(targetItem);
        }
    }

    // 客机：Target 之前的物品行为（目前原版没有，其他 mod 可能加）也只在主机上跑
    [HarmonyPatch(typeof(ItemBehaviourManager), nameof(ItemBehaviourManager.Target))]
    internal static class Items_BehaviourTarget
    {
        private static bool Prefix() => !ItemSync.ClientInterceptsMoves;
    }

    [HarmonyPatch(typeof(SlotMarker), nameof(SlotMarker.AcceptUnchecked))]
    internal static class Items_AcceptUnchecked
    {
        private static bool Prefix(SlotMarker __instance, ref int __result)
        {
            if (!ItemSync.ClientInterceptsMoves || __instance.item == null) return true;
            if (__instance.inventory != null && __instance.itemGridShape != null)
                ItemSync.ClientRequestMove(__instance.item, __instance.inventory, new GridShapeBuilder(__instance.item.modifiedShape).SetTransform(__instance.itemGridShape), __instance.item.unitCount);
            __result = 0;
            return false;
        }
    }

    // 客机：兜底——任何直接放进格子的操作也改成请求（物品会在主机状态到来时回到正确位置）
    [HarmonyPatch(typeof(GameGridInventory), nameof(GameGridInventory.UncheckedAccept))]
    internal static class Items_GridUncheckedAccept
    {
        private static bool Prefix(GameGridInventory __instance, GameItem item, ref bool __result, out GameInventory __state)
        {
            __state = item?.parentInventory;
            if (!ItemSync.ClientInterceptsMoves || item == null) return true;
            ItemSync.ClientRequestMove(item, __instance, new GridShapeBuilder(item.modifiedShape), item.unitCount);
            __result = false;
            return false;
        }

        // 主机：来源和目标格子当帧发给客机
        private static void Postfix(GameGridInventory __instance, GameInventory __state, bool __runOriginal)
        {
            if (!__runOriginal || !CoopSession.IsHost) return;
            ItemSync.MarkDirty(__instance);
            ItemSync.MarkDirty(__state);
        }
    }

    [HarmonyPatch(typeof(GameSlotInventory), nameof(GameSlotInventory.UncheckedAccept))]
    internal static class Items_SlotUncheckedAccept
    {
        private static bool Prefix(GameSlotInventory __instance, GameItem item, ref bool __result, out GameInventory __state)
        {
            __state = item?.parentInventory;
            if (!ItemSync.ClientInterceptsMoves || item == null) return true;
            ItemSync.ClientRequestMove(item, __instance, new GridShapeBuilder(item.modifiedShape), item.unitCount);
            __result = false;
            return false;
        }

        private static void Postfix(GameSlotInventory __instance, GameInventory __state, bool __runOriginal)
        {
            if (!__runOriginal || !CoopSession.IsHost) return;
            ItemSync.MarkDirty(__instance);
            ItemSync.MarkDirty(__state);
        }
    }

    // 双方：开始/结束拖动（锁定、手上物品显示）
    [HarmonyPatch(typeof(ItemMouseDragHandler), "StartDrag")]
    internal static class Items_StartDrag
    {
        private static bool Prefix(GameItemElement ___currentItem)
        {
            // 主机：P2 正拿着这件物品时不让拖
            if (CoopSession.IsHost && !ItemSync.HostMayGrab(___currentItem)) return false;
            return true;
        }

        private static void Postfix(ItemMouseDragHandler __instance, GameItemElement ___currentItem, bool ___isDragging)
        {
            if (CoopSession.IsConnected && ___isDragging) ItemSync.OnLocalDragStart(__instance, ___currentItem);
        }
    }

    [HarmonyPatch(typeof(ItemMultiSelectHandler), "CommitPrecisePlacement")]
    internal static class Items_GroupPlace
    {
        // 1.0：整组拖动时可以旋转整组（formationTurns），新位置由游戏的 FormationShape 算
        private static readonly System.Reflection.MethodInfo FormationShape = AccessTools.Method(typeof(ItemMultiSelectHandler), "FormationShape");

        private static bool Prefix(ItemMultiSelectHandler __instance, GameInventory inventory, int deltaX, int deltaY, List<GameItemElement> ___selectedItems)
        {
            if (!ItemSync.ClientInterceptsMoves) return true;
            ItemSync.ClientGroupPlace(inventory, ___selectedItems, deltaX, deltaY,
                el => FormationShape?.Invoke(__instance, new object[] { el, deltaX, deltaY }) as GridShape);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventorySortHelper), nameof(InventorySortHelper.Sort))]
    internal static class Items_Sort
    {
        private static bool Prefix(GameGridInventory inventory, bool bigFirst, bool fromEnd, ref bool __result)
        {
            if (!ItemSync.ClientInterceptsMoves) return true;
            ItemSync.ClientSort(inventory, bigFirst, fromEnd, undo: false);
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(InventorySortHelper), nameof(InventorySortHelper.Undo))]
    internal static class Items_SortUndo
    {
        private static bool Prefix(GameGridInventory inventory, ref bool __result)
        {
            if (!ItemSync.ClientInterceptsMoves) return true;
            ItemSync.ClientSort(inventory, false, false, undo: true);
            __result = true;
            return false;
        }
    }

    // 取消拖动不经过 EndDrag：以前不释放锁，主机到换日前都拖不动这件物品
    [HarmonyPatch(typeof(ItemMouseDragHandler), "AbortDrag")]
    internal static class Items_AbortDrag
    {
        private static void Prefix(GameItemElement ___currentItem, bool ___isDragging, out GameItem __state)
        {
            __state = ___isDragging ? ___currentItem : null;
        }

        private static void Postfix(GameItem __state)
        {
            if (CoopSession.IsConnected && __state != null) ItemSync.OnLocalDragEnd(__state);
        }
    }

    // 多选拖动不经过 StartDrag：以前两边都不加锁
    [HarmonyPatch(typeof(ItemMultiSelectHandler), "StartGroupDrag")]
    internal static class Items_GroupDragStart
    {
        private static void Postfix(List<GameItemElement> ___selectedItems) => ItemSync.OnGroupDrag(___selectedItems, start: true);
    }

    [HarmonyPatch(typeof(ItemMultiSelectHandler), "EndGroupDrag")]
    internal static class Items_GroupDragEnd
    {
        private static void Prefix(List<GameItemElement> ___selectedItems, out List<GameItem> __state)
        {
            __state = ___selectedItems?.Cast<GameItem>().ToList();
        }

        private static void Postfix(List<GameItem> __state) => ItemSync.OnGroupDrag(__state, start: false);
    }

    [HarmonyPatch(typeof(ItemMouseDragHandler), "EndDrag")]
    internal static class Items_EndDrag
    {
        private static void Prefix(GameItemElement ___currentItem, out GameItem __state)
        {
            __state = ___currentItem;
        }

        private static void Postfix(GameItem __state)
        {
            if (CoopSession.IsConnected) ItemSync.OnLocalDragEnd(__state ?? ItemSync.LocalHeld);
        }
    }
}
