using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 窗口和鉴定：
    /// - 对方打开了哪件物品的窗口（储物箱、背包、机器、箱子、报纸这类纸张……）都会告诉这边。这边怎么显示看自己的设置
    ///   （用户 2026-11-23）：打开"两边同步打开窗口"时这边也打开同一个窗口；关着时不打开，只在那件物品右上角画一个对方颜色的小方块。
    ///   打不开的（例如报纸这类纸张，照着打开要"使用"物品，可能有副作用）在同步模式下也只画小方块。
    ///   电话、PC、鉴定这类没有对应物品的界面只记下名字，用在对方光标旁的"在看 xxx"。
    /// - 鉴定结果私有：谁鉴定过哪件物品由主机记录并同步；物品 tooltip 里的鉴定信息只对鉴定过的人显示（价格照常，Q2 已确认）。
    /// - 客机揭穿/发现物品特征的操作改成请求，由主机执行（揭穿会影响价格和顾客反应，必须两边一致）。
    /// </summary>
    [HarmonyPatch(typeof(TreeNodeRender), nameof(TreeNodeRender.OnEndDrag))]
    internal static class Win_DragEnd
    {
        private static void Postfix(TreeNodeRender __instance) => WindowSync.LocalDragEnded(__instance);
    }

    [HarmonyPatch(typeof(TreeNodeRender), nameof(TreeNodeRender.OnDrag))]
    internal static class Win_Dragging
    {
        private static void Postfix(TreeNodeRender __instance) => WindowSync.LocalDragging(__instance);
    }

    // 点了物品窗口里的标签（notify = 玩家点的，不是代码切的）
    [HarmonyPatch(typeof(MachineryTabs), nameof(MachineryTabs.Select))]
    internal static class Win_TabSelected
    {
        private static void Postfix(MachineryTabs __instance, int index, bool notify)
        {
            if (notify) WindowSync.LocalTabSelected(__instance, index);
        }
    }

    internal static class WindowSync
    {
        private static readonly Dictionary<int, string> RemoteItemWindows = new Dictionary<int, string>();
        // 本机打开着、已经告诉对方的物品窗口（物品 id）；窗口 → 物品（检查窗口这类没有 parentItems 的也能对上）
        private static readonly HashSet<int> LocalOpen = new HashSet<int>();
        private static readonly Dictionary<PixelWindow, GameItem> WindowItems = new Dictionary<PixelWindow, GameItem>();
        // 照着对方打开/关上窗口时不要再告诉对方，免得来回弹
        private static bool _mirroring;
        // 本机用"使用"打开的纸张（报纸、说明卡……）对应的物品，纸张界面全关了就算关上
        private static GameItem _paperItem;
        private static readonly HashSet<string> RemotePanels = new HashSet<string>();
        private static readonly Dictionary<int, HashSet<int>> AppraisedBy = new Dictionary<int, HashSet<int>>();

        public static void Init()
        {
            CoopSession.On(MsgType.WindowMark, m =>
            {
                var w = (WindowMarkMsg)m;
                if (w.ItemId != 0)
                {
                    if (w.Open) RemoteItemWindows[w.ItemId] = w.Label; else RemoteItemWindows.Remove(w.ItemId);
                    MirrorRemoteWindow(w.ItemId, w.Open);
                }
                else if (!string.IsNullOrEmpty(w.Label)) { if (w.Open) RemotePanels.Add(w.Label); else RemotePanels.Remove(w.Label); }
                TrackOrder(w.Label, w.Open);
            });
            CoopSession.On(MsgType.WindowMove, m => ApplyRemoteMove((WindowMoveMsg)m));
            CoopSession.On(MsgType.WindowTab, m => ApplyRemoteTab((WindowTabMsg)m));
            CoopSession.On(MsgType.Appraised, m =>
            {
                var a = (AppraisedMsg)m;
                MarkAppraised(a.ItemId, a.Player, broadcast: false);
            });
            CoopSession.RemoteLeft += _ => ClearAll();
            CoopSession.Connected += ClearAll;
        }

        // 对方最近打开的窗口（物品窗口或电话这类界面），用于光标旁的"在看 xxx"
        private static readonly List<string> RemoteOpenOrder = new List<string>();

        /// <summary>对方最近打开、还没关的窗口名字；没有时返回 null。</summary>
        public static string RemoteLatestOpenLabel() => RemoteOpenOrder.Count > 0 ? RemoteOpenOrder[RemoteOpenOrder.Count - 1] : null;

        private static void TrackOrder(string label, bool open)
        {
            if (string.IsNullOrEmpty(label)) return;
            RemoteOpenOrder.Remove(label);
            if (open) RemoteOpenOrder.Add(label);
        }

        public static void OnRemoteWorldReady()
        {
            // 把主机记录的"谁鉴定过什么"全部发给刚载入的客机
            foreach (var kv in AppraisedBy)
                foreach (int p in kv.Value)
                    CoopSession.Send(new AppraisedMsg { ItemId = kv.Key, Player = p }, Delivery.Reliable);
        }

        private static void ClearAll()
        {
            RemoteItemWindows.Clear();
            RemotePanels.Clear();
            RemoteOpenOrder.Clear();
            LocalOpen.Clear();
            WindowItems.Clear();
            _paperItem = null;
        }

        // ───────────── 本机打开/关上物品窗口 → 告诉对方 ─────────────

        /// <summary>告诉对方：本机打开/关上了这件物品的窗口（重复的不发）。</summary>
        private static void SendItemWindow(GameItem item, bool open)
        {
            if (item == null || !CoopSession.IsConnected) return;
            int id = item.uniqueId;
            // 照着对方开关的窗口也要记下来：以前照着对方打开的窗口不记，本机再关上时就不会告诉对方（用户 2026-11-27：窗口关闭也需要同步）
            if (open ? !LocalOpen.Add(id) : !LocalOpen.Remove(id)) return;
            if (_mirroring) return;
            string label;
            try { label = item.GetDisplayName(); } catch { label = item.identifier; }
            CoopSession.Send(new WindowMarkMsg { ItemId = id, Open = open, Label = label }, Delivery.Reliable);
        }

        /// <summary>双击物品打开了它的内容窗口或检查窗口（游戏的 OpenContentAction / OpenExamineAction）。</summary>
        internal static void LocalOpenedByItem(GameItem item, PixelWindow window)
        {
            if (item == null || window == null || !window.IsVisible()) return;
            WindowItems[window] = item;
            SendItemWindow(item, true);
        }

        /// <summary>窗口显示出来了（别的代码直接 Show 的，例如机器）：按窗口的 parentItems 找物品。</summary>
        internal static void LocalWindowShown(PixelWindow window)
        {
            if (window == null || !CoopSession.IsConnected) return;
            List<GameItem> items;
            try { items = window.parentItems; } catch { return; }
            if (items == null) return;
            foreach (var item in items) SendItemWindow(item, true);
        }

        internal static void LocalWindowHidden(PixelWindow window)
        {
            if (window == null) return;
            if (WindowItems.TryGetValue(window, out var byItem))
            {
                WindowItems.Remove(window);
                SendItemWindow(byItem, false);
            }
            List<GameItem> items;
            try { items = window.parentItems; } catch { return; }
            if (items == null) return;
            foreach (var item in items) SendItemWindow(item, false);
        }

        // 纸张（报纸、说明卡、合同……）：游戏是"使用"物品后打开纸张界面，不是窗口。使用前后数一下打开着的纸张界面，多了就算这件物品打开了
        internal static int OpenPaperCount()
        {
            try
            {
                var group = PaperUIManager.Instance?.paperUIGroup;
                if (group == null) return 0;
                int n = 0;
                foreach (Transform t in group.transform) if (t.gameObject.activeSelf) n++;
                return n;
            }
            catch { return 0; }
        }

        internal static void LocalActivated(GameItem item, int papersBefore)
        {
            if (item == null || !CoopSession.IsConnected || _mirroring) return;
            if (OpenPaperCount() <= papersBefore) return;
            if (_paperItem != null && _paperItem != item) SendItemWindow(_paperItem, false);
            _paperItem = item;
            SendItemWindow(item, true);
        }

        public static void Update()
        {
            // 纸张界面全关了：刚才打开的那件纸张物品也算关上
            if (_paperItem != null && OpenPaperCount() == 0)
            {
                SendItemWindow(_paperItem, false);
                _paperItem = null;
            }
        }

        // ───────────── 对方打开/关上物品窗口 → 本机照做或画标记 ─────────────

        /// <summary>同步模式下，这件物品的窗口本机能不能照着打开（有内容窗口或检查窗口）。</summary>
        private static bool CanMirror(GameItem item) => item != null && (item.contentWindow != null || item.examineWindow != null);

        private static void MirrorRemoteWindow(int itemId, bool open)
        {
            if (!Config.SyncWindows.Value) return;
            var item = CoopWorld.FindItem(itemId);
            if (!CanMirror(item)) return;
            var handler = ItemMouseDoubleClickHandler.current;
            _mirroring = true;
            try
            {
                if (open)
                {
                    if (handler == null) return;
                    Vector2 at = item is GameItemElement el && el.rectTransform != null ? (Vector2)el.rectTransform.position : (Vector2)Input.mousePosition;
                    if (item.contentWindow != null) handler.OpenContentAction(item, at);
                    else handler.OpenExamineAction(item, at);
                }
                else
                {
                    item.CloseContentWindow();
                    if (item.examineWindow != null && item.examineWindow.IsVisible()) item.examineWindow.Hide();
                }
            }
            catch (Exception e) { CoopLog.Warn($"照着对方{(open ? "打开" : "关上")}物品 {itemId} 的窗口出错: {e.Message}"); }
            finally { _mirroring = false; }
        }

        /// <summary>
        /// 要在物品上画"对方打开着"小方块的物品：
        /// 标记模式 = 对方打开着的所有物品；同步模式 = 只有本机照着打不开的（例如纸张）。
        /// </summary>
        public static IEnumerable<int> RemoteMarkedItemIds()
        {
            if (!CoopSession.IsConnected) yield break;
            bool sync = Config.SyncWindows.Value;
            foreach (int id in RemoteItemWindows.Keys)
            {
                if (sync && CanMirror(CoopWorld.FindItem(id))) continue;
                yield return id;
            }
        }

        internal static void LocalPanel(string labelKey, bool open)
        {
            if (!CoopSession.IsConnected) return;
            CoopSession.Send(new WindowMarkMsg { ItemId = 0, Open = open, Label = L.T(labelKey) }, Delivery.Reliable);
        }

        // ───────────── 拖动窗口（同步模式） ─────────────
        // 用户 2026-11-23："同步窗口的功能里拖动窗口没同步"。拖完一个物品窗口就把位置发给对方，对方那件物品的同一个窗口开着就挪过去。
        // 位置按游戏区域左上角算（屏幕比例不是 16:9 时游戏区域两边有黑边，窗口坐标的原点在屏幕左上角）

        private static readonly System.Reflection.FieldInfo WindowBackground = AccessTools.Field(typeof(PixelWindow), "background");
        private static readonly System.Reflection.MethodInfo WindowDockOffset = AccessTools.Method(typeof(PixelWindow), "DockAnchorOffset");

        private static Vector2 DockOffset(PixelWindow w)
        {
            try { return WindowDockOffset != null ? (Vector2)WindowDockOffset.Invoke(w, null) : Vector2.zero; }
            catch { return Vector2.zero; }
        }

        private static float _nextLiveMove;

        /// <summary>拖动中：最多每 0.1 秒发一次位置，对方的窗口跟着动（用户 2026-11-24："窗口拖动也同步"）。</summary>
        internal static void LocalDragging(TreeNodeRender node)
        {
            if (Time.unscaledTime < _nextLiveMove) return;
            if (LocalDragEnded(node)) _nextLiveMove = Time.unscaledTime + 0.1f;
        }

        /// <summary>某个界面节点拖完了：是物品窗口的背景（拖的是窗口本身）就把位置发给对方。发了返回 true。</summary>
        internal static bool LocalDragEnded(TreeNodeRender node)
        {
            if (node == null || !CoopSession.IsConnected || _mirroring || WindowBackground == null) return false;
            PixelWindow w;
            try { w = node.FindParentWindow(); } catch { return false; }
            if (w == null || !w.canMove || !ReferenceEquals(WindowBackground.GetValue(w), node)) return false;
            GameItem item = null;
            bool examine = false;
            if (!WindowItems.TryGetValue(w, out item))
            {
                try { item = w.parentItems != null && w.parentItems.Count > 0 ? w.parentItems[0] : null; } catch { }
            }
            if (item == null) return false;
            if (ReferenceEquals(item.examineWindow, w)) examine = true;
            else if (!ReferenceEquals(item.contentWindow, w)) return false;
            Vector2 pos = w.rectTransform.anchoredPosition - DockOffset(w);
            CoopSession.Send(new WindowMoveMsg { ItemId = item.uniqueId, Examine = examine, X = pos.x, Y = pos.y }, Delivery.Reliable);
            return true;
        }

        // 对方挪了一个窗口：本机同一个窗口开着就挪过去（不管哪种模式；标记模式下本机自己开着同一个窗口也跟着挪）
        private static void ApplyRemoteMove(WindowMoveMsg m)
        {
            var item = CoopWorld.FindItem(m.ItemId);
            var w = item == null ? null : (m.Examine ? item.examineWindow : item.contentWindow);
            if (w == null || !w.IsVisible()) return;
            try
            {
                // 和游戏恢复窗口位置的做法一样：设位置，再让游戏把窗口夹回屏幕里
                w.rectTransform.anchoredPosition = new Vector2(m.X, m.Y) + DockOffset(w);
                w.FixBounds();
            }
            catch (Exception e) { CoopLog.Warn($"照着对方挪窗口出错: {e.Message}"); }
        }

        // ───────────── 窗口里的标签（加了扩展包的储物箱） ─────────────
        // 用户 2026-11-24："储物箱标签切换不同步"。一方点了标签，另一方同一个窗口开着就切到同一页

        internal static void LocalTabSelected(MachineryTabs tabs, int page)
        {
            if (tabs == null || !CoopSession.IsConnected || _mirroring) return;
            GameItem owner = null;
            int index = -1;
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                if (owner != null) return;
                PixelWindow w;
                try { w = item.contentWindow; } catch { return; }
                if (w == null || !w.IsVisible()) return;
                int i = MachineSync.TabsOf(item).IndexOf(tabs);
                if (i >= 0) { owner = item; index = i; }
            });
            if (owner == null) return;
            CoopSession.Send(new WindowTabMsg { ItemId = owner.uniqueId, TabsIndex = index, Page = page }, Delivery.Reliable);
        }

        private static void ApplyRemoteTab(WindowTabMsg m)
        {
            var item = CoopWorld.FindItem(m.ItemId);
            if (item?.contentWindow == null || !item.contentWindow.IsVisible()) return;
            var all = MachineSync.TabsOf(item);
            if (m.TabsIndex < 0 || m.TabsIndex >= all.Count) return;
            var tabs = all[m.TabsIndex];
            if (tabs.selected == m.Page) return;
            _mirroring = true;
            try { tabs.Select(m.Page, notify: true); }
            catch (Exception e) { CoopLog.Warn($"照着对方切标签出错: {e.Message}"); }
            finally { _mirroring = false; }
        }

        // ───────────── 鉴定 ─────────────

        internal static void MarkAppraised(int itemId, int player, bool broadcast)
        {
            if (!AppraisedBy.TryGetValue(itemId, out var set)) AppraisedBy[itemId] = set = new HashSet<int>();
            if (!set.Add(player)) return;
            if (broadcast && CoopSession.IsConnected) CoopSession.Send(new AppraisedMsg { ItemId = itemId, Player = player }, Delivery.Reliable);
        }

        internal static void LocalInspected(GameItem item)
        {
            if (item == null) return;
            MarkAppraised(item.uniqueId, CoopWorld.LocalPlayer, broadcast: true);
        }

        /// <summary>本机玩家能不能看这件物品的鉴定信息。不联机时总是能看。</summary>
        internal static bool LocalCanSee(GameItem item)
        {
            if (!CoopSession.IsConnected || item == null) return true;
            return AppraisedBy.TryGetValue(item.uniqueId, out var set) && set.Contains(CoopWorld.LocalPlayer);
        }

        /// <summary>临时把这件物品已发现的特征标成"未发现"（显示 tooltip 期间），返回被改过的特征，之后要还原。</summary>
        internal static List<ItemFeature> HideDiscoveries(GameItem item)
        {
            if (LocalCanSee(item) || item.itemFeatures == null) return null;
            List<ItemFeature> changed = null;
            foreach (var f in item.itemFeatures)
            {
                if (f == null || !ItemSync.IsFeatureDiscovered(f)) continue;
                ItemSync.SetFeatureDiscovered(f, false);
                (changed ?? (changed = new List<ItemFeature>())).Add(f);
            }
            return changed;
        }

        internal static void Restore(List<ItemFeature> changed)
        {
            if (changed == null) return;
            foreach (var f in changed) ItemSync.SetFeatureDiscovered(f, true);
        }

        // ───────────── 物品特征操作（客机 → 主机） ─────────────

        public enum FeatureOp { Expose = 1, Discover = 2, SetExposed = 3, SetNotExposed = 4 }

        internal static bool ClientFeatureOp(ItemFeature f, FeatureOp op, int flags = 0)
        {
            if (!(CoopWorld.ClientActive && !CoopWorld.Applying) || f == null) return true;
            var item = CoopWorld.FindItem(f.parentItemUniqueId);
            int index = item?.itemFeatures?.IndexOf(f) ?? -1;
            if (item == null || index < 0) return true; // 不在店里的物品（例如顾客临时生成的）：让它本地执行
            // D = 揭穿的参数（1=lowkey 不播胜利音乐，2=playBad 播被骗音效）；S = 特征 id，主机用来核对序号
            CoopWorld.SendRequest(RequestKind.Feature, a: item.uniqueId, b: (int)op, c: index, d: flags, s: f.identifier ?? "");
            if (op == FeatureOp.Discover) MarkAppraised(item.uniqueId, CoopWorld.LocalPlayer, broadcast: true);
            return false;
        }

        internal static void HostFeatureRequest(RequestMsg req)
        {
            var item = CoopWorld.FindItem(req.A);
            if (item?.itemFeatures == null) return;
            ItemFeature f = req.C >= 0 && req.C < item.itemFeatures.Count ? item.itemFeatures[req.C] : null;
            // 序号可能错位（例如一边临时加了特征）：按特征 id 再找一次
            if (!string.IsNullOrEmpty(req.S) && (f == null || f.identifier != req.S))
                f = item.itemFeatures.FirstOrDefault(x => x != null && x.identifier == req.S) ?? f;
            if (f == null) return;
            using (CoopWorld.Apply())
            {
                switch ((FeatureOp)req.B)
                {
                    case FeatureOp.Expose: f.ExposeFeature(lowkey: (req.D & 1) != 0, playBad: (req.D & 2) != 0); break;
                    case FeatureOp.Discover: f.DiscoverFeature(); MarkAppraised(item.uniqueId, 2, broadcast: false); break;
                    case FeatureOp.SetExposed: f.SetExposed(true); break;
                    case FeatureOp.SetNotExposed: f.SetExposed(false); break;
                }
            }
        }
    }

    // ───────────── 补丁 ─────────────

    [HarmonyPatch(typeof(PixelWindow), nameof(PixelWindow.Show), new Type[0])]
    internal static class Win_Show
    {
        private static void Postfix(PixelWindow __instance) => WindowSync.LocalWindowShown(__instance);
    }

    // 双击打开物品窗口走的是带位置的 Show，不经过上面那个无参的 Show
    [HarmonyPatch(typeof(PixelWindow), nameof(PixelWindow.Show), new[] { typeof(Vector2), typeof(Vector2), typeof(bool) })]
    internal static class Win_ShowAt
    {
        private static void Postfix(PixelWindow __instance) => WindowSync.LocalWindowShown(__instance);
    }

    [HarmonyPatch(typeof(PixelWindow), nameof(PixelWindow.Hide), new Type[0])]
    internal static class Win_Hide
    {
        private static void Postfix(PixelWindow __instance) => WindowSync.LocalWindowHidden(__instance);
    }

    [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), nameof(ItemMouseDoubleClickHandler.OpenContentAction))]
    internal static class Win_OpenContent
    {
        private static void Postfix(GameItem newItem) => WindowSync.LocalOpenedByItem(newItem, newItem?.contentWindow);
    }

    [HarmonyPatch(typeof(ItemMouseDoubleClickHandler), nameof(ItemMouseDoubleClickHandler.OpenExamineAction))]
    internal static class Win_OpenExamine
    {
        private static void Postfix(GameItem newItem) => WindowSync.LocalOpenedByItem(newItem, newItem?.examineWindow);
    }

    // "使用"物品打开纸张界面（报纸、说明卡、合同……）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
    internal static class Win_Activate
    {
        private static void Prefix(out int __state) => __state = WindowSync.OpenPaperCount();
        private static void Postfix(GameItem __instance, int __state) => WindowSync.LocalActivated(__instance, __state);
    }

    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.OpenUI))]
    internal static class Win_PhoneOpen { private static void Postfix() => WindowSync.LocalPanel("panel_phone", true); }

    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.CloseUI))]
    internal static class Win_PhoneClose { private static void Postfix() => WindowSync.LocalPanel("panel_phone", false); }

    [HarmonyPatch(typeof(PCUIManager), nameof(PCUIManager.OpenUI))]
    internal static class Win_PcOpen { private static void Postfix() => WindowSync.LocalPanel("panel_pc", true); }

    [HarmonyPatch(typeof(PCUIManager), nameof(PCUIManager.HideUI))]
    internal static class Win_PcClose { private static void Postfix() => WindowSync.LocalPanel("panel_pc", false); }

    [HarmonyPatch(typeof(NotebookUIManager), nameof(NotebookUIManager.OpenUI))]
    internal static class Win_NotebookOpen { private static void Postfix() => WindowSync.LocalPanel("panel_notebook", true); }

    [HarmonyPatch(typeof(NotebookUIManager), nameof(NotebookUIManager.CloseUI))]
    internal static class Win_NotebookClose { private static void Postfix() => WindowSync.LocalPanel("panel_notebook", false); }

    [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.OnInspectItem))]
    internal static class Win_Inspect
    {
        private static void Postfix(GameItem gameItem)
        {
            WindowSync.LocalInspected(gameItem);
            WindowSync.LocalPanel("panel_inspection", true);
        }
    }

    [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.CloseUI))]
    internal static class Win_InspectClose { private static void Postfix() => WindowSync.LocalPanel("panel_inspection", false); }

    // tooltip：没鉴定过的人看不到鉴定信息
    [HarmonyPatch(typeof(GameItemElement), "GetTooltipBasic")]
    internal static class Win_TooltipFilter
    {
        private static void Prefix(GameItemElement __instance, out List<ItemFeature> __state)
        {
            __state = null;
            try { __state = WindowSync.HideDiscoveries(__instance); } catch { }
        }

        private static void Postfix(List<ItemFeature> __state) => WindowSync.Restore(__state);
    }

    // 客机：物品特征的揭穿/发现交给主机
    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.ExposeFeature))]
    internal static class Feat_Expose
    {
        private static bool Prefix(ItemFeature __instance, bool lowkey, bool playBad) =>
            WindowSync.ClientFeatureOp(__instance, WindowSync.FeatureOp.Expose, (lowkey ? 1 : 0) | (playBad ? 2 : 0));
    }

    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.DiscoverFeature))]
    internal static class Feat_Discover
    {
        private static bool Prefix(ItemFeature __instance) => WindowSync.ClientFeatureOp(__instance, WindowSync.FeatureOp.Discover);
    }

    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.SetExposed))]
    internal static class Feat_SetExposed
    {
        private static bool Prefix(ItemFeature __instance, bool value) =>
            WindowSync.ClientFeatureOp(__instance, value ? WindowSync.FeatureOp.SetExposed : WindowSync.FeatureOp.SetNotExposed);
    }
}
