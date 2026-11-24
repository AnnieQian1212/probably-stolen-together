using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    // ───────────── 霰弹枪 ─────────────

    // 点柜台上的霰弹枪：客机改成请求（举起 / 放下由主机执行，两边一起进入瞄准画面）
    [HarmonyPatch(typeof(Shotgun), nameof(Shotgun.OnClick))]
    internal static class Combat_ShotgunClick
    {
        private static bool Prefix(Shotgun __instance)
        {
            if (!Gate.Client()) return true;
            var ui = StoreUIManager.Instance;
            if (ui != null && ui.isShootingMode) StoreFlow.ClientShotgun(false);
            else if (__instance.CanPickup()) StoreFlow.ClientShotgun(true);
            return false;
        }
    }

    // 瞄准画面里的手臂：原版在这里读鼠标（左键开枪、右键放下）。
    // 客机：自己举的枪才把这两个操作发给主机；原方法照常执行（呼吸晃动的动画），它调用的开枪/放下在客机上会被下面的补丁挡掉。
    // 主机：客机举着枪时，主机的鼠标不能开枪、放下（只挡这一次 Update 里的调用，别的流程照常）
    [HarmonyPatch(typeof(Arm), "Update")]
    internal static class Combat_ArmInput
    {
        private static void Prefix()
        {
            if (CoopSession.IsHost)
            {
                StoreFlow.SuppressLocalArmInput = StoreFlow.HostArmInputBlocked;
                return;
            }
            if (!Gate.Client() || StoreUIManager.Instance == null || !StoreFlow.ClientHoldsShotgun) return;
            if (Input.GetMouseButtonDown(1)) StoreFlow.ClientShotgun(false);
            if (Input.GetMouseButtonDown(0) && StoreUIManager.Instance.CanShoot()) StoreFlow.ClientFire();
        }

        private static void Postfix() => StoreFlow.SuppressLocalArmInput = false;
    }

    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.EnterShootingMode))]
    internal static class Combat_EnterShooting
    {
        private static bool Prefix(out bool __state)
        {
            __state = PlayerStore.Instance != null && PlayerStore.Instance.currentClientInstance != null;
            return StoreFlow.AllowShootingCall;
        }

        private static void Postfix(bool __state)
        {
            if (!__state || !CoopSession.IsHost || !Gate.HostBroadcast()) return;
            StoreFlow.HostShootingOp(ShootOp.Enter);
            StoreFlow.HostAnnounce(CoopWorld.Actor, L.T("act_shotgun_raise"));
        }
    }

    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ExitShootingMode))]
    internal static class Combat_ExitShooting
    {
        private static bool Prefix() => StoreFlow.AllowShootingCall && !StoreFlow.SuppressLocalArmInput;

        // 前缀挡掉时 Harmony 仍会执行后缀：没真的放下就不要告诉客机
        private static void Postfix(bool __runOriginal)
        {
            if (__runOriginal && CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostShootingOp(ShootOp.Exit);
        }
    }

    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.Shoot))]
    internal static class Combat_Shoot
    {
        private static bool Prefix() => StoreFlow.AllowShootingCall && !StoreFlow.SuppressLocalArmInput;

        private static void Postfix(bool __runOriginal)
        {
            if (!__runOriginal || !CoopSession.IsHost || !Gate.HostBroadcast()) return;
            StoreFlow.HostShootingOp(ShootOp.Shot);
            StoreFlow.HostAnnounce(CoopWorld.Actor, L.T("act_shotgun_fire"));
        }
    }

    // 枪战处理完（安全官说完话）：主机黑屏一下收走尸体，客机跟着做
    [HarmonyPatch(typeof(AugHelper), nameof(AugHelper.OnShootoutLeave))]
    internal static class Combat_ShootoutLeave
    {
        private static void Postfix()
        {
            if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostShootingOp(ShootOp.ShootoutLeave);
        }
    }

    // ───────────── 安全官 ─────────────

    [HarmonyPatch(typeof(GenericClientMono), nameof(GenericClientMono.StartArrive))]
    internal static class Combat_SecArrive
    {
        private static void Prefix()
        {
            if (!CoopSession.IsHost) return;
            StoreFlow.CapturingSecSprite = true;
            StoreFlow.CapturedSecSprite = null;
        }

        private static void Postfix(GenericClientMono __instance)
        {
            if (!CoopSession.IsHost) return;
            StoreFlow.CapturingSecSprite = false;
            if (Gate.HostBroadcast()) StoreFlow.HostSecGuard(__instance, StoreFlow.SecArrive, StoreFlow.CapturedSecSprite);
        }
    }

    [HarmonyPatch(typeof(SpriteDict), nameof(SpriteDict.GetRandomSecSpriteName))]
    internal static class Combat_SecSprite
    {
        private static void Postfix(string __result)
        {
            if (StoreFlow.CapturingSecSprite) StoreFlow.CapturedSecSprite = __result;
        }
    }

    [HarmonyPatch(typeof(GenericClientMono), nameof(GenericClientMono.StartLeave))]
    internal static class Combat_SecLeave
    {
        private static void Postfix(GenericClientMono __instance)
        {
            if (CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostSecGuard(__instance, StoreFlow.SecLeave, "");
        }
    }

    // 晚上清理残留的逮捕状态时安全官是直接隐藏的（不走离开动画）
    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.ClearArrestState))]
    internal static class Combat_ClearArrest
    {
        private static void Prefix(StoreUIManager __instance, out bool __state)
        {
            __state = (__instance.secGameObject != null && __instance.secGameObject.gameObject.activeSelf)
                || (__instance.secGameObject2 != null && __instance.secGameObject2.gameObject.activeSelf);
        }

        private static void Postfix(bool __state)
        {
            if (__state && CoopSession.IsHost && Gate.HostBroadcast()) StoreFlow.HostSecGuard(null, StoreFlow.SecClear, "");
        }
    }

    // ───────────── 当面质问 ─────────────

    [HarmonyPatch(typeof(InspectionUIManager), nameof(InspectionUIManager.OnConfront))]
    internal static class Combat_Confront
    {
        private static bool Prefix(InspectionUIManager __instance, out bool __state)
        {
            __state = StoreFlow.ConfrontWouldRun(__instance);
            if (!Gate.Client()) return true;
            if (__state) StoreFlow.ClientConfront(__instance);
            return false;
        }

        private static void Postfix(bool __state)
        {
            // 主机自己点的质问；执行客机的请求时（Applying）由 HostConfront 播报
            if (__state && CoopSession.IsHost && Gate.Host()) StoreFlow.HostAnnounce(1, L.T("act_confront"));
        }
    }
}
