using System;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 在主菜单复制"模组"按钮，做成"联机"按钮。复制失败时退回到 IMGUI 按钮（画在左下角）。
    /// </summary>
    internal static class MainMenuButton
    {
        private static GameObject _button;
        private static bool _useFallback;
        private static bool _inMenu;

        private static bool _pending;
        private static float _deadline;
        private static int _readyFrames;

        public static void OnSceneLoaded(string sceneName)
        {
            _inMenu = sceneName == "EmporiumMenu";
            _button = null;
            _useFallback = false;
            _pending = _inMenu;
            _deadline = Time.realtimeSinceStartup + 15f;
            _readyFrames = 0;
        }

        /// <summary>每帧检查：主菜单的 Start 协程要等本地化初始化完才会把"模组"按钮激活，激活后再多等一帧再复制。</summary>
        public static void Update()
        {
            if (!_pending) return;
            var menu = MainMenuUIController.Instance;
            bool ready = menu != null && menu.moddingButton != null && menu.moddingButton.activeInHierarchy;
            if (ready) _readyFrames++;
            if (_readyFrames < 2 && Time.realtimeSinceStartup < _deadline) return;

            _pending = false;
            try { Inject(); }
            catch (Exception e)
            {
                CoopLog.Error("注入主菜单按钮失败，改用备用按钮: " + e);
                _useFallback = true;
            }
        }

        private static void Inject()
        {
            var menu = MainMenuUIController.Instance;
            var template = menu != null ? menu.moddingButton : null;
            if (template == null)
            {
                CoopLog.Warn("找不到主菜单的模组按钮，改用备用按钮");
                _useFallback = true;
                return;
            }
            LogHierarchy(template);

            var parent = template.transform.parent;
            _button = UnityEngine.Object.Instantiate(template, parent);
            _button.name = "CoopButton";
            _button.transform.SetSiblingIndex(template.transform.GetSiblingIndex() + 1);

            // 去掉本地化组件，否则它会把文字改回"模组"（按类型判断，不用反射）
            foreach (var c in _button.GetComponentsInChildren<TMPLocalizer>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in _button.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var t in _button.GetComponentsInChildren<TMP_Text>(true)) t.text = L.T("menu_button");
            foreach (var t in _button.GetComponentsInChildren<Text>(true)) t.text = L.T("menu_button");

            // 换掉点击事件：Inspector 里绑定的持久监听 RemoveAllListeners 删不掉，只能整个替换
            bool hooked = false;
            foreach (var b in _button.GetComponentsInChildren<Button>(true))
            {
                b.onClick = new Button.ButtonClickedEvent();
                b.onClick.AddListener(CoopPanel.Open);
                hooked = true;
            }
            foreach (var et in _button.GetComponentsInChildren<UnityEngine.EventSystems.EventTrigger>(true))
            {
                et.triggers.Clear();
                var entry = new UnityEngine.EventSystems.EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
                entry.callback.AddListener(_ => CoopPanel.Open());
                et.triggers.Add(entry);
                hooked = true;
            }
            if (!hooked)
            {
                CoopLog.Warn("复制出来的按钮上没有 Button/EventTrigger，改用备用按钮");
                UnityEngine.Object.Destroy(_button);
                _button = null;
                _useFallback = true;
                return;
            }

            // 父物体没有自动布局时，手动放到模组按钮下面
            if (parent.GetComponent<LayoutGroup>() == null)
            {
                var rt = _button.transform as RectTransform;
                var src = template.transform as RectTransform;
                if (rt != null && src != null)
                {
                    float h = src.rect.height * src.localScale.y;
                    rt.anchoredPosition = src.anchoredPosition + new Vector2(0, -(h + 8f));
                }
            }
            _button.SetActive(true);
            CoopLog.Info("主菜单联机按钮已添加");
        }

        /// <summary>把按钮及兄弟节点的结构写进日志，方便调整位置。</summary>
        private static void LogHierarchy(GameObject template)
        {
            var sb = new StringBuilder();
            var parent = template.transform.parent;
            // Component.ToString() 由 Unity 给出"名字 (类型)"，不需要反射
            sb.Append($"模组按钮: {template.name}，组件 [{string.Join(", ", template.GetComponents<Component>().Select(c => c.ToString()))}]");
            if (template.transform is RectTransform r) sb.Append($" pos={r.anchoredPosition} size={r.rect.size}");
            sb.Append($"\n  父节点: {parent?.name}，组件 [{string.Join(", ", parent ? parent.GetComponents<Component>().Select(c => c.ToString()) : Enumerable.Empty<string>())}]");
            if (parent != null)
                for (int i = 0; i < parent.childCount; i++)
                {
                    var ch = parent.GetChild(i);
                    sb.Append($"\n  [{i}] {ch.name} active={ch.gameObject.activeSelf}");
                    if (ch is RectTransform cr) sb.Append($" pos={cr.anchoredPosition}");
                }
            CoopLog.Info(sb.ToString());
        }

        /// <summary>备用按钮（IMGUI，左下角）。</summary>
        public static void OnGUI()
        {
            if (!_inMenu || !_useFallback || CoopPanel.IsOpen) return;
            float s = Overlay.UiScale;
            if (GUI.Button(new Rect(16 * s, Screen.height - 56 * s, 140 * s, 40 * s), L.T("menu_button")))
                CoopPanel.Open();
        }
    }
}
