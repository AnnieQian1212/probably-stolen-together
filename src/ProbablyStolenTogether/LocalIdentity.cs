using System;
using Steamworks;

namespace ProbablyStolenTogether
{
    /// <summary>本机玩家的名字和 SteamID。名字用 Steam 昵称，Steam 不可用时用系统用户名。</summary>
    internal static class LocalIdentity
    {
        private static string _name;
        private static ulong _steamId;

        public static string Name
        {
            get { Refresh(); return _name; }
        }

        public static ulong SteamId
        {
            get { Refresh(); return _steamId; }
        }

        private static void Refresh()
        {
            if (_name != null && _steamId != 0) return;
            try
            {
                if (SteamManager.Initialized)
                {
                    _name = SteamFriends.GetPersonaName();
                    _steamId = SteamUser.GetSteamID().m_SteamID;
                    return;
                }
            }
            catch (Exception e)
            {
                CoopLog.Warn("读取 Steam 昵称失败: " + e.Message);
            }
            if (_name == null) _name = Environment.UserName;
        }
    }
}
