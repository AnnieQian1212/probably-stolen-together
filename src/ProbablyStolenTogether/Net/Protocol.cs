using System;
using System.Collections.Generic;

namespace ProbablyStolenTogether.Net
{
    /// <summary>
    /// 协议定义：所有消息类型集中在这一个文件里。
    /// 改动任何消息的格式都要把 <see cref="Version"/> 加 1，两边版本不同会在握手时被拒绝。
    /// 每条消息在线上的格式：[byte MsgType][消息体]。
    /// </summary>
    public static class Protocol
    {
        public const int Version = 11;

        /// <summary>TCP 连接建立后双方先互发的 4 字节魔数，过滤掉不是本 mod 的连接。</summary>
        public static readonly byte[] StreamMagic = { (byte)'P', (byte)'S', (byte)'T', (byte)Version };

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
                case MsgType.SnapshotBegin: return new SnapshotBeginMsg();
                case MsgType.SnapshotChunk: return new SnapshotChunkMsg();
                case MsgType.WorldReady: return new WorldReadyMsg();
                case MsgType.StoreState: return new StoreStateMsg();
                case MsgType.InvState: return new InvStateMsg();
                case MsgType.ItemData: return new ItemDataMsg();
                case MsgType.ItemRequest: return new ItemRequestMsg();
                case MsgType.Request: return new RequestMsg();
                case MsgType.Event: return new EventMsg();
                case MsgType.HeldItem: return new HeldItemMsg();
                case MsgType.LockResult: return new LockResultMsg();
                case MsgType.Customer: return new CustomerMsg();
                case MsgType.DialogueLine: return new DialogueLineMsg();
                case MsgType.DialogueControl: return new DialogueControlMsg();
                case MsgType.Vote: return new VoteMsg();
                case MsgType.VoteAnswer: return new VoteAnswerMsg();
                case MsgType.VoteResult: return new VoteResultMsg();
                case MsgType.DayFlow: return new DayFlowMsg();
                case MsgType.WindowMark: return new WindowMarkMsg();
                case MsgType.Appraised: return new AppraisedMsg();
                case MsgType.Checksum: return new ChecksumMsg();
                case MsgType.HostWait: return new HostWaitMsg();
                case MsgType.WindowMove: return new WindowMoveMsg();
                case MsgType.PhoneLine: return new PhoneLineMsg();
                case MsgType.WindowTab: return new WindowTabMsg();
                case MsgType.SecRecord: return new SecRecordMsg();
                case MsgType.Mirror: return new MirrorMsg();
                case MsgType.CustomerState: return new CustomerStateMsg();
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

        // 整店快照（加入、换日、重连）
        SnapshotBegin = 30,  // 主机 → 客机：快照开始（总大小、分片数、原因）
        SnapshotChunk = 31,  // 主机 → 客机：快照分片
        WorldReady = 32,     // 客机 → 主机：快照已载入，可以开始发增量

        // 店铺状态
        StoreState = 40,     // 主机 → 客机：营业阶段、天数、金钱、食品券、外出次数
        InvState = 41,       // 主机 → 客机：某个格子里有哪些物品、各在哪
        ItemData = 42,       // 主机 → 客机：一件物品的完整数据（新物品或内部状态变了）
        ItemRequest = 43,    // 客机 → 主机：缺这些物品的数据
        SecRecord = 44,      // 主机 → 客机：治安档案的内容（PlayerStore.secData）
        Mirror = 45,         // 主机 → 客机：玩家状态的一部分（健康、天赋、声望……，见 PlayerMirror）

        // 操作
        Request = 50,        // 客机 → 主机：操作请求（见 RequestKind）
        Event = 51,          // 主机 → 客机（或双向）：要显示给对方的事件（见 EventKind）
        HeldItem = 52,       // 双向，不可靠：手上拿着的物品
        LockResult = 53,     // 主机 → 客机：抓取物品是否成功

        // 顾客和对话
        Customer = 60,       // 主机 → 客机：当前顾客（进店/离店）
        DialogueLine = 61,   // 主机 → 客机：一句对话和它的选项
        DialogueControl = 62,// 主机 → 客机：推进对话（打完字、显示选项、结束）
        PhoneLine = 63,      // 主机 → 客机：电话里的一句对话和它的选项
        CustomerState = 64,  // 主机 → 客机：当前顾客交易中会变的字段（见 CustomerState）

        // 投票和一天的流程
        Vote = 70,           // 双向：发起投票
        VoteAnswer = 71,     // 双向：同意/拒绝
        VoteResult = 72,     // 主机 → 客机：投票结果
        DayFlow = 73,        // 主机 → 客机：结算平板打开/关闭、双方准备状态

        // 窗口和鉴定
        WindowMark = 80,     // 双向：打开/关闭了哪件物品的窗口
        Appraised = 81,      // 双向：谁鉴定过哪件物品
        WindowMove = 82,     // 双向：把哪件物品的窗口拖到了哪里
        WindowTab = 83,      // 双向：物品窗口里切到了第几个标签（加了扩展包的储物箱）

        // 调试和断线
        Checksum = 90,       // 双向：关键状态校验值
        HostWait = 91,       // 主机 → 客机：主机在等待重连（客机掉线后重新加入时用）
    }

    public interface IMessage
    {
        MsgType Type { get; }
        void Write(NetWriter w);
        void Read(NetReader r);
    }

    // ───────────── 公共数据结构 ─────────────

    /// <summary>mod 种类。目前只有官方 mod；保留字段是为了以后可能加别的来源时不用改协议格式。</summary>
    public enum ModKind : byte
    {
        Official = 2,
    }

    /// <summary>参与比较的一个 mod。Key = 种类 + Id。</summary>
    public sealed class ModEntry
    {
        public ModKind Kind = ModKind.Official;
        public string Id = "";       // 官方 mod 的 manifest ID
        public string Name = "";
        public string Version = "";
        public bool FromWorkshop;
        public ulong WorkshopId;

        public string Key => (int)Kind + ":" + Id;

        public void Write(NetWriter w)
        {
            w.Put((byte)Kind);
            w.Put(Id ?? "");
            w.Put(Name ?? "");
            w.Put(Version ?? "");
            w.Put(FromWorkshop);
            w.Put(WorkshopId);
        }

