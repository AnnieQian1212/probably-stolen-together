using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 当前顾客在交易过程中会变的字段（0.2.0）。客机的顾客是个"壳"，以前只在进店时拿到一次数据：
    /// 以物易物、买情报的"接受"一直是灰的，枪匠订单的平板是空的，看不到批发报价，预算一直是进店时的值，
    /// 生意做完了按钮还能点。现在主机每 0.2 秒算一次这些字段，变了就发；客机在已有的壳顾客上原地改，不用重新走进来。
    ///
    /// 另外两件和交易平板有关的：
    /// - 超出预算的"是否继续卖"确认框：客机那一轮的确认框以前弹在主机上，谁都确认不了。现在发给客机弹，客机回答后主机执行。
    /// - 柜台格子的回调：客机应用主机的物品变化时会跑柜台回调，壳顾客缺字段会空引用、丢物品，而且里面的揭穿、声望变化本来就该只在主机。
    ///   客机只做界面相关的部分（当前议价物品、刷新平板和笔记本）。
    /// </summary>
    internal static class CustomerState
    {
        [Flags]
        internal enum CFlags
        {
            None = 0, Introduced = 1, Complete = 2, Wholesale = 4, RegularSellDisable = 8, BargainAvailable = 16,
            AugScanned = 32, NoContraband = 64, UseBudget = 128,
            // aug 顾客的待机破绽（定住 / 抖动）：主机随机出来的结果（以前客机自己随机，两人看到的不一样，这是认出 aug 的线索）
            IdleKnown = 256, IdleFreeze = 512, IdleShake = 1024,
        }

        private static readonly AccessTools.FieldRef<StoreClientMono, StoreClient> IdleClient = AccessTools.FieldRefAccess<StoreClientMono, StoreClient>("idleDecisionClient");
        // bool 字段用 FieldInfo（FieldRefAccess<…, bool> 会被游戏的 mod 扫描器当成对 System.Boolean 的反射）
        private static readonly System.Reflection.FieldInfo IdleFreezeField = AccessTools.Field(typeof(StoreClientMono), "idleSuppressed");
        private static readonly System.Reflection.FieldInfo IdleShakeField = AccessTools.Field(typeof(StoreClientMono), "idleShakeHorizontal");
        private static bool IdleFreeze(StoreClientMono m) => IdleFreezeField != null && (bool)IdleFreezeField.GetValue(m);
        private static bool IdleShake(StoreClientMono m) => IdleShakeField != null && (bool)IdleShakeField.GetValue(m);

        // ───────────── 主机 ─────────────

        private static float _next;
        private static uint _lastHash;
        private static int _lastSeq = -1;

        internal static void OnRemoteWorldReady() { _lastHash = 0; _lastSeq = -1; }

        /// <summary>主机刚执行了客机的请求：下一次检查马上做（不等 0.2 秒）。</summary>
        internal static void Poke() => _next = 0f;

        internal static void HostUpdate(int customerSeq)
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 0.2f;
            var inst = PlayerStore.Instance?.currentClientInstance;
            var c = inst?.GetClientBlueprint();
            if (c == null) { _lastSeq = -1; return; }
            CustomerStateMsg msg;
            try { msg = Capture(c, customerSeq); }
            catch (Exception e) { CoopLog.Warn("记录顾客状态出错: " + e.Message); return; }
            var w = new NetWriter();
            msg.Write(w);
            uint h = 2166136261;
            for (int i = 0; i < w.Length; i++) { h ^= w.Data[i]; h *= 16777619; }
            if (h == _lastHash && customerSeq == _lastSeq) return;
            _lastHash = h;
            _lastSeq = customerSeq;
            CoopSession.Send(msg, Delivery.Reliable);
        }

        private static readonly AccessTools.FieldRef<GunOrderData, GameItem> ServiceGun = AccessTools.FieldRefAccess<GunOrderData, GameItem>("serviceGun");

        private static CustomerStateMsg Capture(StoreClient c, int seq)
        {
            var f = CFlags.None;
            if (c.isIntroduced) f |= CFlags.Introduced;
            if (c.isBusinessComplete) f |= CFlags.Complete;
            if (c.isOfferWholesale) f |= CFlags.Wholesale;
            if (c.isRegularSellDisable) f |= CFlags.RegularSellDisable;
            if (c.isBargainAvailable) f |= CFlags.BargainAvailable;
            if (c.isAugScanned) f |= CFlags.AugScanned;
            if (c.noAcceptingContraband) f |= CFlags.NoContraband;
            if (c.useClientBudget) f |= CFlags.UseBudget;
            try
            {
                var mono = StoreClientMono.Instance;
                if (mono != null && ReferenceEquals(IdleClient(mono), c))
                {
                    f |= CFlags.IdleKnown;
                    if (IdleFreeze(mono)) f |= CFlags.IdleFreeze;
                    if (IdleShake(mono)) f |= CFlags.IdleShake;
                }
            }
            catch { }
            var m = new CustomerStateMsg
            {
                Seq = seq,
                Intent = (int)c.clientIntent,
                Budget = c.GetBudget(),
                Flags = (int)f,
                WholesaleDiscount = c.wholesaleDiscount,
                ServiceCost = c.serviceCost,
                BuyTags = new List<string>(c.clientBuyingTagList ?? new List<string>()),
                BlackTags = new List<string>(c.clientBlackTagList ?? new List<string>()),
            };
            var b = c.barterOffer;
            if (b != null)
            {
                m.HasBarter = true;
                m.BarterText = b.barterTextBody ?? "";
                m.BarterFree = b.isFreeReward;
                m.BarterSets = b.OfferSetCount();
                m.BarterSetIndex = b.currentSetIndex;
                try { m.BarterAcceptable = b.IsBarterAcceptable(); } catch { m.BarterAcceptable = false; }
            }
            var g = c.gunOrderData;
            if (g != null)
            {
                m.HasGun = true;
                m.GunTier = g.tier;
                m.GunBaseReward = g.baseReward;
                m.GunBest = g.isBestOrder;
                m.GunService = g.isServiceOrder;
                m.GunDialog = g.dialogText ?? "";
                GameItem gun = null;
                try { gun = ServiceGun(g); } catch { }
                m.GunServiceUid = gun != null ? gun.uniqueId : 0;
                m.GunMandatory = (g.mandatoryRequirements ?? new List<GunOrderRequirement>()).Select(EncodeReq).ToList();
                m.GunBonus = (g.bonusRequirements ?? new List<GunOrderRequirement>()).Select(EncodeReq).ToList();
                m.GunItemReward = g.isItemReward;
                m.GunRewardPick = g.isRewardPickOpen;
                m.GunRewardAllowance = g.rewardAllowance;
                m.GunFaction = g.factionId ?? "";
                m.GunFactionDeal = g.isFactionDealAccepted;
            }
            try { m.StockPage = StockPageHelper.GetCurrentPage(c); m.StockPages = StockPageHelper.GetPageCount(c); } catch { }
            return m;
        }

        private static string EncodeReq(GunOrderRequirement r) =>
            r == null ? "" : string.Join("\u0001", r.id ?? "", r.value.ToString(), r.reward.ToString(), r.isCaliber ? "1" : "0", r.isMustBeLargerThan ? "1" : "0");

        private static GunOrderRequirement DecodeReq(string s)
        {
            var p = (s ?? "").Split('\u0001');
            if (p.Length < 5) return null;
            int.TryParse(p[1], out int value);
            int.TryParse(p[2], out int reward);
            return new GunOrderRequirement { id = p[0], value = value, reward = reward, isCaliber = p[3] == "1", isMustBeLargerThan = p[4] == "1" };
        }

        // ───────────── 客机 ─────────────

        /// <summary>客机当前这位壳顾客对应的顾客消息序号。</summary>
        internal static int ClientCustomerSeq = -1;

        // 壳以物易物：能不能接受由主机算好发来（主机那边是读柜台的闭包）
        private static bool _barterAcceptable;

        // 1.0 柜台分页：分页只存在主机上（客机的货是同步来的，没经过分页），平板上的"第几页 / 共几页"用主机的
        internal static int ClientStockPage, ClientStockPages;
        private static int _pendingServiceGun;

        internal static void ClientApply(CustomerStateMsg m)
        {
            // 博士这种外出地点的"顾客"是客机跟着到达时本地造的，没有顾客消息序号（-1）：也按主机的状态改（预算等）
            if (!CoopWorld.ClientActive || (m.Seq != ClientCustomerSeq && ClientCustomerSeq != -1)) return;
            var c = PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint();
            if (c == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    var f = (CFlags)m.Flags;
                    c.clientIntent = (StoreClient.ClientIntent)m.Intent;
                    c.useClientBudget = (f & CFlags.UseBudget) != 0;
                    if (c.useClientBudget) c.OverrideBudget(m.Budget);
                    c.isIntroduced = (f & CFlags.Introduced) != 0;
                    c.isBusinessComplete = (f & CFlags.Complete) != 0;
                    c.isOfferWholesale = (f & CFlags.Wholesale) != 0;
                    c.isRegularSellDisable = (f & CFlags.RegularSellDisable) != 0;
                    c.isBargainAvailable = (f & CFlags.BargainAvailable) != 0;
                    c.isAugScanned = (f & CFlags.AugScanned) != 0;
                    c.noAcceptingContraband = (f & CFlags.NoContraband) != 0;
                    c.wholesaleDiscount = m.WholesaleDiscount;
                    c.serviceCost = m.ServiceCost;
                    if ((f & CFlags.IdleKnown) != 0)
                    {
                        var tell = (f & CFlags.IdleFreeze) != 0 ? StoreClient.AugIdleTell.Freeze
                            : (f & CFlags.IdleShake) != 0 ? StoreClient.AugIdleTell.Seizure : StoreClient.AugIdleTell.Normal;
                        if (c.augIdleTell != tell)
                        {
                            c.augIdleTell = tell;
                            try { var mono = StoreClientMono.Instance; if (mono != null) IdleClient(mono) = null; } catch { }
                        }
                    }
                    if (c.clientBuyingTagList != null) { c.clientBuyingTagList.Clear(); c.clientBuyingTagList.AddRange(m.BuyTags); }
                    if (c.clientBlackTagList != null) { c.clientBlackTagList.Clear(); c.clientBlackTagList.AddRange(m.BlackTags); }

                    if (m.HasBarter)
                    {
                        _barterAcceptable = m.BarterAcceptable;
                        var b = c.barterOffer ?? new BarterOffer { ownerClient = c };
                        b.barterTextBody = m.BarterText;
                        b.isFreeReward = m.BarterFree;
                        b.conditions = new List<BarterCondition>();
                        b.getBarterResult = () => new BarterResult { isAccepted = _barterAcceptable, response = "" };
                        b.offerSets = new List<Action>();
                        for (int i = 0; i < m.BarterSets; i++) b.offerSets.Add(null); // 翻页由主机做，这里只要个数
                        b.currentSetIndex = m.BarterSetIndex;
                        c.barterOffer = b;
                    }
                    else c.barterOffer = null;

                    if (m.HasGun)
                    {
                        var g = new GunOrderData
                        {
                            tier = m.GunTier,
                            baseReward = m.GunBaseReward,
                            isBestOrder = m.GunBest,
                            isServiceOrder = m.GunService,
                            dialogText = m.GunDialog,
                            mandatoryRequirements = m.GunMandatory.Select(DecodeReq).Where(r => r != null).ToList(),
                            bonusRequirements = m.GunBonus.Select(DecodeReq).Where(r => r != null).ToList(),
                            isItemReward = m.GunItemReward,
                            isRewardPickOpen = m.GunRewardPick,
                            rewardAllowance = m.GunRewardAllowance,
                            factionId = m.GunFaction ?? "",
                            isFactionDealAccepted = m.GunFactionDeal,
                        };
                        _pendingServiceGun = m.GunServiceUid;
                        SetServiceGun(g);
                        c.gunOrderData = g;
                    }
                    else { c.gunOrderData = null; _pendingServiceGun = 0; }
                    ClientStockPage = m.StockPage;
                    ClientStockPages = m.StockPages;
                }
                var n = NegociationUIManager.Instance;
                if (n != null) n.RefreshUI();
            }
            catch (Exception e) { CoopLog.Warn("应用顾客状态出错: " + e.Message); }
        }

        private static void SetServiceGun(GunOrderData g)
        {
            if (g == null || _pendingServiceGun == 0) return;
            var gun = CoopWorld.FindItem(_pendingServiceGun);
            if (gun == null) return; // 枪还没同步到客机：等下一次状态（主机每次有变化都会再发）
            try { ServiceGun(g) = gun; } catch { }
        }

        // ───────────── 超出预算的确认框 ─────────────

        private static int _confirmPlayer;   // 等谁回答（0 = 没有）
        private static int _confirmSeq;      // 哪位顾客

        /// <summary>主机：这一轮是客机的，确认框不在主机弹，发给客机。</summary>
        internal static bool HostRedirectConfirm(int customerSeq)
        {
            if (!(CoopWorld.HostActive && CoopWorld.Actor == 2)) return false;
            _confirmPlayer = 2;
            _confirmSeq = customerSeq;
            CoopWorld.SendEvent(EventKind.ConfirmBudget, a: customerSeq);
            CoopLog.Info("超出预算的确认框发给 P2");
            return true;
        }

        internal static bool HostHasPendingConfirm(int player, int customerSeq) => _confirmPlayer == player && _confirmSeq == customerSeq;

        internal static void HostClearConfirm() { _confirmPlayer = 0; _confirmSeq = 0; }

        /// <summary>客机：主机说这一轮超出预算，在本机弹确认框。</summary>
        internal static void ClientShowConfirm(int customerSeq)
        {
            if (!CoopWorld.ClientActive || customerSeq != ClientCustomerSeq) return;
            try { using (CoopWorld.Apply()) NegociationUIManager.Instance?.OpenConfirmPanel(); }
            catch (Exception e) { CoopLog.Warn("弹出超出预算的确认框出错: " + e.Message); }
        }

        private static readonly System.Reflection.MethodInfo HideConfirm = AccessTools.Method(typeof(NegociationUIManager), "HideConfirmPanel");

        internal static void ClientHideConfirm()
        {
            try { HideConfirm?.Invoke(NegociationUIManager.Instance, null); } catch { }
        }

        // ───────────── 客机的柜台回调 ─────────────

        /// <summary>客机：柜台上的东西变了，只做界面部分（以前整段跑会空引用，而且揭穿、声望变化本该只在主机）。</summary>
        internal static void ClientCounterChanged(GameItem added, GameItem removed)
        {
            var store = PlayerStore.Instance;
            var e = EmporiumEntry.Instance;
            if (store == null || e == null) return;
            var back = e.backInvinvElement?.childItems ?? new List<GameItem>();
            if (added != null) store.currentNegociatedItem = added;
            if (removed != null && store.currentNegociatedItem == removed) store.currentNegociatedItem = back.LastOrDefault();
            if (store.currentNegociatedItem != null && !back.Contains(store.currentNegociatedItem)) store.currentNegociatedItem = back.LastOrDefault();
            var n = NegociationUIManager.Instance;
            try
            {
                if (n != null)
                {
                    n.ClearUI();
                    if (back.Count == 0) n.currentNegociatedItem = null;
                    else if (store.currentNegociatedItem != null) n.UpdateUI(store.currentNegociatedItem);
                    else n.UpdateUI();
                }
                NotebookUIManager.Instance?.UpdateUI();
                if (added != null) store.HandleAutoNegoUIDisplay(added);
            }
            catch (Exception ex) { CoopLog.Warn("刷新交易平板出错: " + ex.Message); }
        }
    }

    // ═════════════ 补丁 ═════════════

    // 超出预算的确认框：这一轮是客机的（主机正替客机执行）时发给客机
    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OpenConfirmPanel))]
    internal static class Nego_OpenConfirm
    {
        private static bool Prefix() => !CustomerState.HostRedirectConfirm(StoreFlow.CurrentCustomerSeq);
    }

    // 客机柜台回调只做界面部分（主机照常）
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.AddedItemToWeightedArea))]
    internal static class Counter_Added
    {
        private static bool Prefix(GameItem gameItem)
        {
            if (!CoopWorld.ClientActive) return true;
            CustomerState.ClientCounterChanged(gameItem, null);
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.RemovedItemToWeightedArea))]
    internal static class Counter_Removed
    {
        private static bool Prefix(GameItem gameItem)
        {
            if (!CoopWorld.ClientActive) return true;
            CustomerState.ClientCounterChanged(null, gameItem);
            return false;
        }
    }

    // 1.0：后柜台的物品取消固定时游戏会把它当成刚放上来（可能开始议价、触发揭穿）。客机只刷新界面，真正的处理在主机（见 MachineSync.HostSetTag）
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnCounterItemPinChanged))]
    internal static class Counter_PinChanged
    {
        private static bool Prefix(GameItem item, bool pinned)
        {
            if (!CoopWorld.ClientActive) return true;
            // 和游戏一样只管后柜台上的；固定或者没有顾客时只刷新平板
            var e = EmporiumEntry.Instance;
            var n = NegociationUIManager.Instance;
            if (item == null || e == null || n == null || item.parentInventory != e.backInvinvElement) return false;
            if (pinned || PlayerStore.Instance.currentClientInstance == null)
            {
                try { n.RefreshUI(); } catch (Exception ex) { CoopLog.Warn("刷新交易平板出错: " + ex.Message); }
                return false;
            }
            CustomerState.ClientCounterChanged(item, null);
            return false;
        }
    }

    // 1.0 柜台分页：客机的平板显示主机的页数和当前页
    [HarmonyPatch(typeof(StockPageHelper), nameof(StockPageHelper.GetPageCount))]
    internal static class Stock_PageCount
    {
        private static void Postfix(StoreClient storeClient, ref int __result)
        {
            if (CoopWorld.ClientActive && storeClient != null && ReferenceEquals(storeClient, PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()))
                __result = CustomerState.ClientStockPages;
        }
    }

    [HarmonyPatch(typeof(StockPageHelper), nameof(StockPageHelper.GetCurrentPage))]
    internal static class Stock_CurrentPage
    {
        private static void Postfix(StoreClient storeClient, ref int __result)
        {
            if (CoopWorld.ClientActive && storeClient != null && ReferenceEquals(storeClient, PlayerStore.Instance?.currentClientInstance?.GetClientBlueprint()))
                __result = CustomerState.ClientStockPage;
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.OnWeightedAreaChanged))]
    internal static class Counter_Changed
    {
        private static bool Prefix()
        {
            if (!CoopWorld.ClientActive) return true;
            CustomerState.ClientCounterChanged(null, null);
            return false;
        }
    }
}
