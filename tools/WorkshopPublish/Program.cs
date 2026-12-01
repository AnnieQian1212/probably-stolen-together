using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Steamworks;

// 一步发布到创意工坊。要先开着 Steam 客户端并且在线（不用输密码）。
//   WorkshopPublish.exe              按 workshop\probably_stolen_together.vdf 上传模组文件、封面、更新说明、可见性，同时设标签
//   WorkshopPublish.exe --tags-only  只改标签（不上传文件）
//   WorkshopPublish.exe --check      只连一下 Steam，看能不能用，什么都不改
//   加 --yes 跳过"确认开始上传"
internal static class Program
{
    private static readonly string[] Tags = { "Mod", "Gameplay", "Multiplayer", "Co-op" };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        bool checkOnly = args.Contains("--check");
        bool tagsOnly = args.Contains("--tags-only");
        bool yes = args.Contains("--yes");

        string vdfPath = FindVdf();
        if (vdfPath == null) { Console.WriteLine("找不到 workshop\\probably_stolen_together.vdf（要在仓库里运行这个工具）"); return Pause(1); }
        var vdf = ReadVdf(vdfPath);
        if (!uint.TryParse(Get(vdf, "appid"), out uint appId) || !ulong.TryParse(Get(vdf, "publishedfileid"), out ulong itemId) || itemId == 0)
        {
            Console.WriteLine("上传配置里没有物品编号（publishedfileid）。第一次创建物品请用 steamcmd。");
            return Pause(1);
        }
        string content = Get(vdf, "contentfolder");
        string preview = Get(vdf, "previewfile");
        string note = Get(vdf, "changenote");
        string visibility = Get(vdf, "visibility");

