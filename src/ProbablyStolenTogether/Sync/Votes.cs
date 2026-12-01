using System;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 两人投票（开店、关店、出门、去哪、回店、睡觉）：一方发起，另一方弹窗"同意 / 拒绝"，双方都同意才由主机执行。
    /// 同一时间只有一个投票；60 秒没回复算拒绝。投票状态只在主机上保存。
    /// </summary>
    internal static class Votes
    {
        private const float TimeoutSeconds = 60f;
        private const string WindowId = "probably_stolen_together:vote";

        private sealed class Active
        {
            public int Id;
            public VoteKind Kind;
            public int Proposer;
            public string Arg;
            public string Label;
            public Action OnAccepted;
            public float StartedAt;
        }

        private static Active _hostVote;      // 主机：正在进行的投票
        private static int _nextId = 1;
        private static int _shownVoteId;      // 本机弹窗正在显示的投票
        private static int _askedVoteId;      // 客机：最近一次问过本机的投票（结果出来时，被拒绝 = 本机自己拒绝或没回答）
        private static CustomUIWindow _window;

        public static bool HostHasVote => _hostVote != null;

        public static void Init()
        {
            CoopSession.On(MsgType.Vote, m => ShowDialog((VoteMsg)m));
            CoopSession.On(MsgType.VoteAnswer, m => { var a = (VoteAnswerMsg)m; if (CoopSession.IsHost) Resolve(a.VoteId, a.Accept); });
            CoopSession.On(MsgType.VoteResult, m => OnResult((VoteResultMsg)m));
            CoopSession.RemoteLeft += _ => { _hostVote = null; CloseDialog(); };
        }

        public static void Update()
        {
            if (_hostVote != null && Time.unscaledTime - _hostVote.StartedAt > TimeoutSeconds)
            {
                CoopLog.Info($"投票 {_hostVote.Kind} 超时，算拒绝");
                Resolve(_hostVote.Id, false);
            }
            if (_window != null && !_window.IsAlive) _window = null;
        }

        /// <summary>主机：发起一个投票。proposer = 发起的玩家编号。被接受时在主机上执行 onAccepted。</summary>
        public static bool HostPropose(VoteKind kind, int proposer, string arg, string label, Action onAccepted)
        {
            if (!CoopSession.IsHost) return false;
            if (!CoopSession.IsConnected)
            {
                // 单人（对方掉线后继续玩）：直接执行
                onAccepted?.Invoke();
                return true;
            }
            if (_hostVote != null)
            {
                if (proposer == CoopWorld.LocalPlayer) UI.Overlay.Toast(L.T("toast_vote_busy"), 2.5f);
                else CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_vote_busy");
                return false;
            }
            _hostVote = new Active { Id = _nextId++, Kind = kind, Proposer = proposer, Arg = arg ?? "", Label = label ?? "", OnAccepted = onAccepted, StartedAt = Time.unscaledTime };
            var msg = new VoteMsg { VoteId = _hostVote.Id, Kind = kind, Proposer = proposer, Arg = _hostVote.Arg, Label = _hostVote.Label };
            CoopLog.Info($"发起投票 #{msg.VoteId} {kind}（P{proposer}）{label}");
            if (proposer == 1)
            {
                CoopSession.Send(msg, Delivery.Reliable);
                UI.Overlay.Toast(L.T("toast_vote_waiting", UI.Overlay.Partner()), 3f);
            }
            else
            {
                ShowDialog(msg);
            }
            return true;
        }

        private static void Resolve(int voteId, bool accepted)
        {
            var v = _hostVote;
            if (v == null || v.Id != voteId) return;
            _hostVote = null;
            CloseDialog();
            CoopLog.Info($"投票 #{v.Id} {v.Kind} {(accepted ? "通过" : "被拒绝")}");
            if (CoopSession.IsConnected)
                CoopSession.Send(new VoteResultMsg { VoteId = v.Id, Kind = v.Kind, Accepted = accepted }, Delivery.Reliable);
            if (!accepted)
            {
                if (v.Proposer == 1) UI.Overlay.Toast(L.T("toast_vote_rejected", UI.Overlay.Partner()), 3f);
                return;
            }
            try
            {
                using (CoopWorld.AsActor(v.Proposer))
                using (CoopWorld.Apply())
                    v.OnAccepted?.Invoke();
            }
            catch (Exception e) { CoopLog.Error($"执行投票结果 {v.Kind} 出错: {e}"); }
        }

        private static void OnResult(VoteResultMsg m)
        {
            if (_shownVoteId == m.VoteId) CloseDialog();
            // 只有本机发起的提议被拒绝时才提示"对方拒绝了"；本机自己点了拒绝不提示（用户 2026-11-23：客机拒绝时客机显示主机拒绝）
            if (!m.Accepted && m.VoteId != _askedVoteId) UI.Overlay.Toast(L.T("toast_vote_rejected", UI.Overlay.Partner()), 3f);
        }

        // ───────────── 弹窗 ─────────────

        private static void ShowDialog(VoteMsg m)
        {
            var ui = CustomUIManager.Instance;
            string text = Describe(m.Kind, UI.Overlay.Who(m.Proposer), m.Label, m.Arg);
            if (ui == null)
            {
                // 没有窗口系统（不应该发生）：直接同意，免得卡住
                CoopLog.Warn("没有 CustomUIManager，投票自动同意");
                Answer(m.VoteId, true);
                return;
            }
            _shownVoteId = m.VoteId;
            if (!CoopSession.IsHost) _askedVoteId = m.VoteId;
            // 放在最上面的 overlay 层：店里的 meta 层会被地图、对话、交易平板这些界面盖住，
            // 用户实测时主机就看不到客机发起的关店、回店投票（反馈第 12 条）
            // 样式指定成原来的 Meta（overlay 层默认是另一套样式，字小、按钮是灰的）
            var b = ui.CreateWindow(WindowId, L.T("vote_title"), CustomUIManager.LAYER_OVERLAY, ui.optionUIPrefab, CustomUIManager.Style.Meta).SetCloseOnEscape(false);
            b.AddHeader(text);
            b.AddSpace(10f);
            b.BeginRow(12f, TextAnchor.MiddleCenter);
            b.AddFlexibleSpace();
            int id = m.VoteId;
            b.AddButton(L.T("btn_agree"), () => Answer(id, true));
            b.Last.SetFixedWidth(220f);
            b.AddButton(L.T("btn_refuse"), () => Answer(id, false));
            b.Last.SetFixedWidth(220f);
            b.AddFlexibleSpace();
            b.End();
            _window = b.Show();
            // 只能点同意或拒绝（用户 2026-11-27）：去掉窗口右上角的关闭按钮
            try { if (_window?.frame?.closeButton != null) _window.frame.closeButton.gameObject.SetActive(false); }
            catch (Exception e) { CoopLog.Warn("隐藏投票窗口的关闭按钮出错: " + e.Message); }
            UI.TopMost.Apply(_window);
            UI.UiFocus.ClearSelection();
#if COOP_DEV
            Debugging.AutoTest.OnVoteShown(id, Answer);
#endif
        }

#if COOP_DEV
        /// <summary>自动测试用：投票窗口开着，而且在最上面的 overlay 层。</summary>
        // 投票窗口自己带一个单独排序的子画布（UI.TopMost）：屏幕不是 16:9 时挂在 Dock 层下面，最外层画布的排序是 -100，要看窗口自己的
        internal static bool DevDialogOnTop()
        {
            if (_window == null || !_window.IsAlive || _window.root == null) return false;
            var own = _window.root.GetComponent<Canvas>();
            if (own != null && own.overrideSorting) return own.sortingOrder >= 900;
            return _window.root.GetComponentInParent<Canvas>()?.rootCanvas?.sortingOrder >= 900;
        }

        internal static string DevDialogInfo()
        {
            if (_window == null || !_window.IsAlive || _window.root == null) return "没有投票窗口";
            var own = _window.root.GetComponent<Canvas>();
            var c = _window.root.GetComponentInParent<Canvas>()?.rootCanvas;
            return $"外层画布 {c?.name}（{c?.sortingOrder}），窗口自己的画布排序 {(own != null && own.overrideSorting ? own.sortingOrder.ToString() : "无")}";
        }
#endif

        private static void Answer(int voteId, bool accept)
        {
            CloseDialog();
            if (CoopSession.IsHost) Resolve(voteId, accept);
            else CoopSession.Send(new VoteAnswerMsg { VoteId = voteId, Accept = accept }, Delivery.Reliable);
        }

        private static void CloseDialog()
        {
            _shownVoteId = 0;
            if (_window != null && _window.IsAlive) _window.Close();
            _window = null;
        }

        private static string WithWarning(string text, string warning) => string.IsNullOrEmpty(warning) ? text : text + "\n" + warning;

        // 原版的警告以前只有发起的人看得到（发起前自己确认过），同意的一方看不到就点了同意。
        // 两边的格子是同步的，所以各自按本机的格子算、用本机的语言显示

        /// <summary>出门：后柜台上还有东西（原版出门前会提醒）。</summary>
        private static string GoOutsideWarning()
        {
            try { return EmporiumEntry.Instance != null && EmporiumEntry.Instance.backInvinvElement.childItems.Count > 0 ? L.T("vote_warn_back_items") : null; }
            catch { return null; }
        }

        /// <summary>回店：地上的东西会丢（用这个地点自己的警告，没有就用原版通用的那句）。</summary>
        private static string ReturnWarning()
        {
            try
            {
                if (EmporiumEntry.Instance == null || EmporiumEntry.Instance.afterhourInventory.childItems.Count == 0) return null;
                string w = null;
                try { w = MapUIManager.Instance?.Current?.GetLeaveWarning(); } catch { }
                return string.IsNullOrEmpty(w) ? LocHelper.GetLocalizedMechanic("afterhour_items_lost_warning") : w;
            }
            catch { return null; }
        }

        private static string Describe(VoteKind kind, string who, string label, string arg)
        {
            switch (kind)
            {
                case VoteKind.CloseShop: return string.IsNullOrEmpty(label) ? L.T("vote_close_shop", who) : L.T("vote_close_shop", who) + "\n" + label;
                case VoteKind.GoOutside: return WithWarning(L.T("vote_go_outside", who), GoOutsideWarning());
                case VoteKind.Travel: return L.T("vote_travel", who, label);
                case VoteKind.ReturnToStore: return WithWarning(L.T("vote_return", who), ReturnWarning());
                case VoteKind.OpenShop: return L.T("vote_open_shop", who);
                case VoteKind.Sleep: return L.T("vote_sleep", who);
                case VoteKind.EndDay:
                    string services = StoreFlow.EndDayServicesText(arg);
                    return string.IsNullOrEmpty(services) ? L.T("vote_end_day", who) : L.T("vote_end_day", who) + "\n" + services;
                default: return kind.ToString();
            }
        }
    }
}
