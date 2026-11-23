using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProbablyStolenTogether.UI
{
    /// <summary>通用的"从几个选项里选一个"窗口（游戏自带的 CustomUI 样式）。目前用于客机选背包。</summary>
    internal static class ChoiceWindow
    {
        private const string WindowId = "probably_stolen_together:choice";
        private static CustomUIWindow _window;

        public static void Show(string title, List<string> ids, List<string> labels, Action<string> onPick)
        {
            var ui = CustomUIManager.Instance;
            if (ui == null) return;
            bool inStore = StoreUIManager.Instance != null;
            var b = ui.CreateWindow(WindowId, title, inStore ? "meta" : "menu", ui.optionUIPrefab).SetCloseOnEscape(false);
            b.AddHeader(title);
            b.AddLabel(L.T("choice_first_wins"));
            b.AddSpace(6f);
            b.BeginScrollFlexible(160f);
            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                string label = i < labels.Count ? labels[i] : id;
                b.AddButton(label, () => { Close(); onPick?.Invoke(id); });
            }
            b.End();
            _window = b.Show();
        }

        public static void Close()
        {
            if (_window != null && _window.IsAlive) _window.Close();
            _window = null;
        }
    }
}
