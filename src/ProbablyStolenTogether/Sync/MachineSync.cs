using System;
using System.Collections.Generic;
using HarmonyLib;
using ProbablyStolenTogether.Net;
using UnityEngine;

namespace ProbablyStolenTogether.Sync
{
    /// <summary>
    /// 机器窗口里的控件（按钮、单选、滑块、范围滑块）和物品开关（例如机器电源）。
    ///
    /// 客机：点了控件只在本机更新控件的样子，不执行控件背后的逻辑（搅拌、出货、改温度……），
    /// 改成请求发给主机，主机对同一台机器的同一个控件做同样的操作，结果（机器的标签、产出的物品）由物品同步发回来。
    /// 不这样的话，客机按下搅拌机的按钮只会在客机本地搅拌，生成的东西主机没有，会被删掉（用户 2026-11-23 实测）。
    ///
    /// 控件没有编号，用"机器的 uniqueId + 控件在机器窗口里的序号"定位：两边的机器窗口由同一段游戏代码建出来，
    /// 按同样的顺序遍历（面板行 → 面板 → 进料口 / 堆叠 / 标签页的每一页）得到的序号一样。
    /// 磁带机有自己的同步（StoreExtras），这里跳过。
    /// </summary>
    internal static class MachineSync
    {
        internal enum WidgetOp { Button = 1, Radio = 2, Slider = 3, SliderRelease = 4, Range = 5, RangeRelease = 6 }

        private const float Scale = 10000f;

        // 按钮的回调是私有字段；名字写死（游戏的扫描器要求反射目标能静态确定）
        private static readonly System.Reflection.FieldInfo ButtonCallback = AccessTools.Field(typeof(MachineryButton), "callback");

        // ───────────── 找控件 ─────────────

        /// <summary>机器窗口里所有可操作的控件，按固定顺序。</summary>
        internal static List<object> WidgetsOf(GameItem machine)
        {
            var list = new List<object>();
            PixelElement root;
            try { root = machine?.contentWindow?.childElement; }
            catch { return list; }
            if (root is MachineryContainer || root is MachineryPanelRow) Collect(root, list, 0);
            return list;
        }

        private static void Collect(PixelElement e, List<object> list, int depth)
        {
            if (e == null || depth > 16) return;
            switch (e)
            {
                case MachineryButton _:
                case MachineryRadioButton _:
                case MachinerySlider _:
                case MachineryRangeSlider _:
                    list.Add(e);
                    return;
                case MachineryPanelRow row:
                    foreach (var p in row.Panels) Collect(p, list, depth + 1);
                    return;
                case MachineryPanel panel:
                    Collect(panel.content, list, depth + 1);
                    return;
                case MachineryIntake intake:
                    Collect(intake.content, list, depth + 1);
                    return;
                case MachineryTabs tabs:
                    for (int i = 0; i < tabs.count; i++) Collect(tabs.GetPage(i), list, depth + 1);
                    return;
                case MachineryStack stack:   // 单选列表也是一种堆叠
                    foreach (var c in stack.elements) Collect(c, list, depth + 1);
                    return;
            }
        }

        /// <summary>物品窗口里所有的标签组（加了扩展包的储物箱、自动屠宰机等），按固定顺序。</summary>
        internal static List<MachineryTabs> TabsOf(GameItem item)
        {
            var list = new List<MachineryTabs>();
            PixelElement root;
            try { root = item?.contentWindow?.childElement; }
            catch { return list; }
            CollectTabs(root, list, 0);
            return list;
        }

        private static void CollectTabs(PixelElement e, List<MachineryTabs> list, int depth)
        {
            if (e == null || depth > 16) return;
            switch (e)
            {
                case MachineryTabs tabs:
                    list.Add(tabs);
                    for (int i = 0; i < tabs.count; i++) CollectTabs(tabs.GetPage(i), list, depth + 1);
                    return;
                case MachineryPanelRow row:
                    foreach (var p in row.Panels) CollectTabs(p, list, depth + 1);
                    return;
                case MachineryPanel panel:
                    CollectTabs(panel.content, list, depth + 1);
                    return;
                case MachineryIntake intake:
                    CollectTabs(intake.content, list, depth + 1);
                    return;
                case MachineryStack stack:
                    foreach (var c in stack.elements) CollectTabs(c, list, depth + 1);
                    return;
            }
        }

