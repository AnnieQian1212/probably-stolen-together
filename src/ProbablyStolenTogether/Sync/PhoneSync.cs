using System;
using System.Collections.Generic;
using HarmonyLib;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 电话对话两边都看得到（用户 2026-11-23）。
    ///
    /// 电话本身（拿起、拨号、翻电话簿）各自操作；真正接通、开始对话那一刻：
    /// - 客机打的：不在客机上开始对话，改成请求，主机把自己的电话拿起来、打同一个号码（电话的效果——订货、借钱、剧情——只在主机上发生一次）。
    /// - 主机打的（或替客机打的）：告诉客机"接通了谁"，客机把电话拿起来，显示同一个联系人的名字。
    /// 之后主机每显示一句就发给客机；两边都能推进、选选项（客机的发给主机执行）；任何一方挂断，两边一起挂。
    /// </summary>
    internal static class PhoneSync
    {
        internal enum PhoneOp { Start = 1, FinishTyping = 2, HideChoices = 3, End = 4, Close = 5, NoAnswer = 6 }

        /// <summary>客机：正在照着主机显示一通电话。</summary>
        private static bool _clientInCall;
        private static int _lineId;

        private static readonly System.Reflection.MethodInfo PhoneTyping = AccessTools.Method(typeof(DialoguePhoneUIManager), "IsAnyBubbleTyping");
        // "正在通话"是私有字段，名字写死（游戏的扫描器要求反射目标能静态确定）
        private static readonly System.Reflection.FieldInfo TalkingField = AccessTools.Field(typeof(PhoneUIManager), "isTalking");

        internal static bool IsTalking(PhoneUIManager pm)
        {
            try { return pm != null && TalkingField != null && (bool)TalkingField.GetValue(pm); }
            catch { return false; }
        }

        private static void SetTalking(PhoneUIManager pm, bool v)
        {
            try { TalkingField?.SetValue(pm, v); } catch { }
        }

        public static void Init()
        {
            CoopSession.On(MsgType.PhoneLine, m => ClientApplyLine((PhoneLineMsg)m));
            CoopSession.RemoteLeft += _ => _clientInCall = false;
            CoopSession.Connected += () => _clientInCall = false;
        }

        internal static bool ClientMirroring => _clientInCall && CoopWorld.ClientActive;

        private static bool Typing()
        {
            try { return PhoneTyping != null && DialoguePhoneUIManager.Instance != null && (bool)PhoneTyping.Invoke(DialoguePhoneUIManager.Instance, null); }
            catch { return false; }
        }

        // ───────────── 主机 ─────────────

        /// <summary>主机：替客机打电话。电话没拿起来就先拿起来，让主机也看得到。</summary>
        internal static void HostCall(long number)
        {
            var pm = PhoneUIManager.Instance;
            if (pm == null || number == 0) return;
            // 接不接由主机按自己的联系人状态决定（客机的状态可能是旧的：例如王哥那里刚买的供货商，客机这边还是"不接"）
            if (!PhoneUIManager.WillAnswerCall(number))
            {
                CoopLog.Info($"P2 打的电话 {number} 没人接");
                HostSendOp(PhoneOp.NoAnswer);
                return;
            }
            // 主机正在通话：先到先得，不再把主机的电话挂掉换成客机拨的号码
            if (IsTalking(pm))
            {
                CoopLog.Info($"P2 拨 {number} 时主机正在通话，占线");
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_phone_busy");
                HostSendOp(PhoneOp.NoAnswer);
                return;
            }
            try
            {
                using (CoopWorld.Apply())
                {
                    if (pm.phonePanel != null && !pm.phonePanel.activeSelf) pm.OpenUI();
                    pm.StartPhoneDialog(number);
                    if (IsTalking(pm) && pm.statusDisplay != null) pm.statusDisplay.text = LocHelper.GetLocalizedUI("ui_phone_in_call");
                }
                CoopLog.Info($"替 P2 打电话 {number}");
            }
            catch (Exception e) { CoopLog.Error("替 P2 打电话出错: " + e); }
        }

        /// <summary>主机：电话接通、对话开始了（不管是谁打的）。</summary>
        internal static void HostCallStarted(long number)
        {
            var pm = PhoneUIManager.Instance;
            if (!CoopWorld.HostActive || pm == null || !IsTalking(pm)) return;
            CoopWorld.SendEvent(EventKind.Phone, a: (int)PhoneOp.Start, s: number.ToString());
        }

        internal static void HostSendLine(Dialogue d)
        {
            if (!CoopWorld.HostActive || d == null) return;
            var msg = new PhoneLineMsg { LineId = ++_lineId, Title = d.title ?? "", Text = d.plainText ?? "" };
            try
            {
                if (d.choices != null)
                    foreach (var c in d.choices) msg.Choices.Add(c.Item2?.plainText ?? "");
            }
            catch { }
            CoopSession.Send(msg, Delivery.Reliable);
        }

        internal static void HostSendOp(PhoneOp op)
        {
            if (CoopWorld.HostActive) CoopWorld.SendEvent(EventKind.Phone, a: (int)op);
        }

        internal static void HostHandle(RequestMsg req)
        {
            var pm = PhoneUIManager.Instance;
            var dm = DialoguePhoneUIManager.Instance;
            if (pm == null || dm == null) return;
            try
            {
                switch (req.Kind)
                {
                    case RequestKind.PhoneCall:
                        if (long.TryParse(req.S, out long number)) HostCall(number);
                        break;
                    case RequestKind.PhoneAdvance:
                        if (IsTalking(pm)) using (CoopWorld.Apply()) dm.OnAdvancePressed();
                        break;
                    case RequestKind.PhoneChoice:
                        if (IsTalking(pm))
                        {
                            HostSendOp(PhoneOp.HideChoices);
                            using (CoopWorld.Apply()) dm.SelectChoice(req.A);
                        }
                        break;
                    case RequestKind.PhoneHang:
                        if (IsTalking(pm)) using (CoopWorld.Apply()) pm.StopCall();
                        break;
                    case RequestKind.PhoneBookRefresh:
                        HostSendPhoneBook();
                        break;
                }
            }
            catch (Exception e) { CoopLog.Error($"执行 P2 的电话操作 {req.Kind} 出错: {e}"); }
        }

        // ───────────── 客机 ─────────────

        internal static void ClientEvent(EventMsg m)
        {
            if (!CoopWorld.ClientActive) return;
            var pm = PhoneUIManager.Instance;
            var dm = DialoguePhoneUIManager.Instance;
            if (pm == null || dm == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch ((PhoneOp)m.A)
                    {
                        case PhoneOp.Start:
                            if (!long.TryParse(m.S, out long number)) return;
                            if (pm.phonePanel != null && !pm.phonePanel.activeSelf) pm.OpenUI();
                            pm.StopCall();
                            if (PlayerStore.Instance.PhoneClientDict != null && PlayerStore.Instance.PhoneClientDict.TryGetValue(number, out var who))
                                pm.currentPhoneClient = who;
                            SetTalking(pm, true);
                            if (pm.statusDisplay != null) pm.statusDisplay.text = LocHelper.GetLocalizedUI("ui_phone_in_call");
                            _clientInCall = true;
                            break;
                        case PhoneOp.FinishTyping:
                            if (Typing()) dm.OnAdvancePressed();
                            break;
                        case PhoneOp.HideChoices:
                            dm.HideChoiceBubble();
                            break;
                        case PhoneOp.End:
                            _clientInCall = false;
                            dm.HideAllDialogUI();
                            pm.OnPhoneDialogEnd();
                            break;
                        case PhoneOp.Close:
                            // 主机在通话中把电话放下了（例如王哥电话里打开升级页面时，游戏会把电话收起来）：客机也收起来
                            _clientInCall = false;
                            if (pm.phonePanel != null && pm.phonePanel.activeSelf) pm.CloseUI();
                            break;
                        case PhoneOp.NoAnswer:
                            _clientInCall = false;
                            try { pm.phoneClientDrop?.Play(); } catch { }
                            if (pm.statusDisplay != null) pm.statusDisplay.text = LocHelper.GetLocalizedUI("ui_phone_no_answer");
                            break;
                    }
                }
            }
            catch (Exception e) { CoopLog.Warn($"照着主机显示电话出错: {e.Message}"); }
        }

        private static void ClientApplyLine(PhoneLineMsg m)
        {
            if (!CoopWorld.ClientActive || !_clientInCall || DialoguePhoneUIManager.Instance == null) return;
            // "壳"对话：只有这一句和它的选项，没有下一句、没有回调；下一句由主机发
            var d = new Dialogue { title = m.Title, plainText = m.Text, priority = 100 };
            d.choices = new List<(GameItem, Dialogue, Action)>();
            foreach (var text in m.Choices) d.choices.Add((null, new Dialogue { plainText = text }, null));
            try
            {
                using (CoopWorld.Apply())
                {
                    DialoguePhoneUIManager.Instance.HideChoiceBubble();
                    DialoguePhoneUIManager.Instance.StartDialogue(d);
                }
            }
            catch (Exception e) { CoopLog.Warn("显示电话对话出错: " + e.Message); }
        }

        // ───────────── 联系人状态（主机 → 客机） ─────────────
        // 供货商（红魔鬼代表、科尔森、戴尔、阿西施）要在王哥那里买了升级才开通，开通、冷却、打过没打过都只在主机上改；
        // 以前客机的电话本一直是旧的，客机一拨就"没人接"，根本到不了主机（用户 2026-11-27）

        internal static void HostSendPhoneBook()
        {
            if (!CoopWorld.HostActive) return;
            var dict = PlayerStore.Instance?.PhoneClientDict;
            if (dict == null) return;
            var sb = new System.Text.StringBuilder();
            foreach (var kv in dict)
            {
                var c = kv.Value;
                if (c == null) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(kv.Key).Append(':').Append((int)c.phoneState).Append(':').Append(c.currentCooldown).Append(':')
                  .Append(c.dialedBefore ? 1 : 0).Append(':').Append(c.amountSpent).Append(':').Append(c.stockType);
            }
            CoopWorld.SendEvent(EventKind.PhoneBook, s: sb.ToString());
        }

        internal static void ClientApplyPhoneBook(string data)
        {
            var dict = PlayerStore.Instance?.PhoneClientDict;
            if (dict == null || string.IsNullOrEmpty(data) || !CoopWorld.ClientActive) return;
            foreach (var entry in data.Split(';'))
            {
                var p = entry.Split(':');
                if (p.Length < 6 || !long.TryParse(p[0], out long number) || !dict.TryGetValue(number, out var c) || c == null) continue;
                if (int.TryParse(p[1], out int state)) c.phoneState = (StorePhoneClient.PhoneState)state;
                if (int.TryParse(p[2], out int cd)) c.currentCooldown = cd;
                c.dialedBefore = p[3] == "1";
                if (int.TryParse(p[4], out int spent)) c.amountSpent = spent;
                if (int.TryParse(p[5], out int stock)) c.stockType = stock;
            }
            // 电话簿开着的话按新状态重建（以前客机拿起电话时按旧数据建好列表，之后不再刷新）
            try
            {
                var book = PhoneUIManager.Instance?.phoneBookUIManager;
                if (book != null && book.gameObject.activeSelf) using (CoopWorld.Apply()) book.OpenUI();
            }
            catch (Exception e) { CoopLog.Warn("刷新电话簿出错: " + e.Message); }
        }

        /// <summary>客机：拨通了一个存在的号码。接不接、接了说什么都由主机决定，直接请主机打。</summary>
        internal static bool ClientHandleCall(long number)
        {
            if (!Gate.Client() || !StorePhoneClient.IsNumberExist(number)) return false;
            CoopWorld.SendRequest(RequestKind.PhoneCall, s: number.ToString());
            return true;
        }

        /// <summary>客机：推进对话。正在打字时本机先把这一句显示完整；推进到下一句由主机做。</summary>
        internal static bool ClientAdvance()
        {
            CoopWorld.SendRequest(RequestKind.PhoneAdvance);
            return Typing();
        }
    }

    // ═════════════ 补丁 ═════════════

    // 接通开始对话：客机改成请主机打；主机告诉客机接通了谁
    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StartPhoneDialog))]
    internal static class Phone_StartDialog
    {
        private static bool Prefix(long currentNumber)
        {
            if (!Gate.Client()) return true;
            CoopWorld.SendRequest(RequestKind.PhoneCall, s: currentNumber.ToString());
            return false;
        }

        private static void Postfix(long currentNumber, bool __runOriginal)
        {
            if (__runOriginal && CoopSession.IsHost) PhoneSync.HostCallStarted(currentNumber);
        }
    }

    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.DisplayClientText))]
    internal static class Phone_ClientText
    {
        private static void Postfix(Dialogue dialogue) { if (CoopSession.IsHost && Gate.HostBroadcast()) PhoneSync.HostSendLine(dialogue); }
    }

    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.DisplayerPlayerText))]
    internal static class Phone_PlayerText
    {
        private static void Postfix(Dialogue dialogue) { if (CoopSession.IsHost && Gate.HostBroadcast()) PhoneSync.HostSendLine(dialogue); }
    }

    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.OnAdvancePressed))]
    internal static class Phone_Advance
    {
        private static bool Prefix()
        {
            if (Gate.Client() && PhoneSync.ClientMirroring) return PhoneSync.ClientAdvance();
            return true;
        }

        private static void Postfix(bool __runOriginal)
        {
            if (__runOriginal && CoopSession.IsHost && Gate.HostBroadcast()) PhoneSync.HostSendOp(PhoneSync.PhoneOp.FinishTyping);
        }
    }

    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.SelectChoice))]
    internal static class Phone_Choice
    {
        private static bool Prefix(int index)
        {
            if (Gate.Client() && PhoneSync.ClientMirroring) { CoopWorld.SendRequest(RequestKind.PhoneChoice, a: index); return false; }
            if (Gate.Host()) PhoneSync.HostSendOp(PhoneSync.PhoneOp.HideChoices);
            return true;
        }
    }

    // 客机照着显示的每一句都是单独的一句：不自己推进到"下一句"（会提前把对话收掉）
    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.ContinueConversation))]
    internal static class Phone_Continue
    {
        private static bool Prefix() => !(Gate.Client() && PhoneSync.ClientMirroring);
    }

    // 拨号后游戏判断"有没有人接"：客机的联系人状态可能是旧的，直接请主机打
    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.HandleCall))]
    internal static class Phone_HandleCall
    {
        private static bool Prefix(long currentNumber) => !PhoneSync.ClientHandleCall(currentNumber);
    }

    // 客机拿起电话：请主机把联系人状态发过来（电话本里显示谁、谁在冷却）
    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.OpenUI))]
    internal static class Phone_OpenUI
    {
        private static void Postfix() { if (Gate.Client()) CoopWorld.SendRequest(RequestKind.PhoneBookRefresh); }
    }

    // 主机在通话中放下电话：客机也放下
    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.CloseUI))]
    internal static class Phone_CloseUI
    {
        private static void Prefix(PhoneUIManager __instance)
        {
            if (CoopSession.IsHost && Gate.HostBroadcast() && PhoneSync.IsTalking(__instance)) PhoneSync.HostSendOp(PhoneSync.PhoneOp.Close);
        }
    }

    // 对话结束、主机挂断：两边一起挂
    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.OnPhoneDialogEnd))]
    internal static class Phone_DialogEnd
    {
        private static void Postfix()
        {
            if (!CoopSession.IsHost || !Gate.HostBroadcast()) return;
            PhoneSync.HostSendOp(PhoneSync.PhoneOp.End);
            PhoneSync.HostSendPhoneBook();   // 打完电话：供货商进冷却、打过了
        }
    }

    // 供货商下单（进冷却）
    [HarmonyPatch(typeof(StorePhoneClient), nameof(StorePhoneClient.UseService))]
    internal static class Phone_UseService
    {
        private static void Postfix() { if (CoopSession.IsHost && Gate.HostBroadcast()) PhoneSync.HostSendPhoneBook(); }
    }

    [HarmonyPatch(typeof(PhoneUIManager), nameof(PhoneUIManager.StopCall))]
    internal static class Phone_StopCall
    {
        private static void Prefix(PhoneUIManager __instance)
        {
            if (!PhoneSync.IsTalking(__instance)) return;
            // 客机挂断（关电话或者改打别的号码）：请主机挂
            if (Gate.Client() && PhoneSync.ClientMirroring) CoopWorld.SendRequest(RequestKind.PhoneHang);
            else if (CoopSession.IsHost && Gate.HostBroadcast()) PhoneSync.HostSendOp(PhoneSync.PhoneOp.End);
        }
    }
}
