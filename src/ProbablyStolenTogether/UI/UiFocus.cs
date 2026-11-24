using UnityEngine.EventSystems;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 弹出投票、掉线这类窗口后，不让任何按钮处于"选中"状态：
    /// 否则玩家按空格（游戏里用来推进对话）或回车时，会在没看到窗口的情况下点到默认选中的"同意"。
    /// </summary>
    internal static class UiFocus
    {
        public static void ClearSelection()
        {
            try { EventSystem.current?.SetSelectedGameObject(null); } catch { }
        }
    }
}
