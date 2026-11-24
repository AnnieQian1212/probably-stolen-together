using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 画在最上层的联机提示（UGUI + 游戏自己的字体和配色）：对方光标和名字牌、屏幕上方的提示、
    /// 左上角状态条（联机的两个人和延迟，按 HudKey 隐藏；连接中、出问题时总会出现）。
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
        private static RectTransform _cursorArrowRect;
        private static Image _ripple;
        private static int _seenClicks = -1;
        private static float _rippleStart = -10f;
        private const float RippleSeconds = 0.35f;
        private static Plate _cursorName, _status, _toast;
        private static bool _fontIsChinese;
        private static string _toastText;
        private static float _toastUntil;

        /// <summary>在屏幕上方显示几秒提示（不联机时也会显示）。</summary>
        public static void Toast(string text, float seconds = 4f)
        {
#if COOP_DEV
            CoopLog.Info("[提示] " + text);
#endif
            _toastText = text;
            _toastUntil = Time.unscaledTime + seconds;
        }

        /// <summary>
        /// 提示里出现的玩家：只写名字，用这个玩家的颜色（P1 橙、P2 蓝），不写 P1/P2（用户 2026-11-23）。
        /// player = 玩家编号；对方的名字不知道时退回 "P1"/"P2"。
        /// </summary>
        public static string Who(int player)
        {
            bool local = player == CoopSession.LocalPlayerNumber;
            string name = local ? CoopSession.LocalName : CoopSession.Remote?.Name;
            if (string.IsNullOrEmpty(name)) name = "P" + player;
            Color c = local ? CoopSession.LocalColor : (CoopSession.Remote != null ? CoopSession.Remote.Color : (player == 1 ? CoopSession.HostColor : CoopSession.ClientColor));
            return $"<color=#{Hex(c)}>{Escape(name)}</color>";
        }

        /// <summary>任意名字加颜色（对方已经断开、CoopSession.Remote 没了的时候用）。</summary>
        public static string Colored(string name, Color c) => $"<color=#{Hex(c)}>{Escape(string.IsNullOrEmpty(name) ? "?" : name)}</color>";

        /// <summary>对方（另一个玩家）的名字，带颜色。</summary>
        public static string Partner() => Who(CoopSession.LocalPlayerNumber == 1 ? 2 : 1);

        private static bool GameChoiceWindowOpen()
        {
            try
            {
                var e = EmporiumEntry.Instance;
                if (e == null) return false;
                return (e.responseWindowClosable != null && e.responseWindowClosable.IsVisible()) || (e.responseWindow != null && e.responseWindow.IsVisible());
            }
            catch { return false; }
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

            string status = session ? StatusText() : null;
            // 游戏的选择窗口（例如选背包）开在左上角，联机信息会挡住它的标题：开着时先隐藏
            bool showStatus = status != null && !CoopPanel.IsOpen && !GameChoiceWindowOpen();
            _status.Rect.gameObject.SetActive(showStatus);
            if (showStatus && _status.Text.text != status) _status.Text.text = status;

            UpdateCursor(CoopSession.IsConnected && Presence.SameScreenAsRemote());
        }

#if COOP_DEV
        /// <summary>自动测试用：左上角状态条现在显示的文字；没显示时是 "(无)"，界面还没建出来时是 "(未建)"。</summary>
        public static string ShownStatus => _status == null ? "(未建)" : _status.Rect.gameObject.activeSelf ? _status.Text.text : "(无)";
