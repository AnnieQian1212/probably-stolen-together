using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProbablyStolenTogether
{
    /// <summary>
    /// mod 自己的界面文字。文字放在 mod 文件夹的 Localization\zh.csv、en.csv 里（游戏的 mod 加载器启动时读进内存），
    /// 这里按当前语言查表。为了避免每次调用 ModHelper.GetLocalized 都复制一遍 mod 列表，
    /// 本 mod 的文字表只在语言变化时取一次并缓存。找不到的键退回英文，再找不到就显示键名并警告一次。
    /// </summary>
    internal static class L
    {
        private static float _nextCheck;
        private static string _code;
        private static bool _zh;
        private static Dictionary<string, string> _table;
        private static Dictionary<string, string> _fallback;
        private static readonly HashSet<string> Warned = new HashSet<string>();

        public static bool IsChinese
        {
            get { Refresh(); return _zh; }
        }

        public static string T(string key)
        {
            Refresh();
            if (_table != null && _table.TryGetValue(key, out var s)) return s;
            if (_fallback != null && _fallback.TryGetValue(key, out s)) return s;
            if (Warned.Add(key)) CoopLog.Warn($"找不到文字键 '{key}'（语言 {_code}），请检查 Localization 文件夹里的 csv");
            return key;
        }

        public static string T(string key, params object[] args)
        {
            string fmt = T(key);
            if (args == null || args.Length == 0) return fmt;
            try { return string.Format(fmt, args); }
            catch (FormatException)
            {
                if (Warned.Add("format:" + key)) CoopLog.Warn($"文字键 '{key}' 的占位符写错了：{fmt}");
                return fmt;
            }
        }

        /// <summary>每秒最多检查一次当前语言；文字表还没加载好时（mod 刚初始化）会一直重试。</summary>
        private static void Refresh()
        {
            float now = Time.unscaledTime;
            bool loaded = _table != null && _table.Count > 0;
            if (loaded && now < _nextCheck) return;
            _nextCheck = now + 1f;

            string code;
            try { code = LocHelper.GetCurrentLocaleCode(); }
            catch { code = null; }
            if (string.IsNullOrEmpty(code)) code = "en";
            if (loaded && code == _code) return;

            _code = code;
            _zh = code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

            Dictionary<string, Dictionary<string, string>> all = null;
            try
            {
                var mod = ModLoader.Mods.Find(m => m.Manifest != null && m.Manifest.ID == ModInfo.Id);
                all = mod?.Localization;
            }
            catch { }
            if (all == null || all.Count == 0)
            {
                _table = _fallback = null;
                return;
            }
            _fallback = all.TryGetValue("en", out var en) ? en : null;
            _table = Pick(all, code) ?? _fallback;
        }

        /// <summary>先找完全相同的语言代码，再找同一语言（zh-Hans → zh），最后退回英文。</summary>
        private static Dictionary<string, string> Pick(Dictionary<string, Dictionary<string, string>> all, string code)
        {
            if (all.TryGetValue(code, out var exact)) return exact;
            int dash = code.IndexOfAny(new[] { '-', '_' });
            string lang = dash > 0 ? code.Substring(0, dash) : code;
            if (all.TryGetValue(lang, out var byLang)) return byLang;
            foreach (var kv in all)
                if (kv.Key.StartsWith(lang, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return null;
        }
    }
}
