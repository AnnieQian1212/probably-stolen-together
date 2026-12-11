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
        /// <summary>只跑某几段（加快排查），逗号分隔：trade, reconnect, confront, shotgun。</summary>
        public static string Only = "";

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
                else if (args[i] == "-pst-only") Only = args[i + 1];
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
            // 测试时静音（用户要求）。游戏应用设置时会把 AudioListener.volume 改回主音量，所以每帧检查；
            // 只改运行中的值，不写进游戏设置
            if (AudioListener.volume != 0f) AudioListener.volume = 0f;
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
            // 主菜单"联机"按钮：首页有"加入房间""创建房间"；点创建房间打开游戏自己的读档界面，摆一会儿给人看；关掉后回到首页
            UI.CoopPanel.Open();
            yield return Delay(1f);
            Record("联机按钮打开首页（加入房间、创建房间）", UI.CoopPanel.IsOpen && UI.CoopPanel.DevMainShown, $"联机面板 {UI.CoopPanel.IsOpen}");
            yield return Shot("coop_main");
            UI.CoopPanel.DevShowPickSlot();
            Record("创建房间打开游戏自己的读档界面", LoadGameUI.IsOpen && UI.CoopPanel.PickingSaveForRoom && !UI.CoopPanel.IsOpen,
                $"读档界面 {LoadGameUI.IsOpen}，选存档状态 {UI.CoopPanel.PickingSaveForRoom}，联机面板 {UI.CoopPanel.IsOpen}");
            string loadTitle = LoadScreenTitle();
            Record("读档界面标题是\"创建房间\"", loadTitle == L.T("main_host"), loadTitle);
            yield return Delay(2f);
            yield return Shot("save_picker");
            yield return Delay(6f);
            LoadGameUI.Close();
            yield return null;
            yield return Delay(1f);
            Record("关掉读档界面后回到联机首页", !UI.CoopPanel.PickingSaveForRoom && UI.CoopPanel.IsOpen && !LoadGameUI.IsOpen, $"联机面板 {UI.CoopPanel.IsOpen}，读档界面 {LoadGameUI.IsOpen}");
            Record("认得出备份文件是第几天", UI.CoopPanel.DayOfBackup("save_3_day197_20261127-192552.es3") == 197, UI.CoopPanel.DayOfBackup("save_3_day197_20261127-192552.es3").ToString());
            UI.CoopPanel.Close();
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

            yield return HudTest();
            // 两边各打开 F7 面板几秒（开窗口测试时可以直接看到"你：P1（主机）"那一行）
            UI.CoopPanel.Open();
            yield return ClientDo("panel", "open");
            Record("两边都能打开联机面板", UI.CoopPanel.IsOpen && LastReply?.S2 == "open", $"主机 {UI.CoopPanel.IsOpen} / 客机 {LastReply?.S2}");
            yield return Delay(6f);
            UI.CoopPanel.Close();
            yield return ClientDo("panel", "close");

            if (Only != "")
            {
                // 只跑指定的几段（逗号分隔，按顺序）：trade, reconnect, confront, shotgun
                Log("只测：" + Only);
                if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN)
                {
                    yield return ClientDo("shutter");
                    yield return Wait(() => PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN, 15f);
                    yield return Delay(3f);
                }
                foreach (var step in Only.Split(','))
                {
                    switch (step.Trim())
                    {
                        case "trade": yield return Trade(); break;
                        case "reconnect": yield return MidBusinessReconnect(); break;
                        case "confront": yield return ConfrontTest(); break;
                        case "shotgun": yield return ShotgunTest(); break;
                        case "evening": yield return Evening(); break;
                        case "extras": yield return Extras(); break;
                        case "v020": yield return V020Tests(); break;
                        case "v020more": yield return V020MoreTests(); break;
                        case "latency": yield return LatencyTest(); break;
                        case "direct": yield return DirectTests(); break;
                        case "scanners": yield return ScannerHopperTests(); break;
                        case "customers": yield return SpecialCustomerTests(); break;
                        case "v101": yield return V101Tests(); break;
                        case "gameover": yield return GameOverTest(); break;
                        default: Log("不认识的步骤 " + step); break;
                    }
                }
                yield return Finish();
                yield break;
            }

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

                // ── 交易平板和议价 ──
                yield return Trade();

                // ── 营业中、店里有顾客时断线重连（由外部脚本关掉客机再重开） ──
                yield return MidBusinessReconnect();

                // ── 当面质问、霰弹枪（客机操作，主机执行） ──
                yield return ConfrontTest();
                yield return ShotgunTest();

                // ── 0.2.0：使用物品交给主机、健康和声望同步、放大镜界面在客机、送走顾客按钮 ──
                yield return V020Tests();
                yield return V020MoreTests();
                yield return LatencyTest();
                yield return DirectTests();
                yield return ScannerHopperTests();
                yield return V101Tests();
                yield return SpecialCustomerTests();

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

            // ── 结局：两边都显示（放在最后，结局后不再继续玩） ──
            yield return GameOverTest();

            // ── 客机离开主机世界后清干净（主机退出后客机再开新游戏不会变成"死店"）；之后客机就不在联机世界里了，放在最后 ──
            yield return ClientDo("leaveworld");
            Record("客机离开主机世界后单例清掉、不再算客机世界", LastReply?.S2 == "clientworld=False", LastReply?.S2 ?? "(客机没回复)");

            yield return Finish();
        }

        // ═════════════ 0.2.0 新增 ═════════════

        private static IEnumerator V020Tests()
        {
            Log("── 0.2.0：使用物品、玩家状态同步、工具界面、送走顾客 ──");
            PlayerStore.Instance.RemoveNotOwnedItemFromTable(); // 测试用的东西要放到柜台上：先清掉顾客摆的东西（柜台满了会放不下）

            // 1. 客机用绷带：主机执行（以前只在客机本地生效）
            var hd = PlayerStore.Instance.healthData;
            hd.woundState = Math.Max(hd.woundState, 2);
            hd.isWoundStable = false;
            var bandage = DirectoryMaster.Item("bandage_item");
            bool added = bandage != null && PlayerStore.Instance.TryAddDirectSellingItemToTable(bandage, true);
            Record("主机在柜台上放一卷绷带（测试用）", added, bandage != null ? $"uid={bandage.uniqueId}" : "造不出绷带");
            if (added)
            {
                int bid = bandage.uniqueId;
                yield return Delay(2f);
                yield return ClientDo("activate", bid.ToString());
                yield return Wait(() => CoopWorld.FindItem(bid) == null, 6f);
                Record("客机用绷带：主机上执行（绷带用掉、伤口稳住）", CoopWorld.FindItem(bid) == null && hd.isWoundStable, $"绷带还在 {CoopWorld.FindItem(bid) != null}，伤口稳住 {hd.isWoundStable}");
                yield return Delay(1.5f);
                yield return ClientDo("health");
                Record("客机的健康状态跟着主机变", LastReply?.S2 == "stable", LastReply?.S2 ?? "(客机没回复)");
                yield return Converge("用绷带后两边一致", 15f);
            }

            // 2. 声望白天变化传到客机
            var rep = PlayerStore.Instance.storeReputations?.FirstOrDefault(r => r != null);
            if (rep != null)
            {
                rep.ModReputationRaw(3);
                yield return Delay(1.5f);
                yield return ClientDo("rep", rep.factionId);
                Record("声望变化马上传到客机", LastReply?.S2 == rep.GetReputation().ToString(), $"主机 {rep.GetReputation()} / 客机 {LastReply?.S2}");
                rep.ModReputationRaw(-3);
            }

            // 3. 客机用放大镜：界面开在客机上，不弹在主机
            PlayerStore.Instance.RemoveNotOwnedItemFromTable();
            yield return Delay(1f);
            var mag = DirectoryMaster.Item("magnifier");
            var cig = PreBuiltItemHelper.FakeCigarette();
            bool magOk = mag != null && GraphUtils.TryAcceptAll(EmporiumEntry.Instance.invElement, mag) == 0; // 放大镜放进主机的格子（工具放不上柜台）
            bool cigOk = PlayerStore.Instance.TryAddDirectSellingItemToTable(cig, false);
            Record("主机在柜台上放放大镜和一包烟（测试用）", magOk && cigOk, $"放大镜 {magOk}，烟 {cigOk}");
            if (magOk && cigOk)
            {
                yield return Delay(2f);
                yield return ClientDo("magnify", $"{mag.uniqueId},{cig.uniqueId}");
                Record("客机用放大镜：界面开在客机上", LastReply?.S2 == "client-open", LastReply?.S2 ?? "(客机没回复)");
                bool hostOpened = InspectionUIManager.Instance != null && ReferenceEquals(InspectionUIManager.Instance.currentInspectingItem, cig);
                Record("主机这边没有弹出鉴定界面", !hostOpened, hostOpened ? "主机弹了" : "");
            }
            if (mag != null) { try { mag.Destroy(); } catch { } }
            PlayerStore.Instance.RemoveNotOwnedItemFromTable();
            yield return Delay(2f);

            // 4. 客机点"送走顾客"
            yield return EnsureCustomer();
            var c = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();
            if (c != null && c.dismissable)
            {
                yield return Delay(2f);
                yield return ClientDo("dismissbtn");
                yield return Wait(() => PlayerStore.Instance.currentClientInstance == null, 10f);
                Record("客机点送走顾客，主机上顾客离开", PlayerStore.Instance.currentClientInstance == null, c.identifier);
            }
            else Log("现在的顾客不能送走，跳过送走按钮的测试");
            yield return Delay(2f);
        }

        /// <summary>主机在外面时客机掉线重进：客机要跟到同一个地点（由外部脚本关掉客机再重开）。</summary>
        private static IEnumerator OutsideReconnect()
        {
            if (MapUIManager.Instance == null || !MapUIManager.Instance.IsOutside) yield break;
            yield return Delay(3f);
            Log("等待外出断线测试：请关掉客机进程");
            yield return Wait(() => !CoopSession.IsConnected, 120f);
            if (CoopSession.IsConnected) { Record("外出时检测到客机掉线", false, "外部脚本没有关客机"); yield break; }
            yield return Wait(() => CoopWorld.HostActive, 240f);
            Record("主机在外面时客机重新加入", CoopWorld.HostActive, "");
            if (!CoopWorld.HostActive) yield break;
            yield return Delay(6f);
            yield return ClientDo("where");
            string here = MapUIManager.Instance?.Current?.Id ?? "-";
            Record("重新加入后客机跟到主机所在的地点", LastReply?.S2 == here, $"主机 {here} / 客机 {LastReply?.S2}");
            yield return Converge("外出时重连后两边一致", 30f);
        }

        /// <summary>主机造一件属于自己的物品放进主背包（放不下就放后仓）。</summary>
        private static GameItem SpawnOwned(string id) => SpawnOwnedItem(DirectoryMaster.Item(id));

        private static GameItem SpawnOwnedItem(GameItem it)
        {
            if (it == null) return null;
            it.EnableTag("IS_OWNED_TAG");
            var e = EmporiumEntry.Instance;
            if (GraphUtils.TryAcceptAll(e.invElement, it) == 0) return it;
            if (GraphUtils.TryAcceptAll(e.backInvinvElement, it) == 0) return it;
            try { it.Destroy(); } catch { }
            return null;
        }

        private static string InvSig(GameInventory inv)
        {
            var parts = new List<string>();
            foreach (var it in inv.childItems)
            {
                if (it == null) continue;
                CoopWorld.ReadPos(it, out int x, out int y, out int o, out bool f);
                parts.Add($"{it.uniqueId}:{x},{y},{o}");
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        private static IEnumerator V020MoreTests()
        {
            Log("── 0.2.0：刮刮乐、标签机、全部取出、整理、整组挪动、配给站兑换 ──");

            // 刮刮乐：客机激活 → 主机重抽后让客机打开；刮开由主机记
            var sc = SpawnOwned("scratcher");
            Record("主机造一张刮刮乐（测试用）", sc != null, sc != null ? $"uid={sc.uniqueId}" : "放不下");
            if (sc != null)
            {
                yield return Delay(2f);
                yield return ClientDo("activate", sc.uniqueId.ToString());
                yield return Delay(2f);
                yield return ClientDo("scratcherui");
                Record("客机激活刮刮乐：界面开在客机上", LastReply?.S2 == sc.uniqueId.ToString(), LastReply?.S2 ?? "(客机没回复)");
                bool hostUi = ScratcherUIManager.Instance != null && ScratcherUIManager.Instance.ui != null && ScratcherUIManager.Instance.ui.activeSelf;
                Record("主机这边没有打开刮刮乐", !hostUi, "");
                yield return ClientDo("scratchall");
                yield return Wait(() => !sc.IsTag("SCRATCHER_NEW_TAG") && sc.GetTagReadonly("SCRATCHER_STATE1").GetInt() == 1
                    && sc.GetTagReadonly("SCRATCHER_STATE2").GetInt() == 1 && sc.GetTagReadonly("SCRATCHER_STATE3").GetInt() == 1, 8f);
                Record("客机刮开三格：主机上记下了", sc.GetTagReadonly("SCRATCHER_STATE3").GetInt() == 1 && !sc.IsTag("SCRATCHER_NEW_TAG"),
                    $"格 {sc.GetTagReadonly("SCRATCHER_STATE1").GetInt()}{sc.GetTagReadonly("SCRATCHER_STATE2").GetInt()}{sc.GetTagReadonly("SCRATCHER_STATE3").GetInt()}，新票 {sc.IsTag("SCRATCHER_NEW_TAG")}");
                yield return ClientDo("closescratcher");
                if (sc.IsTag("LOTTERY_IS_WINNING_TAG"))
                {
                    int cash = PlayerStore.Instance.playerCash;
                    int scId = sc.uniqueId;
                    yield return Delay(1.5f);
                    yield return ClientDo("activate", scId.ToString());
                    yield return Wait(() => CoopWorld.FindItem(scId) == null, 6f);
                    Record("客机兑奖：主机加钱、票用掉", CoopWorld.FindItem(scId) == null && PlayerStore.Instance.playerCash > cash, $"钱 {cash} → {PlayerStore.Instance.playerCash}");
                }
                else
                {
                    Log("这张没中奖，跳过兑奖");
                    try { sc.Destroy(); } catch { }
                }
                yield return Converge("刮刮乐之后两边一致", 15f);
            }

            // 红标签机、蓝标签机：界面开在客机，改的标签和名字主机上也改了
            var lab = SpawnOwned("labeler");
            var blue = SpawnOwned("labeler_blue");
            var cig = PreBuiltItemHelper.FakeCigarette();
            cig.EnableTag("IS_OWNED_TAG");
            bool cigOk = GraphUtils.TryAcceptAll(EmporiumEntry.Instance.invElement, cig) == 0 || GraphUtils.TryAcceptAll(EmporiumEntry.Instance.backInvinvElement, cig) == 0;
            Record("主机造标签机、蓝标签机和一包烟（测试用）", lab != null && blue != null && cigOk, $"标签机 {lab != null}，蓝标签机 {blue != null}，烟 {cigOk}");
            if (lab != null && cigOk && LabelerHelper.GetEditableLabelCount(cig) > 0)
            {
                yield return Delay(2f);
                yield return ClientDo("labelset", $"{lab.uniqueId},{cig.uniqueId}");
                var p = (LastReply?.S2 ?? "").Split(':');
                if (p.Length == 2 && int.TryParse(p[0], out int fi))
                {
                    yield return Wait(() => fi < cig.itemFeatures.Count && cig.itemFeatures[fi].fakeCondition?.identifier == p[1], 6f);
                    Record("红标签机：界面开在客机，改的标签主机上也改了", fi < cig.itemFeatures.Count && cig.itemFeatures[fi].fakeCondition?.identifier == p[1],
                        $"客机 {p[1]} / 主机 {(fi < cig.itemFeatures.Count ? cig.itemFeatures[fi].fakeCondition?.identifier : "-")}");
                }
                else Record("红标签机：界面开在客机，改的标签主机上也改了", false, LastReply?.S2 ?? "(客机没回复)");
            }
            if (blue != null && cigOk)
            {
                yield return Delay(1f);
                yield return ClientDo("rename", $"{blue.uniqueId},{cig.uniqueId},测试名字");
                yield return Wait(() => cig.IsTag("CUSTOM_NAME_TAG") && cig.GetTagReadonly("CUSTOM_NAME_TAG").GetString() == "测试名字", 6f);
                Record("蓝标签机：客机改的名字主机上也改了", cig.IsTag("CUSTOM_NAME_TAG") && cig.GetTagReadonly("CUSTOM_NAME_TAG").GetString() == "测试名字", LastReply?.S2 ?? "");
                yield return ClientDo("clearname");
                yield return Wait(() => !cig.IsTag("CUSTOM_NAME_TAG"), 6f);
                Record("蓝标签机：客机清掉名字，主机上也清掉了", !cig.IsTag("CUSTOM_NAME_TAG"), "");
            }
            foreach (var t in new[] { lab, blue }) if (t != null) { try { t.Destroy(); } catch { } }
            try { cig.Destroy(); } catch { }
            yield return Converge("标签机之后两边一致", 15f);

            // 右键"全部取出"：由主机取，两件都取出来
            var pack = SpawnOwned("fanny_pack");
            GameInventory packInv = pack != null ? CoopWorld.ContentOf(pack, 0) : null;
            int inside = 0;
            if (packInv != null)
                for (int i = 0; i < 2; i++)
                {
                    var b = DirectoryMaster.Item("bandage_item");
                    b.EnableTag("IS_OWNED_TAG");
                    if (GraphUtils.TryAcceptAll(packInv, b) == 0) inside++;
                }
            Record("主机造一个腰包、里面放两卷绷带（测试用）", pack != null && inside == 2, $"腰包 {pack != null}，里面 {inside} 件");
            if (pack != null && inside == 2)
            {
                yield return Delay(2.5f);
                yield return ClientDo("unload", pack.uniqueId.ToString());
                yield return Wait(() => packInv.childItems.Count == 0, 8f);
                Record("客机右键全部取出：主机上两件都取出来了", packInv.childItems.Count == 0, $"腰包里还剩 {packInv.childItems.Count} 件");
                yield return Converge("全部取出后两边一致", 15f);
            }

            // 右键整理 / 撤销整理：由主机整理
            var main = EmporiumEntry.Instance.invElement as GameGridInventory;
            if (main != null && InventorySortHelper.CanSort(main))
            {
                string before = InvSig(main);
                yield return ClientDo("sort");
                yield return Wait(() => InvSig(main) != before, 8f);
                // 背包本来就是整理好的时候整理后不会变：这种情况只看两边是否一致
                if (InvSig(main) != before) Record("客机整理主背包：主机上整理了", true, "");
                else Log("主背包本来就是整理好的，整理后没有变化");
                yield return Converge("整理后两边一致", 15f);
                yield return ClientDo("unsort");
                yield return Wait(() => InvSig(main) == before, 8f);
                Record("客机撤销整理：主机上恢复了", InvSig(main) == before, "");
                yield return Converge("撤销整理后两边一致", 15f);
            }
            else Log("主背包现在不能整理，跳过");

            // 多选整组挪动（同一个格子里平移）：由主机挪
            if (pack != null)
            {
                CoopWorld.ReadPos(pack, out int x0, out int y0, out _, out _);
                yield return ClientDo("groupmove", pack.uniqueId.ToString());
                var g = (LastReply?.S2 ?? "").Split(',');
                if (g.Length == 2 && int.TryParse(g[0], out int tx) && int.TryParse(g[1], out int ty))
                {
                    yield return Wait(() => { CoopWorld.ReadPos(pack, out int x, out int y, out _, out _); return x == tx && y == ty; }, 8f);
                    CoopWorld.ReadPos(pack, out int x1, out int y1, out _, out _);
                    Record("客机多选整组挪动：主机上挪到了同一个位置", x1 == tx && y1 == ty, $"原来 ({x0},{y0})，客机要挪到 ({tx},{ty})，主机现在 ({x1},{y1})");
                }
                else Log("客机那边找不到能挪的空位，跳过整组挪动：" + (LastReply?.S2 ?? ""));
                yield return Converge("整组挪动后两边一致", 15f);
                try { pack.Destroy(); } catch { }
                yield return Delay(1.5f);
            }

            // 配给站"兑换全部食品券"：由主机兑
            // 用游戏造真食品券的方法（直接从目录拿的没有真伪特征，兑换时游戏自己会出错）
            var s1 = SpawnOwnedItem(PreBuiltItemHelper.CreateStamp());
            var s2 = SpawnOwnedItem(PreBuiltItemHelper.CreateStamp());
            if (s1 != null && s2 != null && PlayerStore.Instance.commissaryData != null)
            {
                int credit = PlayerStore.Instance.commissaryData.redeemedCredit;
                int id1 = s1.uniqueId, id2 = s2.uniqueId;
                yield return Delay(2f);
                yield return ClientDo("redeemstamps");
                yield return Wait(() => PlayerStore.Instance.commissaryData.redeemedCredit > credit || (CoopWorld.FindItem(id1) == null && CoopWorld.FindItem(id2) == null), 8f);
                Record("客机兑换全部食品券：主机上兑了", PlayerStore.Instance.commissaryData.redeemedCredit > credit || CoopWorld.FindItem(id1) == null,
                    $"代币 {credit} → {PlayerStore.Instance.commissaryData.redeemedCredit}");
                foreach (var id in new[] { id1, id2 }) { var it = CoopWorld.FindItem(id); if (it != null) { try { it.Destroy(); } catch { } } }
                yield return Converge("兑换食品券后两边一致", 15f);
            }
            else Log("造不出食品券，跳过兑换");
        }

        /// <summary>
        /// 操作延迟：客机挪东西本机马上到位（预先执行）、主机跟着挪；主机挪东西客机多快看到。
        /// 用时写进结果（含网络往返，测试时本机两个窗口走 Steam 中继，往返见左上角）。
        /// </summary>
        private static IEnumerator LatencyTest()
        {
            Log($"── 操作延迟（当前往返 {CoopSession.PingMs} ms） ──");
            var a = SpawnOwned("bandage_item");
            var b = SpawnOwned("bandage_item");
            Record("主机造两卷绷带（测试用）", a != null && b != null, "");
            if (a == null || b == null) yield break;
            yield return Delay(2.5f);

            // 客机挪：本机马上到位，主机跟着挪
            var sw = System.Diagnostics.Stopwatch.StartNew();
            yield return ClientDo("predmove", a.uniqueId.ToString());
            var t = (LastReply?.S2 ?? "").Split(',');
            if (t.Length == 3 && int.TryParse(t[0], out int tx) && int.TryParse(t[1], out int ty))
            {
                Record("客机挪东西：本机马上就到了新位置（不等主机）", t[2] == "instant", LastReply?.S2);
                yield return Wait(() => { CoopWorld.ReadPos(a, out int x, out int y, out _, out _); return x == tx && y == ty; }, 5f);
                CoopWorld.ReadPos(a, out int ax, out int ay, out _, out _);
                Record("客机挪东西：主机跟着挪到同一个位置", ax == tx && ay == ty, $"从发命令到主机挪好 {sw.ElapsedMilliseconds} ms（含发命令的单程）");
                yield return Delay(1.5f);
                yield return ClientDo("pos", a.uniqueId.ToString());
                Record("主机确认后客机没有被拉回旧位置", LastReply?.S2 == $"{tx},{ty}", $"客机 {LastReply?.S2} / 主机 {ax},{ay}");
            }
            else Record("客机挪东西：本机马上就到了新位置（不等主机）", false, LastReply?.S2 ?? "(客机没回复)");

            // 主机挪：客机多快看到
            var inv = b.parentInventory;
            CoopWorld.ReadPos(b, out int bx, out int by, out int bo, out bool bf);
            SlotMarker marker = null;
            int nx = -1, ny = -1;
            for (int yy = 0; yy < 12 && marker == null; yy++)
                for (int xx = 0; xx < 16; xx++)
                {
                    if (Math.Abs(xx - bx) < 2 && Math.Abs(yy - by) < 2) continue;
                    var shape = new GridShapeBuilder(b.modifiedShape).SetTransform(xx, yy, bf, bo).Build();
                    var m = inv.TryInventorySlot(b, b.unitCount, shape, null);
                    if (m != null && m.IsValid()) { marker = m; nx = xx; ny = yy; break; }
                }
            if (marker != null)
            {
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                marker.TryAcceptOnce(b.unitCount);
                string seen = "";
                for (int i = 0; i < 20; i++)
                {
                    yield return ClientDo("pos", b.uniqueId.ToString());
                    seen = LastReply?.S2 ?? "";
                    if (seen == $"{nx},{ny}") break;
                }
                Record("主机挪东西：客机看到了", seen == $"{nx},{ny}", $"{sw2.ElapsedMilliseconds} ms 内看到（含一次查询往返）");
            }
            foreach (var it in new[] { a, b }) { try { it.Destroy(); } catch { } }
            yield return Converge("操作延迟测试后两边一致", 15f);
        }

        /// <summary>电脑订单、电话占线、主机拿着时客机拖会弹回、拖进机器和垃圾桶不先放。</summary>
        private static IEnumerator DirectTests()
        {
            Log("── 电脑订单、电话占线、主机拿着时客机去拖、拖进机器和垃圾桶 ──");

            // 电脑订单：主机加一个要一卷绷带的订单，客机在电脑上点交付
            var store = PlayerStore.Instance;
            var bandage = SpawnOwned("bandage_item");
            var req = new StoreRequest
            {
                title = "Coop test", id = "coop_test_request", description = "", requestedItem = "bandage_item", requiredItem = "bandage_item",
                requiredItemCount = 1, creditReward = 10, reputationReward = 0, factionId = "FACTION_LOWER_LEVEL", duration = 3,
            };
            if (store.storeRequests == null) store.storeRequests = new List<StoreRequest>();
            store.storeRequests.Add(req);
            Record("主机加一个电脑订单、造一卷绷带（测试用）", bandage != null && req.CanFillRequest(), "");
            if (bandage != null && req.CanFillRequest())
            {
                int cash = store.playerCash;
                int Bandages() => EmporiumEntry.Instance.GetAllOwnedItems().Count(x => x != null && x.identifier == "bandage_item");
                int bandagesBefore = Bandages();
                int idx = store.storeRequests.IndexOf(req);
                yield return Delay(2f);   // 订单列表同步到客机
                yield return ClientDo("fillrequest", idx.ToString());
                yield return Wait(() => !store.storeRequests.Contains(req), 6f);
                Record("客机在电脑上交付订单：主机上交付了（订单消失、加钱、绷带用掉）",
                    !store.storeRequests.Contains(req) && store.playerCash == cash + 10 && Bandages() == bandagesBefore - 1,
                    $"订单还在 {store.storeRequests.Contains(req)}，钱 {cash} → {store.playerCash}，绷带 {bandagesBefore} → {Bandages()}");
                yield return Delay(1.5f);
                yield return ClientDo("requestcount");
                Record("客机的订单列表跟着主机变", LastReply?.S2 == store.storeRequests.Count.ToString(), $"主机 {store.storeRequests.Count} / 客机 {LastReply?.S2}");
            }
            store.storeRequests.Remove(req);
            if (bandage != null) { try { bandage.Destroy(); } catch { } }

            // 电话占线：主机先打着电话，客机再拨号，主机的电话不能被挂断
            long number = AnswerableNumber();
            var pm = PhoneUIManager.Instance;
            if (number != 0 && pm != null)
            {
                pm.OpenUI();
                pm.AutoCall(number);
                yield return Wait(() => PhoneSync.IsTalking(pm), 6f);
                var talkingTo = pm.currentPhoneClient;
                Record("主机自己打通一个电话（测试用）", PhoneSync.IsTalking(pm), $"号码 {number}");
                if (PhoneSync.IsTalking(pm))
                {
                    yield return Delay(1.5f);
                    yield return ClientDo("call", number.ToString());
                    yield return Delay(2.5f);
                    Record("主机通话时客机拨号：主机的电话没有被挂断", PhoneSync.IsTalking(pm) && ReferenceEquals(pm.currentPhoneClient, talkingTo), "");
                }
                pm.StopCall();
                pm.CloseUI();
                yield return ClientDo("phoneclose");
                yield return Delay(1.5f);
            }
            else Log("没有会接的电话号码，跳过占线测试");

            // 主机拿着一件东西时客机去拖：客机先放了，主机拒绝，1.5 秒内弹回
            var held = SpawnOwned("bandage_item");
            if (held != null)
            {
                yield return Delay(2.5f);
                CoopWorld.ReadPos(held, out int hx, out int hy, out _, out _);
                ItemSync.HostMayGrab(held);   // 和主机开始拖动时一样：记成主机拿着
                yield return ClientDo("predmove", held.uniqueId.ToString());
                string first = LastReply?.S2 ?? "";
                yield return Delay(3f);
                yield return ClientDo("pos", held.uniqueId.ToString());
                CoopWorld.ReadPos(held, out int hx2, out int hy2, out _, out _);
                Record("主机拿着时客机去拖：主机上没动", hx2 == hx && hy2 == hy, $"主机 ({hx},{hy}) → ({hx2},{hy2})");
                Record("主机拿着时客机去拖：客机那边弹回原处", LastReply?.S2 == $"{hx},{hy}", $"客机先放到 {first}，现在 {LastReply?.S2}");
                ItemSync.HostReleased(held);
                try { held.Destroy(); } catch { }
            }

            // 拖进机器、垃圾桶：客机不先放（等主机）
            var probe = SpawnOwned("bandage_item");
            var machine = FindByIdentifier("blender");
            if (probe != null)
            {
                yield return Delay(2.5f);
                yield return ClientDo("predcheck", $"{probe.uniqueId},trash");
                Record("拖进垃圾桶：客机不先放", (LastReply?.S2 ?? "").StartsWith("no:"), LastReply?.S2 ?? "(客机没回复)");
                if (machine != null)
                {
                    yield return ClientDo("predcheck", $"{probe.uniqueId},{machine.uniqueId}");
                    Record("拖进机器（搅拌机）：客机不先放", (LastReply?.S2 ?? "").StartsWith("no:"), LastReply?.S2 ?? "(客机没回复)");
                }
                yield return ClientDo("predcheck", $"{probe.uniqueId},main");
                Record("拖进主背包：客机先放", LastReply?.S2 == "yes", LastReply?.S2 ?? "(客机没回复)");
                try { probe.Destroy(); } catch { }
            }
            yield return Converge("这几项测试后两边一致", 15f);
        }

        /// <summary>一个物品放进主背包，放不下就放后仓；返回它所在的格子是否成功。</summary>
        private static bool PutOwned(GameItem it)
        {
            if (it == null) return false;
            it.EnableTag("IS_OWNED_TAG");
            var e = EmporiumEntry.Instance;
            return GraphUtils.TryAcceptAll(e.invElement, it) == 0 || GraphUtils.TryAcceptAll(e.backInvinvElement, it) == 0;
        }

        /// <summary>造一粒咖啡因药丸，实际是街头标准，标签写成实验室纯度（扫描仪能匹配、能质问）。</summary>
        private static GameItem MislabeledPill()
        {
            var pill = DirectoryMaster.Item("caffeine_pill");
            if (pill == null) return null;
            ChemicalProductHelper.SetPurityFeature(pill, ItemConditionList.CreateStreetStandard(), ItemConditionList.CreateLabPure());
            var f = ChemicalProductHelper.GetChemicalFeature(pill);
            if (f != null) f.isFeatureMatch = false;
            return pill;
        }

        /// <summary>化学扫描仪、水质扫描仪、水质试纸（匹配、质问），料斗"立即转移"，吸粪机器人。</summary>
        private static IEnumerator ScannerHopperTests()
        {
            Log("── 扫描仪、试纸、料斗、吸粪机器人 ──");

            // 化学扫描仪：匹配（自己的药丸）
            var pill = MislabeledPill();
            if (pill != null && PutOwned(pill))
            {
                yield return Delay(2.5f);
                yield return ClientDo("scan", $"chemmatch,{pill.uniqueId}");
                var f = ChemicalProductHelper.GetChemicalFeature(pill);
                yield return Wait(() => f.IsExposed() && f.realCondition?.identifier == f.fakeCondition?.identifier, 6f);
                Record("客机用化学扫描仪匹配标签：主机上揭穿并改好标签", f.IsExposed() && f.realCondition?.identifier == f.fakeCondition?.identifier,
                    $"揭穿 {f.IsExposed()}，真 {f.realCondition?.identifier} / 标签 {f.fakeCondition?.identifier}");
                try { pill.Destroy(); } catch { }
            }
            else Record("造一粒标签不对的药丸（测试用）", false, "造不出或放不下");

            // 水质扫描仪：匹配（自己的一瓶水，标签写高质量、实际普通）
            var water = WaterPremadeHelper.BaseWaterAsHQWater("bottled_water");
            if (water != null && PutOwned(water))
            {
                yield return Delay(2.5f);
                yield return ClientDo("scan", $"watermatch,{water.uniqueId}");
                var wf = WaterFeatureHelper.GetWaterFeature(water);
                yield return Wait(() => wf.IsExposed(), 6f);
                Record("客机用水质扫描仪匹配标签：主机上揭穿了", wf.IsExposed(), $"标签纯度 {wf.customIntValue1}，实际 {WaterHelper.GetWaterPurity(water)}");
                try { water.Destroy(); } catch { }
            }
            else Record("造一瓶标签不对的水（测试用）", false, "造不出或放不下");

            // 水质试纸：客机用在一瓶水上（本机看结果、主机记下试纸），再在试纸界面里匹配
            var strip = DirectoryMaster.Item("water_test_strip");
            var w2 = WaterPremadeHelper.BaseWaterAsHQWater("bottled_water");
            if (strip != null && w2 != null && PutOwned(strip) && PutOwned(w2))
            {
                yield return Delay(2.5f);
                yield return ClientDo("strip", $"{strip.uniqueId},{w2.uniqueId}");
                Record("客机用水质试纸：试纸界面开在客机上", LastReply?.S2 == "open", LastReply?.S2 ?? "(客机没回复)");
                yield return Wait(() => strip.IsTag("IS_SPENT") && strip.GetTagReadonly("ASSOCIATED_ITEM_ID").GetInt() == w2.uniqueId, 6f);
                Record("客机用水质试纸：主机上试纸用掉、记下了是哪瓶水", strip.IsTag("IS_SPENT") && strip.GetTagReadonly("ASSOCIATED_ITEM_ID").GetInt() == w2.uniqueId,
                    $"用掉 {strip.IsTag("IS_SPENT")}，水质 {strip.GetTagReadonly("TEST_WATER_QUALITY").GetInt()}");
                var wf2 = WaterFeatureHelper.GetWaterFeature(w2);
                yield return Wait(() => wf2.IsExposed(), 6f);
                Record("客机在试纸界面里匹配标签：主机上揭穿了", wf2.IsExposed(), "");
            }
            foreach (var it in new[] { strip, w2 }) if (it != null) { try { it.Destroy(); } catch { } }

            // 质问（化学、水）：东西放在柜台上（不是自己的），要有顾客
            yield return EnsureCustomer();
            if (PlayerStore.Instance.currentClientInstance != null)
            {
                yield return Delay(4f);
                PlayerStore.Instance.RemoveNotOwnedItemFromTable();
                var cp = MislabeledPill();
                bool onTable = cp != null && PlayerStore.Instance.TryAddDirectSellingItemToTable(cp, false, ignorePerk: true);
                if (onTable)
                {
                    yield return Delay(2.5f);
                    yield return ClientDo("scan", $"chemconfront,{cp.uniqueId}");
                    yield return Wait(() => cp.IsTag("ALREADY_CONFRONTED_TAG"), 6f);
                    Record("客机用化学扫描仪当面质问：主机上执行了（揭穿、记为已质问）", cp.IsTag("ALREADY_CONFRONTED_TAG") && ChemicalProductHelper.GetChemicalFeature(cp).IsExposed(), "");
                    yield return Delay(4f);
                }
                else Record("柜台上放一粒标签不对的药丸（测试用）", false, "放不下");
                PlayerStore.Instance.RemoveNotOwnedItemFromTable();
                var cw = WaterPremadeHelper.BaseWaterAsHQWater("bottled_water");
                bool wOnTable = cw != null && PlayerStore.Instance.TryAddDirectSellingItemToTable(cw, false, ignorePerk: true);
                if (wOnTable)
                {
                    yield return Delay(2.5f);
                    yield return ClientDo("scan", $"waterconfront,{cw.uniqueId}");
                    yield return Wait(() => cw.IsTag("ALREADY_CONFRONTED_TAG"), 6f);
                    Record("客机用水质扫描仪当面质问：主机上执行了", cw.IsTag("ALREADY_CONFRONTED_TAG") && WaterFeatureHelper.GetWaterFeature(cw).IsExposed(), "");
                    yield return Delay(4f);
                }
                else Record("柜台上放一瓶标签不对的水（测试用）", false, "放不下");
                PlayerStore.Instance.RemoveNotOwnedItemFromTable();
                if (PlayerStore.Instance.currentClientInstance != null) PlayerStore.Instance.DismissCurrentClient();
                yield return Delay(3f);
            }
            else Log("叫不来顾客，跳过质问");

            // 料斗"立即转移"：两个小背包，一个放入料斗和三卷绷带，一个放出料斗
            var boxA = SpawnOwned("backpack_small");
            var boxB = SpawnOwned("backpack_small");
            var gA = boxA != null ? CoopWorld.ContentOf(boxA, 0) : null;
            var gB = boxB != null ? CoopWorld.ContentOf(boxB, 0) : null;
            var intake = DirectoryMaster.Item("intake_hopper");
            var outlet = DirectoryMaster.Item("outlet_hopper");
            int put = 0;
            bool hopperOk = gA != null && gB != null && intake != null && outlet != null
                && GraphUtils.TryAcceptAll(gA, intake) == 0 && GraphUtils.TryAcceptAll(gB, outlet) == 0;
            if (hopperOk)
            {
                for (int i = 0; i < 3; i++) if (GraphUtils.TryAcceptAll(gA, DirectoryMaster.Item("bandage_item")) == 0) put++;
                HopperHelper.Link(intake, outlet);
            }
            Record("主机搭好两个料斗、入料斗旁边放三卷绷带（测试用）", hopperOk && put == 3, $"放了 {put} 卷");
            if (hopperOk && put == 3)
            {
                yield return Delay(2.5f);
                yield return ClientDo("hopperrun", intake.uniqueId.ToString());
                int Count(GameInventory g) => g.childItems.Count(x => x != null && x.identifier == "bandage_item");
                yield return Wait(() => Count(gB) == 3, 8f);
                Record("客机点料斗\"立即转移\"：三卷都过去了（以前只过去一件）", Count(gB) == 3 && Count(gA) == 0, $"出料斗那边 {Count(gB)} 卷，入料斗这边还剩 {Count(gA)} 卷");
                yield return Converge("料斗之后两边一致", 15f);
            }
            foreach (var it in new[] { boxA, boxB }) if (it != null) { try { it.Destroy(); } catch { } }

            // 吸粪机器人：和两坨粪便放在同一个背包里，客机激活
            var box = SpawnOwned("backpack_small");
            var g = box != null ? CoopWorld.ContentOf(box, 0) : null;
            var robot = DirectoryMaster.Item("vacuum_robot");
            int feces = 0;
            bool robotOk = g != null && robot != null && GraphUtils.TryAcceptAll(g, robot) == 0;
            if (robotOk) for (int i = 0; i < 2; i++) if (GraphUtils.TryAcceptAll(g, DirectoryMaster.Item("feces_small")) == 0) feces++;
            Record("主机把吸粪机器人和两坨粪便放进一个背包（测试用）", robotOk && feces == 2, $"粪便 {feces}");
            if (robotOk && feces == 2)
            {
                yield return Delay(2.5f);
                yield return ClientDo("activate", robot.uniqueId.ToString());
                var bin = CoopWorld.ContentsOf(robot).OfType<GameGridInventory>().FirstOrDefault();
                yield return Wait(() => bin != null && bin.childItems.Count(x => x != null && x.IsTag("ANIMAL_FECES_TAG")) == 2, 8f);
                int inBin = bin != null ? bin.childItems.Count(x => x != null && x.IsTag("ANIMAL_FECES_TAG")) : -1;
                Record("客机启动吸粪机器人：两坨都收进机器人里了", inBin == 2 && !g.childItems.Any(x => x != null && x.IsTag("ANIMAL_FECES_TAG")), $"机器人里 {inBin}");
                yield return Converge("吸粪机器人之后两边一致", 15f);
            }
            if (box != null) { try { box.Destroy(); } catch { } }
            yield return Delay(1.5f);
        }

        /// <summary>1.0：反应堆升级窗口、废墟机器第一次打开、拆废墟机器的确认框弹在客机、隐藏储物箱（同步、修好解锁、第一次打开的战利品）。</summary>
        private static IEnumerator V101Tests()
        {
            Log("── 1.0 新机器 ──");

            // 反应堆升级：窗口在客机本地打开，点节点由主机执行
            var reactor = SpawnOwned("makeshift_reactor");
            ReactorUpgradeGraph.Node node = null;
            if (reactor != null)
            {
                ReactorUpgradeGraph.AddPoint(reactor);
                node = ReactorUpgradeGraph.Nodes.FirstOrDefault(n => ReactorUpgradeGraph.CanSpend(reactor, n));
            }
            Record("主机放一台反应堆、给一个升级点（测试用）", reactor != null && node != null, node?.id ?? "没有能点的节点");
            if (reactor != null && node != null)
            {
                int before = ReactorUpgradeGraph.GetLevel(reactor, node);
                yield return Delay(2.5f);
                yield return ClientDo("reactorspend", $"{reactor.uniqueId},{node.id}");
                Record("客机打开反应堆升级窗口：在客机本地打开", LastReply?.S2 == "local", LastReply?.S2 ?? "(客机没回复)");
                yield return Wait(() => ReactorUpgradeGraph.GetLevel(reactor, node) > before, 6f);
                Record("客机点反应堆升级节点：主机上升级了", ReactorUpgradeGraph.GetLevel(reactor, node) > before, $"等级 {before} → {ReactorUpgradeGraph.GetLevel(reactor, node)}");
                yield return Converge("反应堆升级后两边一致", 15f);
            }
            if (reactor != null) { try { reactor.Destroy(); } catch { } }

            // 废墟机器：客机第一次打开，零件由主机生成
            var machine = SpawnOwned("ruined_machine_small");
            Record("主机放一台小的废墟机器（测试用）", machine != null, "");
            GameItem welder = null;
            if (machine != null)
            {
                var ext = CoopWorld.ContentsOf(machine).OfType<GameGridInventory>().FirstOrDefault(gr => gr.identifier == "rm_external_grid");
                yield return Delay(2.5f);
                yield return ClientDo("opencb", machine.uniqueId.ToString());
                yield return Wait(() => machine.IsTag("RUINED_MACHINE_POPULATED_TAG") && ext != null && ext.childItems.Count > 0, 8f);
                Record("客机第一次打开废墟机器：零件由主机生成", machine.IsTag("RUINED_MACHINE_POPULATED_TAG") && ext != null && ext.childItems.Count > 0,
                    $"零件 {ext?.childItems.Count ?? -1}，客机 {LastReply?.S} {LastReply?.S2}");
                yield return Converge("废墟机器打开后两边一致", 15f);

                // 拆：里面还有没打开的部分，游戏先问"确定吗"，这个框应该弹在客机上
                welder = SpawnOwned("welder");
                if (welder != null)
                {
                    yield return Delay(2.5f);
                    yield return ClientDo("usetool", $"{welder.uniqueId},{machine.uniqueId}");
                    bool shown = false;
                    for (int i = 0; i < 8 && !shown; i++)
                    {
                        yield return Delay(0.75f);
                        yield return ClientDo("confirmstate");
                        shown = (LastReply?.S2 ?? "").StartsWith("open");
                    }
                    var gcu = GenericConfirmationUIManager.Instance;
                    bool hostShown = gcu != null && gcu.panel != null && gcu.panel.activeSelf;
                    Record("客机用焊枪拆废墟机器：确认框弹在客机上，主机上没弹", shown && !hostShown, $"客机 {LastReply?.S2}，主机 {(hostShown ? "弹了" : "没弹")}");
                    if (shown)
                    {
                        int mid = machine.uniqueId;
                        yield return ClientDo("confirmyes");
                        yield return Wait(() => CoopWorld.FindItem(mid) == null, 8f);
                        Record("客机在确认框里点\"是\"：主机拆掉了废墟机器", CoopWorld.FindItem(mid) == null, "");
                        yield return Converge("拆废墟机器后两边一致", 15f);
                    }
                    else if (hostShown) gcu.ClosePanel();
                }
                else Record("主机放一把焊枪（测试用）", false, "造不出或放不下");
            }
            foreach (var it in new[] { machine, welder })
                if (it != null && CoopWorld.FindItem(it.uniqueId) != null) { try { it.Destroy(); } catch { } }

            // 隐藏储物箱：不在垃圾场时收在存放处（1.0 新加的固定格子），两边都要有；修好后客机能打开；第一次打开的战利品由主机生成
            var ee = EmporiumEntry.Instance;
            GameItem stash = ee.stashHolderElement.childItems.FirstOrDefault(HiddenStashHelper.IsStash)
                ?? ee.afterhourInventory.childItems.FirstOrDefault(HiddenStashHelper.IsStash);
            if (stash == null && HiddenStashHelper.Discover())
                stash = ee.stashHolderElement.childItems.FirstOrDefault(HiddenStashHelper.IsStash);
            Record("主机有一个隐藏储物箱（测试用）", stash != null, stash != null ? $"#{stash.uniqueId} 在 {CoopWorld.RefOf(stash.parentInventory)}" : "找不到也造不出");
            if (stash != null)
            {
                yield return Delay(2.5f);
                yield return ClientDo("stash");
                Record("客机那边也有这个储物箱", (LastReply?.S2 ?? "").StartsWith(stash.uniqueId + "|"), LastReply?.S2 ?? "(客机没回复)");
                if (!HiddenStashHelper.IsRepaired(stash))
                {
                    stash.ModifyTag("HIDDEN_STASH_REPAIR_COUNT_INT", s => s.Enable().SetInt(HiddenStashHelper.REPAIR_SCRAP_NEEDED));
                    if (stash.contentWindow != null) stash.contentWindow.isLocked = false;
                    ItemSync.MarkDirty(stash);
                    yield return Delay(2.5f);
                    yield return ClientDo("stash");
                    Record("主机修好储物箱后客机那边能打开了", (LastReply?.S2 ?? "").Contains("|open|"), LastReply?.S2 ?? "");
                }
                if (!stash.IsTag("HIDDEN_STASH_LOOTED_TAG"))
                {
                    var sinv = stash.contentWindow?.child as GameInventory;
                    yield return ClientDo("opencb", stash.uniqueId.ToString());
                    yield return Wait(() => stash.IsTag("HIDDEN_STASH_LOOTED_TAG") && sinv != null && sinv.childItems.Count >= 4, 8f);
                    Record("客机第一次打开储物箱：战利品由主机生成", stash.IsTag("HIDDEN_STASH_LOOTED_TAG") && sinv != null && sinv.childItems.Count >= 4,
                        $"里面 {sinv?.childItems.Count ?? -1} 件，客机 {LastReply?.S}");
                    yield return Converge("打开储物箱后两边一致", 15f);
                }
            }
            yield return Delay(1.5f);
        }

        // 交易平板内部的字段（测试读按钮状态、确认框、选中的物品用）
        private static readonly System.Reflection.FieldInfo NegoPrimary = HarmonyLib.AccessTools.Field(typeof(NegociationUIManager), "primaryButton");
        private static readonly System.Reflection.FieldInfo NegoSecondary = HarmonyLib.AccessTools.Field(typeof(NegociationUIManager), "secondaryButton");
        private static readonly System.Reflection.FieldInfo NegoSignature = HarmonyLib.AccessTools.Field(typeof(NegociationUIManager), "builtSignature");
        private static readonly System.Reflection.FieldInfo NegoFrame = HarmonyLib.AccessTools.Field(typeof(NegociationUIManager), "frame");
        private static readonly System.Reflection.FieldInfo NegoSelected = HarmonyLib.AccessTools.Field(typeof(NegociationUIManager), "selectedItem");
        private static readonly System.Reflection.MethodInfo NegoRefreshNow = HarmonyLib.AccessTools.Method(typeof(NegociationUIManager), "RefreshNow");
        private static readonly System.Reflection.MethodInfo NegoRowClick = HarmonyLib.AccessTools.Method(typeof(NegociationUIManager), "OnRowClick");

        private static string TabletButtonState(object o)
        {
            var b = o as TabletButton;
            return b == null ? "-" : (b.Interactable ? "on" : "off");
        }

        private static bool ConfirmShown()
        {
            try
            {
                var fr = NegoFrame?.GetValue(NegociationUIManager.Instance) as NegotiationTabletFrame;
                return fr != null && fr.confirmRoot != null && fr.confirmRoot.activeSelf;
            }
            catch { return false; }
        }

        private static List<GameItem> NonOwnedFront() =>
            EmporiumEntry.Instance.frontInvinvElement.childItems.Where(i => i != null && !GeneralHelper.IsItemOwned(i)).ToList();

        private static StoreClient CurrentBlueprint() => PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();

        /// <summary>主机：把指定的顾客插到队首并叫进店（像游戏自带的调试面板那样），等他开始说话。</summary>
        private static IEnumerator CallCustomer(StoreClient c)
        {
            var s = PlayerStore.Instance;
            if (s.currentClientInstance != null) s.DismissCurrentClient(callNextWhenPossible: false);
            yield return Wait(() => s.currentClientInstance == null && s.lockNextBellFlag == 0 && !s.isClientBeingArrested && !s.isHandlingShootout
                && (StoreClientMono.Instance == null || !StoreClientMono.Instance.IsMoving()) && DialogUIManager.Instance.GetCurrentDialog() == null, 15f);
            yield return Delay(1f);
            ClearCounters();
            s.storeClientManager.AddNextClient(c);
            s.TryCallNextClient();
            yield return Wait(() => CurrentBlueprint() == c, 3f);
            yield return Wait(() => s.isClientArrived && c.isMainDialogueStarted, 25f);
            if (CurrentBlueprint() == c && DialogUIManager.Instance.GetCurrentDialog() == null && !c.isIntroduced)
                DialogUIManager.Instance.StartDialogue(c.mainDialogue, forcedStart: true);
            yield return Delay(0.5f);
        }

        /// <summary>
        /// 主机：清空交易台（顾客的东西拿走，自己的东西放回背包；背包满了放不回的直接删掉，这是测试存档的副本）。
        /// 第一次完整跑时交易台被前面的测试堆满了，后面放上去的枪和罐头被游戏当场删掉（"back counter full"）。
        /// </summary>
        private static void ClearCounters()
        {
            var s = PlayerStore.Instance;
            var e = EmporiumEntry.Instance;
            s.RemoveNotOwnedItemFromTable();
            try { e.TransferOwnedItemBackToInv(); } catch { }
            var left = e.backInvinvElement.childItems.Where(i => i != null).ToList();
            if (left.Count > 0)
            {
                Log($"交易台上还剩 {left.Count} 件放不回背包，删掉：" + string.Join(", ", left.Select(i => i.identifier)));
                foreach (var it in left) { try { it.Destroy(); } catch { } }
            }
        }

        /// <summary>主机：推进对话（有选项选第一个），直到 done 成立。</summary>
        private static IEnumerator AdvanceUntil(StoreClient c, Func<bool> done, float timeout)
        {
            float end = Time.unscaledTime + timeout;
            while (Time.unscaledTime < end && !done() && CurrentBlueprint() == c)
            {
                var d = DialogUIManager.Instance;
                if (d.IsChoice()) d.SelectChoice(0); else d.OnAdvancePressed();
                yield return Delay(0.4f);
            }
        }

        /// <summary>主机：等顾客自己走（做完生意的会自己走），不走就送走；再把柜台上测试用的东西收回背包。</summary>
        private static IEnumerator SendAwayCustomer(StoreClient c)
        {
            var s = PlayerStore.Instance;
            yield return Wait(() => CurrentBlueprint() != c, 8f);
            if (CurrentBlueprint() == c) s.DismissCurrentClient(callNextWhenPossible: false);
            yield return Wait(() => s.currentClientInstance == null && s.lockNextBellFlag == 0, 15f);
            yield return Delay(2.5f);
            ClearCounters();
            yield return Delay(1f);
        }

        /// <summary>以物易物、买情报、枪匠订单、批发、限购一件、超出预算：主机叫来指定的顾客，客机在交易平板上按按钮。</summary>
        private static IEnumerator SpecialCustomerTests()
        {
            var s = PlayerStore.Instance;
            if (s.storeState != PlayerStore.StoreState.OPEN) { Log("店没开，跳过特定顾客的交易测试"); yield break; }
            Log("── 特定顾客的交易：以物易物、买情报、枪匠订单、批发、限购一件、超出预算 ──");
            if (s.currentClientInstance != null) s.DismissCurrentClient(callNextWhenPossible: false);
            if (s.playerCash < 600) s.ModCash(600 - s.playerCash, playSound: false);
            yield return Delay(3f);

            // ── 以物易物：顾客要一件食物，换给玩家两个血袋 ──
            {
                var c = StoreClientListBarter.CreateNormalFoodBarter();
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => c.isIntroduced, 20f);
                Record("以物易物的顾客进店、摆出报价（测试用）", CurrentBlueprint() == c && c.isIntroduced, $"顾客 {CurrentBlueprint()?.identifier}");
                if (CurrentBlueprint() == c && c.isIntroduced)
                {
                    var food = DirectoryMaster.Item("processed_meat");
                    s.AddDirectToWeightedTable(food, isOwend: true);
                    yield return Delay(2.5f);
                    yield return ClientDo("tabbtn");
                    Record("以物易物：客机平板上\"接受\"按钮能点（以前一直是灰的）", (LastReply?.S2 ?? "").StartsWith("p=on"), LastReply?.S2 ?? "(客机没回复)");
                    int cash = s.playerCash;
                    yield return ClientDo("nego", "OfferAccept");
                    yield return Wait(() => c.isBusinessComplete, 6f);
                    Record("以物易物：客机点\"接受\"，主机上成交（食物交出、钱不变）",
                        c.isBusinessComplete && ReferenceEquals(food.parentInventory, EmporiumEntry.Instance.soldElement) && s.playerCash == cash,
                        $"成交 {c.isBusinessComplete}，钱 {cash} → {s.playerCash}");
                    yield return Converge("以物易物之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }

            // ── 买情报：付 50 ──
            {
                var c = StoreClientListInformation.CreateShadyCustomer();
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => c.isIntroduced, 20f);
                Record("卖情报的顾客进店、说完开场（测试用）", CurrentBlueprint() == c && c.isIntroduced, $"顾客 {CurrentBlueprint()?.identifier}");
                if (CurrentBlueprint() == c && c.isIntroduced)
                {
                    yield return Delay(2f);
                    yield return ClientDo("tabbtn");
                    Record("买情报：客机平板上\"买情报\"按钮能点", (LastReply?.S2 ?? "").StartsWith("p=on"), LastReply?.S2 ?? "(客机没回复)");
                    int cash = s.playerCash;
                    yield return ClientDo("nego", "OfferAccept");
                    yield return Wait(() => c.isBusinessComplete, 6f);
                    Record("买情报：客机付钱，主机上成交、扣了情报费", c.isBusinessComplete && s.playerCash == cash - c.serviceCost,
                        $"成交 {c.isBusinessComplete}，钱 {cash} → {s.playerCash}（情报费 {c.serviceCost}）");
                    yield return Converge("买情报之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }

            // ── 枪匠订单：要一把 22 口径的枪 ──
            {
                var order = new GunOrderData { tier = 1, baseReward = 100, dialogText = "test order" };
                order.mandatoryRequirements.Add(new GunOrderRequirement { id = "GUN_CALIBER_TAG", value = 22, isCaliber = true });
                var c = StoreClientListGun.CreateLLGunBuyer(order);
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => DialogUIManager.Instance.GetCurrentDialog() == null, 12f);
                Record("枪匠订单的顾客进店（测试用）", CurrentBlueprint() == c, $"顾客 {CurrentBlueprint()?.identifier}");
                if (CurrentBlueprint() == c)
                {
                    yield return Delay(2f);
                    yield return ClientDo("custinfo");
                    Record("枪匠订单：客机拿到了订单要求（以前平板上是空的）", (LastReply?.S2 ?? "").Contains("gun=1"), LastReply?.S2 ?? "(客机没回复)");
                    var gun = PreBuiltItemHelper.CreateHandmadeGun();
                    s.AddDirectToWeightedTable(gun, isOwend: true);
                    yield return Delay(2.5f);
                    yield return ClientDo("tabbtn");
                    Record("枪匠订单：放上合要求的枪后，客机平板上\"接受\"能点", (LastReply?.S2 ?? "").StartsWith("p=on"), LastReply?.S2 ?? "(客机没回复)");
                    var orderGun = GunOrderData.ResolveOrderGun();
                    int reward = orderGun != null ? c.gunOrderData.GetTotalReward(orderGun) : -1;
                    int cash = s.playerCash;
                    yield return ClientDo("nego", "OfferAccept");
                    yield return Wait(() => s.playerCash != cash, 6f);
                    Record("枪匠订单：客机交货，主机上收了报酬、枪交出去了",
                        s.playerCash == cash + reward && !EmporiumEntry.Instance.backInvinvElement.childItems.Contains(gun),
                        $"钱 {cash} → {s.playerCash}（报酬 {reward}）");
                    yield return Converge("枪匠订单之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }

            // ── 批发：拾荒者摆出 6 件货，批发价打折 ──
            {
                var c = StoreClientList.CreateJunkerSellOnly();
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => c.isIntroduced, 20f);
                Record("出批发价的顾客进店、摆出货（测试用）", CurrentBlueprint() == c && c.isOfferWholesale, $"顾客 {CurrentBlueprint()?.identifier}，批发 {c.isOfferWholesale}");
                if (CurrentBlueprint() == c && c.isOfferWholesale)
                {
                    yield return Delay(2.5f);
                    int price = s.GetWholesalePrice();
                    int saved = s.playerCash;
                    if (price > 0)
                    {
                        s.playerCash = price - 1;
                        yield return Delay(1.5f);
                        yield return ClientDo("tabbtn");
                        Record("批发：钱不够时客机平板上批发按钮是灰的", (LastReply?.S2 ?? "").EndsWith("s=off"), $"{LastReply?.S2}（批发价 {price}）");
                    }
                    s.playerCash = Math.Max(saved, price + 50);
                    yield return Delay(1.5f);
                    yield return ClientDo("tabbtn");
                    Record("批发：客机能看到批发按钮、钱够时能点", (LastReply?.S2 ?? "").EndsWith("s=on"), $"{LastReply?.S2}（批发价 {price}）");
                    int cash = s.playerCash;
                    yield return ClientDo("nego", "Wholesale");
                    yield return Wait(() => !c.isOfferWholesale, 6f);
                    Record("批发：客机点批发，主机上整批买下、扣了批发价",
                        !c.isOfferWholesale && s.playerCash == cash - price && EmporiumEntry.Instance.GetAllNonOwnedItem().Count == 0,
                        $"钱 {cash} → {s.playerCash}（批发价 {price}），柜台上还有 {EmporiumEntry.Instance.GetAllNonOwnedItem().Count} 件不是玩家的");
                    yield return Converge("批发之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }

            // ── 限购一件：顾客摆出几个血袋，客机选中最后一个再买 ──
            {
                var c = StoreClientList.CreateScavBlood();
                c.isMultiBuyDisabled = true;
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => NonOwnedFront().Count >= 2, 20f);
                yield return AdvanceUntil(c, () => DialogUIManager.Instance.GetCurrentDialog() == null, 8f);
                foreach (var it in NonOwnedFront()) GraphUtils.TryAcceptAll(EmporiumEntry.Instance.backInvinvElement, it);
                yield return Delay(2.5f);
                var goods = NonOwnedBack();
                Record("限购一件的顾客进店、货放上交易台（测试用）", CurrentBlueprint() == c && goods.Count >= 2, $"交易台上顾客的货 {goods.Count} 件");
                if (CurrentBlueprint() == c && goods.Count >= 2)
                {
                    var pick = goods[goods.Count - 1];
                    long value = pick.GetNegociatedValue();
                    int cash = s.playerCash;
                    yield return ClientDo("selectbuy", pick.uniqueId.ToString());
                    Record("限购一件：客机平板上选中了那一件", LastReply?.S2 == pick.uniqueId.ToString(), $"选中 {LastReply?.S2} / 要买 {pick.uniqueId}");
                    yield return Wait(() => GeneralHelper.IsItemOwned(pick), 6f);
                    int othersOwned = goods.Count(x => x != pick && GeneralHelper.IsItemOwned(x));
                    Record("限购一件：买的是客机选中的那件（只买了这一件）", GeneralHelper.IsItemOwned(pick) && othersOwned == 0,
                        $"选中的归玩家 {GeneralHelper.IsItemOwned(pick)}，别的被买了 {othersOwned} 件，钱 {cash} → {s.playerCash}（标价 {value}）");
                    yield return Converge("限购一件之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }

            // ── 超出预算：预算 5 的买家，卖一罐肉 ──
            {
                var c = StoreClientList.CreateSpacerClientFood();
                c.SetClientBudget(5);
                yield return CallCustomer(c);
                yield return AdvanceUntil(c, () => DialogUIManager.Instance.GetCurrentDialog() == null, 12f);
                Record("预算很少的买家进店（测试用）", CurrentBlueprint() == c, $"顾客 {CurrentBlueprint()?.identifier}，预算 {c.GetBudget()}");
                if (CurrentBlueprint() == c)
                {
                    var food = DirectoryMaster.Item("processed_meat");
                    s.AddDirectToWeightedTable(food, isOwend: true);
                    yield return Delay(2.5f);
                    int cash = s.playerCash;
                    int budget = c.GetBudget();

                    yield return ClientDo("nego", "SellAll");
                    yield return Delay(2f);
                    yield return ClientDo("confirmshown");
                    Record("超出预算：确认框弹在客机这边", LastReply?.S2 == "yes", LastReply?.S2 ?? "(客机没回复)");
                    Record("超出预算：主机这边没有弹确认框", !ConfirmShown(), "");
                    Record("超出预算：确认之前没有卖出", s.playerCash == cash && GeneralHelper.IsItemOwned(food), $"钱 {cash} → {s.playerCash}");

                    yield return ClientDo("nego", "ConfirmNo");
                    yield return Delay(2f);
                    yield return ClientDo("confirmshown");
                    Record("超出预算：客机点\"否\"，确认框关了、东西没卖", LastReply?.S2 == "no" && s.playerCash == cash && GeneralHelper.IsItemOwned(food),
                        $"确认框 {LastReply?.S2}，钱 {cash} → {s.playerCash}");

                    yield return ClientDo("nego", "SellAll");
                    yield return Delay(2f);
                    yield return ClientDo("confirmshown");
                    bool shown = LastReply?.S2 == "yes";
                    yield return ClientDo("nego", "ConfirmYes");
                    yield return Wait(() => s.playerCash != cash, 6f);
                    Record("超出预算：客机再卖、点\"是\"，主机上按剩下的预算卖出",
                        shown && s.playerCash == cash + budget && ReferenceEquals(food.parentInventory, EmporiumEntry.Instance.soldElement),
                        $"确认框 {(shown ? "弹了" : "没弹")}，钱 {cash} → {s.playerCash}（预算 {budget}）");
                    yield return Converge("超出预算之后两边一致", 15f);
                }
                yield return SendAwayCustomer(c);
            }
        }

        private static IEnumerator GameOverTest()
        {
            Log("── 结局 ──");
            if (GameOverUIManager.Instance == null) { Log("没有结局界面，跳过"); yield break; }
            PlayerStore.Instance.ExecuteGameOver("rent");
            yield return Delay(3f);
            yield return ClientDo("gameover");
            Record("主机出了结局，客机也显示结局画面", LastReply?.S2 == "showing", LastReply?.S2 ?? "(客机没回复)");
        }

        private static List<GameItem> NonOwnedBack()
        {
            var e = EmporiumEntry.Instance;
            if (e == null) return new List<GameItem>();
            return e.GetBackInvItems().Where(i => i != null && !GeneralHelper.IsItemOwned(i)).ToList();
        }

        /// <summary>店里所有不属于玩家的物品：数量和所在格子（找卖东西的顾客把东西放在哪）。</summary>
        private static string NonOwnedAll()
        {
            var parts = new List<string>();
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                if (!GeneralHelper.IsItemOwned(item)) parts.Add($"{item.identifier}@{r.Kind}:{r.Owner}");
            });
            return parts.Count == 0 ? "0" : $"{parts.Count}: {string.Join(", ", parts.Take(6))}";
        }

        private static string NegoState() => $"owner={StoreFlow.NegotiationOwner} {StoreFlow.BargainStateText()}";

        /// <summary>找顾客做生意：买一次（顾客卖东西）、卖一次（顾客买东西）、按一次议价按钮。最多换 10 个顾客。</summary>
        private static IEnumerator Trade()
        {
            bool bought = false, sold = false, bargained = false, choiceShot = false;
            for (int k = 0; k < 10 && !(bought && sold && bargained); k++)
            {
                if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN) break;
                if (PlayerStore.Instance.currentClientInstance == null)
                {
                    yield return ClientDo("bell");
                    yield return Wait(() => PlayerStore.Instance.currentClientInstance != null, 25f);
                    if (PlayerStore.Instance.currentClientInstance == null) continue;
                    yield return Delay(3f);
                }
                var bp = PlayerStore.Instance.currentClientInstance.GetClientBlueprint();
                Log($"顾客 {bp.identifier}（意图 {bp.clientIntent}，交易台上顾客的东西 {NonOwnedBack().Count} 件，店里所有不属于玩家的东西 {NonOwnedAll()}）");
                // 推进对话直到顾客摆出东西或者等着交易
                for (int i = 0; i < 8 && PlayerStore.Instance.currentClientInstance != null && NonOwnedBack().Count == 0; i++)
                {
                    var d = DialogUIManager.Instance;
                    if (d == null) break;
                    bool isChoice = d.IsChoice();
                    yield return ClientDo(isChoice ? "choice" : "advance", "0");
                    if (isChoice && !choiceShot)
                    {
                        // 客机选了对话选项：主机上方的提示（名字用对方颜色）
                        choiceShot = true;
                        yield return Delay(0.5f);
                        yield return Shot("toast_choice");
                        yield return Delay(1f);
                    }
                    else yield return Delay(1.5f);
                }
                if (PlayerStore.Instance.currentClientInstance == null) continue;
                bp = PlayerStore.Instance.currentClientInstance.GetClientBlueprint();
                Log($"  对话后：交易台上顾客的东西 {NonOwnedBack().Count} 件，店里所有不属于玩家的东西 {NonOwnedAll()}");

                if (!bargained)
                {
                    bargained = true;
                    var type = NonOwnedBack().Count > 0 ? BargainType.BuyingDiscount : BargainType.Discount;
                    yield return ClientDo("bargain", $"{(int)type},10");
                    yield return Delay(0.5f);
                    yield return Shot("toast_bargain");
                    yield return Delay(1.5f);
                    yield return ClientDo("negostate");
                    string mine = NegoState(), theirs = LastReply?.S2 ?? "(客机没回复)";
                    Record($"客机按议价按钮（{type} 10%）后两边议价状态一致", mine == theirs, $"主机 {mine} / 客机 {theirs}");
                    Record("议价后这一轮归 P2", StoreFlow.NegotiationOwner == 2, $"归属 P{StoreFlow.NegotiationOwner}");
                    if (StoreFlow.NegotiationOwner == 2 && PlayerStore.Instance.currentClientInstance != null)
                    {
                        int cash0 = PlayerStore.Instance.playerCash;
                        int items0 = NonOwnedBack().Count;
                        NegociationUIManager.Instance.OnBuyAllClick();
                        NegociationUIManager.Instance.OnSellAllClick();
                        yield return Delay(0.3f);
                        yield return Shot("toast_not_yours");
                        yield return Delay(0.7f);
                        Record("这一轮归 P2 时主机点交易按钮被拦下", PlayerStore.Instance.playerCash == cash0 && NonOwnedBack().Count == items0, $"金钱 {cash0} → {PlayerStore.Instance.playerCash}");
                    }
                    if (PlayerStore.Instance.currentClientInstance == null) { Log("顾客议价后走了"); continue; }
                }

                // 卖东西的顾客把货摆在柜台（前面）上，玩家要先把货拖到交易台（后面）才能买
                if (!bought && bp.IsClientSelling() && NonOwnedBack().Count == 0)
                {
                    GameItem goods = null;
                    foreach (var (r, inv) in CoopWorld.FixedInventories())
                        if (r.Kind == CoopWorld.InvFront) goods = inv.childItems.FirstOrDefault(i => i != null && !GeneralHelper.IsItemOwned(i));
                    if (goods != null)
                    {
                        int uid = goods.uniqueId;
                        yield return ClientDo("moveto", uid + ",back");
                        yield return Wait(() => CoopWorld.RefOf(CoopWorld.FindItem(uid)?.parentInventory).Kind == CoopWorld.InvBack, 10f);
                        Record("客机把顾客摆出的货拖到交易台", CoopWorld.RefOf(CoopWorld.FindItem(uid)?.parentInventory).Kind == CoopWorld.InvBack, $"{goods.identifier} uid={uid}，客机回复 {LastReply?.S}");
                        yield return Delay(1f);
                    }
                }

                if (!bought && NonOwnedBack().Count > 0)
                {
                    int cash0 = PlayerStore.Instance.playerCash;
                    int n = NonOwnedBack().Count;
                    yield return ClientDo("nego", "BuyAll");
                    yield return Wait(() => PlayerStore.Instance.playerCash != cash0 || NonOwnedBack().Count != n, 10f);
                    yield return Shot("toast_buy");
                    if (PlayerStore.Instance.playerCash < cash0)
                    {
                        bought = true;
                        Record("客机在交易平板上买下顾客的东西", true, $"金钱 {cash0} → {PlayerStore.Instance.playerCash}，{n} 件");
                        yield return Delay(2f);
                        yield return Converge("买东西后两边一致", 15f);
                        Record("成交后这一轮的归属解除", StoreFlow.NegotiationOwner == 0, $"归属 P{StoreFlow.NegotiationOwner}");
                    }
                    else Log($"没买成（可能钱不够：现金 {cash0}）");
                }
                else if (!sold && bp.IsClientBuying())
                {
                    GameItem want = null;
                    foreach (var (r, inv) in CoopWorld.FixedInventories())
                    {
                        if (r.Kind != CoopWorld.InvMain) continue;
                        want = inv.childItems.FirstOrDefault(i => i != null && GeneralHelper.IsItemOwned(i) && bp.IsClientBuyingThisItem(i));
                    }
                    if (want != null)
                    {
                        int uid = want.uniqueId;
                        yield return ClientDo("moveto", uid + ",back");
                        yield return Wait(() => CoopWorld.RefOf(CoopWorld.FindItem(uid)?.parentInventory).Kind == CoopWorld.InvBack, 10f);
                        bool placed = CoopWorld.RefOf(CoopWorld.FindItem(uid)?.parentInventory).Kind == CoopWorld.InvBack;
                        Record("客机把要卖的东西放到交易台", placed, $"{want.identifier} uid={uid}");
                        if (placed)
                        {
                            int cash0 = PlayerStore.Instance.playerCash;
                            yield return ClientDo("nego", "SellAll");
                            yield return Wait(() => PlayerStore.Instance.playerCash != cash0, 10f);
                            yield return Shot("toast_sell");
                            if (PlayerStore.Instance.playerCash > cash0)
                            {
                                sold = true;
                                Record("客机在交易平板上把东西卖给顾客", true, $"金钱 {cash0} → {PlayerStore.Instance.playerCash}");
                                yield return Delay(2f);
                                yield return Converge("卖东西后两边一致", 15f);
                            }
                            else Log("没卖成（顾客可能钱不够，弹了确认框）");
                        }
                    }
                    else Log($"主库存里没有 {bp.identifier} 想买的东西");
                }

                if (PlayerStore.Instance.currentClientInstance != null && !(bought && sold && bargained))
                {
                    PlayerStore.Instance.DismissCurrentClient();
                    yield return Delay(3f);
                }
            }
            if (!bought) Log("这次没测到买东西（没碰到能买的顾客）");
            if (!sold) Log("这次没测到卖东西（没碰到想买库存里东西的顾客）");

            // 主机按一个议价按钮：客机上方的提示（名字用主机的颜色）
            if (PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN && PlayerStore.Instance.currentClientInstance == null)
            {
                yield return ClientDo("bell");
                yield return Wait(() => PlayerStore.Instance.currentClientInstance != null, 25f);
                yield return Delay(3f);
            }
            if (PlayerStore.Instance.currentClientInstance != null && StoreFlow.NegotiationOwner == 0)
            {
                var t2 = NonOwnedBack().Count > 0 ? BargainType.BuyingDiscount : BargainType.Discount;
                StoreFlow.TestPressBargain(t2, 10);
                yield return Delay(0.6f);
                yield return ClientDo("shot", "toast_host_bargain");
                Log("主机按了议价按钮（给客机截提示）：" + NegoState());
            }
        }

        private static IEnumerator MidBusinessReconnect()
        {
            if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN) yield break;
            if (PlayerStore.Instance.currentClientInstance == null)
            {
                yield return ClientDo("bell");
                yield return Wait(() => PlayerStore.Instance.currentClientInstance != null, 25f);
                yield return Delay(3f);
            }
            string before = Report();
            Log("等待断线测试：请关掉客机进程（" + before + "）");
            yield return Wait(() => !CoopSession.IsConnected, 180f);
            Record("营业中检测到客机掉线", !CoopSession.IsConnected, "");
            if (CoopSession.IsConnected) yield break;
            yield return Delay(2f);
            Record("主机进入等待重连", DisconnectFlow.HostWaiting, "");
            yield return Shot("waiting_reconnect");
            string during = Report();
            Log("等待客机重新加入");
            yield return Wait(() => CoopWorld.HostActive, 240f);
            Record("客机在营业中重新加入", CoopWorld.HostActive, "");
            Record("等待重连期间店里没有变化", before == during, $"\n      掉线前 {before}\n      等待中 {during}");
            if (CoopWorld.HostActive)
            {
                yield return Delay(3f);
                yield return Converge("营业中重连后两边一致（含当前顾客）", 30f);
                yield return ClientDo("morning");
                Record("营业中重连后客机没有弹出夜间报告", (LastReply?.S2 ?? "").StartsWith("hidden"), LastReply?.S2 ?? "(客机没回复)");
                yield return ClientDo("shutterview");
                Record("营业中重连后客机的卷帘门是开着的", LastReply?.S2 == "open", LastReply?.S2 ?? "(客机没回复)");
            }
        }

        /// <summary>确保店里有顾客（按铃，最多试几次）。</summary>
        private static IEnumerator EnsureCustomer()
        {
            for (int i = 0; i < 3 && PlayerStore.Instance.currentClientInstance == null; i++)
            {
                yield return ClientDo("bell");
                yield return Wait(() => PlayerStore.Instance.currentClientInstance != null, 25f);
            }
            // 当天的顾客已经来完了（前面的交易测试叫走了很多位，有的存档一天来的人少）：主机直接叫一位拾荒者
            if (PlayerStore.Instance.currentClientInstance == null && PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN)
            {
                Log("按铃没人来（门外没人排队），主机直接叫来一位拾荒者（测试用）");
                yield return CallCustomer(StoreClientList.CreateScavGeneral());
            }
            yield return Delay(3f);
        }

        /// <summary>左上角：显示联机的两个人和延迟；按键隐藏，再按恢复。</summary>
        private static IEnumerator HudTest()
        {
            if (!Config.ShowHud.Value) UI.Overlay.ToggleHud();
            yield return Delay(3f); // 等第一次测出延迟
            yield return ClientDo("hud");
            string host = StripTags(UI.Overlay.ShownStatus), client = StripTags(LastReply?.S2 ?? "(客机没回复)");
            Record("左上角显示两个人和延迟", HudShowsBoth(host) && HudShowsBoth(client), $"主机 [{host}] / 客机 [{client}]");

            UI.Overlay.ToggleHud();
            yield return ClientDo("hudtoggle");
            yield return Delay(0.5f);
            yield return ClientDo("hud");
            host = UI.Overlay.ShownStatus; client = LastReply?.S2 ?? "(客机没回复)";
            Record("按键隐藏后左上角不显示", host == "(无)" && client == "(无)", $"主机 {host} / 客机 {client}");

            UI.Overlay.ToggleHud();
            yield return ClientDo("hudtoggle");
            yield return Delay(0.5f);
            yield return ClientDo("hud");
            host = StripTags(UI.Overlay.ShownStatus); client = StripTags(LastReply?.S2 ?? "(客机没回复)");
            Record("再按一次左上角恢复显示", HudShowsBoth(host) && HudShowsBoth(client), $"主机 [{host}] / 客机 [{client}]");
        }

        /// <summary>状态条文字里 P1 在 P2 前面，后面有延迟毫秒数。</summary>
        private static bool HudShowsBoth(string s)
        {
            int p1 = s.IndexOf("P1 "), p2 = s.IndexOf("P2 ");
            return p1 >= 0 && p2 > p1 && s.Contains("ms");
        }

        private static string StripTags(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            bool inTag = false;
            foreach (char c in s)
            {
                if (c == '<') inTag = true;
                else if (c == '>') inTag = false;
                else if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }

        private static IEnumerator ConfrontTest()
        {
            if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN) yield break;
            // 柜台可能被上一位卖东西的顾客的货堆满了：先送走顾客、清掉柜台上不属于玩家的东西
            if (PlayerStore.Instance.currentClientInstance != null) PlayerStore.Instance.DismissCurrentClient();
            yield return Delay(3f);
            PlayerStore.Instance.RemoveNotOwnedItemFromTable();
            yield return Delay(1f);
            yield return EnsureCustomer();
            if (PlayerStore.Instance.currentClientInstance == null) { Record("质问测试：叫来顾客", false, "没有顾客"); yield break; }
            PlayerStore.Instance.RemoveNotOwnedItemFromTable(); // 测试用的东西要放到柜台上：先清掉顾客摆的东西（柜台满了会放不下）

            // 测试用：在柜台上放一包自称是真货的假烟（游戏里会有顾客拿这种烟来卖），让客机来质问
            var cig = PreBuiltItemHelper.FakeCigarette();
            bool added = PlayerStore.Instance.TryAddDirectSellingItemToTable(cig, false);
            Record("主机在柜台上放一包假烟（测试用）", added && cig.uniqueId != 0, $"uid={cig.uniqueId}，柜台上 {EmporiumEntry.Instance.frontInvinvElement.childItems.Count} 件");
            if (!added) yield break;
            int uid = cig.uniqueId;
            string[] reasons = { "CIGARETTE_LETTERING_ISSUE", "CIGARETTE_COLOR_ISSUE", "CIGARETTE_SEAL_ISSUE", "CIGARETTE_LOGO_ISSUE", "CIGARETTE_BOX_ISSUE" };
            int pick = -1;
            for (int i = 0; i < reasons.Length && pick < 0; i++) if (cig.IsTag(reasons[i])) pick = i;
            Log($"假烟的毛病：{(pick < 0 ? "（没有）" : reasons[pick])}，客机勾第 {Math.Max(pick, 0) + 1} 项");
            int mask = 1 << Math.Max(pick, 0);
            yield return Delay(2f);

            yield return ClientDo("confront", $"{uid},{mask}");
            Record("客机打开检查面板，有质问选项，点了质问", (LastReply?.S ?? "").StartsWith("ok"), LastReply?.S ?? "(客机没回复)");
            yield return Wait(() => cig.IsTag("ALREADY_CONFRONTED_TAG"), 10f);
            Record("主机执行了客机的质问（勾对了，东西标记为已质问）", cig.IsTag("ALREADY_CONFRONTED_TAG"), "");
            yield return Delay(1.5f);
            yield return ClientDo("bubble");
            string hb = BubbleInfo(), cb = LastReply?.S2 ?? "(客机没回复)";
            Record("质问后顾客说的话两边一样", hb == cb, $"主机 [{hb}] / 客机 [{cb}]");
            yield return Delay(2f);
            yield return ClientDo("inspect", uid.ToString());
            Record("质问过的东西客机上不能再质问", LastReply?.S2 == "panel=off", LastReply?.S2 ?? "(客机没回复)");
            yield return Converge("质问后两边一致（含物品的标签和特征）", 15f);

            // 收拾：送走顾客，把测试用的烟从柜台上拿掉
            if (PlayerStore.Instance.currentClientInstance != null) PlayerStore.Instance.DismissCurrentClient();
            yield return Delay(3f);
            PlayerStore.Instance.RemoveNotOwnedItemFromTable();
            yield return Delay(2f);
        }

        /// <summary>霰弹枪和安全官的画面状态：两边应该一样。</summary>
        private static string GunState()
        {
            var ui = StoreUIManager.Instance;
            var s = PlayerStore.Instance;
            if (ui == null || s == null) return "none";
            string Sec(GenericClientMono g) => g == null || !g.gameObject.activeSelf ? "-" : (g.image != null && g.image.sprite != null ? g.image.sprite.name : "?");
            bool glass = ui.StoreGlass != null && ui.StoreGlass.IsClosed;
            return $"gun={(ui.shotgun != null && ui.shotgun.activeSelf ? "on" : "off")} aim={ui.isShootingMode} shot={ui.isShot} shootout={s.isHandlingShootout} " +
                   $"arrest={s.isClientBeingArrested} glass={(glass ? "closed" : "open")} body={(ui.body != null && ui.body.activeSelf)} sec1={Sec(ui.secGameObject)} sec2={Sec(ui.secGameObject2)}";
        }

        private static IEnumerator CompareGun(string step)
        {
            yield return ClientDo("gunstate");
            string mine = GunState(), theirs = LastReply?.S2 ?? "(客机没回复)";
            Record(step, mine == theirs, mine == theirs ? mine : $"\n      主机 {mine}\n      客机 {theirs}");
        }

        /// <summary>等客机的画面状态里出现某一项（客机卡一下时画面会晚一点跟上）。</summary>
        private static IEnumerator WaitClientGun(string contains, float timeout)
        {
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < timeout)
            {
                yield return ClientDo("gunstate");
                if ((LastReply?.S2 ?? "").Contains(contains)) break;
                yield return Delay(0.3f);
            }
            float took = Time.unscaledTime - start;
            if (took > 1.5f) Log($"客机画面过了 {took:0.0} 秒才跟上（{contains}）");
        }

        private static IEnumerator ShotgunTest()
        {
            if (PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN) yield break;
            var ui = StoreUIManager.Instance;
            var s = PlayerStore.Instance;
            if (!s.isShootingUnlocked)
            {
                Log("这个存档还没有霰弹枪，测试用直接解锁");
                Shotgun.Unlock();
            }
            yield return Delay(2f);
            yield return CompareGun("柜台上的霰弹枪两边一样");
            var gun = ui.shotgun != null ? ui.shotgun.GetComponent<Shotgun>() : null;
            if (gun == null) { Record("找到霰弹枪", false, ""); yield break; }

            // 举起再放下
            yield return AimableCustomer(gun);
            if (!gun.CanPickup()) { Record("有能举枪瞄准的顾客", false, "换了几个顾客都不行"); yield break; }
            yield return ClientDo("gun", "up");
            yield return Wait(() => ui.isShootingMode, 5f);
            Record("客机举枪，主机执行", ui.isShootingMode, LastReply?.S ?? "");
            yield return WaitClientGun("aim=True", 8f);
            yield return Delay(1f);
            yield return CompareGun("举枪后两边都在瞄准画面");
            yield return ClientDo("bubble");
            string hb = BubbleInfo(), cb = LastReply?.S2 ?? "(客机没回复)";
            Record("举枪时顾客的反应两边一样", hb == cb, $"主机 [{hb}] / 客机 [{cb}]");
            yield return ClientDo("gun", "down");
            yield return Wait(() => !ui.isShootingMode, 5f);
            Record("客机放下枪，主机执行", !ui.isShootingMode, LastReply?.S ?? "");
            yield return Delay(2f);
            yield return CompareGun("放下枪后两边都回到普通画面");
            yield return Converge("举枪又放下后两边一致", 15f);

            // 举枪、开枪，等安全官来处理完
            yield return AimableCustomer(gun);
            if (!gun.CanPickup()) { Record("有能开枪的顾客", false, ""); yield break; }
            var target = s.currentClientInstance.GetClientBlueprint();
            Log($"开枪对象：{target.identifier}（通缉 {target.isWanted}，改造人 {target.isAug}，挨枪不死 {target.survivesShot}）");
            yield return ClientDo("gun", "up");
            yield return Wait(() => ui.isShootingMode, 5f);
            yield return Delay(1f);
            yield return ClientDo("fire");
            yield return Wait(() => !ui.CanShoot(), 5f);
            Record("客机开枪，主机执行", !ui.CanShoot(), $"isShot={ui.isShot}");
            // 中枪、倒地的动画两边播放的时刻差一点点，等安全官到了再比较画面

            bool secCompared = false;
            float end = Time.unscaledTime + 90f;
            while (Time.unscaledTime < end && (s.isHandlingShootout || ui.isShot || ui.isShootingMode || (target.survivesShot && s.currentClientInstance?.GetClientBlueprint() == target)))
            {
                if (!secCompared && ui.secGameObject != null && ui.secGameObject.gameObject.activeSelf && DialogUIManager.Instance.GetCurrentDialog() != null)
                {
                    secCompared = true;
                    yield return Delay(1f);
                    yield return CompareGun("安全官进店后两边一样（形象、尸体、状态）");
                    yield return ClientDo("bubble");
                    hb = BubbleInfo(); cb = LastReply?.S2 ?? "(客机没回复)";
                    Record("安全官说的话两边一样", hb == cb, $"主机 [{hb}] / 客机 [{cb}]");
                }
                if (DialogUIManager.Instance.GetCurrentDialog() != null) yield return ClientDo("advance");
                yield return Delay(1.5f);
            }
            Record("开枪后的处理结束", !s.isHandlingShootout && !ui.isShot && !ui.isShootingMode, GunState());
            if (!target.survivesShot) Record("安全官来处理了", secCompared, "");
            yield return Delay(4f);
            yield return CompareGun("处理完后两边一样（安全官走了、尸体收走了）");
            yield return Converge("开枪处理完后两边一致", 20f);
        }

        /// <summary>换顾客，直到柜台的霰弹枪能拿起来瞄准当前顾客。</summary>
        private static IEnumerator AimableCustomer(Shotgun gun)
        {
            for (int k = 0; k < 6; k++)
            {
                if (PlayerStore.Instance.currentClientInstance != null && gun.CanPickup()) yield break;
                if (PlayerStore.Instance.currentClientInstance != null)
                {
                    PlayerStore.Instance.DismissCurrentClient();
                    yield return Delay(3f);
                }
                yield return EnsureCustomer();
            }
        }

        private static IEnumerator Dialogue()
        {
            int advances = 0, choices = 0, bubbleMismatch = 0, bubbleShown = 0;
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
                yield return ClientDo("bubble");
                string hb = BubbleInfo(), cb = LastReply?.S2 ?? "(客机没回复)";
                if (hb != cb) bubbleMismatch++;
                if (bubbleShown < 3 || hb != cb) Log($"  对话气泡 主机 [{hb}] / 客机 [{cb}]");
                bubbleShown++;
                if (i % 4 == 3) yield return Converge($"对话第 {i + 1} 步两边一致", 10f);
            }
            Record("客机推进对话、选选项", true, $"推进 {advances} 次，选项 {choices} 次");
            Record("对话气泡里的文字两边一样", bubbleMismatch == 0, $"比较 {bubbleShown} 次，不一样 {bubbleMismatch} 次");
        }

        /// <summary>
        /// 一整个晚上：客机发起关店 → 出门 → 选背包 → 去配给站 → 回店 → 睡觉换日，关键画面两边都截屏。
        /// </summary>
        private static IEnumerator Evening()
        {
            for (int i = 0; i < 6 && !StoreFlow.ShutterWouldClose(); i++)
            {
                if (PlayerStore.Instance.currentClientInstance != null) PlayerStore.Instance.DismissCurrentClient();
                yield return Delay(4f);
            }
            yield return ClientDo("shutter");
            yield return Delay(1.2f);
            yield return ShotBoth("close_vote");
            yield return Wait(() => PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN, 20f);
            Record("客机发起关店、投票通过后关店", PlayerStore.Instance.storeState != PlayerStore.StoreState.OPEN, $"状态 {PlayerStore.Instance.storeState}");
            yield return Delay(4f);
            yield return ShotBoth("closed");

            yield return ClientDo("door");
            yield return Delay(1.2f);
            yield return ShotBoth("go_out_vote");
            yield return Delay(3f);
            yield return ShotBoth("backpack");
            yield return ClientDo("backpackwin");
            Record("两边都弹出游戏原版的选背包窗口", BackpackWindowOpen() && LastReply?.S2 == "open", $"主机 {BackpackWindowOpen()} / 客机 {LastReply?.S2}");
            yield return ClientDo("pick", "0");
            Record("客机选背包", (LastReply?.S ?? "").StartsWith("ok"), LastReply?.S ?? "");
            yield return Wait(MapOpen, 15f);
            yield return Delay(1.5f);
            yield return ShotBoth("map");

            // 主机提议去配给站：之前主机发起时客机直接出发、主机留在店里（杰克逊博士那次）
            MapUIManager.Instance.Travel(AfterhourLocation.Get(AfterhourLocation.COMMISSARY));
            yield return Delay(1.2f);
            yield return ShotBoth("travel_vote");
            yield return Wait(() => MapUIManager.Instance?.Current?.Id == AfterhourLocation.COMMISSARY, 20f);
            Record("主机提议去配给站、客机同意后两边都到达", MapUIManager.Instance?.Current?.Id == AfterhourLocation.COMMISSARY, MapUIManager.Instance?.Current?.Id ?? "-");
            yield return Delay(4f);
            yield return ShotBoth("commissary");
            yield return ClientDo("storewin");
            Record("到配给站后两边的店铺窗口都藏着", StoreWindowsHidden(out string hs1) && LastReply?.S2 == "hidden", $"主机 {hs1} / 客机 {LastReply?.S2}");
            yield return Converge("到达配给站后两边一致", 15f);

            CommissaryUIManager.Instance.OpenUI();
            yield return Delay(1.5f);
            yield return ClientDo("commissarystate");
            Record("主机打开配给站交易，客机也打开", LastReply?.S2 == "open", LastReply?.S2 ?? "(客机没回复)");
            yield return ShotBoth("commissary_trade");
            CommissaryUIManager.Instance.CloseUI();
            yield return Delay(1.5f);
            yield return ClientDo("commissarystate");
            Record("主机关上配给站交易，客机也关上", LastReply?.S2 == "closed", LastReply?.S2 ?? "(客机没回复)");

            yield return ClientDo("return");
            yield return Wait(() => !MapOpen() && !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), 20f);
            Record("客机提议回店、投票后回店", !MapOpen() && !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), "");
            yield return Delay(4f);
            yield return ShotBoth("back_home");
            yield return Converge("回店后两边一致", 20f);

            // 再出门一次：客机发起去垃圾场（用户看到店里的东西叠在外面画面上的那次）
            yield return ClientDo("door");
            yield return Delay(3.5f);
            // 这次带背包（有的话）：外出时的口袋、背包格以前没同步，客机看不到背包，拾荒的东西也放不进去
            var ee2 = EmporiumEntry.Instance;
            yield return ClientDo("pick", ee2.choices != null && ee2.choices.Count > 1 ? "1" : "0");
            yield return Wait(MapOpen, 15f);
            yield return Delay(1.5f);
            var dump = AfterhourLocation.Get(AfterhourLocation.DUMPING_GROUND);
            if (MapOpen() && dump != null && dump.IsAvailable())
            {
                yield return ClientDo("travel", AfterhourLocation.DUMPING_GROUND);
                yield return Wait(() => MapUIManager.Instance?.Current?.Id == AfterhourLocation.DUMPING_GROUND, 20f);
                Record("客机提议去垃圾场、投票后两边都到达", MapUIManager.Instance?.Current?.Id == AfterhourLocation.DUMPING_GROUND, MapUIManager.Instance?.Current?.Id ?? "-");
                yield return Delay(4f);
                yield return ShotBoth("dumping_ground");
                yield return ClientDo("storewin");
                Record("到垃圾场后两边的店铺窗口都藏着", StoreWindowsHidden(out string shown) && LastReply?.S2 == "hidden", $"主机 {shown} / 客机 {LastReply?.S2}");
                string hp = PocketSummary();
                yield return ClientDo("pockets");
                Record("外出时两边的口袋和背包一样", LastReply?.S2 == hp, $"主机 {hp} / 客机 {LastReply?.S2}");
                var groundStash = EmporiumEntry.Instance.afterhourInventory.childItems.FirstOrDefault(HiddenStashHelper.IsStash);
                if (groundStash != null)
                {
                    yield return ClientDo("stash");
                    Record("到垃圾场后隐藏储物箱摆在地上，两边是同一个", LastReply?.S2?.StartsWith(groundStash.uniqueId + "|ground|") == true, LastReply?.S2 ?? "");
                }
                yield return ClientDo("scavenge");
                yield return Wait(HiddenStashHelper.HasLooseItemsOnGround, 10f);
                yield return Delay(2f);
                yield return ClientDo("grabscav");
                string g = LastReply?.S ?? "";
                if (g.StartsWith("uid="))
                {
                    int sid = int.Parse(g.Substring(4).Split('|')[0]);
                    yield return Wait(() => CoopWorld.FindItem(sid)?.parentInventory != EmporiumEntry.Instance.afterhourInventory, 6f);
                    var moved = CoopWorld.FindItem(sid);
                    Record("客机把拾荒捡到的东西放进口袋或背包，主机那边也挪了", moved != null && moved.parentInventory != EmporiumEntry.Instance.afterhourInventory, $"{g} → 主机 {CoopWorld.RefOf(moved?.parentInventory)}");
                }
                else Log("拾荒没捡到能放的东西，跳过：" + g);
                yield return Converge("到达垃圾场后两边一致", 15f);
                yield return ClientDo("return");
                yield return Delay(1.2f);
                yield return Shot("return_vote");
                Record("客机在外面提议回店，主机的投票窗口在最上层", Votes.DevDialogOnTop(), Votes.DevDialogInfo());
                yield return Wait(() => !MapOpen() && !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), 20f);
                Record("从垃圾场回到店里（地上留着东西也能回）", !(MapUIManager.Instance != null && MapUIManager.Instance.IsOutside), MapUIManager.Instance?.Current?.Id ?? "店里");
                yield return Delay(4f);
                yield return Converge("从垃圾场回店后两边一致", 20f);
            }
            else
            {
                Log($"今晚不能再去垃圾场（地图 {MapOpen()}，可去 {dump?.IsAvailable()}），跳过");
                if (MapOpen()) MapUIManager.Instance.CloseUI();
                yield return Delay(2f);
            }

            yield return EndDay();
        }

        /// <summary>店里的小东西：营养果海报、磁带机、物品窗口（标记模式和同步模式）。</summary>
        private static IEnumerator Extras()
        {
            // ── 海报：客机掀开，主机执行，两边一样；主机放下，客机跟着 ──
            bool before = StorePoster.Instance != null && StorePoster.Instance.isPulled;
            yield return ClientDo("poster");
            yield return Wait(() => StorePoster.Instance.isPulled != before, 5f);
            yield return Delay(1.5f);
            yield return ClientDo("posterstate");
            Record("客机点海报，主机执行，两边一样", StorePoster.Instance.isPulled != before && LastReply?.S2 == PosterState(), $"主机 {PosterState()} / 客机 {LastReply?.S2}");
            yield return ShotBoth("poster");
            StorePoster.Instance.OnClick();
            yield return Delay(1.5f);
            yield return ClientDo("posterstate");
            Record("主机点海报，客机跟着", StorePoster.Instance.isPulled == before && LastReply?.S2 == PosterState(), $"主机 {PosterState()} / 客机 {LastReply?.S2}");

            // ── 磁带机：客机按播放，主机执行，客机照着按，两边状态一样 ──
            yield return ClientDo("cassette", "play");
            yield return Delay(2f);
            yield return ClientDo("cassettestate");
            Record("客机按磁带机播放，两边状态一样", LastReply?.S2 == CassetteState(), $"主机 {CassetteState()} / 客机 {LastReply?.S2}");
            PressCassette("stop");
            yield return Delay(2f);
            yield return ClientDo("cassettestate");
            Record("主机按磁带机停止，客机跟着", LastReply?.S2 == CassetteState(), $"主机 {CassetteState()} / 客机 {LastReply?.S2}");

            // ── 物品窗口：标记模式（默认）——客机打开一个容器，主机那件物品上出现标记 ──
            bool syncWas = Config.SyncWindows.Value;
            if (syncWas) Config.SyncWindows.Set(false);
            yield return ClientDo("openwin");
            string r = LastReply?.S ?? "";
            if (!r.StartsWith("uid="))
            {
                Record("找到能打开窗口的物品", false, r);
                yield break;
            }
            int uid = int.Parse(r.Substring(4));
            yield return Wait(() => UI.WindowMarkers.DevHasMark(uid), 5f);
            Record("客机打开物品窗口，主机那件物品上出现标记", UI.WindowMarkers.DevHasMark(uid), $"物品 {uid} {CoopWorld.FindItem(uid)?.identifier}");
            yield return Delay(0.5f);
            yield return ShotBoth("window_marker");
            yield return ClientDo("closewin", uid.ToString());
            yield return Wait(() => !UI.WindowMarkers.DevHasMark(uid), 5f);
            Record("客机关上窗口，标记消失", !UI.WindowMarkers.DevHasMark(uid), "");

            // ── 同步模式：主机打开"两边同步打开窗口"，客机打开同一件，主机这边也打开 ──
            Config.SyncWindows.Set(true);
            yield return ClientDo("openwin", uid.ToString());
            yield return Wait(() => WinOpen(uid), 5f);
            Record("同步模式：客机打开物品窗口，主机也打开", WinOpen(uid), "");
            yield return Delay(0.5f);
            yield return ShotBoth("window_sync");
            yield return ClientDo("closewin", uid.ToString());
            yield return Wait(() => !WinOpen(uid), 5f);
            Record("同步模式：客机关上，主机也关上", !WinOpen(uid), "");
            Config.SyncWindows.Set(syncWas);

            // ── 机器：每台机器（窗口里有好几个格子的物品）里装的东西两边一样（以前机器里的格子没同步） ──
            string hm = MachineSummary();
            yield return ClientDo("machines");
            Record("机器里的东西两边一样", LastReply?.S2 == hm, LastReply?.S2 == hm ? hm : $"\n      主机 {hm}\n      客机 {LastReply?.S2}");

            // ── 治安档案：客机打开，主机也打开、内容一样；主机关上，客机跟着 ──
            if (RecordUIManager.Instance != null)
            {
                yield return ClientDo("record", "open");
                yield return Wait(RecordOpenNow, 5f);
                Record("客机打开治安档案，主机也打开", RecordOpenNow(), "");
                yield return Delay(1f);
                yield return ClientDo("recordstate");
                string hr = "open|" + RecordText();
                Record("治安档案内容两边一样", LastReply?.S2 == hr, $"主机 {hr} / 客机 {LastReply?.S2}");
                RecordUIManager.Instance.CloseUI();
                yield return Delay(1.5f);
                yield return ClientDo("recordstate");
                Record("主机关上治安档案，客机也关上", (LastReply?.S2 ?? "").StartsWith("closed"), LastReply?.S2);
            }
            else Log("店里没有治安档案界面，跳过");

            // ── 电话：客机打一个会接的号码，主机替它打，客机照着显示；客机挂断，两边都挂 ──
            // ── 化学精加工机：客机点"配置"，菜单在客机本机打开（主机不开）；客机选配方，主机那台机器跟着改 ──
            var chem = FindByIdentifier("chem_finisher");
            if (chem != null && ChemFinisherUIManager.Instance != null && ChemFinisherRecipe.chemFinisherRecipes.Count > 1)
            {
                yield return ClientDo("chemconfig", chem.uniqueId.ToString());
                yield return Delay(1f);
                bool hostMenu = ChemFinisherUIManager.Instance.UIPanel.activeSelf;
                Record("客机点化学精加工机的配置，菜单在客机本机打开", LastReply?.S2 == "open" && !hostMenu, $"客机 {LastReply?.S2} / 主机 {(hostMenu ? "open" : "closed")}");
                string chemBefore = chem.GetTagReadonly("SELECTED_CHEM_ID_TAG").GetString();
                string pickId = ChemFinisherRecipe.chemFinisherRecipes[0].identifier == chemBefore ? ChemFinisherRecipe.chemFinisherRecipes[1].identifier : ChemFinisherRecipe.chemFinisherRecipes[0].identifier;
                yield return ClientDo("chempick", pickId);
                yield return Wait(() => chem.GetTagReadonly("SELECTED_CHEM_ID_TAG").GetString() == pickId, 5f);
                Record("客机选配方，主机那台机器跟着改", chem.GetTagReadonly("SELECTED_CHEM_ID_TAG").GetString() == pickId, $"{chemBefore} → {chem.GetTagReadonly("SELECTED_CHEM_ID_TAG").GetString()}（选的 {pickId}）");
            }
            else Log("店里没有化学精加工机，跳过");

            // ── Wild 的网络升级页面：主机打开，客机也打开；主机关上，客机跟着。开着机器窗口时页面要盖在上面 ──
            var blender = FindByIdentifier("blender");
            if (blender != null && blender is GameItemElement)
            {
                yield return ClientDo("openwin", blender.uniqueId.ToString());
                yield return Delay(1.5f);
            }
            WildNetworkUI.Open();
            yield return Delay(1.5f);
            yield return ClientDo("wildstate");
            Record("主机打开网络升级页面，客机也打开", LastReply?.S2 == "open", LastReply?.S2);
            yield return ShotBoth("wild_network");
            WildNetworkUI.Close();
            yield return Delay(1.5f);
            yield return ClientDo("wildstate");
            Record("主机关上网络升级页面，客机也关上", LastReply?.S2 == "closed", LastReply?.S2);
            if (blender != null) { yield return ClientDo("closewin", blender.uniqueId.ToString()); yield return Delay(1f); }

            // ── 加热板：客机点目标温度 −/+，客机这边马上变，主机那边也跟着变 ──
            var plate = FindByIdentifier("heating_plate");
            if (plate != null)
            {
                int t0 = plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt();
                int widget = t0 > 30 ? 3 : 4;   // 3 = −5，4 = +5
                yield return ClientDo("platebtn", $"{plate.uniqueId},{widget}");
                string localNow = LastReply?.S2 ?? "";
                Record("客机点加热板的目标温度，客机这边马上变", localNow != t0.ToString(), $"点之前 {t0}，客机马上显示 {localNow}");
                yield return Wait(() => plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt().ToString() == localNow, 5f);
                Record("主机那边的加热板也变成一样", plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt().ToString() == localNow, $"主机 {plate.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt()} / 客机 {localNow}");
            }
            else Log("店里没有加热板，跳过");

            // ── 储物箱标签：客机切标签，主机同一个窗口跟着切 ──
            var tabItem = TabTestItem();
            if (tabItem != null)
            {
                Config.SyncWindows.Set(true);
                yield return ClientDo("openwin", tabItem.uniqueId.ToString());
                yield return Wait(() => WinOpen(tabItem.uniqueId), 5f);
                var tabs = MachineSync.TabsOf(tabItem)[0];
                int target = tabs.selected == 1 ? 0 : 1;
                yield return ClientDo("tab", $"{tabItem.uniqueId},{target}");
                yield return Wait(() => tabs.selected == target, 5f);
                Record("客机切储物箱标签，主机跟着切", tabs.selected == target, $"{tabItem.identifier} 第 {tabs.selected} 页");
                yield return ClientDo("closewin", tabItem.uniqueId.ToString());
                yield return Wait(() => !WinOpen(tabItem.uniqueId), 5f);
                Config.SyncWindows.Set(syncWas);
            }
            else Log("店里没有带标签的储物箱，跳过标签测试");

            long number = AnswerableNumber();
            if (number != 0 && PhoneUIManager.Instance != null)
            {
                yield return ClientDo("call", number.ToString());
                yield return Wait(() => PhoneSync.IsTalking(PhoneUIManager.Instance), 8f);
                Record("客机打电话，主机替它接通", PhoneSync.IsTalking(PhoneUIManager.Instance), $"号码 {number}");
                yield return Delay(2.5f);
                yield return ClientDo("phonestate");
                Record("客机电话里照着显示这通电话", (LastReply?.S2 ?? "").StartsWith("call"), LastReply?.S2);
                yield return ShotBoth("phone_call");
                yield return ClientDo("hang");
                yield return Wait(() => !PhoneSync.IsTalking(PhoneUIManager.Instance), 5f);
                Record("客机挂断，主机也挂断", !PhoneSync.IsTalking(PhoneUIManager.Instance), "");
                yield return ClientDo("phoneclose");
                try { PhoneUIManager.Instance.CloseUI(); } catch { }
            }
            else Log("没有会接电话的号码，跳过电话测试");

            yield return Converge("店里的小东西测完两边一致", 15f);
        }

        /// <summary>每台机器（窗口里格子多于一个的物品）里装了几件东西，按 uniqueId 排好："blender#12:3 fridge#40:7"。</summary>
        private static string MachineSummary()
        {
            var parts = new List<string>();
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                var contents = CoopWorld.ContentsOf(item);
                if (contents.Count < 2) return;
                int n = 0;
                foreach (var c in contents) { try { n += c.childItems.Count; } catch { } }
                parts.Add($"{item.identifier}#{item.uniqueId}:{contents.Count}/{n}");
            });
            parts.Sort(StringComparer.Ordinal);
            return parts.Count == 0 ? "(没有机器)" : string.Join(" ", parts);
        }

        /// <summary>外出时的左口袋、背包格、右口袋各放着什么，背包里装了几件。</summary>
        private static string PocketSummary()
        {
            var e = EmporiumEntry.Instance;
            string One(string name, GameInventory inv)
            {
                try
                {
                    var items = inv?.childItems;
                    if (items == null || items.Count == 0) return name + ":-";
                    var it = items[0];
                    int inside = 0;
                    foreach (var c in CoopWorld.ContentsOf(it)) inside += c.childItems.Count;
                    return $"{name}:{it.identifier}#{it.uniqueId}/{inside}";
                }
                catch { return name + ":?"; }
            }
            return One("左", e.afterhourPocketSlotInvLeft) + " " + One("背包", e.afterhourPocketSlotInvBackpack) + " " + One("右", e.afterhourPocketSlotInvRight);
        }

        /// <summary>有标签（至少两页）的物品，用来测切标签。</summary>
        private static GameItem TabTestItem()
        {
            GameItem found = null;
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                if (found != null || !(item is GameItemElement)) return;
                var t = MachineSync.TabsOf(item);
                if (t.Count > 0 && t[0].count >= 2) found = item;
            });
            return found;
        }

        private static GameItem FindByIdentifier(string identifier)
        {
            GameItem found = null;
            CoopWorld.ForEachItem((item, inv, r) => { if (found == null && item.identifier == identifier) found = item; });
            return found;
        }

        private static bool RecordOpenNow()
        {
            try { return RecordUIManager.Instance != null && RecordUIManager.Instance.UIPanel.activeSelf; } catch { return false; }
        }

        private static string RecordText()
        {
            var d = PlayerStore.Instance?.secData;
            if (d == null) return "(没有档案)";
            return $"证据{d.evidenceLevel} 行动{d.recommendedAction} 状态{d.state} 罪名{(d.crimeTypes == null ? 0 : d.crimeTypes.Count)} 警官{d.assignedCaseOfficer}";
        }

        private static long AnswerableNumber()
        {
            try
            {
                foreach (var k in PlayerStore.Instance.PhoneClientDict.Keys)
                    if (PhoneUIManager.WillAnswerCall(k)) return k;
            }
            catch { }
            return 0;
        }

        /// <summary>出门时游戏会藏起来的店铺窗口（展示柜、磁带机、文件、柜台……）是不是都还藏着。</summary>
        private static bool StoreWindowsHidden(out string shown)
        {
            var e = EmporiumEntry.Instance;
            var list = new List<string>();
            void Check(string name, PixelWindow w)
            {
                try { if (w != null && w.rectTransform.gameObject.activeInHierarchy) list.Add(name); } catch { }
            }
            Check("showcase", e.showcaseWindow);
            Check("cassette", e.cassettePlayerWindow);
            Check("doc", e.docInvWindow);
            Check("front", e.frontInvWindow);
            Check("trash", e.trashInvWindow);
            shown = list.Count == 0 ? "都藏着" : "露出来的：" + string.Join(", ", list);
            return list.Count == 0;
        }

        private static readonly System.Reflection.FieldInfo LoadFrameField = HarmonyLib.AccessTools.Field(typeof(LoadGameUI), "frame");

        private static string LoadScreenTitle()
        {
            try { return (LoadFrameField?.GetValue(null) as LoadGameFrame)?.headerTitle?.text ?? "(没有标题)"; }
            catch (Exception e) { return "出错 " + e.Message; }
        }

        private static bool BackpackWindowOpen()
        {
            try { return EmporiumEntry.Instance.responseWindowClosable.IsVisible(); } catch { return false; }
        }

        private static string PosterState() => StorePoster.Instance == null ? "none" : (StorePoster.Instance.isPulled ? "pulled" : "down");

        private static void PressCassette(string op)
        {
            var machine = EmporiumEntry.Instance.cassettePlayer;
            var deck = MachineCassettePlayer.GetCassetteInventory();
            if (op == "play") MachineCassettePlayer.OnPlayButtonPressed(machine, deck);
            else MachineCassettePlayer.OnStopButtonPressed(machine);
        }

        private static string CassetteState()
        {
            try
            {
                var m = EmporiumEntry.Instance.cassettePlayer;
                return $"state={m.GetTagReadonly("CASETTE_PLAYER_STATE_INT").GetInt()} track={m.GetTagReadonly("CURRENT_PLAYING_TRACK_ID_TAG").GetString()}";
            }
            catch (Exception e) { return "出错 " + e.Message; }
        }

        /// <summary>找一件能打开窗口的物品（后仓里有内容窗口的，例如储物箱、背包）；给了 id 就用那件。</summary>
        private static GameItem WindowTestItem(int uid)
        {
            if (uid != 0) return CoopWorld.FindItem(uid);
            // 店里任何一件自己的、有内容窗口的物品（储物箱、背包、容器……），先挑后仓里的
            var all = CoopWorld.BuildIndex().Values.Where(i => i is GameItemElement && i.contentWindow != null && GeneralHelper.IsItemOwned(i)).ToList();
            var back = new HashSet<GameItem>(EmporiumEntry.Instance?.GetBackInvItems() ?? new List<GameItem>());
            return all.FirstOrDefault(back.Contains) ?? all.FirstOrDefault();
        }

        private static bool WinOpen(int uid)
        {
            var item = CoopWorld.FindItem(uid);
            return item?.contentWindow != null && item.contentWindow.IsVisible();
        }

        private static bool CommissaryOpen()
        {
            try { return CommissaryUIManager.Instance != null && CommissaryUIManager.Instance.panel.activeSelf; } catch { return false; }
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
            yield return OutsideReconnect();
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
            yield return Delay(2f);
            yield return ClientDo("services");
            string hs = StoreFlow.ServicesText(), cs = LastReply?.S2 ?? "(客机没回复)";
            Record("结算平板上的服务（价格、冷却、勾选）两边一样", hs == cs, hs == cs ? hs : $"\n      主机 {hs}\n      客机 {cs}");

            yield return ClientDo("endday");
            yield return Delay(1.2f);
            Record("客机点结束这一天，主机弹出同意窗口", Votes.DevDialogOnTop(), Votes.DevDialogInfo());
            yield return Shot("end_day_vote");
            Log("等主机同意（测试里自动同意），开始换日");
            // 先等主机把新一天的快照发出去（这时客机标记为未就绪），再等客机载入完成
            yield return Wait(() => StoreStation.Instance != null && StoreStation.Instance.dayCounter == day + 1 && !CoopWorld.RemoteWorldReady, 120f);
            yield return Wait(() => CoopWorld.HostActive, 180f);
            Record("同意后换日，客机载入新一天", StoreStation.Instance != null && StoreStation.Instance.dayCounter == day + 1 && CoopWorld.HostActive, Report());
            yield return Delay(3f);
            yield return ClientDo("morning");
            string hostMorning = MorningInfo(), clientMorning = LastReply?.S2 ?? "(客机没回复)";
            Record("新的一天两边都显示夜间报告、条数一样", hostMorning == clientMorning && hostMorning.StartsWith("shown"), $"主机 {hostMorning} / 客机 {clientMorning}");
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
                int queue = CoopSession.IsClient ? StoreFlow.RemoteQueue : (s.storeClientManager?.clientStack?.Count ?? 0);
                return $"cash={s.playerCash} stamps={stamps} day={st.dayCounter} state={s.storeState} loc={loc} items={n} hash={ItemSync.WorldItemsHash():x8} cust={(cur != null ? cur.identifier : "-")} queue={queue}";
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

        /// <summary>当前显示的对话气泡（顾客 / 玩家 / 安全官）和里面的文字。</summary>
        private static string BubbleInfo()
        {
            var d = DialogUIManager.Instance;
            if (d == null) return "none";
            var parts = new List<string>();
            void Add(string who, TextBubble b)
            {
                if (b != null && b.gameObject.activeSelf && b.textfield != null) parts.Add(who + ":" + b.textfield.text);
            }
            Add("client", d.clientBubble);
            Add("player", d.playerBubble);
            Add("sec", d.secBubble);
            return parts.Count == 0 ? "（没有气泡）" : string.Join(" | ", parts);
        }

        /// <summary>早上的夜间报告：是否显示（它显示在日历窗口的"夜间报告"页里）、有几条。</summary>
        private static string MorningInfo()
        {
            var m = StartOfDayUIManager.Instance;
            var cal = AdvCalendarUIManager.Instance;
            if (m == null || cal == null) return "none";
            int lines = m.contentGroupObject != null ? m.contentGroupObject.transform.childCount : -1;
            bool shown = cal.UIPanel != null && cal.UIPanel.activeSelf && cal.nightlyReportSection != null && cal.nightlyReportSection.activeSelf;
            return $"{(shown ? "shown" : "hidden")} lines={lines}";
        }

        /// <summary>把指定物品挪到某个固定格子（客机上会被拦成请求）。</summary>
        private static string MoveItemTo(int uid, byte kind)
        {
            var item = CoopWorld.FindItem(uid);
            if (item == null) return "找不到物品 " + uid;
            foreach (var (r, inv) in CoopWorld.FixedInventories())
            {
                if (r.Kind != kind || !(inv is GameGridInventory g)) continue;
                var marker = g.TryFindOneValidInventorySlot(item, false);
                if (marker == null || marker.targetItem != null) return "目标格子放不下";
                marker.TryAcceptOnce(-1);
                return "ok";
            }
            return "没有这个格子";
        }

        private static void CloseMorningPanels()
        {
            try
            {
                var cal = AdvCalendarUIManager.Instance;
                if (cal != null && cal.UIPanel != null && cal.UIPanel.activeSelf) cal.CloseUI();
            }
            catch (Exception e) { Log("关早上面板出错 " + e.Message); }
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
                    case "activate":
                        {
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (it == null) { result = "找不到物品"; break; }
                            it.ActivateSlotItem();
                            break;
                        }
                    case "health": extra = PlayerStore.Instance.healthData.isWoundStable ? "stable" : "unstable"; break;
                    // 1.0
                    case "reactorspend":
                        {
                            var p = arg.Split(',');
                            var it = CoopWorld.FindItem(int.Parse(p[0]));
                            var node = ReactorUpgradeGraph.Find(p[1]);
                            if (it == null || node == null) { result = "找不到物品或节点"; break; }
                            extra = ItemUse.ActivateOnHost(it) ? "host" : "local";
                            ReactorUpgradeGraph.Spend(it, node);
                            break;
                        }
                    case "opencb":
                        {
                            // 只跑窗口的打开回调（废墟机器、隐藏储物箱第一次打开时生成东西），不真的打开窗口，主机不会跟着打开
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (it?.contentWindow == null) { result = "找不到物品或窗口"; break; }
                            it.contentWindow.openCallback?.Invoke();
                            extra = it.IsTag("RUINED_MACHINE_POPULATED_TAG") ? "populated-tag" : "-";
                            break;
                        }
                    case "usetool":
                        {
                            var p = arg.Split(',');
                            var tool = CoopWorld.FindItem(int.Parse(p[0]));
                            var target = CoopWorld.FindItem(int.Parse(p[1]));
                            if (tool == null || target == null) { result = "找不到物品"; break; }
                            tool.Target(target);
                            break;
                        }
                    case "confirmstate":
                        {
                            var gcu = GenericConfirmationUIManager.Instance;
                            extra = gcu != null && gcu.panel != null && gcu.panel.activeSelf ? "open|" + (gcu.bodyTMP != null ? gcu.bodyTMP.text : "") : "closed";
                            break;
                        }
                    case "confirmyes": GenericConfirmationUIManager.Instance?.ConfirmButtonPressed(); break;
                    case "stash":
                        {
                            var e2 = EmporiumEntry.Instance;
                            var s = e2.stashHolderElement.childItems.FirstOrDefault(HiddenStashHelper.IsStash);
                            string where = "holder";
                            if (s == null) { s = e2.afterhourInventory.childItems.FirstOrDefault(HiddenStashHelper.IsStash); where = "ground"; }
                            extra = s == null ? "none" : $"{s.uniqueId}|{where}|{(s.contentWindow != null && s.contentWindow.isLocked ? "locked" : "open")}|{(s.IsTag("HIDDEN_STASH_LOOTED_TAG") ? "looted" : "new")}";
                            break;
                        }
                    case "rep":
                        {
                            var r = PlayerStore.Instance.storeReputations?.FirstOrDefault(x => x != null && x.factionId == arg);
                            extra = r != null ? r.GetReputation().ToString() : "none";
                            break;
                        }
                    case "magnify":
                        {
                            var p = arg.Split(',');
                            var tool = CoopWorld.FindItem(int.Parse(p[0]));
                            var target = CoopWorld.FindItem(int.Parse(p[1]));
                            if (tool == null || target == null) { result = "找不到物品"; break; }
                            tool.Target(target);
                            var ui = InspectionUIManager.Instance;
                            extra = ui != null && ReferenceEquals(ui.currentInspectingItem, target) ? "client-open" : "not-open";
                            if (ui != null) ui.CloseUI();
                            break;
                        }
                    case "dismissbtn": PlayerStore.Instance.TryPlayerDismissCurrentClient(false); break;
                    case "scratcherui":
                        {
                            var ui = ScratcherUIManager.Instance;
                            extra = ui != null && ui.ui != null && ui.ui.activeSelf && ui.currentActiveScratcherItem != null ? ui.currentActiveScratcherItem.uniqueId.ToString() : "closed";
                            break;
                        }
                    case "scratchall":
                        {
                            var input = UnityEngine.Object.FindObjectOfType<ScratchInput>();
                            input?.OnAnyScratch();
                            for (int s = 1; s <= 3; s++) ScratcherUIManager.Instance.OnScratchComplete(s);
                            break;
                        }
                    case "closescratcher": ScratcherUIManager.Instance?.CloseUI(); break;
                    case "labelset":
                        {
                            var p = arg.Split(',');
                            var tool = CoopWorld.FindItem(int.Parse(p[0]));
                            var target = CoopWorld.FindItem(int.Parse(p[1]));
                            if (tool == null || target == null) { result = "找不到物品"; break; }
                            tool.Target(target);
                            // 只找显示出来、关联了特征的那几个（隐藏的模板元素没有特征）
                            var featField = HarmonyLib.AccessTools.Field(typeof(LabelerElement), "thisFeature");
                            var el = LabelerUIManager.Instance.verticalLayoutGroup.GetComponentsInChildren<LabelerElement>(false)
                                .FirstOrDefault(x => featField.GetValue(x) != null);
                            if (el == null) { extra = "no-element"; break; }
                            var feat = (ItemFeature)featField.GetValue(el);
                            int n = el.dropdown.options.Count;
                            int nv = (el.dropdown.value + 1) % Math.Max(1, n);
                            el.dropdown.SetValueWithoutNotify(nv);
                            try { el.OnDropdownValueChanged(); }
                            catch (Exception ex) { Log("游戏的改标签方法在客机上出错（请求已经在之前发出）：" + ex.Message); }
                            extra = target.itemFeatures.IndexOf(feat) + ":" + ItemConditionList.conditionLookup[feat.category][nv].identifier;
                            try { LabelerUIManager.Instance.CloseUI(); } catch { }
                            break;
                        }
                    case "rename":
                        {
                            var p = arg.Split(',');
                            var tool = CoopWorld.FindItem(int.Parse(p[0]));
                            var target = CoopWorld.FindItem(int.Parse(p[1]));
                            if (tool == null || target == null) { result = "找不到物品"; break; }
                            tool.Target(target);
                            var ui = LabelerBlueUIManager.Instance;
                            extra = ui.panel.activeSelf ? "open" : "closed";
                            ui.inputField.text = p[2];
                            ui.OnEditEnd(p[2]);
                            break;
                        }
                    case "clearname": LabelerBlueUIManager.Instance.OnClearButtonClick(); LabelerBlueUIManager.Instance.CloseUI(); break;
                    case "unload":
                        {
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (it == null) { result = "找不到物品"; break; }
                            it.TryUnloadAll(false);
                            break;
                        }
                    case "sort": InventorySortHelper.Sort((GameGridInventory)EmporiumEntry.Instance.invElement, false, false); break;
                    case "unsort": InventorySortHelper.Undo((GameGridInventory)EmporiumEntry.Instance.invElement); break;
                    case "groupmove":
                        {
                            // 选中这一件，在同一个格子里往右（或往下）挪到第一个放得下、又不和自己重叠的位置
                            var it = CoopWorld.FindItem(int.Parse(arg)) as GameItemElement;
                            var inv = it?.parentInventory;
                            var msh = ItemMultiSelectHandler.current;
                            if (it == null || inv == null || msh == null) { extra = "none"; break; }
                            CoopWorld.ReadPos(it, out int x0, out int y0, out int o0, out bool f0);
                            var b0 = new GridShapeBuilder(it.modifiedShape);
                            int w = b0.maxX - b0.minX + 1, h = b0.maxY - b0.minY + 1;
                            int dx = 0, dy = 0;
                            for (int tryY = 0; tryY < 12 && dx == 0 && dy == 0; tryY++)
                                for (int tryX = 0; tryX < 16; tryX++)
                                {
                                    int ddx = tryX - x0, ddy = tryY - y0;
                                    if (Math.Abs(ddx) < w && Math.Abs(ddy) < h) continue; // 和自己重叠
                                    var shape = new GridShapeBuilder(it.modifiedShape).SetTransform(tryX, tryY, f0, o0).Build();
                                    var marker = inv.TryInventorySlot(it, it.unitCount, shape, null);
                                    if (marker != null && marker.IsValid()) { dx = ddx; dy = ddy; break; }
                                }
                            if (dx == 0 && dy == 0) { extra = "no-space"; break; }
                            var sel = (List<GameItemElement>)HarmonyLib.AccessTools.Field(typeof(ItemMultiSelectHandler), "selectedItems").GetValue(msh);
                            sel.Clear();
                            sel.Add(it);
                            HarmonyLib.AccessTools.Method(typeof(ItemMultiSelectHandler), "CommitPrecisePlacement").Invoke(msh, new object[] { inv, dx, dy });
                            sel.Clear();
                            extra = (x0 + dx) + "," + (y0 + dy);
                            break;
                        }
                    case "redeemstamps": CommissaryUIManager.Instance?.OnRedeemAllButtonClick(); break;
                    case "where": extra = MapUIManager.Instance?.Current?.Id ?? "-"; break;
                    case "fillrequest":
                        {
                            // 像玩家在电脑上点"交付"一样：走 StoreRequestElement.OnClick（会被补丁变成请求）
                            var list = PlayerStore.Instance.storeRequests;
                            int i = int.Parse(arg);
                            if (list == null || i < 0 || i >= list.Count) { extra = "no-request"; break; }
                            var go = new GameObject("coop_test_request_element");
                            var el = go.AddComponent<StoreRequestElement>();
                            el.storeRequest = list[i];
                            el.OnClick();
                            UnityEngine.Object.Destroy(go);
                            break;
                        }
                    case "requestcount": extra = (PlayerStore.Instance.storeRequests?.Count ?? 0).ToString(); break;
                    case "scan":
                        {
                            // 走游戏里扫描仪界面按钮调用的那几个方法（会被补丁变成请求）
                            var p = arg.Split(',');
                            var it = CoopWorld.FindItem(int.Parse(p[1]));
                            if (it == null) { result = "找不到物品"; break; }
                            switch (p[0])
                            {
                                case "chemmatch": ChemScannerUIManager.MatchChemLabel(it, null, null, null); break;
                                case "chemconfront": ChemScannerUIManager.ConFrontChem(it, null); break;
                                case "watermatch": WaterScannerUIManager.MatchWaterLabel(it, null, null, null); break;
                                case "waterconfront": WaterScannerUIManager.ConfrontWater(it, null); break;
                            }
                            break;
                        }
                    case "strip":
                        {
                            var p = arg.Split(',');
                            var s = CoopWorld.FindItem(int.Parse(p[0]));
                            var w = CoopWorld.FindItem(int.Parse(p[1]));
                            if (s == null || w == null) { result = "找不到物品"; break; }
                            s.Target(w);
                            var ui = WaterStripUIManager.Instance;
                            extra = ui != null && ui.currentWaterContainer == w ? "open" : "not-open";
                            if (ui != null && ui.currentWaterContainer != null) ui.OnMatch();
                            break;
                        }
                    case "hopperrun":
                        {
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (it == null) { result = "找不到物品"; break; }
                            HopperHelper.RunAndRecord(it);
                            break;
                        }
                    case "predcheck":
                        {
                            // 只看能不能先放（不真的挪）：目标是 trash、main，或者某件机器的第一个格子
                            var p = arg.Split(',');
                            var it = CoopWorld.FindItem(int.Parse(p[0]));
                            GameInventory target = p[1] == "trash" ? EmporiumEntry.Instance.trashInvElement
                                : p[1] == "main" ? EmporiumEntry.Instance.invElement
                                : CoopWorld.ContentOf(CoopWorld.FindItem(int.Parse(p[1])), 0);
                            if (it == null || target == null) { extra = "none"; break; }
                            string why = ItemSync.WhyNotPredict(it, target, it.unitCount);
                            extra = why == null ? "yes" : "no:" + why;
                            break;
                        }
                    case "pos":
                        {
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (it == null) { extra = "none"; break; }
                            CoopWorld.ReadPos(it, out int px, out int py, out _, out _);
                            extra = px + "," + py;
                            break;
                        }
                    case "predmove":
                        {
                            // 像玩家拖动一样：在同一个格子里找个空位，走游戏的 TryAcceptOnce（会被补丁变成请求 + 本地预先执行）
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            var inv = it?.parentInventory;
                            if (it == null || inv == null) { extra = "none"; break; }
                            CoopWorld.ReadPos(it, out int x0, out int y0, out int o0, out bool f0);
                            SlotMarker mk = null;
                            int tx = -1, ty = -1;
                            for (int yy = 0; yy < 12 && mk == null; yy++)
                                for (int xx = 0; xx < 16; xx++)
                                {
                                    if (Math.Abs(xx - x0) < 2 && Math.Abs(yy - y0) < 2) continue;
                                    var shape = new GridShapeBuilder(it.modifiedShape).SetTransform(xx, yy, f0, o0).Build();
                                    var m = inv.TryInventorySlot(it, it.unitCount, shape, null);
                                    if (m != null && m.IsValid()) { mk = m; tx = xx; ty = yy; break; }
                                }
                            if (mk == null) { extra = "no-space"; break; }
                            string why = ItemSync.WhyNotPredict(it, inv, it.unitCount);
                            if (why != null) Log("客机不能先放的原因：" + why);
                            mk.TryAcceptOnce(it.unitCount);
                            CoopWorld.ReadPos(it, out int x1, out int y1, out _, out _);
                            extra = $"{tx},{ty}," + (x1 == tx && y1 == ty ? "instant" : "waiting");
                            break;
                        }
                    case "leaveworld":
                        CoopWorld.LeaveHostWorld();
                        extra = "clientworld=" + CoopWorld.IsClientWorld;
                        break;
                    case "gameover": extra = GameOverUIManager.Instance != null && GameOverUIManager.Instance.IsShowing ? "showing" : "not-showing"; break;
                    case "morning": extra = MorningInfo(); break;
                    case "bubble": extra = BubbleInfo(); break;
                    case "services": extra = StoreFlow.ServicesText(); break;
                    case "shutterview":
                        {
                            var f = HarmonyLib.AccessTools.Field(typeof(StoreShutterButton), "isClosed");
                            extra = StoreShutterButton.Instance == null || f == null ? "none" : ((bool)f.GetValue(StoreShutterButton.Instance) ? "closed" : "open");
                            break;
                        }
                    case "nightlogs": extra = MorningInfo(); break;
                    case "negostate": extra = NegoState(); break;
                    case "gunstate": extra = GunState(); break;
                    case "hud": extra = UI.Overlay.ShownStatus; break;
                    case "shot": CoopRunner.DevCoroutines.Enqueue(Shot(arg)); break;
                    case "hudtoggle": UI.Overlay.ToggleHud(); extra = Config.ShowHud.Value ? "on" : "off"; break;
                    case "panel":
                        if (arg == "open") UI.CoopPanel.Open(); else UI.CoopPanel.Close();
                        extra = UI.CoopPanel.IsOpen ? "open" : "closed";
                        break;
                    case "gun":
                        {
                            var ui = StoreUIManager.Instance;
                            var g = ui.shotgun.GetComponent<Shotgun>();
                            if ((arg == "up") == ui.isShootingMode) result = "已经是这个状态";
                            else if (arg == "up" && !g.CanPickup()) result = "客机上拿不起枪";
                            else g.OnClick();
                            break;
                        }
                    case "fire": StoreFlow.ClientFire(); break;
                    case "inspect":
                        {
                            var ui = InspectionUIManager.Instance;
                            ui.OnInspectItem(CoopWorld.FindItem(int.Parse(arg)));
                            extra = ui.confrontPanel.activeSelf ? "panel=on" : "panel=off";
                            ui.CloseUI();
                            break;
                        }
                    case "confront":
                        {
                            var p = arg.Split(',');
                            var item = CoopWorld.FindItem(int.Parse(p[0]));
                            int mask = int.Parse(p[1]);
                            var ui = InspectionUIManager.Instance;
                            if (item == null) { result = "找不到物品"; break; }
                            ui.OnInspectItem(item);
                            if (!ui.confrontPanel.activeSelf) { result = "没有质问选项"; ui.CloseUI(); break; }
                            ui.toggle1.isOn = (mask & 1) != 0;
                            ui.toggle2.isOn = (mask & 2) != 0;
                            ui.toggle3.isOn = (mask & 4) != 0;
                            ui.toggle4.isOn = (mask & 8) != 0;
                            ui.toggle5.isOn = (mask & 16) != 0;
                            ui.OnConfront();
                            result = $"ok（{item.identifier}，勾了 {mask}，面板{(ui.panel.activeSelf ? "没关" : "已关")}）";
                            break;
                        }
                    case "bargain":
                        {
                            var p = arg.Split(',');
                            StoreFlow.TestPressBargain((BargainType)int.Parse(p[0]), int.Parse(p[1]));
                            break;
                        }
                    case "nego":
                        if (arg == "BuyAll") NegociationUIManager.Instance.OnBuyAllClick();
                        else if (arg == "SellAll") NegociationUIManager.Instance.OnSellAllClick();
                        else if (arg == "Wholesale") NegociationUIManager.Instance.OnWholesaleClick();
                        else if (arg == "OfferAccept") NegociationUIManager.Instance.OnOfferAcceptClick();
                        else if (arg == "ConfirmYes") NegociationUIManager.Instance.OnConfirmPanelYes();
                        else if (arg == "ConfirmNo") NegociationUIManager.Instance.OnConfirmPanelNo();
                        else result = "不认识的按钮 " + arg;
                        break;
                    case "tabbtn":
                        {
                            // 交易平板上两个大按钮现在的样子："p=on;s=-"（on 能点、off 灰的、- 没有这个按钮）
                            var n = NegociationUIManager.Instance;
                            if (n == null) { extra = "none"; break; }
                            if (n.uiObject != null && !n.uiObject.activeSelf) n.OpenUI();
                            NegoSignature?.SetValue(n, null);
                            NegoRefreshNow?.Invoke(n, null);
                            extra = $"p={TabletButtonState(NegoPrimary?.GetValue(n))};s={TabletButtonState(NegoSecondary?.GetValue(n))}";
                            break;
                        }
                    case "selectbuy":
                        {
                            // 在平板列表里点一行选中这件，再按"买"
                            var n = NegociationUIManager.Instance;
                            var it = CoopWorld.FindItem(int.Parse(arg));
                            if (n == null || it == null) { result = "找不到物品"; break; }
                            if (!ReferenceEquals(NegoSelected?.GetValue(n), it)) NegoRowClick?.Invoke(n, new object[] { it });
                            var sel = NegoSelected?.GetValue(n) as GameItem;
                            extra = sel != null ? sel.uniqueId.ToString() : "0";
                            n.OnBuyAllClick();
                            break;
                        }
                    case "confirmshown": extra = ConfirmShown() ? "yes" : "no"; break;
                    case "custinfo":
                        {
                            var cc = CurrentBlueprint();
                            extra = cc == null ? "none"
                                : $"{cc.clientIntent}|intro={cc.isIntroduced}|gun={cc.gunOrderData?.mandatoryRequirements?.Count ?? -1}|wholesale={cc.isOfferWholesale}|barter={cc.barterOffer != null}";
                            break;
                        }
                    case "moveto":
                        {
                            var p = arg.Split(',');
                            result = MoveItemTo(int.Parse(p[0]), CoopWorld.InvBack);
                            break;
                        }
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
                    case "poster": StorePoster.Instance.OnClick(); break;
                    case "posterstate": extra = PosterState(); break;
                    case "machines": extra = MachineSummary(); break;
                    case "wildstate": extra = WildNetworkUI.IsOpen ? "open" : "closed"; break;
                    case "chemconfig":
                        {
                            // 像玩家一样点化学精加工机窗口里的第一个按钮（配置）
                            var m = CoopWorld.FindItem(int.Parse(arg));
                            if (MachineSync.WidgetsOf(m).Count > 0 && MachineSync.WidgetsOf(m)[0] is MachineryButton btn) btn.Select();
                            extra = ChemFinisherUIManager.Instance.UIPanel.activeSelf ? "open" : "closed";
                            break;
                        }
                    case "platebtn":
                        {
                            // 像玩家一样点加热板窗口里的第几个按钮，回复点完后本机的目标温度
                            var p2 = arg.Split(',');
                            var m = CoopWorld.FindItem(int.Parse(p2[0]));
                            var ws = MachineSync.WidgetsOf(m);
                            int idx = int.Parse(p2[1]);
                            if (idx < ws.Count && ws[idx] is MachineryButton pb) pb.Select();
                            extra = m.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt().ToString();
                            break;
                        }
                    case "chempick":
                        ChemFinisherUIManager.Instance.OnChemRecipeSelected(arg);
                        ChemFinisherUIManager.Instance.HideUI();
                        break;
                    case "pockets": extra = PocketSummary(); break;
                    case "scavenge": ScavHelper.ScavengeDumpingGrounds(); break;
                    case "grabscav":
                        {
                            // 拿地上第一件东西，按游戏放东西的方式（SlotMarker.TryAcceptOnce）放进背包，没有背包就放口袋
                            var e2 = EmporiumEntry.Instance;
                            var pick = e2.afterhourInventory.childItems.FirstOrDefault(x => x != null && !HiddenStashHelper.IsStash(x));
                            if (pick == null) { result = "地上没有东西"; break; }
                            var targets = new List<GameInventory>();
                            var bag = e2.afterhourPocketSlotInvBackpack.childItems.Count > 0 ? e2.afterhourPocketSlotInvBackpack.childItems[0] : null;
                            if (bag != null) targets.AddRange(CoopWorld.ContentsOf(bag));
                            targets.Add(e2.afterhourPocketSlotInvLeft);
                            targets.Add(e2.afterhourPocketSlotInvRight);
                            SlotMarker marker = null;
                            foreach (var t in targets) { marker = t?.TryFindOneValidInventorySlot(pick); if (marker != null) break; }
                            if (marker == null) { result = "没地方放 " + pick.identifier; break; }
                            marker.TryAcceptOnce(-1);
                            result = $"uid={pick.uniqueId}|{pick.identifier}→{CoopWorld.RefOf(marker.inventory)}";
                            break;
                        }
                    case "tab":
                        {
                            var p2 = arg.Split(',');
                            var it = CoopWorld.FindItem(int.Parse(p2[0]));
                            MachineSync.TabsOf(it)[0].Select(int.Parse(p2[1]), notify: true);
                            break;
                        }
                    case "record":
                        if (arg == "open") RecordUIManager.Instance.OpenUI(); else RecordUIManager.Instance.CloseUI();
                        break;
                    case "recordstate": extra = (RecordOpenNow() ? "open|" : "closed|") + RecordText(); break;
                    case "call":
                        PhoneUIManager.Instance.OpenUI();
                        PhoneUIManager.Instance.AutoCall(long.Parse(arg));
                        break;
                    case "phonestate":
                        extra = (PhoneSync.ClientMirroring ? "call" : "none") + "|" + (PhoneUIManager.Instance.currentPhoneClient?.GetLocalizedDisplayName() ?? "-");
                        break;
                    case "hang": PhoneUIManager.Instance.StopCall(); break;
                    case "phoneclose": PhoneUIManager.Instance.CloseUI(); break;
                    case "cassette": PressCassette(arg); break;
                    case "cassettestate": extra = CassetteState(); break;
                    case "openwin":
                        {
                            var w = WindowTestItem(arg == "" ? 0 : int.Parse(arg));
                            if (w == null) { result = "没有能打开的物品"; break; }
                            ItemMouseDoubleClickHandler.current.OpenContentAction(w, (Vector2)((GameItemElement)w).rectTransform.position);
                            result = "uid=" + w.uniqueId;
                            break;
                        }
                    case "closewin": CoopWorld.FindItem(int.Parse(arg))?.CloseContentWindow(); break;
                    case "winopen": extra = WinOpen(int.Parse(arg)) ? "open" : "closed"; break;
                    case "commissarystate": extra = CommissaryOpen() ? "open" : "closed"; break;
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
                    case "pick":
                        {
                            // 点游戏原版选背包窗口里的第 arg 个选项
                            var ee = EmporiumEntry.Instance;
                            int idx = int.Parse(arg);
                            if (ee.choices == null || idx >= ee.choices.Count) { result = "没有这个选项（选项 " + (ee.choices?.Count ?? 0) + " 个）"; break; }
                            ee.FindChoiceAction(ee.choices[idx].Item1)?.Invoke();
                            result = "ok " + arg;
                            break;
                        }
                    case "backpackwin": extra = BackpackWindowOpen() ? "open" : "closed"; break;
                    case "storewin": extra = StoreWindowsHidden(out string sw) ? "hidden" : sw; break;
                    case "travel": MapUIManager.Instance.Travel(AfterhourLocation.Get(arg)); break;
                    case "return":
                        MapUIManager.Instance.Return();
                        // 地上还有东西：本机弹出"确定离开吗"，测试里点确定（之后才发起投票）
                        if (GenericConfirmationUIManager.Instance != null && GenericConfirmationUIManager.Instance.panel.activeSelf)
                        {
                            GenericConfirmationUIManager.Instance.ConfirmButtonPressed();
                            result = "ok（确认了地上的东西）";
                        }
                        break;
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
            // 等 2.5 秒再点，开窗口测试时能截到投票窗口
            CoopRunner.After(2.5f * Slow, () => answer(voteId, true));
        }

        private static int _shotNo;

        /// <summary>
        /// 开发版截屏：等这一帧画完，读屏幕像素存成 PNG，放在 ModData\probably_stolen_together\shots\。
        /// 用 ReadPixels + 游戏给 mod 的数据目录，不用 ScreenCapture（扫描器把它算作文件权限）。无窗口模式下没有画面，跳过。
        /// </summary>
        internal static IEnumerator Shot(string name)
        {
            if (Application.isBatchMode) yield break;
            yield return new WaitForEndOfFrame();
            try
            {
                int w = Screen.width, h = Screen.height;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                byte[] png = tex.EncodeToPNG();
                UnityEngine.Object.Destroy(tex);
                string file = $"shots/{Role}_{++_shotNo:00}_{name}.png";
                ModHelper.WriteModDataFileBytes(ModInfo.Id, file, png);
                Log("截屏 " + file);
            }
            catch (Exception e) { Log("截屏失败: " + e.Message); }
        }

        /// <summary>两边同时截屏（客机那边通过测试命令）。</summary>
        private static IEnumerator ShotBoth(string name)
        {
            yield return ClientDo("shot", name);
            yield return Shot(name);
        }
    }
}
#endif