#endif

        /// <summary>HudKey：隐藏/显示左上角的两个人和延迟（存进设置，下次启动还是这样）。</summary>
        public static void ToggleHud() => Config.ShowHud.Set(!Config.ShowHud.Value);

        public static void Destroy()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null;
        }

        // ───────────── 各部分 ─────────────

        private const string LagColor = "E0604F";

        /// <summary>
        /// 左上角状态条。连上后显示联机的两个人（P1 在前）和延迟毫秒数；
        /// 玩家按 HudKey 隐藏后只在延迟持续偏高（见 CoopSession.Laggy）时出现。
        /// 等待加入、连接中、连接失败总会显示。返回 null 表示不显示。
        /// </summary>
        private static string StatusText()
        {
            switch (CoopSession.State)
            {
                case SessionState.Hosting: return L.T("hud_hosting");
                case SessionState.Connecting: return L.T("hud_connecting");
                case SessionState.Connected:
                    {
                        bool lag = CoopSession.Laggy;
                        if (!Config.ShowHud.Value)
                            return lag ? $"<color=#{LagColor}>{L.T("hud_lag", CoopSession.PingMs)}</color>" : null;
                        var r = CoopSession.Remote;
                        string me = PlayerTag(CoopSession.LocalPlayerNumber, CoopSession.LocalName, CoopSession.LocalColor);
                        string other = PlayerTag(r.PlayerNumber, r.Name, r.Color);
                        string ping = CoopSession.PingMs < 0 ? L.T("hud_ping_unknown") : L.T("hud_ping", CoopSession.PingMs);
                        if (lag) ping = $"<color=#{LagColor}>{ping}</color>";
                        return CoopSession.IsHost ? L.T("hud_connected", me, other, ping) : L.T("hud_connected", other, me, ping);
                    }
                default:
                    string detail = CoopSession.StatusDetail;
                    return string.IsNullOrEmpty(detail) ? null : L.T("hud_other", Escape(detail));
            }
        }

        private static string PlayerTag(int number, string name, Color color) => $"<color=#{Hex(color)}>P{number} {Escape(name)}</color>";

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

            // 按下：箭头缩小；每次新的点击在箭头尖上放一圈波纹
            float target = CursorSync.RemotePressed ? 0.8f : 1f;
            float s = Mathf.MoveTowards(_cursorArrowRect.localScale.x, target, Time.unscaledDeltaTime * 4f);
            _cursorArrowRect.localScale = new Vector3(s, s, 1f);
            if (CursorSync.RemoteClicks != _seenClicks)
            {
                if (_seenClicks >= 0) _rippleStart = Time.unscaledTime;
                _seenClicks = CursorSync.RemoteClicks;
            }
            float rt = (Time.unscaledTime - _rippleStart) / RippleSeconds;
            bool rippling = rt >= 0f && rt < 1f;
            _ripple.gameObject.SetActive(rippling);
            if (rippling)
            {
                float rs = Mathf.Lerp(0.3f, 1.4f, rt);
                _ripple.rectTransform.localScale = new Vector3(rs, rs, 1f);
                _ripple.color = WithAlpha(remote.Color, (1f - rt) * 0.9f * alpha);
            }

            // 名字牌只写对方正在干什么（拿着什么、在看什么），没事做时不显示（用户 2026-11-23）
            string label = RemoteActivity();
            bool showLabel = label != null;
            _cursorName.Rect.gameObject.SetActive(showLabel);
            if (!showLabel) return;
            _cursorName.Bg.color = WithAlpha(PlateBg, PlateBg.a * alpha);
            _cursorName.Border.effectColor = WithAlpha(remote.Color, alpha);
            if (_cursorName.Text.text != label) _cursorName.Text.text = label;
            _cursorName.Text.color = WithAlpha(remote.Color, alpha);
        }

        /// <summary>对方正在干什么，一句话；没什么可说时返回 null。</summary>
        private static string RemoteActivity()
        {
            if (Sync.ItemSync.RemoteHeldId != 0 && !string.IsNullOrEmpty(Sync.ItemSync.RemoteHeldLabel))
                return L.T("cursor_holding", Escape(Sync.ItemSync.RemoteHeldLabel));
            string open = Sync.WindowSync.RemoteLatestOpenLabel();
            if (!string.IsNullOrEmpty(open)) return L.T("cursor_viewing", Escape(open));
            return null;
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
            _cursorArrowRect = arrowRect;

            // 点击波纹：圆环，中心在箭头尖
            var rippleGo = new GameObject("Ripple", typeof(RectTransform));
            rippleGo.transform.SetParent(_cursor, false);
            rippleGo.transform.SetAsFirstSibling();
            _ripple = rippleGo.AddComponent<Image>();
            _ripple.sprite = BuildRingSprite();
            _ripple.raycastTarget = false;
            var rippleRect = (RectTransform)rippleGo.transform;
            rippleRect.anchorMin = rippleRect.anchorMax = new Vector2(0, 1);
            rippleRect.pivot = new Vector2(0.5f, 0.5f);
            rippleRect.anchoredPosition = Vector2.zero;
            rippleRect.sizeDelta = new Vector2(40, 40);
            rippleGo.SetActive(false);

            _cursorName = CreatePlate(_cursor, "Name", 20f, new Vector2(0, 1), new Vector2(22, -30));

            // 左上角状态条、上方提示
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
            foreach (var p in new[] { _cursorName, _status, _toast }) p.Text.font = font;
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

        /// <summary>程序生成的圆环（点击波纹用，显示时按玩家颜色着色）。</summary>
        private static Sprite BuildRingSprite()
        {
            const int size = 32;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            float c = (size - 1) / 2f, outer = size / 2f - 1f, inner = outer - 3f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                float a = Mathf.Clamp01(outer - d + 0.5f) * Mathf.Clamp01(d - inner + 0.5f);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);
        private static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);
        private static string Escape(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");
    }
}
