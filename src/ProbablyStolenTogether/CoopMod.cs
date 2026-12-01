using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>
    /// 官方 mod 系统的入口。游戏的 ModLoader 加载 DLL 后会先对整个程序集执行 Harmony PatchAll（id = "mod.probably_stolen_together"），
    /// 再依次调用 <see cref="Init"/> 和 <see cref="OnEnable"/>。
    /// </summary>
    public sealed class CoopMod : IMod
    {
        public static ModManifest Manifest { get; private set; }
        private static GameObject _host;

        public void Init(ModManifest manifest)
        {
            Manifest = manifest;
            Config.Init();
            Presence.Init();
            CursorSync.Init();
            Snapshot.Init();
            ItemSync.Init();
            StoreFlow.Init();
            Votes.Init();
            WindowSync.Init();
            PhoneSync.Init();
            DisconnectFlow.Init();
            PlayerMirror.Init();
            Debugging.Checksums.Init();
            CoopLog.Info($"{ModInfo.Name} v{ModInfo.Version} 初始化（Unity {Application.unityVersion}，游戏 {Application.version} / {PlayerStore.VERSION}，协议 {Net.Protocol.Version}）");
        }

        public void OnEnable()
        {
            if (_host != null) return;
            _host = new GameObject("ProbablyStolenTogether");
            Object.DontDestroyOnLoad(_host);
            _host.AddComponent<CoopRunner>();
            CoopLog.Info("已启用");
        }

        public void OnDisable()
        {
            Net.CoopSession.Leave("mod disabled");
            if (_host != null) Object.Destroy(_host);
            _host = null;
            CoopLog.Info("已停用");
        }
    }
}
