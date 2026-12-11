using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 整店快照（加入、换日、重连都用它）。
    /// 主机：照游戏存档的做法把各格子编码进 PlayerStore 的 JSON 字段，再用游戏自己的 ES3 把 PlayerStore 和 StoreStation
    ///      序列化成字节（纯内存，不碰文件），gzip 后分片发送。
    /// 客机：收齐后进入游戏场景，拦截 PlayerStore.PreLoadStore / LoadGame，把"从存档文件读"换成"从快照读"，其余步骤照游戏原样执行。
    /// 客机载入后 PlayerStore.saveSlotId = 假槽号，任何存档都会被拦下。
    /// </summary>
    internal static class Snapshot
    {
        private const int ChunkSize = 256 * 1024;
        private const int ChunksPerFrame = 3;

        private static int _nextId = 1;
        private static readonly Queue<SnapshotChunkMsg> Outgoing = new Queue<SnapshotChunkMsg>();

        // 客机接收中
        private static int _rxId;
        private static byte[] _rxBuffer;
        private static int _rxChunks, _rxGot;
        private static bool[] _rxHave;
        private static SnapshotReason _rxReason;
        private static float _rxLastAt;
        private static float _lastRetryAsk = -100f;

        // 主机：快照发完后等客机回报 WorldReady；太久没回报就重发（最多两次）
        private const float ReadyTimeout = 180f;
        private static bool _awaitingReady;
        private static float _sentAt;
        private static int _autoResends;

        /// <summary>客机：等着在游戏场景里载入的快照。</summary>
        internal static byte[] PendingStore, PendingStation;
        internal static int PendingId;

        public static bool ClientLoading => PendingStore != null;

        public static void Init()
        {
            CoopSession.On(MsgType.SnapshotBegin, m => OnBegin((SnapshotBeginMsg)m));
            CoopSession.On(MsgType.SnapshotChunk, m => OnChunk((SnapshotChunkMsg)m));
            CoopSession.On(MsgType.WorldReady, m => OnWorldReady((WorldReadyMsg)m));
            CoopSession.Connected += OnConnected;
            CoopSession.RemoteLeft += _ => { Outgoing.Clear(); CoopWorld.RemoteWorldReady = false; };
            ModHook.OnGameLoadedLate += OnGameLoadedLate;
        }

        private static void OnConnected()
        {
            _autoResends = 0;
            if (CoopSession.IsHost)
            {
                CoopWorld.RemoteWorldReady = false;
                if (CoopWorld.InStoreScene) SendToClient(SnapshotReason.Join);
                // 还在主菜单或读档中：等 OnGameLoadedLate 再发
            }
            else
            {
                CoopWorld.WorldLoaded = false;
            }
        }

        /// <summary>主机读档进店后（或者客机从快照载入后）游戏会触发这个事件。</summary>
        private static void OnGameLoadedLate() => OnHostWorldReady();

        /// <summary>
        /// 主机的店准备好了（读档完成，或者新游戏的初始存档写完）：客机已经连着、还没拿到快照的话，现在发。
        /// 新游戏不会触发 OnGameLoadedLate，以前客机在主机开局时连上就一直收不到快照（用户 2026-11-23：主机在开局的时候客机加入，看不到主机画面）。
        /// </summary>
        internal static void OnHostWorldReady()
        {
            if (CoopSession.IsHost && CoopSession.IsConnected && !CoopWorld.RemoteWorldReady && Outgoing.Count == 0)
                CoopRunner.After(1f, () => { if (CoopSession.IsConnected && !CoopWorld.RemoteWorldReady && Outgoing.Count == 0) SendToClient(SnapshotReason.Join); });
        }

        // ───────────── 主机 ─────────────

        public static void SendToClient(SnapshotReason reason)
        {
            if (!CoopSession.IsHost || !CoopSession.IsConnected || !CoopWorld.InStoreScene) return;
            CoopSession.NotifyBusy(60);
            byte[] data;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                byte[] raw = Build();
                data = Gzip(raw);
                CoopLog.Info($"快照已生成（{reason}）：原始 {raw.Length / 1024} KB，压缩后 {data.Length / 1024} KB，用时 {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception e)
            {
                CoopLog.Error("生成快照失败: " + e);
                return;
            }

            int id = _nextId++;
            int chunks = (data.Length + ChunkSize - 1) / ChunkSize;
            CoopWorld.RemoteWorldReady = false;
            _awaitingReady = true;
            _sentAt = Time.unscaledTime;
            Outgoing.Clear();
            CoopSession.Send(new SnapshotBeginMsg { SnapId = id, TotalBytes = data.Length, ChunkCount = chunks, Reason = reason, Day = StoreStation.Instance.dayCounter }, Delivery.Reliable);
            for (int i = 0; i < chunks; i++)
            {
                int off = i * ChunkSize;
                Outgoing.Enqueue(new SnapshotChunkMsg { SnapId = id, Index = i, Data = data, Offset = off, Count = Math.Min(ChunkSize, data.Length - off) });
            }
        }

        /// <summary>每帧最多发几片，避免一下子塞满 Steam 的发送缓冲。</summary>
        public static void Update()
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < ChunksPerFrame && Outgoing.Count > 0; i++)
            {
                if (!CoopSession.IsConnected) { Outgoing.Clear(); return; }
                CoopSession.Send(Outgoing.Dequeue(), Delivery.Reliable);
                if (Outgoing.Count == 0) _sentAt = now;
            }

            // 主机：发完很久客机都没回报载入完成（快照丢了、客机载入出错），重发
            if (CoopSession.IsHost && CoopSession.IsConnected && _awaitingReady && !CoopWorld.RemoteWorldReady
                && Outgoing.Count == 0 && now - _sentAt > ReadyTimeout && _autoResends < 2 && CoopWorld.InStoreScene)
            {
                _autoResends++;
                CoopLog.Warn($"P2 {ReadyTimeout} 秒内没有回报载入完成，重发快照（第 {_autoResends} 次）");
                SendToClient(SnapshotReason.Join);
            }

            // 客机：快照收到一半，30 秒没有新的分片：丢掉，请主机重发
            if (CoopSession.IsClient && _rxBuffer != null && now - _rxLastAt > 30f)
            {
                CoopLog.Warn($"快照 #{_rxId} 收到 {_rxGot}/{_rxChunks} 片后 30 秒没有新的分片，请主机重发");
                _rxBuffer = null;
                _rxHave = null;
                AskResend();
            }
        }

        /// <summary>客机：快照没收全、解析或载入失败时，请主机重发（15 秒内最多问一次）。</summary>
        internal static void AskResend()
        {
            if (!CoopSession.IsClient || !CoopSession.IsConnected) return;
            float now = Time.unscaledTime;
            if (now - _lastRetryAsk < 15f) return;
            _lastRetryAsk = now;
            CoopWorld.SendRequest(RequestKind.SnapshotRetry);
        }

        /// <summary>主机：客机请求重发快照。</summary>
        internal static void HostResend()
        {
            if (!CoopSession.IsHost || !CoopSession.IsConnected || !CoopWorld.InStoreScene) return;
            if (Outgoing.Count > 0) return;   // 正在发
            CoopLog.Info("P2 请求重发快照");
            SendToClient(SnapshotReason.Join);
        }

        private static byte[] Build()
        {
            var store = PlayerStore.Instance;
            var e = EmporiumEntry.Instance;
            // 和 PlayerStore.SaveGame 开头完全一样：把各格子编码进 JSON 字段，物品特征会被收集进 savedItemFeatureList
            store.savedItemFeatureList = new List<ItemFeature>();
            store.mainInvJSON = store.EncodeSaveItem("save_bag", e.invElement, e.invWindow);
            store.backInvJSON = store.EncodeSaveItem("back_inv_save_bag", e.backInvinvElement, e.backInvWindow);
            store.hiddenInvJSON = store.EncodeSaveItem("hidden_save_bag", e.hiddenElement, e.hiddenWindow);
            store.showcaseInvJSON = store.EncodeSaveItem("showcase_save_bag", e.showcaseElement, e.showcaseWindow);
            store.soldInvJSON = store.EncodeSaveItem("sold_save_bag", e.soldElement, null);
            store.hirelingInvJSON = store.EncodeSaveItem("save_bag", e.hirelingInv, e.hirelingWindow);
            store.vendingMachineInvJSON = store.EncodeSaveItem("save_bag", e.vendingMachineElement, e.vendingMachineWindow);
            store.vendingFountainInvJSON = store.EncodeSaveItem("save_bag", e.vendingFountainElement, e.vendingFountainWindow);
            store.trashcanInvJSON = store.EncodeItem(e.trashcan);
            store.docInvJSON = store.EncodeItem(e.dossier);
            store.cassettePlayerInvJSON = store.EncodeSaveItem("save_bag", e.cassettePlayerElement, e.cassettePlayerWindow);
            // 1.0：垃圾场的暗藏储物箱。和存档一样，人在垃圾场时先把它收回暂存格再编码，编码完放回地上
            HiddenStashHelper.ParkForSave();
            try { store.dumpingGroundStashInvJSON = store.EncodeSaveItem("save_bag", e.stashHolderElement, e.stashHolderWindow); }
            finally { HiddenStashHelper.RestoreAfterSave(); }

            byte[] ps = ES3.Serialize<PlayerStore>(store);
            byte[] st = ES3.Serialize<StoreStation>(StoreStation.Instance);
            store.savedItemFeatureList = new List<ItemFeature>();

            var w = new NetWriter();
            w.PutBytes(ps, 0, ps.Length);
            w.PutBytes(st, 0, st.Length);
            var result = new byte[w.Length];
            Buffer.BlockCopy(w.Data, 0, result, 0, w.Length);
            return result;
        }

        private static void OnWorldReady(WorldReadyMsg m)
        {
            if (!CoopSession.IsHost) return;
            CoopLog.Info($"P2 已载入快照 #{m.SnapId}，开始同步增量");
            CoopWorld.RemoteWorldReady = true;
            _awaitingReady = false;
            _autoResends = 0;
            ItemSync.OnRemoteWorldReady();
            StoreFlow.OnRemoteWorldReady();
            PlayerMirror.OnRemoteWorldReady();
            WindowSync.OnRemoteWorldReady();
        }

        // ───────────── 客机 ─────────────

        private static void OnBegin(SnapshotBeginMsg m)
        {
            if (!CoopSession.IsClient) return;
            _rxId = m.SnapId;
            _rxBuffer = new byte[m.TotalBytes];
            _rxChunks = m.ChunkCount;
            _rxGot = 0;
            _rxHave = new bool[m.ChunkCount];
            _rxReason = m.Reason;
            _rxLastAt = Time.unscaledTime;
            CoopWorld.WorldLoaded = false;
            CoopLog.Info($"开始接收快照 #{m.SnapId}（{m.Reason}，第 {m.Day} 天，{m.TotalBytes / 1024} KB，{m.ChunkCount} 片）");
            UI.Overlay.Toast(m.Reason == SnapshotReason.NewDay ? L.T("toast_new_day_sync") : L.T("toast_receiving_world", UI.Overlay.Who(1)), 4f);
            if (m.ChunkCount == 0) Complete();
        }

        private static void OnChunk(SnapshotChunkMsg m)
        {
            if (!CoopSession.IsClient || m.SnapId != _rxId || _rxBuffer == null) return;
            if (m.Index < 0 || m.Index >= _rxChunks || _rxHave[m.Index]) return;
            Buffer.BlockCopy(m.Data, 0, _rxBuffer, m.Index * ChunkSize, m.Count);
            _rxHave[m.Index] = true;
            _rxLastAt = Time.unscaledTime;
            _rxGot++;
            if (_rxGot == _rxChunks) Complete();
        }

        private static void Complete()
        {
            try
            {
                byte[] raw = Gunzip(_rxBuffer);
                var r = new NetReader(raw, 0, raw.Length);
                PendingStore = r.GetBytes();
                PendingStation = r.GetBytes();
                PendingId = _rxId;
            }
            catch (Exception e)
            {
                CoopLog.Error("快照解析失败: " + e);
                UI.Overlay.Toast(L.T("toast_world_failed", UI.Overlay.Who(1)), 5f);
                AskResend();
                return;
            }
            finally
            {
                _rxBuffer = null;
                _rxHave = null;
            }
            CoopLog.Info($"快照 #{PendingId} 接收完成，进入店铺场景");
            // 载入场景加读快照可能让主线程卡几十秒，先告诉主机别按超时断开
            CoopSession.NotifyBusy(180);
            UI.CoopPanel.Close();
            NewGameData.Instance.saveSlot = CoopWorld.ClientSlotSentinel;
            NewGameData.Instance.saveFile = null;
            try
            {
                string scene = SceneManager.GetActiveScene().name;
                if (scene == "EmporiumMenu" && MainMenuUIController.Instance != null)
                    MainMenuUIController.Instance.StartNewGameClick();
                else
                    SceneManager.LoadScene("InventoryScene", LoadSceneMode.Single);
            }
            catch (Exception e)
            {
                CoopLog.Error("进入店铺场景失败: " + e);
            }
        }

        /// <summary>代替 PlayerStore.LoadGame：和游戏原版一样的步骤，只是把读存档文件换成读快照。</summary>
        internal static void LoadFromSnapshot(PlayerStore store)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] ps = PendingStore, st = PendingStation;
            int id = PendingId;
            CoopWorld.LoadedHostWorld = true;
            using (CoopWorld.Apply())
            try
            {
                store.saveSlotId = CoopWorld.ClientSlotSentinel;
                FireModHook("FireOnGameLoadedInit");
                ES3.DeserializeInto<PlayerStore>(ps, store);
                ES3.DeserializeInto<StoreStation>(st, StoreStation.Instance);
                // 夜间报告只在新的一天弹出。中途加入、重连时主机白天新增的几条记录不该当成早上的报告弹出来
                // （游戏读档后看 nightLogs 是否为空来决定要不要弹报告）
                if (_rxReason != SnapshotReason.NewDay) store.nightLogs?.Clear();
                // 1.0：自定义难度要在读完存档后先装上，后面的倍率（违禁品加价等）都看它
                if (store.difficultyId == "custom") CustomDifficulty.LoadRun(store.customDifficultyCode);
                store.contrabandMarkupCritial = PlayerStore.ScaleContrabandMarkup(150);
                StoreService.HealIntroducedAfterLoad();
                StoreClientData.HealButcherArrestAfterLoad();
                NetworkUpgrade.AddMissingAfterLoad();
                StoreReputation.AddMissingPerksAfterLoad();
                store.difficultyId = Difficulty.ResolveId(store.difficultyId, store.isHardMode);
                store.isHardMode = Difficulty.IsHardOrAbove();
                FireModHook("FireOnDifficultyApplied", store.difficultyId);
                store.saveSlotId = CoopWorld.ClientSlotSentinel;
                FireModHook("FireOnGameLoadedEarly");
                if (StartingPerk.IsMinimalist() || StartingPerk.IsAscetic()) EmporiumEntry.Instance.SetSmallInv();
                // 1.0 的读档每一步单独保护，一步出错只跳过这一步（和原版一样）
                Guarded("power", store.LoadPower);
                Guarded("store poster", StorePoster.LoadStorePoster);
                Guarded("shotgun", Shotgun.LoadShotgun);
                if (PCUIManager.Instance != null && PCUIManager.Instance.storePC != null) Guarded("store PC", PCUIManager.Instance.storePC.RefreshState);
                FireModHook("FireOnGameLoadedNormal");

                var e = EmporiumEntry.Instance;
                Decode(store, "main inventory", store.mainInvJSON, e.invElement);
                Decode(store, "back room", store.backInvJSON, e.backInvinvElement);
                Decode(store, "hidden inventory", store.hiddenInvJSON, e.hiddenElement);
                Decode(store, "showcase", store.showcaseInvJSON, e.showcaseElement);
                Decode(store, "sold items", store.soldInvJSON, e.soldElement);
                Decode(store, "hirelings", store.hirelingInvJSON, e.hirelingInv);
                Decode(store, "vending machine", store.vendingMachineInvJSON, e.vendingMachineElement);
                Decode(store, "vending fountain", store.vendingFountainInvJSON, e.vendingFountainElement);
                Decode(store, "trashcan", store.trashcanInvJSON, (GameInventory)e.trashcan.contentWindow.child);
                Decode(store, "dossier", store.docInvJSON, (GameInventory)e.dossier.contentWindow.child);
                Decode(store, "hidden stash", store.dumpingGroundStashInvJSON, e.stashHolderElement);
                if (!string.IsNullOrEmpty(store.cassettePlayerInvJSON))
                {
                    e.cassettePlayerElement.Expel(e.cassettePlayer);
                    Decode(store, "cassette player", store.cassettePlayerInvJSON, e.cassettePlayerElement);
                    if (e.cassettePlayerElement.childItem != null) e.cassettePlayer = e.cassettePlayerElement.childItem;
                    else e.cassettePlayerElement.UncheckedAccept(e.cassettePlayer);
                }

                // 物品特征按 uniqueId 挂回物品（和原版一样；1.0 起暂存格里的东西也算，"restritedMarkUp" 不再恢复）
                var allItems = e.GetAllItems();
                allItems.AddRange(HiddenStashHelper.GetParkedItems());
                foreach (var item in allItems) item.RemoveAllFeature();
                var byId = new Dictionary<int, GameItem>();
                foreach (var item in allItems) if (!byId.ContainsKey(item.uniqueId)) byId.Add(item.uniqueId, item);
                foreach (var f in store.savedItemFeatureList)
                    if (f.category != "restritedMarkUp" && byId.TryGetValue(f.parentItemUniqueId, out var owner)) owner.itemFeatures.Add(f);
                store.savedItemFeatureList.Clear();

                store.saveSlotId = CoopWorld.ClientSlotSentinel;
                store.AlwayCall();
                StoreVendingMachine.Instance.gameObject.SetActive(store.isVendingMachineUnlocked);
                if (store.isVendingMachineUnlocked) StoreVendingMachine.Instance.UpdateSprite();
                StoreVendingFountain.Instance.gameObject.SetActive(store.isVendingFountainUnlocked);
                if (store.isVendingFountainUnlocked) StoreVendingFountain.Instance.UpdateSprite();
                PermitHelper.ReapplyPermits();
                Shotgun.ReturnIfLostWithPermit();
                FireModHook("FireOnGameLoadedLate");
            }
            finally
            {
                // 反序列化会把槽号改成主机的；中途出错时也要改回假槽号，保证这个世界永远不会写进客机自己的存档
                store.saveSlotId = CoopWorld.ClientSlotSentinel;
            }
            PendingStore = PendingStation = null;
            CoopLog.Info($"已从快照 #{id} 载入主机的店（{sw.ElapsedMilliseconds} ms）");

            // 等场景其余部分 Start 完再告诉主机
            CoopRunner.After(0.5f, () =>
            {
                if (!CoopSession.IsClient || !CoopSession.IsConnected) return;
                // 单人游戏只会在早上读档，读完卷帘门总是关着的；营业中加入时要把卷帘门画面打开，不然看不到顾客
                try
                {
                    if (PlayerStore.Instance.storeState == PlayerStore.StoreState.OPEN && StoreShutterButton.Instance != null)
                        using (CoopWorld.Apply()) StoreShutterButton.Instance.OpenShutter();
                }
                catch (Exception e) { CoopLog.Warn("打开卷帘门画面出错: " + e.Message); }
                CoopWorld.WorldLoaded = true;
                ItemSync.OnLocalWorldLoaded();
                StoreFlow.OnLocalWorldLoaded();
                CoopSession.Send(new WorldReadyMsg { SnapId = id }, Delivery.Reliable);
            });
        }

        private static void Guarded(string what, Action step)
        {
            try { step(); }
            catch (Exception ex) { CoopLog.Warn($"载入快照时 '{what}' 出错，跳过: {ex.Message}"); }
        }

        /// <summary>和 1.0 的 PlayerStore.DecodeSavedInventory 一样：一个格子解码出错只丢这一格。</summary>
        private static void Decode(PlayerStore store, string what, string json, GameInventory inv)
        {
            try { store.DecodeSaveItem(json, inv); }
            catch (Exception ex) { CoopLog.Warn($"载入快照时解码 '{what}' 出错，这一格没有恢复: {ex.Message}"); }
        }

        // ModHook 的 Fire* 是 internal 的，用 AccessTools 调用，让其他官方 mod 在客机上也能收到"读档完成"之类的事件。
        // 每个方法名都写死（游戏的 mod 扫描器要求反射目标能静态确定）。
        private static readonly System.Reflection.MethodInfo FireInit = AccessTools.Method(typeof(ModHook), "FireOnGameLoadedInit");
        private static readonly System.Reflection.MethodInfo FireEarly = AccessTools.Method(typeof(ModHook), "FireOnGameLoadedEarly");
        private static readonly System.Reflection.MethodInfo FireNormal = AccessTools.Method(typeof(ModHook), "FireOnGameLoadedNormal");
        private static readonly System.Reflection.MethodInfo FireLate = AccessTools.Method(typeof(ModHook), "FireOnGameLoadedLate");
        private static readonly System.Reflection.MethodInfo FireDifficulty = AccessTools.Method(typeof(ModHook), "FireOnDifficultyApplied");

        private static void FireModHook(string name, params object[] args)
        {
            System.Reflection.MethodInfo mi;
            switch (name)
            {
                case "FireOnGameLoadedInit": mi = FireInit; break;
                case "FireOnGameLoadedEarly": mi = FireEarly; break;
                case "FireOnGameLoadedNormal": mi = FireNormal; break;
                case "FireOnGameLoadedLate": mi = FireLate; break;
                case "FireOnDifficultyApplied": mi = FireDifficulty; break;
                default: return;
            }
            try { mi?.Invoke(null, args.Length == 0 ? null : args); }
            catch (Exception e) { CoopLog.Warn($"触发 ModHook.{name} 出错: {e.InnerException?.Message ?? e.Message}"); }
        }

        // ───────────── 压缩 ─────────────

        private static byte[] Gzip(byte[] data) => Gz.Pack(data);

        private static byte[] Gunzip(byte[] data) => Gz.Unpack(data);
    }

    // ───────────── 客机：把读存档换成读快照 ─────────────

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.PreLoadStore))]
    internal static class Snapshot_PreLoadStore
    {
        private static bool Prefix(ref PlayerStore __result)
        {
            if (!Snapshot.ClientLoading) return true;
            try { __result = ES3.Deserialize<PlayerStore>(Snapshot.PendingStore); }
            catch (Exception e) { CoopLog.Error("快照预读失败: " + e); __result = null; }
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.LoadGame))]
    internal static class Snapshot_LoadGame
    {
        private static bool Prefix(PlayerStore __instance)
        {
            if (!Snapshot.ClientLoading) return true;
            try { Snapshot.LoadFromSnapshot(__instance); }
            catch (Exception e)
            {
                CoopLog.Error("从快照载入失败: " + e);
                Snapshot.PendingStore = Snapshot.PendingStation = null;
                UI.Overlay.Toast(L.T("toast_world_failed", UI.Overlay.Who(1)), 5f);
                Snapshot.AskResend();
            }
            return false;
        }
    }
}