        private struct Located { public int MachineId; public int Index; }

        // 拖滑块时每帧都要找一次，记住找过的控件
        private static readonly Dictionary<object, Located> Cache = new Dictionary<object, Located>();

        /// <summary>客机：这个控件属于哪台机器、是第几个。找不到（不在任何机器窗口里，或者是磁带机）返回 false。</summary>
        private static bool Locate(object widget, out Located where)
        {
            if (Cache.TryGetValue(widget, out where))
            {
                var m = CoopWorld.FindItem(where.MachineId);
                var ws = m != null ? WidgetsOf(m) : null;
                if (ws != null && where.Index < ws.Count && ReferenceEquals(ws[where.Index], widget)) return true;
                Cache.Remove(widget);
            }
            where = default;
            GameItem found = null;
            int index = -1;
            CoopWorld.ForEachItem((item, inv, r) =>
            {
                if (found != null) return;
                PixelWindow w;
                try { w = item.contentWindow; } catch { return; }
                if (w == null) return;
                int i = WidgetsOf(item).IndexOf(widget);
                if (i >= 0) { found = item; index = i; }
            });
            if (found == null || found.identifier == "cassette_player") return false;
            if (Cache.Count > 256) Cache.Clear();
            where = new Located { MachineId = found.uniqueId, Index = index };
            Cache[widget] = where;
            return true;
        }

        /// <summary>客机现在要不要把控件操作转给主机。</summary>
        private static bool Intercepts => ItemSync.ClientInterceptsMoves;

        /// <summary>客机：这个控件的操作要转给主机（客机联机中，而且控件在某台机器的窗口里）。</summary>
        internal static bool Forwardable(object widget) => Intercepts && Locate(widget, out _);

        private static readonly Dictionary<object, (int, int)> LastSent = new Dictionary<object, (int, int)>();

        private static void Send(object widget, Located at, WidgetOp op, float v = 0f, float v2 = 0f)
        {
            int d = Mathf.RoundToInt(v * Scale), e = Mathf.RoundToInt(v2 * Scale);
            // 拖动时同一个值会连续触发好几次，只发变了的
            if (op == WidgetOp.Slider || op == WidgetOp.Range)
            {
                if (LastSent.TryGetValue(widget, out var last) && last.Item1 == d && last.Item2 == e) return;
                if (LastSent.Count > 64) LastSent.Clear();
                LastSent[widget] = (d, e);
            }
            CoopWorld.SendRequest(RequestKind.MachineWidget, a: at.MachineId, b: at.Index, c: (int)op, d: d, e: e);
        }

        // ───────────── 客机：拦下控件 ─────────────

        internal static Action ClientButton(MachineryButton button)
        {
            if (!Intercepts || ButtonCallback == null || !Locate(button, out var at)) return null;
            Send(button, at, WidgetOp.Button);
            // 暂时拿掉回调，让按钮照常播放按下的样子和声音，但不执行逻辑；之后放回去
            var cb = ButtonCallback.GetValue(button) as Action;
            ButtonCallback.SetValue(button, null);
            return cb;
        }

        internal static void RestoreButton(MachineryButton button, Action cb)
        {
            if (cb != null && ButtonCallback != null) ButtonCallback.SetValue(button, cb);
        }

        internal static bool ClientRadio(MachineryRadioButton radio, bool on, bool notify)
        {
            if (!notify || !Intercepts || radio.isOn == on || !Locate(radio, out var at)) return false;
            Send(radio, at, WidgetOp.Radio, on ? 1f : 0f);
            return true;
        }

        internal static bool ClientSlider(MachinerySlider slider, float value, bool notify)
        {
            if (!notify || !Intercepts || !Locate(slider, out var at)) return false;
            Send(slider, at, WidgetOp.Slider, value);
            return true;
        }

