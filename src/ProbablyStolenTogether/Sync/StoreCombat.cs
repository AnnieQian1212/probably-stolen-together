using System;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 霰弹枪、当面质问、安全官（举报和枪战时进店的两个人）。
    /// - 举枪是整个店的状态：谁举枪两边都进入瞄准画面，谁都可以开枪或放下（先到先得，主机执行）。
    ///   客机上进入/退出瞄准、开枪只按主机发来的事件做（调用游戏自己的方法做画面），自己的游戏逻辑一律不跑。
    /// - 质问：客机在自己的检查面板上勾好瑕疵，把"哪件东西、勾了哪几项"发给主机，主机借用自己的面板执行，
    ///   对话和物品变化照常同步过去。
    /// - 安全官进店、离开的动画由主机发事件，客机照着播；到店后的对话和处理都在主机上。
    /// </summary>
    internal static partial class StoreFlow
    {
        // ═════════════ 店里的状态位 ═════════════

        private static StoreFlags CaptureFlags()
        {
            var s = PlayerStore.Instance;
            var ui = StoreUIManager.Instance;
            var f = StoreFlags.None;
            if (s.isClientBeingArrested) f |= StoreFlags.Arrested;
            if (s.isHandlingShootout) f |= StoreFlags.Shootout;
            if (s.isShootingUnlocked) f |= StoreFlags.ShotgunUnlocked;
            if (PosterPulled()) f |= StoreFlags.PosterPulled;
            if (s.dealMakerActivatedThisCustomer) f |= StoreFlags.DealMakerUsed;
            if (s.isContrabandIntroduced) f |= StoreFlags.ContrabandIntro;
            if (s.isStampIntroduced) f |= StoreFlags.StampIntro;
            if (s.isAfterhoursIntroduced) f |= StoreFlags.AfterhoursIntro;
            if (s.storeClientData != null && s.storeClientData.isJacksonIntroduced) f |= StoreFlags.JacksonIntro;
            if (ui != null)
            {
                if (ui.isShot) f |= StoreFlags.Shot;
                if (ui.StoreGlass != null && ui.StoreGlass.IsClosed) f |= StoreFlags.GlassClosed;
            }
            var bp = s.currentClientInstance?.GetClientBlueprint();
            if (bp != null)
            {
                if (bp.reported) f |= StoreFlags.Reported;
                if (bp.nonShootable) f |= StoreFlags.NonShootable;
            }
            return f;
        }

        private static void ClientApplyFlags(StoreFlags f)
        {
            var s = PlayerStore.Instance;
            var ui = StoreUIManager.Instance;
            s.isClientBeingArrested = (f & StoreFlags.Arrested) != 0;
            s.isContrabandIntroduced = (f & StoreFlags.ContrabandIntro) != 0;
            s.isStampIntroduced = (f & StoreFlags.StampIntro) != 0;
            s.isAfterhoursIntroduced = (f & StoreFlags.AfterhoursIntro) != 0;
            if (s.storeClientData != null) s.storeClientData.isJacksonIntroduced = (f & StoreFlags.JacksonIntro) != 0;
            s.isHandlingShootout = (f & StoreFlags.Shootout) != 0;
            bool unlocked = (f & StoreFlags.ShotgunUnlocked) != 0;
            if (s.isShootingUnlocked != unlocked)
            {
                s.isShootingUnlocked = unlocked;
                try { Shotgun.LoadShotgun(); } catch (Exception e) { CoopLog.Warn("刷新霰弹枪出错: " + e.Message); }
            }
            ClientApplyPoster((f & StoreFlags.PosterPulled) != 0);
            s.dealMakerActivatedThisCustomer = (f & StoreFlags.DealMakerUsed) != 0;
            if (ui != null)
            {
                ui.isShot = (f & StoreFlags.Shot) != 0;
                bool glassClosed = (f & StoreFlags.GlassClosed) != 0;
                if (ui.StoreGlass != null && ui.StoreGlass.IsClosed != glassClosed) ui.StoreGlass.ToggleShutterDoor();
            }
            var bp = s.currentClientInstance?.GetClientBlueprint();
            if (bp != null)
            {
                bool reported = (f & StoreFlags.Reported) != 0;
                // 举报时主机会响警报，客机这边也响一下
                if (reported && !bp.reported) { try { EmporiumAudioPlayer.Instance.alarm2.Play(); } catch { } }
                bp.reported = reported;
                bp.nonShootable = (f & StoreFlags.NonShootable) != 0;
            }
        }

        private static CustomerShootFlags CaptureShootFlags(StoreClient c)
        {
            var f = CustomerShootFlags.None;
            if (c.arrestable) f |= CustomerShootFlags.Arrestable;
            if (c.forceShootable) f |= CustomerShootFlags.ForceShootable;
            if (c.isSecurity) f |= CustomerShootFlags.IsSecurity;
            if (c.nonShootable) f |= CustomerShootFlags.NonShootable;
            if (c.survivesShot) f |= CustomerShootFlags.SurvivesShot;
            if (c.nonDismissableArrestable) f |= CustomerShootFlags.NonDismissableArrestable;
            return f;
        }

        private static void ApplyShootFlags(StoreClient shell, CustomerShootFlags f)
        {
            shell.arrestable = (f & CustomerShootFlags.Arrestable) != 0;
            shell.forceShootable = (f & CustomerShootFlags.ForceShootable) != 0;
            shell.isSecurity = (f & CustomerShootFlags.IsSecurity) != 0;
            shell.nonShootable = (f & CustomerShootFlags.NonShootable) != 0;
            shell.survivesShot = (f & CustomerShootFlags.SurvivesShot) != 0;
            shell.nonDismissableArrestable = (f & CustomerShootFlags.NonDismissableArrestable) != 0;
        }

        /// <summary>客机加入或重连时：主机正举着枪、安全官在店里，就让客机也进入同样的画面。</summary>
        private static void HostSendCombatState()
        {
            var ui = StoreUIManager.Instance;
            if (ui == null) return;
            if (ui.isShootingMode) HostShootingOp(ShootOp.Enter);
            if (ui.secGameObject != null && ui.secGameObject.gameObject.activeSelf) HostSecGuard(ui.secGameObject, SecSnap, "");
            if (ui.secGameObject2 != null && ui.secGameObject2.gameObject.activeSelf) HostSecGuard(ui.secGameObject2, SecSnap, "");
        }

        /// <summary>客机：刚载入主机的店（快照），画面是普通模式。</summary>
        internal static void OnLocalWorldLoaded()
        {
            _joinOutsideCheck = true;
            _clientShooting = false;
            _aimSwitchPending = false;
            _aimSwitchLine = null;
        }

        private static void ClientAimUpdate()
        {
            if (!_aimSwitchPending) return;
            var ui = StoreUIManager.Instance;
            if (ui == null || !_clientShooting || Time.unscaledTime - _aimSwitchSince > 15f)
            {
                _aimSwitchPending = false;
                _aimSwitchLine = null;
                return;
            }
            if (!ui.isShootingMode) return;
            // 过渡里清气泡的那一步在上一帧执行了：在那之前收到的最后一句再显示一次
            // （这一帧刚收到的句子是在清气泡之后显示的，不用再显示）
            _aimSwitchPending = false;
            var line = _aimSwitchLine;
            _aimSwitchLine = null;
            if (line != null && _aimSwitchLineFrame < Time.frameCount)
            {
                CoopLog.Info("霰弹枪：过渡期间收到的对话再显示一次");
                ClientApplyLine(line);
            }
        }

        // ═════════════ 霰弹枪 ═════════════

        private static bool _mirroringShoot;   // 客机：正在照主机的事件进入/退出瞄准、开枪
        // 客机：进入瞄准的黑屏过渡还没走完。过渡中途游戏会清掉对话气泡，如果客机卡了一下，
        // 主机在过渡后说的那句（顾客对举枪的反应）可能先到、被清掉，过渡走完后要再显示一次
        private static bool _aimSwitchPending;
        private static DialogueLineMsg _aimSwitchLine;
        private static float _aimSwitchSince;
        private static int _aimSwitchLineFrame;
        private static bool _clientShooting;   // 客机：按主机的事件，现在是不是在瞄准画面
        private static float _nextClientShotgun, _nextClientFire, _nextHostShotgun;

        /// <summary>
        /// 进入/退出瞄准、开枪这三个方法现在能不能执行。客机上只有照主机事件执行时可以：
        /// 客机自己的游戏逻辑（顾客离开、倒地动画结束等）也会调用它们，那些都以主机为准。
        /// </summary>
        internal static bool AllowShootingCall => !CoopWorld.ClientActive || _mirroringShoot;

        /// <summary>客机现在是不是在瞄准画面（自动测试用）。</summary>
        internal static bool ClientShooting => _clientShooting;

        /// <summary>
        /// 谁举的枪（玩家编号，0 = 没人举）。两边都进入瞄准画面，但只有举枪的人能开枪、放下
        /// （用户 2026-11-23：客机拿了枪，主机一点就开枪）。
        /// </summary>
        internal static int ShotgunHolder { get; private set; }

        /// <summary>主机：手臂的 Update 正在读本机鼠标。对方举着枪时，这期间的开枪、放下都挡掉。</summary>
        internal static bool SuppressLocalArmInput;

        internal static void HostShootingOp(ShootOp op)
        {
            if (!CoopWorld.HostActive) return;
            if (op == ShootOp.Enter) ShotgunHolder = CoopWorld.Actor;
            else if (op == ShootOp.Exit) ShotgunHolder = 0;
            CoopLog.Info($"霰弹枪：{op}（P{CoopWorld.Actor}）");
            CoopWorld.SendEvent(EventKind.Shooting, a: (int)op, b: ShotgunHolder);
        }

        /// <summary>主机：对方举着枪，本机鼠标在瞄准画面里不能开枪或放下。</summary>
        internal static bool HostArmInputBlocked => CoopWorld.HostActive && ShotgunHolder != 0 && ShotgunHolder != CoopWorld.LocalPlayer;

        /// <summary>客机：瞄准画面里本机的左键、右键要不要发给主机（只有自己举的枪才发）。</summary>
        internal static bool ClientHoldsShotgun => ShotgunHolder == CoopWorld.LocalPlayer;

        /// <summary>客机：点了霰弹枪（举起 / 放下），或者在瞄准画面按了右键。</summary>
        internal static void ClientShotgun(bool raise)
        {
            if (Time.unscaledTime < _nextClientShotgun) return;
            _nextClientShotgun = Time.unscaledTime + 0.5f;
            CoopWorld.SendRequest(RequestKind.Shotgun, a: raise ? 1 : 0);
        }

        /// <summary>客机：在瞄准画面按了左键。</summary>
        internal static void ClientFire()
        {
            if (Time.unscaledTime < _nextClientFire) return;
            _nextClientFire = Time.unscaledTime + 0.3f;
            CoopWorld.SendRequest(RequestKind.ShotgunFire);
        }

        private static void HostShotgun(bool raise)
        {
            var ui = StoreUIManager.Instance;
            if (ui == null || Time.unscaledTime < _nextHostShotgun) return;
            if (raise)
            {
                // 黑屏过渡期间 isShootingMode 还没变，用一个短暂的冷却挡住重复的举枪
                var gun = ui.shotgun != null ? ui.shotgun.GetComponent<Shotgun>() : null;
                if (ui.isShootingMode || gun == null || !ui.shotgun.activeInHierarchy || !gun.CanPickup()) return;
                _nextHostShotgun = Time.unscaledTime + 0.6f;
                using (CoopWorld.Apply()) ui.EnterShootingMode();
            }
            else if (ui.isShootingMode)
            {
                _nextHostShotgun = Time.unscaledTime + 0.6f;
                using (CoopWorld.Apply()) ui.ExitShootingMode();
            }
        }

        private static void HostFire()
        {
            var ui = StoreUIManager.Instance;
            if (ui == null || !ui.isShootingMode || !ui.CanShoot()) return;
            using (CoopWorld.Apply()) ui.Shoot();
        }

        private static void ClientApplyShooting(ShootOp op, int holder)
        {
            if (!CoopWorld.ClientActive) return;
            if (op == ShootOp.Enter) ShotgunHolder = holder;
            else if (op == ShootOp.Exit) ShotgunHolder = 0;
            var ui = StoreUIManager.Instance;
            if (ui == null) return;
            CoopLog.Info($"霰弹枪：主机 {op}（本机{(_clientShooting ? "在瞄准" : "没瞄准")}，{(PlayerStore.Instance.currentClientInstance != null ? "有" : "没有")}顾客）");
            _mirroringShoot = true;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch (op)
                    {
                        case ShootOp.Enter:
                            if (_clientShooting) break;
                            _clientShooting = true;
                            _aimSwitchPending = true;
                            _aimSwitchLine = null;
                            _aimSwitchSince = Time.unscaledTime;
                            if (ui.isMagnifyingMode) ui.ExitMagnifyingMode();
                            InspectionUIManager.Instance?.CloseConfrontPanel();
                            ui.EnterShootingMode();
                            CoopRunner.After(1.5f, () =>
                            {
                                if (_clientShooting && StoreUIManager.Instance != null && !StoreUIManager.Instance.isShootingMode)
                                    CoopLog.Warn("霰弹枪：进入瞄准画面没有生效");
                            });
#if COOP_DEV
                            foreach (float t in new[] { 0.05f, 0.3f, 0.8f, 1.5f })
                                CoopRunner.After(t, () => CoopLog.Info($"霰弹枪 +{t}s：{AimDebug()}"));
#endif
                            break;
                        case ShootOp.Exit:
                            if (!_clientShooting) break;
                            _clientShooting = false;
                            _aimSwitchPending = false;
                            _aimSwitchLine = null;
                            ui.ExitShootingMode();
                            break;
                        case ShootOp.Shot:
                            if (_clientShooting) ui.Shoot();
                            break;
                        case ShootOp.ShootoutLeave:
                            // 枪战处理完：主机黑屏一下、把地上的尸体收走
                            ui.StartBlackscreenSequence(true, () => { if (ui.body != null) ui.body.SetActive(false); }, null, 0.25f, 0.1f);
                            break;
                    }
                }
            }
            catch (Exception e) { CoopLog.Warn($"同步霰弹枪画面 {op} 出错: {e.Message}"); }
            finally { _mirroringShoot = false; }
        }

