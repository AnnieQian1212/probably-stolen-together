using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 店铺流程：营业阶段/天数/金钱、开关店、按铃、顾客和对话、议价、结算和换日、出门。
    /// 原则：客机的操作都变成请求，由主机调用游戏自己的方法执行；客机按主机广播的结果更新画面（同样调用游戏自己的显示方法）。
    /// </summary>
    internal static partial class StoreFlow
    {
        public static void Init()
        {
            CoopSession.On(MsgType.Request, m => { if (CoopSession.IsHost) HostDispatch((RequestMsg)m); });
            CoopSession.On(MsgType.Event, m => OnEvent((EventMsg)m));
            CoopSession.On(MsgType.StoreState, m => ClientApplyState((StoreStateMsg)m));
            CoopSession.On(MsgType.Customer, m => ClientApplyCustomer((CustomerMsg)m));
            CoopSession.On(MsgType.CustomerState, m => CustomerState.ClientApply((CustomerStateMsg)m));
            CoopSession.On(MsgType.DialogueLine, m => ClientApplyLine((DialogueLineMsg)m));
            CoopSession.On(MsgType.DialogueControl, m => ClientApplyDialogueControl((DialogueControlMsg)m));
            CoopSession.On(MsgType.DayFlow, m => ClientApplyDayFlow((DayFlowMsg)m));
            InitRecordSync();
            // 游戏给 mod 的事件：出发/回店时黑屏中间"到达/离开"那段的开始和结束
            ModHook.OnAfterhourArriveEarly += _ => ClientTravelApplyBegin();
            ModHook.OnAfterhourArriveLate += _ => ClientTravelApplyEnd();
            ModHook.OnAfterhourLeaveEarly += _ => ClientTravelApplyBegin();
            ModHook.OnAfterhourLeaveLate += _ => ClientTravelApplyEnd();
            CoopSession.RemoteLeft += _ =>
            {
                _negotiationOwner = 0;
                _readyP1 = _readyP2 = false;
                _nightPending = false;
            };
        }

        public static void Update()
        {
            if (CoopWorld.HostActive) { HostBroadcastState(); CustomerState.HostUpdate(_customerSeq); }
            if (CoopWorld.ClientActive) { ClientRefreshTablet(); ClientAimUpdate(); }
            UpdateRecordPanel();
            UpdateWildPanel();
            MachineSync.ClientUiTick();
            // 兜底：到达/离开那段 10 秒还没结束（不该发生），也要恢复，免得客机之后的拖放都不发给主机
            if (_travelApplyHeld && Time.unscaledTime - _travelApplyAt > 10f) ClientTravelApplyEnd();
            if (_mirroringTravel && !_travelApplyHeld && Time.unscaledTime - _mirroringSince > 10f) _mirroringTravel = false;
        }

        // ───── 客机：照着主机出发、回店 ─────
        // 出发和回店的"到达/离开"在黑屏的回调里执行，那时已经不在 Apply 作用域里了：
        // 地点的 Arrive/Leave 会挪物品（例如杰克逊博士那里把后仓的东西摆到柜台），客机会把这些挪动当成自己的拖放发给主机，
        // 主机那边对不上就刷"移动请求无效"。所以这一段也算"应用主机状态"，客机本地照做，最后以主机发来的物品状态为准。
        private static bool _mirroringTravel, _travelApplyHeld;
        private static float _mirroringSince, _travelApplyAt;

        private static void ClientMirrorTravelStarting()
        {
            _mirroringTravel = true;
            _mirroringSince = Time.unscaledTime;
        }

        private static void ClientTravelApplyBegin()
        {
            if (!CoopWorld.ClientActive || !_mirroringTravel || _travelApplyHeld) return;
            _travelApplyHeld = true;
            _travelApplyAt = Time.unscaledTime;
            CoopWorld.EnterApply();
        }

        private static void ClientTravelApplyEnd()
        {
            _mirroringTravel = false;
            if (!_travelApplyHeld) return;
            _travelApplyHeld = false;
            CoopWorld.ExitApply();
        }

        /// <summary>客机刚载入快照：把当前的阶段、顾客、对话都发一遍。</summary>
        public static void OnRemoteWorldReady()
        {
            _lastState = null;
            CustomerState.OnRemoteWorldReady();
            _negotiationOwner = 0;
            _readyP1 = _readyP2 = false;
            HostBroadcastState();
            var current = PlayerStore.Instance.currentClientInstance;
            bool morning = current != null && ReferenceEquals(current, _morningInst);
            if (current != null) SendCustomer(current, present: true, immediate: morning, spriteKeys: morning ? _morningKeys : null);
            // 主机正停在一句台词（或选项）上：补发这一句，以前中途加入、换日载入期间的那句客机看不到
            if (current != null && _lastLine != null) HostSendLine(_lastLine, withChoices: !_lastLineChoicesHidden);
            BroadcastBargainState();
            HostSendCombatState();
        }

        // ═════════════ 1. 营业阶段、天数、金钱 ═════════════

        private static StoreStateMsg _lastState;
        private static float _nextStateSend;

        private static StoreStateMsg CaptureState()
        {
            var s = PlayerStore.Instance;
            var map = MapUIManager.Instance;
            return new StoreStateMsg
            {
                Phase = (byte)s.storeState,
                Day = StoreStation.Instance.dayCounter,
                Cash = s.playerCash,
                FoodStamps = s.commissaryData != null ? s.commissaryData.redeemedCredit : 0,
                VisitsLeft = s.visitLeftTonight,
                Outside = map != null && map.IsOutside,
                LocationId = map != null && map.Current != null ? map.Current.Id : "",
                Queue = s.storeClientManager?.clientStack?.Count ?? 0,
                Flags = (int)CaptureFlags(),
                DealBonus = s.dealMakerBargainBonus,
            };
        }

        private static bool Same(StoreStateMsg a, StoreStateMsg b) =>
            a != null && b != null && a.Phase == b.Phase && a.Day == b.Day && a.Cash == b.Cash && a.FoodStamps == b.FoodStamps
            && a.VisitsLeft == b.VisitsLeft && a.Outside == b.Outside && a.LocationId == b.LocationId && a.Queue == b.Queue && a.Flags == b.Flags
            && a.DealBonus == b.DealBonus;

        /// <summary>客机：主机门外排队的顾客数。</summary>
        public static int RemoteQueue { get; private set; }

        private static void HostBroadcastState()
        {
            float now = Time.unscaledTime;
            if (now < _nextStateSend) return;
            _nextStateSend = now + 0.15f;
            StoreStateMsg s;
            try { s = CaptureState(); } catch { return; }
            if (Same(s, _lastState)) return;
            _lastState = s;
            CoopSession.Send(s, Delivery.Reliable);
        }

        /// <summary>客机正在照着主机关店（EndAndClose）。</summary>
        internal static bool ClientMirroringClose;

        /// <summary>客机刚载入快照：第一条店铺状态里主机如果在外面，客机照着走到同一个地点。</summary>
        private static bool _joinOutsideCheck;

        /// <summary>
        /// 主机在外面时客机加入或重连：快照只还原店里，以前客机停在店里，还能点店门发起出门投票，
        /// 主机同意后会在地点里又打开地图。现在照着主机走到同一个地点（和平时客机跟着出发一样，到达那段算应用主机状态）。
        /// </summary>
        private static void ClientFollowOutsideOnJoin(StoreStateMsg m)
        {
            if (!_joinOutsideCheck) return;
            _joinOutsideCheck = false;
            var map = MapUIManager.Instance;
            if (!m.Outside || map == null || map.IsOutside || map.IsInTransit || string.IsNullOrEmpty(m.LocationId)) return;
            var loc = AfterhourLocation.Get(m.LocationId);
            if (loc == null) { CoopLog.Warn("主机所在的地点在客机上找不到: " + m.LocationId); return; }
            CoopLog.Info("主机在外面（" + m.LocationId + "），客机跟过去");
            try
            {
                ClientMirrorTravelStarting();
                using (CoopWorld.Apply()) map.Travel(loc);
            }
            catch (Exception e) { CoopLog.Warn("客机跟着主机去外面出错: " + e.Message); }
        }

        private static void ClientApplyState(StoreStateMsg m)
        {
            if (!CoopWorld.ClientActive) return;
            var s = PlayerStore.Instance;
            var target = (PlayerStore.StoreState)m.Phase;
            try
            {
                using (CoopWorld.Apply())
                {
                    // 阶段变化时调用游戏自己的开店/关店流程做画面（里面的游戏逻辑在客机上已被关掉）
                    if (s.storeState == PlayerStore.StoreState.MORNING && target == PlayerStore.StoreState.OPEN && StoreShutterButton.Instance != null)
                        StoreShutterButton.Instance.OpenShutter();
                    else if (s.storeState == PlayerStore.StoreState.OPEN && target == PlayerStore.StoreState.CLOSED && StoreShutterButton.Instance != null)
                    {
                        // 关店时顾客说的那句话由主机发来；客机照着关店时不再自己随机一句、也不打断主机发来的那句
                        ClientMirroringClose = true;
                        try { StoreShutterButton.Instance.EndAndClose(); }
                        finally { ClientMirroringClose = false; }
                    }
                    s.storeState = target;
                    StoreStation.Instance.dayCounter = m.Day;
                    s.playerCash = m.Cash;
                    if (s.commissaryData != null) s.commissaryData.redeemedCredit = m.FoodStamps;
                    s.visitLeftTonight = m.VisitsLeft;
                    RemoteQueue = m.Queue;
                    s.dealMakerBargainBonus = m.DealBonus;
                    ClientApplyFlags((StoreFlags)m.Flags);
                }
            }
            catch (Exception e) { CoopLog.Warn("应用店铺状态出错: " + e.Message); }
            ClientFollowOutsideOnJoin(m);
        }

        // ═════════════ 2. 主机：分发客机请求 ═════════════

        private static void HostDispatch(RequestMsg req)
        {
            // 重发快照的请求在客机还没载入完时就会来，不受 HostActive 限制
            if (req.Kind == RequestKind.SnapshotRetry) { Snapshot.HostResend(); return; }
            if (!CoopWorld.HostActive && req.Kind != RequestKind.ReleaseItem) return;
            var touched = ItemSync.TouchedBy(req);
            try
            {
                using (CoopWorld.AsActor(2))
                {
                    switch (req.Kind)
                    {
                        case RequestKind.MoveItem:
                        case RequestKind.StackItem:
                        case RequestKind.GrabItem:
                        case RequestKind.ReleaseItem:
                        case RequestKind.UseOnItem:
                            ItemSync.HostHandleRequest(req); break;
                        case RequestKind.MachineWidget:
                        case RequestKind.ItemToggle:
                        case RequestKind.ChemSelect:
                        case RequestKind.ItemAction:
                            // 机器按钮、开关：期间播的声音也发给客机（按的人是客机）
                            using (MachineSync.CaptureSounds(req.Kind == RequestKind.MachineWidget || req.Kind == RequestKind.ItemToggle))
                                MachineSync.HostHandle(req);
                            break;
                        case RequestKind.AutoPlace:
                            ItemSync.HostHandleRequest(req); break;
                        case RequestKind.PhoneCall:
                        case RequestKind.PhoneAdvance:
                        case RequestKind.PhoneChoice:
                        case RequestKind.PhoneHang:
                        case RequestKind.PhoneBookRefresh:
                            PhoneSync.HostHandle(req); break;
                        case RequestKind.Shutter: HostShutter(2); break;
                        case RequestKind.Bell: HostBell(); break;
                        case RequestKind.Dismiss: HostDismiss(req.A != 0); break;
                        case RequestKind.AppraisalAllow: ItemUse.HostAppraisalAllow(req.S, req.A != 0); break;
                        case RequestKind.CommissaryRedeem: ItemUse.HostCommissaryRedeem(req.A); break;
                        case RequestKind.FillStoreRequest: PlayerMirror.HostFillRequest(req.A); break;
                        case RequestKind.GroupPlace: ItemSync.HostGroupPlace(req); break;
                        case RequestKind.SortInv: ItemSync.HostSort(req); break;
                        case RequestKind.ConfirmAnswer: using (MachineSync.CaptureSounds()) ConfirmRelay.HostAnswer(req); break;
                        case RequestKind.Report: using (CoopWorld.Apply()) StoreSecButton.Instance?.OnClick(); break;
                        case RequestKind.Shotgun: HostShotgun(req.A != 0); break;
                        case RequestKind.ShotgunFire: HostFire(); break;
                        case RequestKind.Confront: HostConfront(req); break;
                        case RequestKind.Scavenge: using (CoopWorld.Apply()) ScavHelper.ScavengeDumpingGrounds(); break;
                        case RequestKind.DialogueAdvance: using (CoopWorld.Apply()) DialogUIManager.Instance?.OnAdvancePressed(); break;
                        case RequestKind.DialogueChoice: using (CoopWorld.Apply()) DialogUIManager.Instance?.SelectChoice(req.A); break;
                        case RequestKind.Negotiation: HostNegotiation(req); break;
                        case RequestKind.Bargain: HostBargain(req); break;
                        case RequestKind.Bedroll: HostProposeSleep(2); break;
                        case RequestKind.EndOfDayReady: HostProposeEndDay(2); break;
                        case RequestKind.EndOfDayService: HostToggleService(req.S, req.A != 0); break;
                        case RequestKind.StoreDoor: HostProposeGoOutside(2); break;
                        case RequestKind.Backpack: HostChooseBackpack(req.A); break;
                        case RequestKind.Travel: HostProposeTravel(2, req.S); break;
                        case RequestKind.ReturnToStore: if (req.A == 1) HostCloseMap(); else HostProposeReturn(2); break;
                        case RequestKind.CommissaryBuy: HostCommissaryBuy(req.S); break;
                        case RequestKind.Feature: WindowSync.HostFeatureRequest(req); break;
                        default: if (!HostDispatchExtras(req)) CoopLog.Warn("未处理的请求: " + req.Kind); break;
                    }
                }
            }
            catch (Exception e)
            {
                CoopLog.Error($"执行 P2 的请求 {req.Kind} 出错: {e}");
            }
            // 执行完客机的请求：涉及的格子、店铺状态、顾客状态、玩家状态当帧就发，不等各自的定时检查
            ItemSync.AfterClientRequest(req, touched);
            _nextStateSend = 0f;
            CustomerState.Poke();
            PlayerMirror.Poke();
        }

        private static void OnEvent(EventMsg m)
        {
            string other = UI.Overlay.Partner();
            switch (m.Kind)
            {
                case EventKind.ChoiceMade:
                    UI.Overlay.Toast(L.T("toast_choice_made", UI.Overlay.Who(m.A), m.S), 3f); break;
                case EventKind.NegotiationClick:
                    UI.Overlay.Toast(L.T("toast_nego_click", UI.Overlay.Who(m.A), m.S), 2.5f); break;
                case EventKind.NegotiationOwner:
                    _negotiationOwner = m.A; break;
                case EventKind.BargainState:
                    ClientApplyBargainState(m.A, m.B); break;
                case EventKind.RequestRejected:
                case EventKind.Toast:
                    UI.Overlay.Toast(L.T(string.IsNullOrEmpty(m.S) ? "toast_request_rejected" : m.S, other), 2.5f); break;
                case EventKind.ChecksumMismatch:
                    Debugging.Checksums.OnRemoteMismatch(m.A, m.B); break;
                case EventKind.GameOver:
                    GameOverSync.ClientShow(m.S); break;
                case EventKind.NotifyText:
                    PlayerMirror.ClientNotify(m.S, m.S2); break;
                case EventKind.ConfirmBudget:
                    CustomerState.ClientShowConfirm(m.A); break;
                case EventKind.ConfirmAsk:
                    ConfirmRelay.ClientShow(m.A, m.S, m.S2); break;
                case EventKind.PlaySound:
                    MachineSync.ClientPlaySounds(m.S); break;
                case EventKind.ScratcherOpen:
                    ItemUse.ClientScratcherOpen(m.A); break;
                case EventKind.NotifyReputation:
                    PlayerMirror.ClientNotifyReputation(m.S, m.A); break;
                case EventKind.Shooting:
                    ClientApplyShooting((ShootOp)m.A, m.B); break;
                case EventKind.SecGuard:
                    ClientApplySecGuard(m.A, m.B, m.S); break;
                default:
                    ClientEventExtras(m); break;
            }
        }

        // ═════════════ 3. 开店、关店、按铃 ═════════════

        private static void HostShutter(int player)
        {
            var s = PlayerStore.Instance;
            var btn = StoreShutterButton.Instance;
            if (btn == null) return;
            if (s.storeState == PlayerStore.StoreState.OPEN)
            {
                // 关店：两人都同意才关。现在按了也关不了（比如店里有不能送走的顾客）就不发起投票，和单人时点了没反应一样
                if (ShutterWouldClose()) HostProposeClose(player);
            }
            else if (ShutterWouldOpen())
            {
                // 开店：也要两人都同意（用户 2026-11-23）
                HostProposeOpen(player);
            }
        }

        /// <summary>和 StoreShutterButton.OnClick 的判断一样：现在点卷帘门会不会开店。</summary>
        internal static bool ShutterWouldOpen()
        {
            var s = PlayerStore.Instance;
            if (s == null || s.storeState != PlayerStore.StoreState.MORNING) return false;
            if (s.lockShutterButtonFlag > 0 || s.isClientBeingArrested || s.isHandlingShootout) return false;
            return s.CanStartDay();
        }

        /// <summary>主机：发起开店投票，通过后按游戏原来的方式开店。</summary>
        internal static void HostProposeOpen(int player)
        {
            Votes.HostPropose(VoteKind.OpenShop, player, "", "", () =>
            {
                var btn = StoreShutterButton.Instance;
                if (btn != null && ShutterWouldOpen()) btn.OnClick();
            });
        }

        /// <summary>
        /// 主机：发起关店投票。门外还有排队的顾客时，原版会弹"确定关店吗"的确认框（只有主机看得到），
        /// 这里改成把提醒写进投票里，通过后直接关店，不再弹确认框。
        /// </summary>
        internal static void HostProposeClose(int player)
        {
            int queued = PlayerStore.Instance?.storeClientManager?.clientStack?.Count ?? 0;
            string note = queued > 0 ? L.T("vote_close_queue", queued) : "";
            Votes.HostPropose(VoteKind.CloseShop, player, "", note, () =>
            {
                var btn = StoreShutterButton.Instance;
                if (btn != null && ShutterWouldClose()) btn.EndAndClose();
            });
        }

        /// <summary>和 StoreShutterButton.OnClick 的判断一样：现在点卷帘门会不会真的关店。</summary>
        internal static bool ShutterWouldClose()
        {
            var s = PlayerStore.Instance;
            if (s == null || s.storeState != PlayerStore.StoreState.OPEN) return false;
            if (s.lockShutterButtonFlag > 0 || s.isClientBeingArrested || s.isHandlingShootout) return false;
            return s.CanEndDay() || s.devMode;
        }

        private static StoreBell _bell;

        private static void HostBell()
        {
            if (_bell == null) _bell = UnityEngine.Object.FindObjectOfType<StoreBell>();
            if (_bell == null) return;
            using (CoopWorld.Apply()) _bell.RingBell();
        }

        // ═════════════ 4. 顾客 ═════════════

        private static int _customerSeq;

        // 早上的特殊访客（黑帮、安全官、杀手、卡特尔、Lou）：游戏在 PlayerStore.SetupWaitingClient 里随机挑人物图，
        // 直接把人摆在窗口前，不走 GetNextClient。记下它挑的图，连同访客一起发给客机（用户 2026-11-23：特殊人物的对话客机看不到）
        internal static bool CapturingMorningSprites;
        internal static readonly List<string> MorningSpriteKeys = new List<string>();

        // 早上的特殊访客：人物图、随从只在走进来那一刻发。客机还在载入时记下来，载入完补发
        private static StoreClientInstance _morningInst;
        private static List<string> _morningKeys;

        internal static void HostMorningVisitor(string id)
        {
            var inst = PlayerStore.Instance?.currentClientInstance;
            if (inst == null) return;
            _morningInst = inst;
            _morningKeys = new List<string>(MorningSpriteKeys);
            CoopLog.Info($"早上的特殊访客 {id}，人物图 {string.Join(",", MorningSpriteKeys)}");
            SendCustomer(inst, present: true, immediate: true, spriteKeys: MorningSpriteKeys);
        }

        internal static void SendCustomer(StoreClientInstance inst, bool present, bool immediate = false, List<string> spriteKeys = null)
        {
            if (!CoopWorld.HostActive) return;
            var msg = new CustomerMsg { Present = present, Seq = ++_customerSeq, Immediate = immediate };
            if (spriteKeys != null) msg.SpriteKeys = new List<string>(spriteKeys);
            if (present && inst != null)
            {
                var c = inst.GetClientBlueprint();
                msg.Identifier = c.identifier ?? "";
                msg.DisplayName = c.displayName ?? "";
                try { msg.SpriteName = c.GetSprite(); } catch { msg.SpriteName = c.spriteName ?? ""; }
                msg.Intent = (int)c.clientIntent;
                msg.BubbleColor = c.bubbleColor ?? "DEFAULT";
                msg.Faction = c.clientFaction ?? "NONE";
                msg.Dismissable = c.dismissable;
                msg.UseBudget = c.useClientBudget;
                msg.Budget = c.GetBudget();
                msg.BuyMod = c.buyPriceModifier;
                msg.SellMod = c.sellPriceModifier;
                msg.IsWanted = c.isWanted;
                msg.IsAug = c.isAug;
                msg.MultiBuyDisabled = c.isMultiBuyDisabled;
                msg.Tags = new List<string>(c.tag ?? new List<string>());
                msg.BuyTags = new List<string>(c.clientBuyingTagList ?? new List<string>());
                msg.BuyIds = new List<string>(c.clientBuyingIdList ?? new List<string>());
                msg.BlackTags = new List<string>(c.clientBlackTagList ?? new List<string>());
                msg.BlackIds = new List<string>(c.clientBlackIdList ?? new List<string>());
                msg.ShootFlags = (int)CaptureShootFlags(c);
            }
            msg.QueueLeft = PlayerStore.Instance.storeClientManager?.clientStack?.Count ?? 0;
            CoopSession.Send(msg, Delivery.Reliable);
        }

        private static void ClientApplyCustomer(CustomerMsg m)
        {
            if (!CoopWorld.ClientActive) return;
            var store = PlayerStore.Instance;
            try
            {
                using (CoopWorld.Apply())
                {
                    if (store.currentClientInstance != null)
                        store.DismissCurrentClient(false, true, true);
                    CustomerState.ClientCustomerSeq = m.Present ? m.Seq : -1;
                    if (!m.Present) return;

                    // "壳"顾客：只有显示和交易平板需要的字段，没有任何回调和对话
                    var shell = new StoreClient
                    {
                        identifier = m.Identifier,
                        displayName = m.DisplayName,
                        spriteName = m.SpriteName,
                        clientIntent = (StoreClient.ClientIntent)m.Intent,
                        bubbleColor = string.IsNullOrEmpty(m.BubbleColor) ? "DEFAULT" : m.BubbleColor,
                        clientFaction = string.IsNullOrEmpty(m.Faction) ? "NONE" : m.Faction,
                        dismissable = m.Dismissable,
                        useClientBudget = m.UseBudget,
                        buyPriceModifier = m.BuyMod,
                        sellPriceModifier = m.SellMod,
                        isWanted = m.IsWanted,
                        isAug = m.IsAug,
                        isMultiBuyDisabled = m.MultiBuyDisabled,
                    };
                    shell.tag.AddRange(m.Tags);
                    shell.clientBuyingTagList.AddRange(m.BuyTags);
                    shell.clientBuyingIdList.AddRange(m.BuyIds);
                    shell.clientBlackTagList.AddRange(m.BlackTags);
                    shell.clientBlackIdList.AddRange(m.BlackIds);
                    if (m.UseBudget) shell.SetClientBudget(m.Budget);
                    shell.useClientBudget = m.UseBudget;
                    ApplyShootFlags(shell, (CustomerShootFlags)m.ShootFlags);
                    shell.mainDialogue = null; // 主对话由主机一句句发过来

                    // 早上的特殊访客：用主机挑的人物图（带随从时访客是中间那张）
                    if (m.SpriteKeys.Count == 3) shell.spriteName = m.SpriteKeys[1];
                    else if (m.SpriteKeys.Count == 1) shell.spriteName = m.SpriteKeys[0];

                    StoreClientMono.Instance.image.sprite = SpriteDict.Instance.ShowClientSprite(shell.GetSprite());
                    NegociationUIManager.Instance.currentNegociatedItem = null;
                    store.currentClientInstance = StoreClientInstance.CreateClientInstance(shell);
                    if (m.Immediate) ClientPlaceMorningVisitor(m);
                    else StoreUIManager.Instance.QueueClientArriveAnimation();
                }
            }
            catch (Exception e) { CoopLog.Warn("显示顾客出错: " + e); }
        }

        /// <summary>和 PlayerStore.SetupWaitingClient 一样把人直接摆在窗口前（不走进来），带随从的话随从也摆上，图用主机挑的。</summary>
        private static void ClientPlaceMorningVisitor(CustomerMsg m)
        {
            var ui = StoreUIManager.Instance;
            if (ui == null) return;
            ui.clientGameObject.SetImmediatlyArrive();
            if (m.SpriteKeys.Count == 3)
            {
                ui.secGameObject.SetImmediatlyArrive();
                ui.secGameObject2.SetImmediatlyArrive();
                if (!string.IsNullOrEmpty(m.SpriteKeys[0])) ui.secGameObject.image.sprite = SpriteDict.Instance.ShowClientSprite(m.SpriteKeys[0]);
                if (!string.IsNullOrEmpty(m.SpriteKeys[2])) ui.secGameObject2.image.sprite = SpriteDict.Instance.ShowClientSprite(m.SpriteKeys[2]);
            }
        }

        // ═════════════ 5. 对话 ═════════════

        private static int _lineId;
        private static readonly System.Reflection.MethodInfo IsAnyBubbleTypingMethod = AccessTools.Method(typeof(DialogUIManager), "IsAnyBubbleTyping");

        // 最近一句台词：客机载入期间、中途加入时补发
        private static Dialogue _lastLine;
        private static bool _lastLineChoicesHidden;

        internal static void HostSendLine(Dialogue d, bool withChoices = true)
        {
            if (d == null) return;
            if (withChoices) { _lastLine = d; _lastLineChoicesHidden = false; }
            if (!CoopWorld.HostActive) return;
            var msg = new DialogueLineMsg { LineId = ++_lineId, Title = d.title ?? "", Text = d.plainText ?? "" };
            try
            {
                if (withChoices && d.choices != null)
                    foreach (var c in d.choices)
                    {
                        msg.Choices.Add(c.Item2?.plainText ?? "");
                        msg.ChoiceEnabled.Add(true);
                    }
            }
            catch { }
            CoopSession.Send(msg, Delivery.Reliable);
        }

        internal static void HostSendDialogueOp(DialogueOp op)
        {
            if (op == DialogueOp.End) { _lastLine = null; _morningInst = null; }
            else if (op == DialogueOp.HideChoices) _lastLineChoicesHidden = true;
            if (CoopWorld.HostActive) CoopSession.Send(new DialogueControlMsg { Op = op, LineId = _lineId }, Delivery.Reliable);
        }

        private static void ClientApplyLine(DialogueLineMsg m)
        {
            if (!CoopWorld.ClientActive || DialogUIManager.Instance == null) return;
            if (_aimSwitchPending) { _aimSwitchLine = m; _aimSwitchLineFrame = Time.frameCount; }
            var d = new Dialogue { title = m.Title, plainText = m.Text, priority = 100 };
            if (m.Choices.Count > 0)
            {
                d.choices = new List<(GameItem, Dialogue, Action)>();
                foreach (var text in m.Choices) d.choices.Add((null, new Dialogue { plainText = text }, null));
            }
            try
            {
                using (CoopWorld.Apply()) DialogUIManager.Instance.StartDialogue(d, forcedStart: true);
            }
            catch (Exception e) { CoopLog.Warn("显示对话出错: " + e.Message); }
        }

        private static void ClientApplyDialogueControl(DialogueControlMsg m)
        {
            if (!CoopWorld.ClientActive || DialogUIManager.Instance == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch (m.Op)
                    {
                        case DialogueOp.FinishTyping:
                            // 只把正在打字的句子显示完整，不推进到下一句（下一句由主机发）
                            if (IsAnyBubbleTypingMethod != null && (bool)IsAnyBubbleTypingMethod.Invoke(DialogUIManager.Instance, null))
                                DialogUIManager.Instance.OnAdvancePressed();
                            break;
                        case DialogueOp.End:
                            DialogUIManager.Instance.EndConversation();
                            break;
                        case DialogueOp.HideChoices:
                            DialogUIManager.Instance.HideChoiceBubble();
                            break;
                    }
                }
            }
            catch (Exception e) { CoopLog.Warn("推进对话出错: " + e.Message); }
        }

        internal static void HostChoiceMade(int player, string text)
        {
            if (!CoopSession.IsConnected) return;
            if (player == 1) CoopWorld.SendEvent(EventKind.ChoiceMade, a: 1, s: text);
            else UI.Overlay.Toast(L.T("toast_choice_made", UI.Overlay.Who(2), text), 3f);
        }

        // ═════════════ 6. 议价 ═════════════

        public enum NegotiationButton
        {
            SellAll = 1, BuyAll = 2, Wholesale = 3, OfferAccept = 4, ConfirmYes = 5, ConfirmNo = 6, PrevOffer = 7, NextOffer = 8, Row = 9,
            // 1.0：货太多时柜台分页的左右箭头、枪匠订单"以货抵酬"的"拿走物品"、阵营订单的"给 25% 折扣"开关
            StockPrev = 10, StockNext = 11, RewardTake = 12, FactionDeal = 13,
        }

        private static int _negotiationOwner; // 0 = 无人
        public static int NegotiationOwner => _negotiationOwner;

        private static readonly System.Reflection.MethodInfo RowClickMethod = AccessTools.Method(typeof(NegociationUIManager), "OnRowClick");
        private static readonly System.Reflection.MethodInfo BargainButtonMethod = AccessTools.Method(typeof(BargainUIManager), "OnBargainButton");

        /// <summary>按下交易平板或议价按钮前的归属检查。返回 false = 不归你，拦下。</summary>
        internal static bool CheckNegotiationOwner(int player)
        {
            if (!CoopSession.IsConnected) return true;
            if (_negotiationOwner != 0 && _negotiationOwner != player)
            {
                if (player == CoopWorld.LocalPlayer)
                    UI.Overlay.Toast(L.T("toast_nego_owned", UI.Overlay.Who(_negotiationOwner)), 2.5f);
                return false;
            }
            if (_negotiationOwner == 0 && CoopSession.IsHost) SetNegotiationOwner(player);
            return true;
        }

        internal static void SetNegotiationOwner(int player)
        {
            if (_negotiationOwner == player) return;
            _negotiationOwner = player;
            if (CoopSession.IsHost && CoopSession.IsConnected) CoopWorld.SendEvent(EventKind.NegotiationOwner, a: player);
        }

        /// <summary>主机：一轮议价结束（成交、谈崩、顾客离开）。</summary>
        internal static void HostNegotiationRoundOver()
        {
            SetNegotiationOwner(0);
            CustomerState.HostClearConfirm();
        }

        /// <summary>主机：当前顾客的消息序号（客机用它确认状态、确认框是不是这位顾客的）。</summary>
        internal static int CurrentCustomerSeq => _customerSeq;

        internal static void HostAnnounceClick(int player, string label)
        {
            HostAnnounce(player, label);
            BroadcastBargainState();
        }

        /// <summary>主机：告诉另一个人"P1/P2：做了什么"（P1 的操作发给客机显示，P2 的操作在主机上显示）。</summary>
        internal static void HostAnnounce(int player, string label)
        {
            if (!CoopSession.IsConnected) return;
            if (player == 1) CoopWorld.SendEvent(EventKind.NegotiationClick, a: 1, s: label);
            else UI.Overlay.Toast(L.T("toast_nego_click", UI.Overlay.Who(2), label), 2.5f);
        }

        internal static string ButtonLabel(NegotiationButton b, string extra = "")
        {
            switch (b)
            {
                case NegotiationButton.SellAll: return L.T("nego_sell");
                case NegotiationButton.BuyAll: return L.T("nego_buy");
                case NegotiationButton.Wholesale: return L.T("nego_wholesale");
                case NegotiationButton.OfferAccept: return L.T("nego_accept");
                case NegotiationButton.ConfirmYes: return L.T("nego_confirm_yes");
                case NegotiationButton.ConfirmNo: return L.T("nego_confirm_no");
                case NegotiationButton.PrevOffer:
                case NegotiationButton.NextOffer: return L.T("nego_switch_offer");
                case NegotiationButton.Row: return L.T("nego_pick_item", extra);
                case NegotiationButton.StockPrev:
                case NegotiationButton.StockNext: return L.T("nego_stock_page");
                case NegotiationButton.RewardTake: return L.T("nego_reward_take");
                case NegotiationButton.FactionDeal: return L.T("nego_faction_deal");
                default: return b.ToString();
            }
        }

        /// <summary>这个按钮算不算"开始这一轮议价"（之后对方就不能按交易按钮了）。只在列表里选物品不算。</summary>
        /// 柜台翻页只是看下一批货（由主机翻，两边柜台一样），也不算。
        internal static bool ClaimsNegotiation(NegotiationButton b) =>
            b != NegotiationButton.Row && b != NegotiationButton.ConfirmNo && b != NegotiationButton.StockPrev && b != NegotiationButton.StockNext;

        private static readonly AccessTools.FieldRef<NegociationUIManager, GameItem> SelectedItem = AccessTools.FieldRefAccess<NegociationUIManager, GameItem>("selectedItem");

        /// <summary>客机：交易平板上自己选中的那一行（每个人自己的，只在按"买"时告诉主机）。</summary>
        internal static int ClientSelectedItemId()
        {
            try { var it = SelectedItem(NegociationUIManager.Instance); return it != null ? it.uniqueId : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 主机：客机按的按钮现在还有没有用。以前无效的点击（生意已经做完、钱不够、顾客已经不是这种交易）也先占走这一轮，
        /// 主机自己反而按不了；批发的处理函数不查钱够不够，会把现金扣成负数；过期的翻页点击会在柜台上再刷出一组报价物品。
        /// </summary>
        private static bool HostButtonValid(NegotiationButton b)
        {
            var store = PlayerStore.Instance;
            var c = store?.currentClientInstance?.GetClientBlueprint();
            if (c == null || InspectionUIManager.IsConfrontLocked()) return false;
            if (b == NegotiationButton.ConfirmNo) return true;
            if (c.isBusinessComplete) return false;
            switch (b)
            {
                case NegotiationButton.Wholesale:
                    return c.isOfferWholesale && store.playerCash >= store.GetWholesalePrice();
                case NegotiationButton.OfferAccept:
                    return c.clientIntent == StoreClient.ClientIntent.BARTER || c.clientIntent == StoreClient.ClientIntent.INFORMATION_DEALER
                        || c.clientIntent == StoreClient.ClientIntent.GUNSMITH;
                case NegotiationButton.ConfirmYes:
                    return CustomerState.HostHasPendingConfirm(2, _customerSeq);
                case NegotiationButton.PrevOffer:
                case NegotiationButton.NextOffer:
                    return c.clientIntent == StoreClient.ClientIntent.BARTER && c.barterOffer != null && c.barterOffer.OfferSetCount() > 1 && c.isIntroduced;
                case NegotiationButton.StockPrev:
                case NegotiationButton.StockNext:
                    return StockPageHelper.GetPageCount(c) > 1;
                case NegotiationButton.RewardTake:
                    return c.clientIntent == StoreClient.ClientIntent.GUNSMITH && c.gunOrderData != null && c.gunOrderData.isRewardPickOpen;
                case NegotiationButton.FactionDeal:
                    return c.clientIntent == StoreClient.ClientIntent.GUNSMITH && c.gunOrderData != null && c.gunOrderData.IsFactionOrder();
            }
            return true;
        }

        private static void HostNegotiation(RequestMsg req)
        {
            var button = (NegotiationButton)req.A;
            if (!HostButtonValid(button)) { CoopLog.Info($"P2 的交易按钮 {button} 现在无效，忽略"); return; }
            if (ClaimsNegotiation(button) && !CheckNegotiationOwner(2)) { CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_nego_owned_short"); return; }
            var n = NegociationUIManager.Instance;
            if (n == null) return;
            if (button == NegotiationButton.ConfirmNo) { CustomerState.HostClearConfirm(); return; }
            if (button == NegotiationButton.ConfirmYes) CustomerState.HostClearConfirm();
            string extra = "";
            using (CoopWorld.Apply())
            {
                switch (button)
                {
                    case NegotiationButton.SellAll: n.OnSellAllClick(); break;
                    case NegotiationButton.BuyAll:
                        {
                            // 限购一件的顾客：买的是客机自己选中的那件（以前用的是主机的选中）
                            GameItem pick = req.B != 0 ? CoopWorld.FindItem(req.B) : null;
                            var back = EmporiumEntry.Instance?.backInvinvElement?.childItems;
                            if (pick != null && (back == null || !back.Contains(pick) || GeneralHelper.IsItemOwned(pick))) { CoopLog.Info("P2 选中的物品不在柜台上，不买"); break; }
                            GameItem old = SelectedItem(n);
                            if (pick != null) SelectedItem(n) = pick;
                            try { n.OnBuyAllClick(); }
                            finally { if (pick != null) SelectedItem(n) = old; }
                            break;
                        }
                    case NegotiationButton.Wholesale: n.OnWholesaleClick(); break;
                    case NegotiationButton.OfferAccept: n.OnOfferAcceptClick(); break;
                    case NegotiationButton.ConfirmYes: n.OnConfirmPanelYes(); break;
                    case NegotiationButton.ConfirmNo: n.OnConfirmPanelNo(); break;
                    case NegotiationButton.PrevOffer: n.OnLeftArrowButtonClick(); break;
                    case NegotiationButton.NextOffer: n.OnRightArrowButtonClick(); break;
                    case NegotiationButton.StockPrev: n.OnStockPagePrevClick(); break;
                    case NegotiationButton.StockNext: n.OnStockPageNextClick(); break;
                    case NegotiationButton.RewardTake: n.OnRewardTakeClick(); break;
                    case NegotiationButton.FactionDeal: n.OnFactionDealToggleClick(); break;
                    case NegotiationButton.Row:
                        var item = CoopWorld.FindItem(req.B);
                        if (item != null) { extra = item.GetDisplayName(); RowClickMethod?.Invoke(n, new object[] { item }); }
                        break;
                }
            }
            HostAnnounceClick(2, ButtonLabel(button, extra));
        }

        private static void HostBargain(RequestMsg req)
        {
            if (!CheckNegotiationOwner(2)) { CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_nego_owned_short"); return; }
            var b = BargainUIManager.Instance;
            if (b == null || BargainButtonMethod == null) return;
            var type = (BargainType)req.A;
            using (CoopWorld.Apply()) BargainButtonMethod.Invoke(b, new object[] { type, req.B });
            HostAnnounceClick(2, BargainLabel(type, req.B));
        }

        /// <summary>
        /// 议价提示里的那一段，例如"出售（提供折扣10%）"（用户 2026-11-23 定的格式）。
        /// 游戏议价面板的标题是"出售：提供折扣"这种"分类：方式"的写法，按冒号拆开；没有冒号的（勒索、威胁）写成"勒索（20%）"。
        /// </summary>
        internal static string BargainLabel(BargainType type, int percent)
        {
            string title = BargainName(type);
            int cut = title.IndexOf('：');
            if (cut < 0) cut = title.IndexOf(':');
            if (cut > 0 && cut < title.Length - 1)
                return L.T("nego_bargain", title.Substring(0, cut).Trim(), title.Substring(cut + 1).Trim(), percent);
            return L.T("nego_bargain_plain", title, percent);
        }

        /// <summary>议价方式用游戏自己的名字（和议价面板上的标题一样），不用代码里的英文名。</summary>
        internal static string BargainName(BargainType type)
        {
            string key;
            switch (type)
            {
                case BargainType.Discount: key = "bargain_ui_offer_discount"; break;
                case BargainType.Markup: key = "bargain_ui_add_markup"; break;
                case BargainType.BuyingMarkup: key = "bargain_ui_offer_markup"; break;
                case BargainType.BuyingDiscount: key = "bargain_ui_demand_discount"; break;
                case BargainType.Blackmail: key = "bargain_ui_blackmail"; break;
                default: key = "bargain_ui_threathen"; break;
            }
            try
            {
                string s = LocHelper.GetLocalizedUI(key);
                if (!string.IsNullOrEmpty(s) && s != key) return s;
            }
            catch { }
            return type.ToString();
        }

        // 议价按钮"用过没有"的状态在 BargainUIManager 的私有字段里，客机要照着设置才能和主机一样变灰。
        // 每个字段用 AccessTools.Field(typeof(...), "写死的名字") 取：游戏的扫描器要求反射目标能静态确定，
        // 而且不接受 FieldRefAccess<T, bool> 这种以系统类型为泛型参数的写法。
        private static readonly System.Reflection.FieldInfo[] BargainFlagFields =
        {
            AccessTools.Field(typeof(BargainUIManager), "discountOffered"),
            AccessTools.Field(typeof(BargainUIManager), "markupOffered"),
            AccessTools.Field(typeof(BargainUIManager), "markupApplied"),
            AccessTools.Field(typeof(BargainUIManager), "blackmailOffered"),
            AccessTools.Field(typeof(BargainUIManager), "blackmailApplied"),
            AccessTools.Field(typeof(BargainUIManager), "buyingMarkupOffered"),
            AccessTools.Field(typeof(BargainUIManager), "buyingDiscountOffered"),
            AccessTools.Field(typeof(BargainUIManager), "buyingDiscountApplied"),
            AccessTools.Field(typeof(BargainUIManager), "threatenOffered"),
            AccessTools.Field(typeof(BargainUIManager), "threatenApplied"),
        };
        private static readonly System.Reflection.FieldInfo[] BargainPercentFields =
        {
            AccessTools.Field(typeof(BargainUIManager), "discountPercent"),
            AccessTools.Field(typeof(BargainUIManager), "markupPercent"),
            AccessTools.Field(typeof(BargainUIManager), "buyingMarkupPercent"),
            AccessTools.Field(typeof(BargainUIManager), "buyingDiscountPercent"),
        };
        private static readonly System.Reflection.FieldInfo BargainTrackedClientField = AccessTools.Field(typeof(BargainUIManager), "trackedClient");

        /// <summary>本机的议价按钮状态（用过哪些、百分比），用来比较两边是否一致。</summary>
        internal static string BargainStateText()
        {
            var b = BargainUIManager.Instance;
            if (b == null) return "none";
            int mask = 0;
            for (int i = 0; i < BargainFlagFields.Length; i++) if (BargainFlagFields[i] != null && (bool)BargainFlagFields[i].GetValue(b)) mask |= 1 << i;
            var pct = new StringBuilder();
            for (int i = 0; i < BargainPercentFields.Length; i++) pct.Append(BargainPercentFields[i] != null ? (int)BargainPercentFields[i].GetValue(b) : -1).Append(',');
            return $"mask={mask} pct={pct}";
        }

#if COOP_DEV
        /// <summary>自动测试：和点议价按钮一样（客机上会被拦成请求）。</summary>
        internal static void TestPressBargain(BargainType type, int percent) => BargainButtonMethod.Invoke(BargainUIManager.Instance, new object[] { type, percent });
#endif

        internal static void BroadcastBargainState()
        {
            if (!CoopWorld.HostActive || BargainUIManager.Instance == null) return;
            try
            {
                var b = BargainUIManager.Instance;
                int mask = 0;
                for (int i = 0; i < BargainFlagFields.Length; i++) if ((bool)BargainFlagFields[i].GetValue(b)) mask |= 1 << i;
                int pct = 0;
                for (int i = 0; i < BargainPercentFields.Length; i++) pct |= (Mathf.Clamp((int)BargainPercentFields[i].GetValue(b), 0, 255) & 0xFF) << (i * 8);
                CoopWorld.SendEvent(EventKind.BargainState, a: mask, b: pct);
            }
            catch (Exception e) { CoopLog.Warn("读取议价状态失败: " + e.Message); }
        }

        private static void ClientApplyBargainState(int mask, int pct)
        {
            if (!CoopWorld.ClientActive || BargainUIManager.Instance == null) return;
            try
            {
                var b = BargainUIManager.Instance;
                // 标记成"正在跟踪当前顾客"，免得它刷新时把我们写入的状态当成换了顾客而清掉
                BargainTrackedClientField.SetValue(b, PlayerStore.Instance.currentClientInstance?.GetClientBlueprint());
                for (int i = 0; i < BargainFlagFields.Length; i++) BargainFlagFields[i].SetValue(b, (mask & (1 << i)) != 0);
                for (int i = 0; i < BargainPercentFields.Length; i++) BargainPercentFields[i].SetValue(b, (pct >> (i * 8)) & 0xFF);
                using (CoopWorld.Apply()) b.RefreshUI();
            }
            catch (Exception e) { CoopLog.Warn("应用议价状态失败: " + e.Message); }
        }

        // 客机：物品状态变了以后刷新一下交易平板的价格和列表
        private static float _nextTabletRefresh;
        private static bool _tabletDirty;
        internal static void MarkTabletDirty() => _tabletDirty = true;

        private static void ClientRefreshTablet()
        {
            if (!_tabletDirty || Time.unscaledTime < _nextTabletRefresh) return;
            _tabletDirty = false;
            _nextTabletRefresh = Time.unscaledTime + 0.1f;
            try { using (CoopWorld.Apply()) NegociationUIManager.Instance?.RefreshUI(); }
            catch { }
        }

        // ═════════════ 7. 结算平板、换日 ═════════════

        private static bool _readyP1, _readyP2, _nightPending;
        public static bool ReadyP1 => _readyP1;
        public static bool ReadyP2 => _readyP2;

        private static StoreBedroll _bedroll;

        /// <summary>现在点床铺（店里，关店后）或在外面点"睡觉"会不会真的去睡。</summary>
        internal static bool CanSleepNow()
        {
            var map = MapUIManager.Instance;
            if (map != null && map.IsOutside) return true;
            return PlayerStore.Instance != null && PlayerStore.Instance.storeState == PlayerStore.StoreState.CLOSED;
        }

        /// <summary>主机：发起睡觉投票（用户 2026-11-23），通过后打开结算平板，之后两人照常各自"准备"。</summary>
        internal static void HostProposeSleep(int player)
        {
            if (!CanSleepNow()) return;
            Votes.HostPropose(VoteKind.Sleep, player, "", "", HostBedroll);
        }

        private static void HostBedroll()
        {
            using (CoopWorld.Apply())
            {
                var map = MapUIManager.Instance;
                if (map != null && map.IsOutside) { map.Sleep(); return; }
                if (_bedroll == null) _bedroll = UnityEngine.Object.FindObjectOfType<StoreBedroll>();
                _bedroll?.OnClick();
            }
        }

        internal static void HostEndOfDayOpened()
        {
            _readyP1 = _readyP2 = false;
            if (CoopWorld.HostActive) CoopSession.Send(BuildDayFlow(DayFlowOp.EndOfDayOpen), Delivery.Reliable);
        }

        internal static void HostEndOfDayClosed()
        {
            _readyP1 = _readyP2 = false;
            if (CoopWorld.HostActive && !_nightPending) CoopSession.Send(BuildDayFlow(DayFlowOp.EndOfDayClose), Delivery.Reliable);
        }

        private static DayFlowMsg BuildDayFlow(DayFlowOp op)
        {
            var msg = new DayFlowMsg { Op = op, ReadyP1 = _readyP1, ReadyP2 = _readyP2 };
            try
            {
                foreach (var s in PlayerStore.Instance.storeService)
                {
                    if (s == null) continue;
                    if (s.isUsing) msg.Options.Add(s.id);
                    // 价格、冷却、是否解锁：有的价格（例如保险）是白天在主机上算的，客机自己算不出一样的数
                    msg.OptionLabels.Add($"{s.id}|{s.cost}|{s.currentCooldown}|{(s.unlocked ? 1 : 0)}");
                }
            }
            catch { }
            return msg;
        }

        /// <summary>客机：用主机发来的服务价格、冷却、解锁状态覆盖本地的。</summary>
        private static void ApplyServiceDetails(List<string> details)
        {
            var list = PlayerStore.Instance?.storeService;
            if (list == null || details == null) return;
            foreach (var d in details)
            {
                var p = d.Split('|');
                if (p.Length < 4) continue;
                var svc = list.FirstOrDefault(s => s != null && s.id == p[0]);
                if (svc == null) continue;
                if (int.TryParse(p[1], out int cost)) svc.cost = cost;
                if (int.TryParse(p[2], out int cd)) svc.currentCooldown = cd;
                svc.unlocked = p[3] == "1";
            }
        }

        /// <summary>本机的服务列表（id、价格、冷却、是否勾选），自动测试用来比较两边。</summary>
        internal static string ServicesText()
        {
            try
            {
                return string.Join(" ", PlayerStore.Instance.storeService.Where(s => s != null && s.unlocked)
                    .Select(s => $"{s.id}:{s.cost}/{s.currentCooldown}/{(s.isUsing ? 1 : 0)}"));
            }
            catch (Exception e) { return "出错 " + e.Message; }
        }

        /// <summary>
        /// 主机：某一方在结算平板上点了"结束这一天"。发起投票，投票里带上勾选的服务（id）和总价，对方同意后执行原版换日。
        /// 投票期间又改了服务、或者关了平板，通过时就不执行（服务以投票时看到的为准）。
        /// </summary>
        internal static void HostProposeEndDay(int player)
        {
            var ui = EndOfDayUIManager.Instance;
            if (ui == null || !ui.IsOpen) return;
            string sig = ServiceSignature();
            Votes.HostPropose(VoteKind.EndDay, player, sig, "", () => HostRunNight(sig));
        }

        private static void HostRunNight(string sig)
        {
            var ui = EndOfDayUIManager.Instance;
            if (ui == null || !ui.IsOpen) return;
            if (ServiceSignature() != sig)
            {
                CoopLog.Info("投票期间服务改了，不换日");
                UI.Overlay.Toast(L.T("toast_services_changed"), 3f);
                if (CoopSession.IsConnected) CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_services_changed");
                return;
            }
            _readyP1 = _readyP2 = false;
            _nightPending = CoopSession.IsConnected;
            if (CoopSession.IsConnected) CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.NightStarted }, Delivery.Reliable);
            // 夜间结算加存档加生成快照，存档大时主线程会卡几十秒：先告诉客机别按超时断开
            CoopSession.NotifyBusy(180);
            using (CoopWorld.Apply()) ui.OnEndDayButtonClick();
        }

        /// <summary>勾选的服务和总价："POWER_SERVICE,JANITORIAL_SERVICE|120"。</summary>
        private static string ServiceSignature()
        {
            try
            {
                var used = PlayerStore.Instance.storeService.Where(s => s != null && s.unlocked && s.isUsing).ToList();
                return string.Join(",", used.Select(s => s.id)) + "|" + used.Sum(s => s.cost);
            }
            catch { return "|0"; }
        }

        /// <summary>投票窗口第二行：用本机语言的服务名，例如"服务：电力、保洁（共 120）"；没勾服务返回空。</summary>
        internal static string EndDayServicesText(string sig)
        {
            if (string.IsNullOrEmpty(sig)) return "";
            var parts = sig.Split('|');
            var ids = parts[0].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (ids.Length == 0) return "";
            var names = ids.Select(id =>
            {
                var s = PlayerStore.Instance?.storeService?.FirstOrDefault(x => x != null && x.id == id);
                return s != null && !string.IsNullOrEmpty(s.displayName) ? s.displayName : id;
            });
            return L.T("vote_end_day_services", string.Join(L.T("list_sep"), names), parts.Length > 1 ? parts[1] : "0");
        }

        private static readonly System.Reflection.MethodInfo OnToggledMethod = AccessTools.Method(typeof(EndOfDayUIManager), "OnToggled");

        private static void HostToggleService(string id, bool on)
        {
            var svc = PlayerStore.Instance.storeService?.FirstOrDefault(s => s != null && s.id == id);
            if (svc == null || OnToggledMethod == null) return;
            using (CoopWorld.Apply()) OnToggledMethod.Invoke(EndOfDayUIManager.Instance, new object[] { svc, on });
            HostServicesChanged();
        }

        internal static void HostServicesChanged()
        {
            // 把勾选变化发给客机（DayFlowOp.ReadyState 现在只用来刷新服务）
            if (CoopWorld.HostActive) CoopSession.Send(BuildDayFlow(DayFlowOp.ReadyState), Delivery.Reliable);
        }

        /// <summary>主机：夜间结算后的自动存档完成 → 把新的一天整店发给客机。</summary>
        /// <summary>主机：两边状态不一致，把店铺状态重发一遍（不一致的是顾客时连顾客一起）。</summary>
        internal static void HostResyncState(bool customer)
        {
            _lastState = null;
            HostBroadcastState();
            var current = PlayerStore.Instance?.currentClientInstance;
            if (customer && current != null) SendCustomer(current, present: true);
            CustomerState.OnRemoteWorldReady();
        }

        /// <summary>主机：出了结局（不会再存档、换日），清掉"等着把新的一天发给客机"。</summary>
        internal static void ClearNightPending() => _nightPending = false;

        internal static void OnHostSaved()
        {
            if (!_nightPending) return;
            _nightPending = false;
            CoopRunner.After(0.5f, () => Snapshot.SendToClient(SnapshotReason.NewDay));
        }

        private static readonly List<GameItem> _backpackOptions = new List<GameItem>();

        private static void ClientApplyDayFlow(DayFlowMsg m)
        {
            if (!CoopWorld.ClientActive) return;
            _readyP1 = m.ReadyP1;
            _readyP2 = m.ReadyP2;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch (m.Op)
                    {
                        case DayFlowOp.EndOfDayOpen:
                            ApplyServiceDetails(m.OptionLabels);
                            ApplyServices(m.Options);
                            EndOfDayUIManager.Instance?.OpenUI();
                            break;
                        case DayFlowOp.ReadyState:
                            ApplyServiceDetails(m.OptionLabels);
                            ApplyServices(m.Options);
                            if (EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen) EndOfDayUIManager.Instance.InitUI();
                            break;
                        case DayFlowOp.EndOfDayClose:
                            if (EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen) EndOfDayUIManager.Instance.CloseUI();
                            break;
                        case DayFlowOp.NightStarted:
                            if (EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen) EndOfDayUIManager.Instance.CloseUI(false);
                            UI.Overlay.Toast(L.T("toast_night_running", UI.Overlay.Who(1)), 6f);
                            break;
                        case DayFlowOp.BackpackChoose:
                            ClientShowBackpackChoice();
                            break;
                        case DayFlowOp.BackpackCancel:
                            ClientHideBackpackChoice();
                            break;
                        case DayFlowOp.MapOpen:
                            ClientHideBackpackChoice();
                            if (!string.IsNullOrEmpty(m.S)) UI.Overlay.Toast(L.T("toast_backpack_chosen", UI.Overlay.Partner(), m.S), 3f);
                            MapUIManager.Instance?.OpenUI();
                            break;
                        case DayFlowOp.MapClose:
                            ClientHideBackpackChoice();
                            // 已经在外面或者正在出发：不是"回店"，不要照做（照做会把藏起来的店铺窗口又显示出来）
                            var mapNow = MapUIManager.Instance;
                            if (mapNow != null && !mapNow.IsOutside && !mapNow.IsInTransit) mapNow.CloseUI();
                            break;
                        case DayFlowOp.Traveled:
                            var loc = AfterhourLocation.Get(m.S);
                            if (loc != null)
                            {
                                ClientMirrorTravelStarting();
                                MapUIManager.Instance?.Travel(loc);
                            }
                            break;
                        case DayFlowOp.Returned:
                            ClientMirrorTravelStarting();
                            MapUIManager.Instance?.ReturnNow();
                            break;
                    }
                }
            }
            catch (Exception e) { CoopLog.Warn($"应用一天的流程 {m.Op} 出错: {e.Message}"); }
        }

        private static void ApplyServices(List<string> usingIds)
        {
            try
            {
                foreach (var s in PlayerStore.Instance.storeService)
                    if (s != null) s.isUsing = usingIds.Contains(s.id);
            }
            catch { }
        }

        // ═════════════ 8. 出门 ═════════════

        private static bool _choosingBackpack;

        private static void HostDismiss(bool callNext)
        {
            var s = PlayerStore.Instance;
            if (s == null || !s.IsClientPresent() || !(s.IsClientDimissable() || s.devMode) || s.lockNextBellFlag > 0) return;
            using (CoopWorld.Apply()) s.TryPlayerDismissCurrentClient(callNext);
        }

        internal static void HostProposeGoOutside(int player)
        {
            // 已经在外面（或者正在路上）时不能再"出门"：以前客机中途加入后停在店里，点店门会让在地点里的主机又打开地图
            var map = MapUIManager.Instance;
            if (map != null && (map.IsOutside || map.IsInTransit))
            {
                if (player == 2) CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_cannot_now");
                return;
            }
            // 发起的人已经看过"后仓还有东西"的确认框了，投票通过后直接弹出选背包
            Votes.HostPropose(VoteKind.GoOutside, player, "", "", () => StoreResponse.ShowAfterhourResponse());
        }

        /// <summary>主机：选背包的界面弹出来了（游戏自己的选择框），同时让客机也能选，谁先选算谁的。</summary>
        internal static void HostBackpackChoiceShown()
        {
            _choosingBackpack = true;
            if (!CoopWorld.HostActive) return;
            var msg = new DayFlowMsg { Op = DayFlowOp.BackpackChoose };
            msg.Options.Add("0");
            msg.OptionLabels.Add(L.T("backpack_none"));
            _backpackOptions.Clear();
            try
            {
                foreach (var bp in EmporiumEntry.Instance.GetAllOwnedItemsByTag("BACKPACK_TAG"))
                {
                    _backpackOptions.Add(bp);
                    msg.Options.Add(bp.uniqueId.ToString());
                    msg.OptionLabels.Add(bp.GetDisplayName());
                }
            }
            catch (Exception e) { CoopLog.Warn("列出背包失败: " + e.Message); }
            CoopSession.Send(msg, Delivery.Reliable);
        }

        private static void HostChooseBackpack(int itemId)
        {
            if (!_choosingBackpack) return; // 主机已经先选了
            _choosingBackpack = false;
            var e = EmporiumEntry.Instance;
            var bp = itemId == 0 ? null : _backpackOptions.FirstOrDefault(b => b.uniqueId == itemId);
            if (StoreClientData.IsButcherHunting() && (bp == null || !GunHelper.HasGunInside(bp)))
            {
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_backpack_need_gun");
                _choosingBackpack = true;
                return;
            }
            e.selectedBackpack = bp;
            e.HideResponseWindow();
            using (CoopWorld.Apply()) MapUIManager.Instance.OpenUI();
        }

        /// <summary>
        /// 主机的选背包窗口关上了（选了背包，或者没选直接关掉）。没选就关掉时以前客机的窗口还开着，
        /// 之后客机随时选一个，主机就会打开地图（哪怕已经在睡觉的流程里）。现在一起关、不再接受客机的选择。
        /// </summary>
        internal static void HostResponseWindowHidden()
        {
            if (!_choosingBackpack) return;
            _choosingBackpack = false;
            if (CoopWorld.HostActive) CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.BackpackCancel }, Delivery.Reliable);
        }

        internal static void HostMapOpened()
        {
            _choosingBackpack = false;
            if (!CoopWorld.HostActive) return;
            string bpName = "";
            try { bpName = EmporiumEntry.Instance.selectedBackpack != null ? EmporiumEntry.Instance.selectedBackpack.GetDisplayName() : L.T("backpack_none"); } catch { }
            CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.MapOpen, S = bpName }, Delivery.Reliable);
        }

        internal static void HostMapClosed()
        {
            if (CoopWorld.HostActive) CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.MapClose }, Delivery.Reliable);
        }

        private static void HostCloseMap()
        {
            var map = MapUIManager.Instance;
            // 已经出发或在外面时客机发来的"关地图"不算回店（关地图会把店铺窗口重新显示出来）
            if (map == null || map.IsOutside || map.IsInTransit) return;
            using (CoopWorld.Apply()) map.CloseUI();
        }

        // ───── 客机：选背包用游戏原版的窗口（用户 2026-11-23："还是按照原版来"） ─────
        // 客机自己调用一次游戏的 ShowAfterhourResponse，弹出和单人一样的选背包窗口；
        // 点了哪个选项不在本地执行，而是换成"选这个背包"的请求发给主机，主机打开地图后客机这边的窗口才关。

        private static bool _clientChoosingBackpack;

        private static void ClientShowBackpackChoice()
        {
            _clientChoosingBackpack = true;
            try { StoreResponse.ShowAfterhourResponse(); }
            catch (Exception e) { CoopLog.Warn("客机弹出选背包窗口出错: " + e.Message); }
        }

        private static void ClientHideBackpackChoice()
        {
            if (!_clientChoosingBackpack) return;
            _clientChoosingBackpack = false;
            try { EmporiumEntry.Instance?.HideResponseWindow(); } catch { }
        }

        /// <summary>
        /// 补丁：游戏找"点了这个选项要做什么"时，客机正在选背包的话换成发请求。
        /// 选项顺序和游戏一样：第 0 个是"不带背包"，后面按 GetAllOwnedItemsByTag 的顺序是各个背包（两边物品 id 一样）。
        /// </summary>
        internal static Action ClientBackpackChoiceAction(GameItem choiceItem, Action original)
        {
            if (!_clientChoosingBackpack || !CoopWorld.ClientActive || CoopWorld.Applying || choiceItem == null) return original;
            var e = EmporiumEntry.Instance;
            int index = e?.choices?.FindIndex(c => c.Item1 == choiceItem) ?? -1;
            if (index < 0) return original;
            int itemId = 0;
            if (index > 0)
            {
                var bps = e.GetAllOwnedItemsByTag("BACKPACK_TAG");
                if (index - 1 >= bps.Count) return original;
                itemId = bps[index - 1].uniqueId;
            }
            return () => CoopWorld.SendRequest(RequestKind.Backpack, a: itemId);
        }

        internal static void HostProposeTravel(int player, string locationId)
        {
            var loc = AfterhourLocation.Get(locationId);
            if (loc == null) return;
            // 主机这边去不了的地点（没发现、被事件关了）不发起投票：以前客机能投票去主机地图上没有的地点，主机也照样出发
            bool canGo;
            try { canGo = loc.IsDiscovered() && loc.IsAvailable(); } catch { canGo = false; }
            if (!canGo)
            {
                if (player == 2) CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_cannot_now");
                return;
            }
            string title;
            try { title = loc.GetTitle(); } catch { title = locationId; }
            Votes.HostPropose(VoteKind.Travel, player, locationId, title, () => MapUIManager.Instance?.Travel(loc));
        }

        internal static void HostTraveled(AfterhourLocation loc)
        {
            if (CoopWorld.HostActive && loc != null) CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.Traveled, S = loc.Id }, Delivery.Reliable);
        }

        /// <summary>点回店的人已经确认过（地上有东西时的提示）：发起回店投票。</summary>
        internal static void ProposeReturnConfirmed()
        {
            if (Gate.Client()) CoopWorld.SendRequest(RequestKind.ReturnToStore);
            else if (Gate.Host()) HostProposeReturn(1);
        }

        internal static void HostProposeReturn(int player)
        {
            // 发起的人已经确认过地上的东西，通过后直接回店，不再弹确认框
            Votes.HostPropose(VoteKind.ReturnToStore, player, "", "", () => MapUIManager.Instance?.ReturnNow());
        }

        internal static void HostReturned()
        {
            if (CoopWorld.HostActive) CoopSession.Send(new DayFlowMsg { Op = DayFlowOp.Returned }, Delivery.Reliable);
        }

        private static void HostCommissaryBuy(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!CommissaryUIManager.CanBuy(id))
            {
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_cannot_buy");
                return;
            }
            using (CoopWorld.Apply()) PlayerStore.Instance.commissaryData.BuyItem(id);
        }
    }
}
