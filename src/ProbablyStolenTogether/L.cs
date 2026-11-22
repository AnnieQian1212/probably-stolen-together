using System;

namespace ProbablyStolenTogether
{
    /// <summary>mod 自己的界面文字：跟随游戏当前语言，中文环境显示中文，其他显示英文。</summary>
    internal static class L
    {
        private static float _nextCheck;
        private static bool _zh;

        public static bool IsChinese
        {
            get
            {
                float now = UnityEngine.Time.unscaledTime;
                if (now >= _nextCheck)
                {
                    _nextCheck = now + 1f;
                    try
                    {
                        string code = LocHelper.GetCurrentLocaleCode() ?? "";
                        _zh = code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    }
                    catch
                    {
                        _zh = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh");
                    }
                }
                return _zh;
            }
        }

        public static string T(string zh, string en) => IsChinese ? zh : en;
    }
}