        public static ModEntry Read(NetReader r) => new ModEntry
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
        public static void PutMods(this NetWriter w, List<ModEntry> mods)
        {
            w.Put((ushort)mods.Count);
            foreach (var m in mods) m.Write(w);
        }

        public static List<ModEntry> GetMods(this NetReader r)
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

        public void Write(NetWriter w)
        {
            w.Put(ProtocolVersion);
            w.Put(ModVersion ?? "");
            w.Put(GameVersion ?? "");
            w.Put(InternalVersion ?? "");
        }

        public static VersionInfo Read(NetReader r) => new VersionInfo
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
        public string Language = "";   // 游戏语言（LocHelper.GetCurrentLocaleCode），两边不同时提示一下

        public void Write(NetWriter w)
        {
            // 协议版本放在最前面，即使以后格式变了，主机也能先读出版本号再拒绝
            Versions.Write(w);
            w.Put(PlayerName ?? "");
            w.Put(SteamId);
            w.PutMods(Mods);
            w.Put(Language ?? "");
        }

        public void Read(NetReader r)
        {
            Versions = VersionInfo.Read(r);
            if (Versions.ProtocolVersion != Protocol.Version) return; // 格式可能不同，后面不读
            PlayerName = r.GetString();
            SteamId = r.GetULong();
            Mods = r.GetMods();
            Language = r.GetString();
        }
    }

    public sealed class WelcomeMsg : IMessage
    {
        public MsgType Type => MsgType.Welcome;
        public string HostName = "";
        public ulong HostSteamId;
        public string Language = "";

        public void Write(NetWriter w) { w.Put(HostName ?? ""); w.Put(HostSteamId); w.Put(Language ?? ""); }
        public void Read(NetReader r) { HostName = r.GetString(); HostSteamId = r.GetULong(); Language = r.GetString(); }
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

        public void Write(NetWriter w)
        {
            w.Put((byte)Reason);
            HostVersions.Write(w);
            w.PutMods(HostMods);
        }

        public void Read(NetReader r)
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
        public void Write(NetWriter w) => w.Put(SentAt);
        public void Read(NetReader r) => SentAt = r.GetDouble();
    }

    public sealed class PongMsg : IMessage
    {
        public MsgType Type => MsgType.Pong;
        public double SentAt;
        public void Write(NetWriter w) => w.Put(SentAt);
        public void Read(NetReader r) => SentAt = r.GetDouble();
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

        public void Write(NetWriter w) { w.Put((byte)Screen); w.Put(Detail ?? ""); }
        public void Read(NetReader r) { Screen = (ScreenKind)r.GetByte(); Detail = r.GetString(); }
    }

    /// <summary>光标位置：游戏区归一化坐标（0..1，原点在左下），和分辨率、黑边无关。</summary>
    public sealed class CursorMsg : IMessage
    {
        public MsgType Type => MsgType.Cursor;
        public float U, V;
        public bool InGameArea;
        /// <summary>鼠标键是否按着（左键或右键）。</summary>
        public bool Pressed;
        /// <summary>按下次数（到 255 后从 0 重来）。光标消息可能丢，接收方看它变没变来判断有没有新的点击。</summary>
        public byte Clicks;

        public void Write(NetWriter w)
        {
            // 用 ushort 量化，精度 1/65535 足够
            w.Put((ushort)(Math.Max(0f, Math.Min(1f, U)) * 65535f));
            w.Put((ushort)(Math.Max(0f, Math.Min(1f, V)) * 65535f));
            w.Put(InGameArea);
            w.Put(Pressed);
            w.Put(Clicks);
        }

        public void Read(NetReader r)
        {
            U = r.GetUShort() / 65535f;
            V = r.GetUShort() / 65535f;
            InGameArea = r.GetBool();
            Pressed = r.GetBool();
            Clicks = r.GetByte();
        }
    }

    // ───────────── 整店快照 ─────────────

    public enum SnapshotReason : byte { Join = 1, NewDay = 2, Resync = 3 }

    /// <summary>快照是 PlayerStore + StoreStation 用游戏自己的 ES3 序列化后再 gzip 压缩，分片发送（Steam 可靠包一次最多约 1MB）。</summary>
    public sealed class SnapshotBeginMsg : IMessage
    {
        public MsgType Type => MsgType.SnapshotBegin;
        public int SnapId;
        public int TotalBytes;
        public int ChunkCount;
        public SnapshotReason Reason;
        public int Day;

        public void Write(NetWriter w) { w.Put(SnapId); w.Put(TotalBytes); w.Put(ChunkCount); w.Put((byte)Reason); w.Put(Day); }
        public void Read(NetReader r) { SnapId = r.GetInt(); TotalBytes = r.GetInt(); ChunkCount = r.GetInt(); Reason = (SnapshotReason)r.GetByte(); Day = r.GetInt(); }
    }

    public sealed class SnapshotChunkMsg : IMessage
    {
        public MsgType Type => MsgType.SnapshotChunk;
        public int SnapId;
        public int Index;
        public byte[] Data;
        public int Offset;
        public int Count;

        public void Write(NetWriter w) { w.Put(SnapId); w.Put(Index); w.PutBytes(Data, Offset, Count); }
        public void Read(NetReader r) { SnapId = r.GetInt(); Index = r.GetInt(); Data = r.GetBytes(); Offset = 0; Count = Data.Length; }
    }

    public sealed class WorldReadyMsg : IMessage
    {
        public MsgType Type => MsgType.WorldReady;
        public int SnapId;
        public void Write(NetWriter w) => w.Put(SnapId);
        public void Read(NetReader r) => SnapId = r.GetInt();
    }

    // ───────────── 店铺状态 ─────────────

    public sealed class StoreStateMsg : IMessage
    {
        public MsgType Type => MsgType.StoreState;
        public byte Phase;          // PlayerStore.StoreState
        public int Day;
        public int Cash;
        public int FoodStamps;
        public int VisitsLeft;
        public bool Outside;        // 主机在外面
        public string LocationId = "";
        public int Queue;           // 门外排队的顾客数（客机没有自己的队列，柜台上的计数器要显示主机的）
        public int Flags;           // StoreFlags：逮捕、枪战、顾客中枪、玻璃门、当前顾客被举报等
        public int DealBonus;       // 交易增幅器给这一位顾客的议价加成（PlayerStore.dealMakerBargainBonus）

