using System;

namespace ProbablyStolenTogether.Net
{
    public enum Delivery : byte
    {
        /// <summary>可靠、有序。游戏状态、请求、握手都用它。</summary>
        Reliable,
        /// <summary>不可靠、只保留最新（sequenced）。光标这类高频数据用它。</summary>
        Unreliable,
    }

    /// <summary>
    /// 网络层接口。实现：SteamP2PTransport（Steam 房间）；开发版另有 TcpTransport（本机 IP 直连，只给自动测试用）。
    /// 所有事件都在主线程的 <see cref="Poll"/> 里触发。
    /// </summary>
    public interface ITransport
    {
        string Name { get; }
        bool IsActive { get; }

        event Action<int> PeerConnected;
        /// <summary>peerId，原因。客机连接失败也走这里（peerId = -1）。</summary>
        event Action<int, string> PeerDisconnected;
        event Action<int, byte[], int, int> DataReceived;

        void Poll();
        void Send(int peerId, byte[] data, int offset, int length, Delivery delivery);
        void DisconnectPeer(int peerId);
        void Shutdown();

        /// <summary>到这个 peer 的往返延迟（毫秒），未知时返回 -1。</summary>
        int GetPing(int peerId);

        /// <summary>告诉对方：我接下来最多 seconds 秒可能收发不了包（主线程要卡住），别按超时断开。</summary>
        void SendBusy(int peerId, int seconds);
    }
}
