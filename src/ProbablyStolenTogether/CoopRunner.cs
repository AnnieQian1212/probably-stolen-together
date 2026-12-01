using System;
using System.Collections.Generic;
using ProbablyStolenTogether.Debugging;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using ProbablyStolenTogether.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTogether
{
    /// <summary>
    /// 常驻对象：每帧驱动网络和同步，画 IMGUI，提供简单的延时任务（不用协程，避免被安全扫描误判）。
    /// </summary>
    internal sealed class CoopRunner : MonoBehaviour
    {
        private struct Timer
        {
            public float At;
            public Action Action;
        }

        private static readonly List<Timer> Timers = new List<Timer>();
        private static readonly List<Timer> DueTimers = new List<Timer>();
        private static string _lastScene;
        private static bool _startupLogged;

        /// <summary>在 <paramref name="seconds"/> 秒后（真实时间）在主线程执行。</summary>
        public static void After(float seconds, Action action)
        {
            Timers.Add(new Timer { At = Time.unscaledTime + seconds, Action = action });
        }

#if COOP_DEV
        /// <summary>
        /// 开发版：自动测试要在这里跑的协程（截屏要等到一帧画完）。由本对象自己在 Update 里启动，
        /// 因为扫描器不允许别的类对这个 MonoBehaviour 调 StartCoroutine。
        /// </summary>
        internal static readonly Queue<System.Collections.IEnumerator> DevCoroutines = new Queue<System.Collections.IEnumerator>();
#endif

        private void Awake()
        {
            Overlay.Parent = transform;
            SceneManager.sceneLoaded += OnSceneLoaded;
#if COOP_DEV
            AutoTest.ParseArgs();
#endif
        }

        private void Start()
        {
            // 如果 mod 是在当前场景加载过程中启用的，可能错过了这一次 sceneLoaded
            var active = SceneManager.GetActiveScene();
            if (active.name != _lastScene) OnSceneLoaded(active, LoadSceneMode.Single);
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            CoopPanel.Close();
            Overlay.Destroy();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            _lastScene = scene.name;
            CoopLog.Info($"场景已加载: {scene.name} ({scene.buildIndex})");
            MainMenuButton.OnSceneLoaded(scene.name);
            // 回到主菜单 = 这一局联机结束：关掉房间或断开，清掉旧的状态。
            // 用户 2026-11-23：主机回主菜单后房间还开着（日志里直到退出游戏才结束会话），
            // 别人从好友列表进来进不去，自己也没法加入别人的房间，联机面板一直显示旧状态。
            if (scene.name == "EmporiumMenu")
            {
                if (CoopSession.IsActive)
                    CoopSession.Leave("menu");
                CoopSession.ClearStatus();
            }
            if (scene.name == "EmporiumMenu")
            {
                Sync.DisconnectFlow.ResetState();
                // 不管从哪条路回到主菜单（主机掉线、结局画面、Esc 菜单），只要刚才在主机的世界里，就照原版清掉单例
                if (CoopWorld.IsClientWorld) CoopWorld.LeaveHostWorld();
            }
            // 客机从主机的世界回到主菜单：把假存档槽号清掉，免得"继续游戏"去读一个不存在的存档
            if (scene.name == "EmporiumMenu" && NewGameData.Instance != null && NewGameData.Instance.saveSlot == CoopWorld.ClientSlotSentinel)
            {
                NewGameData.Instance.saveSlot = -1;
                NewGameData.Instance.saveFile = null;
            }
            if (!_startupLogged && scene.name == "EmporiumMenu")
            {
                _startupLogged = true;
                After(2f, LogStartupInfo);
                After(2.5f, JoinFromLaunchArgs);
#if COOP_DEV
                var test = AutoTest.Begin();
                if (test != null) StartCoroutine(test);
#endif
            }
        }

        private static bool _steamHooked;

        /// <summary>Steam 就绪后注册一次"加入游戏"回调。</summary>
        private static void HookSteam()
        {
            if (_steamHooked || !SteamLobby.SteamReady) return;
            _steamHooked = true;
            SteamLobby.Init();
            SteamLobby.JoinRequested += OnJoinRequested;
        }

        /// <summary>好友列表里点了"加入游戏"（游戏已经开着）。Steam 回调里不直接切换会话，留到下一帧。</summary>
        private static void OnJoinRequested(Steamworks.CSteamID lobby)
        {
            After(0f, () =>
            {
                if (CoopSession.IsActive)
                {
                    Overlay.Toast(L.T("toast_already_in_session"));
                    return;
                }
                if (SceneManager.GetActiveScene().name != "EmporiumMenu")
                {
                    // 加入后会载入主机的店，正在玩的单人进度没存就会丢，所以只在主菜单加入
                    Overlay.Toast(L.T("toast_join_from_menu"), 4f);
                    return;
                }
                CoopSession.JoinSteam(lobby);
                CoopPanel.Open();
            });
        }

        /// <summary>游戏是被 Steam"加入游戏"启动的（命令行带 +connect_lobby），进主菜单后自动加入。</summary>
        private static void JoinFromLaunchArgs()
        {
            if (CoopSession.IsActive || !SteamLobby.TryGetLaunchLobby(out var lobby)) return;
            CoopLog.Info($"启动参数里有大厅 {lobby.m_SteamID}，自动加入");
            CoopSession.JoinSteam(lobby);
            CoopPanel.Open();
        }

        private void Update()
        {
#if COOP_DEV
            FrameProbe.BeginFrame();
            long t0 = FrameProbe.Now();
            HookSteam();
            RunTimers();
            FrameProbe.Add("timers", t0); t0 = FrameProbe.Now();
            CoopSession.Update();
            FrameProbe.Add("session", t0); t0 = FrameProbe.Now();
            Snapshot.Update();
            Presence.Update();
            CursorSync.Update();
            FrameProbe.Add("snapshot/cursor", t0); t0 = FrameProbe.Now();
            ItemSync.Update();
            FrameProbe.Add("items", t0); t0 = FrameProbe.Now();
            StoreFlow.Update();
            FrameProbe.Add("store", t0);
#else
            HookSteam();
            RunTimers();
            CoopSession.Update();
            Snapshot.Update();
            Presence.Update();
            CursorSync.Update();
            ItemSync.Update();
            StoreFlow.Update();
#endif
            PlayerMirror.Update();
            Votes.Update();
            DisconnectFlow.Update();
            Checksums.Update();
            MainMenuButton.Update();
            CoopPanel.Update();
            Overlay.Update();
            WindowMarkers.Update();
            WindowSync.Update();
            StateDump.Update();
#if COOP_DEV
            AutoTest.Update();
            while (DevCoroutines.Count > 0) StartCoroutine(DevCoroutines.Dequeue());
#endif
            if (Input.GetKeyDown(Config.HudKey.Value)) Overlay.ToggleHud();
        }

        private void OnGUI()
        {
            // 只有主菜单按钮复制失败时才会画一个 IMGUI 备用按钮
            MainMenuButton.OnGUI();
        }

        private void OnApplicationQuit()
        {
            CoopSession.Leave("quit");
        }

        private static void RunTimers()
        {
            if (Timers.Count == 0) return;
            float now = Time.unscaledTime;
            DueTimers.Clear();
            for (int i = Timers.Count - 1; i >= 0; i--)
            {
                if (Timers[i].At <= now)
                {
                    DueTimers.Add(Timers[i]);
                    Timers.RemoveAt(i);
                }
            }
            for (int i = DueTimers.Count - 1; i >= 0; i--)
            {
                try { DueTimers[i].Action(); }
                catch (Exception e) { CoopLog.Error("延时任务出错: " + e); }
            }
        }

        /// <summary>启动诊断：版本和正在运行的官方 mod 列表。</summary>
        private static void LogStartupInfo()
        {
            CoopLog.Info("===== 启动信息 =====");
            CoopLog.Info($"Application.version = {Application.version}，PlayerStore.VERSION = {PlayerStore.VERSION}");
            CoopLog.Info($"玩家: {LocalIdentity.Name}（SteamID {LocalIdentity.SteamId}）");
            var mods = ModInventory.CollectLocal();
            CoopLog.Info($"参与联机比较的官方 mod: {mods.Count} 个");
            foreach (var m in mods)
                CoopLog.Info($"  {m.Id} v{m.Version}" + (m.FromWorkshop ? $"（创意工坊 {m.WorkshopId}）" : "（本地）"));
            CoopLog.Info($"ModSteamGuard 已守护的方法数 = {ModSteamGuard.GuardedCount}");
            CoopLog.Info("===== 启动信息结束 =====");
        }
    }
}
