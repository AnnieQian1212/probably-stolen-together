using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Steamworks;

// 给创意工坊物品设标签。要先开着 Steam 客户端并且在线。
//   WorkshopTags.exe --check            只连一下 Steam，看能不能用，什么都不改
//   WorkshopTags.exe                    设成默认标签：Mod, Gameplay, Multiplayer, Co-op
//   WorkshopTags.exe Mod Gameplay ...   设成指定的标签（会替换掉原来所有的标签）
internal static class Program
{
    private const uint AppId = 4348910;                    // Probably Stolen
    private const ulong ItemId = 3847093040;               // Probably Stolen Together
    private static readonly string[] DefaultTags = { "Mod", "Gameplay", "Multiplayer", "Co-op" };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        bool checkOnly = args.Contains("--check");
        var tags = args.Where(a => !a.StartsWith("--")).ToList();
        if (tags.Count == 0) tags = DefaultTags.ToList();

        // 不从游戏里启动时，Steam 靠这个知道是哪个游戏
        Environment.SetEnvironmentVariable("SteamAppId", AppId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", AppId.ToString());

        var init = SteamAPI.InitEx(out string err);
        if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            Console.WriteLine("连不上 Steam：" + init + " " + err);
            Console.WriteLine("请先打开 Steam 客户端并登录，再运行一次。");
            return 1;
        }
        try
        {
            bool online = SteamUser.BLoggedOn();
            Console.WriteLine("Steam 已连接，" + (online ? "在线" : "离线（请先让 Steam 上线）"));
            if (checkOnly) return online ? 0 : 1;
            if (!online) return 1;

            Console.WriteLine($"物品 {ItemId}，设置标签：{string.Join(", ", tags)}");
            var handle = SteamUGC.StartItemUpdate(new AppId_t(AppId), new PublishedFileId_t(ItemId));
            if (!SteamUGC.SetItemTags(handle, tags, false))
            {
                Console.WriteLine("设置标签失败（标签太长或太多？每个最多 255 个字符）。");
                return 1;
            }

            bool done = false;
            SubmitItemUpdateResult_t result = default;
            bool ioFailure = false;
            var callResult = CallResult<SubmitItemUpdateResult_t>.Create((r, fail) => { result = r; ioFailure = fail; done = true; });
            callResult.Set(SteamUGC.SubmitItemUpdate(handle, null));   // 不写更新说明，只改标签

            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!done && DateTime.UtcNow < deadline)
            {
                SteamAPI.RunCallbacks();
                Thread.Sleep(100);
            }

            if (!done) { Console.WriteLine("60 秒内 Steam 没有回应，请稍后到物品页面看标签有没有变。"); return 1; }
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                Console.WriteLine("失败：" + (ioFailure ? "网络错误" : result.m_eResult.ToString()));
                if (result.m_bUserNeedsToAcceptWorkshopLegalAgreement)
                    Console.WriteLine("需要先在 Steam 网站上同意创意工坊协议。");
                return 1;
            }
            Console.WriteLine("完成，标签已更新。物品页面：https://steamcommunity.com/sharedfiles/filedetails/?id=" + ItemId);
            return 0;
        }
        finally
        {
            SteamAPI.Shutdown();
        }
    }
}