        if (!checkOnly && !tagsOnly)
        {
            string manifest = Path.Combine(content ?? "", "manifest.xml");
            if (!File.Exists(manifest)) { Console.WriteLine("模组文件夹里没有 manifest.xml：" + content); return Pause(1); }
            var ver = Regex.Match(File.ReadAllText(manifest), "<ModVersion>([^<]*)</ModVersion>");
            Console.WriteLine($"物品：{itemId}");
            Console.WriteLine($"模组文件夹：{content}（版本 {(ver.Success ? ver.Groups[1].Value : "?")}）");
            Console.WriteLine($"封面：{(File.Exists(preview) ? preview : "（没有，不改封面）")}");
            Console.WriteLine($"更新说明：{note}");
            Console.WriteLine($"可见性：{VisibilityName(visibility)}");
            Console.WriteLine($"标签：{string.Join(", ", Tags)}");
            if (!yes)
            {
                Console.Write("确认开始上传？输入 y 回车：");
                if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("没有上传。"); return Pause(0); }
            }
        }

        // 不从游戏里启动时，Steam 靠这个知道是哪个游戏
        Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());
        var init = SteamAPI.InitEx(out string err);
        if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            Console.WriteLine("连不上 Steam：" + init + " " + err);
            Console.WriteLine("请先打开 Steam 客户端并登录，再运行一次。");
            return Pause(1);
        }
        try
        {
            bool online = SteamUser.BLoggedOn();
            Console.WriteLine("Steam 已连接，" + (online ? "在线" : "离线（请先让 Steam 上线）"));
            if (checkOnly) return online ? 0 : 1;
            if (!online) return Pause(1);

            var handle = SteamUGC.StartItemUpdate(new AppId_t(appId), new PublishedFileId_t(itemId));
            if (!SteamUGC.SetItemTags(handle, Tags.ToList(), false)) { Console.WriteLine("设置标签失败。"); return Pause(1); }
            if (!tagsOnly)
            {
                if (!SteamUGC.SetItemContent(handle, content)) { Console.WriteLine("设置模组文件夹失败：" + content); return Pause(1); }
                if (File.Exists(preview) && !SteamUGC.SetItemPreview(handle, preview)) { Console.WriteLine("设置封面失败：" + preview); return Pause(1); }
                if (TryVisibility(visibility, out var vis)) SteamUGC.SetItemVisibility(handle, vis);
            }

            bool done = false, ioFailure = false;
            SubmitItemUpdateResult_t result = default;
            var callResult = CallResult<SubmitItemUpdateResult_t>.Create((r, fail) => { result = r; ioFailure = fail; done = true; });
            callResult.Set(SteamUGC.SubmitItemUpdate(handle, tagsOnly ? null : note));

            var deadline = DateTime.UtcNow.AddMinutes(10);
            EItemUpdateStatus last = EItemUpdateStatus.k_EItemUpdateStatusInvalid;
            while (!done && DateTime.UtcNow < deadline)
            {
                SteamAPI.RunCallbacks();
                var st = SteamUGC.GetItemUpdateProgress(handle, out ulong got, out ulong total);
                if (st != last && st != EItemUpdateStatus.k_EItemUpdateStatusInvalid)
                {
                    last = st;
                    Console.WriteLine(StatusName(st) + (total > 0 ? $"（{got / 1024} / {total / 1024} KB）" : ""));
                }
                Thread.Sleep(200);
            }

            if (!done) { Console.WriteLine("10 分钟内 Steam 没有回应，请稍后到物品页面看有没有更新。"); return Pause(1); }
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                Console.WriteLine("失败：" + (ioFailure ? "网络错误" : result.m_eResult.ToString()));
                if (result.m_bUserNeedsToAcceptWorkshopLegalAgreement) Console.WriteLine("需要先在 Steam 网站上同意创意工坊协议。");
                return Pause(1);
            }
            Console.WriteLine(tagsOnly ? "完成，标签已更新。" : "完成，已上传（等开发者审核通过后别人才会收到这一版）。");
            Console.WriteLine("物品页面：https://steamcommunity.com/sharedfiles/filedetails/?id=" + itemId);
            return Pause(0);
        }
        finally
        {
            SteamAPI.Shutdown();
        }
    }

    /// <summary>双击运行时窗口不要一闪就关。</summary>
    private static int Pause(int code)
    {
        if (!Console.IsInputRedirected)
        {
            Console.WriteLine("按回车关闭。");
            try { Console.ReadLine(); } catch { }
        }
        return code;
    }

    private static string FindVdf()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                string p = Path.Combine(dir.FullName, "workshop", "probably_stolen_together.vdf");
                if (File.Exists(p)) return p;
                dir = dir.Parent;
            }
        }
        return null;
    }

    /// <summary>读 steamcmd 用的那种 vdf："键"  "值"，值里的 \\ 是一个反斜杠。</summary>
    private static Dictionary<string, string> ReadVdf(string path)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(File.ReadAllText(path), "\"([^\"]+)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
            d[m.Groups[1].Value] = m.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
        return d;
    }

    private static string Get(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";

    // steamcmd 的 visibility：0 公开，1 仅好友，2 隐藏
    private static bool TryVisibility(string v, out ERemoteStoragePublishedFileVisibility vis)
    {
        switch (v)
        {
            case "0": vis = ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic; return true;
            case "1": vis = ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityFriendsOnly; return true;
            case "2": vis = ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPrivate; return true;
        }
        vis = default;
        return false;
    }

    private static string VisibilityName(string v) => v == "0" ? "公开" : v == "1" ? "仅好友" : v == "2" ? "隐藏" : "（不改）";

    private static string StatusName(EItemUpdateStatus s)
    {
        switch (s)
        {
            case EItemUpdateStatus.k_EItemUpdateStatusPreparingConfig: return "准备中…";
            case EItemUpdateStatus.k_EItemUpdateStatusPreparingContent: return "整理模组文件…";
            case EItemUpdateStatus.k_EItemUpdateStatusUploadingContent: return "上传模组文件…";
            case EItemUpdateStatus.k_EItemUpdateStatusUploadingPreviewFile: return "上传封面…";
            case EItemUpdateStatus.k_EItemUpdateStatusCommittingChanges: return "提交…";
            default: return s.ToString();
        }
    }
}