        internal static Action<float> ClientSliderRelease(MachinerySlider slider)
        {
            if (!Intercepts || !Locate(slider, out var at)) return null;
            Send(slider, at, WidgetOp.SliderRelease, slider.value);
            var cb = slider.onReleased;
            slider.onReleased = null;
            return cb;
        }

        internal static bool ClientRange(MachineryRangeSlider range, float low, float high, bool notify)
        {
            if (!notify || !Intercepts || !Locate(range, out var at)) return false;
            Send(range, at, WidgetOp.Range, low, high);
            return true;
        }

        internal static Action<float, float> ClientRangeRelease(MachineryRangeSlider range)
        {
            if (!Intercepts || !Locate(range, out var at)) return null;
            Send(range, at, WidgetOp.RangeRelease, range.low, range.high);
            var cb = range.onReleased;
            range.onReleased = null;
            return cb;
        }

        internal static bool ClientToggle(GameItem item)
        {
            if (!Intercepts || item == null) return false;
            CoopWorld.SendRequest(RequestKind.ItemToggle, a: item.uniqueId);
            try { AudioManager.Instance?.TryPlayOne(item.soundToggle); } catch { }
            return true;
        }

        // ───────────── 主机：照着做 ─────────────

        internal static void HostHandle(RequestMsg req)
        {
            if (req.Kind == RequestKind.ItemToggle)
            {
                var item = CoopWorld.FindItem(req.A);
                if (item == null || item.parentInventory == null) { CoopLog.Warn($"P2 的开关请求无效：物品 {req.A} 不存在"); return; }
                try
                {
                    using (CoopWorld.Apply()) item.ToggleSlotItem();
                    CoopLog.Info($"P2 切换了 {item.identifier}#{item.uniqueId}");
                }
                catch (Exception e) { CoopLog.Error($"执行 P2 的开关请求出错（{item.identifier}）: {e}"); }
                return;
            }

            var machine = CoopWorld.FindItem(req.A);
            var widgets = machine != null ? WidgetsOf(machine) : null;
            if (widgets == null || req.B < 0 || req.B >= widgets.Count)
            {
                CoopLog.Warn($"P2 的机器操作无效：机器 {req.A} 或控件 {req.B} 不存在");
                return;
            }
            var w = widgets[req.B];
            var op = (WidgetOp)req.C;
            float v = req.D / Scale, v2 = req.E / Scale;
            try
            {
                using (CoopWorld.Apply())
                {
                    switch (op)
                    {
                        case WidgetOp.Button when w is MachineryButton b:
                            (ButtonCallback?.GetValue(b) as Action)?.Invoke();
                            break;
                        case WidgetOp.Radio when w is MachineryRadioButton r:
                            r.SetOn(req.D != 0, notify: true);
                            break;
                        case WidgetOp.Slider when w is MachinerySlider s:
                            s.SetValue(v, notify: true);
                            break;
                        case WidgetOp.SliderRelease when w is MachinerySlider s:
                            s.SetValue(v, notify: true);
                            s.onReleased?.Invoke(s.value);
                            break;
                        case WidgetOp.Range when w is MachineryRangeSlider rs:
                            rs.SetValues(v, v2, notify: true);
                            break;
                        case WidgetOp.RangeRelease when w is MachineryRangeSlider rs:
                            rs.SetValues(v, v2, notify: true);
                            rs.onReleased?.Invoke(rs.low, rs.high);
                            break;
                        default:
                            CoopLog.Warn($"P2 的机器操作和控件对不上：{machine.identifier} 第 {req.B} 个控件是 {w.GetType().Name}，操作 {op}");
                            return;
                    }
                }
                if (op != WidgetOp.Slider && op != WidgetOp.Range)
                    CoopLog.Info($"P2 操作了 {machine.identifier}#{machine.uniqueId} 的第 {req.B} 个控件（{op}）");
            }
            catch (Exception e) { CoopLog.Error($"执行 P2 的机器操作出错（{machine.identifier}，{op}）: {e}"); }
        }

        // ───────────── 客机：主机改了机器之后刷新控件 ─────────────

