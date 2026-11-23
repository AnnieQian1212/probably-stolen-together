using System;
using System.Text;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether.Debugging
{
    /// <summary>
    /// 导出当前联机状态到游戏给 mod 的数据文件夹：
    /// LocalLow\Questing Goose Studio\Probably Stolen\ModData\probably_stolen_together\dumps\（不需要 files 能力）。
    /// - 开发版（COOP_DEV）：按 F8（可改）手动导出，画面上方显示提示。
    /// - 正式版：没有按键也没有画面提示；只有校验值不一致时（阶段 3 起）自动写文件，供玩家反馈问题用。
    /// 后续阶段会加入更多游戏状态。
    /// </summary>
    internal static class StateDump
    {
        public static void Update()
        {
#if COOP_DEV
            if (Input.GetKeyDown(Config.DumpKey.Value)) Write("manual");
#endif
        }

        public static void Write(string reason)
        {
            try
            {
                string role = CoopSession.IsHost ? "host" : CoopSession.IsClient ? "client" : "solo";
                string file = $"state_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{role}_{reason}.txt";
                ModHelper.WriteModDataFileText(ModInfo.Id, "dumps/" + file, Build(reason));
                CoopLog.Info($"状态已导出: {ModHelper.GetModDataFolder(ModInfo.Id)}/dumps/{file}");
#if COOP_DEV
                UI.Overlay.Toast(L.T("dev_dump_saved", $"ModData\\{ModInfo.Id}\\dumps\\{file}"));
#endif
            }
            catch (Exception e)
            {
                CoopLog.Error("导出状态失败: " + e.Message);
#if COOP_DEV
                UI.Overlay.Toast(L.T("dev_dump_failed", e.Message));
#endif
            }
        }

        private static string Build(string reason)
        {
            var sb = new StringBuilder();
            var v = CoopSession.LocalVersions();
            sb.AppendLine($"# Probably Stolen Together 状态导出 ({reason})");
            sb.AppendLine($"time: {DateTime.Now:O}");
            sb.AppendLine($"mod: {v.ModVersion}  protocol: {v.ProtocolVersion}  game: {v.GameText}");
            sb.AppendLine($"player: {LocalIdentity.Name} ({LocalIdentity.SteamId})");
            sb.AppendLine($"role: {CoopSession.Role}  state: {CoopSession.State}  transport: {CoopSession.Transport?.Name ?? "-"}  ping: {CoopSession.PingMs}");
            sb.AppendLine($"status: {CoopSession.StatusDetail}");
            sb.AppendLine($"screen: {Screen.width}x{Screen.height}  gameArea: {CursorSync.GameArea()}");
            sb.AppendLine($"localPresence: {Presence.Screen} '{Presence.Detail}'");
            var r = CoopSession.Remote;
            if (r != null)
            {
                sb.AppendLine($"remote: P{r.PlayerNumber} {r.Name} ({r.SteamId}) peer={r.PeerId}");
                sb.AppendLine($"remotePresence: {r.Screen} '{r.ScreenDetail}'  sameScreen: {Presence.SameScreenAsRemote()}");
                sb.AppendLine($"remoteCursor: uv={CursorSync.RemoteUv} inArea={CursorSync.RemoteInArea} age={CursorSync.SecondsSinceRemoteUpdate:F2}s");
            }
            sb.AppendLine("mods:");
            foreach (var m in ModInventory.CollectLocal())
                sb.AppendLine($"  {m.Id} v{m.Version}{(m.FromWorkshop ? $" workshop={m.WorkshopId}" : " local")}");

            if (!CoopWorld.InStoreScene) return sb.ToString();
            try
            {
                var s = PlayerStore.Instance;
                var c = Checksums.Compute();
                sb.AppendLine($"world: clientWorld={CoopWorld.IsClientWorld} worldLoaded={CoopWorld.WorldLoaded} remoteReady={CoopWorld.RemoteWorldReady} hostWaiting={DisconnectFlow.HostWaiting}");
                sb.AppendLine($"store: phase={s.storeState} day={StoreStation.Instance.dayCounter} cash={s.playerCash} stamps={s.commissaryData?.redeemedCredit} visitsLeft={s.visitLeftTonight}");
                sb.AppendLine($"checksum: money={c.Money:X8} phase={c.Phase:X8} items={c.Items:X8} customer={c.Customer:X8}");
                var cur = s.currentClientInstance?.GetClientBlueprint();
                sb.AppendLine($"customer: {(cur == null ? "-" : $"{cur.identifier} '{cur.displayName}' intent={cur.clientIntent} budget={cur.GetBudget()}")} queue={s.storeClientManager?.clientStack?.Count}");
                sb.AppendLine($"negotiationOwner: {StoreFlow.NegotiationOwner}  ready: P1={StoreFlow.ReadyP1} P2={StoreFlow.ReadyP2}");
                sb.AppendLine("items: (uniqueId identifier ×count @inventory x,y o f stateHash)");
                int n = 0;
                CoopWorld.ForEachItem((item, inv, r) =>
                {
                    if (++n > 3000) return;
                    CoopWorld.ReadPos(item, out int x, out int y, out int o, out bool f);
                    sb.AppendLine($"  {item.uniqueId} {item.identifier} ×{item.unitCount} @{r} {x},{y} o{o} {(f ? "F" : "-")} {ItemSync.StateHash(item):X8}");
                });
                if (n > 3000) sb.AppendLine($"  …共 {n} 件，只列出前 3000 件");
            }
            catch (Exception e)
            {
                sb.AppendLine("（读取店铺状态出错：" + e.Message + "）");
            }
            return sb.ToString();
        }
    }
}
