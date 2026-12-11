using System;
using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 店铺流程的拦截点。约定：
    /// - Client(): 客机已在主机世界里、且不是在应用主机状态 → 拦下，改发请求
    /// - Host():   主机正在和已载入世界的客机联机、且不是在执行请求/投票结果 → 需要先投票或做归属检查的操作在这里处理
    /// 主机执行完的结果在 Postfix 里广播（不看 Applying，因为执行客机请求时也要广播）。
    /// </summary>
    internal static class Gate
    {
        public static bool Client() => CoopWorld.ClientActive && !CoopWorld.Applying;
        public static bool Host() => CoopWorld.HostActive && !CoopWorld.Applying;
        public static bool HostBroadcast() => CoopWorld.HostActive;

        /// <summary>主机：客机连着但还在载入快照（换日、中途加入）。</summary>
        public static bool HostWaitingForPartner() =>
            CoopSession.IsHost && CoopSession.IsConnected && !CoopWorld.RemoteWorldReady && CoopWorld.InStoreScene && !CoopWorld.Applying;

        /// <summary>
        /// 要两人同意的操作（开关店、出门、旅行、回店、睡觉、结束一天）在客机载入期间先拦下：
        /// 以前这时 Gate.Host() 为假，主机点卷帘门直接开店、不弹投票。
        /// </summary>
        public static bool BlockWhilePartnerLoads()
        {
            if (!HostWaitingForPartner()) return false;
            UI.Overlay.Toast(L.T("toast_wait_partner_loading", UI.Overlay.Partner()), 2.5f);
            return true;
        }
    }

    // ───────────── 开店、关店、按铃 ─────────────

    [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.OnClick))]
    internal static class Flow_Shutter
    {
        private static bool Prefix()
        {
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Shutter); return false; }
            // 开店、关店都要两人同意。现在开不了也关不了时让原方法照常执行（它自己什么也不做），不发起投票
            if (Gate.Host() && StoreFlow.ShutterWouldClose())
            {
                StoreFlow.HostProposeClose(1);
                return false;
            }
            if (Gate.Host() && CoopSession.IsConnected && StoreFlow.ShutterWouldOpen())
            {
                StoreFlow.HostProposeOpen(1);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(StoreBell), nameof(StoreBell.RingBell))]
    internal static class Flow_Bell
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Bell); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(StoreSecButton), nameof(StoreSecButton.OnClick))]
    internal static class Flow_Report
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Report); return false; }
            return true;
        }
    }

    // 霰弹枪、当面质问、安全官见 StoreCombatPatches.cs

    // 柜台上"门外排队人数"的计数器：客机没有自己的顾客队列，显示主机的
    [HarmonyPatch(typeof(StoreClientCounter), "Update")]
    internal static class Flow_QueueCounter
    {
        private static void Postfix(StoreClientCounter __instance)
        {
            if (!CoopWorld.ClientActive || __instance.clientCounterTMP == null) return;
            if (PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN)
                __instance.clientCounterTMP.text = StoreFlow.RemoteQueue.ToString();
        }
    }

    [HarmonyPatch(typeof(StoreClientCounter), nameof(StoreClientCounter.GetTooltip))]
    internal static class Flow_QueueCounterTooltip
    {
        private static bool Prefix(ref string __result)
        {
            if (!CoopWorld.ClientActive) return true;
            __result = new UnityEngine.Localization.LocalizedString("UI", "inte_client_counter")
                .GetLocalizedString(new System.Collections.Generic.Dictionary<string, object> { { "count", StoreFlow.RemoteQueue } });
            return false;
        }
    }

    // ───────────── 顾客 ─────────────

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryCallNextClient))]
    internal static class Flow_TryCallNextClient
    {
        private static bool Prefix() => !Gate.Client();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
    internal static class Flow_GetNextClient
    {
        private static bool Prefix() => !Gate.Client();

        private static void Postfix(PlayerStore __instance)
        {
            if (Gate.HostBroadcast() && __instance.currentClientInstance != null)
            {
                StoreFlow.HostNegotiationRoundOver();
                StoreFlow.SendCustomer(__instance.currentClientInstance, present: true);
            }
        }
    }

    // 早上的特殊访客：游戏直接把人摆到窗口前（不走 GetNextClient），主机记下随机挑的人物图，一起发给客机
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SetupWaitingClient))]
    internal static class Flow_MorningVisitor
    {
        private static void Prefix()
        {
            if (!CoopSession.IsHost) return;
            StoreFlow.MorningSpriteKeys.Clear();
            StoreFlow.CapturingMorningSprites = true;
        }

        private static void Postfix(string id)
        {
            if (!CoopSession.IsHost) return;
            StoreFlow.CapturingMorningSprites = false;
            // 客机载入期间也记下来（人物图、随从），载入完成后补发
            if (CoopSession.IsConnected) StoreFlow.HostMorningVisitor(id);
        }
    }

    [HarmonyPatch(typeof(SpriteDict), nameof(SpriteDict.ShowClientSprite))]
    internal static class Flow_MorningVisitorSprite
    {
        private static void Prefix(string key)
        {
            if (StoreFlow.CapturingMorningSprites) StoreFlow.MorningSpriteKeys.Add(key ?? "");
        }
    }

    // ───────────── 客机照着关店：顾客关店时说的话以主机发来的为准 ─────────────
    // 以前客机执行 EndAndClose 时会重新随机一句（RNG），盖掉主机刚发来的那句；随到两句的版本时客机还会停在第一句

    [HarmonyPatch(typeof(StoreClientDialogList), nameof(StoreClientDialogList.CreateShutterDownClose))]
    internal static class Flow_ShutterCloseLine
    {
        private static bool Prefix(ref Dialogue __result)
        {
            if (!StoreFlow.ClientMirroringClose) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.InterruptDialog))]
    internal static class Flow_InterruptOnClose
    {
        private static bool Prefix() => !StoreFlow.ClientMirroringClose;
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.HideChoiceBubble))]
    internal static class Flow_HideChoicesOnClose
    {
        private static bool Prefix() => !StoreFlow.ClientMirroringClose;
    }

    // 客机点"送走顾客"：以前在这里拦下就完了，按钮没反应。现在请主机送走
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.TryPlayerDismissCurrentClient))]
    internal static class Flow_TryPlayerDismiss
    {
        private static bool Prefix(bool callNextWhenPossible)
        {
            if (!Gate.Client()) return true;
            CoopWorld.SendRequest(RequestKind.Dismiss, a: callNextWhenPossible ? 1 : 0);
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
    internal static class Flow_DismissCurrentClient
    {
        private static bool Prefix() => !Gate.Client();

        private static void Postfix()
        {
            if (!Gate.HostBroadcast()) return;
            StoreFlow.HostNegotiationRoundOver();
            StoreFlow.SendCustomer(null, present: false);
            StoreFlow.BroadcastBargainState();
        }
    }

    // ───────────── 对话 ─────────────

    // 主机每显示一句（顾客、安全官、玩家自己）就发给客机。
    // 不能只在 StartDialogue 里发：一段对话从第二句开始是 ContinueConversation 直接调用这几个显示方法的。
    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplayClientText))]
    internal static class Flow_DisplayClientText
    {
        private static void Postfix(Dialogue dialogue) { if (CoopSession.IsHost && CoopSession.IsConnected) StoreFlow.HostSendLine(dialogue); }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplaySecText))]
    internal static class Flow_DisplaySecText
    {
        private static void Postfix(Dialogue dialogue) { if (CoopSession.IsHost && CoopSession.IsConnected) StoreFlow.HostSendLine(dialogue); }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplayerPlayerText))]
    internal static class Flow_DisplayPlayerText
    {
        private static void Postfix(Dialogue dialogue) { if (CoopSession.IsHost && CoopSession.IsConnected) StoreFlow.HostSendLine(dialogue); }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.OnAdvancePressed))]
    internal static class Flow_AdvanceDialogue
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.DialogueAdvance); return false; }
            return true;
        }

        private static void Postfix()
        {
            if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostSendDialogueOp(DialogueOp.FinishTyping);
        }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.SelectChoice))]
    internal static class Flow_SelectChoice
    {
        private static bool Prefix(int index, Dialogue ___currentDialog)
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.DialogueChoice, a: index); return false; }
            if (CoopSession.IsHost && Gate.HostBroadcast())
            {
                string text = "";
                try { text = ___currentDialog?.choices?[index].Item2?.plainText ?? ""; } catch { }
                StoreFlow.HostChoiceMade(CoopWorld.Actor, text);
                StoreFlow.HostSendDialogueOp(DialogueOp.HideChoices);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.ContinueConversation))]
    internal static class Flow_ContinueConversation
    {
        // 客机不自己推进到下一句（壳对话没有下一句，推进了会提前结束），下一句由主机发
        private static bool Prefix() => !Gate.Client();
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.EndConversation))]
    internal static class Flow_EndConversation
    {
        // 客机收到的每一句都是单独的一句（没有"下一句"），游戏打完字就会以为对话结束、把气泡收掉。
        // 客机上对话什么时候结束只听主机的（主机发 End 时在 Apply 里执行，不会被拦）
        private static bool Prefix() => !Gate.Client();

        private static void Postfix()
        {
            if (CoopSession.IsHost && CoopSession.IsConnected) StoreFlow.HostSendDialogueOp(DialogueOp.End);
        }
    }

    // ───────────── 交易平板和议价 ─────────────

    internal static class NegoGate
    {
        // Harmony 的 Postfix 在 Prefix 拦下原方法后也会执行：记下这次是否真的放行，被拦下时不播报"P1 点了…"
        internal static bool LastAllowed;

        /// <summary>交易平板按钮的公共处理。返回 false = 拦下原方法。</summary>
        public static bool Before(StoreFlow.NegotiationButton button, int arg = 0)
        {
            LastAllowed = false;
            // 在平板列表里点一行（选中物品）不算开始议价：拖东西时松手在列表上也会点到一行，
            // 以前这样就把这一轮归给了拖东西的人（用户 2026-11-23："客机拖了东西，就必须客机议价，这很奇怪"）
            bool claims = StoreFlow.ClaimsNegotiation(button);
            // 平板上选中哪一行是每个人自己的（以前客机点一行改的是主机的选中，客机自己反而没选中）
            if (button == StoreFlow.NegotiationButton.Row) return LastAllowed = true;
            if (Gate.Client())
            {
                if (claims && !StoreFlow.CheckNegotiationOwner(2)) return false;
                if (button == StoreFlow.NegotiationButton.BuyAll) arg = StoreFlow.ClientSelectedItemId();
                CoopWorld.SendRequest(RequestKind.Negotiation, a: (int)button, b: arg);
                // "否"只是关掉确认框：本机照做，并告诉主机不用等了。"是"：本机关掉确认框，由主机卖
                if (button == StoreFlow.NegotiationButton.ConfirmNo) return true;
                if (button == StoreFlow.NegotiationButton.ConfirmYes) CustomerState.ClientHideConfirm();
                return false;
            }
            if (Gate.Host()) return LastAllowed = !claims || StoreFlow.CheckNegotiationOwner(1);
            return LastAllowed = true;
        }

        public static void After(StoreFlow.NegotiationButton button, string extra = "")
        {
            if (button == StoreFlow.NegotiationButton.Row) return;
            if (Gate.Host() && LastAllowed) StoreFlow.HostAnnounceClick(1, StoreFlow.ButtonLabel(button, extra));
        }
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnSellAllClick))]
    internal static class Nego_SellAll
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.SellAll);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.SellAll);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnBuyAllClick))]
    internal static class Nego_BuyAll
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.BuyAll);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.BuyAll);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnWholesaleClick))]
    internal static class Nego_Wholesale
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.Wholesale);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.Wholesale);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnOfferAcceptClick))]
    internal static class Nego_OfferAccept
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.OfferAccept);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.OfferAccept);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnConfirmPanelYes))]
    internal static class Nego_ConfirmYes
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.ConfirmYes);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.ConfirmYes);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnConfirmPanelNo))]
    internal static class Nego_ConfirmNo
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.ConfirmNo);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.ConfirmNo);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnLeftArrowButtonClick))]
    internal static class Nego_PrevOffer
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.PrevOffer);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.PrevOffer);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnRightArrowButtonClick))]
    internal static class Nego_NextOffer
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.NextOffer);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.NextOffer);
    }

    // 1.0 的四个新按钮：柜台分页左右箭头、以货抵酬的"拿走物品"、阵营订单折扣开关
    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnStockPagePrevClick))]
    internal static class Nego_StockPrev
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.StockPrev);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.StockPrev);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnStockPageNextClick))]
    internal static class Nego_StockNext
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.StockNext);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.StockNext);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnRewardTakeClick))]
    internal static class Nego_RewardTake
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.RewardTake);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.RewardTake);
    }

    [HarmonyPatch(typeof(NegociationUIManager), nameof(NegociationUIManager.OnFactionDealToggleClick))]
    internal static class Nego_FactionDeal
    {
        private static bool Prefix() => NegoGate.Before(StoreFlow.NegotiationButton.FactionDeal);
        private static void Postfix() => NegoGate.After(StoreFlow.NegotiationButton.FactionDeal);
    }

    [HarmonyPatch(typeof(NegociationUIManager), "OnRowClick")]
    internal static class Nego_Row
    {
        private static bool Prefix(GameItem item) => NegoGate.Before(StoreFlow.NegotiationButton.Row, item != null ? item.uniqueId : 0);

        private static void Postfix(GameItem item)
        {
            string name = "";
            try { name = item?.GetDisplayName() ?? ""; } catch { }
            NegoGate.After(StoreFlow.NegotiationButton.Row, name);
        }
    }

    [HarmonyPatch(typeof(BargainUIManager), "OnBargainButton")]
    internal static class Nego_Bargain
    {
        private static bool Prefix(BargainType type, int percent)
        {
            NegoGate.LastAllowed = false;
            if (Gate.Client())
            {
                if (!StoreFlow.CheckNegotiationOwner(2)) return false;
                CoopWorld.SendRequest(RequestKind.Bargain, a: (int)type, b: percent);
                return false;
            }
            if (Gate.Host()) return NegoGate.LastAllowed = StoreFlow.CheckNegotiationOwner(1);
            return NegoGate.LastAllowed = true;
        }

        private static void Postfix(BargainType type, int percent)
        {
            if (Gate.Host() && NegoGate.LastAllowed) StoreFlow.HostAnnounceClick(1, StoreFlow.BargainLabel(type, percent));
        }
    }

    // 一次成交 = 一轮议价结束
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SellItem))]
    internal static class Nego_SellItemDone
    {
        private static void Postfix() { if (Gate.HostBroadcast()) StoreFlow.HostNegotiationRoundOver(); }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BuyItem))]
    internal static class Nego_BuyItemDone
    {
        private static void Postfix() { if (Gate.HostBroadcast()) StoreFlow.HostNegotiationRoundOver(); }
    }

    // ───────────── 结算平板、换日 ─────────────

    // 睡觉（店里点床铺、外面点睡觉）：两人都同意才睡（用户 2026-11-23）
    [HarmonyPatch(typeof(StoreBedroll), nameof(StoreBedroll.OnClick))]
    internal static class Day_Bedroll
    {
        private static bool Prefix()
        {
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Bedroll); return false; }
            if (Gate.Host() && CoopSession.IsConnected && StoreFlow.CanSleepNow()) { StoreFlow.HostProposeSleep(1); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.Sleep))]
    internal static class Day_SleepOutside
    {
        private static bool Prefix()
        {
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Bedroll); return false; }
            if (Gate.Host() && CoopSession.IsConnected) { StoreFlow.HostProposeSleep(1); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.OpenUI))]
    internal static class Day_EndOfDayOpen
    {
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostEndOfDayOpened(); }
    }

    [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.CloseUI))]
    internal static class Day_EndOfDayClose
    {
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostEndOfDayClosed(); }
    }

    [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.OnEndDayButtonClick))]
    internal static class Day_EndDayButton
    {
        // 选好服务后点"结束这一天"：发起投票，对方同意后才换日（用户 2026-11-23：选完之后也要同意界面）
        private static bool Prefix()
        {
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (Gate.Client())
            {
                CoopWorld.SendRequest(RequestKind.EndOfDayReady, a: 1);
                return false;
            }
            if (Gate.Host())
            {
                StoreFlow.HostProposeEndDay(1);
                return false;
            }
            return true;
        }
    }

    // 客机不自己算服务价格（打开结算平板时游戏会重算一部分），统一用主机发来的
    [HarmonyPatch(typeof(StoreService), nameof(StoreService.UpdateCost))]
    internal static class Day_ServiceCost
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    [HarmonyPatch(typeof(EndOfDayUIManager), "OnToggled")]
    internal static class Day_ServiceToggled
    {
        private static bool Prefix(StoreService storeService, bool on)
        {
            if (Gate.Client())
            {
                CoopWorld.SendRequest(RequestKind.EndOfDayService, a: on ? 1 : 0, s: storeService?.id ?? "");
                return false;
            }
            return true;
        }

        private static void Postfix()
        {
            if (Gate.Host()) StoreFlow.HostServicesChanged();
        }
    }

    // ───────────── 出门 ─────────────

    [HarmonyPatch(typeof(StoreDoor), nameof(StoreDoor.Clicked))]
    internal static class Out_Door
    {
        private static bool Prefix()
        {
            // 后仓有东西时原版会先弹确认框：让点门的人自己先看到并确认（见 Out_GoOutsideConfirm），确认后才发起出门投票
            if (Gate.BlockWhilePartnerLoads()) return false;
            if ((Gate.Client() || Gate.Host()) && MapUIManager.Instance != null && MapUIManager.Instance.IsShowingGoOutsideConfirm()) return true;
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.StoreDoor); return false; }
            if (Gate.Host()) { StoreFlow.HostProposeGoOutside(1); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.OnGoOutsideConfirm))]
    internal static class Out_GoOutsideConfirm
    {
        private static bool Prefix(MapUIManager __instance)
        {
            if (Gate.Client())
            {
                __instance.confirmationPanel.SetActive(false);
                CoopWorld.SendRequest(RequestKind.StoreDoor);
                return false;
            }
            if (Gate.Host())
            {
                __instance.confirmationPanel.SetActive(false);
                StoreFlow.HostProposeGoOutside(1);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(StoreResponse), nameof(StoreResponse.ShowAfterhourResponse))]
    internal static class Out_BackpackShown
    {
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostBackpackChoiceShown(); }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.OpenUI))]
    internal static class Out_MapOpen
    {
        private static bool Prefix() => !Gate.Client();
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostMapOpened(); }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.CloseUI))]
    internal static class Out_MapClose
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.ReturnToStore, a: 1); return false; }
            return true;
        }

        // 出发时游戏用 CloseUI(restoreStoreUI: false) 顺手关地图，那不是"回店"，不要告诉客机：
        // 客机照着关地图会走"回到店里"的流程，把藏起来的店铺窗口又显示出来（反馈第 10 条，客机那边的截图）
        private static void Postfix(bool restoreStoreUI, bool __runOriginal)
        {
            if (!__runOriginal || !restoreStoreUI) return;
            if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostMapClosed();
        }
    }

    // 客机选背包：点了游戏原版窗口里的选项，换成发请求（见 StoreFlow.ClientBackpackChoiceAction）
    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.FindChoiceAction))]
    internal static class Out_BackpackChoice
    {
        private static void Postfix(GameItem choiceItem, ref Action __result) => __result = StoreFlow.ClientBackpackChoiceAction(choiceItem, __result);
    }

    // 博士那里：客机跟着到达时不在本地随机生成一份货架（以前会出现主机没有的物品，甚至和已有物品撞号），货架以主机同步来的为准
    [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.PlaceInventorSpecialStock))]
    internal static class Out_DocSpecialStock
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    [HarmonyPatch(typeof(StoreClientList), nameof(StoreClientList.PlaceInventorInventory))]
    internal static class Out_DocStock
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    // 其他官方 mod 加的外出地点：面板按钮和每帧的 Tick 是那个 mod 自己的逻辑，没法逐个转发给主机。
    // 客机上不跑 Tick，面板里除了"回去"都不能点（由主机操作），免得只在客机本地生效
    internal static class ModdedLocation
    {
        public static bool Is(AfterhourLocation loc) => loc != null && loc.GetType().Assembly != typeof(MapUIManager).Assembly;
    }

    [HarmonyPatch(typeof(MapUIManager), "Update")]
    internal static class Out_ModdedTick
    {
        private static bool Prefix(MapUIManager __instance)
        {
            if (!CoopWorld.ClientActive || !ModdedLocation.Is(__instance.Current)) return true;
            var credit = StoreUIManager.Instance?.storeCreditDisplay?.creditDisplayText;
            if (credit != null && credit.IsActive()) credit.text = PlayerStore.Instance.GetCash() + GeneralHelper.CreditIcon();
            return false;
        }
    }

    [HarmonyPatch(typeof(MapUIManager), "OpenLocationPanel")]
    internal static class Out_ModdedPanel
    {
        private static void Postfix(AfterhourLocation location, CustomUIWindow ___locationPanel)
        {
            if (!CoopWorld.ClientActive || !ModdedLocation.Is(location) || ___locationPanel == null || !___locationPanel.IsAlive) return;
            try
            {
                var all = ___locationPanel.root.GetComponentsInChildren<UnityEngine.UI.Selectable>(true);
                // 最后加的是"回去"按钮，留着能点
                for (int i = 0; i < all.Length - 1; i++) all[i].interactable = false;
            }
            catch (System.Exception e) { CoopLog.Warn("屏蔽其他 mod 地点面板的按钮出错: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.HideResponseWindow))]
    internal static class Out_ResponseHidden
    {
        private static void Postfix() { if (CoopSession.IsHost && !CoopWorld.Applying) StoreFlow.HostResponseWindowHidden(); }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.Travel))]
    internal static class Out_Travel
    {
        private static bool Prefix(AfterhourLocation location)
        {
            if (location == null) return true;
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Travel, s: location.Id); return false; }
            if (Gate.Host()) { StoreFlow.HostProposeTravel(1, location.Id); return false; }
            return true;
        }

        // Harmony 的 Postfix 在 Prefix 拦下原方法时也会执行：主机点地点发起投票时原方法没跑，不能告诉客机"出发了"
        // （之前就是这样：客机直接去了博士那，主机还在店里，投票也没人回）。原方法自己也可能直接返回（地点不可用、已经在路上），
        // 所以只在真的开始出发（IsInTransit）时才通知客机。
        private static void Postfix(AfterhourLocation location, bool __runOriginal)
        {
            if (!__runOriginal || MapUIManager.Instance == null || !MapUIManager.Instance.IsInTransit) return;
            if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostTraveled(location);
        }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.Return))]
    internal static class Out_Return
    {
        private static bool Prefix(MapUIManager __instance)
        {
            if (Gate.BlockWhilePartnerLoads()) return false;
            if (!Gate.Client() && !Gate.Host()) return true;
            // 地上还有东西时原版会弹"东西会留在地上，确定离开吗"：让点回店的人自己先看到并确认，确认后才发起回店投票。
            // 以前确认框弹在执行回店的主机那边，客机发起时主机没注意就一直卡在外面
            // 1.0：垃圾场的暗藏储物箱放在地上但不算"留在地上的东西"（和原版一样用 HasLooseItemsOnGround）
            if (__instance.Current != null && EmporiumEntry.Instance != null && HiddenStashHelper.HasLooseItemsOnGround())
            {
                string body = null;
                try { body = __instance.Current.GetLeaveWarning(); } catch { }
                __instance.CheckItemLeftOnGround(StoreFlow.ProposeReturnConfirmed, body);
                return false;
            }
            StoreFlow.ProposeReturnConfirmed();
            return false;
        }
    }

    [HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.ReturnNow))]
    internal static class Out_ReturnNow
    {
        private static bool Prefix() => !Gate.Client();
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostReturned(); }
    }

    [HarmonyPatch(typeof(CommissaryElement), nameof(CommissaryElement.OnBuyClick))]
    internal static class Out_CommissaryBuy
    {
        private static bool Prefix(CommissaryElement __instance)
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.CommissaryBuy, s: __instance.id); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(ScavHelper), nameof(ScavHelper.ScavengeDumpingGrounds))]
    internal static class Out_Scavenge
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Scavenge); return false; }
            return true;
        }
    }
}
