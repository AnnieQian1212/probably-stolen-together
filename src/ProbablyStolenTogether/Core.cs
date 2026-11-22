using MelonLoader;
using ProbablyStolenTogether;

[assembly: MelonInfo(typeof(Core), ModInfo.Name, ModInfo.Version, ModInfo.Author)]
[assembly: MelonGame(ModInfo.GameDeveloper, ModInfo.GameName)]

namespace ProbablyStolenTogether
{
    public class Core : MelonMod
    {
        public override void OnInitializeMelon()
        {
            CoopLog.Init(LoggerInstance);
            CoopLog.Info($"{ModInfo.Name} v{ModInfo.Version} 已加载（Unity {UnityEngine.Application.unityVersion}，游戏版本 {UnityEngine.Application.version}）");
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            CoopLog.Info($"场景已初始化: {sceneName} ({buildIndex})");
            Diagnostics.OnSceneInitialized(sceneName);
        }
    }
}