        /// <summary>
        /// 机器的设置（温度、模式……）存在机器的标签里，控件只在读档时（onLoaded）从标签读一次。
        /// 客机收到主机改过的标签后调用一次，控件才会显示主机那边的值。
        /// </summary>
        internal static void AfterStateApplied(GameItem item)
        {
            if (item == null) return;
            PixelElement root;
            try { root = item.contentWindow?.childElement; }
            catch { return; }
            if (!(root is MachineryPanelRow) || item.onLoaded == null) return;
            try
            {
                using (CoopWorld.Apply()) item.onLoaded(item);
            }
            catch (Exception e) { CoopLog.Warn($"刷新机器 {item.identifier} 的控件出错: {e.Message}"); }
        }
    }

    // ═════════════ 补丁（只在客机联机时起作用） ═════════════

    [HarmonyPatch(typeof(MachineryButton), "OnSelect")]
    internal static class Machine_Button
    {
        private static void Prefix(MachineryButton __instance, out Action __state) => __state = MachineSync.ClientButton(__instance);
        private static void Postfix(MachineryButton __instance, Action __state) => MachineSync.RestoreButton(__instance, __state);
    }

    [HarmonyPatch(typeof(MachineryRadioButton), nameof(MachineryRadioButton.SetOn))]
    internal static class Machine_Radio
    {
        // 客机：只改单选框的样子（notify = false），逻辑交给主机
        private static void Prefix(MachineryRadioButton __instance, bool on, ref bool notify)
        {
            if (MachineSync.ClientRadio(__instance, on, notify)) notify = false;
        }
    }

    [HarmonyPatch(typeof(MachinerySlider), nameof(MachinerySlider.SetValue))]
    internal static class Machine_Slider
    {
        private static void Prefix(MachinerySlider __instance, float newValue, ref bool notify)
        {
            if (MachineSync.ClientSlider(__instance, newValue, notify)) notify = false;
        }
    }

    [HarmonyPatch(typeof(MachinerySlider), "EndDrag")]
    internal static class Machine_SliderRelease
    {
        private static void Prefix(MachinerySlider __instance, out Action<float> __state) => __state = MachineSync.ClientSliderRelease(__instance);
        private static void Postfix(MachinerySlider __instance, Action<float> __state) { if (__state != null) __instance.onReleased = __state; }
    }

    [HarmonyPatch(typeof(MachineryRangeSlider), nameof(MachineryRangeSlider.SetValues))]
    internal static class Machine_Range
    {
        private static void Prefix(MachineryRangeSlider __instance, float newLow, float newHigh, ref bool notify)
        {
            if (MachineSync.ClientRange(__instance, newLow, newHigh, notify)) notify = false;
        }
    }

    // 范围滑块拖动时不经过 SetValues，直接改 low/high：先不通知，拖完这一下再把新值发给主机
    [HarmonyPatch(typeof(MachineryRangeSlider), "SetFromPointer")]
    internal static class Machine_RangeDrag
    {
        private static void Prefix(MachineryRangeSlider __instance, ref bool notify, out bool __state)
        {
            __state = notify && MachineSync.Forwardable(__instance);
            if (__state) notify = false;
        }

        private static void Postfix(MachineryRangeSlider __instance, bool __state)
        {
            if (__state) MachineSync.ClientRange(__instance, __instance.low, __instance.high, notify: true);
        }
    }

    [HarmonyPatch(typeof(MachineryRangeSlider), "EndDrag")]
    internal static class Machine_RangeRelease
    {
        private static void Prefix(MachineryRangeSlider __instance, out Action<float, float> __state) => __state = MachineSync.ClientRangeRelease(__instance);
        private static void Postfix(MachineryRangeSlider __instance, Action<float, float> __state) { if (__state != null) __instance.onReleased = __state; }
    }

    // 物品开关（机器电源、喂食器自动搅拌等）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.ToggleSlotItem))]
    internal static class Machine_Toggle
    {
        private static bool Prefix(GameItem __instance) => !MachineSync.ClientToggle(__instance);
    }
}
