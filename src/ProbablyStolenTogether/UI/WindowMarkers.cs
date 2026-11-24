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
        // 物品图案实际占的框（游戏转向、翻转都做在这一层上）
        private static readonly Dictionary<GameObject, RectTransform> Shapes = new Dictionary<GameObject, RectTransform>();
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
                    Shapes.Remove(kv.Value);
                }
                else Place(kv.Value);   // 物品转了方向也要回到看起来的右上角
            }
            if (want.Count == 0) return;
            Color color = CoopSession.Remote != null ? CoopSession.Remote.Color : Color.white;
            foreach (int id in want)
            {
                if (Marks.ContainsKey(id)) continue;
                if (!(CoopWorld.FindItem(id) is GameItemElement el) || el.rectTransform == null) continue;
                RectTransform shape = null;
                try { shape = el.rotator?.rectTransform; } catch { }
                Marks[id] = Create(el.rectTransform, shape != null ? shape : el.rectTransform, color);
            }
        }

        private static GameObject Create(RectTransform parent, RectTransform shape, Color color)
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
            float size = Mathf.Clamp(Mathf.Min(shape.rect.width, shape.rect.height) * 0.22f, 5f, 12f);
            rt.sizeDelta = new Vector2(size, size);
            go.transform.SetAsLastSibling();
            Shapes[go] = shape;
            Place(go);
            return go;
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        /// <summary>
        /// 把标记放到物品"看起来的"右上角。物品横过来（转 90 度）或翻转时，物品自己的右上角不在屏幕上的右上角
        /// （用户 2026-11-23：大背包横过来时标记没在右上角），所以按物品四个角在屏幕上的位置算，标记本身保持不转、不翻。
        /// </summary>
        private static void Place(GameObject go)
        {
            var mark = (RectTransform)go.transform;
            if (!Shapes.TryGetValue(go, out var item) || item == null) item = mark.parent as RectTransform;
            if (item == null) return;
            item.GetWorldCorners(Corners);
            float maxX = Mathf.Max(Mathf.Max(Corners[0].x, Corners[1].x), Mathf.Max(Corners[2].x, Corners[3].x));
            float maxY = Mathf.Max(Mathf.Max(Corners[0].y, Corners[1].y), Mathf.Max(Corners[2].y, Corners[3].y));
            // 一个界面像素在世界坐标里有多长（往里缩 1 像素，不压在边框上）
            float unit = Vector3.Distance(Corners[0], Corners[1]) / Mathf.Max(1f, item.rect.height);

            mark.rotation = Quaternion.identity;
            mark.localScale = Vector3.one;
            var ls = mark.lossyScale;
            mark.localScale = new Vector3(ls.x < 0f ? -1f : 1f, ls.y < 0f ? -1f : 1f, 1f);
            mark.position = new Vector3(maxX - unit, maxY - unit, Corners[1].z);
        }

#if COOP_DEV
        /// <summary>自动测试用：这件物品上有没有画"对方打开着"的标记。</summary>
        public static bool DevHasMark(int itemId) => Marks.TryGetValue(itemId, out var go) && go != null;
#endif

        public static void Clear()
        {
            foreach (var go in Marks.Values) if (go != null) Object.Destroy(go);
            Marks.Clear();
            Shapes.Clear();
        }
    }
}
