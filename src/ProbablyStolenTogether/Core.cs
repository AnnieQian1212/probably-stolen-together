using MelonLoader;
using ProbablyStolenTogether;
using ProbablyStolenTogether.Debugging;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using ProbablyStolenTogether.UI;
using UnityEngine;

[assembly: MelonInfo(typeof(Core), ModInfo.Name, ModInfo.Version, ModInfo.Author)]
[assembly: MelonGame(ModInfo.GameDeveloper, ModInfo.GameName)]

namespace ProbablyStolenTogether
{
    public class Core : MelonMod
    {
        public override void OnInitializeMelon()
        {
            CoopLog.Init(LoggerInstance);
            Config.Init();
            Presence.Init();
            CursorSync.Init();
            CoopLog.Info($"{ModInfo.Name} v{ModInfo.Version} 已加载（Unity {Application.unityVersion}，游戏版本 {Application.version}，协议 {Protocol.Version}）");
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            CoopLog.Info($"场景已初始化: {sceneName} ({buildIndex})");
            Diagnostics.OnSceneInitialized(sceneName);
            MainMenuButton.OnSceneInitialized(sceneName);
        }

        public override void OnUpdate()
        {
            CoopSession.Update();
            Presence.Update();
            CursorSync.Update();
            CoopPanel.Update();
            StateDump.Update();
            if (Input.GetKeyDown(Config.PanelKey.Value)) CoopPanel.Toggle();
        }

        public override void OnGUI()
        {
            Overlay.OnGUI();
            MainMenuButton.OnGUI();
            CoopPanel.OnGUI();
        }

        public override void OnApplicationQuit()
        {
            CoopSession.Leave("quit");
        }
    }
}