        public void Write(NetWriter w) { w.Put(Phase); w.Put(Day); w.Put(Cash); w.Put(FoodStamps); w.Put(VisitsLeft); w.Put(Outside); w.Put(LocationId); w.Put(Queue); w.Put(Flags); w.Put(DealBonus); }
        public void Read(NetReader r) { Phase = r.GetByte(); Day = r.GetInt(); Cash = r.GetInt(); FoodStamps = r.GetInt(); VisitsLeft = r.GetInt(); Outside = r.GetBool(); LocationId = r.GetString(); Queue = r.GetInt(); Flags = r.GetInt(); DealBonus = r.GetInt(); }
    }

    /// <summary>StoreStateMsg.Flags 的各位。</summary>
    [Flags]
    public enum StoreFlags
    {
        None = 0,
        Arrested = 1,          // PlayerStore.isClientBeingArrested
        Shootout = 2,          // PlayerStore.isHandlingShootout
        Shot = 4,              // StoreUIManager.isShot
        GlassClosed = 8,       // 玻璃门关着（举报后会关上）
        Reported = 16,         // 当前顾客被举报了
        NonShootable = 32,     // 当前顾客不能再开枪（例如挨了一枪没死）
        ShotgunUnlocked = 64,  // PlayerStore.isShootingUnlocked
        PosterPulled = 128,    // 营养果海报掀开了（后面的暗格露出来）
        DealMakerUsed = 256,   // 这一位顾客已经用过交易增幅器（PlayerStore.dealMakerActivatedThisCustomer）
        // 当天解锁的内容（以前客机要到第二天的快照才有：当晚地图上没有配给站/博士，导师介绍完外出后客机点店门没反应）
        ContrabandIntro = 512, // PlayerStore.isContrabandIntroduced（第 9 天）
        StampIntro = 1024,     // PlayerStore.isStampIntroduced（第 11 天开放配给站）
        AfterhoursIntro = 2048,// PlayerStore.isAfterhoursIntroduced（导师介绍完外出）
        JacksonIntro = 4096,   // storeClientData.isJacksonIntroduced（博士自我介绍完）
    }

    /// <summary>
    /// 格子引用：固定的格子用 Kind 区分；物品里的格子用 Kind = Container + 第几个格子，Owner = 物品的 uniqueId。
    /// 普通容器只有一个格子（第 0 个，Kind = Container，和以前一样）；机器、自动售货机、加了扩展包的储物箱有好几个。
    /// </summary>
    public struct InvRef : IEquatable<InvRef>
    {
        public byte Kind;
        public int Owner;

        public const byte Container = 100;
        /// <summary>一件物品最多同步这么多个格子（Kind 是一个字节）。</summary>
        public const int MaxContainerSlots = 150;

        public InvRef(byte kind, int owner = 0) { Kind = kind; Owner = owner; }
        public void Write(NetWriter w) { w.Put(Kind); w.Put(Owner); }
        public static InvRef Read(NetReader r) => new InvRef(r.GetByte(), r.GetInt());
        public bool IsValid => Kind != 0;
        public bool IsContainer => Kind >= Container;
        public int ContainerIndex => Kind - Container;
        public static InvRef ContainerOf(int ownerId, int index) => new InvRef((byte)(Container + index), ownerId);
        public bool Equals(InvRef o) => Kind == o.Kind && Owner == o.Owner;
        public override bool Equals(object obj) => obj is InvRef o && Equals(o);
        public override int GetHashCode() => (Kind * 397) ^ Owner;
        public override string ToString() => IsContainer ? $"container:{Owner}/{ContainerIndex}" : $"inv:{Kind}";
    }

    public struct ItemSlot
    {
        public int UniqueId;
        public short X, Y;
        public byte Orientation;
        public bool Flipped;
        public int Count;
        public uint StateHash;
        public string Identifier;

        public void Write(NetWriter w)
        {
            w.Put(UniqueId); w.Put((ushort)X); w.Put((ushort)Y); w.Put(Orientation); w.Put(Flipped); w.Put(Count); w.Put(StateHash); w.Put(Identifier ?? "");
        }

        public static ItemSlot Read(NetReader r) => new ItemSlot
        {
            UniqueId = r.GetInt(), X = (short)r.GetUShort(), Y = (short)r.GetUShort(), Orientation = r.GetByte(),
            Flipped = r.GetBool(), Count = r.GetInt(), StateHash = r.GetUInt(), Identifier = r.GetString(),
        };
    }

    public sealed class InvStateMsg : IMessage
    {
        public MsgType Type => MsgType.InvState;
        public InvRef Inv;
        public List<ItemSlot> Items = new List<ItemSlot>();

        public void Write(NetWriter w)
        {
            Inv.Write(w);
            w.Put((ushort)Items.Count);
            foreach (var s in Items) s.Write(w);
        }

        public void Read(NetReader r)
        {
            Inv = InvRef.Read(r);
            int n = r.GetUShort();
            Items = new List<ItemSlot>(n);
            for (int i = 0; i < n; i++) Items.Add(ItemSlot.Read(r));
        }
    }

    /// <summary>
    /// 一件物品：游戏的 EncodeItem JSON + 它的 ItemFeature 列表（ES3 序列化）。
    /// 完整的（新物品、客机要的）含它里面装的所有东西；StateOnly 的只有物品本身（客机已经有这件物品，只是它自己的数量、标签、特征变了），
    /// 免得一个装满东西的箱子或机器每次自己的状态一变就把里面的东西全发一遍（几 MB，会把通道堵住）。
    /// JSON 超过 4KB 时 gzip 压缩。
    /// </summary>
    public sealed class ItemDataMsg : IMessage
    {
        public MsgType Type => MsgType.ItemData;
        public int UniqueId;
        public string Json = "";
        public byte[] Features = new byte[0];
        public bool StateOnly;
        public int InvCount;          // StateOnly：主机上这件物品窗口里有几个格子（客机对不上就要完整的）

        private const int CompressAbove = 4096;

