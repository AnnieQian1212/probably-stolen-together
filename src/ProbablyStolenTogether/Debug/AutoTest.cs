#if COOP_DEV
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether.Debugging
{
    /// <summary>
    /// 开发版专用的无窗口自动测试（正式版不编译进去）。
    /// 启动参数：主机 <c>-pst-test host -pst-slot 9 -pst-port 7790</c>，客机 <c>-pst-test client -pst-port 7790</c>，
    /// 配合 Unity 的 <c>-batchmode -nographics</c> 就不会开窗口。
    /// 主机是"导演"：按顺序执行步骤；需要客机动手时发 TestCmd，客机执行后回 TestReply（附带状态摘要）。
    /// 每一步之后等两边的状态摘要一致，结果写进日志（以 "[Coop] [T]" 开头）和 ModData/autotest/。
    /// </summary>
    internal static class AutoTest
    {
        public static string Role;
        public static int Slot = 9;
        public static int Port = 7790;
        public static bool Active => Role != null;
        /// <summary>开窗口看画面时放慢（等待时间和自动投票的延迟都乘这个数），方便截图。</summary>
        public static float Slow = 1f;

        private static bool _started;
        private static int _cmdId;
        private static readonly Dictionary<int, EventMsg> Replies = new Dictionary<int, EventMsg>();
        private static readonly List<string> Results = new List<string>();
        private static int _passed, _failed;
        private static int _rxItemData, _rxInvState;
        private static float _nextFpsCap;

        public static void ParseArgs()
        {
            string[] args;
            try { args = Environment.GetCommandLineArgs(); } catch { return; }
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-pst-test") Role = args[i + 1];
                else if (args[i] == "-pst-slot" && int.TryParse(args[i + 1], out int s)) Slot = s;
                else if (args[i] == "-pst-port" && int.TryParse(args[i + 1], out int p)) Port = p;
                else if (args[i] == "-pst-slow" && float.TryParse(args[i + 1], out float f)) Slow = Mathf.Max(1f, f);
            }
            if (Role != "host" && Role != "client") Role = null;
            if (!Active) return;
            Log($"自动测试模式：{Role}，槽位 {Slot}，端口 {Port}");
            CoopSession.On(MsgType.Event, m => OnEvent((EventMsg)m));
            CoopSession.On(MsgType.ItemData, _ => _rxItemData++);
            CoopSession.On(MsgType.InvState, _ => _rxInvState++);
        }

        public static void Update()
        {
            if (!Active) return;
            // 无窗口时游戏不限帧，会占满一个核；测试时限制在 30 帧
            if (Time.unscaledTime >= _nextFpsCap)
            {
                _nextFpsCap = Time.unscaledTime + 1f;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 30;
            }
        }

        /// <summary>由 CoopRunner 在主菜单第一次出现时调用，返回要用 StartCoroutine 运行的测试流程。</summary>
        public static IEnumerator Begin()
        {
            if (!Active || _started) return null;
            _started = true;
            return Role == "host" ? HostRun() : ClientRun();
        }

        // ═════════════ 主机：测试流程 ═════════════

        private static IEnumerator HostRun()
        {
            yield return Wait(() => MainMenuUIController.Instance != null, 60f);
            yield return Delay(3f);
            Log($"开房间（端口 {Port}）并读档槽位 {Slot}");
            if (!CoopSession.HostIp(Port)) { Record("开房间", false, CoopSession.StatusDetail); yield return Finish(); yield break; }
            NewGameData.Instance.saveSlot = Slot;
            NewGameData.Instance.saveFile = null;
            MainMenuUIController.Instance.StartNewGameClick();

            yield return Wait(() => CoopWorld.InStoreScene && StoreStation.Instance != null, 90f);
            Record("主机读档进店", CoopWorld.InStoreScene, Report());
            yield return Delay(3f);
            CloseMorningPanels();

            Log("等客机加入…");
            yield return Wait(() => CoopWorld.HostActive, 240f);
            Record("客机加入并载入主机的店", CoopWorld.HostActive, CoopSession.StatusDetail);
            if (!CoopWorld.HostActive) { yield return Finish(); yield break; }
            yield return Converge("加入后两边状态一致", 30f);

            // ── 空闲时不应该反复同步 ──
            yield return ClientDo("stats");
            yield return Delay(12f);
            yield return ClientDo("stats");
            int itemData = -1, invState = -1;
            var parts = (LastReply?.S2 ?? "").Split(',');
            if (parts.Length == 2) { int.TryParse(parts[0], out itemData); int.TryParse(parts[1], out invState); }
            // 主机上物品自己会随时间变化（例如酿酒 mod 的发酵），所以少量重发是正常的；这里只看是不是在不停地重发
            Record("空闲 12 秒没有不停地重发物品", itemData >= 0 && itemData <= 40 && invState <= 40, $"客机收到物品数据 {itemData} 次、格子状态 {invState} 次");
            yield return Converge("空闲后两边状态一致", 15f);

            // ── 物品 ──
            string moved = MoveSomething();
            Record("主机挪动一件物品", moved != null, moved ?? "找不到能挪的物品");
            if (moved != null) yield return Converge("主机挪物品后客机同步", 15f);

            yield return ClientDo("move");
            string cm = LastReply?.S;
            bool clientMoved = cm != null && cm.StartsWith("uid=");
            Record("客机挪动一件物品（发请求）", clientMoved, cm ?? "客机没回复");
            if (clientMoved)
            {
                int uid = int.Parse(cm.Substring(4, cm.IndexOf(' ') - 4));
                var target = LastReply.S2;
                yield return Wait(() => DescribeLoc(CoopWorld.FindItem(uid)) == target, 10f);
                Record("主机执行了客机的移动", DescribeLoc(CoopWorld.FindItem(uid)) == target, $"物品 {uid} 现在在 {DescribeLoc(CoopWorld.FindItem(uid))}，期望 {target}");
                yield return Converge("客机挪物品后两边一致", 15f);
            }

            // ── 开店、顾客、对话 ──
            if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN)
            {
                yield return ClientDo("shutter");
                yield return Wait(() => PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN, 15f);
                Record("客机开店", PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN, $"状态 {PlayerStore.Instance.storeState}");
                yield return Converge("开店后两边一致", 15f);
            }

            if (PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN)
            {
                yield return ClientDo("bell");
                yield return Wait(() => PlayerStore.Instance.currentClientInstance != null, 25f);
                var cur = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();
                Record("客机按铃叫来顾客", cur != null, cur != null ? $"{cur.identifier} '{cur.displayName}'" : "没有顾客");
                if (cur != null)
                {
                    yield return Delay(4f);
                    yield return Converge("顾客两边一致", 15f);
                    yield return Dialogue();
                    yield return Converge("对话后两边一致", 15f);

                    yield return ClientDo("bell");
                    yield return Wait(() => PlayerStore.Instance.currentClientInstance == null, 12f);
                    if (PlayerStore.Instance.currentClientInstance != null)
                    {
                        Log("顾客现在不能用铃送走，改由主机直接送走");
                        PlayerStore.Instance.DismissCurrentClient();
                        yield return Wait(() => PlayerStore.Instance.currentClientInstance == null, 10f);
                    }
                    Record("顾客离开", PlayerStore.Instance.currentClientInstance == null, "");
                    yield return Delay(3f);
                    yield return Converge("顾客离开后两边一致", 15f);
                }

                // ── 关店投票（客机发起，主机自动同意） ──
                // 店里有不能送走的顾客（例如安全检查员）时游戏本身不让关店：先由主机把顾客都打发走
                for (int i = 0; i < 6 && !StoreFlow.ShutterWouldClose(); i++)
                {
                    var c = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();
                    Log($"现在还不能关店（顾客 {(c != null ? c.identifier : "-")}），主机先送走顾客");
                    if (PlayerStore.Instance.currentClientInstance != null) PlayerStore.Instance.DismissCurrentClient();
                    yield return Delay(4f);
                }
                Record("可以关店了", StoreFlow.ShutterWouldClose(), "");
                yield return ClientDo("shutter");
                yield return Wait(() => PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN, 20f);
                Record("客机发起关店、投票通过后关店", PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN, $"状态 {PlayerStore.Instance.storeState}");
                yield return Delay(3f);
                yield return Converge("关店后两边一致", 20f);
            }

            // ── 出门（投票 → 客机先选背包 → 去配给站 → 回店） ──
            yield return GoOutside();

            // ── 结算换日 ──
            yield return EndDay();

            // ── 断线重连（由外部脚本关掉客机再重开） ──
            Log("等待断线测试：请关掉客机进程");
            yield return Wait(() => !CoopSession.IsConnected, 180f);
            Record("检测到客机掉线", !CoopSession.IsConnected, "");
            if (!CoopSession.IsConnected)
            {
                yield return Delay(2f);
                Record("主机进入等待重连", DisconnectFlow.HostWaiting, "");
                Log("等待客机重新加入");
                yield return Wait(() => CoopWorld.HostActive, 240f);
                Record("客机重新加入", CoopWorld.HostActive, "");
                if (CoopWorld.HostActive) yield return Converge("重连后两边一致", 30f);
            }

            yield return Finish();
        }

        private static IEnumerator Dialogue()
        {
            int advances = 0, choices = 0;
            for (int i = 0; i < 12; i++)
            {
                var d = DialogUIManager.Instance;
                if (d == null || PlayerStore.Instance.currentClientInstance == null) break;
                if (d.IsChoice())
                {
                    yield return ClientDo("choice", "0");
                    choices++;
                }
                else
                {
                    yield return ClientDo("advance");
                    advances++;
                }
                yield return Delay(1.5f);
                if (i % 4 == 3) yield return Converge($"对话第 {i + 1} 步两边一致", 10f);
            }
            Record("客机推进对话、选选项", true, $"推进 {advances} 次，选项 {choices} 次");
        }

        private static IEnumerator GoOutside()
        {
            yield return ClientDo("door");
            yield return Delay(3f);
            yield return ClientDo("pick", "0");
            var pick = LastReply?.S ?? "";
            Record("客机选背包", pick.StartsWith("ok"), pick);
            yield return Wait(MapOpen, 15f);
            Record("出门后打开地图", MapOpen(), "");
            yield return Converge("出门后两边一致", 15f);

            yield return ClientDo("travel", AfterhourLocation.COMMISSARY);
            yield return Wait(() => MapUIManager.Instance?.Current?.Id == AfterhourLocation.COMMISSARY, 20f);
            Record("客机提议去配给站、投票后到达", MapUIManager.Instance?.Current?.Id == AfterhourLocation.COMMISSARY, MapUIManager.Instance?.Current?.Id ?? "-");
            yield return Delay(3f);
            yield return Converge("到达配给站后两边一致", 15f);

            yield return ClientDo("return");
            yield return Wait(() => !MapOpen() && !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), 20f);
            Record("客机提议回店、投票后回店", !MapOpen() && !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), "");
            yield return Delay(4f);
            yield return Converge("回店后两边一致", 20f);
        }

        private static IEnumerator EndDay()
        {
            int day = StoreStation.Instance.dayCounter;
            yield return ClientDo("bedroll");
            yield return Wait(() => EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen, 10f);
            Record("客机点床铺，结算平板打开", EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen, "");
            if (EndOfDayUIManager.Instance == null || !EndOfDayUIManager.Instance.IsOpen) yield break;

            yield return ClientDo("endday");
            yield return Delay(2f);
            Record("客机准备后还没换日", StoreStation.Instance.dayCounter == day && StoreFlow.ReadyP2, $"P2 准备 = {StoreFlow.ReadyP2}");
            EndOfDayUIManager.Instance.OnEndDayButtonClick();
            Log("主机也准备了，开始换日");
            yield return Wait(() => StoreStation.Instance != null && StoreStation.Instance.dayCounter == day + 1 && CoopWorld.HostActive, 180f);
            Record("两人都准备后换日，客机载入新一天", StoreStation.Instance != null && StoreStation.Instance.dayCounter == day + 1 && CoopWorld.HostActive, Report());
            yield return Delay(3f);
            CloseMorningPanels();
            yield return Converge("新的一天两边一致", 30f);
        }

        private static IEnumerator Finish()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"自动测试结果：通过 {_passed}，失败 {_failed}");
            foreach (var r in Results) sb.AppendLine(r);
            Log(sb.ToString());
            try { ModHelper.WriteModDataFileText(ModInfo.Id, $"autotest/result_{DateTime.Now:yyyyMMdd_HHmmss}.txt", sb.ToString()); } catch { }
            Log("自动测试结束");
            if (CoopSession.IsConnected) CoopWorld.SendEvent(EventKind.TestCmd, a: 0, s: "finish");
            yield return Delay(2f);
        }

        // ═════════════ 等待和比较 ═════════════

        private static IEnumerator Converge(string step, float timeout)
        {
            float end = Time.unscaledTime + timeout;
            string mine = "", theirs = "";
            while (true)
            {
                yield return ClientDo("report");
                mine = Report();
                theirs = LastReply?.S2 ?? "(客机没回复)";
                if (mine == theirs) { Record(step, true, mine); yield break; }
                if (Time.unscaledTime > end) break;
                yield return Delay(1f);
            }
            Record(step, false, $"\n      主机 {mine}\n      客机 {theirs}");
            StateDump.Write("test_" + _failed);
            yield return ClientDo("dump", _failed.ToString());
        }

        private static EventMsg LastReply;

        private static IEnumerator ClientDo(string cmd, string arg = "")
        {
            LastReply = null;
            if (!CoopSession.IsConnected) yield break;
            int id = ++_cmdId;
            CoopWorld.SendEvent(EventKind.TestCmd, a: id, s: cmd, s2: arg);
            float end = Time.unscaledTime + 10f;
            while (!Replies.ContainsKey(id) && Time.unscaledTime < end && CoopSession.IsConnected) yield return null;
            if (Replies.TryGetValue(id, out var r)) { LastReply = r; Replies.Remove(id); }
            else Log($"客机没回复命令 {cmd}");
        }

        private static IEnumerator Wait(Func<bool> cond, float timeout)
        {
            float end = Time.unscaledTime + timeout;
            while (Time.unscaledTime < end)
            {
                bool ok;
                try { ok = cond(); } catch { ok = false; }
                if (ok) yield break;
                yield return null;
            }
        }

        private static IEnumerator Delay(float seconds)
        {
            float end = Time.unscaledTime + seconds * Slow;
            while (Time.unscaledTime < end) yield return null;
        }

        private static void Record(string step, bool ok, string detail)
        {
            if (ok) _passed++; else _failed++;
            string line = $"{(ok ? "通过" : "失败")}  {step}{(string.IsNullOrEmpty(detail) ? "" : "  — " + detail)}";
            Results.Add(line);
            Log(line);
        }

        private static void Log(string s) => CoopLog.Info("[T] " + s);

        // ═════════════ 两边共用 ═════════════

        /// <summary>状态摘要：两边应该完全一样。</summary>
        public static string Report()
        {
            try
            {
                var s = PlayerStore.Instance;
                var st = StoreStation.Instance;
                if (s == null || st == null || !CoopWorld.InStoreScene) return "（不在店里）";
                int n = 0;
                CoopWorld.ForEachItem((i, inv, r) => n++);
                var cur = s.currentClientInstance?.GetClientBlueprint();
                var map = MapUIManager.Instance;
                string loc = map != null && map.IsOutside ? map.Current.Id : MapOpen() ? "map" : "store";
                int stamps = s.commissaryData != null ? s.commissaryData.redeemedCredit : 0;
                return $"cash={s.playerCash} stamps={stamps} day={st.dayCounter} state={s.storeState} loc={loc} items={n} hash={ItemSync.WorldItemsHash():x8} cust={(cur != null ? cur.identifier : "-")}";
            }
            catch (Exception e) { return "（读状态出错 " + e.Message + "）"; }
        }

        private static bool MapOpen()
        {
            var m = MapUIManager.Instance;
            return m != null && m.mapPanel != null && m.mapPanel.activeSelf;
        }

        private static string DescribeLoc(GameItem item)
        {
            if (item == null) return "（不存在）";
            var r = CoopWorld.RefOf(item.parentInventory);
            CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
            return $"{r.Kind}:{r.Owner}@{x},{y}";
        }

        /// <summary>把一件物品从主库存/后仓挪到另一个格子。客机上这一步会被拦成请求。返回描述，或 null。</summary>
        private static string MoveSomething()
        {
            var grids = CoopWorld.FixedInventories()
                .Where(p => p.Item2 is GameGridInventory && (p.Item1.Kind == CoopWorld.InvMain || p.Item1.Kind == CoopWorld.InvBack))
                .ToList();
            foreach (var (fromRef, from) in grids)
            {
                foreach (var item in from.childItems.ToList())
                {
                    if (item == null || item.unitCount < 1) continue;
                    foreach (var (toRef, to) in grids)
                    {
                        if (to == from) continue;
                        var marker = ((GameGridInventory)to).TryFindOneValidInventorySlot(item, true);
                        if (marker == null || marker.targetItem != null || marker.numTransfer < item.unitCount) continue;
                        var shape = marker.itemGridShape;
                        string target = $"{toRef.Kind}:{toRef.Owner}@{shape.minX},{shape.minY}";
                        string desc = $"uid={item.uniqueId} {item.identifier} {DescribeLoc(item)} → {target}";
                        marker.TryAcceptOnce(-1);
                        return desc + "|" + target;
                    }
                }
            }
            return null;
        }

        private static void CloseMorningPanels()
        {
            try { StartOfDayUIManager.Instance?.HideUI(); } catch (Exception e) { Log("关早上面板出错 " + e.Message); }
        }

        // ═════════════ 消息 ═════════════

        private static void OnEvent(EventMsg m)
        {
            if (m.Kind == EventKind.TestReply && CoopSession.IsHost) { Replies[m.A] = m; return; }
            if (m.Kind != EventKind.TestCmd || !CoopSession.IsClient) return;
            // 推迟到下一帧执行，不在收消息的循环里动游戏
            CoopRunner.After(0f, () => ClientExecute(m.A, m.S, m.S2));
        }

        private static void ClientExecute(int id, string cmd, string arg)
        {
            string result = "ok";
            string extra = "";
            try
            {
                switch (cmd)
                {
                    case "report": break;
                    case "stats": extra = $"{_rxItemData},{_rxInvState}"; _rxItemData = 0; _rxInvState = 0; break;
                    case "dump": StateDump.Write("test_" + arg); break;
                    case "finish": Log("主机说测试结束"); return;
                    case "move":
                        {
                            string r = MoveSomething();
                            if (r == null) result = "找不到能挪的物品";
                            else { int bar = r.IndexOf('|'); result = r.Substring(0, bar); extra = r.Substring(bar + 1); }
                            break;
                        }
                    case "shutter": StoreShutterButton.Instance.OnClick(); break;
                    case "bell": UnityEngine.Object.FindObjectOfType<StoreBell>().RingBell(); break;
                    case "advance": DialogUIManager.Instance.OnAdvancePressed(); break;
                    case "choice": DialogUIManager.Instance.SelectChoice(int.Parse(arg)); break;
                    case "bedroll": UnityEngine.Object.FindObjectOfType<StoreBedroll>().OnClick(); break;
                    case "endday": EndOfDayUIManager.Instance.OnEndDayButtonClick(); break;
                    case "door":
                        UnityEngine.Object.FindObjectOfType<StoreDoor>().Clicked();
                        if (MapUIManager.Instance.confirmationPanel.activeSelf)
                        {
                            // 后仓有东西：先在自己这边弹确认框，确认后才发起投票
                            MapUIManager.Instance.OnGoOutsideConfirm();
                            result = "ok（确认了后仓提示）";
                        }
                        break;
                    case "pick": result = UI.ChoiceWindow.TestPick(int.Parse(arg)); break;
                    case "travel": MapUIManager.Instance.Travel(AfterhourLocation.Get(arg)); break;
                    case "return": MapUIManager.Instance.Return(); break;
                    default: result = "不认识的命令 " + cmd; break;
                }
            }
            catch (Exception e)
            {
                result = "出错 " + e.GetType().Name + ": " + e.Message;
                Log($"执行 {cmd} 出错: {e}");
            }
            if (cmd != "report") Log($"客机执行 {cmd} {arg} → {result}");
            CoopWorld.SendEvent(EventKind.TestReply, a: id, s: result, s2: cmd == "report" ? Report() : extra);
        }

        private static IEnumerator ClientRun()
        {
            yield return Wait(() => MainMenuUIController.Instance != null, 60f);
            yield return Delay(3f);
            Log($"加入 127.0.0.1:{Port}");
            for (int attempt = 1; attempt <= 40 && !CoopSession.IsConnected; attempt++)
            {
                if (CoopSession.IsActive && (CoopSession.State == SessionState.Failed || CoopSession.State == SessionState.Rejected))
                {
                    Log($"第 {attempt - 1} 次没连上：{CoopSession.StatusDetail}");
                    CoopSession.Leave("retry");
                    yield return Delay(1f);
                }
                if (!CoopSession.IsActive) CoopSession.JoinIp("127.0.0.1", Port);
                yield return Delay(4f);
            }
            Log(CoopSession.IsConnected ? "已连上主机" : "一直没连上主机");
        }

        internal static void OnVoteShown(int voteId, Action<int, bool> answer)
        {
            if (!Active) return;
            Log($"自动同意投票 #{voteId}");
            CoopRunner.After(1f * Slow, () => answer(voteId, true));
        }
    }
}
#endif
