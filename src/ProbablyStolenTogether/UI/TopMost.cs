using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 让本 mod 的弹窗（投票、掉线）永远在最上面，盖住机器、储物箱这些物品窗口。
    ///
    /// 屏幕不是 16:9 时（例如 Mac 上 16:10），游戏把所有可拖动的物品窗口挪到"Dock"层，由另一台更靠前的摄像机画，
    /// 不管画布的排序数字多大，都会盖住普通的覆盖层（用户 2026-11-27：回复提议时搅拌机窗口在提议上面）。
    /// 游戏自己的弹窗（提示框、技能面板）也是这么处理的：挂到 Dock 层下面，按两个画布的缩放比例调大小（CustomUIManager.FollowDock）。
    /// 这里照着做，再给窗口加一个单独排序的子画布，排在 Dock 层里所有东西上面。
    /// </summary>
    internal static class TopMost
    {
        public const int VoteOrder = 32000;
        public const int PageOrder = 31000;
        private static readonly List<CustomUIWindow> Tracked = new List<CustomUIWindow>();
        private static bool _subscribed;

        public static void Apply(CustomUIWindow window, int sortingOrder = VoteOrder)
        {
            if (window == null || window.root == null) return;
            try
            {
                var go = window.root;
                var canvas = go.GetComponent<Canvas>() ?? go.AddComponent<Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingOrder = sortingOrder;
                if (go.GetComponent<GraphicRaycaster>() == null) go.AddComponent<GraphicRaycaster>();
                Dock(window);
                Tracked.RemoveAll(w => w == null || !w.IsAlive);
                if (!Tracked.Contains(window)) Tracked.Add(window);
                if (!_subscribed)
                {
                    _subscribed = true;
                    LetterboxManager.LayoutChanged += OnLayoutChanged;
                }
            }
            catch (Exception e) { CoopLog.Warn("把弹窗放到最上面出错: " + e.Message); }
        }

        private static void OnLayoutChanged()
        {
            Tracked.RemoveAll(w => w == null || !w.IsAlive);
            foreach (var w in Tracked)
            {
                try { Dock(w); } catch { }
            }
        }

        /// <summary>和 CustomUIManager.FollowDock 一样：有 Dock 层就挂过去并按缩放比例调大小，没有就放回覆盖层。</summary>
        private static void Dock(CustomUIWindow window)
        {
            var ui = CustomUIManager.Instance;
            if (ui == null || window.root == null) return;
            var overlayRoot = ui.GetLayerRoot(CustomUIManager.LAYER_OVERLAY);
            var overlayCanvas = overlayRoot != null ? overlayRoot.GetComponentInParent<Canvas>() : null;
            var dockCanvas = LetterboxManager.DockCanvas;
            var dockRoot = LetterboxManager.DockRoot;
            bool dock = dockCanvas != null && dockRoot != null && dockCanvas.scaleFactor > 0f;
            var t = window.root.transform;
            var parent = dock ? (Transform)dockRoot : overlayRoot;
            if (parent == null) return;
            if (t.parent != parent) t.SetParent(parent, worldPositionStays: false);
            float overlayScale = overlayCanvas != null ? overlayCanvas.rootCanvas.scaleFactor : 1f;
            t.localScale = dock ? Vector3.one * (overlayScale / dockCanvas.scaleFactor) : Vector3.one;
            var p = t.localPosition;
            p.z = 0f;
            t.localPosition = p;
            t.SetAsLastSibling();
        }
    }
}
