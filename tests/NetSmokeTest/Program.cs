using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether
{
    // mod 里的 CoopLog 依赖 UnityEngine，这里换成控制台输出
    internal static class CoopLog
    {
        public static void Info(string m) => Console.WriteLine("[Coop] " + m);
        public static void Warn(string m) => Console.WriteLine("[Coop][WARN] " + m);
        public static void Error(string m) => Console.WriteLine("[Coop][ERR] " + m);
    }
}

namespace NetSmokeTest
{
    internal static class Program
    {
        private static int _failures;

        private static int Main()
        {
            WireBasics();
            RoundTripAllMessages();
            LoopbackHandshake();
            Console.WriteLine(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILURE(S)");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool cond, string what)
        {
            Console.WriteLine((cond ? "  ok   " : "  FAIL ") + what);
            if (!cond) _failures++;
        }

        private static void WireBasics()
        {
            Console.WriteLine("== 基础读写 ==");
            var w = new NetWriter();
            w.Put((byte)7); w.Put(true); w.Put((ushort)65000); w.Put(-123456); w.Put(uint.MaxValue);
            w.Put(ulong.MaxValue - 5); w.Put(-9876543210L); w.Put(3.25f); w.Put(Math.PI); w.Put("中文 English ✓"); w.Put("");
            w.PutBytes(new byte[] { 1, 2, 3 }, 0, 3);
            var r = new NetReader(w.Data, 0, w.Length);
            Check(r.GetByte() == 7 && r.GetBool() && r.GetUShort() == 65000 && r.GetInt() == -123456 && r.GetUInt() == uint.MaxValue, "整数和布尔");
            Check(r.GetULong() == ulong.MaxValue - 5 && r.GetLong() == -9876543210L, "64 位整数");
            Check(r.GetFloat() == 3.25f && r.GetDouble() == Math.PI, "浮点数");
            Check(r.GetString() == "中文 English ✓" && r.GetString() == "", "UTF-8 字符串");
            var bytes = r.GetBytes();
            Check(bytes.Length == 3 && bytes[2] == 3 && r.AvailableBytes == 0, "字节数组 + 读完");
            bool threw = false;
            try { r.GetByte(); } catch (FormatException) { threw = true; }
            Check(threw, "读越界抛 FormatException");
        }

        private static T RoundTrip<T>(T msg, bool expectFullRead = true) where T : IMessage
        {
            var w = new NetWriter();
            w.Put((byte)msg.Type);
            msg.Write(w);
            var r = new NetReader(w.Data, 0, w.Length);
            var type = (MsgType)r.GetByte();
            var copy = Protocol.Create(type);
            copy.Read(r);
            if (expectFullRead) Check(r.AvailableBytes == 0, $"{type}: 读完后没有剩余字节");
            return (T)copy;
        }

        private static List<ModEntry> SampleMods() => new List<ModEntry>
        {
            new ModEntry { Id = "smart_inventory_arrange", Name = "Smart Inventory Arrange", Version = "3.17.63-mono.1", FromWorkshop = true, WorkshopId = 3829206666 },
            new ModEntry { Id = "kale.appraisal_assistant", Name = "Appraisal Assistant（鉴定助手）", Version = "1.1.0", FromWorkshop = true, WorkshopId = 3828921912 },
        };

        private static void RoundTripAllMessages()
        {
            Console.WriteLine("== 消息序列化往返 ==");
            var hello = RoundTrip(new HelloMsg
            {
                Versions = new VersionInfo { ProtocolVersion = Protocol.Version, ModVersion = "0.1.0", GameVersion = "0.46D", InternalVersion = "VERSION 100-Rev13" },
                PlayerName = "测试玩家",
                SteamId = 76561198000000001,
                Mods = SampleMods(),
            });
            Check(hello.PlayerName == "测试玩家" && hello.SteamId == 76561198000000001 && hello.Versions.GameVersion == "0.46D", "Hello 字段");
            Check(hello.Mods.Count == 2 && hello.Mods[1].WorkshopId == 3828921912 && hello.Mods[1].Name.Contains("鉴定助手"), "Hello mod 列表");

            var oldHello = RoundTrip(new HelloMsg { Versions = new VersionInfo { ProtocolVersion = 999 } }, expectFullRead: false);
            Check(oldHello.Versions.ProtocolVersion == 999, "协议版本不同时仍能读出版本号");

            var welcome = RoundTrip(new WelcomeMsg { HostName = "主机", HostSteamId = 42 });
            Check(welcome.HostName == "主机" && welcome.HostSteamId == 42, "Welcome 字段");

            var reject = RoundTrip(new RejectMsg { Reason = RejectReason.ModListMismatch, HostVersions = new VersionInfo { ModVersion = "0.1.0" }, HostMods = SampleMods() });
            Check(reject.Reason == RejectReason.ModListMismatch && reject.HostMods.Count == 2, "Reject 字段");

            var presence = RoundTrip(new PresenceMsg { Screen = ScreenKind.Outside, Detail = "垃圾场" });
            Check(presence.Screen == ScreenKind.Outside && presence.Detail == "垃圾场", "Presence 字段");

            var cursor = RoundTrip(new CursorMsg { U = 0.25f, V = 0.75f, InGameArea = true });
            Check(Math.Abs(cursor.U - 0.25f) < 1e-4 && Math.Abs(cursor.V - 0.75f) < 1e-4 && cursor.InGameArea, "Cursor 量化精度");
            var press = RoundTrip(new CursorMsg { U = 0.5f, V = 0.5f, InGameArea = true, Pressed = true, Clicks = 255 });
            Check(press.Pressed && press.Clicks == 255, "Cursor 按下状态和点击次数");

            var ping = RoundTrip(new PingMsg { SentAt = 123.456 });
            Check(Math.Abs(ping.SentAt - 123.456) < 1e-9, "Ping 字段");
            RoundTrip(new PongMsg { SentAt = 1 });

            // 阶段 3-8 的消息
            var bytes = new byte[1000];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 7);
            var chunk = RoundTrip(new SnapshotChunkMsg { SnapId = 3, Index = 2, Data = bytes, Offset = 100, Count = 500 });
            Check(chunk.SnapId == 3 && chunk.Index == 2 && chunk.Count == 500 && chunk.Data[0] == bytes[100] && chunk.Data[499] == bytes[599], "SnapshotChunk 只发指定的那一段");

            var inv = RoundTrip(new InvStateMsg
            {
                Inv = new InvRef(InvRef.Container, -101),
                Items = new List<ItemSlot> { new ItemSlot { UniqueId = 42, X = 17, Y = 3, Orientation = 3, Flipped = true, Count = 5, StateHash = 0xDEADBEEF, Identifier = "magnifier" } },
            });
            Check(inv.Inv.Kind == InvRef.Container && inv.Inv.Owner == -101 && inv.Items.Count == 1, "InvState 格子引用（含负数 id）");
            var s0 = inv.Items[0];
            Check(s0.UniqueId == 42 && s0.X == 17 && s0.Y == 3 && s0.Orientation == 3 && s0.Flipped && s0.Count == 5 && s0.StateHash == 0xDEADBEEF && s0.Identifier == "magnifier", "InvState 物品位置字段");

            var item = RoundTrip(new ItemDataMsg { UniqueId = 7, Json = "{\"saveItems\":[{\"name\":\"中文\"}]}", Features = new byte[] { 1, 2, 3 } });
            Check(item.UniqueId == 7 && item.Json.Contains("中文") && item.Features.Length == 3, "ItemData JSON 和特征字节");
            string bigJson = "{\"saveItems\":[" + string.Join(",", System.Linq.Enumerable.Repeat("{\"name\":\"中文物品\",\"x\":12345}", 2000)) + "]}";
            var big = RoundTrip(new ItemDataMsg { UniqueId = 8, Json = bigJson, StateOnly = true, InvCount = 3, Features = new byte[] { 9 } });
            Check(big.Json == bigJson && big.StateOnly && big.InvCount == 3 && big.Features.Length == 1, "ItemData 大 JSON 压缩、只带物品本身");
            var bw = new NetWriter(); new ItemDataMsg { UniqueId = 8, Json = bigJson }.Write(bw); int bigLen = bw.Length;
            Check(bigLen < System.Text.Encoding.UTF8.GetByteCount(bigJson) / 5, $"ItemData 大 JSON 压缩后变小（{System.Text.Encoding.UTF8.GetByteCount(bigJson)} → {bigLen}）");

            int packed = RequestMsg.PackPos(23, 9, 2, true);
            RequestMsg.UnpackPos(packed, out int px, out int py, out int po, out bool pf);
            Check(px == 23 && py == 9 && po == 2 && pf, "请求里的坐标打包/解包");
            var req = RoundTrip(new RequestMsg { Kind = RequestKind.MoveItem, A = 42, B = InvRef.Container, C = -101, D = packed, E = 3, S = "x" });
            Check(req.Kind == RequestKind.MoveItem && req.A == 42 && req.C == -101 && req.D == packed && req.E == 3, "Request 字段");

            var cust = RoundTrip(new CustomerMsg { Present = true, Seq = 5, DisplayName = "拾荒者", Intent = 2, UseBudget = true, Budget = 1500, BuyTags = new List<string> { "FOOD" }, QueueLeft = 2,
                ShootFlags = (int)(CustomerShootFlags.Arrestable | CustomerShootFlags.SurvivesShot) });
            Check(cust.Present && cust.Seq == 5 && cust.DisplayName == "拾荒者" && cust.Budget == 1500 && cust.BuyTags.Count == 1 && cust.QueueLeft == 2
                && cust.ShootFlags == (int)(CustomerShootFlags.Arrestable | CustomerShootFlags.SurvivesShot), "Customer 字段（含能不能开枪）");

            var morning = RoundTrip(new CustomerMsg { Present = true, BubbleColor = "sec", Faction = "SEC", Immediate = true, SpriteKeys = new List<string> { "sec3", "sec1", "sec7" } });
            Check(morning.BubbleColor == "sec" && morning.Faction == "SEC" && morning.Immediate && morning.SpriteKeys.Count == 3 && morning.SpriteKeys[2] == "sec7", "Customer 早上特殊访客（气泡颜色、直接站好、随从的图）");

            var machineInv = InvRef.ContainerOf(-101, 7);
            Check(machineInv.IsContainer && machineInv.ContainerIndex == 7 && machineInv.Owner == -101 && new InvRef(InvRef.Container, 5).ContainerIndex == 0, "机器里第几个格子的引用");
            var mInv = RoundTrip(new InvStateMsg { Inv = InvRef.ContainerOf(77, InvRef.MaxContainerSlots - 1), Items = new List<ItemSlot>() });
            Check(mInv.Inv.IsContainer && mInv.Inv.ContainerIndex == InvRef.MaxContainerSlots - 1 && mInv.Inv.Owner == 77, "机器格子引用收发");

            var use = RoundTrip(new RequestMsg { Kind = RequestKind.UseOnItem, A = 11, B = -12 });
            Check(use.Kind == RequestKind.UseOnItem && use.A == 11 && use.B == -12, "把物品用在物品上的请求");
            var widget = RoundTrip(new RequestMsg { Kind = RequestKind.MachineWidget, A = 5, B = 3, C = 4, D = -2500, E = 7500 });
            var move = RoundTrip(new WindowMoveMsg { ItemId = 77, Examine = true, X = 123.5f, Y = -45.25f });
            Check(move.ItemId == 77 && move.Examine && move.X == 123.5f && move.Y == -45.25f, "窗口拖动位置");
            var rec = RoundTrip(new SecRecordMsg { CrimeTypes = new List<string> { "CONTRABAND" }, CrimeAmount = new List<int> { 3 }, CrimeAmountTotal = new List<int> { 9 },
                EvidenceLevel = 2, RecommendedAction = 1, State = 1, CaseOfficer = "Lun", Note = "备注", Trackers = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 } });
            Check(rec.CrimeTypes[0] == "CONTRABAND" && rec.CrimeAmountTotal[0] == 9 && rec.CaseOfficer == "Lun" && rec.Note == "备注" && rec.Trackers[7] == 8, "治安档案内容");
            var phone = RoundTrip(new PhoneLineMsg { LineId = 3, Title = "CLIENT", Text = "喂？", Choices = new List<string> { "订货", "挂断" } });
            Check(phone.Text == "喂？" && phone.Choices.Count == 2 && phone.Choices[1] == "挂断", "电话对话一句");
            var call = RoundTrip(new RequestMsg { Kind = RequestKind.PhoneCall, S = "5550123456789" });
            Check(call.Kind == RequestKind.PhoneCall && long.Parse(call.S) == 5550123456789L, "电话号码请求");
            Check(widget.Kind == RequestKind.MachineWidget && widget.D == -2500 && widget.E == 7500, "机器控件请求");

            var line = RoundTrip(new DialogueLineMsg { LineId = 9, Title = "PLAYER", Text = "你好", Choices = new List<string> { "买", "不买" }, ChoiceEnabled = new List<bool> { true, false } });
            Check(line.Choices.Count == 2 && line.Choices[1] == "不买" && !line.ChoiceEnabled[1], "DialogueLine 选项");

            var day = RoundTrip(new DayFlowMsg { Op = DayFlowOp.BackpackChoose, Options = new List<string> { "0", "55" }, OptionLabels = new List<string> { "不带背包", "军用背包" } });
            Check(day.Op == DayFlowOp.BackpackChoose && day.Options[1] == "55" && day.OptionLabels[1] == "军用背包", "DayFlow 选项列表");
            var eod = RoundTrip(new DayFlowMsg { Op = DayFlowOp.EndOfDayOpen, Options = new List<string> { "CLEANING" }, OptionLabels = new List<string> { "INSURANCE|627|0|1", "CLEANING|22|0|1", "SMUGGLER|500|0|1" } });
            Check(eod.Options.Count == 1 && eod.OptionLabels.Count == 3 && eod.OptionLabels[2] == "SMUGGLER|500|0|1", "DayFlow 两个列表长度不同也能完整传过去");

            var st = RoundTrip(new StoreStateMsg { Phase = 1, Day = 44, Cash = -20, FoodStamps = 3, VisitsLeft = 1, Outside = true, LocationId = "commissary", Queue = 16,
                Flags = (int)(StoreFlags.Shootout | StoreFlags.GlassClosed | StoreFlags.ShotgunUnlocked) });
            Check(st.Cash == -20 && st.LocationId == "commissary" && st.Queue == 16
                && st.Flags == (int)(StoreFlags.Shootout | StoreFlags.GlassClosed | StoreFlags.ShotgunUnlocked), "StoreState 含门外排队人数和状态位");
            var conf = RoundTrip(new RequestMsg { Kind = RequestKind.Confront, A = 4, B = 9001 });
            Check(conf.Kind == RequestKind.Confront && conf.A == 4 && conf.B == 9001, "质问请求");
            var shoot = RoundTrip(new EventMsg { Kind = EventKind.Shooting, A = (int)ShootOp.Shot });
            Check(shoot.Kind == EventKind.Shooting && (ShootOp)shoot.A == ShootOp.Shot, "开枪事件");
            var sec = RoundTrip(new EventMsg { Kind = EventKind.SecGuard, A = 2, B = 1, S = "maleSec_3" });
            Check(sec.A == 2 && sec.B == 1 && sec.S == "maleSec_3", "安全官事件");
            RoundTrip(new VoteMsg { VoteId = 1, Kind = VoteKind.Travel, Proposer = 2, Arg = "dr_jackson", Label = "Jackson 医生" });
            RoundTrip(new EventMsg { Kind = EventKind.BargainState, A = 0x3FF, B = 0x19324B64 });
            RoundTrip(new ChecksumMsg { Seq = 1, Money = 1, Phase = 2, Items = 3, Customer = 4 });

            foreach (MsgType t in Enum.GetValues(typeof(MsgType)))
                Check(Protocol.Create(t) != null && Protocol.Create(t).Type == t, $"Protocol.Create({t})");
        }

