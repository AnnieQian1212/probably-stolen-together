using System.Collections.Generic;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 光标同步：按游戏区归一化坐标发送（约每秒 20 次），接收方延迟 100ms 做插值。
    /// 游戏区由 LetterboxManager 决定（强制 16:9，可能有黑边），所以和两边的分辨率无关。
    /// </summary>
    internal static class CursorSync
    {
        // 对方光标的显示延后多少（用来插值平滑）：按发送频率算，约 1.6 个发送间隔（30 次/秒时约 0.05 秒，以前固定 0.1 秒）
        private static float InterpDelay => Mathf.Clamp(1.6f / Mathf.Clamp(Config.CursorSendRate.Value, 5, 60), 0.035f, 0.12f);
        private const int MaxSamples = 32;

        private struct Sample
        {
            public float Time;
            public Vector2 Uv;
            public bool InArea;
        }

        private static readonly List<Sample> Samples = new List<Sample>();
        private static float _nextSend;
        private static Vector2 _lastSentUv = new Vector2(-1, -1);
        private static float _lastReceive;

        /// <summary>对方光标的当前插值位置（游戏区归一化坐标）。</summary>
        public static Vector2 RemoteUv { get; private set; }
        public static bool RemoteInArea { get; private set; }
        public static bool HasRemote => Samples.Count > 0;
        /// <summary>对方现在按着鼠标键。</summary>
        public static bool RemotePressed { get; private set; }
        /// <summary>对方按下鼠标的次数（变了就是有新的点击）。</summary>
        public static int RemoteClicks { get; private set; }

        private static byte _localClicks;
        private static bool _lastSentPressed;
        public static float SecondsSinceRemoteUpdate => Time.unscaledTime - _lastReceive;

        public static void Init()
        {
            CoopSession.On(MsgType.Cursor, OnCursor);
            CoopSession.Connected += Samples.Clear;
            CoopSession.RemoteLeft += _ => Samples.Clear();
        }

        public static void Update()
        {
            if (!CoopSession.IsConnected) return;
            float now = Time.unscaledTime;

            // 发送；按下、松开鼠标时马上发，不等下一次
            bool clicked = Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1);
            if (clicked) _localClicks++;
            bool pressed = Input.GetMouseButton(0) || Input.GetMouseButton(1);
            bool buttonChanged = clicked || pressed != _lastSentPressed;
            float interval = 1f / Mathf.Clamp(Config.CursorSendRate.Value, 5, 60);
            if (now >= _nextSend || buttonChanged)
            {
                _nextSend = now + interval;
                Vector2 uv = ScreenToUv(Input.mousePosition, out bool inArea);
                // 光标没动时每秒只发一次保活
                if (buttonChanged || (uv - _lastSentUv).sqrMagnitude > 1e-8f || now - _lastKeepAlive > 1f)
                {
                    _lastSentUv = uv;
                    _lastKeepAlive = now;
                    _lastSentPressed = pressed;
                    CoopSession.Send(new CursorMsg { U = uv.x, V = uv.y, InGameArea = inArea, Pressed = pressed, Clicks = _localClicks }, Delivery.Unreliable);
                }
            }

            // 插值
            if (Samples.Count == 0) return;
            float renderTime = now - InterpDelay;
            if (Samples.Count == 1 || renderTime <= Samples[0].Time)
            {
                RemoteUv = Samples[0].Uv;
                RemoteInArea = Samples[0].InArea;
                return;
            }
            for (int i = Samples.Count - 1; i >= 0; i--)
            {
                if (Samples[i].Time <= renderTime)
                {
                    if (i == Samples.Count - 1)
                    {
                        RemoteUv = Samples[i].Uv;
                        RemoteInArea = Samples[i].InArea;
                    }
                    else
                    {
                        var a = Samples[i];
                        var b = Samples[i + 1];
                        float t = Mathf.InverseLerp(a.Time, b.Time, renderTime);
                        RemoteUv = Vector2.Lerp(a.Uv, b.Uv, t);
                        RemoteInArea = t < 0.5f ? a.InArea : b.InArea;
                    }
                    break;
                }
            }
        }

        private static float _lastKeepAlive;

        private static void OnCursor(IMessage m)
        {
            var c = (CursorMsg)m;
            _lastReceive = Time.unscaledTime;
            RemotePressed = c.Pressed;
            RemoteClicks = c.Clicks;
            Samples.Add(new Sample { Time = _lastReceive, Uv = new Vector2(c.U, c.V), InArea = c.InGameArea });
            if (Samples.Count > MaxSamples) Samples.RemoveAt(0);
        }

        // ───────────── 坐标换算 ─────────────

        public static Rect GameArea()
        {
            try
            {
                int w = LetterboxManager.GameAreaWidth, h = LetterboxManager.GameAreaHeight;
                if (w > 0 && h > 0) return new Rect(LetterboxManager.GameAreaX, LetterboxManager.GameAreaY, w, h);
            }
            catch { }
            return new Rect(0, 0, Screen.width, Screen.height);
        }

        /// <summary>屏幕像素坐标（原点左下）→ 游戏区归一化坐标。</summary>
        public static Vector2 ScreenToUv(Vector3 screen, out bool inArea)
        {
            var r = GameArea();
            float u = (screen.x - r.x) / r.width;
            float v = (screen.y - r.y) / r.height;
            inArea = u >= 0f && u <= 1f && v >= 0f && v <= 1f;
            return new Vector2(Mathf.Clamp01(u), Mathf.Clamp01(v));
        }

        /// <summary>游戏区归一化坐标 → 屏幕像素坐标（原点左下）。</summary>
        public static Vector2 UvToScreen(Vector2 uv)
        {
            var r = GameArea();
            return new Vector2(r.x + uv.x * r.width, r.y + uv.y * r.height);
        }
    }
}
