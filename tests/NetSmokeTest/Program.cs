using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using LiteNetLib.Utils;
using ProbablyStolenTogether.Net;

namespace ProbablyStolenTogether
{
    // mod 里的 CoopLog 依赖 MelonLoader，这里换成控制台输出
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

        private static T RoundTrip<T>(T msg, bool expectFullRead = true) where T : IMessage
        {
            var w = new NetDataWriter();
            w.Put((byte)msg.Type);
            msg.Write(w);
            var r = new NetDataReader(w.Data, 0, w.Length);
            var type = (MsgType)r.GetByte();
            var copy = Protocol.Create(type);
            copy.Read(r);
            if (expectFullRead) Check(r.AvailableBytes == 0, $"{type}: 读完后没有剩余字节");
            return (T)copy;
        }

        private static List<ModEntry> SampleMods() => new List<ModEntry>
        {
            new ModEntry { Kind = ModKind.MelonMod, Id = "UnityExplorer", Name = "UnityExplorer", Version = "4.9.0" },
            new ModEntry { Kind = ModKind.Official, Id = "kale.appraisal_assistant", Name = "Appraisal Assistant（鉴定助手）", Version = "1.1.0", FromWorkshop = true, WorkshopId = 3828921912 },
        };

        private static void RoundTripAllMessages()
        {
            Console.WriteLine("== 序列化往返 ==");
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

            var ping = RoundTrip(new PingMsg { SentAt = 123.456 });
            Check(Math.Abs(ping.SentAt - 123.456) < 1e-9, "Ping 字段");
            RoundTrip(new PongMsg { SentAt = 1 });

            foreach (MsgType t in Enum.GetValues(typeof(MsgType)))
                Check(Protocol.Create(t) != null && Protocol.Create(t).Type == t, $"Protocol.Create({t})");
        }

        private static void LoopbackHandshake()
        {
            Console.WriteLine("== 本机回环：传输层 + 握手消息 ==");
            const int port = 17777;
            var host = new LiteNetLibTransport();
            var client = new LiteNetLibTransport();
            int hostPeer = -1, clientSidePeer = -1;
            HelloMsg gotHello = null;
            WelcomeMsg gotWelcome = null;
            int cursorCount = 0;
            string clientDisconnect = null;

            host.PeerConnected += p => hostPeer = p;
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
                else if (msg is CursorMsg) cursorCount++;
            };
            client.DataReceived += (p, d, o, l) =>
            {
                if (Decode(d, o, l) is WelcomeMsg w)
                {
                    gotWelcome = w;
                    for (int i = 0; i < 20; i++)
                        Send(client, p, new CursorMsg { U = i / 20f, V = 0.5f, InGameArea = true }, Delivery.Unreliable);
                }
            };
            client.PeerDisconnected += (p, reason) => clientDisconnect = reason;

            Check(host.StartHost(port), $"主机监听 UDP {port}");
            Check(client.Connect("127.0.0.1", port), "客机发起连接");

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && (gotWelcome == null || cursorCount < 1))
            {
                host.Poll();
                client.Poll();
                Thread.Sleep(10);
            }
            // 再多跑一会儿，让不可靠消息都到齐
            var settle = Stopwatch.StartNew();
            while (settle.ElapsedMilliseconds < 300) { host.Poll(); client.Poll(); Thread.Sleep(10); }

            Check(hostPeer >= 0 && clientSidePeer >= 0, "双方都收到连接事件");
            Check(gotHello != null && gotHello.PlayerName == "P2" && gotHello.Mods.Count == 2, "主机收到 Hello");
            Check(gotWelcome != null && gotWelcome.HostName == "P1", "客机收到 Welcome");
            Check(cursorCount >= 1, $"主机收到光标消息（{cursorCount}/20，Sequenced 允许丢旧包）");
            Check(host.GetPing(hostPeer) >= 0, $"能读到延迟（{host.GetPing(hostPeer)} ms）");

            // 错误的连接密钥应该被拒
            var stranger = new LiteNetLib.NetManager(new LiteNetLib.EventBasedNetListener());
            stranger.Start();
            stranger.Connect("127.0.0.1", port, "wrong-key");
            var t = Stopwatch.StartNew();
            while (t.ElapsedMilliseconds < 1500) { host.Poll(); stranger.PollEvents(); Thread.Sleep(10); }
            Check(stranger.ConnectedPeersCount == 0, "错误密钥的连接被拒绝");
            stranger.Stop();

            host.DisconnectPeer(hostPeer);
            var d2 = Stopwatch.StartNew();
            while (d2.ElapsedMilliseconds < 2000 && clientDisconnect == null) { host.Poll(); client.Poll(); Thread.Sleep(10); }
            Check(clientDisconnect != null, $"主机踢人后客机收到断开（{clientDisconnect}）");

            host.Shutdown();
            client.Shutdown();
        }

        private static readonly NetDataWriter W = new NetDataWriter();

        private static void Send(ITransport t, int peer, IMessage m, Delivery d)
        {
            W.Reset();
            W.Put((byte)m.Type);
            m.Write(W);
            t.Send(peer, W.Data, 0, W.Length, d);
        }

        private static IMessage Decode(byte[] d, int o, int l)
        {
            var r = new NetDataReader(d, o, l);
            var m = Protocol.Create((MsgType)r.GetByte());
            m?.Read(r);
            return m;
        }
    }
}
