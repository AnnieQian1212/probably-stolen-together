#if COOP_DEV
// 只在开发版里编译：自动测试用本机 IP 直连（见 CoopSession.HostIp）。正式版只有 Steam 房间。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace ProbablyStolenTogether.Net
{
    /// <summary>
    /// IP 直连：TCP，主线程非阻塞（不开任何后台线程，符合官方 mod 的限制）。
    /// 线上格式：连接建立后双方先发 4 字节魔数 <see cref="Protocol.StreamMagic"/>，之后每帧为 [uint32 长度][数据]。
    /// TCP 本身可靠有序，所以 <see cref="Delivery.Unreliable"/> 的消息也按可靠方式发送。
    /// </summary>
    public sealed class TcpTransport : ITransport
    {
        private const int MaxFrame = 8 * 1024 * 1024;
        // TCP 连接本身连不上（地址错、防火墙）10 秒就报错；
        // 连上以后等对方回握手要给足时间：对方正在读档或载入场景时主线程会卡住十几秒
        private const double ConnectTimeoutSeconds = 10;
        private const double HandshakeTimeoutSeconds = 45;

        private sealed class Conn
        {
            public int Id;
            public Socket Socket;
            public bool TcpConnected;      // 客机：非阻塞 connect 是否完成
            public bool MagicSent;
            public bool MagicReceived;     // 收到对方魔数后才算"连上"
            public double StartedAt;
            public byte[] Rx = new byte[64 * 1024];
            public int RxLen;
            public byte[] Tx = new byte[64 * 1024];
            public int TxLen;
            public bool Closed;
        }

        private readonly Dictionary<int, Conn> _conns = new Dictionary<int, Conn>();
        private readonly List<int> _toClose = new List<int>();
        private readonly List<string> _closeReasons = new List<string>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Socket _listener;
        private bool _isServer;
        private int _nextId = 1;
        private bool _active;

        public string Name => "TCP";
        public bool IsActive => _active;

        public event Action<int> PeerConnected;
        public event Action<int, string> PeerDisconnected;
        public event Action<int, byte[], int, int> DataReceived;

        private double Now => _clock.Elapsed.TotalSeconds;

        public bool StartHost(int port)
        {
            _isServer = true;
            try
            {
                _listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _listener.Bind(new IPEndPoint(IPAddress.Any, port));
                _listener.Listen(4);
                _listener.Blocking = false;
                _active = true;
                return true;
            }
            catch (Exception e)
            {
                CoopLog.Error($"无法监听 TCP 端口 {port}: {e.Message}");
                try { _listener?.Close(); } catch { }
                _listener = null;
                return false;
            }
        }

        public bool Connect(string address, int port)
        {
            _isServer = false;
            IPAddress ip;
            try
            {
                if (!IPAddress.TryParse(address, out ip))
                    ip = Dns.GetHostAddresses(address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            catch (Exception e)
            {
                CoopLog.Error($"解析地址 {address} 失败: {e.Message}");
                return false;
            }
            if (ip == null)
            {
                CoopLog.Error($"地址 {address} 没有 IPv4 记录");
                return false;
            }

            var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { Blocking = false, NoDelay = true };
            try { s.Connect(new IPEndPoint(ip, port)); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock || e.SocketErrorCode == SocketError.InProgress)
            {
                // 非阻塞 connect 正常会走到这里，之后在 Poll 里检查是否完成
            }
            catch (Exception e)
            {
                CoopLog.Error($"连接 {ip}:{port} 失败: {e.Message}");
                try { s.Close(); } catch { }
                return false;
            }
            _conns[0] = new Conn { Id = 0, Socket = s, StartedAt = Now };
            _active = true;
            return true;
        }

        public void Poll()
        {
            if (!_active) return;
            if (_isServer) AcceptPending();

            _toClose.Clear();
            _closeReasons.Clear();
            foreach (var c in _conns.Values.ToList())
            {
                if (c.Closed) continue;
                string reason = PollConn(c);
                if (reason != null) { _toClose.Add(c.Id); _closeReasons.Add(reason); }
            }
            for (int i = 0; i < _toClose.Count; i++) CloseConn(_toClose[i], _closeReasons[i], notify: true);
        }

        private void AcceptPending()
        {
            for (int i = 0; i < 4; i++)
            {
                Socket s;
                try
                {
                    if (!_listener.Poll(0, SelectMode.SelectRead)) return;
                    s = _listener.Accept();
                }
                catch (SocketException) { return; }
                s.Blocking = false;
                s.NoDelay = true;
                var c = new Conn { Id = _nextId++, Socket = s, TcpConnected = true, StartedAt = Now };
                _conns[c.Id] = c;
                SendMagic(c);
            }
        }

        /// <summary>返回 null 表示连接正常，否则返回断开原因。</summary>
        private string PollConn(Conn c)
        {
            var s = c.Socket;
            try
            {
                if (!c.TcpConnected)
                {
                    if (s.Poll(0, SelectMode.SelectError)) return "ConnectionFailed";
                    if (s.Poll(0, SelectMode.SelectWrite)) { c.TcpConnected = true; SendMagic(c); }
                    else if (Now - c.StartedAt > ConnectTimeoutSeconds) return "Timeout";
                    else return null;
                }
                if (!c.MagicReceived && Now - c.StartedAt > HandshakeTimeoutSeconds) return "HandshakeTimeout";

                string flushErr = Flush(c);
                if (flushErr != null) return flushErr;

                // 收数据
                while (true)
                {
                    if (c.RxLen == c.Rx.Length) Array.Resize(ref c.Rx, c.Rx.Length * 2);
                    int n = s.Receive(c.Rx, c.RxLen, c.Rx.Length - c.RxLen, SocketFlags.None, out SocketError err);
                    if (err == SocketError.WouldBlock) break;
                    if (err != SocketError.Success) return err.ToString();
                    if (n == 0) return "RemoteConnectionClose";
                    c.RxLen += n;
                    string parseErr = ParseFrames(c);
                    if (parseErr != null) return parseErr;
                    if (c.Closed) return null;
                }
                return null;
            }
            catch (ObjectDisposedException) { return "Disposed"; }
            catch (SocketException e) { return e.SocketErrorCode.ToString(); }
        }

        private string ParseFrames(Conn c)
        {
            int pos = 0;
            if (!c.MagicReceived)
            {
                if (c.RxLen < 4) return null;
                for (int i = 0; i < 4; i++)
                    if (c.Rx[i] != Protocol.StreamMagic[i])
                        return i < 3 ? "NotACoopClient" : "ProtocolMismatch";
                c.MagicReceived = true;
                pos = 4;
                PeerConnected?.Invoke(c.Id);
                if (c.Closed) return null;
            }
            while (c.RxLen - pos >= 4)
            {
                int len = c.Rx[pos] | (c.Rx[pos + 1] << 8) | (c.Rx[pos + 2] << 16) | (c.Rx[pos + 3] << 24);
                if (len < 0 || len > MaxFrame) return "FrameTooLarge";
                if (c.RxLen - pos - 4 < len) break;
                DataReceived?.Invoke(c.Id, c.Rx, pos + 4, len);
                if (c.Closed) return null;
                pos += 4 + len;
            }
            if (pos > 0)
            {
                Buffer.BlockCopy(c.Rx, pos, c.Rx, 0, c.RxLen - pos);
                c.RxLen -= pos;
            }
            return null;
        }

        private void SendMagic(Conn c)
        {
            if (c.MagicSent) return;
            c.MagicSent = true;
            Append(c, Protocol.StreamMagic, 0, 4);
            Flush(c);
        }

        private static void Append(Conn c, byte[] data, int offset, int count)
        {
            if (c.TxLen + count > c.Tx.Length)
            {
                int size = c.Tx.Length;
                while (size < c.TxLen + count) size *= 2;
                Array.Resize(ref c.Tx, size);
            }
            Buffer.BlockCopy(data, offset, c.Tx, c.TxLen, count);
            c.TxLen += count;
        }

        private static string Flush(Conn c)
        {
            if (!c.TcpConnected || c.TxLen == 0) return null;
            int sent = 0;
            while (sent < c.TxLen)
            {
                int n = c.Socket.Send(c.Tx, sent, c.TxLen - sent, SocketFlags.None, out SocketError err);
                if (err == SocketError.WouldBlock) break;
                if (err != SocketError.Success) return err.ToString();
                sent += n;
            }
            if (sent > 0)
            {
                Buffer.BlockCopy(c.Tx, sent, c.Tx, 0, c.TxLen - sent);
                c.TxLen -= sent;
            }
            return null;
        }

        private readonly byte[] _header = new byte[4];

        public void Send(int peerId, byte[] data, int offset, int length, Delivery delivery)
        {
            if (!_conns.TryGetValue(peerId, out var c) || c.Closed || !c.MagicReceived) return;
            _header[0] = (byte)length;
            _header[1] = (byte)(length >> 8);
            _header[2] = (byte)(length >> 16);
            _header[3] = (byte)(length >> 24);
            Append(c, _header, 0, 4);
            Append(c, data, offset, length);
            string err;
            try { err = Flush(c); }
            catch (Exception e) { err = e.Message; }
            if (err != null) CloseConn(peerId, err, notify: true);
        }

        public void DisconnectPeer(int peerId) => CloseConn(peerId, "LocalDisconnect", notify: true);

        private void CloseConn(int peerId, string reason, bool notify)
        {
            if (!_conns.TryGetValue(peerId, out var c) || c.Closed) return;
            c.Closed = true;
            bool wasPeer = c.MagicReceived;
            try { Flush(c); } catch { }
            try { c.Socket.Shutdown(SocketShutdown.Both); } catch { }
            try { c.Socket.Close(); } catch { }
            _conns.Remove(peerId);
            // 客机：没连上也要通知（连接失败）；主机：只通知已经连上的
            if (notify && (wasPeer || !_isServer)) PeerDisconnected?.Invoke(_isServer ? peerId : -1, reason);
        }

        public int GetPing(int peerId) => -1;

        // 本机直连只给自动测试用，没有按收包时间判断的超时
        public void SendBusy(int peerId, int seconds) { }

        public void Shutdown()
        {
            foreach (int id in _conns.Keys.ToList()) CloseConn(id, "Shutdown", notify: false);
            try { _listener?.Close(); } catch { }
            _listener = null;
            _active = false;
        }
    }
}
#endif
