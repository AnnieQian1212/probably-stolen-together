using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 游戏 1.0 新加的机器和物品（2026-12-11 跟进游戏 1.0.1.5）。
    ///
    /// 反应堆升级窗口、可编程打印芯片的窗口：在客机本地打开（见 ItemUse.LocalActivate），
    /// 窗口里真正改状态的按钮（点升级节点、启用/删除配方、扫描全部）转给主机，主机的结果同步回来后刷新窗口。
    /// 废墟机器第一次打开时生成里面的零件（带随机）、隐藏储物箱第一次打开时生成战利品：只在主机生成。
    /// 搅拌机自动搅拌、废墟机器的防拆装置：客机应用主机的移动时会触发，只该在主机上发生。
    /// </summary>
    internal static class NewMachines
    {
        private static readonly MethodInfo StashOnOpened = AccessTools.Method(typeof(HiddenStashHelper), "OnOpened");
        private static readonly MethodInfo ChipRebuild = AccessTools.Method(typeof(ProgrammableChipHelper), "Rebuild");
        private static readonly FieldInfo ChipOpen = AccessTools.Field(typeof(ProgrammableChipHelper), "openChip");

        internal static void Send(GameItem item, MachineSync.ItemActionKind kind, string s = "")
        {
            if (item == null) return;
            CoopWorld.SendRequest(RequestKind.ItemAction, a: item.uniqueId, b: (int)kind, s: s ?? "");
        }

        /// <summary>主机执行（在 Apply + AsActor(2) 里）。返回 false 表示不认识这个操作。</summary>
        internal static bool HostAction(GameItem it, RequestMsg req)
        {
            switch ((MachineSync.ItemActionKind)req.B)
            {
                case MachineSync.ItemActionKind.ReactorSpend:
                    {
                        var node = ReactorUpgradeGraph.Find(req.S ?? "");
                        if (node != null && GeneralHelper.IsItemOwned(it)) ReactorUpgradeGraph.Spend(it, node);
                        return true;
                    }
                case MachineSync.ItemActionKind.ChipActivate: ProgrammableChipHelper.Activate(it, req.S ?? ""); return true;
                case MachineSync.ItemActionKind.ChipDelete: ProgrammableChipHelper.Delete(it, req.S ?? ""); return true;
                case MachineSync.ItemActionKind.ChipScanAll: ProgrammableChipHelper.ScanAllOwned(it); return true;
                case MachineSync.ItemActionKind.RuinedPopulate: HostPopulateRuined(it); return true;
                case MachineSync.ItemActionKind.StashOpen:
                    if (HiddenStashHelper.IsStash(it)) StashOnOpened?.Invoke(null, new object[] { it });
                    return true;
            }
            return false;
        }

        /// <summary>废墟机器第一次打开：和游戏打开窗口时一样生成外层的零件。</summary>
        private static void HostPopulateRuined(GameItem machine)
        {
            if (!machine.IsTag("RUINED_MACHINE_V2_TAG") || machine.IsTag("RUINED_MACHINE_POPULATED_TAG") || !GeneralHelper.IsItemOwned(machine)) return;
            var grid = CoopWorld.ContentsOf(machine).OfType<GameGridInventory>().FirstOrDefault(g => g.identifier == "rm_external_grid");
            if (grid == null) { CoopLog.Warn($"废墟机器 #{machine.uniqueId} 找不到外层格子"); return; }
            machine.EnableTag("RUINED_MACHINE_POPULATED_TAG");
            RuinedMachineHelper.PopulateSection(machine, grid, RuinedMachineHelper.GetSize(machine), isInternal: false);
        }

        /// <summary>客机：主机的新状态到了，刷新开着的自定义窗口（这些窗口不是物品自己的窗口，游戏只在按钮点完时刷新一次）。</summary>
        internal static void AfterStateApplied(GameItem item)
        {
            try
            {
                ReactorUpgradeWindow.RefreshIfOpen(item);
                if (ChipOpen != null && ChipRebuild != null && ReferenceEquals(ChipOpen.GetValue(null), item)) ChipRebuild.Invoke(null, new object[] { item });
                // 隐藏储物箱：修好了才能打开（游戏只在读档时按修理次数锁窗口）
                if (HiddenStashHelper.IsStash(item) && item.contentWindow != null) item.contentWindow.isLocked = !HiddenStashHelper.IsRepaired(item);
            }
            catch (Exception e) { CoopLog.Warn($"刷新 {item?.identifier} 的窗口出错: {e.Message}"); }
        }
    }

    // ═════════════ 补丁 ═════════════

    // 反应堆升级：客机点节点交给主机
    [HarmonyPatch(typeof(ReactorUpgradeGraph), nameof(ReactorUpgradeGraph.Spend))]
    internal static class Reactor_Spend
    {
        private static bool Prefix(GameItem reactor, ReactorUpgradeGraph.Node node, ref bool __result)
        {
            if (!ItemSync.ClientInterceptsMoves || reactor == null || node == null) return true;
            __result = ReactorUpgradeGraph.CanSpend(reactor, node);
            if (__result) NewMachines.Send(reactor, MachineSync.ItemActionKind.ReactorSpend, node.id);
            return false;
        }
    }

    // 可编程打印芯片窗口里的三个按钮
    [HarmonyPatch(typeof(ProgrammableChipHelper), nameof(ProgrammableChipHelper.Activate))]
    internal static class Chip_Activate
    {
        private static bool Prefix(GameItem chip, string chipId, ref bool __result)
        {
            if (!ItemSync.ClientInterceptsMoves || chip == null) return true;
            NewMachines.Send(chip, MachineSync.ItemActionKind.ChipActivate, chipId);
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(ProgrammableChipHelper), nameof(ProgrammableChipHelper.Delete))]
    internal static class Chip_Delete
    {
        private static bool Prefix(GameItem chip, string chipId, ref bool __result)
        {
            if (!ItemSync.ClientInterceptsMoves || chip == null) return true;
            NewMachines.Send(chip, MachineSync.ItemActionKind.ChipDelete, chipId);
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(ProgrammableChipHelper), nameof(ProgrammableChipHelper.ScanAllOwned))]
    internal static class Chip_ScanAll
    {
        private static bool Prefix(GameItem chip, ref int __result)
        {
            if (!ItemSync.ClientInterceptsMoves || chip == null) return true;
            NewMachines.Send(chip, MachineSync.ItemActionKind.ChipScanAll);
            __result = 0;
            return false;
        }
    }

    // 废墟机器第一次打开时生成零件：客机不生成，请主机生成
    [HarmonyPatch(typeof(RuinedMachineHelper), nameof(RuinedMachineHelper.PopulateSection))]
    internal static class Ruined_Populate
    {
        private static bool Prefix(GameItem machine, bool isInternal)
        {
            if (!CoopWorld.ClientActive) return true;
            if (ItemSync.ClientInterceptsMoves && !isInternal) NewMachines.Send(machine, MachineSync.ItemActionKind.RuinedPopulate);
            return false;
        }
    }

    // 废墟机器的防拆装置（拿走零件时毁掉相连的零件、把机器标成被拆过）：只在主机
    [HarmonyPatch(typeof(RuinedMachineHelper), nameof(RuinedMachineHelper.FireAntiTampers))]
    internal static class Ruined_AntiTamper
    {
        private static bool Prefix(ref bool __result)
        {
            if (!CoopWorld.ClientActive) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(RuinedMachineHelper), nameof(RuinedMachineHelper.MarkTampered))]
    internal static class Ruined_MarkTampered
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    // 搅拌机开着自动搅拌时，放进东西就搅拌（销毁原料）：客机应用主机的移动时不搅
    [HarmonyPatch(typeof(MachineBlender), "OnItemInserted")]
    internal static class Machine_BlenderInserted
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    // 隐藏储物箱第一次打开时生成战利品：请主机生成
    [HarmonyPatch(typeof(HiddenStashHelper), "OnOpened")]
    internal static class Stash_Opened
    {
        private static bool Prefix(GameItem stash)
        {
            if (!ItemSync.ClientInterceptsMoves) return true;
            if (HiddenStashHelper.IsRepaired(stash) && !stash.IsTag("HIDDEN_STASH_LOOTED_TAG")) NewMachines.Send(stash, MachineSync.ItemActionKind.StashOpen);
            return false;
        }
    }

    // 到垃圾场时把储物箱从存放处摆到地上。客机的存放处里没有储物箱时游戏会另给一个新的（编号和主机的对不上），这时等主机的同步
    [HarmonyPatch(typeof(HiddenStashHelper), nameof(HiddenStashHelper.OnArriveDumpingGround))]
    internal static class Stash_Arrive
    {
        private static bool Prefix()
        {
            if (!CoopWorld.ClientActive) return true;
            var holder = EmporiumEntry.Instance?.stashHolderElement;
            return holder != null && holder.childItems.Any(HiddenStashHelper.IsStash);
        }
    }

    // ═════════════ 主机替客机执行时游戏弹的"确定吗？" ═════════════

    /// <summary>
    /// 1.0 有几处操作会先弹确认框：取消打印机、DNA 操作机正在做的活，拆有东西没拿的废墟机器。
    /// 客机的操作在主机上执行，框以前弹在主机屏幕上。现在发给客机弹，客机点"是"再请主机执行。
    /// </summary>
    internal static class ConfirmRelay
    {
        private static int _token;
        private static Action _yes, _no;
        internal static bool HostAnswering;

        internal static bool HostRedirect(string body, string yes, string no, Action onConfirm, Action onCancel)
        {
            if (!(CoopWorld.HostActive && CoopWorld.Actor == 2) || HostAnswering) return false;
            _token++;
            _yes = onConfirm;
            _no = onCancel;
            CoopWorld.SendEvent(EventKind.ConfirmAsk, a: _token, s: body ?? "", s2: (yes ?? "") + "\u0001" + (no ?? ""));
            CoopLog.Info("确认框发给 P2");
            return true;
        }

        internal static void ClientShow(int token, string body, string buttons)
        {
            var p = GenericConfirmationUIManager.Instance;
            if (p == null) { CoopWorld.SendRequest(RequestKind.ConfirmAnswer, a: token, b: 0); return; }
            var b = (buttons ?? "").Split('\u0001');
            p.OpenPanel(body ?? "", b[0], b.Length > 1 ? b[1] : "",
                () => { p.ClosePanel(); CoopWorld.SendRequest(RequestKind.ConfirmAnswer, a: token, b: 1); },
                () => { p.ClosePanel(); CoopWorld.SendRequest(RequestKind.ConfirmAnswer, a: token, b: 0); });
        }

        internal static void HostAnswer(RequestMsg req)
        {
            if (req.A != _token) return;
            var act = req.B == 1 ? _yes : _no;
            _yes = _no = null;
            if (act == null) return;
            HostAnswering = true;
            try { using (CoopWorld.Apply()) act(); }
            catch (Exception e) { CoopLog.Error("执行 P2 确认后的操作出错: " + e); }
            finally { HostAnswering = false; }
            ItemSync.SweepSoon();
        }
    }

    [HarmonyPatch(typeof(GenericConfirmationUIManager), nameof(GenericConfirmationUIManager.OpenPanel))]
    internal static class Confirm_Open
    {
        private static bool Prefix(string bodyText, string confirmText, string cancelText, Action onConfirm, Action onCancel) =>
            !ConfirmRelay.HostRedirect(bodyText, confirmText, cancelText, onConfirm, onCancel);
    }

    // 主机执行客机确认后的回调时，回调里的"关掉确认框"不要关主机自己正开着的框
    [HarmonyPatch(typeof(GenericConfirmationUIManager), nameof(GenericConfirmationUIManager.ClosePanel))]
    internal static class Confirm_Close
    {
        private static bool Prefix() => !ConfirmRelay.HostAnswering;
    }
}