#if COOP_DEV
        internal static string AimDebug()
        {
            var ui = StoreUIManager.Instance;
            if (ui == null) return "no ui";
            var d = DialogUIManager.Instance;
            return $"aim={ui.isShootingMode} black={(ui.blackscreen != null && ui.blackscreen.gameObject.activeSelf)} a={(ui.blackscreen != null ? ui.blackscreen.color.a : -1f):0.00} " +
                   $"mainCam={(ui.mainCamera != null && ui.mainCamera.activeSelf)} shootCam={(ui.shootingCamera != null && ui.shootingCamera.activeSelf)} arm={(ui.arm != null && ui.arm.activeSelf)} " +
                   $"uiActive={ui.isActiveAndEnabled} cur={(PlayerStore.Instance.currentClientInstance != null)} bubble={(d != null && d.clientBubble != null && d.clientBubble.gameObject.activeSelf)} frame={Time.frameCount} dt={Time.deltaTime:0.000} ts={Time.timeScale}";
        }
#endif

        // ═════════════ 安全官 ═════════════

        internal const int SecArrive = 1, SecLeave = 2, SecSnap = 3, SecClear = 4;

        // 安全官进店时游戏随机挑一个形象：主机记下挑的是哪个，发给客机用同一个
        internal static bool CapturingSecSprite;
        internal static string CapturedSecSprite;

        private static int SecIndex(GenericClientMono g)
        {
            var ui = StoreUIManager.Instance;
            if (ui == null || g == null) return 0;
            if (g == ui.secGameObject) return 1;
            if (g == ui.secGameObject2) return 2;
            return 0;
        }

        internal static void HostSecGuard(GenericClientMono g, int op, string sprite)
        {
            if (!CoopWorld.HostActive) return;
            int idx = op == SecClear ? 0 : SecIndex(g);
            if (idx == 0 && op != SecClear) return;
            CoopWorld.SendEvent(EventKind.SecGuard, a: idx, b: op, s: sprite ?? "");
        }

        private static void ClientApplySecGuard(int idx, int op, string sprite)
        {
            if (!CoopWorld.ClientActive) return;
            var ui = StoreUIManager.Instance;
            if (ui == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    if (op == SecClear)
                    {
                        if (ui.secGameObject != null) ui.secGameObject.gameObject.SetActive(false);
                        if (ui.secGameObject2 != null) ui.secGameObject2.gameObject.SetActive(false);
                        return;
                    }
                    var g = idx == 1 ? ui.secGameObject : idx == 2 ? ui.secGameObject2 : null;
                    if (g == null) return;
                    switch (op)
                    {
                        case SecArrive: g.StartArrive(); break;
                        case SecLeave: g.StartLeave(); break;
                        case SecSnap: g.SetImmediatlyArrive(); break;
                    }
                    if (!string.IsNullOrEmpty(sprite) && g.image != null && SpriteDict.Instance != null)
                        g.image.sprite = SpriteDict.Instance.ShowClientSprite(sprite);
                }
            }
            catch (Exception e) { CoopLog.Warn($"同步安全官画面出错: {e.Message}"); }
        }

        // ═════════════ 当面质问 ═════════════

        /// <summary>和 InspectionUIManager.OnConfront 开头的判断一样：现在点"质问"会不会有反应。</summary>
        internal static bool ConfrontWouldRun(InspectionUIManager ui)
        {
            try
            {
                if (ui == null || InspectionUIManager.IsConfrontLocked() || PlayerStore.Instance.currentClientInstance == null) return false;
                var item = ui.currentInspectingItem;
                if (item == null || !ui.IsAtLeastOneIssueSelected()) return false;
                if (item.IsTag("CIGARETTE_TAG") || item.IsTag("FOOD_STAMP_TAG")) return true;
                if (item.IsTag("INS_INJECTOR_TAG"))
                {
                    var f = item.FindItemFeatureByCategory("CATEGORY_GENUINE_INJECTOR");
                    return f != null && f.GetCurrentItemCondition().identifier == "genuineInjector";
                }
            }
            catch { }
            return false;
        }

        private static int ToggleMask(InspectionUIManager ui) =>
            (ui.toggle1.isOn ? 1 : 0) | (ui.toggle2.isOn ? 2 : 0) | (ui.toggle3.isOn ? 4 : 0) | (ui.toggle4.isOn ? 8 : 0) | (ui.toggle5.isOn ? 16 : 0);

        private static void SetToggles(InspectionUIManager ui, int mask)
        {
            ui.toggle1.SetIsOnWithoutNotify((mask & 1) != 0);
            ui.toggle2.SetIsOnWithoutNotify((mask & 2) != 0);
            ui.toggle3.SetIsOnWithoutNotify((mask & 4) != 0);
            ui.toggle4.SetIsOnWithoutNotify((mask & 8) != 0);
            ui.toggle5.SetIsOnWithoutNotify((mask & 16) != 0);
        }

        /// <summary>客机：在检查面板上点了"质问"。</summary>
        internal static void ClientConfront(InspectionUIManager ui)
        {
            var item = ui.currentInspectingItem;
            CoopWorld.SendRequest(RequestKind.Confront, a: ToggleMask(ui), b: item.uniqueId);
            // 和原版一样，点了就关掉面板；对话由主机发过来
            using (CoopWorld.Apply()) ui.CloseUI();
        }

        private static void HostConfront(RequestMsg req)
        {
            var ui = InspectionUIManager.Instance;
            var item = CoopWorld.FindItem(req.B);
            if (ui == null || item == null || req.A == 0) return;
            if (GeneralHelper.IsItemOwned(item) || item.IsTag("ALREADY_CONFRONTED_TAG") || InspectionUIManager.IsConfrontLocked()
                || PlayerStore.Instance.currentClientInstance == null)
            {
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_cannot_confront");
                return;
            }

            // 借用主机的检查面板执行（游戏从面板上读勾了哪项）。主机自己可能正开着面板看别的东西，执行完再恢复
            var prevItem = ui.panel != null && ui.panel.activeSelf ? ui.currentInspectingItem : null;
            int prevMask = ToggleMask(ui);
            ui.currentInspectingItem = item;
            SetToggles(ui, req.A);
            using (CoopWorld.Apply()) ui.OnConfront();
            bool ran = ui.currentInspectingItem == null; // 执行了的话游戏会关掉面板（CloseUI 清空 currentInspectingItem）
            if (!ran)
            {
                ui.currentInspectingItem = prevItem;
                SetToggles(ui, prevMask);
                CoopWorld.SendEvent(EventKind.RequestRejected, s: "toast_cannot_confront");
                return;
            }
            if (prevItem != null && prevItem != item)
            {
                using (CoopWorld.Apply()) ui.OnInspectItem(prevItem);
                SetToggles(ui, prevMask);
            }
            HostAnnounce(2, L.T("act_confront"));
        }
    }
}
