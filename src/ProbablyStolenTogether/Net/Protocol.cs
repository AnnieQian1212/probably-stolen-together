using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace ProbablyStolenTogether.Net
{
    /// <summary>
    /// 协议定义：所有消息类型集中在这一个文件里。
    /// 改动任何消息的格式都要把 <see cref="Version"/> 加 1，两边版本不同会在握手时被拒绝。
    /// 每条消息在线上的格式：[byte MsgType][消息体]。
    /// </summary>
    public static class Protocol
    {
        public const int Version = 1;

        /// <summary>LiteNetLib 的连接密钥，过滤掉不是本 mod 的连接。</summary>
        public const string ConnectKey = "ProbablyStolenTogether";

        public static IMessage Create(MsgType type)
        {
            switch (type)
            {
                case MsgType.Hello: return new HelloMsg();
                case MsgType.Welcome: return new WelcomeMsg();
                case MsgType.Reject: return new RejectMsg();
                case MsgType.Ping: return new PingMsg();
                case MsgType.Pong: return new PongMsg();
                case MsgType.Presence: return new PresenceMsg();
                case MsgType.Cursor: return new CursorMsg();
                default: return null;
            }
        }
    }

    public enum MsgType : byte
    {
        // 握手
        Hello = 1,      // 客机 → 主机：版本、mod 列表、名字
        Welcome = 2,    // 主机 → 客机：校验通过
        Reject = 3,     // 主机 → 客机：校验失败及原因

        // 连接维护
        Ping = 10,
        Pong = 11,

        // 玩家存在感
        Presence = 20,  // 双向，可靠：当前所在画面
        Cursor = 21,    // 双向，不可靠：光标位置
    }

    public interface IMessage
    {
        MsgType Type { get; }
        void Write(NetDataWriter w);
        void Read(NetDataReader r);
    }

    // ───────────── 公共数据结构 ─────────────

    public enum ModKind : byte
    {
        MelonMod = 0,
        MelonPlugin = 1,
        Official = 2,
    }

    /// <summary>参与比较的一个 mod。Key = 种类 + Id。</summary>
    public sealed class ModEntry
    {
        public ModKind Kind;
        public string Id = "";       // MelonLoader：mod 名字；官方 mod：manifest ID
        public string Name = "";
        public string Version = "";
        public bool FromWorkshop;
        public ulong WorkshopId;

        public string Key => (int)Kind + ":" + Id;

        public void Write(NetDataWriter w)
        {
            w.Put((byte)Kind);
            w.Put(Id ?? "");
            w.Put(Name ?? "");
            w.Put(Version ?? "");
            w.Put(FromWorkshop);
            w.Put(WorkshopId);
        }

        public static ModEntry Read(NetDataReader r) => new ModEntry
        {
            Kind = (ModKind)r.GetByte(),
            Id = r.GetString(),
            Name = r.GetString(),
            Version = r.GetString(),
            FromWorkshop = r.GetBool(),
            WorkshopId = r.GetULong(),
        };

        public override string ToString() => $"{Name} v{Version}";
    }

    internal static class WireUtil
    {
        public static void PutMods(this NetDataWriter w, List<ModEntry> mods)
        {
            w.Put((ushort)mods.Count);
            foreach (var m in mods) m.Write(w);
        }

        public static List<ModEntry> GetMods(this NetDataReader r)
        {
            int n = r.GetUShort();
            var list = new List<ModEntry>(n);
            for (int i = 0; i < n; i++) list.Add(ModEntry.Read(r));
            return list;
        }
    }

    /// <summary>两边对比用的版本信息。</summary>
    public sealed class VersionInfo
    {
        public int ProtocolVersion;
        public string ModVersion = "";
        public string GameVersion = "";       // Application.version，例如 0.46D
        public string InternalVersion = "";   // PlayerStore.VERSION_NUMBER，例如 VERSION 100-Rev13

        public void Write(NetDataWriter w)
        {
            w.Put(ProtocolVersion);
            w.Put(ModVersion ?? "");
            w.Put(GameVersion ?? "");
            w.Put(InternalVersion ?? "");
        }

        public static VersionInfo Read(NetDataReader r) => new VersionInfo
        {
            ProtocolVersion = r.GetInt(),
            ModVersion = r.GetString(),
            GameVersion = r.GetString(),
            InternalVersion = r.GetString(),
        };

        public string GameText => $"{GameVersion} ({InternalVersion})";
    }

    // ───────────── 握手 ─────────────

    public sealed class HelloMsg : IMessage
    {
        public MsgType Type => MsgType.Hello;
        public VersionInfo Versions = new VersionInfo();
        public string PlayerName = "";
        public ulong SteamId;
        public List<ModEntry> Mods = new List<ModEntry>();

        public void Write(NetDataWriter w)
        {
            // 协议版本放在最前面，即使以后格式变了，主机也能先读出版本号再拒绝
            Versions.Write(w);
            w.Put(PlayerName ?? "");
            w.Put(SteamId);
            w.PutMods(Mods);
        }

        public void Read(NetDataReader r)
        {
            Versions = VersionInfo.Read(r);
            if (Versions.ProtocolVersion != Protocol.Version) return; // 格式可能不同，后面不读
            PlayerName = r.GetString();
            SteamId = r.GetULong();
            Mods = r.GetMods();
        }
    }

    public sealed class WelcomeMsg : IMessage
    {
        public MsgType Type => MsgType.Welcome;
        public string HostName = "";
        public ulong HostSteamId;

        public void Write(NetDataWriter w) { w.Put(HostName ?? ""); w.Put(HostSteamId); }
        public void Read(NetDataReader r) { HostName = r.GetString(); HostSteamId = r.GetULong(); }
    }

    public enum RejectReason : byte
    {
        RoomFull = 1,
        ProtocolMismatch = 2,
        ModVersionMismatch = 3,
        GameVersionMismatch = 4,
        ModListMismatch = 5,
        HandshakeTimeout = 6,
    }

    public sealed class RejectMsg : IMessage
    {
        public MsgType Type => MsgType.Reject;
        public RejectReason Reason;
        public VersionInfo HostVersions = new VersionInfo();
        public List<ModEntry> HostMods = new List<ModEntry>();

        public void Write(NetDataWriter w)
        {
            w.Put((byte)Reason);
            HostVersions.Write(w);
            w.PutMods(HostMods);
        }

        public void Read(NetDataReader r)
        {
            Reason = (RejectReason)r.GetByte();
            HostVersions = VersionInfo.Read(r);
            HostMods = r.GetMods();
        }
    }

    // ───────────── 连接维护 ─────────────

    public sealed class PingMsg : IMessage
    {
        public MsgType Type => MsgType.Ping;
        public double SentAt;
        public void Write(NetDataWriter w) => w.Put(SentAt);
        public void Read(NetDataReader r) => SentAt = r.GetDouble();
    }

    public sealed class PongMsg : IMessage
    {
        public MsgType Type => MsgType.Pong;
        public double SentAt;
        public void Write(NetDataWriter w) => w.Put(SentAt);
        public void Read(NetDataReader r) => SentAt = r.GetDouble();
    }

    // ───────────── 玩家存在感 ─────────────

    /// <summary>玩家当前所在的画面。只有两边画面相同时才显示对方光标。</summary>
    public enum ScreenKind : byte
    {
        Unknown = 0,
        MainMenu = 1,
        Loading = 2,
        Store = 3,          // 店面（桌子、柜子、库存都在这一个画面）
        Map = 4,            // 出门的地图
        Outside = 5,        // 在外面的某个地点（Detail = 地点名）
        Shooting = 6,       // 射击模式（换相机）
        Magnifying = 7,     // 放大镜看顾客（换相机）
        EndOfDay = 8,       // 结算平板
    }

    public sealed class PresenceMsg : IMessage
    {
        public MsgType Type => MsgType.Presence;
        public ScreenKind Screen;
        public string Detail = "";   // 外出地点名等

        public void Write(NetDataWriter w) { w.Put((byte)Screen); w.Put(Detail ?? ""); }
        public void Read(NetDataReader r) { Screen = (ScreenKind)r.GetByte(); Detail = r.GetString(); }
    }

    /// <summary>光标位置：游戏区归一化坐标（0..1，原点在左下），和分辨率、黑边无关。</summary>
    public sealed class CursorMsg : IMessage
    {
        public MsgType Type => MsgType.Cursor;
        public float U, V;
        public bool InGameArea;

        public void Write(NetDataWriter w)
        {
            // 用 ushort 量化，精度 1/65535 足够
            w.Put((ushort)(Math.Max(0f, Math.Min(1f, U)) * 65535f));
            w.Put((ushort)(Math.Max(0f, Math.Min(1f, V)) * 65535f));
            w.Put(InGameArea);
        }

        public void Read(NetDataReader r)
        {
            U = r.GetUShort() / 65535f;
            V = r.GetUShort() / 65535f;
            InGameArea = r.GetBool();
        }
    }
}
