using System;
using System.Collections.Generic;
using System.Linq;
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
                case GridPixelElement grid:  // 动物笼、循环水养殖箱、自动售货机、饮水机的按钮在网格里（以前没找进来，客机点了只在本机执行）
                    for (int y = 0; y < grid.gridHeight; y++)
                        for (int x = 0; x < grid.gridWidth; x++)
                            Collect(grid.GetElement(x, y), list, depth + 1);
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
        /// <summary>主机自己用了机器上的控件：这台机器的状态和格子当帧发给客机。</summary>
        internal static void HostLocalWidgetUsed(object widget)
        {
            if (!CoopSession.IsHost || !CoopWorld.HostActive || CoopWorld.Applying) return;
            if (Locate(widget, out var at)) ItemSync.MarkDirty(CoopWorld.FindItem(at.MachineId));
        }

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

        /// <summary>
        /// 只在本机打开一个界面的按钮，照常在本机执行，不转给主机：化学精加工机的"配置"（打开配方菜单，选好的配方再转给主机）。
        /// 以前转给主机，菜单就开在主机那边（用户 2026-11-27）。
        /// </summary>
        private static bool OpensLocalUi(Located at)
        {
            var machine = CoopWorld.FindItem(at.MachineId);
            if (machine == null) return false;
            switch (machine.identifier)
            {
                case "chem_finisher": return at.Index == 0;              // 配置：打开配方菜单
                case "livestock_feed_dispenser": return at.Index == 1;   // 清空：先弹确认框（确认后的清空把标签转给主机）
                case "wine_bottle": return at.Index == 0;                // 开始发酵：先在本机检查、提示，真正开始发酵由主机做
                case "auto_butcher": return at.Index == 27 || at.Index == 28; // 复制/粘贴设置：剪贴板是每个人自己的
                default: return false;
            }
        }

        /// <summary>
        /// 本机也马上执行、同时转给主机的按钮：效果只是改机器的一个设置并刷新显示，两边结果一样。
        /// 加热板的目标温度 −/+：以前要等主机改完、状态传回来、再等每秒刷新，点一下要一两秒才变（用户 2026-11-27：卡顿、延迟太高）。
        /// </summary>
        private static bool PredictLocally(Located at)
        {
            var machine = CoopWorld.FindItem(at.MachineId);
            return machine != null && machine.identifier == "heating_plate" && (at.Index == 3 || at.Index == 4);
        }

        internal static Action ClientButton(MachineryButton button)
        {
            if (!Intercepts || ButtonCallback == null || !Locate(button, out var at)) return null;
            if (OpensLocalUi(at)) return null;
            if (PredictLocally(at))
            {
                Send(button, at, WidgetOp.Button);
                LocalOpUntil[at.MachineId] = Time.unscaledTime + 2f;
                return null;   // 回调照常在本机执行
            }
            Send(button, at, WidgetOp.Button);
            LocalOpUntil[at.MachineId] = Time.unscaledTime + 2f;
            // 暂时拿掉回调，让按钮照常播放按下的样子和声音，但不执行逻辑；之后放回去
            var cb = ButtonCallback.GetValue(button) as Action;
            ButtonCallback.SetValue(button, null);
            return cb;
        }

        // ───── 声音：机器按钮、开关的效果只在主机上执行，里面播的声音（搅拌之类）客机以前听不到 ─────
        // 主机执行机器操作（自己按的，或者替客机按的）期间播的声音记下来，发给客机照着播

        private static int _soundCaptureDepth;
        private static readonly List<string> CapturedSounds = new List<string>();

        internal struct SoundCaptureScope : IDisposable
        {
            private readonly bool _on;
            public SoundCaptureScope(bool on) { _on = on; if (on) _soundCaptureDepth++; }
            public void Dispose() { if (_on) EndSoundCapture(); }
        }

        internal static SoundCaptureScope CaptureSounds(bool on = true) =>
            new SoundCaptureScope(on && CoopSession.IsHost && CoopWorld.HostActive);

        internal static void BeginSoundCapture() { if (CoopSession.IsHost && CoopWorld.HostActive) _soundCaptureDepth++; }

        internal static void EndSoundCapture()
        {
            if (_soundCaptureDepth <= 0) return;
            if (--_soundCaptureDepth > 0 || CapturedSounds.Count == 0) return;
            string list = string.Join(";", CapturedSounds.Distinct().Take(6));
            CapturedSounds.Clear();
            if (CoopWorld.HostActive) CoopWorld.SendEvent(EventKind.PlaySound, s: list);
        }

        internal static void OnSoundPlayed(int which, string id)
        {
            if (_soundCaptureDepth > 0 && !string.IsNullOrEmpty(id)) CapturedSounds.Add(which + ":" + id);
        }

        internal static void ClientPlaySounds(string list)
        {
            if (!CoopWorld.ClientActive || string.IsNullOrEmpty(list) || AudioManager.Instance == null) return;
            foreach (var entry in list.Split(';'))
            {
                int cut = entry.IndexOf(':');
                if (cut <= 0) continue;
                string id = entry.Substring(cut + 1);
                try
                {
                    switch (entry.Substring(0, cut))
                    {
                        case "1": AudioManager.Instance.Play(id); break;
                        case "3": AudioManager.Instance.Play3(id); break;
                        default: AudioManager.Instance.Play2(id); break;
                    }
                }
                catch { }
            }
        }

        internal static void RestoreButton(MachineryButton button, Action cb)
        {
            if (cb != null && ButtonCallback != null) ButtonCallback.SetValue(button, cb);
        }

        internal static bool ClientRadio(MachineryRadioButton radio, bool on, bool notify)
        {
            if (!notify || !Intercepts || radio.isOn == on || !Locate(radio, out var at)) return false;
            RadioHoldUntil[at.MachineId] = Time.unscaledTime + 2f;
            Send(radio, at, WidgetOp.Radio, on ? 1f : 0f);
            return true;
        }

        internal static bool ClientSlider(MachinerySlider slider, float value, bool notify)
        {
            if (!notify || !Intercepts || !Locate(slider, out var at)) return false;
            Send(slider, at, WidgetOp.Slider, value);
            LocalOpUntil[at.MachineId] = Time.unscaledTime + 2f;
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
            LocalOpUntil[at.MachineId] = Time.unscaledTime + 2f;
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

        internal enum ItemActionKind
        {
            Activate = 1, StartFermentation = 2, SetTag = 3,
            // 0.2.0（见 ItemUse）
            ScanOp = 4,            // 扫描仪/试纸的匹配、质问：C=ItemUse.ScanOp
            LabelSet = 5,          // 红标签机：C=特征序号, D=下拉序号（-1=重复上次）, S=类别\u0001成色 id
            ScratchStart = 7,      // 刮刮乐第一下刮
            ScratchSlot = 8,       // 刮刮乐刮开一格：C=格（1-3）
            MindApply = 9,         // 思维重编程器换天赋：S=天赋 id
            HopperRun = 10,        // 入料斗"立即转移"
            OutletRun = 11,        // 出料斗"立即转移"
            UnloadAll = 12,        // 右键"全部取出"：C=1 跳过固定的
            AppraisalEstimate = 13,// 鉴定服务估价：C=价格
            // 1.0（见 NewMachines）
            ReactorSpend = 14,     // 反应堆升级窗口点节点：S=节点 id
            ChipActivate = 15,     // 可编程打印芯片启用配方：S=配方 id
            ChipDelete = 16,       // 可编程打印芯片删除配方：S=配方 id
            ChipScanAll = 17,      // 可编程打印芯片"扫描全部"
            RuinedPopulate = 18,   // 废墟机器第一次打开，生成零件
            StashOpen = 19,        // 隐藏储物箱第一次打开，生成战利品
        }

        /// <summary>"使用"这件物品是否交给主机（0.2.0 起默认交给主机，只打开本机界面的留在本地，见 ItemUse.ActivateOnHost）。</summary>
        internal static bool ActivateOnHost(GameItem item) => ItemUse.ActivateOnHost(item);

        internal static bool ClientActivate(GameItem item)
        {
            if (!Intercepts || !ActivateOnHost(item)) return false;
            CoopWorld.SendRequest(RequestKind.ItemAction, a: item.uniqueId, b: (int)ItemActionKind.Activate);
            // 本机先播一下使用的声音（原版激活最后也是播这个），结果等主机的同步
            try { AudioManager.Instance?.TryPlayOne(item.soundActivate); } catch { }
            return true;
        }

        internal static bool ClientStartFermentation(GameItem item)
        {
            if (!Intercepts || item == null) return false;
            CoopWorld.SendRequest(RequestKind.ItemAction, a: item.uniqueId, b: (int)ItemActionKind.StartFermentation);
            return true;
        }

        // ── 设置窗口里改的标签：储物协调器的预设、料斗的设置、储物舱的标签名，客机在本机改完把标签转给主机 ──
        // 这些窗口（游戏的自定义窗口）在本机打开、本机改，改动最后都落在物品的标签上。以前只改了客机自己的（用户 2026-11-27 让排查所有机器）
        internal static bool ForwardingTags;

        private static bool ForwardTag(GameItem item, string tag)
        {
            if (ForwardingTags) return true;
            if (string.IsNullOrEmpty(tag)) return false;
            if (tag.StartsWith("HOPPER_") || tag.StartsWith("STORAGE_COORDINATOR_") || tag == "STORAGE_TAB_NAMES_STRING") return true;
            // 客机本机改、以前没转给主机、过一会儿又被主机改回去的小标签：
            // 固定物品、黑灯切换目标、书翻到第几页、Lou 的玩具箱"打开过"
            switch (tag)
            {
                case "PINNED_TAG": case "LAMP_TARGET_TAG": case "CURRENT_BOOK_PAGE": case "OPENED_TAG": return true;
                // 工具在客机本地用时改的：蓝标签机的自定义名字、X 光扫过的补给箱、AquaScan 上次扫描结果
                case "CUSTOM_NAME_TAG": case "LOOT_CRATE_SCANNED_TAG": case "LAST_SCAN_RESULT_TAG": return true;
                // 1.0：缺货告示牌的设置窗口（客机本机打开，关掉的商人列表存在这个标签里）
                case "OUT_OF_STOCK_SIGN_OFF_STRING": return true;
            }
            return false;
        }

        internal static void ClientTagChanged(GameItem item, string tag)
        {
            if (!Intercepts || item == null || !ForwardTag(item, tag)) return;
            TagState t;
            try { t = item.GetTagReadonly(tag); } catch { return; }
            if (t == null) return;
            string value = string.Join("\u0001", new[]
            {
                t.valueEnabled ? "1" : "0", t.valueInt.ToString(), t.valueLong.ToString(),
                t.valueFloat.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                t.valueDouble.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                t.valueBool ? "1" : "0", t.GetString() ?? "",
            });
            CoopWorld.SendRequest(RequestKind.ItemAction, a: item.uniqueId, b: (int)ItemActionKind.SetTag, s: tag + "\u0002" + value);
        }

        private static void HostSetTag(GameItem item, string payload)
        {
            int cut = payload.IndexOf('\u0002');
            if (cut <= 0) return;
            string tag = payload.Substring(0, cut);
            var v = payload.Substring(cut + 1).Split('\u0001');
            if (v.Length < 7) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            // 1.0：固定 / 取消固定要走游戏的 SetPinned（后柜台的物品取消固定时游戏会当成刚放上来，开始议价）
            if (tag == "PINNED_TAG") { ItemPinHelper.SetPinned(item, v[0] == "1"); return; }
            item.ModifyTag(tag, s =>
            {
                if (int.TryParse(v[1], out int i)) s.SetInt(i);
                if (long.TryParse(v[2], out long l)) s.SetLong(l);
                if (float.TryParse(v[3], System.Globalization.NumberStyles.Float, inv, out float f)) s.SetFloat(f);
                if (double.TryParse(v[4], System.Globalization.NumberStyles.Float, inv, out double d)) s.SetDouble(d);
                s.SetBool(v[5] == "1");
                s.SetString(string.Join("\u0001", v, 6, v.Length - 6));
                if (v[0] == "1") s.Enable(); else s.Disable();
            });
            // 改标签的同时游戏还换了图的：主机这边也换（以前只改了标签，图没换，主机发回状态时又把客机的图改回旧的）
            try
            {
                if (tag == "HOPPER_COLOR_INT" && int.TryParse(v[1], out int color)) HopperHelper.SetColor(item, color);
                else if (tag == "LAMP_TARGET_TAG") BlackLampHelper.RefreshLampSprite(item);
            }
            catch (Exception e) { CoopLog.Warn($"按标签 {tag} 刷新物品图片出错: {e.Message}"); }
        }

        internal static void HostHandle(RequestMsg req)
        {
            if (req.Kind == RequestKind.ItemAction)
            {
                var it = CoopWorld.FindItem(req.A);
                if (it == null) { CoopLog.Warn($"P2 的物品操作无效：物品 {req.A} 不存在"); return; }
                try
                {
                    using (CoopWorld.Apply())
                    {
                        switch ((ItemActionKind)req.B)
                        {
                            case ItemActionKind.Activate:
                                if (!it.MayActivateSlotItem() || !it.CanActivateSlotItem()) { CoopLog.Info($"P2 激活 {it.identifier} 被拒绝（主机这边不能用）"); break; }
                                ItemUse.HostConfirmedActivate = req.C == 1;
                                try { it.ActivateSlotItem(); }
                                finally { ItemUse.HostConfirmedActivate = false; }
                                break;
                            case ItemActionKind.StartFermentation: WineHelper.StartFermentation(it); break;
                            case ItemActionKind.SetTag: HostSetTag(it, req.S ?? ""); break;
                            default:
                                if (!ItemUse.HostAction(it, req)) CoopLog.Warn($"未知的物品操作 {req.B}");
                                break;
                        }
                    }
                    ItemSync.SweepSoon();
                    CoopLog.Info($"P2 对 {it.identifier}#{it.uniqueId} 做了 {(ItemActionKind)req.B}");
                }
                catch (Exception e) { CoopLog.Error($"执行 P2 的物品操作 {(ItemActionKind)req.B}（{it.identifier}）出错: {e}"); }
                return;
            }
            if (req.Kind == RequestKind.ChemSelect)
            {
                var m = CoopWorld.FindItem(req.A);
                if (m == null || m.identifier != "chem_finisher" || ChemFinisherRecipe.GetRecipeById(req.S) == null)
                {
                    CoopLog.Warn($"P2 选的配方无效：机器 {req.A}，配方 {req.S}");
                    return;
                }
                using (CoopWorld.Apply()) m.ModifyTag("SELECTED_CHEM_ID_TAG", s => s.Enable().SetString(req.S));
                CoopLog.Info($"P2 把化学精加工机#{m.uniqueId} 设成 {req.S}");
                return;
            }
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
                ItemSync.SweepSoon();   // 不等定时扫描，马上把机器的新状态发给客机
                if (op != WidgetOp.Slider && op != WidgetOp.Range)
                    CoopLog.Info($"P2 操作了 {machine.identifier}#{machine.uniqueId} 的第 {req.B} 个控件（{op}）");
            }
            catch (Exception e) { CoopLog.Error($"执行 P2 的机器操作出错（{machine.identifier}，{op}）: {e}"); }
        }

        // ───────────── 客机：开着的机器窗口每秒刷新显示 ─────────────
        // 游戏把机器界面的刷新（温度、目标温度、配方名……）写在每秒执行一次的物品逻辑里，那段逻辑在客机上关掉了（会和主机重复执行），
        // 所以客机的加热板一直显示刚载入时的值，看起来调不动（用户 2026-11-27）。这里只刷新显示，不做加热这类逻辑。

        private static float _nextUiTick;
        private static readonly Dictionary<int, float> RadioHoldUntil = new Dictionary<int, float>();
        private static bool _uiTickWarned;

        // 要每秒刷新的机器（加热板、化学精加工机、自动屠宰机、基因扫描仪），每 10 秒重新找一次
        private static readonly List<GameItem> UiTickItems = new List<GameItem>();
        private static float _nextUiScan;

        internal static void ClientUiTick()
        {
            if (CoopWorld.ClientActive) ReplaySkippedRefreshes();
            if (!CoopWorld.ClientActive || Time.unscaledTime < _nextUiTick) return;
            _nextUiTick = Time.unscaledTime + 1f;
            if (Time.unscaledTime >= _nextUiScan)
            {
                _nextUiScan = Time.unscaledTime + 10f;
                UiTickItems.Clear();
                CoopWorld.ForEachItem((item, inv, r) =>
                {
                    switch (item.identifier)
                    {
                        case "heating_plate": case "chem_finisher": case "auto_butcher": case "gene_scanner":
                            UiTickItems.Add(item); break;
                    }
                });
            }
            bool geneScanner = false;
            foreach (var item in UiTickItems)
            {
                if (item == null) continue;
                if (item.identifier == "gene_scanner")
                {
                    // 基因扫描仪开着时，物品提示里显示基因信息（游戏在每秒的物品逻辑里设这个标志，客机上那段关掉了）
                    try { if (item.GetTagReadonly("IS_ITEM_TOGGLE_ON_TAG").valueEnabled) geneScanner = true; } catch { }
                    continue;
                }
                // 换日、物品重建后名单里可能留着已经销毁的旧物品：跳过，并且马上重新找一遍
                PixelWindow w;
                bool visible;
                try { w = item.contentWindow; visible = w != null && w.IsVisible(); }
                catch { _nextUiScan = 0f; continue; }
                if (!visible) continue;
                try
                {
                    // 化学精加工机的每秒逻辑只改界面文字（配方名、状态），可以直接用；加热板的会加热，只照着刷新显示
                    // 化学精加工机、自动屠宰机的每秒逻辑只改界面（文字、粘贴按钮），可以直接用；加热板的会加热，只照着刷新显示
                    if (item.identifier == "heating_plate") RefreshHeatingPlate(item, w);
                    else { using (CoopWorld.Apply()) item.onOneSecondItemFunc?.Invoke(item, item.parentInventory, null); }
                }
                catch (Exception e)
                {
                    if (!_uiTickWarned) { _uiTickWarned = true; CoopLog.Warn($"刷新机器界面 {item.identifier} 出错: {e.Message}"); }
                }
            }
            try { if (PlayerStore.Instance != null) PlayerStore.Instance.isGeneScannerScanning = geneScanner; } catch { }
        }

        /// <summary>和加热板自己的每秒刷新里显示的部分一样（MachineHeatingPlate 的 onOneSecondItemFunc），不改标签、不加热。</summary>
        private static void RefreshHeatingPlate(GameItem item, PixelWindow w)
        {
            if (!(w.childElement is MachineryPanelRow row)) return;
            int state = item.GetTagReadonly("HEATING_PLATE_STATE").GetInt();
            bool hold = RadioHoldUntil.TryGetValue(item.uniqueId, out float until) && Time.unscaledTime < until;
            if (!hold && row.GetPanel("control")?.content is MachineryRadioList modes && state >= 0 && state <= 2 && modes.selected != state)
                modes.Select(state);
            if (row.GetPanel("target")?.content is MachineryStack target && target.elements.Count >= 3)
            {
                bool adjustable = MachineBlender.GetUpgradeCount(item) >= 2;
                foreach (int i in new[] { 0, 2 })
                    if (target.elements[i] is MachineryButton b) { if (adjustable) b.Show(); else b.Hide(); }
                if (target.elements[1] is MachineryText t)
                    t.SetText(MetaHelper.FormatTemperature(item.GetTagReadonly("CURRENT_TARGET_TEMP").GetInt()));
            }
            if (row.GetPanel("temp")?.content is MachineryText tempLabel)
            {
                var slot = (row.GetPanel("container")?.content as MachineryIntake)?.content as GameSlotInventory;
                tempLabel.SetText(slot?.childItem != null
                    ? MetaHelper.FormatTemperature((int)slot.childItem.GetTagReadonly("CONTAINER_TEMP_TAG").GetDouble())
                    : LocHelper.GetLocalizedMechanic("mech_heating_plate_temp_na"));
            }
        }

        // ───────────── 客机：主机改了机器之后刷新控件 ─────────────

        /// <summary>
        /// 机器的设置（温度、模式……）存在机器的标签里，控件只在读档时（onLoaded）从标签读一次。
        /// 客机收到主机改过的标签后调用一次，控件才会显示主机那边的值。
        /// </summary>
        // 客机刚在这台机器上做了操作：2 秒内不按主机的旧状态刷新控件（拖滑块时会来回跳）
        private static readonly Dictionary<int, float> LocalOpUntil = new Dictionary<int, float>();
        // 保护期内收到了主机的新状态、跳过了刷新的机器：保护期结束后补一次
        private static readonly Dictionary<int, float> ReplayAfter = new Dictionary<int, float>();
        private static readonly List<int> ReplayDue = new List<int>();

        private static void ReplaySkippedRefreshes()
        {
            if (ReplayAfter.Count == 0) return;
            float now = Time.unscaledTime;
            ReplayDue.Clear();
            foreach (var kv in ReplayAfter) if (now >= kv.Value) ReplayDue.Add(kv.Key);
            foreach (int id in ReplayDue)
            {
                ReplayAfter.Remove(id);
                if (LocalOpUntil.TryGetValue(id, out float until) && now < until) { ReplayAfter[id] = until; continue; }
                var item = CoopWorld.FindItem(id);
                if (item != null) AfterStateApplied(item);
            }
        }

        internal static void AfterStateApplied(GameItem item)
        {
            if (item == null) return;
            NewMachines.AfterStateApplied(item);
            PixelWindow window;
            PixelElement root;
            try { window = item.contentWindow; root = window?.childElement; }
            catch { return; }
            if (window == null) return;
            try
            {
                using (CoopWorld.Apply())
                {
                    bool busy = LocalOpUntil.TryGetValue(item.uniqueId, out float until) && Time.unscaledTime < until;
                    if (root is MachineryPanelRow && item.onLoaded != null && !busy) item.onLoaded(item);
                    // 客机刚操作过（拖滑块）时跳过了这次刷新：主机的结果往往就在这 2 秒里回来，之后再没有东西触发刷新，
                    // 滑块旁边的数字（饲料机目标 %、自动屠宰机的体重/年龄/保留数）就停在旧值。记下来，保护期过了补一次
                    if (root is MachineryPanelRow && item.onLoaded != null && busy) ReplayAfter[item.uniqueId] = until;
                    // 自动售货机、饮水机：现金数只在打开窗口时显示一次
                    if ((item.identifier == "vending_machine" || item.identifier == "vending_fountain") && window.IsVisible()) window.openCallback?.Invoke();
                    // 储物舱：标签名
                    if (item.identifier.StartsWith("storage_bay") || item.identifier == "hypertech_bay") StorageExpansionHelper.InitTabNames(item);
                    // 加热板：主机的新状态一到就刷新显示，不等每秒的刷新
                    if (item.identifier == "heating_plate" && window.IsVisible()) RefreshHeatingPlate(item, window);
                }
            }
            catch (Exception e) { CoopLog.Warn($"刷新机器 {item.identifier} 的控件出错: {e.Message}"); }
        }
    }

    // ═════════════ 补丁（只在客机联机时起作用） ═════════════

    [HarmonyPatch(typeof(MachineryButton), "OnSelect")]
    internal static class Machine_Button
    {
        private static void Prefix(MachineryButton __instance, out Action __state)
        {
            __state = MachineSync.ClientButton(__instance);
            // 主机自己按机器按钮：期间播的声音发给客机
            if (CoopSession.IsHost && CoopWorld.HostActive && !CoopWorld.Applying) MachineSync.BeginSoundCapture();
        }

        private static void Postfix(MachineryButton __instance, Action __state)
        {
            MachineSync.RestoreButton(__instance, __state);
            if (CoopSession.IsHost && CoopWorld.HostActive && !CoopWorld.Applying) MachineSync.EndSoundCapture();
            MachineSync.HostLocalWidgetUsed(__instance);
        }
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.Play))]
    internal static class Machine_Sound1
    {
        private static void Postfix(string identifier) => MachineSync.OnSoundPlayed(1, identifier);
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.Play2))]
    internal static class Machine_Sound2
    {
        private static void Postfix(string identifier) => MachineSync.OnSoundPlayed(2, identifier);
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.Play3))]
    internal static class Machine_Sound3
    {
        private static void Postfix(string identifier) => MachineSync.OnSoundPlayed(3, identifier);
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

    // 化学精加工机的配方菜单（在客机本机打开）：选好的配方请主机设到机器上；本机也照样设一下，界面马上有反应
    [HarmonyPatch(typeof(ChemFinisherUIManager), nameof(ChemFinisherUIManager.OnChemRecipeSelected))]
    internal static class Machine_ChemSelect
    {
        private static void Prefix(ChemFinisherUIManager __instance, string identifier)
        {
            if (!ItemSync.ClientInterceptsMoves || __instance.currentItem == null) return;
            CoopWorld.SendRequest(RequestKind.ChemSelect, a: __instance.currentItem.uniqueId, s: identifier);
        }
    }

    // "使用"物品：默认由主机做，只打开本机界面的留在本地（见 ItemUse）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.ActivateSlotItem))]
    internal static class Machine_Activate
    {
        private static bool Prefix(GameItem __instance, out GameInventory __state)
        {
            __state = __instance?.parentInventory;
            if (MachineSync.ClientActivate(__instance)) return false;
            // 留在本地执行：记下是哪件（化学补给箱的确认框要用）
            if (ItemUse.ClientIntercepts) ItemUse.ClientActivating = __instance;
            return true;
        }

        private static void Postfix(GameItem __instance, GameInventory __state, bool __runOriginal)
        {
            ItemUse.ClientActivating = null;
            // 主机自己用了物品：物品原来所在的格子（物品可能已经用掉了）和它自己当帧发给客机
            if (__runOriginal && CoopSession.IsHost && !CoopWorld.Applying) { ItemSync.MarkDirty(__state); ItemSync.MarkDirty(__instance); }
        }
    }

    // 葡萄酒瓶开始发酵（本机检查通过后）：由主机做（会用掉原料、关掉窗口）
    [HarmonyPatch(typeof(WineHelper), nameof(WineHelper.StartFermentation))]
    internal static class Machine_WineStart
    {
        private static bool Prefix(GameItem item) => !MachineSync.ClientStartFermentation(item);
    }

    // 设置窗口里改的标签转给主机（储物协调器预设、料斗设置、储物舱标签名）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.ModifyTag), new[] { typeof(string), typeof(Action<TagState>), typeof(bool) })]
    internal static class Machine_TagChanged
    {
        private static void Postfix(GameItem __instance, string tagName) => MachineSync.ClientTagChanged(__instance, tagName);
    }

    // EnableTag / DisableTag 不经过 ModifyTag（储物舱标签名全部清空、饲料机清空时的朊病毒标记走的是 DisableTag），一起转
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.EnableTag), new[] { typeof(string), typeof(bool) })]
    internal static class Machine_TagEnabled
    {
        private static void Postfix(GameItem __instance, string tagName, bool __result) { if (__result) MachineSync.ClientTagChanged(__instance, tagName); }
    }

    [HarmonyPatch(typeof(GameItem), nameof(GameItem.DisableTag), new[] { typeof(string), typeof(bool) })]
    internal static class Machine_TagDisabled
    {
        private static void Postfix(GameItem __instance, string tagName, bool __result) { if (__result) MachineSync.ClientTagChanged(__instance, tagName); }
    }

    // 客机应用主机的移动时会触发机器自己的"放进来"钩子：饲料机开着自动搅拌时会在客机本地宰杀（带随机）、销毁物品；
    // 料斗设了"放入/移动时转移"时会在下一帧又往主机发一遍移动请求。这些都只该在主机上发生
    [HarmonyPatch(typeof(MachineFeedDispenser), "OnItemInserted")]
    internal static class Machine_FeedInserted
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    [HarmonyPatch(typeof(HopperHelper), "Watch")]
    internal static class Machine_HopperWatch
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    [HarmonyPatch(typeof(HopperHelper), "Schedule")]
    internal static class Machine_HopperSchedule
    {
        private static bool Prefix() => !CoopWorld.ClientActive;
    }

    // 饲料机"清空"、自动屠宰机"粘贴设置"：本机执行（马上看到），执行期间改的标签全部转给主机
    [HarmonyPatch(typeof(MachineFeedDispenser), nameof(MachineFeedDispenser.EmptyStorage))]
    internal static class Machine_FeedEmpty
    {
        private static void Prefix() { if (ItemSync.ClientInterceptsMoves) MachineSync.ForwardingTags = true; }
        private static void Postfix() => MachineSync.ForwardingTags = false;
    }

    [HarmonyPatch(typeof(MachineAutoButcher), nameof(MachineAutoButcher.PasteSettings))]
    internal static class Machine_ButcherPaste
    {
        private static void Prefix() { if (ItemSync.ClientInterceptsMoves) MachineSync.ForwardingTags = true; }
        private static void Postfix() => MachineSync.ForwardingTags = false;
    }

    // 物品开关（机器电源、喂食器自动搅拌等）
    [HarmonyPatch(typeof(GameItem), nameof(GameItem.ToggleSlotItem))]
    internal static class Machine_Toggle
    {
        private static bool Prefix(GameItem __instance) => !MachineSync.ClientToggle(__instance);

        private static void Postfix(GameItem __instance, bool __runOriginal)
        {
            if (__runOriginal && CoopSession.IsHost && !CoopWorld.Applying) ItemSync.MarkDirty(__instance);
        }
    }
}
