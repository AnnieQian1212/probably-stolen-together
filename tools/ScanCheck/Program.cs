using System;
using System.IO;
using System.Linq;

// 用游戏的 ModScanner 扫描本 mod，列出它会认定的权限和每一处发现。
// 声明之外的权限、被拒绝的用法（HardFlags）、将来会拒绝的用法（Pending）都算失败。
internal static class Program
{
    private static readonly string[] Declared = { "network", "steam" };

    private static int Main(string[] args)
    {
        string root = FindRepoRoot();
        string dll = args.Length > 0 ? args[0] : Path.Combine(root, "src", "ProbablyStolenTogether", "bin", "Debug", "netstandard2.1", "ProbablyStolenTogether.dll");
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("扫描: " + dll);

        // 游戏启动时 ModLoader 会把 Managed 目录里的 dll 名记为"游戏自带的程序集"，引用它们不算违规；这里照做一遍
        string managed = Path.GetDirectoryName(typeof(ModScanner).Assembly.Location);
        var names = (System.Collections.Generic.HashSet<string>)typeof(ModLoader)
            .GetField("gameAssemblyNames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .GetValue(null);
        foreach (var f in System.IO.Directory.GetFiles(GameManagedDir(root), "*.dll", SearchOption.AllDirectories))
            names.Add(Path.GetFileNameWithoutExtension(f));

        ModScanResult r;
        try { r = ModScanner.Scan(new[] { dll }, null, Path.GetDirectoryName(dll), true); }
        catch (Exception e) { Console.WriteLine("扫描器出错: " + e); return 2; }

        if (!string.IsNullOrEmpty(r.Error)) Console.WriteLine("扫描器报错: " + r.Error);
        Console.WriteLine($"扫描了 {r.MethodsScanned} 个方法");
        Console.WriteLine("认定的权限: " + string.Join(", ", r.Capabilities.OrderBy(c => c)));

        bool bad = false;
        foreach (var c in r.Capabilities.Where(c => !Declared.Contains(c)))
        {
            bad = true;
            Console.WriteLine($"  [错] 用到了没声明的权限 {c}:");
            foreach (var f in r.Findings.Where(f => f.Kind == c)) Console.WriteLine($"      {f.Location} -> {f.Target}");
        }
        foreach (var f in r.HardFlags) { bad = true; Console.WriteLine($"  [错] 会被直接拒绝 {f.Kind}: {f.Location} -> {f.Target}"); }
        foreach (var f in r.Pending) { bad = true; Console.WriteLine($"  [错] 新规则下会被拒绝 {f.Kind}: {f.Location} -> {f.Target}"); }
        if (r.Refused) { bad = true; Console.WriteLine("  [错] 扫描结果：拒绝加载"); }

        Console.WriteLine(bad ? "扫描不通过" : "扫描通过");
        return bad ? 1 : 0;
    }

    private static string GameManagedDir(string root)
    {
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(root, "Directory.Build.props.user"));
        var gameDir = doc.Descendants().First(e => e.Name.LocalName == "GameDir").Value.Trim();
        return Path.Combine(gameDir, "Probably Stolen_Data", "Managed");
    }

    private static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props.user"))) d = d.Parent;
        return d?.FullName ?? System.IO.Directory.GetCurrentDirectory();
    }
}
