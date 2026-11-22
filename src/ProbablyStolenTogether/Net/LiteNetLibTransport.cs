using System;
using System.Collections.Generic;
using LiteNetLib;

namespace ProbablyStolenTogether.Net
{
    /// <summary>IP 直连实现。主机监听 UDP 端口（默认 7777），客机直接连接。</summary>
    public sealed class LiteNetLibTransport : ITransport
    {
        private readonly EventBasedNetListener _listener = new EventBasedNetListener();
        private readonly NetManager _net;
        private readonly Dictionary<int, NetPeer> _peers = new Dictionary<int, NetPeer>();
        private bool _isServer;

        public string Name => "LiteNetLib";
        public bool IsActive => _net.IsRunning;

        public event Action<int> PeerConnected;
        public event Action<int, string> PeerDisconnected;
        public event Action<int, byte[], int, int> DataReceived;

        public LiteNetLibTransport()
        {
            _net = new NetManager(_listener)
            {
                AutoRecycle = true,
                DisconnectTimeout = 10000,
                UnconnectedMessagesEnabled = false,
            };

            _listener.ConnectionRequestEvent += request =>
            {
                // 传输层最多接 3 个连接：多出来的那个由会话层回一条"房间已满"再断开
                if (_isServer && _net.ConnectedPeersCount < 3)
                    request.AcceptIfKey(Protocol.ConnectKey);
                else
                    request.Reject();
            };
            _listener.PeerConnectedEvent += peer =>
            {
                _peers[peer.Id] = peer;
                PeerConnected?.Invoke(peer.Id);
            };
            _listener.PeerDisconnectedEvent += (peer, info) =>
            {
                _peers.Remove(peer.Id);
                PeerDisconnected?.Invoke(_isServer ? peer.Id : -1, info.Reason.ToString());
            };
            _listener.NetworkReceiveEvent += (peer, reader, channel, method) =>
            {
                byte[] bytes = reader.GetRemainingBytes();
                DataReceived?.Invoke(peer.Id, bytes, 0, bytes.Length);
            };
            _listener.NetworkErrorEvent += (endPoint, error) =>
                CoopLog.Warn($"LiteNetLib 网络错误 {endPoint}: {error}");
        }

        public bool StartHost(int port)
        {
            _isServer = true;
            bool ok = _net.Start(port);
            if (!ok) CoopLog.Error($"无法监听 UDP 端口 {port}（可能被占用）");
            return ok;
        }

        public bool Connect(string address, int port)
        {
            _isServer = false;
            if (!_net.Start())
            {
                CoopLog.Error("LiteNetLib 启动失败");
                return false;
            }
            _net.Connect(address, port, Protocol.ConnectKey);
            return true;
        }

        public void Poll() => _net.PollEvents();

        public void Send(int peerId, byte[] data, int offset, int length, Delivery delivery)
        {
            if (!_peers.TryGetValue(peerId, out var peer)) return;
            var method = delivery == Delivery.Reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Sequenced;
            peer.Send(data, offset, length, method);
        }

        public void DisconnectPeer(int peerId)
        {
            if (_peers.TryGetValue(peerId, out var peer)) peer.Disconnect();
        }

        public int GetPing(int peerId) => _peers.TryGetValue(peerId, out var peer) ? peer.Ping * 2 : -1;

        public void Shutdown()
        {
            if (_net.IsRunning) _net.Stop(true);
            _peers.Clear();
        }
    }
}