        public void Write(NetWriter w)
        {
            byte[] json = System.Text.Encoding.UTF8.GetBytes(Json ?? "");
            bool gz = json.Length > CompressAbove;
            if (gz) json = Gz.Pack(json);
            w.Put(UniqueId);
            w.Put((byte)((StateOnly ? 1 : 0) | (gz ? 2 : 0)));
            w.Put(InvCount);
            w.PutBytes(json, 0, json.Length);
            w.PutBytes(Features, 0, Features.Length);
        }

        public void Read(NetReader r)
        {
            UniqueId = r.GetInt();
            byte flags = r.GetByte();
            StateOnly = (flags & 1) != 0;
            InvCount = r.GetInt();
            byte[] json = r.GetBytes();
            if ((flags & 2) != 0) json = Gz.Unpack(json);
            Json = System.Text.Encoding.UTF8.GetString(json);
            Features = r.GetBytes();
        }
    }

    /// <summary>gzip 压缩 / 解压（只在内存里）。</summary>
    public static class Gz
    {
        public static byte[] Pack(byte[] data)
        {
            using (var ms = new System.IO.MemoryStream())
            {
                using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) gz.Write(data, 0, data.Length);
                return ms.ToArray();
            }
        }

        public static byte[] Unpack(byte[] data)
        {
            using (var input = new System.IO.MemoryStream(data))
            using (var gz = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress))
            using (var output = new System.IO.MemoryStream())
            {
                gz.CopyTo(output);
                return output.ToArray();
            }
        }
    }

    public sealed class ItemRequestMsg : IMessage
    {
        public MsgType Type => MsgType.ItemRequest;
        public List<int> Ids = new List<int>();

        public void Write(NetWriter w) { w.Put((ushort)Ids.Count); foreach (int id in Ids) w.Put(id); }
        public void Read(NetReader r) { int n = r.GetUShort(); Ids = new List<int>(n); for (int i = 0; i < n; i++) Ids.Add(r.GetInt()); }
    }

    // ───────────── 操作请求和事件 ─────────────

    /// <summary>客机 → 主机的操作请求。参数含义见每个枚举值的注释。</summary>
    public enum RequestKind : byte
    {
        MoveItem = 1,        // A=物品 id, B=目标格子 Kind, C=目标格子 Owner, D=打包的 x/y/朝向/翻转, E=数量
        StackItem = 2,       // A=物品 id, B=目标物品 id, E=数量
        GrabItem = 3,        // A=物品 id（开始拖动，申请锁定）
        ReleaseItem = 4,     // A=物品 id（放下或取消，释放锁定）
        Shutter = 10,        // 点卷帘门（开店、关店都发起投票）
        Bell = 11,           // 按铃叫下一位 / 赶走顾客
        Report = 12,         // 按举报按钮
        Shotgun = 13,        // A=1 举起霰弹枪 / 0 放下
        ShotgunFire = 14,    // 开枪
        Poster = 15,         // 点营养果海报（掀开/放下）
        Cassette = 16,       // 磁带机按钮：A=CassetteOp
        SharedPanel = 17,    // 两人共用的界面开关：A=哪个界面（1=配给站交易）, B=1 打开 / 0 关上
        DialogueAdvance = 20,// 推进对话（Space 或点气泡）
        DialogueChoice = 21, // A=选项序号
        Confront = 23,       // 当面质问：A=勾选的瑕疵（第 1-5 项的位掩码）, B=物品 id
        Negotiation = 30,    // A=NegotiationButton, B=参数（行物品 id 等）
        Bargain = 31,        // A=BargainType, B=百分比
        Bedroll = 40,        // 点床铺（发起睡觉投票，通过后打开结算平板）
        EndOfDayReady = 41,  // A=1 准备 / 0 取消
        EndOfDayService = 42,// S=服务 id, A=1 勾选 / 0 取消
        StoreDoor = 43,      // 点店门（发起出门投票）
        Backpack = 44,       // A=背包物品 id（谁先选算谁的）
        Travel = 45,         // S=地点 id（发起目的地投票）
        ReturnToStore = 46,  // 发起回店投票
        CommissaryBuy = 47,  // S=商品 id
        Scavenge = 48,       // 在垃圾场拾荒
        Feature = 50,        // A=物品 id, B=FeatureOp, C=特征序号
        MachineWidget = 52,  // 机器窗口里的控件：A=机器 id, B=控件序号, C=MachineSync.WidgetOp, D=值×10000（单选：1 开 / 0 关）, E=范围滑块的上限×10000
        ItemToggle = 53,     // 物品开关（机器电源等）：A=物品 id
        PhoneCall = 54,      // 客机的电话接通了：S=号码（主机替客机打）
        PhoneAdvance = 55,   // 电话对话推进
        PhoneChoice = 56,    // 电话对话选项：A=序号
        PhoneHang = 57,      // 客机挂断电话
        WildBuy = 58,        // 客机在 Wild 的网络升级页面里买升级：S=升级 id
        ChemSelect = 59,     // 客机在化学精加工机的配置菜单里选了配方：A=机器 id, S=配方 id
        PhoneBookRefresh = 61, // 客机拿起电话：请主机把联系人状态发过来
        ItemAction = 62,     // 物品上只能主机做的事：A=物品 id, B=MachineSync.ItemActionKind, S=参数（改标签时是"标签名\u0001值"）
        AutoPlace = 60,      // 多选拖放：把物品放进这个格子里任意一个能放的位置（主机自己找位置）：A=物品 id, B/C=格子, E=数量
        UseOnItem = 51,      // 把一个物品用在另一个物品上（刀杀/宰老鼠、手术工具掏鱼子、螺丝刀、焊枪等）：A=拿着的物品 id, B=目标物品 id
        SnapshotRetry = 63,  // 客机：快照没收全或载入失败，请主机重发
        Dismiss = 64,        // 客机点"送走顾客"：A=1 送走后叫下一位
        AppraisalAllow = 65, // 鉴定证书窗口勾选/取消一种鉴定物品：S=类型 id, A=1 允许
        CommissaryRedeem = 66, // 配给站兑换全部：A=1 食品券 / 2 彩票
        FillStoreRequest = 67, // 电脑上交付订单：A=订单在 PlayerStore.storeRequests 里的位置
        GroupPlace = 68,     // 多选在同一个格子里整组平移：B/C=格子, S="物品 id,打包位置;..."
        SortInv = 69,        // 右键整理/撤销整理：B/C=格子, A=位（1 大的在前, 2 从后往前, 4 撤销）
        ConfirmAnswer = 70,  // 客机回答 ConfirmAsk：A=编号, B=1 是 / 0 否
    }

    public sealed class RequestMsg : IMessage
    {
        public MsgType Type => MsgType.Request;
        public RequestKind Kind;
        public int A, B, C, D, E;
        public string S = "";

        public void Write(NetWriter w) { w.Put((byte)Kind); w.Put(A); w.Put(B); w.Put(C); w.Put(D); w.Put(E); w.Put(S ?? ""); }
        public void Read(NetReader r) { Kind = (RequestKind)r.GetByte(); A = r.GetInt(); B = r.GetInt(); C = r.GetInt(); D = r.GetInt(); E = r.GetInt(); S = r.GetString(); }

        /// <summary>把格子坐标、朝向、翻转打包进一个 int：x 12 位，y 12 位，朝向 2 位，翻转 1 位。</summary>
        public static int PackPos(int x, int y, int orientation, bool flipped) =>
            (x & 0xFFF) | ((y & 0xFFF) << 12) | ((orientation & 3) << 24) | (flipped ? 1 << 26 : 0);

        public static void UnpackPos(int packed, out int x, out int y, out int orientation, out bool flipped)
        {
            x = packed & 0xFFF; y = (packed >> 12) & 0xFFF; orientation = (packed >> 24) & 3; flipped = ((packed >> 26) & 1) != 0;
        }
    }

    /// <summary>要在对方屏幕上提示的事件。</summary>
    public enum EventKind : byte
    {
        Toast = 1,           // S=已经翻译好的文字（由发送方按自己的语言发不合适，所以 S 用文字键，A/B 是参数）
        ChoiceMade = 2,      // A=玩家编号, S=选项文字
        NegotiationClick = 3,// A=玩家编号, S=按钮说明
        NegotiationOwner = 4,// A=归属玩家编号（0=无人）
        BargainState = 5,    // A=已用过的议价按钮位掩码, B=议价开关
        RequestRejected = 6, // S=原因文字键
        ChecksumMismatch = 7,// 客机发现校验值不一致，请主机也导出状态
        Shooting = 8,        // A=ShootOp：举枪、放下、开枪、枪战结束的黑屏
        SecGuard = 9,        // A=第几个安全官（1/2）, B=1 进店 / 2 离开, S=形象
        Cassette = 10,       // 主机按了磁带机按钮，客机照着按：A=CassetteOp
        SharedPanel = 11,    // 两人共用的界面开关：A=哪个界面（1=配给站交易, 2=治安档案, 3=Wild 的网络升级）, B=1 打开 / 0 关上
        CommissaryState = 12,// 配给站买完东西：A=剩下的代币, B=这件商品剩下的库存, S=商品 id
        Phone = 13,          // 电话：A=PhoneSync.PhoneOp（接通 S=号码 / 打完字 / 收起选项 / 挂断）
        WildState = 14,      // 网络升级：S=升级 id（空 = 只有人情值）, A=state, B=冷却, S2=人情值
        PhoneBook = 15,      // 电话联系人的状态：S="号码:状态:冷却:打过:花费:货种;..."
        GameOver = 16,       // 主机出了结局：S=结局 id（rent、arrest、reactor……）
        NotifyText = 17,     // 主机替客机执行时游戏弹的提示：S=文字, S2=颜色
        NotifyReputation = 18, // 声望变化提示：S=派系 id, A=变化量
        ScratcherOpen = 19,  // 主机替客机激活刮刮乐、重抽完了：客机打开界面，A=物品 id
        ConfirmBudget = 20,  // 客机那一轮卖东西超出顾客预算：客机弹"是否继续"，A=顾客序号
        PlaySound = 21,      // 主机执行机器操作时播的声音：S="1:id;2:id"（数字是 AudioManager.Play/Play2/Play3）
        ConfirmAsk = 22,     // 主机替客机执行时游戏要弹"确定吗"：客机弹，A=编号, S=正文, S2="是\u0001否"（见 NewMachines.ConfirmRelay）
        TestCmd = 100,       // 开发版自动测试：主机让客机执行 S（参数 S2），A=命令编号
        TestReply = 101,     // 开发版自动测试：客机的回复，A=命令编号，S=结果，S2=状态摘要或附加信息
    }

    /// <summary>当前顾客交易中会变的字段（见 Sync.CustomerState）。</summary>
    public sealed class CustomerStateMsg : IMessage
    {
        public MsgType Type => MsgType.CustomerState;
        public int Seq, Intent, Budget, Flags, WholesaleDiscount, ServiceCost;
        public List<string> BuyTags = new List<string>(), BlackTags = new List<string>();
        public bool HasBarter, BarterFree, BarterAcceptable;
        public string BarterText = "";
        public int BarterSets, BarterSetIndex;
        public bool HasGun, GunBest, GunService;
        public int GunTier, GunBaseReward, GunServiceUid;
        public string GunDialog = "";
        public List<string> GunMandatory = new List<string>(), GunBonus = new List<string>();
        // 1.0：以货抵酬、阵营订单、柜台分页
        public bool GunItemReward, GunRewardPick, GunFactionDeal;
        public int GunRewardAllowance;
        public string GunFaction = "";
        public int StockPage, StockPages;

        private static void PutList(NetWriter w, List<string> l) { w.Put(l?.Count ?? 0); if (l != null) foreach (var s in l) w.Put(s ?? ""); }
        private static List<string> GetList(NetReader r) { int n = r.GetInt(); var l = new List<string>(Math.Max(0, Math.Min(n, 1024))); for (int i = 0; i < n; i++) l.Add(r.GetString()); return l; }

        public void Write(NetWriter w)
        {
            w.Put(Seq); w.Put(Intent); w.Put(Budget); w.Put(Flags); w.Put(WholesaleDiscount); w.Put(ServiceCost);
            PutList(w, BuyTags); PutList(w, BlackTags);
            w.Put(HasBarter); w.Put(BarterFree); w.Put(BarterAcceptable); w.Put(BarterText ?? ""); w.Put(BarterSets); w.Put(BarterSetIndex);
            w.Put(HasGun); w.Put(GunBest); w.Put(GunService); w.Put(GunTier); w.Put(GunBaseReward); w.Put(GunServiceUid); w.Put(GunDialog ?? "");
            PutList(w, GunMandatory); PutList(w, GunBonus);
            w.Put(GunItemReward); w.Put(GunRewardPick); w.Put(GunFactionDeal); w.Put(GunRewardAllowance); w.Put(GunFaction ?? "");
            w.Put(StockPage); w.Put(StockPages);
        }

        public void Read(NetReader r)
        {
            Seq = r.GetInt(); Intent = r.GetInt(); Budget = r.GetInt(); Flags = r.GetInt(); WholesaleDiscount = r.GetInt(); ServiceCost = r.GetInt();
            BuyTags = GetList(r); BlackTags = GetList(r);
            HasBarter = r.GetBool(); BarterFree = r.GetBool(); BarterAcceptable = r.GetBool(); BarterText = r.GetString(); BarterSets = r.GetInt(); BarterSetIndex = r.GetInt();
            HasGun = r.GetBool(); GunBest = r.GetBool(); GunService = r.GetBool(); GunTier = r.GetInt(); GunBaseReward = r.GetInt(); GunServiceUid = r.GetInt(); GunDialog = r.GetString();
            GunMandatory = GetList(r); GunBonus = GetList(r);
            GunItemReward = r.GetBool(); GunRewardPick = r.GetBool(); GunFactionDeal = r.GetBool(); GunRewardAllowance = r.GetInt(); GunFaction = r.GetString();
            StockPage = r.GetInt(); StockPages = r.GetInt();
        }
    }

    /// <summary>玩家状态的一部分，Data 是游戏 ES3 序列化的字节（见 PlayerMirror.Part）。</summary>
    public sealed class MirrorMsg : IMessage
    {
        public MsgType Type => MsgType.Mirror;
        public byte Part;
        public byte[] Data;
        public void Write(NetWriter w) { w.Put(Part); w.PutBytes(Data ?? new byte[0], 0, Data?.Length ?? 0); }
        public void Read(NetReader r) { Part = r.GetByte(); Data = r.GetBytes(); }
    }

    public sealed class EventMsg : IMessage
    {
        public MsgType Type => MsgType.Event;
        public EventKind Kind;
        public int A, B;
        public string S = "";
        public string S2 = "";

        public void Write(NetWriter w) { w.Put((byte)Kind); w.Put(A); w.Put(B); w.Put(S ?? ""); w.Put(S2 ?? ""); }
        public void Read(NetReader r) { Kind = (EventKind)r.GetByte(); A = r.GetInt(); B = r.GetInt(); S = r.GetString(); S2 = r.GetString(); }
    }

    /// <summary>手上拿着的物品（0 = 没拿东西）。跟着光标一起每秒发约 20 次。</summary>
    public sealed class HeldItemMsg : IMessage
    {
        public MsgType Type => MsgType.HeldItem;
        public int UniqueId;
        public byte Orientation;
        public bool Flipped;
        public string Label = "";

        public void Write(NetWriter w) { w.Put(UniqueId); w.Put(Orientation); w.Put(Flipped); w.Put(Label ?? ""); }
        public void Read(NetReader r) { UniqueId = r.GetInt(); Orientation = r.GetByte(); Flipped = r.GetBool(); Label = r.GetString(); }
    }

    public sealed class LockResultMsg : IMessage
    {
        public MsgType Type => MsgType.LockResult;
        public int UniqueId;
        public bool Granted;
        public int Holder;   // 被谁拿着（玩家编号）

        public void Write(NetWriter w) { w.Put(UniqueId); w.Put(Granted); w.Put(Holder); }
        public void Read(NetReader r) { UniqueId = r.GetInt(); Granted = r.GetBool(); Holder = r.GetInt(); }
    }

    // ───────────── 顾客和对话 ─────────────

    /// <summary>当前顾客。客机用这些字段造一个"壳"顾客驱动界面，不执行任何顾客回调。</summary>
    public sealed class CustomerMsg : IMessage
    {
        public MsgType Type => MsgType.Customer;
        public bool Present;
        public int Seq;              // 第几位顾客（同一天里递增），用来区分前后两位
        public string Identifier = "";
        public string DisplayName = "";
        public string SpriteName = "";
        public int Intent;
        public bool Dismissable;
        public bool UseBudget;
        public int Budget;
        public int BuyMod, SellMod;
        public bool IsWanted, IsAug, MultiBuyDisabled;
        public int ShootFlags;       // CustomerShootFlags：能不能举报、开枪、挨枪后会不会活着
        public List<string> Tags = new List<string>();
        public List<string> BuyTags = new List<string>();
        public List<string> BuyIds = new List<string>();
        public List<string> BlackTags = new List<string>();
        public List<string> BlackIds = new List<string>();
        public int QueueLeft;
        public string BubbleColor = "DEFAULT";   // 对话气泡颜色（安全官是 "sec"）
        public string Faction = "NONE";
        public bool Immediate;                   // 早上的特殊访客：不走进来，直接站在窗口前
        public List<string> SpriteKeys = new List<string>(); // 早上的特殊访客用到的人物图：只有访客 [访客]；带两个随从 [随从1, 访客, 随从2]

        private static void PutList(NetWriter w, List<string> l) { w.Put((ushort)(l?.Count ?? 0)); if (l != null) foreach (var s in l) w.Put(s ?? ""); }
        private static List<string> GetList(NetReader r) { int n = r.GetUShort(); var l = new List<string>(n); for (int i = 0; i < n; i++) l.Add(r.GetString()); return l; }

        public void Write(NetWriter w)
        {
            w.Put(Present); w.Put(Seq); w.Put(Identifier); w.Put(DisplayName); w.Put(SpriteName); w.Put(Intent); w.Put(Dismissable);
            w.Put(UseBudget); w.Put(Budget); w.Put(BuyMod); w.Put(SellMod); w.Put(IsWanted); w.Put(IsAug); w.Put(MultiBuyDisabled);
            PutList(w, Tags); PutList(w, BuyTags); PutList(w, BuyIds); PutList(w, BlackTags); PutList(w, BlackIds); w.Put(QueueLeft); w.Put(ShootFlags);
            w.Put(BubbleColor ?? "DEFAULT"); w.Put(Faction ?? "NONE"); w.Put(Immediate); PutList(w, SpriteKeys);
        }

        public void Read(NetReader r)
        {
            Present = r.GetBool(); Seq = r.GetInt(); Identifier = r.GetString(); DisplayName = r.GetString(); SpriteName = r.GetString(); Intent = r.GetInt(); Dismissable = r.GetBool();
            UseBudget = r.GetBool(); Budget = r.GetInt(); BuyMod = r.GetInt(); SellMod = r.GetInt(); IsWanted = r.GetBool(); IsAug = r.GetBool(); MultiBuyDisabled = r.GetBool();
            Tags = GetList(r); BuyTags = GetList(r); BuyIds = GetList(r); BlackTags = GetList(r); BlackIds = GetList(r); QueueLeft = r.GetInt(); ShootFlags = r.GetInt();
            BubbleColor = r.GetString(); Faction = r.GetString(); Immediate = r.GetBool(); SpriteKeys = GetList(r);
        }
    }

    /// <summary>CustomerMsg.ShootFlags 的各位（StoreClient 上同名的字段）。</summary>
    [Flags]
    public enum CustomerShootFlags
    {
        None = 0,
        Arrestable = 1,
        ForceShootable = 2,
        IsSecurity = 4,
        NonShootable = 8,
        SurvivesShot = 16,
        NonDismissableArrestable = 32,
    }

    public enum ShootOp { Enter = 1, Exit = 2, Shot = 3, ShootoutLeave = 4 }

    /// <summary>电话里的一句对话（和 DialogueLineMsg 一样的内容，单独的类型，客机显示在电话界面里）。</summary>
    public sealed class PhoneLineMsg : IMessage
    {
        public MsgType Type => MsgType.PhoneLine;
        public int LineId;
        public string Title = "";
        public string Text = "";
        public List<string> Choices = new List<string>();

        public void Write(NetWriter w)
        {
            w.Put(LineId); w.Put(Title ?? ""); w.Put(Text ?? "");
            w.Put((ushort)Choices.Count);
            foreach (var c in Choices) w.Put(c ?? "");
        }

        public void Read(NetReader r)
        {
            LineId = r.GetInt(); Title = r.GetString(); Text = r.GetString();
            int n = r.GetUShort(); Choices = new List<string>(n);
            for (int i = 0; i < n; i++) Choices.Add(r.GetString());
        }
    }

    public sealed class DialogueLineMsg : IMessage
    {
        public MsgType Type => MsgType.DialogueLine;
        public int LineId;
        public string Title = "";
        public string Text = "";
        public List<string> Choices = new List<string>();
        public List<bool> ChoiceEnabled = new List<bool>();

        public void Write(NetWriter w)
        {
            w.Put(LineId); w.Put(Title); w.Put(Text);
            w.Put((ushort)Choices.Count);
            for (int i = 0; i < Choices.Count; i++) { w.Put(Choices[i] ?? ""); w.Put(i < ChoiceEnabled.Count && ChoiceEnabled[i]); }
        }

        public void Read(NetReader r)
        {
            LineId = r.GetInt(); Title = r.GetString(); Text = r.GetString();
            int n = r.GetUShort();
            Choices = new List<string>(n); ChoiceEnabled = new List<bool>(n);
            for (int i = 0; i < n; i++) { Choices.Add(r.GetString()); ChoiceEnabled.Add(r.GetBool()); }
        }
    }

    public enum DialogueOp : byte { FinishTyping = 1, End = 3, HideChoices = 4 }

    public sealed class DialogueControlMsg : IMessage
    {
        public MsgType Type => MsgType.DialogueControl;
        public DialogueOp Op;
        public int LineId;
        public void Write(NetWriter w) { w.Put((byte)Op); w.Put(LineId); }
        public void Read(NetReader r) { Op = (DialogueOp)r.GetByte(); LineId = r.GetInt(); }
    }

    // ───────────── 投票和一天的流程 ─────────────

    public enum VoteKind : byte { CloseShop = 1, GoOutside = 2, Travel = 3, ReturnToStore = 4, OpenShop = 5, Sleep = 6, EndDay = 7 }

    public sealed class VoteMsg : IMessage
    {
        public MsgType Type => MsgType.Vote;
        public int VoteId;
        public VoteKind Kind;
        public int Proposer;     // 玩家编号
        public string Arg = "";  // 地点 id 等
        public string Label = "";// 地点名等（显示用）

        public void Write(NetWriter w) { w.Put(VoteId); w.Put((byte)Kind); w.Put(Proposer); w.Put(Arg); w.Put(Label); }
        public void Read(NetReader r) { VoteId = r.GetInt(); Kind = (VoteKind)r.GetByte(); Proposer = r.GetInt(); Arg = r.GetString(); Label = r.GetString(); }
    }

    public sealed class VoteAnswerMsg : IMessage
    {
        public MsgType Type => MsgType.VoteAnswer;
        public int VoteId;
        public bool Accept;
        public void Write(NetWriter w) { w.Put(VoteId); w.Put(Accept); }
        public void Read(NetReader r) { VoteId = r.GetInt(); Accept = r.GetBool(); }
    }

    public sealed class VoteResultMsg : IMessage
    {
        public MsgType Type => MsgType.VoteResult;
        public int VoteId;
        public VoteKind Kind;
        public bool Accepted;
        public void Write(NetWriter w) { w.Put(VoteId); w.Put((byte)Kind); w.Put(Accepted); }
        public void Read(NetReader r) { VoteId = r.GetInt(); Kind = (VoteKind)r.GetByte(); Accepted = r.GetBool(); }
    }

    public enum DayFlowOp : byte
    {
        EndOfDayOpen = 1, EndOfDayClose = 2, ReadyState = 3, NightStarted = 4,
        BackpackChoose = 10, MapOpen = 12, MapClose = 13, Traveled = 14, Returned = 15,
        BackpackCancel = 16,   // 主机没选背包就关了选背包窗口：客机也关上
    }

    public sealed class DayFlowMsg : IMessage
    {
        public MsgType Type => MsgType.DayFlow;
        public DayFlowOp Op;
        public bool ReadyP1, ReadyP2;
        public int A;
        public string S = "";
        public List<string> Options = new List<string>();     // 背包/地点 id
        public List<string> OptionLabels = new List<string>();// 显示名

        public void Write(NetWriter w)
        {
            w.Put((byte)Op); w.Put(ReadyP1); w.Put(ReadyP2); w.Put(A); w.Put(S ?? "");
            // 两个列表各自写长度（结算平板用 Options 放勾选的服务、OptionLabels 放全部服务的详情，长度不一样）
            w.Put((ushort)Options.Count);
            foreach (var o in Options) w.Put(o ?? "");
            w.Put((ushort)OptionLabels.Count);
            foreach (var l in OptionLabels) w.Put(l ?? "");
        }

        public void Read(NetReader r)
        {
            Op = (DayFlowOp)r.GetByte(); ReadyP1 = r.GetBool(); ReadyP2 = r.GetBool(); A = r.GetInt(); S = r.GetString();
            int n = r.GetUShort();
            Options = new List<string>(n);
            for (int i = 0; i < n; i++) Options.Add(r.GetString());
            int m = r.GetUShort();
            OptionLabels = new List<string>(m);
            for (int i = 0; i < m; i++) OptionLabels.Add(r.GetString());
        }
    }

    // ───────────── 窗口和鉴定 ─────────────

    public sealed class WindowMarkMsg : IMessage
    {
        public MsgType Type => MsgType.WindowMark;
        public int ItemId;      // 0 = 不对应物品的界面（用 Label）
        public bool Open;
        public string Label = "";
        public void Write(NetWriter w) { w.Put(ItemId); w.Put(Open); w.Put(Label ?? ""); }
        public void Read(NetReader r) { ItemId = r.GetInt(); Open = r.GetBool(); Label = r.GetString(); }
    }

    /// <summary>窗口拖到的位置（游戏区域左上角为原点、界面单位，两边分辨率不同也对得上）。</summary>
    public sealed class WindowMoveMsg : IMessage
    {
        public MsgType Type => MsgType.WindowMove;
        public int ItemId;
        public bool Examine;    // 检查窗口（不是内容窗口）
        public float X, Y;
        public void Write(NetWriter w) { w.Put(ItemId); w.Put(Examine); w.Put(X); w.Put(Y); }
        public void Read(NetReader r) { ItemId = r.GetInt(); Examine = r.GetBool(); X = r.GetFloat(); Y = r.GetFloat(); }
    }

    /// <summary>物品窗口里第几组标签切到了第几页。</summary>
    public sealed class WindowTabMsg : IMessage
    {
        public MsgType Type => MsgType.WindowTab;
        public int ItemId, TabsIndex, Page;
        public void Write(NetWriter w) { w.Put(ItemId); w.Put(TabsIndex); w.Put(Page); }
        public void Read(NetReader r) { ItemId = r.GetInt(); TabsIndex = r.GetInt(); Page = r.GetInt(); }
    }

    /// <summary>治安档案（SecData 里存档的字段）。发数据不发文字，两边各自用自己的语言显示。</summary>
    public sealed class SecRecordMsg : IMessage
    {
        public MsgType Type => MsgType.SecRecord;
        public List<string> CrimeTypes = new List<string>();
        public List<int> CrimeAmount = new List<int>();
        public List<int> CrimeAmountTotal = new List<int>();
        public int EvidenceLevel, RecommendedAction, State;
        public string CaseOfficer = "None", Note = "";
        public int[] Trackers = new int[9];

        public void Write(NetWriter w)
        {
            w.Put((ushort)CrimeTypes.Count); foreach (var s in CrimeTypes) w.Put(s ?? "");
            w.Put((ushort)CrimeAmount.Count); foreach (int v in CrimeAmount) w.Put(v);
            w.Put((ushort)CrimeAmountTotal.Count); foreach (int v in CrimeAmountTotal) w.Put(v);
            w.Put(EvidenceLevel); w.Put(RecommendedAction); w.Put(State); w.Put(CaseOfficer ?? ""); w.Put(Note ?? "");
            w.Put((byte)Trackers.Length); foreach (int v in Trackers) w.Put(v);
        }

        public void Read(NetReader r)
        {
            int n = r.GetUShort(); CrimeTypes = new List<string>(n); for (int i = 0; i < n; i++) CrimeTypes.Add(r.GetString());
            n = r.GetUShort(); CrimeAmount = new List<int>(n); for (int i = 0; i < n; i++) CrimeAmount.Add(r.GetInt());
            n = r.GetUShort(); CrimeAmountTotal = new List<int>(n); for (int i = 0; i < n; i++) CrimeAmountTotal.Add(r.GetInt());
            EvidenceLevel = r.GetInt(); RecommendedAction = r.GetInt(); State = r.GetInt(); CaseOfficer = r.GetString(); Note = r.GetString();
            n = r.GetByte(); Trackers = new int[n]; for (int i = 0; i < n; i++) Trackers[i] = r.GetInt();
        }
    }

    public sealed class AppraisedMsg : IMessage
    {
        public MsgType Type => MsgType.Appraised;
        public int ItemId;
        public int Player;
        public void Write(NetWriter w) { w.Put(ItemId); w.Put(Player); }
        public void Read(NetReader r) { ItemId = r.GetInt(); Player = r.GetInt(); }
    }

    // ───────────── 调试和断线 ─────────────

    public sealed class ChecksumMsg : IMessage
    {
        public MsgType Type => MsgType.Checksum;
        public int Seq;
        public uint Money, Phase, Items, Customer;
        public void Write(NetWriter w) { w.Put(Seq); w.Put(Money); w.Put(Phase); w.Put(Items); w.Put(Customer); }
        public void Read(NetReader r) { Seq = r.GetInt(); Money = r.GetUInt(); Phase = r.GetUInt(); Items = r.GetUInt(); Customer = r.GetUInt(); }
    }

    public sealed class HostWaitMsg : IMessage
    {
        public MsgType Type => MsgType.HostWait;
        public bool Waiting;
        public void Write(NetWriter w) => w.Put(Waiting);
        public void Read(NetReader r) => Waiting = r.GetBool();
    }
}
