using System.Collections.Generic;
using System.Linq;
using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 对方打开着的物品：在物品右上角画一个对方颜色的小方块（带黑边），挂在物品自己的界面上，物品挪到哪跟到哪。
    /// 哪些物品要画由 WindowSync.RemoteMarkedItemIds 决定（看"两边同步打开窗口"的设置）。
    /// </summary>
    internal static class WindowMarkers
    {
        private static readonly Dictionary<int, GameObject> Marks = new Dictionary<int, GameObject>();
        private static float _next;

        public static void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.2f;
            var want = new HashSet<int>(WindowSync.RemoteMarkedItemIds());

            foreach (var kv in Marks.ToList())
            {
                // 物品被重建或销毁时标记跟着没了，下面会重新画
                if (!want.Contains(kv.Key) || kv.Value == null)
                {
                    if (kv.Value != null) Object.Destroy(kv.Value);
                    Marks.Remove(kv.Key);
                }
            }
            if (want.Count == 0) return;
            Color color = CoopSession.Remote != null ? CoopSession.Remote.Color : Color.white;
            foreach (int id in want)
            {
                if (Marks.ContainsKey(id)) continue;
                if (!(CoopWorld.FindItem(id) is GameItemElement el) || el.rectTransform == null) continue;
                Marks[id] = Create(el.rectTransform, color);
            }
        }

        private static GameObject Create(RectTransform parent, Color color)
        {
            var go = new GameObject("PST_OpenMark", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = Color.black;
            outline.effectDistance = new Vector2(1f, -1f);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 1f);
            float size = Mathf.Clamp(Mathf.Min(parent.rect.width, parent.rect.height) * 0.22f, 5f, 12f);
            rt.sizeDelta = new Vector2(size, size);
            rt.anchoredPosition = new Vector2(-1f, -1f);
            go.transform.SetAsLastSibling();
            return go;
        }

#if COOP_DEV
        /// <summary>自动测试用：这件物品上有没有画"对方打开着"的标记。</summary>
        public static bool DevHasMark(int itemId) => Marks.TryGetValue(itemId, out var go) && go != null;
#endif

        public static void Clear()
        {
            foreach (var go in Marks.Values) if (go != null) Object.Destroy(go);
            Marks.Clear();
        }
    }
}
