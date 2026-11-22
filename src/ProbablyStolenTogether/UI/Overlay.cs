using ProbablyStolenTogether.Net;
using ProbablyStolenTogether.Sync;
using UnityEngine;

namespace ProbablyStolenTogether.UI
{
    /// <summary>
    /// 用 IMGUI 画在最上层的东西：对方光标和名字、"P2 在 xxx"提示、联机状态条。
    /// IMGUI 用系统字体兜底，中文名字也能显示。
    /// </summary>
    internal static class Overlay
    {
        private static Texture2D _cursorTex;
        private static GUIStyle _nameStyle, _cornerStyle, _hudStyle;

        public static float UiScale => Mathf.Max(1f, Screen.height / 1080f);

        public static void OnGUI()
        {
            if (!CoopSession.IsActive && CoopSession.State == SessionState.Idle) return;
            EnsureResources();

            if (CoopSession.IsConnected)
            {
                if (Presence.SameScreenAsRemote()) DrawRemoteCursor();
                else DrawCornerNotice();
            }
            DrawStatusBar();
        }

        private static void DrawRemoteCursor()
        {
            if (!CursorSync.HasRemote || !CursorSync.RemoteInArea) return;
            var remote = CoopSession.Remote;
            Vector2 screen = CursorSync.UvToScreen(CursorSync.RemoteUv);
            float s = UiScale;
            // IMGUI 原点在左上
            var pos = new Vector2(screen.x, Screen.height - screen.y);

            var old = GUI.color;
            // 超过 3 秒没收到更新就变淡，提示对方可能卡住了
            float alpha = CursorSync.SecondsSinceRemoteUpdate > 3f ? 0.4f : 1f;
            GUI.color = new Color(remote.Color.r, remote.Color.g, remote.Color.b, alpha);
            GUI.DrawTexture(new Rect(pos.x, pos.y, 16 * s, 24 * s), _cursorTex);
            GUI.color = new Color(1, 1, 1, alpha);

            string label = $"P{remote.PlayerNumber} {remote.Name}";
            _nameStyle.fontSize = Mathf.RoundToInt(14 * s);
            var size = _nameStyle.CalcSize(new GUIContent(label));
            var rect = new Rect(pos.x + 14 * s, pos.y + 20 * s, size.x + 10 * s, size.y + 4 * s);
            GUI.color = new Color(remote.Color.r * 0.35f, remote.Color.g * 0.35f, remote.Color.b * 0.35f, 0.85f * alpha);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = new Color(1, 1, 1, alpha);
            _nameStyle.normal.textColor = remote.Color;
            GUI.Label(new Rect(rect.x + 5 * s, rect.y + 2 * s, size.x, size.y), label, _nameStyle);
            GUI.color = old;
        }

        private static void DrawCornerNotice()
        {
            var remote = CoopSession.Remote;
            float s = UiScale;
            string text = L.T($"P{remote.PlayerNumber} {remote.Name} 在{Presence.DescribeRemote()}",
                              $"P{remote.PlayerNumber} {remote.Name} is in {Presence.DescribeRemote()}");
            _cornerStyle.fontSize = Mathf.RoundToInt(16 * s);
            var size = _cornerStyle.CalcSize(new GUIContent(text));
            var area = CursorSync.GameArea();
            var rect = new Rect(area.x + area.width - size.x - 24 * s, Screen.height - (area.y + area.height) + 12 * s, size.x + 16 * s, size.y + 8 * s);
            var old = GUI.color;
            GUI.color = new Color(0, 0, 0, 0.7f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
            _cornerStyle.normal.textColor = remote.Color;
            GUI.Label(new Rect(rect.x + 8 * s, rect.y + 4 * s, size.x, size.y), text, _cornerStyle);
        }

        private static void DrawStatusBar()
        {
            if (CoopPanel.IsOpen) return;
            float s = UiScale;
            string text;
            switch (CoopSession.State)
            {
                case SessionState.Hosting: text = L.T("联机：主机，等待 P2", "Co-op: hosting, waiting for P2"); break;
                case SessionState.Connecting: text = L.T("联机：连接中…", "Co-op: connecting…"); break;
                case SessionState.Connected:
                    var r = CoopSession.Remote;
                    text = L.T($"联机：P{CoopSession.LocalPlayerNumber}（{(CoopSession.IsHost ? "主机" : "客机")}）｜对方 P{r.PlayerNumber} {r.Name}｜延迟 {CoopSession.PingMs} ms",
                               $"Co-op: P{CoopSession.LocalPlayerNumber} ({(CoopSession.IsHost ? "host" : "client")}) | P{r.PlayerNumber} {r.Name} | {CoopSession.PingMs} ms");
                    break;
                case SessionState.Rejected:
                case SessionState.Failed:
                    text = L.T("联机：", "Co-op: ") + CoopSession.StatusDetail; break;
                default: return;
            }
            _hudStyle.fontSize = Mathf.RoundToInt(13 * s);
            var size = _hudStyle.CalcSize(new GUIContent(text));
            var rect = new Rect(8 * s, 8 * s, size.x + 16 * s, size.y + 6 * s);
            var old = GUI.color;
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
            _hudStyle.normal.textColor = CoopSession.LocalColor;
            GUI.Label(new Rect(rect.x + 8 * s, rect.y + 3 * s, size.x, size.y), text, _hudStyle);
        }

        private static void EnsureResources()
        {
            if (_cursorTex == null) _cursorTex = BuildCursorTexture();
            if (_nameStyle == null)
            {
                _nameStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = false };
                _cornerStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = false };
                _hudStyle = new GUIStyle(GUI.skin.label) { wordWrap = false };
            }
        }

        /// <summary>程序生成一个箭头光标：白色填充（绘制时按玩家颜色着色）+ 黑色描边。</summary>
        private static Texture2D BuildCursorTexture()
        {
            const int w = 16, h = 24;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            var fill = new bool[w, h];
            // 经典箭头：左边竖直，斜边从 (0,0) 到 (11,11)，再加一条尾巴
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
            return tex;
        }
    }
}
