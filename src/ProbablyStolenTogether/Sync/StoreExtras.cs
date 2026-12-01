using System;
using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 店里的小东西（用户 2026-11-23 要求同步）：
    /// - 营养果海报：谁掀开、放下，两边都一样（海报后面是暗格）。状态跟着店铺状态的 PosterPulled 标志走，重连也对。
    /// - 磁带机：播放/暂停、停止、上一首、下一首由主机执行，再让客机照着按一次，两边放的是同一首。音量各自调。
    /// - 配给站：一方打开或关上交易界面，另一方也跟着开关；买东西仍由主机执行，买完把剩下的代币和库存发给客机刷新界面。
    /// </summary>
    internal static partial class StoreFlow
    {
        // ═════════════ 营养果海报 ═════════════

        private static bool PosterPulled()
        {
            try { return StorePoster.Instance != null && StorePoster.Instance.isPulled; } catch { return false; }
        }

        private static void HostPoster()
        {
            using (CoopWorld.Apply()) StorePoster.Instance?.OnClick();
        }

        // 客机点海报：本机马上掀开/放下（换图、出声音），同时请主机做同样的事。
        // 以前要等主机的状态回来才换图，客机这边看起来像没有动画（用户 2026-11-23）。
        // 刚点完的一小会儿里，主机还没处理请求时发来的旧状态不要把它改回去
        private static float _posterLocalUntil;

        internal static void ClientClickPoster()
        {
            CoopWorld.SendRequest(RequestKind.Poster);
            var p = StorePoster.Instance;
            if (p == null) return;
            _posterLocalUntil = UnityEngine.Time.unscaledTime + 1.5f;
            using (CoopWorld.Apply())
            {
                if (p.isPulled) p.PullDown(); else p.PullUp();
            }
        }

        private static void ClientApplyPoster(bool pulled)
        {
            var p = StorePoster.Instance;
            if (p == null || p.isPulled == pulled) return;
            if (UnityEngine.Time.unscaledTime < _posterLocalUntil) return;
            using (CoopWorld.Apply())
            {
                if (pulled) p.PullUp(); else p.PullDown();
            }
        }

        // ═════════════ 治安档案（"搜查档案"） ═════════════
        // 双击情报物品打开的全屏面板，显示 PlayerStore.secData。一方打开/关上，另一方也跟着；
        // 打开时主机把档案内容发给客机（白天主机卖违禁品、行贿等都会改它，以前只在加入和新的一天才同步）。
        // 关面板的按钮在预制件里接线，看不到走的是哪个方法，所以每帧看面板是不是开着

        private static bool _recordWasOpen, _recordApplying;

        private static bool RecordOpen()
        {
            try { var r = RecordUIManager.Instance; return r != null && r.UIPanel != null && r.UIPanel.activeSelf; }
            catch { return false; }
        }

        internal static void UpdateRecordPanel()
        {
            bool open = RecordOpen();
            if (open == _recordWasOpen) return;
            _recordWasOpen = open;
            if (_recordApplying || !CoopSession.IsConnected || !(CoopWorld.HostActive || CoopWorld.ClientActive)) return;
            if (CoopSession.IsHost)
            {
                if (open) HostSendSecRecord();
                CoopWorld.SendEvent(EventKind.SharedPanel, a: 2, b: open ? 1 : 0);
            }
            else CoopWorld.SendRequest(RequestKind.SharedPanel, a: 2, b: open ? 1 : 0);
        }

        private static void ApplyRecordPanel(bool open)
        {
            var r = RecordUIManager.Instance;
            if (r == null || r.UIPanel == null || RecordOpen() == open) return;
            if (open && CoopSession.IsHost) HostSendSecRecord();
            _recordApplying = true;
            try
            {
                using (CoopWorld.Apply())
                {
                    if (open) r.OpenUI(); else r.CloseUI();
                }
                _recordWasOpen = RecordOpen();
            }
            catch (Exception e) { CoopLog.Warn("照着对方开关治安档案出错: " + e.Message); }
            finally { _recordApplying = false; }
        }

        private static void HostSendSecRecord()
        {
            var d = PlayerStore.Instance?.secData;
            if (d == null || !CoopSession.IsConnected) return;
            CoopSession.Send(new SecRecordMsg
            {
                CrimeTypes = new System.Collections.Generic.List<string>(d.crimeTypes ?? new System.Collections.Generic.List<string>()),
                CrimeAmount = new System.Collections.Generic.List<int>(d.crimeAmount ?? new System.Collections.Generic.List<int>()),
                CrimeAmountTotal = new System.Collections.Generic.List<int>(d.crimeAmountTotal ?? new System.Collections.Generic.List<int>()),
                EvidenceLevel = d.evidenceLevel, RecommendedAction = d.recommendedAction, State = d.state,
                CaseOfficer = d.assignedCaseOfficer ?? "None", Note = d.note ?? "",
                Trackers = new[] { d.dirtyWaterTracker, d.mislabeledWaterTracker, d.badChemTrackerFraud, d.badChemTrackerEndangerment,
                                   d.bribeTracker, d.badAmmoTracker, d.badAmmoTrackerLegal, d.endangermentItemTracker, 0 },
            }, Delivery.Reliable);
        }

        private static void ClientApplySecRecord(SecRecordMsg m)
        {
            var d = PlayerStore.Instance?.secData;
            if (d == null || !CoopWorld.ClientActive) return;
            d.crimeTypes = m.CrimeTypes;
            d.crimeAmount = m.CrimeAmount;
            d.crimeAmountTotal = m.CrimeAmountTotal;
            d.evidenceLevel = m.EvidenceLevel;
            d.recommendedAction = m.RecommendedAction;
            d.state = m.State;
            d.assignedCaseOfficer = m.CaseOfficer;
            d.note = m.Note;
            if (m.Trackers.Length >= 8)
            {
                d.dirtyWaterTracker = m.Trackers[0]; d.mislabeledWaterTracker = m.Trackers[1];
                d.badChemTrackerFraud = m.Trackers[2]; d.badChemTrackerEndangerment = m.Trackers[3];
                d.bribeTracker = m.Trackers[4]; d.badAmmoTracker = m.Trackers[5];
                d.badAmmoTrackerLegal = m.Trackers[6]; d.endangermentItemTracker = m.Trackers[7];
            }
            try { if (RecordOpen()) RecordUIManager.Instance.Init(); }
            catch (Exception e) { CoopLog.Warn("刷新治安档案出错: " + e.Message); }
        }

        // ═════════════ Wild 的网络升级页面（用户说的"王哥的升级页面"） ═════════════
        // 这个页面是在对话、电话的结尾打开的，对话的效果只在主机上执行，所以以前只有主机会打开。
        // 现在一方打开/关上，另一方跟着；客机在页面里买升级改成请主机买，买完把这个升级的状态和人情值发回来。

        private static bool _wildWasOpen, _wildApplying;
        private static readonly System.Reflection.FieldInfo WildSelected = AccessTools.Field(typeof(WildNetworkUI), "selectedId");
        private static readonly System.Reflection.MethodInfo WildUse = AccessTools.Method(typeof(WildNetworkUI), "OnUseClicked");

        internal static void UpdateWildPanel()
        {
            bool open;
            try { open = WildNetworkUI.IsOpen; } catch { return; }
            if (open == _wildWasOpen) return;
            _wildWasOpen = open;
            if (_wildApplying || !CoopSession.IsConnected || !(CoopWorld.HostActive || CoopWorld.ClientActive)) return;
            if (CoopSession.IsHost)
            {
                if (open) HostSendWild("");
                CoopWorld.SendEvent(EventKind.SharedPanel, a: 3, b: open ? 1 : 0);
            }
            else CoopWorld.SendRequest(RequestKind.SharedPanel, a: 3, b: open ? 1 : 0);
        }

        private static void ApplyWildPanel(bool open)
        {
            bool now;
            try { now = WildNetworkUI.IsOpen; } catch { return; }
            if (now == open) return;
            if (open && CoopSession.IsHost) HostSendWild("");
            _wildApplying = true;
            try
            {
                using (CoopWorld.Apply())
                {
                    if (open) WildNetworkUI.Open(); else WildNetworkUI.Close();
                    // 主机那边打开时，电话（纸张界面）一开一关会把浮在上面的物品窗口收回去；客机这边照着收，免得盖在升级页面上
                    if (open) UIFamilyLayer.BringPanelsToFront();
                }
                _wildWasOpen = WildNetworkUI.IsOpen;
            }
            catch (Exception e) { CoopLog.Warn("照着对方开关网络升级页面出错: " + e.Message); }
            finally { _wildApplying = false; }
        }

        /// <summary>客机点了"使用/购买"：请主机买（返回 true = 已经转给主机，本机不执行）。</summary>
        internal static bool ClientWildBuy()
        {
            if (!Gate.Client()) return false;
            string id = WildSelected?.GetValue(null) as string;
            if (!string.IsNullOrEmpty(id)) CoopWorld.SendRequest(RequestKind.WildBuy, s: id);
            return true;
        }

        private static void HostWildBuy(string id)
        {
            if (string.IsNullOrEmpty(id) || WildSelected == null || WildUse == null) return;
            // 借主机页面上的"选中项"来买，买完换回主机自己选的那个（以前会改掉主机页面上的选中）
            object old = WildSelected.GetValue(null);
            try
            {
                using (CoopWorld.Apply())
                {
                    WildSelected.SetValue(null, id);
                    WildUse.Invoke(null, null);
                }
                CoopLog.Info($"替 P2 买网络升级 {id}");
            }
            catch (Exception e) { CoopLog.Error($"替 P2 买网络升级 {id} 出错: {e}"); }
            finally
            {
                try { WildSelected.SetValue(null, old); if (WildNetworkUI.IsOpen) WildNetworkUI.RefreshAll(); } catch { }
            }
            HostSendWild(id);
        }

        internal static void HostSendWildSelected() => HostSendWild(WildSelected?.GetValue(null) as string ?? "");

        /// <summary>主机：把一个升级的状态（id 为空时只发人情值）发给客机。</summary>
        internal static void HostSendWild(string id)
        {
            if (!CoopWorld.HostActive) return;
            var s = PlayerStore.Instance;
            if (s == null) return;
            int state = 0, cooldown = 0;
            if (!string.IsNullOrEmpty(id) && s.networkUpgrade != null && s.networkUpgrade.TryGetValue(id, out var u) && u != null)
            {
                state = u.state;
                cooldown = u.cooldownCurrent;
            }
            CoopWorld.SendEvent(EventKind.WildState, a: state, b: cooldown, s: id ?? "", s2: s.wildFavor.ToString());
            // 买的可能是开通供货商的升级：联系人状态也发一份
            if (!string.IsNullOrEmpty(id)) PhoneSync.HostSendPhoneBook();
        }

        private static void ClientApplyWild(EventMsg m)
        {
            var s = PlayerStore.Instance;
            if (s == null || !CoopWorld.ClientActive) return;
            if (int.TryParse(m.S2, out int favor)) s.wildFavor = favor;
            if (!string.IsNullOrEmpty(m.S) && s.networkUpgrade != null && s.networkUpgrade.TryGetValue(m.S, out var u) && u != null)
            {
                // 只改状态，不调用 Unlock（它的效果在主机上已经执行过，结果会通过物品、店铺状态同步过来）
                u.state = m.A;
                u.cooldownCurrent = m.B;
            }
            try { if (WildNetworkUI.IsOpen) WildNetworkUI.RefreshAll(); } catch { }
        }

        internal static void InitRecordSync()
        {
            CoopSession.On(MsgType.SecRecord, m => ClientApplySecRecord((SecRecordMsg)m));
        }

        // ═════════════ 磁带机 ═════════════

        internal enum CassetteOp { Previous = 1, Play = 2, Stop = 3, Next = 4 }

        /// <summary>在本机的磁带机上按一下（主机执行客机的请求、客机照着主机按）。</summary>
        private static void RunCassetteOp(CassetteOp op)
        {
            var machine = EmporiumEntry.Instance?.cassettePlayer;
            if (machine == null) return;
            var deck = MachineCassettePlayer.GetCassetteInventory();
            using (CoopWorld.Apply())
            {
                switch (op)
                {
                    case CassetteOp.Previous: MachineCassettePlayer.OnPreviousButtonPressed(machine, deck); break;
                    case CassetteOp.Play: MachineCassettePlayer.OnPlayButtonPressed(machine, deck); break;
                    case CassetteOp.Stop: MachineCassettePlayer.OnStopButtonPressed(machine); break;
                    case CassetteOp.Next: MachineCassettePlayer.OnNextButtonPressed(machine, deck); break;
                }
            }
        }

        /// <summary>按钮补丁的前缀：客机改成请求，返回 false 拦下本地执行。</summary>
        internal static bool CassettePressed(CassetteOp op)
        {
            if (!Gate.Client()) return true;
            CoopWorld.SendRequest(RequestKind.Cassette, a: (int)op);
            return false;
        }

        /// <summary>按钮补丁的后缀：主机按了（自己按的，或者执行客机的请求），让客机也按一次。</summary>
        internal static void CassettePressedAfter(CassetteOp op, bool ran)
        {
            if (ran && CoopWorld.HostActive) CoopWorld.SendEvent(EventKind.Cassette, a: (int)op);
        }

        // ═════════════ 配给站 ═════════════

        private static bool AtCommissary() => MapUIManager.Instance?.Current?.Id == "commissary";

        /// <summary>本机打开/关上配给站交易界面（不是照着对方做的）：告诉对方也开关。</summary>
        internal static void LocalCommissaryPanel(bool open)
        {
            if (!CoopSession.IsConnected || CoopWorld.Applying) return;
            if (CoopSession.IsHost) CoopWorld.SendEvent(EventKind.SharedPanel, a: 1, b: open ? 1 : 0);
            else CoopWorld.SendRequest(RequestKind.SharedPanel, a: 1, b: open ? 1 : 0);
        }

        /// <summary>照着对方开关配给站交易界面。</summary>
        private static void ApplyCommissaryPanel(bool open)
        {
            var ui = CommissaryUIManager.Instance;
            if (ui == null) return;
            using (CoopWorld.Apply())
            {
                if (open) { if (AtCommissary()) ui.OpenUI(); }
                else ui.CloseUI();
            }
        }

        /// <summary>主机：买完东西，把剩下的代币和这件商品的库存发给客机。</summary>
        internal static void HostCommissaryBought(string id)
        {
            if (!CoopWorld.HostActive || string.IsNullOrEmpty(id)) return;
            var data = PlayerStore.Instance?.commissaryData;
            if (data == null) return;
            CoopWorld.SendEvent(EventKind.CommissaryState, a: data.redeemedCredit, b: data.GetStock(id), s: id);
        }

        private static void ClientApplyCommissaryState(int credit, int stock, string id)
        {
            var data = PlayerStore.Instance?.commissaryData;
            if (data == null) return;
            data.redeemedCredit = credit;
            var item = data.GetItemData(id);
            if (item != null) item.StockCount = stock;
            try { CommissaryUIManager.Instance?.RefreshUI(); } catch { }
        }

        // ═════════════ 请求和事件的分发（StoreFlow 主分发表里调用） ═════════════

        /// <summary>主机处理这几类请求；处理了返回 true。</summary>
        private static bool HostDispatchExtras(RequestMsg req)
        {
            switch (req.Kind)
            {
                case RequestKind.Poster: HostPoster(); return true;
                case RequestKind.Cassette: RunCassetteOp((CassetteOp)req.A); return true;
                case RequestKind.SharedPanel:
                    if (req.A == 1) ApplyCommissaryPanel(req.B != 0);
                    else if (req.A == 2) ApplyRecordPanel(req.B != 0);
                    else if (req.A == 3) ApplyWildPanel(req.B != 0);
                    return true;
                case RequestKind.WildBuy: HostWildBuy(req.S); return true;
            }
            return false;
        }

        /// <summary>客机处理这几类事件；处理了返回 true。</summary>
        private static bool ClientEventExtras(EventMsg m)
        {
            switch (m.Kind)
            {
                case EventKind.Cassette: if (CoopWorld.ClientActive) RunCassetteOp((CassetteOp)m.A); return true;
                case EventKind.SharedPanel:
                    if (m.A == 1) ApplyCommissaryPanel(m.B != 0);
                    else if (m.A == 2) ApplyRecordPanel(m.B != 0);
                    else if (m.A == 3) ApplyWildPanel(m.B != 0);
                    return true;
                case EventKind.WildState: ClientApplyWild(m); return true;
                case EventKind.CommissaryState: ClientApplyCommissaryState(m.A, m.B, m.S); return true;
                case EventKind.Phone: PhoneSync.ClientEvent(m); return true;
                case EventKind.PhoneBook: PhoneSync.ClientApplyPhoneBook(m.S); return true;
            }
            return false;
        }
    }

    // ───────────── 补丁 ─────────────

    [HarmonyPatch(typeof(StorePoster), nameof(StorePoster.OnClick))]
    internal static class Extra_Poster
    {
        private static bool Prefix()
        {
            if (Gate.Client()) { StoreFlow.ClientClickPoster(); return false; }
            return true;
        }
    }

    // Wild 的网络升级页面（王哥的技能树）：联机时放在物品、机器窗口上面（用户 2026-11-27：打开的机器窗口还在技能树上面）
    [HarmonyPatch(typeof(WildNetworkUI), nameof(WildNetworkUI.Open))]
    internal static class Extra_WildOnTop
    {
        private static readonly System.Reflection.FieldInfo WindowField = AccessTools.Field(typeof(WildNetworkUI), "window");

        private static void Postfix()
        {
            if (!CoopSession.IsConnected) return;
            UI.TopMost.Apply(WindowField?.GetValue(null) as CustomUIWindow, UI.TopMost.PageOrder);
        }
    }

    // Wild 的网络升级页面里的"使用/购买"：客机请主机买；主机自己买完把状态发给客机
    [HarmonyPatch(typeof(WildNetworkUI), "OnUseClicked")]
    internal static class Extra_WildBuy
    {
        private static bool Prefix() => !StoreFlow.ClientWildBuy();

        private static void Postfix(bool __runOriginal)
        {
            if (__runOriginal && Gate.Host()) StoreFlow.HostSendWildSelected();
        }
    }

    [HarmonyPatch(typeof(MachineCassettePlayer), nameof(MachineCassettePlayer.OnPreviousButtonPressed))]
    internal static class Extra_CassettePrev
    {
        private static bool Prefix() => StoreFlow.CassettePressed(StoreFlow.CassetteOp.Previous);
        private static void Postfix(bool __runOriginal) => StoreFlow.CassettePressedAfter(StoreFlow.CassetteOp.Previous, __runOriginal);
    }

    [HarmonyPatch(typeof(MachineCassettePlayer), nameof(MachineCassettePlayer.OnPlayButtonPressed))]
    internal static class Extra_CassettePlay
    {
        private static bool Prefix() => StoreFlow.CassettePressed(StoreFlow.CassetteOp.Play);
        private static void Postfix(bool __runOriginal) => StoreFlow.CassettePressedAfter(StoreFlow.CassetteOp.Play, __runOriginal);
    }

    [HarmonyPatch(typeof(MachineCassettePlayer), nameof(MachineCassettePlayer.OnStopButtonPressed))]
    internal static class Extra_CassetteStop
    {
        private static bool Prefix() => StoreFlow.CassettePressed(StoreFlow.CassetteOp.Stop);
        private static void Postfix(bool __runOriginal) => StoreFlow.CassettePressedAfter(StoreFlow.CassetteOp.Stop, __runOriginal);
    }

    [HarmonyPatch(typeof(MachineCassettePlayer), nameof(MachineCassettePlayer.OnNextButtonPressed))]
    internal static class Extra_CassetteNext
    {
        private static bool Prefix() => StoreFlow.CassettePressed(StoreFlow.CassetteOp.Next);
        private static void Postfix(bool __runOriginal) => StoreFlow.CassettePressedAfter(StoreFlow.CassetteOp.Next, __runOriginal);
    }

    [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.OpenUI))]
    internal static class Extra_CommissaryOpen
    {
        private static void Postfix() => StoreFlow.LocalCommissaryPanel(true);
    }

    [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.CloseUI))]
    internal static class Extra_CommissaryClose
    {
        private static void Postfix() => StoreFlow.LocalCommissaryPanel(false);
    }

    [HarmonyPatch(typeof(CommissaryData), nameof(CommissaryData.BuyItem))]
    internal static class Extra_CommissaryBought
    {
        private static void Postfix(string id) => StoreFlow.HostCommissaryBought(id);
    }
}
