using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 客机"使用"物品和用工具时，哪些在本机做、哪些交给主机（0.2.0 重做）。
    ///
    /// 使用（激活）：以前只有交易增幅器、葡萄酒瓶交给主机，其余全在客机本地——吃喝抽烟注射用药、彩票兑奖、食品券、香水、
    /// 拆炸弹、拆包装……效果只在客机，过一会儿又被主机改回去，本地生成的新物品还会和主机的编号撞车。
    /// 现在反过来：默认交给主机，只有"只在本机打开一个界面"的留在本地（报纸、卡片、便条、书、指南，以及设置窗口），
    /// 那些窗口里真正改状态的按钮另外转给主机。
    ///
    /// 工具（拖到物品上）：以前客机的"用在物品上"全部交给主机，放大镜、标签机、扫描仪这类工具的界面就弹在主机屏幕上。
    /// 现在这些工具在客机本地打开界面，界面里的匹配、质问、贴标签、估价再单独转给主机。
    /// </summary>
    internal static class ItemUse
    {
        // ───────────── 激活 ─────────────

        /// <summary>激活只是打开一个本机界面（只读，或者界面里改状态的按钮另外转发）：留在本地。</summary>
        private static readonly HashSet<string> LocalActivate = new HashSet<string>
        {
            // 纸张、文档、卡片、书、指南
            "newspaper", "tutorial_page", "lottery_info", "cigarette_guide", "hand_guide", "fuel_guide", "ribwich_guide",
            "water_guide", "hydroponic_guide", "chemistry_guide", "aug_id_guide", "injector_guide", "stamp_guide",
            "logo_checker", "cigarette_color", "mentor_contract", "deed", "procurement_slip", "slip", "handnote",
            "joe_card", "card_brewer", "card_mining", "card_pharma", "card_chem", "card_rev", "sec_slip", "wanted_paper",
            "ingot_book", "wine_book", "exchange_directive", "expedition_log", "intel_sec", "loan_contract", "sec_card", "codebook",
            // 打开设置窗口（窗口里改的标签、按钮另外转给主机）
            "cert1", "cert2", "cert3", "cert4", "intake_hopper", "storage_coordinator", "mind_reprogrammer",
            // 1.0：缺货告示牌、反应堆升级、可编程打印芯片（窗口里的按钮另外转给主机，见 NewMachines）
            "sign_out_of_stock", "makeshift_reactor", "programmable_printer_chip",
            // 用过的水质试纸：再看一次结果
            "water_test_strip",
            // 化学补给箱：没解锁"退休化学家"时先在本机弹确认框，确认后再请主机拆（见 Use_ChemUnpack）
            "common_chemical", "restricted_chemical",
        };

        /// <summary>客机激活这件物品时是否交给主机执行。</summary>
        internal static bool ActivateOnHost(GameItem item)
        {
            if (item == null) return false;
            // 对话选项之类：物品自己没有激活逻辑，写在格子上，物品是本机临时生成的，主机找不到
            if (item.onActivateSlotItemFunc == null) return false;
            string id = item.identifier ?? "";
            if (LocalActivate.Contains(id)) return false;
            // 数据驱动的纸张（包括其他 mod 加的书）
            try { if (item.IsTag("GUIDE_PAPER_TAG")) return false; } catch { }
            // 不在同步的格子里（本机临时物品）
            if (!CoopWorld.RefOf(item.parentInventory).IsValid) return false;
            return true;
        }

        /// <summary>客机这次本地激活的物品（化学补给箱确认框要知道是哪一个）。</summary>
        internal static GameItem ClientActivating;

        /// <summary>主机正在替客机执行"确认过的"激活（化学补给箱：客机那边已经确认过，不再弹框）。</summary>
        internal static bool HostConfirmedActivate;

        // ───────────── 工具 ─────────────

        /// <summary>拖到物品上会打开界面的工具：在客机本地执行（界面开在客机上）。</summary>
        private static readonly HashSet<string> LocalTargetTools = new HashSet<string>
        {
            "magnifier", "labeler", "labeler_blue", "chem_scanner", "plant_analyser", "aquascan", "xray_scanner", "water_test_strip",
        };

        /// <summary>客机：这次"用在物品上"在本机执行。水质试纸本机执行（看结果）之外还要请主机执行一遍（试纸用掉、记下结果，结果是确定的）。</summary>
        internal static bool TargetLocally(GameItem tool, GameItem target, out bool alsoOnHost)
        {
            alsoOnHost = false;
            if (tool == null) return false;
            string id = tool.identifier ?? "";
            if (!LocalTargetTools.Contains(id)) return false;
            alsoOnHost = id == "water_test_strip";
            return true;
        }

        // ───────────── 请求 ─────────────

        internal enum ScanOp { ChemMatch = 1, ChemConfront = 2, WaterMatch = 3, WaterConfront = 4 }

        internal static void Send(MachineSync.ItemActionKind kind, GameItem item, int c = 0, int d = 0, string s = "")
        {
            if (item == null) return;
            CoopWorld.SendRequest(RequestKind.ItemAction, a: item.uniqueId, b: (int)kind, c: c, d: d, s: s);
        }

        internal static bool ClientIntercepts => ItemSync.ClientInterceptsMoves;

        // ───────────── 主机：执行 ─────────────

        private static readonly System.Reflection.MethodInfo RunOutletMethod = AccessTools.Method(typeof(HopperHelper), "RunOutlet");
        private static readonly System.Reflection.MethodInfo SetAllowedMethod = AccessTools.Method(typeof(AppraisalItemsWindow), "SetAllowed");

        /// <summary>主机执行客机发来的新物品操作（在 Apply + AsActor(2) 里调用）。返回 false 表示不认识这个操作。</summary>
        internal static bool HostAction(GameItem it, RequestMsg req)
        {
            switch ((MachineSync.ItemActionKind)req.B)
            {
                case MachineSync.ItemActionKind.ScanOp: HostScan(it, (ScanOp)req.C); return true;
                case MachineSync.ItemActionKind.LabelSet: HostLabelSet(it, req.C, req.D, req.S ?? ""); return true;
                case MachineSync.ItemActionKind.ScratchStart: HostScratchStart(it); return true;
                case MachineSync.ItemActionKind.ScratchSlot: if (req.C >= 1 && req.C <= 3) ScratcherHelper.MarkSymbolScratched(it, req.C); return true;
                case MachineSync.ItemActionKind.MindApply: HostMindApply(it, req.S ?? ""); return true;
                case MachineSync.ItemActionKind.HopperRun: if (HopperHelper.IsHopper(it)) HopperHelper.RunAndRecord(it); return true;
                case MachineSync.ItemActionKind.OutletRun: if (HopperHelper.IsHopper(it)) RunOutletMethod?.Invoke(null, new object[] { it }); return true;
                case MachineSync.ItemActionKind.UnloadAll: it.TryUnloadAll(req.C != 0); return true;
                case MachineSync.ItemActionKind.AppraisalEstimate: HostAppraisalEstimate(it, req.C); return true;
            }
            return NewMachines.HostAction(it, req);
        }

        private static void HostScan(GameItem c, ScanOp op)
        {
            switch (op)
            {
                case ScanOp.ChemMatch:
                    {
                        var f = ChemicalProductHelper.GetChemicalFeature(c);
                        if (f == null) return;
                        f.ExposeFeature(lowkey: true);
                        ChemicalProductHelper.GradeProduct(c);
                        break;
                    }
                case ScanOp.ChemConfront:
                    {
                        var f = ChemicalProductHelper.GetChemicalFeature(c);
                        if (f == null || InspectionUIManager.IsConfrontLocked()) return;
                        if (DialogUIManager.Instance.StartDialogue(f.GetExposeDialog())) InspectableHelper.OnConfrontSuccess(c);
                        break;
                    }
                case ScanOp.WaterMatch:
                    {
                        if (!WaterScannerUIManager.CanMatch(c)) return;
                        WaterFeatureHelper.GetWaterFeature(c).ExposeFeature(lowkey: true);
                        WaterFeatureHelper.OnWaterLabelUpdated(c);
                        break;
                    }
                case ScanOp.WaterConfront:
                    {
                        if (InspectionUIManager.IsConfrontLocked()) return;
                        var f = WaterFeatureHelper.GetWaterFeature(c);
                        if (f != null && DialogUIManager.Instance.StartDialogue(f.GetExposeDialog())) InspectableHelper.OnConfrontSuccess(c);
                        break;
                    }
            }
        }

        /// <summary>红标签机：把第 index 个特征的假成色设成 category 里的 conditionId（下拉序号 dropdownValue，-1 = "重复上次标签"）。</summary>
        private static void HostLabelSet(GameItem it, int index, int dropdownValue, string payload)
        {
            var parts = payload.Split('\u0001');
            if (parts.Length < 2 || it.itemFeatures == null || index < 0 || index >= it.itemFeatures.Count) return;
            string category = parts[0], conditionId = parts[1];
            var f = it.itemFeatures[index];
            if (f == null || f.category != category) { f = it.itemFeatures.FirstOrDefault(x => x != null && x.category == category); if (f == null) return; }
            if (!GeneralHelper.IsItemOwned(it)) return;
            if (!ItemConditionList.conditionLookup.TryGetValue(category, out var list) || list == null) return;
            var cond = list.FirstOrDefault(x => x != null && x.identifier == conditionId);
            if (cond == null) return;
            f.fakeCondition = cond;
            f.SetExposed(false);
            if (dropdownValue >= 0) WaterFeatureHelper.OnWaterLabelUpdated(f, dropdownValue);
        }

        private static void HostScratchStart(GameItem it)
        {
            if (!it.IsTag("SCRATCHER_NEW_TAG")) return;
            it.DisableTag("SCRATCHER_NEW_TAG");
            it.unitValue = 0L;
            it.RemoveGameItemType("LOTTERY");
            LotteryHelper.OnScratcherStarted();
        }

        private static void HostMindApply(GameItem it, string perkId)
        {
            StartingPerk def = null;
            try { def = StartingPerkList.AllPerkDefinitionsWithMods()?.FirstOrDefault(p => p != null && p.id == perkId); } catch { }
            if (def == null) { CoopLog.Warn("思维重编程器：找不到天赋 " + perkId); return; }
            MindReprogrammerHelper.Apply(it, def);
        }

        /// <summary>鉴定服务：客机在放大镜的估价面板里填好价格点了确认。</summary>
        private static void HostAppraisalEstimate(GameItem it, int value)
        {
            if (value < 0) return;
            var c = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
            if (c == null || c.clientIntent != StoreClient.ClientIntent.APPRAISAL_SERVICE) return;
            it.ModifyTag("APPRAISAL_DEFAULT_VALUE", s => s.Enable().SetInt(value));
            AppraisalServiceHelper.OnEstimate(it, value);
        }

        /// <summary>主机：客机在鉴定证书窗口里勾选/取消一种鉴定物品。</summary>
        internal static void HostAppraisalAllow(string typeId, bool allowed)
        {
            var type = AppraisalItemRegistry.Get(typeId);
            if (type == null || SetAllowedMethod == null) return;
            using (CoopWorld.Apply()) SetAllowedMethod.Invoke(null, new object[] { type, allowed });
        }

        /// <summary>主机：客机在配给站点了"兑换全部食品券"（1）或"兑换全部彩票"（2）。</summary>
        internal static void HostCommissaryRedeem(int which)
        {
            var ui = CommissaryUIManager.Instance;
            if (ui == null) return;
            using (CoopWorld.Apply())
            {
                if (which == 1)
                {
                    CommissaryData.RedeemAllStampInInventory();
                    try { ui.RefreshUI(); } catch { } // 主机那边没开着配给站界面时刷新会出错，兑换本身已经完成
                }
                else if (which == 2) ui.OnRedeemAllLottery();
            }
            ItemSync.SweepSoon();
        }

        /// <summary>主机：替客机打开刮刮乐（Actor 2 时 OpenUI 被换成这个）：用主机的幸运值重抽，然后让客机自己打开界面。</summary>
        internal static void HostScratcherOpenForClient(GameItem item)
        {
            try { ScratcherHelper.TryRerollForBetterLuck(item); } catch (Exception e) { CoopLog.Warn("刮刮乐重抽出错: " + e.Message); }
            ItemSync.SweepSoon();
            int id = item.uniqueId;
            // 先让物品的新符号发过去，再叫客机打开
            CoopRunner.After(0.3f, () => { if (CoopWorld.HostActive) CoopWorld.SendEvent(EventKind.ScratcherOpen, a: id); });
        }

        /// <summary>客机：主机说可以打开这张刮刮乐了。</summary>
        internal static void ClientScratcherOpen(int id)
        {
            if (!CoopWorld.ClientActive) return;
            var item = CoopWorld.FindItem(id);
            if (item == null || ScratcherUIManager.Instance == null) return;
            try { using (CoopWorld.Apply()) ScratcherUIManager.Instance.OpenUI(item); }
            catch (Exception e) { CoopLog.Warn("打开刮刮乐出错: " + e.Message); }
        }
    }

    // ═════════════ 补丁 ═════════════

    // 化学补给箱：客机本地激活到这里时，需要确认就在本机弹框，确认后（或者不需要确认）请主机拆。主机执行"确认过的"激活时直接拆
    [HarmonyPatch(typeof(MaterialDirectory), "UnpackOrWarn")]
    internal static class Use_ChemUnpack
    {
        private static bool Prefix(Action unpack)
        {
            if (ItemUse.HostConfirmedActivate) { unpack?.Invoke(); return false; }
            var item = ItemUse.ClientActivating;
            if (!ItemUse.ClientIntercepts || item == null) return true;
            int id = item.uniqueId;
            void Go() => CoopWorld.SendRequest(RequestKind.ItemAction, a: id, b: (int)MachineSync.ItemActionKind.Activate, c: 1);
            if (NetworkUpgrade.IsUnlocked("RETIRED_CHEMIST")) { Go(); return false; }
            GenericConfirmationUIManager.Instance.OpenPanel(LocHelper.GetLocalizedMechanic("mech_chemical_supplies_unpack_warning"),
                LocHelper.GetLocalizedMainMenu("yes"), LocHelper.GetLocalizedMainMenu("no"),
                () => { GenericConfirmationUIManager.Instance.ClosePanel(); Go(); },
                () => GenericConfirmationUIManager.Instance.ClosePanel());
            return false;
        }
    }

    // ───── 刮刮乐 ─────

    // 主机替客机激活刮刮乐（没刮完时会打开界面）：不在主机上开界面，用主机的幸运值重抽后让客机打开
    [HarmonyPatch(typeof(ScratcherUIManager), nameof(ScratcherUIManager.OpenUI))]
    internal static class Use_ScratcherOpen
    {
        private static bool Prefix(GameItem gameItem)
        {
            if (!(CoopWorld.HostActive && CoopWorld.Actor == 2) || gameItem == null) return true;
            ItemUse.HostScratcherOpenForClient(gameItem);
            return false;
        }
    }

    // 客机打开刮刮乐时不在本地重抽（符号以主机为准）
    [HarmonyPatch(typeof(ScratcherHelper), nameof(ScratcherHelper.TryRerollForBetterLuck))]
    internal static class Use_ScratcherReroll
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    // 客机第一下刮：本地照做（免得每帧都发），同时请主机做
    [HarmonyPatch(typeof(ScratchInput), nameof(ScratchInput.OnAnyScratch))]
    internal static class Use_ScratchStart
    {
        private static void Prefix()
        {
            if (!ItemUse.ClientIntercepts) return;
            var item = ScratcherUIManager.Instance?.currentActiveScratcherItem;
            if (item != null && item.IsTag("SCRATCHER_NEW_TAG")) ItemUse.Send(MachineSync.ItemActionKind.ScratchStart, item);
        }
    }

    // 客机刮开一格：由主机记（算奖金、通知），客机不在本地记
    [HarmonyPatch(typeof(ScratcherUIManager), nameof(ScratcherUIManager.OnScratchComplete))]
    internal static class Use_ScratchSlot
    {
        private static bool Prefix(ScratcherUIManager __instance, int slot)
        {
            if (!ItemUse.ClientIntercepts || __instance.currentActiveScratcherItem == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScratchSlot, __instance.currentActiveScratcherItem, c: slot);
            return false;
        }
    }

    // ───── 扫描仪、试纸：匹配标签、当面质问 ─────

    [HarmonyPatch(typeof(ChemScannerUIManager), nameof(ChemScannerUIManager.MatchChemLabel))]
    internal static class Use_ChemMatch
    {
        private static bool Prefix(GameItem chemContainer, Button matchButton)
        {
            if (!ItemUse.ClientIntercepts || chemContainer == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, chemContainer, c: (int)ItemUse.ScanOp.ChemMatch);
            if (matchButton != null) matchButton.gameObject.SetActive(false);
            try { EmporiumAudioPlayer.Instance.audioLabeler.Play(); } catch { }
            return false;
        }
    }

    [HarmonyPatch(typeof(ChemScannerUIManager), nameof(ChemScannerUIManager.ConFrontChem))]
    internal static class Use_ChemConfront
    {
        private static bool Prefix(GameItem associatedItem, Button confrontButton)
        {
            if (!ItemUse.ClientIntercepts || associatedItem == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, associatedItem, c: (int)ItemUse.ScanOp.ChemConfront);
            if (confrontButton != null) confrontButton.gameObject.SetActive(false);
            return false;
        }
    }

    [HarmonyPatch(typeof(WaterScannerUIManager), nameof(WaterScannerUIManager.MatchWaterLabel))]
    internal static class Use_WaterMatch
    {
        private static bool Prefix(GameItem waterContainer, Button matchButton)
        {
            if (!ItemUse.ClientIntercepts || waterContainer == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, waterContainer, c: (int)ItemUse.ScanOp.WaterMatch);
            if (matchButton != null) matchButton.gameObject.SetActive(false);
            try { EmporiumAudioPlayer.Instance.audioLabeler.Play(); } catch { }
            return false;
        }
    }

    [HarmonyPatch(typeof(WaterScannerUIManager), nameof(WaterScannerUIManager.ConfrontWater))]
    internal static class Use_WaterConfront
    {
        private static bool Prefix(GameItem waterContainer, Button confrontButton)
        {
            if (!ItemUse.ClientIntercepts || waterContainer == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, waterContainer, c: (int)ItemUse.ScanOp.WaterConfront);
            if (confrontButton != null) confrontButton.gameObject.SetActive(false);
            return false;
        }
    }

    [HarmonyPatch(typeof(WaterStripUIManager), nameof(WaterStripUIManager.OnMatch))]
    internal static class Use_StripMatch
    {
        private static bool Prefix(WaterStripUIManager __instance)
        {
            if (!ItemUse.ClientIntercepts || __instance.currentWaterContainer == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, __instance.currentWaterContainer, c: (int)ItemUse.ScanOp.WaterMatch);
            try { EmporiumAudioPlayer.Instance.audioLabeler.Play(); } catch { }
            return false;
        }
    }

    [HarmonyPatch(typeof(WaterStripUIManager), nameof(WaterStripUIManager.OnConfront))]
    internal static class Use_StripConfront
    {
        private static bool Prefix(WaterStripUIManager __instance)
        {
            if (!ItemUse.ClientIntercepts || __instance.currentWaterContainer == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.ScanOp, __instance.currentWaterContainer, c: (int)ItemUse.ScanOp.WaterConfront);
            return false;
        }
    }

    // 主机替客机执行水质试纸的"用在物品上"时不打开界面（界面已经开在客机上了）
    [HarmonyPatch(typeof(WaterStripUIManager), nameof(WaterStripUIManager.Open))]
    internal static class Use_StripOpenOnHost
    {
        private static bool Prefix() => !(CoopSession.IsHost && CoopWorld.Actor == 2);
    }

    // ───── 红标签机 ─────

    // 在游戏方法之前发：游戏方法在客机上最后一步（成就检查）可能出错，放在之后的话请求就发不出去（0.2.0 自动测试发现）
    [HarmonyPatch(typeof(LabelerElement), nameof(LabelerElement.OnDropdownValueChanged))]
    internal static class Use_LabelSet
    {
        private static readonly AccessTools.FieldRef<LabelerElement, ItemFeature> Feature = AccessTools.FieldRefAccess<LabelerElement, ItemFeature>("thisFeature");

        private static void Prefix(LabelerElement __instance)
        {
            if (!ItemUse.ClientIntercepts || __instance.dropdown == null) return;
            ItemFeature f;
            try { f = Feature(__instance); } catch { return; }
            if (f == null || !ItemConditionList.conditionLookup.TryGetValue(f.category ?? "", out var list) || list == null) return;
            int value = __instance.dropdown.value;
            if (value < 0 || value >= list.Count || list[value] == null) return;
            var item = CoopWorld.FindItem(f.parentItemUniqueId);
            int index = item?.itemFeatures?.IndexOf(f) ?? -1;
            if (index < 0) return;
            ItemUse.Send(MachineSync.ItemActionKind.LabelSet, item, c: index, d: value, s: f.category + "\u0001" + list[value].identifier);
        }
    }

    [HarmonyPatch(typeof(LabelerUIManager), nameof(LabelerUIManager.Repeat))]
    internal static class Use_LabelRepeat
    {
        private static readonly AccessTools.FieldRef<LabelerUIManager, GameItem> CurItem = AccessTools.FieldRefAccess<LabelerUIManager, GameItem>("curItem");

        private static void Postfix(LabelerUIManager __instance)
        {
            if (!ItemUse.ClientIntercepts) return;
            GameItem item;
            try { item = CurItem(__instance); } catch { return; }
            if (item?.itemFeatures == null) return;
            for (int i = 0; i < item.itemFeatures.Count; i++)
            {
                var f = item.itemFeatures[i];
                if (f == null || f.fakeCondition == null || !LabelerHelper.IsEditableLabelFeature(f)) continue;
                ItemUse.Send(MachineSync.ItemActionKind.LabelSet, item, c: i, d: -1, s: f.category + "\u0001" + f.fakeCondition.identifier);
            }
        }
    }

    // ───── 设置窗口里改状态的按钮 ─────

    // 思维重编程器：选好天赋后由主机换（天赋、健康状态、充能都在主机上）
    [HarmonyPatch(typeof(MindReprogrammerHelper), nameof(MindReprogrammerHelper.Apply))]
    internal static class Use_MindApply
    {
        private static bool Prefix(GameItem item, StartingPerk definition)
        {
            if (!ItemUse.ClientIntercepts || item == null || definition == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.MindApply, item, s: definition.id);
            return false;
        }
    }

    // 鉴定证书窗口：本机照做（窗口马上刷新），同时请主机改（主机生成鉴定顾客时读的是自己的列表）
    [HarmonyPatch(typeof(AppraisalItemsWindow), "SetAllowed")]
    internal static class Use_AppraisalAllow
    {
        private static void Prefix(AppraisalItemType type, bool allowed)
        {
            if (!ItemUse.ClientIntercepts || type == null) return;
            CoopWorld.SendRequest(RequestKind.AppraisalAllow, a: allowed ? 1 : 0, s: type.id);
        }
    }

    // 入料斗"立即转移"：由主机搬（以前客机按没变的格子给每件东西算位置，几件都算到同一个空位，只过去一件）
    [HarmonyPatch(typeof(HopperHelper), nameof(HopperHelper.RunAndRecord))]
    internal static class Use_HopperRun
    {
        private static bool Prefix(GameItem intake, ref int __result)
        {
            if (!ItemUse.ClientIntercepts || intake == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.HopperRun, intake);
            __result = 0;
            return false;
        }
    }

    // 出料斗窗口里的"立即转移"（直接调 RunOutlet，不经过激活）
    [HarmonyPatch(typeof(HopperHelper), "RunOutlet")]
    internal static class Use_OutletRun
    {
        private static bool Prefix(GameItem outlet)
        {
            if (!ItemUse.ClientIntercepts || outlet == null) return true;
            ItemUse.Send(MachineSync.ItemActionKind.OutletRun, outlet);
            return false;
        }
    }

    // 右键"全部取出"：由主机取（同样的原因：客机按没变的格子算位置）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.TryUnloadAll), new[] { typeof(bool) })]
    internal static class Use_UnloadAll
    {
        private static bool Prefix(GameItem __instance, bool skipPinned, ref GameItem __result)
        {
            if (!ItemUse.ClientIntercepts) return true;
            ItemUse.Send(MachineSync.ItemActionKind.UnloadAll, __instance, c: skipPinned ? 1 : 0);
            __result = null;
            return false;
        }
    }

    // 配给站"兑换全部食品券""兑换全部彩票"：由主机兑（钱、代币、销毁物品都在主机上）
    [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.OnRedeemAllButtonClick))]
    internal static class Use_RedeemStamps
    {
        private static bool Prefix()
        {
            if (!ItemUse.ClientIntercepts) return true;
            CoopWorld.SendRequest(RequestKind.CommissaryRedeem, a: 1);
            return false;
        }
    }

    [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.OnRedeemAllLottery))]
    internal static class Use_RedeemLottery
    {
        private static bool Prefix()
        {
            if (!ItemUse.ClientIntercepts) return true;
            CoopWorld.SendRequest(RequestKind.CommissaryRedeem, a: 2);
            return false;
        }
    }

    // 鉴定服务：客机在放大镜的估价面板里填好价格点确认，由主机估价（钱、顾客、销毁物品都在主机上）
    [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.OnAppraisalServiceEstimated))]
    internal static class Use_AppraisalEstimate
    {
        private static bool Prefix(InspectionUIManager __instance)
        {
            if (!ItemUse.ClientIntercepts || __instance.currentInspectingItem == null) return true;
            if (!int.TryParse(__instance.apprisalServiceInputField?.text, out int value)) return false;
            ItemUse.Send(MachineSync.ItemActionKind.AppraisalEstimate, __instance.currentInspectingItem, c: value);
            __instance.CloseUI();
            return false;
        }
    }
}
