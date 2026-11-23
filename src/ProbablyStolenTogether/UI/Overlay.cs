using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 画在最上层的联机提示（UGUI + 游戏自己的字体和配色）：对方光标和名字牌、"P2 在 xxx"提示、左上角状态条。
    /// 不挂 GraphicRaycaster，所有图形 raycastTarget = false，不会挡住鼠标。
    /// 坐标统一按 1920×1080 参考分辨率（CanvasScaler 按高度缩放）。LetterboxManager 有黑边时会把画布改成 Camera 模式，
    /// 所以光标位置用 ScreenPointToLocalPointInRectangle 换算，两种模式都对。
    /// </summary>
    internal static class Overlay
    {
        // 游戏 UI 的配色（NewGameStyle）
        private static Color PlateBg => WithAlpha(NewGameStyle.BUTTON_BG, 0.92f);
        private static Color PlateBorder => NewGameStyle.BUTTON_BORDER_COLOR;
        private static Color PlateText => NewGameStyle.START_WITH;

        public static Transform Parent;

        private static GameObject _root;
        private static Canvas _canvas;
        private static RectTransform _canvasRect;
        private static RectTransform _cursor;
        private static Image _cursorArrow;
        private static Plate _cursorName, _corner, _status, _toast;
        private static bool _fontIsChinese;
        private static string _toastText;
        private static float _toastUntil;

        /// <summary>在屏幕上方显示几秒提示（不联机时也会显示）。</summary>
        public static void Toast(string text, float seconds = 4f)
        {
            _toastText = text;
            _toastUntil = Time.unscaledTime + seconds;
        }

        /// <summary>IMGUI 备用按钮的缩放（只给 MainMenuButton 的后备方案用）。</summary>
        public static float UiScale => Mathf.Max(1f, Screen.height / 1080f);

        private sealed class Plate
        {
            public RectTransform Rect;
            public Image Bg;
            public Outline Border;
            public TextMeshProUGUI Text;
        }

        public static void Update()
        {
            bool session = CoopSession.IsActive || CoopSession.State == SessionState.Rejected || CoopSession.State == SessionState.Failed;
            bool toast = Time.unscaledTime < _toastUntil;
            if (!session && !toast)
            {
                if (_root != null) _root.SetActive(false);
                return;
            }
            if (!Ensure()) return;
            _root.SetActive(true);
            RefreshFontIfLocaleChanged();

            _toast.Rect.gameObject.SetActive(toast);
            if (toast && _toast.Text.text != _toastText) _toast.Text.text = _toastText;

            _status.Rect.gameObject.SetActive(session && !CoopPanel.IsOpen);
            if (session) UpdateStatus();

            bool connected = CoopSession.IsConnected;
            bool same = connected && Presence.SameScreenAsRemote();
            UpdateCursor(connected && same);
            UpdateCorner(connected, same);
        }

        public static void Destroy()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null;
        }

        // ───────────── 各部分 ─────────────

        private static void UpdateStatus()
        {
            if (!_status.Rect.gameObject.activeSelf) return;
            string text;
            switch (CoopSession.State)
            {
                case SessionState.Hosting: text = L.T("hud_hosting"); break;
                case SessionState.Connecting: text = L.T("hud_connecting"); break;
                case SessionState.Connected:
                    var r = CoopSession.Remote;
                    string me = CoopSession.IsHost ? L.T("hud_role_host") : L.T("hud_role_client");
                    text = L.T("hud_connected",
                        $"<color=#{Hex(CoopSession.LocalColor)}>P{CoopSession.LocalPlayerNumber}</color>",
                        me,
                        $"<color=#{Hex(r.Color)}>P{r.PlayerNumber} {Escape(r.Name)}</color>",
                        CoopSession.PingMs);
                    int owner = Sync.StoreFlow.NegotiationOwner;
                    if (owner != 0) text += " · " + L.T("hud_nego_owner", $"P{owner}");
                    break;
                default: text = L.T("hud_other", CoopSession.StatusDetail); break;
            }
            if (_status.Text.text != text) _status.Text.text = text;
        }

        private static void UpdateCursor(bool visible)
        {
            visible &= CursorSync.HasRemote && CursorSync.RemoteInArea;
            _cursor.gameObject.SetActive(visible);
            if (!visible) return;

            var remote = CoopSession.Remote;
            Vector2 screen = CursorSync.UvToScreen(CursorSync.RemoteUv);
            var cam = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, screen, cam, out var local))
                _cursor.anchoredPosition = local;

            // 超过 3 秒没收到更新就变淡，提示对方可能卡住了
            float alpha = CursorSync.SecondsSinceRemoteUpdate > 3f ? 0.45f : 1f;
            _cursorArrow.color = WithAlpha(remote.Color, alpha);
            _cursorName.Bg.color = WithAlpha(PlateBg, PlateBg.a * alpha);
            _cursorName.Border.effectColor = WithAlpha(remote.Color, alpha);
            string label = $"P{remote.PlayerNumber} {remote.Name}";
            if (Sync.ItemSync.RemoteHeldId != 0) label += " · " + L.T("hud_holding", Sync.ItemSync.RemoteHeldLabel);
            if (_cursorName.Text.text != label) _cursorName.Text.text = label;
            _cursorName.Text.color = WithAlpha(remote.Color, alpha);
        }

        private static void UpdateCorner(bool connected, bool sameScreen)
        {
            string text = null;
            var remote = CoopSession.Remote;
            if (connected && remote != null)
            {
                string who = $"<color=#{Hex(remote.Color)}>P{remote.PlayerNumber} {Escape(remote.Name)}</color>";
                if (!sameScreen)
                    text = L.T("corner_partner_in", who, Presence.DescribeRemote());
                else
                {
                    // 同一画面：对方打开着的窗口（储物箱、电话、鉴定……）在角落提示
                    string open = string.Join(L.T("list_separator"), Sync.WindowSync.RemoteOpenLabels());
                    if (!string.IsNullOrEmpty(open)) text = L.T("corner_partner_viewing", who, Escape(open));
                }
            }
            bool visible = text != null;
            _corner.Rect.gameObject.SetActive(visible);
            if (!visible) return;
            if (_corner.Text.text != text) _corner.Text.text = text;
            _corner.Border.effectColor = remote.Color;
        }

        // ───────────── 构建 ─────────────

        private static bool Ensure()
        {
            if (_root != null) return true;
            if (Parent == null) return false;

            _root = new GameObject("PST_Overlay", typeof(RectTransform));
            _root.transform.SetParent(Parent, false);
            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 1f;
            _canvasRect = (RectTransform)_root.transform;

            // 对方光标：箭头 + 名字牌，枢轴在箭头尖
            var cursorGo = new GameObject("RemoteCursor", typeof(RectTransform));
            cursorGo.transform.SetParent(_root.transform, false);
            _cursor = (RectTransform)cursorGo.transform;
            _cursor.anchorMin = _cursor.anchorMax = new Vector2(0.5f, 0.5f);
            _cursor.pivot = new Vector2(0, 1);
            _cursor.sizeDelta = Vector2.zero;

            var arrowGo = new GameObject("Arrow", typeof(RectTransform));
            arrowGo.transform.SetParent(_cursor, false);
            _cursorArrow = arrowGo.AddComponent<Image>();
            _cursorArrow.sprite = BuildCursorSprite();
            _cursorArrow.raycastTarget = false;
            var arrowRect = (RectTransform)arrowGo.transform;
            arrowRect.anchorMin = arrowRect.anchorMax = new Vector2(0, 1);
            arrowRect.pivot = new Vector2(0, 1);
            arrowRect.anchoredPosition = Vector2.zero;
            arrowRect.sizeDelta = new Vector2(24, 36);

            _cursorName = CreatePlate(_cursor, "Name", 20f, new Vector2(0, 1), new Vector2(22, -30));

            // 右上角提示、左上角状态条
            _corner = CreatePlate(_root.transform, "Corner", 22f, new Vector2(1, 1), new Vector2(-24, -20));
            _status = CreatePlate(_root.transform, "Status", 18f, new Vector2(0, 1), new Vector2(16, -14));
            _toast = CreatePlate(_root.transform, "Toast", 20f, new Vector2(0.5f, 1), new Vector2(0, -64));
            return true;
        }

        private static Plate CreatePlate(Transform parent, string name, float fontSize, Vector2 anchor, Vector2 offset)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = anchor;
            rect.anchoredPosition = offset;

            var bg = go.AddComponent<Image>();
            bg.color = PlateBg;
            bg.raycastTarget = false;
            var border = go.AddComponent<Outline>();
            border.effectColor = PlateBorder;
            border.effectDistance = new Vector2(2, -2);

            var layout = go.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 5, 5);
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            var fit = go.AddComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            var text = textGo.AddComponent<TextMeshProUGUI>();
            text.font = GameFont();
            text.fontSize = fontSize;
            text.color = PlateText;
            text.richText = true;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            text.alignment = TextAlignmentOptions.MidlineLeft;

            return new Plate { Rect = rect, Bg = bg, Border = border, Text = text };
        }

        private static void RefreshFontIfLocaleChanged()
        {
            bool zh = L.IsChinese;
            if (zh == _fontIsChinese) return;
            _fontIsChinese = zh;
            var font = GameFont();
            if (font == null) return;
            foreach (var p in new[] { _cursorName, _corner, _status, _toast }) p.Text.font = font;
        }

        /// <summary>游戏界面用的字体（按当前语言选，中文会用游戏的中文字体）。</summary>
        private static TMP_FontAsset GameFont()
        {
            try
            {
                var loader = FontLoader.Instance;
                if (loader != null)
                {
                    var f = loader.GetFontByRole(FontLoader.FontRole.Noto_Sans_Normal, ModHelper.GetCurrentLocale());
                    if (f != null) return f;
                }
            }
            catch { }
            return TMP_Settings.defaultFontAsset;
        }

        /// <summary>程序生成的箭头光标：白色填充（显示时按玩家颜色着色）+ 黑色描边。</summary>
        private static Sprite BuildCursorSprite()
        {
            const int w = 16, h = 24;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            var fill = new bool[w, h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool inHead = y <= 16 && x <= y * 0.7f;
                bool inTail = y > 12 && y < 22 && x >= 4 + (y - 12) * 0.35f && x <= 7 + (y - 12) * 0.35f;
                fill[x, y] = inHead || inTail;
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color c = Color.clear;
                if (fill[x, y])
                {
                    bool edge = x == 0 || y == 0 || x == w - 1 || y == h - 1
                                || !fill[x - 1, y] || !fill[x + 1, y] || !fill[x, y - 1] || !fill[x, y + 1];
                    c = edge ? Color.black : Color.white;
                }
                tex.SetPixel(x, h - 1 - y, c); // 纹理原点在左下，箭头尖在左上
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0, 1), 100f);
        }

        private static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);
        private static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);
        private static string Escape(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");
    }
}