        private static void Pump(Func<bool> done, int timeoutMs, params ITransport[] ts)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs && !done())
            {
                foreach (var t in ts) t.Poll();
                Thread.Sleep(5);
            }
        }

        private static void LoopbackHandshake()
        {
            Console.WriteLine("== 本机回环：TCP 传输层 + 握手消息 ==");
            const int port = 17777;
            var host = new TcpTransport();
            var client = new TcpTransport();
            int hostPeer = -1, clientSidePeer = -1, hostConnects = 0;
            HelloMsg gotHello = null;
            WelcomeMsg gotWelcome = null;
            int cursorCount = 0;
            float lastU = -1;
            string clientDisconnect = null, hostDisconnect = null;

            host.PeerConnected += p => { hostPeer = p; hostConnects++; };
            client.PeerConnected += p =>
            {
                clientSidePeer = p;
                Send(client, p, new HelloMsg { Versions = new VersionInfo { ProtocolVersion = Protocol.Version, ModVersion = "0.1.0" }, PlayerName = "P2", Mods = SampleMods() }, Delivery.Reliable);
            };
            host.DataReceived += (p, d, o, l) =>
            {
                var msg = Decode(d, o, l);
                if (msg is HelloMsg h)
                {
                    gotHello = h;
                    Send(host, p, new WelcomeMsg { HostName = "P1" }, Delivery.Reliable);
                }
                else if (msg is CursorMsg c) { cursorCount++; lastU = c.U; }
            };
            client.DataReceived += (p, d, o, l) =>
            {
                if (Decode(d, o, l) is WelcomeMsg w)
                {
                    gotWelcome = w;
                    for (int i = 0; i <= 200; i++)
                        Send(client, p, new CursorMsg { U = i / 200f, V = 0.5f, InGameArea = true }, Delivery.Unreliable);
                }
            };
            client.PeerDisconnected += (p, reason) => clientDisconnect = reason;
            host.PeerDisconnected += (p, reason) => hostDisconnect = reason;

            Check(host.StartHost(port), $"主机监听 TCP {port}");
            Check(!new TcpTransport().StartHost(port), "同一端口不能被第二次监听");
            Check(client.Connect("127.0.0.1", port), "客机发起连接");

            Pump(() => cursorCount >= 201, 5000, host, client);

            Check(hostPeer >= 0 && clientSidePeer == 0, "双方都收到连接事件（交换魔数之后）");
            Check(gotHello != null && gotHello.PlayerName == "P2" && gotHello.Mods.Count == 2, "主机收到 Hello");
            Check(gotWelcome != null && gotWelcome.HostName == "P1", "客机收到 Welcome");
            Check(cursorCount == 201 && Math.Abs(lastU - 1f) < 1e-4, $"主机按顺序收到全部光标消息（{cursorCount}/201）");

            // 大消息：超过接收缓冲区初始大小
            int bigGot = -1;
            host.DataReceived += (p, d, o, l) => { if (l > 100_000) bigGot = l; };
            var big = new byte[300_000];
            big[0] = (byte)MsgType.Ping;
            client.Send(clientSidePeer, big, 0, big.Length, Delivery.Reliable);
            Pump(() => bigGot > 0, 5000, host, client);
            Check(bigGot == big.Length, $"300KB 的大消息完整到达（{bigGot}）");

            // 不是本 mod 的连接（魔数不对）应该被断开，而且不触发主机的 PeerConnected
            int connectsBefore = hostConnects;
            using (var stranger = new TcpClient())
            {
                stranger.Connect("127.0.0.1", port);
                var ns = stranger.GetStream();
                ns.Write(new byte[] { (byte)'G', (byte)'E', (byte)'T', (byte)' ' }, 0, 4);
                bool closedByHost = false;
                var sw = Stopwatch.StartNew();
                var buf = new byte[64];
                ns.ReadTimeout = 50;
                while (sw.ElapsedMilliseconds < 2000 && !closedByHost)
                {
                    host.Poll();
                    try { if (ns.Read(buf, 0, buf.Length) == 0) closedByHost = true; }
                    catch (System.IO.IOException) { }
                }
                Check(closedByHost && hostConnects == connectsBefore, "魔数不对的连接被断开，不算作玩家");
            }

            // 主机踢人 → 客机收到断开
            host.DisconnectPeer(hostPeer);
            Pump(() => clientDisconnect != null, 3000, host, client);
            Check(clientDisconnect != null, $"主机断开后客机收到断开事件（{clientDisconnect}）");
            Check(hostDisconnect == "LocalDisconnect", $"主机本地也收到断开事件（{hostDisconnect}）");

            // 连不上的地址
            var lonely = new TcpTransport();
            string failReason = null;
            lonely.PeerDisconnected += (p, reason) => failReason = reason;
            lonely.Connect("127.0.0.1", port + 1);
            Pump(() => failReason != null, 12000, lonely);
            Check(failReason != null, $"连接没人监听的端口会报失败（{failReason}）");

            host.Shutdown();
            client.Shutdown();
            lonely.Shutdown();
        }

        private static readonly NetWriter W = new NetWriter();

        private static void Send(ITransport t, int peer, IMessage m, Delivery d)
        {
            W.Reset();
            W.Put((byte)m.Type);
            m.Write(W);
            t.Send(peer, W.Data, 0, W.Length, d);
        }

        private static IMessage Decode(byte[] d, int o, int l)
        {
            var r = new NetReader(d, o, l);
            var m = Protocol.Create((MsgType)r.GetByte());
            if (m == null) return null;
            try { m.Read(r); } catch (FormatException) { return null; }
            return m;
        }
    }
}
