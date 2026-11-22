using System;
using System.IO;
using System.Text;
using MelonLoader.Utils;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether.Debugging
{
    /// <summary>按 F8（可改）导出当前联机状态到 UserData/ProbablyStolenTogether/dumps/。后续阶段会加入更多游戏状态。</summary>
    internal static class StateDump
    {
        public static string DumpDir => Path.Combine(MelonEnvironment.UserDataDirectory, "ProbablyStolenTogether", "dumps");

        public static void Update()
        {
            if (Input.GetKeyDown(Config.DumpKey.Value)) Write("manual");
        }

        public static string Write(string reason)
        {
            try
            {
                System.IO.Directory.CreateDirectory(DumpDir);
                string role = CoopSession.IsHost ? "host" : CoopSession.IsClient ? "client" : "solo";
                string path = Path.Combine(DumpDir, $"state_{DateTime.Now:yyyyMMdd_HHmmss}_{role}_{reason}.txt");
                File.WriteAllText(path, Build(reason), new UTF8Encoding(false));
                CoopLog.Info("状态已导出: " + path);
                return path;
            }
            catch (Exception e)
            {
                CoopLog.Error("导出状态失败: " + e.Message);
                return null;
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
                sb.AppendLine($"  [{m.Kind}] {m.Id} v{m.Version}{(m.FromWorkshop ? $" workshop={m.WorkshopId}" : "")}");
            return sb.ToString();
        }
    }
}
