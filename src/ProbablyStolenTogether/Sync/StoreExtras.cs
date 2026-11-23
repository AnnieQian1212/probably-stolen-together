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

        private static void ClientApplyPoster(bool pulled)
        {
            var p = StorePoster.Instance;
            if (p == null || p.isPulled == pulled) return;
            using (CoopWorld.Apply())
            {
                if (pulled) p.PullUp(); else p.PullDown();
            }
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
                    return true;
            }
            return false;
        }

        /// <summary>客机处理这几类事件；处理了返回 true。</summary>
        private static bool ClientEventExtras(EventMsg m)
        {
            switch (m.Kind)
            {
                case EventKind.Cassette: if (CoopWorld.ClientActive) RunCassetteOp((CassetteOp)m.A); return true;
                case EventKind.SharedPanel: if (m.A == 1) ApplyCommissaryPanel(m.B != 0); return true;
                case EventKind.CommissaryState: ClientApplyCommissaryState(m.A, m.B, m.S); return true;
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
            if (Gate.Client()) { CoopWorld.SendRequest(RequestKind.Poster); return false; }
            return true;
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
