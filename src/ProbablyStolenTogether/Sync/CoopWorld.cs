using System;
using System.Collections.Generic;
using ProbablyStolenTogether.Net;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 联机世界的公共状态和工具：
    /// - 客机是否正在主机的世界里（载入的是主机快照，用一个假存档槽号标记，永远不会写盘）
    /// - "正在应用主机状态"的作用域：在这个作用域里，客机的拦截补丁全部放行
    /// - 当前操作是谁发起的（主机执行客机请求时 = 2）
    /// - 格子引用（InvRef）和游戏格子之间的互相转换、物品索引
    /// </summary>
    internal static class CoopWorld
    {
        /// <summary>客机载入主机快照时用的假存档槽号。PlayerStore.saveSlotId 等于它时，任何存档都会被拦下。</summary>
        public const int ClientSlotSentinel = 987654321;

        // ───────────── 角色和阶段 ─────────────

        public static bool InStoreScene => SceneManager.GetActiveScene().name == "InventoryScene" && EmporiumEntry.Instance != null && PlayerStore.HasInstance;

        /// <summary>当前载入的是主机的世界（客机）。断线后也保持为真，直到回到主菜单，保证不会写存档。</summary>
        public static bool IsClientWorld
        {
            get
            {
                if (LoadedHostWorld) return true;
                try { return PlayerStore.HasInstance && PlayerStore.Instance.saveSlotId == ClientSlotSentinel; }
                catch { return false; }
            }
        }

        /// <summary>
        /// 客机开始载入主机快照时置真，回到主菜单才清。存档守卫除了看假槽号也看它：
        /// 载入快照中途出错时槽号可能停在主机的槽号上，只看槽号的话断开后睡觉会写进自己同号的存档。
        /// </summary>
        public static bool LoadedHostWorld;

        /// <summary>
        /// 客机离开主机的世界：照游戏原版"回主菜单"（EscapeUIManager）清掉单例。
        /// PlayerStore、StoreStation 是普通单例，切场景不会销毁；以前主机退出后客机被送回主菜单时没清，
        /// 假槽号留在旧的 PlayerStore 上，客机再开新游戏时初始存档被客机存档守卫拦下，槽号一直是假的，
        /// 那一局不来顾客、不换日、从不存档。
        /// </summary>
        internal static void LeaveHostWorld()
        {
            try { if (PlayerStore.HasInstance) PlayerStore.Instance.Reset(); } catch (Exception e) { CoopLog.Warn("清理 PlayerStore 出错: " + e.Message); }
            try { if (NewGameData.Instance != null) NewGameData.Instance.isLoadFromMainMenu = true; } catch { }
            try { if (EmporiumEntry.Instance != null) EmporiumEntry.ResetData(); } catch { }
            PlayerStore.ResetData();
            StoreStation.ResetData();
            LoadedHostWorld = false;
            ResetSessionFlags();
            CoopLog.Info("已离开主机的世界，清掉了 PlayerStore / StoreStation");
        }

        /// <summary>客机：快照已载入并且还连着主机。客机的拦截补丁只在这时生效。</summary>
        public static bool ClientActive => CoopSession.IsClient && CoopSession.IsConnected && WorldLoaded && IsClientWorld;

        /// <summary>主机：对方已经载入了我的世界，需要广播状态。</summary>
        public static bool HostActive => CoopSession.IsHost && CoopSession.IsConnected && RemoteWorldReady && InStoreScene;

        /// <summary>客机：快照载入完成。</summary>
        public static bool WorldLoaded;

        /// <summary>主机：客机已回报 WorldReady。</summary>
        public static bool RemoteWorldReady;

        public static void ResetSessionFlags()
        {
            WorldLoaded = false;
            RemoteWorldReady = false;
        }

        // ───────────── 应用主机状态的作用域 ─────────────

        private static int _applyDepth;
        public static bool Applying => _applyDepth > 0;

        public struct ApplyScope : IDisposable
        {
            public void Dispose() { _applyDepth--; }
        }

        /// <summary>用法：using (CoopWorld.Apply()) { ...调用游戏方法... }</summary>
        public static ApplyScope Apply()
        {
            _applyDepth++;
            return new ApplyScope();
        }

        /// <summary>跨帧的应用作用域（开始和结束不在同一个调用里，例如出发时黑屏中间的那段）。必须和 ExitApply 配对。</summary>
        internal static void EnterApply() => _applyDepth++;

        internal static void ExitApply() { if (_applyDepth > 0) _applyDepth--; }

        // ───────────── 当前操作者 ─────────────

        /// <summary>主机执行客机请求期间 = 2，其余时间 = 本机玩家编号。用于"P2 选择了 xxx"这类提示。</summary>
        public static int Actor { get; private set; } = 1;

        public struct ActorScope : IDisposable
        {
            private readonly int _prev;
            public ActorScope(int prev) { _prev = prev; }
            public void Dispose() { Actor = _prev; }
        }

        public static ActorScope AsActor(int player)
        {
            var scope = new ActorScope(Actor);
            Actor = player;
            return scope;
        }

        public static int LocalPlayer => CoopSession.LocalPlayerNumber;

        // ───────────── 发送辅助 ─────────────

        public static void SendRequest(RequestKind kind, int a = 0, int b = 0, int c = 0, int d = 0, int e = 0, string s = "")
        {
            CoopSession.Send(new RequestMsg { Kind = kind, A = a, B = b, C = c, D = d, E = e, S = s ?? "" }, Delivery.Reliable);
        }

        public static void SendEvent(EventKind kind, int a = 0, int b = 0, string s = "", string s2 = "")
        {
            CoopSession.Send(new EventMsg { Kind = kind, A = a, B = b, S = s ?? "", S2 = s2 ?? "" }, Delivery.Reliable);
        }

        /// <summary>客机做了一个暂不支持联机的操作：提示一下，告诉调用方要拦下。</summary>
        public static bool BlockUnsupported(string what)
        {
            CoopLog.Info($"客机操作暂不支持联机，已拦下: {what}");
            UI.Overlay.Toast(L.T("toast_host_only"), 3f);
            return false;
        }

        // ───────────── 格子引用 ─────────────

        // 固定格子的编号（InvRef.Kind）
        public const byte InvMain = 1, InvBack = 2, InvFront = 3, InvShowcase = 4, InvTrash = 5, InvHidden = 6,
            InvAfterhour = 7, InvSold = 8, InvHireling = 9, InvVendingMachine = 10, InvVendingFountain = 11, InvCassette = 12,
            // 2026-11-24 补上：外出时的左口袋、背包格、右口袋（以前没同步，客机看不到背包、拾荒的东西拖不进去），
            // 博士那里摆后仓东西的柜台格，还有店里几个漏掉的格子
            InvPocketLeft = 13, InvPocketBackpack = 14, InvPocketRight = 15, InvBackCounter = 16, InvDoc = 17,
            InvDrain = 18, InvFaucet = 19, InvBazarLeft = 20, InvTrashcan = 21;

        public static IEnumerable<(InvRef, GameInventory)> FixedInventories()
        {
            var e = EmporiumEntry.Instance;
            if (e == null) yield break;
            yield return (new InvRef(InvMain), e.invElement);
            yield return (new InvRef(InvBack), e.backInvinvElement);
            yield return (new InvRef(InvFront), e.frontInvinvElement);
            yield return (new InvRef(InvShowcase), e.showcaseElement);
            yield return (new InvRef(InvTrash), e.trashInvElement);
            yield return (new InvRef(InvHidden), e.hiddenElement);
            yield return (new InvRef(InvAfterhour), e.afterhourInventory);
            yield return (new InvRef(InvSold), e.soldElement);
            yield return (new InvRef(InvHireling), e.hirelingInv);
            yield return (new InvRef(InvVendingMachine), e.vendingMachineElement);
            yield return (new InvRef(InvVendingFountain), e.vendingFountainElement);
            yield return (new InvRef(InvCassette), e.cassettePlayerElement);
            yield return (new InvRef(InvPocketLeft), e.afterhourPocketSlotInvLeft);
            yield return (new InvRef(InvPocketBackpack), e.afterhourPocketSlotInvBackpack);
            yield return (new InvRef(InvPocketRight), e.afterhourPocketSlotInvRight);
            yield return (new InvRef(InvBackCounter), e.backInvinvElementCounter);
            yield return (new InvRef(InvDoc), e.docInvElement);
            yield return (new InvRef(InvDrain), e.drainInvElement);
            yield return (new InvRef(InvFaucet), e.faucetElement);
            yield return (new InvRef(InvBazarLeft), e.bazarLeftinvElement);
            yield return (new InvRef(InvTrashcan), e.trashcanInvElement);
        }

        /// <summary>
        /// 物品自己窗口里的所有格子，按游戏建窗口的顺序（两边由同一段代码建出来，所以顺序一样）。
        /// 普通容器（储物箱、垃圾桶、背包）就是 contentWindow.child 那一个；机器的格子在面板里面好几层
        /// （窗口 → 面板行 → 面板 → 进料口 → 格子，或者标签页、堆叠、格子网格），contentWindow.child 是面板行而不是格子，
        /// 以前只看 child，机器里的东西就从来没同步过（用户 2026-11-23："东西放到搅拌机和其他任何机器里都看不到"）。
        /// </summary>
        public static List<GameInventory> ContentsOf(GameItem item)
        {
            var list = new List<GameInventory>();
            PixelWindow window;
            try { window = item?.contentWindow; }
            catch { return list; }
            if (window == null) return list;
            CollectInventories(window, list, new HashSet<GraphNodeStorage>(), 0);
            return list;
        }

        private static void CollectInventories(GraphNodeStorage node, List<GameInventory> list, HashSet<GraphNodeStorage> seen, int depth)
        {
            if (node == null || depth > 10 || !seen.Add(node)) return;
            if (node is GameItem) return;                                     // 里面的物品由物品遍历自己处理
            if (node is GameInventory inv) { list.Add(inv); return; }         // 格子下面是物品，不再往下
            List<GraphNodeStorage> kids;
            try { kids = node.children; }
            catch { return; }
            if (kids == null) return;
            foreach (var k in kids) CollectInventories(k, list, seen, depth + 1);
        }

        /// <summary>物品的第 index 个格子；没有就返回 null。</summary>
        public static GameInventory ContentOf(GameItem item, int index = 0)
        {
            if (item == null || index < 0) return null;
            var list = ContentsOf(item);
            return index < list.Count ? list[index] : null;
        }

        public static InvRef RefOf(GameInventory inv)
        {
            if (inv == null) return default;
            foreach (var (r, fixedInv) in FixedInventories())
                if (fixedInv != null && ReferenceEquals(fixedInv, inv)) return r;
            // 物品里的格子：找到拥有这个格子的物品，再看是它的第几个格子
            var owner = GraphUtils.FindParentType<GameItem>(inv);
            if (owner == null) return default;
            var list = ContentsOf(owner);
            for (int i = 0; i < list.Count && i < InvRef.MaxContainerSlots; i++)
                if (ReferenceEquals(list[i], inv)) return InvRef.ContainerOf(owner.uniqueId, i);
            return default;
        }

        public static GameInventory Resolve(InvRef r, Dictionary<int, GameItem> index = null)
        {
            if (!r.IsValid) return null;
            if (r.IsContainer)
            {
                GameItem owner = null;
                if (index != null) index.TryGetValue(r.Owner, out owner);
                if (owner == null) owner = FindItem(r.Owner);
                return ContentOf(owner, r.ContainerIndex);
            }
            foreach (var (fr, inv) in FixedInventories())
                if (fr.Kind == r.Kind) return inv;
            return null;
        }

        // ───────────── 物品索引 ─────────────

        /// <summary>遍历所有固定格子和它们里面的容器（递归），列出每件物品和它所在的格子。</summary>
        public static void ForEachItem(Action<GameItem, GameInventory, InvRef> visit)
        {
            var seen = new HashSet<GameInventory>();
            foreach (var (r, inv) in FixedInventories())
                Walk(inv, r, visit, seen, 0);
        }

        private static void Walk(GameInventory inv, InvRef r, Action<GameItem, GameInventory, InvRef> visit, HashSet<GameInventory> seen, int depth)
        {
            if (inv == null || depth > 8 || !seen.Add(inv)) return;
            List<GameItem> items;
            try { items = inv.childItems; }
            catch { return; }
            foreach (var item in items)
            {
                if (item == null) continue;
                visit(item, inv, r);
                var contents = ContentsOf(item);
                for (int i = 0; i < contents.Count && i < InvRef.MaxContainerSlots; i++)
                    Walk(contents[i], InvRef.ContainerOf(item.uniqueId, i), visit, seen, depth + 1);
            }
        }

        public static Dictionary<int, GameItem> BuildIndex()
        {
            var index = new Dictionary<int, GameItem>();
            ForEachItem((item, inv, r) => { if (!index.ContainsKey(item.uniqueId)) index[item.uniqueId] = item; });
            return index;
        }

        public static GameItem FindItem(int uniqueId)
        {
            GameItem found = null;
            try { found = EmporiumEntry.Instance?.FindItemByUniqueID(uniqueId); }
            catch { }
            if (found != null) return found;
            BuildIndex().TryGetValue(uniqueId, out found);
            return found;
        }

        public static void ReadPos(GameItem item, out int x, out int y, out int orientation, out bool flipped)
        {
            var b = new GridShapeBuilder(item.modifiedShape);
            x = b.minX; y = b.minY; orientation = b.orientation; flipped = b.flipped;
        }
    }
}
