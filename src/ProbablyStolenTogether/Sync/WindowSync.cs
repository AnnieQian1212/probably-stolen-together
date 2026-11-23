using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 窗口和鉴定：
    /// - 窗口只在点开它的人那边打开（游戏本来就是这样）；对方打开了哪件物品的窗口、或者电话/PC/鉴定这类界面，在角落显示提示。
    /// - 鉴定结果私有：谁鉴定过哪件物品由主机记录并同步；物品 tooltip 里的鉴定信息只对鉴定过的人显示（价格照常，Q2 已确认）。
    /// - 客机揭穿/发现物品特征的操作改成请求，由主机执行（揭穿会影响价格和顾客反应，必须两边一致）。
    /// </summary>
    internal static class WindowSync
    {
        private static readonly Dictionary<int, string> RemoteItemWindows = new Dictionary<int, string>();
        private static readonly HashSet<string> RemotePanels = new HashSet<string>();
        private static readonly Dictionary<int, HashSet<int>> AppraisedBy = new Dictionary<int, HashSet<int>>();

        public static void Init()
        {
            CoopSession.On(MsgType.WindowMark, m =>
            {
                var w = (WindowMarkMsg)m;
                if (w.ItemId != 0) { if (w.Open) RemoteItemWindows[w.ItemId] = w.Label; else RemoteItemWindows.Remove(w.ItemId); }
                else if (!string.IsNullOrEmpty(w.Label)) { if (w.Open) RemotePanels.Add(w.Label); else RemotePanels.Remove(w.Label); }
            });
            CoopSession.On(MsgType.Appraised, m =>
            {
                var a = (AppraisedMsg)m;
                MarkAppraised(a.ItemId, a.Player, broadcast: false);
            });
            CoopSession.RemoteLeft += _ => { RemoteItemWindows.Clear(); RemotePanels.Clear(); };
            CoopSession.Connected += () => { RemoteItemWindows.Clear(); RemotePanels.Clear(); };
        }

        /// <summary>对方打开着的窗口（用于角落提示）。</summary>
        public static IEnumerable<string> RemoteOpenLabels() => RemoteItemWindows.Values.Concat(RemotePanels);

        public static void OnRemoteWorldReady()
        {
            // 把主机记录的"谁鉴定过什么"全部发给刚载入的客机
            foreach (var kv in AppraisedBy)
                foreach (int p in kv.Value)
                    CoopSession.Send(new AppraisedMsg { ItemId = kv.Key, Player = p }, Delivery.Reliable);
        }

        // ───────────── 窗口标记 ─────────────

        internal static void LocalItemWindow(PixelWindow window, bool open)
        {
            if (!CoopSession.IsConnected || window == null) return;
            List<GameItem> items;
            try { items = window.parentItems; } catch { return; }
            if (items == null) return;
            foreach (var item in items)
            {
                if (item == null) continue;
                string label;
                try { label = item.GetDisplayName(); } catch { label = item.identifier; }
                CoopSession.Send(new WindowMarkMsg { ItemId = item.uniqueId, Open = open, Label = label }, Delivery.Reliable);
            }
        }

        internal static void LocalPanel(string labelKey, bool open)
        {
            if (!CoopSession.IsConnected) return;
            CoopSession.Send(new WindowMarkMsg { ItemId = 0, Open = open, Label = L.T(labelKey) }, Delivery.Reliable);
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

        internal static bool ClientFeatureOp(ItemFeature f, FeatureOp op)
        {
            if (!(CoopWorld.ClientActive && !CoopWorld.Applying) || f == null) return true;
            var item = CoopWorld.FindItem(f.parentItemUniqueId);
            int index = item?.itemFeatures?.IndexOf(f) ?? -1;
            if (item == null || index < 0) return true; // 不在店里的物品（例如顾客临时生成的）：让它本地执行
            CoopWorld.SendRequest(RequestKind.Feature, a: item.uniqueId, b: (int)op, c: index);
            if (op == FeatureOp.Discover) MarkAppraised(item.uniqueId, CoopWorld.LocalPlayer, broadcast: true);
            return false;
        }

        internal static void HostFeatureRequest(RequestMsg req)
        {
            var item = CoopWorld.FindItem(req.A);
            if (item?.itemFeatures == null || req.C < 0 || req.C >= item.itemFeatures.Count) return;
            var f = item.itemFeatures[req.C];
            using (CoopWorld.Apply())
            {
                switch ((FeatureOp)req.B)
                {
                    case FeatureOp.Expose: f.ExposeFeature(); break;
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
        private static void Postfix(PixelWindow __instance) => WindowSync.LocalItemWindow(__instance, true);
    }

    [HarmonyPatch(typeof(PixelWindow), nameof(PixelWindow.Hide), new Type[0])]
    internal static class Win_Hide
    {
        private static void Postfix(PixelWindow __instance) => WindowSync.LocalItemWindow(__instance, false);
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
        private static bool Prefix(ItemFeature __instance) => WindowSync.ClientFeatureOp(__instance, WindowSync.FeatureOp.Expose);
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
