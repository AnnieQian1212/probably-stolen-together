using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether.Debugging
{
    /// <summary>
    /// 每 5 秒比较一次关键状态（金钱、天数和阶段、所有物品的位置、当前顾客）。
    /// 主机发自己的校验值，客机收到后马上算自己的来比。连续两次不一致（排除正在传输中的变化），两边都导出完整状态。
    /// </summary>
    internal static class Checksums
    {
        private const float Interval = 5f;
        private static float _next;
        private static int _seq;
        private static int _streak;

        public static void Init()
        {
            CoopSession.On(MsgType.Checksum, m => ClientCompare((ChecksumMsg)m));
            CoopSession.Connected += () => _streak = 0;
        }

        public static void Update()
        {
            if (!CoopWorld.HostActive || Snapshot.ClientLoading) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Interval;
            var c = Compute();
            c.Seq = ++_seq;
            CoopSession.Send(c, Delivery.Reliable);
        }

        public static ChecksumMsg Compute()
        {
            var s = PlayerStore.Instance;
            var c = new ChecksumMsg();
            c.Money = ItemSync.Fnv(ItemSync.Fnv(2166136261, s.playerCash), s.commissaryData != null ? s.commissaryData.redeemedCredit : 0);
            c.Phase = ItemSync.Fnv(ItemSync.Fnv(2166136261, (int)s.storeState), StoreStation.Instance.dayCounter);
            c.Items = ItemSync.WorldItemsHash();
            var cur = s.currentClientInstance?.GetClientBlueprint();
            c.Customer = ItemSync.Fnv(2166136261, cur != null ? cur.identifier : "");
            return c;
        }

        private static void ClientCompare(ChecksumMsg host)
        {
            if (!CoopWorld.ClientActive) return;
            // 物品还在同步途中（例如刚关店、主机刚清掉一批东西）时比较没有意义，跳过这一次，不计入"连续不一致"
            if (!ItemSync.ClientSettled) return;
            var mine = Compute();
            bool money = mine.Money == host.Money, phase = mine.Phase == host.Phase, items = mine.Items == host.Items, customer = mine.Customer == host.Customer;
            if (money && phase && items && customer) { _streak = 0; return; }
            _streak++;
            CoopLog.Warn($"校验值不一致 #{host.Seq}（连续 {_streak} 次）：金钱 {(money ? "一致" : "不同")}，阶段 {(phase ? "一致" : "不同")}，物品 {(items ? "一致" : "不同")}，顾客 {(customer ? "一致" : "不同")}");
            if (_streak == 2)
            {
                StateDump.Write("mismatch");
                CoopWorld.SendEvent(EventKind.ChecksumMismatch);
            }
        }

        public static void OnRemoteMismatch()
        {
            if (CoopSession.IsHost) StateDump.Write("mismatch");
        }
    }
}
