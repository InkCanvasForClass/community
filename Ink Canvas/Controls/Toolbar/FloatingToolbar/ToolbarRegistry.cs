using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;
using Ink_Canvas.Plugins;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Controls.Toolbar.FloatingToolbar
{
    public static class ToolbarRegistry
    {
        /// <summary>
        /// 是否给工具栏组件显隐加过渡动画。
        /// 尊重「禁止工具栏动画」设置：关掉时一律瞬间切换，保证低端设备与
        /// 用户明确要求"不要动画"时没有额外开销。
        /// </summary>
        private static bool _animateVisibilityChange = true;

        /// <summary>根面板的排列方向，<see cref="Populate"/> 时记录。</summary>
        private static Orientation _rootOrientation = Orientation.Horizontal;

        /// <summary>
        /// 下一次 <see cref="UpdateVisibilityByMode"/> 是否跳过动画（重建工具栏后第一次同步用）。
        /// </summary>
        /// <remarks>
        /// 重建时所有组件都先按"可见"建出来，真实显隐要等紧接着的第一次同步才纠正。
        /// 如果那次同步带动画，用户会看到启动瞬间"图标冒出来又缩回去"。
        /// 首轮直接瞬时落定，之后的变化才值得有动画。
        /// </remarks>
        private static bool _skipAnimationOnNextSync;

        /// <summary>
        /// 这个面板是不是竖排（决定组件显隐时沿哪个轴让位、沿哪个轴滑入）。
        /// </summary>
        /// <remarks>
        /// 根面板在 XAML 里是 ikw:SimpleStackPanel，不保证是 StackPanel 的派生类。
        /// 认不出来就退回 <see cref="Populate"/> 记下的朝向，
        /// 免得竖排工具栏悄悄退化成横排动画。
        /// </remarks>
        private static bool IsVerticalPanel(Panel panel)
        {
            if (panel is StackPanel stackPanel)
            {
                return stackPanel.Orientation == Orientation.Vertical;
            }
            if (panel is Ink_Canvas.Controls.SpacingStackPanel spacingPanel)
            {
                return spacingPanel.Orientation == Orientation.Vertical;
            }

            return _rootOrientation == Orientation.Vertical;
        }

        /// <summary>设置组件显隐是否播放过渡动画（对应「禁止工具栏动画」的取反）。</summary>
        public static void SetVisibilityAnimationEnabled(bool enabled)
        {
            _animateVisibilityChange = enabled;
            _inkeysAnimator.AnimationEnabled = enabled;
        }

        // ───────────────────────── 动画轨迹日志（排障用） ─────────────────────────
        //
        // 动画出问题时最贵的成本是"猜哪条分支跑了"。这里把决策点写成一行行轨迹，
        // 默认关闭，只在程序根目录出现 toolbar_motion_trace.flag 时落盘：
        // 用户复现一次，日志里就能读到这一轮走了哪条路径、跨度补间被谁撤销。
        private static int _motionTraceState; // 0=未探测 1=开 2=关

        private static bool MotionTraceEnabled()
        {
            int state = _motionTraceState;
            if (state == 0)
            {
                state = 2;
                try
                {
                    if (File.Exists(Path.Combine(App.RootPath, "toolbar_motion_trace.flag"))) state = 1;
                }
                catch
                {
                    // 读不到就按"关"处理：轨迹日志绝不该影响动画本身
                }
                _motionTraceState = state;
            }
            return state == 1;
        }

        // 轨迹日志攒批再落盘：LogHelper 每写一行要抓一次 StackTrace、重开一次文件、
        // 还要扫一遍 Logs 目录算大小，实测 9~10ms/行。一次模式切换会打二十多行，
        // 结果同步本身被日志拖到 230ms，用户看到的就是"切一下卡半秒"。
        // 现在一行只是往缓冲里追加，整批一次写，成本从 N×9ms 变成 ~9ms。
        private static readonly System.Text.StringBuilder _motionTracePending =
            new System.Text.StringBuilder(4096);
        private static bool _motionTraceFlushQueued;

        internal static void MotionTrace(string message)
        {
            AnimationLog.LogToolbar("motion", message);
            if (!MotionTraceEnabled()) return;
            _motionTracePending.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" [ToolbarMotion] ").Append(message).Append('\n');
            ScheduleMotionTraceFlush();
        }

        private static void ScheduleMotionTraceFlush()
        {
            if (_motionTraceFlushQueued) return;
            _motionTraceFlushQueued = true;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                _motionTraceFlushQueued = false;
                FlushMotionTrace();
                return;
            }
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { _motionTraceFlushQueued = false; FlushMotionTrace(); }));
        }

        private static void FlushMotionTrace()
        {
            if (_motionTracePending.Length == 0) return;
            string text = _motionTracePending.ToString();
            _motionTracePending.Clear();
            LogHelper.WriteLogToFile(text.TrimEnd(), LogHelper.LogType.Info);
        }

        /// <summary>日志里的槽位：组件在父面板里的下标，用来区分一串同名按钮。</summary>
        private static string SlotOf(FrameworkElement element)
        {
            if (element?.Parent is Panel panel)
            {
                int index = panel.Children.IndexOf(element);
                if (index >= 0) return index.ToString();
            }

            return "-";
        }

        /// <summary>日志里的元素标签：Name → ToolTip → 类型名（组件大多没有 Name）。</summary>
        private static string Describe(FrameworkElement element)
        {
            if (element == null) return "<null>";
            if (!string.IsNullOrEmpty(element.Name)) return element.Name;
            if (element.ToolTip is string tip && tip.Length > 0)
            {
                return tip.Length <= 12 ? tip : tip.Substring(0, 12);
            }
            return element.GetType().Name;
        }

        /// <summary>
        /// 找到承载工具栏的 MainWindow。
        /// </summary>
        /// <remarks>
        /// 工具栏视树已搬到 FloatingToolbarWindow，按钮的 Window.GetWindow 不再返回 MainWindow；
        /// 那里只挂了一层从属窗口，主持人仍然是它的 Owner。
        /// </remarks>
        internal static MainWindow FindOwningMainWindow(FrameworkElement element)
        {
            if (Window.GetWindow(element) is MainWindow mw) return mw;
            if (Window.GetWindow(element) is FloatingToolbarWindow floating && floating.Owner is MainWindow owner) return owner;
            return Application.Current?.MainWindow as MainWindow;
        }

        private static readonly InkeysToolbarAnimator _inkeysAnimator = CreateInkeysAnimator();

        private static InkeysToolbarAnimator CreateInkeysAnimator()
        {
            var animator = new InkeysToolbarAnimator();
            animator.FrameAdvanced += InvokeExtentFrame;
            animator.Settled += RaiseExtentSettled;
            return animator;
        }

        internal static InkeysToolbarAnimator Animator => _inkeysAnimator;

        /// <summary>立刻将进行中的工具栏动画（含换边关键帧）落定到终态。</summary>
        public static void SettleExtentAnimations(Panel rootPanel)
        {
            _inkeysAnimator.SettleImmediately();
        }

        /// <summary>工具栏跨度/显隐/换边动画落定后触发一次。</summary>
        public static event Action ExtentSettled;

        /// <summary>整批工具栏动画落定后触发，供高亮等跟随者读取最终按钮坐标。</summary>
        internal static event Action MotionSettled;

        /// <summary>工具栏动画每帧推进后触发，供居中派生根节点等逐帧跟随者订阅。</summary>
        public static event Action ExtentFrame;

        private static void RaiseExtentSettled()
        {
            try
            {
                ExtentSettled?.Invoke();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 跨度变化回调失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            NotifyMotionSettled();
        }

        private static void NotifyMotionSettled()
        {
            if (IsMotionActive) return;
            try
            {
                MotionSettled?.Invoke();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 动画落定回调失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private static void InvokeExtentFrame()
        {
            try
            {
                ExtentFrame?.Invoke();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 跨度逐帧回调失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        internal static bool StartSideSwitch(
            Panel rootPanel,
            bool nextHeadAtEnd,
            bool mirrorContent,
            Action onMidpointFlip,
            Action onCompleted)
            => _inkeysAnimator.StartSideSwitch(rootPanel, nextHeadAtEnd, mirrorContent, onMidpointFlip, onCompleted);

        internal static void CancelSideSwitch()
            => _inkeysAnimator.CancelSideSwitch();

        internal static void TriggerHeadClickPulse(FrameworkElement head)
            => _inkeysAnimator.TriggerHeadClickPulse(head);

        internal static bool TryGetAnimatedEnvelope(out double relativeMin, out double relativeMax)
            => _inkeysAnimator.TryGetAnimatedEnvelope(out relativeMin, out relativeMax);

        internal static double PredictMaxHalfExtent(bool vertical)
            => _inkeysAnimator.PredictMaxHalfExtent(vertical);

        internal static double MaximumPossibleExtent => _inkeysAnimator.MaximumPossibleExtent;
        internal static double LastExpandedTotalExtent => _inkeysAnimator.LastExpandedTotalExtent;
        internal static double LastExpandedContentExtent => _inkeysAnimator.LastExpandedContentExtent;
        internal static bool IsSideSwitching => _inkeysAnimator.IsSideSwitching;
        public static bool IsExtentAnimating => _inkeysAnimator.IsExtentAnimating;
        public static bool IsMotionActive => _inkeysAnimator.IsAnimating;
        internal static double PredictedExpansionExtentDelta(bool vertical) => _inkeysAnimator.PredictedExpansionExtentDelta(vertical);
        public static bool IsElementHiding(FrameworkElement element) => _inkeysAnimator.IsElementHiding(element);
        public static bool IsElementMoving(FrameworkElement element) => _inkeysAnimator.IsElementMoving(element);
        internal static double GetExitingVisualExtent(bool vertical) => 0.0;
        internal static double GetEnteringVisualExtent(bool vertical) => 0.0;

        private static List<IToolbarItem> _items;
        private static readonly List<PluginToolbarItemInfo> _pluginItems = new List<PluginToolbarItemInfo>();
        internal const string InjectedTag = "ToolbarRegistryInjected";
        internal const string ContentBorderTag = "ToolbarContentBorder";
        internal const string SelectionCanvasTag = "ToolbarSelectionCanvas";
        internal const string SelectionBGTag = "ToolbarSelectionBG";
        internal const string IndicatorBarTag = "ToolbarIndicatorBar";
        internal const string ContentPanelTag = "ToolbarContentPanel";

        private static readonly string ConfigSubDir = Path.Combine("Configs", "ToolbarConfigs");

        public static readonly DependencyProperty HidingRulesetProperty =
            DependencyProperty.RegisterAttached("HidingRuleset", typeof(ToolbarRuleset), typeof(ToolbarRegistry),
                new PropertyMetadata(null));

        public static void SetHidingRuleset(FrameworkElement element, ToolbarRuleset value)
            => element.SetValue(HidingRulesetProperty, value);

        public static ToolbarRuleset GetHidingRuleset(FrameworkElement element)
            => (ToolbarRuleset)element.GetValue(HidingRulesetProperty);

        public static readonly DependencyProperty PreventHideOnDragClickProperty =
            DependencyProperty.RegisterAttached("PreventHideOnDragClick", typeof(bool), typeof(ToolbarRegistry),
                new PropertyMetadata(false));

        public static void SetPreventHideOnDragClick(FrameworkElement element, bool value)
            => element.SetValue(PreventHideOnDragClickProperty, value);

        public static bool GetPreventHideOnDragClick(FrameworkElement element)
            => (bool)element.GetValue(PreventHideOnDragClickProperty);

        public static readonly DependencyProperty IsContentCollapsedByUserProperty =
            DependencyProperty.RegisterAttached("IsContentCollapsedByUser", typeof(bool), typeof(ToolbarRegistry),
                new PropertyMetadata(false));

        public static void SetIsContentCollapsedByUser(FrameworkElement element, bool value)
            => element.SetValue(IsContentCollapsedByUserProperty, value);

        public static bool GetIsContentCollapsedByUser(FrameworkElement element)
            => (bool)element.GetValue(IsContentCollapsedByUserProperty);

        public static readonly DependencyProperty UseRedStyleProperty =
            DependencyProperty.RegisterAttached("UseRedStyle", typeof(bool), typeof(ToolbarRegistry),
                new PropertyMetadata(false));

        public static void SetUseRedStyle(FrameworkElement element, bool value)
            => element.SetValue(UseRedStyleProperty, value);

        public static bool GetUseRedStyle(FrameworkElement element)
            => (bool)element.GetValue(UseRedStyleProperty);

        public static List<KeyValuePair<string, string>> AvailableConditions => new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("isAnnotating", Strings.GetString("ToolbarCondition_Annotating") ?? "Annotation mode"),
            new KeyValuePair<string, string>("isPPTMode", Strings.GetString("ToolbarCondition_PPTMode") ?? "PPT mode"),
            new KeyValuePair<string, string>("isContentCollapsedByUser", Strings.GetString("ToolbarCondition_Collapsed") ?? "Toolbar collapsed"),
            new KeyValuePair<string, string>("hasInk", Strings.GetStringOrFallback("ToolbarCondition_HasInk", "画布有墨迹"))
        };

        private static bool _isContentCollapsedByUser = false;

        public static bool IsContentCollapsedByUser
        {
            get => _isContentCollapsedByUser;
            set => _isContentCollapsedByUser = value;
        }

        #region Ruleset evaluation

        public static bool EvaluateRuleset(ToolbarRuleset ruleset, Dictionary<string, bool> context)
        {
            if (ruleset == null)
                return false;

            if (ruleset.Groups == null || ruleset.Groups.Count == 0)
            {
                ruleset.State = BoolToState(false);
                return false;
            }

            bool result = ruleset.Mode == ToolbarLogicalMode.And;

            foreach (var group in ruleset.Groups)
            {
                if (!group.IsEnabled)
                {
                    group.State = 0;
                    continue;
                }

                bool? groupResult = EvaluateGroup(group, context);
                group.State = BoolToState(groupResult);

                if (groupResult == null)
                    continue;

                bool gVal = groupResult.Value;
                if (!gVal && ruleset.Mode == ToolbarLogicalMode.And)
                {
                    result = false;
                    break;
                }
                if (gVal && ruleset.Mode == ToolbarLogicalMode.Or)
                {
                    result = true;
                    break;
                }
            }

            result ^= ruleset.IsReversed;
            ruleset.State = BoolToState(result);
            return result;
        }

        private static bool? EvaluateGroup(ToolbarRuleGroup group, Dictionary<string, bool> context)
        {
            if (group.Rules == null || group.Rules.Count == 0)
            {
                bool emptyResult = group.Mode == ToolbarLogicalMode.And;
                emptyResult ^= group.IsReversed;
                return emptyResult;
            }

            bool result = group.Mode == ToolbarLogicalMode.And;

            foreach (var rule in group.Rules)
            {
                if (string.IsNullOrEmpty(rule.ConditionId))
                {
                    rule.State = 0;
                    continue;
                }

                bool conditionMet = context.TryGetValue(rule.ConditionId, out var val) && val;
                bool ruleResult = conditionMet ^ rule.IsReversed;
                rule.State = BoolToState(ruleResult);

                if (!ruleResult && group.Mode == ToolbarLogicalMode.And)
                {
                    result = false;
                    break;
                }
                if (ruleResult && group.Mode == ToolbarLogicalMode.Or)
                {
                    result = true;
                    break;
                }
            }

            result ^= group.IsReversed;
            return result;
        }

        private static int BoolToState(bool? v) => v switch
        {
            true => 2,
            false => 1,
            null => 0
        };

        internal static ToolbarRuleset MigrateHidingRule(ToolbarHidingRule rule)
        {
            return rule switch
            {
                ToolbarHidingRule.AlwaysShow => ToolbarRuleset.AlwaysShow(),
                ToolbarHidingRule.AnnotationOnly => ToolbarRuleset.AnnotationOnly(),
                ToolbarHidingRule.PPTOnly => ToolbarRuleset.PPTOnly(),
                ToolbarHidingRule.PPTAnnotationOnly => ToolbarRuleset.PPTAnnotationOnly(),
                ToolbarHidingRule.AnnotationOrPPTGesture => ToolbarRuleset.AnnotationOnly(),
                _ => ToolbarRuleset.AlwaysShow()
            };
        }

        internal static ToolbarRuleset GetEffectiveRuleset(ToolbarComponentEntry entry)
        {
            if (entry.HidingRuleset != null)
                return entry.HidingRuleset;
            return MigrateHidingRule(entry.HidingRule);
        }

        #endregion

        public static IReadOnlyList<IToolbarItem> Discover()
        {
            if (_items != null) return _items;

            var itemType = typeof(IToolbarItem);
            _items = SharedToolbarComponents.CreateFloatingItems().ToList();
            _items.AddRange(Assembly.GetExecutingAssembly()
                .GetTypes()
                // 只选择可实例化且有公共无参构造函数的类型，避免 Activator.CreateInstance 抛出 MissingMethodException
                .Where(t => !t.IsAbstract && !t.IsInterface && itemType.IsAssignableFrom(t)
                            && t.GetConstructor(Type.EmptyTypes) != null)
                .Select(t =>
                {
                    try { return (IToolbarItem)Activator.CreateInstance(t); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"ToolbarRegistry: 实例化 {t.FullName} 失败: {ex.Message}", LogHelper.LogType.Warning);
                        return null;
                    }
                })
                .Where(i => i != null)
                .ToList());

            // 添加插件注册的工具栏项
            foreach (var pluginItem in _pluginItems)
            {
                _items.Add(new PluginToolbarItemWrapper(pluginItem));
            }

            return _items;
        }

        private static readonly string[] LibraryOrder =
        {
            "builtin.cursor",
            "builtin.pen",
            "builtin.select",
            "builtin.roaming",
            "builtin.eraser",
            "builtin.eraserByStrokes",
            "builtin.shapeDraw",
            "builtin.quickColorPalette",
            "builtin.clear",
            "builtin.undo",
            "builtin.redo",
            "builtin.cursorWithDel",
            "builtin.inkFreeze",
            "builtin.insertImage",
            "builtin.save",
            "builtin.open",
            "builtin.replay",
            "builtin.screenshot",
            "builtin.timer",
            "builtin.randomDraw",
            "builtin.singleDraw",
            "builtin.manual",
            "builtin.whiteboard",
            "builtin.videoBooth",
            "builtin.miniWhiteboard",
            "builtin.tools",
            "builtin.settings",
            "builtin.fold",
            "builtin.gesture",
            "builtin.exit",
            "builtin.separator",
            "builtin.group"
        };

        /// <summary>
        /// 设置页组件库使用的稳定顺序：先常用工具，再全局功能，最后布局辅助组件。
        /// 插件组件排在内置组件之后。
        /// </summary>
        public static IReadOnlyList<IToolbarItem> GetAvailableItems()
        {
            return Discover()
                .Where(item => SharedToolbarComponents.IsLibraryVisible(item.Id))
                .OrderBy(item => LibraryOrderOf(item.Id))
                .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static int LibraryOrderOf(string id)
        {
            var index = Array.FindIndex(LibraryOrder,
                candidate => string.Equals(candidate, id, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : int.MaxValue;
        }

        public static bool RegisterPluginItem(PluginToolbarItemInfo itemInfo, bool autoAddToActiveConfig = true)
        {
            if (itemInfo == null || string.IsNullOrEmpty(itemInfo.Id)) return false;
            if (_pluginItems.Any(item => string.Equals(item.Id, itemInfo.Id, StringComparison.OrdinalIgnoreCase))) return false;
            if (HasReplacementConflict(itemInfo)) return false;
            if (HasBuiltinReplacements(itemInfo) && itemInfo.ViewFactory == null)
            {
                LogHelper.WriteLogToFile(
                    $"ToolbarRegistry: 替换组件 [{itemInfo.Id}] 未提供 ViewFactory",
                    LogHelper.LogType.Warning);
                return false;
            }

            _pluginItems.Add(itemInfo);
            LogHelper.WriteLogToFile($"ToolbarRegistry: 插件注册工具栏项 [{itemInfo.Id}] (autoAddToActiveConfig={autoAddToActiveConfig})", LogHelper.LogType.Info);

            if (autoAddToActiveConfig && !HasBuiltinReplacements(itemInfo))
            {
                EnsurePluginItemInActiveConfig(itemInfo.Id);
            }

            if (_items != null)
            {
                _items.Add(new PluginToolbarItemWrapper(itemInfo));
            }
            return true;
        }

        private static bool HasBuiltinReplacements(PluginToolbarItemInfo itemInfo)
            => itemInfo?.ReplacesBuiltinItemIds?.Any(id => !string.IsNullOrWhiteSpace(id)) == true;

        private static bool HasReplacementConflict(PluginToolbarItemInfo itemInfo)
        {
            var requestedIds = new HashSet<string>(
                itemInfo.ReplacesBuiltinItemIds?.Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            if (requestedIds.Count == 0) return false;

            foreach (var registeredItem in _pluginItems)
            {
                if (registeredItem.ReplacesBuiltinItemIds?.Any(requestedIds.Contains) == true)
                {
                    LogHelper.WriteLogToFile(
                        $"ToolbarRegistry: 插件项 [{itemInfo.Id}] 与 [{registeredItem.Id}] 声明替换了同一个内置项",
                        LogHelper.LogType.Warning);
                    return true;
                }
            }

            return false;
        }

        private static ToolbarLayoutSettings ApplyPluginReplacements(ToolbarLayoutSettings layout)
        {
            if (layout?.Components == null || !_pluginItems.Any(HasBuiltinReplacements)) return layout;

            var result = new ToolbarLayoutSettings
            {
                Components = layout.Components.Select(CloneAndReplaceEntry).ToList()
            };
            return result;
        }

        private static ToolbarComponentEntry CloneAndReplaceEntry(ToolbarComponentEntry entry)
        {
            if (entry == null) return null;

            return new ToolbarComponentEntry
            {
                Id = ResolveReplacementId(entry.Id),
                InstanceId = entry.InstanceId,
                HidingRule = entry.HidingRule,
                ShowSeparateBorder = entry.ShowSeparateBorder,
                PreventHideOnDragClick = entry.PreventHideOnDragClick,
                Settings = entry.Settings == null ? null : new Dictionary<string, object>(entry.Settings),
                Children = entry.Children?.Select(CloneAndReplaceEntry).ToList(),
                HidingRuleset = entry.HidingRuleset?.Clone()
            };
        }

        private static string ResolveReplacementId(string itemId)
        {
            return FindPluginReplacement(itemId)?.Id ?? itemId;
        }

        private static void EnsurePluginItemInActiveConfig(string itemId)
        {
            EnsureDefaultConfigExists();

            var configName = SettingsManager.Settings?.ToolbarConfigName;
            if (string.IsNullOrWhiteSpace(configName))
                configName = "default";

            var layout = LoadActiveConfig() ?? CreateDefaultLayout();
            layout.Components ??= new List<ToolbarComponentEntry>();
            if (ContainsComponent(layout.Components, itemId)) return;

            layout.Components.Add(new ToolbarComponentEntry
            {
                Id = itemId,
                HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed()
            });
            SaveConfigFile(configName, layout);
            LogHelper.WriteLogToFile(
                $"ToolbarRegistry: 已将插件组件 [{itemId}] 加入当前配置 [{configName}]",
                LogHelper.LogType.Info);
        }

        private static bool ContainsComponent(IEnumerable<ToolbarComponentEntry> entries, string itemId)
        {
            foreach (var entry in entries ?? Enumerable.Empty<ToolbarComponentEntry>())
            {
                if (string.Equals(entry.Id, itemId, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (entry.Children != null && ContainsComponent(entry.Children, itemId))
                    return true;
            }
            return false;
        }

        public static IReadOnlyList<PluginToolbarItemInfo> GetPluginItems() => _pluginItems.AsReadOnly();

        internal static FrameworkElement CreatePluginReplacementView(string builtinItemId, PluginToolbarReplacementSurface surface)
        {
            var pluginItem = FindPluginReplacement(builtinItemId);
            if (pluginItem == null) return null;

            try
            {
                var adaptedView = pluginItem.ReplacementViewFactory?.Invoke(surface);
                if (adaptedView != null || surface != PluginToolbarReplacementSurface.ToolsMenu)
                    return adaptedView;

                var view = new PluginToolbarItemWrapper(pluginItem).BuildView(null);
                if (view != null)
                    pluginItem.ApplyOrientation?.Invoke(view, Orientation.Horizontal);
                return view;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"ToolbarRegistry: 构建替换组件 [{pluginItem.Id}] 失败: {ex.Message}",
                    LogHelper.LogType.Error);
                return null;
            }
        }

        internal static string GetPluginReplacementItemId(string builtinItemId)
            => FindPluginReplacement(builtinItemId)?.Id;

        private static PluginToolbarItemInfo FindPluginReplacement(string builtinItemId)
            => _pluginItems.FirstOrDefault(item => item.ReplacesBuiltinItemIds?.Any(id =>
                string.Equals(id, builtinItemId, StringComparison.OrdinalIgnoreCase)) == true);

        /// <summary>
        /// 注销插件注册的工具栏组件，断开对插件程序集中委托（ViewFactory 等）的引用。
        /// 热重载必需：这些委托只要还留在静态表里，插件 ALC 就永远卸载不掉。
        /// 只清注册表与已构建的 <see cref="_items"/> 缓存，不动用户的布局配置文件——
        /// 重载后同 Id 组件会重新注册，用户摆好的位置得以保留。
        /// </summary>
        public static bool UnregisterPluginItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return false;

            var removed = _pluginItems.RemoveAll(
                item => string.Equals(item.Id, itemId, StringComparison.OrdinalIgnoreCase)) > 0;

            // _items 里存的是包着 PluginToolbarItemInfo 的 wrapper，同样持有插件委托，必须一并移除。
            if (_items != null)
            {
                removed |= _items.RemoveAll(item => item is PluginToolbarItemWrapper
                                                    && string.Equals(item.Id, itemId, StringComparison.OrdinalIgnoreCase)) > 0;
            }

            if (removed)
                LogHelper.WriteLogToFile($"ToolbarRegistry: 已注销插件工具栏项 [{itemId}]", LogHelper.LogType.Info);

            return removed;
        }

        /// <summary>
        /// 从所有浮动工具栏配置文件里移除指定 Id 的组件条目（递归处理组合子项）。
        /// 插件卸载时调用：用户把插件组件拖进了工具栏，卸载后该组件已不存在，
        /// 不清理会导致 Populate 反复刷 "未找到条目" 警告，且工具栏持续保留空白位。
        /// </summary>
        /// <returns>被修改的配置文件数量。</returns>
        public static int RemovePluginEntryFromAllConfigs(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return 0;

            var modified = 0;
            foreach (var configName in ListConfigFiles())
            {
                try
                {
                    var layout = LoadConfigFile(configName);
                    if (layout?.Components == null) continue;

                    if (StripPluginEntry(layout.Components, itemId) > 0)
                    {
                        SaveConfigFile(configName, layout);
                        modified++;
                        LogHelper.WriteLogToFile(
                            $"ToolbarRegistry: 已从配置 [{configName}] 移除插件组件条目 [{itemId}]",
                            LogHelper.LogType.Info);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"ToolbarRegistry: 清理配置 [{configName}] 中的插件组件失败: {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            }

            return modified;
        }

        /// <summary>
        /// 递归剔除 <see cref="ToolbarComponentEntry"/> 集合中 Id 等于 <paramref name="itemId"/> 的条目。
        /// </summary>
        private static int StripPluginEntry(List<ToolbarComponentEntry> entries, string itemId)
        {
            if (entries == null || entries.Count == 0) return 0;

            var removed = 0;
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                if (entry == null) continue;

                if (string.Equals(entry.Id, itemId, StringComparison.OrdinalIgnoreCase))
                {
                    entries.RemoveAt(i);
                    removed++;
                    continue;
                }

                if (entry.Children != null && entry.Children.Count > 0)
                    removed += StripPluginEntry(entry.Children, itemId);
            }

            return removed;
        }


        #region Config file system

        public static string GetConfigDirectory()
        {
            return Path.Combine(App.RootPath, ConfigSubDir);
        }

        public static string GetConfigFilePath(string name)
        {
            return Path.Combine(GetConfigDirectory(), name + ".json");
        }

        private static string GetBackupFilePath(string name)
        {
            return Path.Combine(GetConfigDirectory(), name + ".json.bak");
        }

        public static List<string> ListConfigFiles()
        {
            var dir = GetConfigDirectory();
            if (!Directory.Exists(dir)) return new List<string>();
            return Directory.GetFiles(dir, "*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static ToolbarLayoutSettings LoadConfigFile(string name)
        {
            var path = GetConfigFilePath(name);
            if (!File.Exists(path))
            {
                var bakPath = GetBackupFilePath(name);
                if (File.Exists(bakPath))
                {
                    LogHelper.WriteLogToFile($"ToolbarRegistry: 主配置文件不存在，尝试加载备份 [{bakPath}]", LogHelper.LogType.Warning);
                    var bakResult = TryDeserializeConfig(bakPath, name);
                    if (bakResult != null)
                    {
                        bakResult = MigrateLoadedLayout(name, bakResult);
                        SaveConfigFile(name, bakResult);
                        LogHelper.WriteLogToFile($"ToolbarRegistry: 从备份恢复配置 [{name}] 成功", LogHelper.LogType.Info);
                    }
                    return bakResult;
                }
                LogHelper.WriteLogToFile($"ToolbarRegistry: 配置文件不存在 [{path}]", LogHelper.LogType.Warning);
                return null;
            }
            var result = TryDeserializeConfig(path, name);
            if (result != null)
            {
                result = MigrateLoadedLayout(name, result);
                return result;
            }

            var backupPath = GetBackupFilePath(name);
            if (File.Exists(backupPath))
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 主配置文件损坏，尝试加载备份 [{backupPath}]", LogHelper.LogType.Warning);
                var bakResult = TryDeserializeConfig(backupPath, name);
                if (bakResult != null)
                {
                    bakResult = MigrateLoadedLayout(name, bakResult);
                    SaveConfigFile(name, bakResult);
                    LogHelper.WriteLogToFile($"ToolbarRegistry: 从备份恢复配置 [{name}] 成功", LogHelper.LogType.Info);
                }
                return bakResult;
            }

            LogHelper.WriteLogToFile($"ToolbarRegistry: 配置 [{name}] 和备份均不可用", LogHelper.LogType.Error);
            return null;
        }

        private static ToolbarLayoutSettings MigrateLoadedLayout(string name, ToolbarLayoutSettings layout)
        {
            MigrateConditionIdCasing(layout, name);
            if (string.Equals(name, "default", StringComparison.OrdinalIgnoreCase)
                && IsLegacyDefaultLayout(layout))
            {
                var migrated = CreateDefaultLayout();
                SaveConfigFile(name, migrated);
                LogHelper.WriteLogToFile(
                    $"ToolbarRegistry: 已将未自定义的旧版默认浮动工具栏迁移到新版默认排序 [{name}]",
                    LogHelper.LogType.Info);
                return migrated;
            }

            var mergedLegacyErasers = MergeLegacyEraserEntries(layout);
            if (mergedLegacyErasers)
                SaveConfigFile(name, layout);
            return layout;
        }

        private static bool MergeLegacyEraserEntries(ToolbarLayoutSettings layout)
        {
            if (layout?.Components == null) return false;

            var componentLists = new List<List<ToolbarComponentEntry>>();
            void Collect(List<ToolbarComponentEntry> components)
            {
                if (components == null || components.Count == 0) return;
                componentLists.Add(components);
                foreach (var group in components.Where(component => component?.IsGroup == true))
                    Collect(group.Children);
            }

            Collect(layout.Components);
            return MergeLegacyEraserEntries(componentLists);
        }

        private static bool MergeLegacyEraserEntries(List<List<ToolbarComponentEntry>> componentLists)
        {
            if (componentLists == null || componentLists.Count == 0) return false;

            var controller = componentLists.SelectMany(components => components).FirstOrDefault(component =>
                string.Equals(component?.Id, "builtin.eraser", StringComparison.OrdinalIgnoreCase));
            var strokeEntries = componentLists
                .SelectMany(components => components
                    .Where(component => string.Equals(component?.Id, "builtin.eraserByStrokes", StringComparison.OrdinalIgnoreCase))
                    .Select(component => (Components: components, Entry: component)))
                .ToList();
            if (strokeEntries.Count == 0) return false;

            if (controller != null)
            {
                controller.Settings ??= new Dictionary<string, object>();
                if (!controller.Settings.ContainsKey(ToolGroupSettings.ModeKey))
                {
                    controller.Settings[ToolGroupSettings.ModeKey] = "grouped";
                    controller.Settings[ToolGroupSettings.ShowPrimaryKey] = true;
                    controller.Settings[ToolGroupSettings.ShowSecondaryKey] = true;
                }
                foreach (var stroke in strokeEntries)
                    stroke.Components.Remove(stroke.Entry);
                return true;
            }

            var converted = strokeEntries[0].Entry;
            converted.Id = "builtin.eraser";
            converted.Settings ??= new Dictionary<string, object>();
            if (!converted.Settings.ContainsKey(ToolGroupSettings.ModeKey))
            {
                converted.Settings[ToolGroupSettings.ModeKey] = "grouped";
                converted.Settings[ToolGroupSettings.ShowPrimaryKey] = false;
                converted.Settings[ToolGroupSettings.ShowSecondaryKey] = true;
            }
            for (var i = 1; i < strokeEntries.Count; i++)
                strokeEntries[i].Components.Remove(strokeEntries[i].Entry);
            return true;
        }

        internal static bool IsLegacyDefaultLayout(ToolbarLayoutSettings layout)
        {
            if (layout?.Components == null) return false;

            var legacyTopLevel = new[]
            {
                "builtin.cursor", "builtin.pen", "builtin.quickColorPalette", "builtin.inkFreeze",
                "builtin.clear", "builtin.group", "builtin.separator", "builtin.whiteboard",
                "builtin.tools", "builtin.fold", "builtin.gesture", "builtin.exit"
            };
            var legacyChildren = new[]
            {
                "builtin.eraser", "builtin.eraserByStrokes", "builtin.select", "builtin.roaming",
                "builtin.shapeDraw", "builtin.undo", "builtin.redo", "builtin.cursorWithDel"
            };
            if (layout.Components.Select(component => component?.Id)
                    .SequenceEqual(legacyTopLevel, StringComparer.OrdinalIgnoreCase))
            {
                var group = layout.Components.FirstOrDefault(component =>
                    string.Equals(component?.Id, "builtin.group", StringComparison.OrdinalIgnoreCase));
                if (group?.Children != null
                    && group.Children.Select(component => component?.Id)
                        .SequenceEqual(legacyChildren, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            var previousSharedTopLevel = new[]
            {
                "builtin.cursor", "builtin.pen", "builtin.quickColorPalette", "builtin.inkFreeze",
                "builtin.group", "builtin.clear", "builtin.separator", "builtin.whiteboard",
                "builtin.videoBooth", "builtin.tools", "builtin.fold", "builtin.gesture", "builtin.exit"
            };
            var previousSharedChildren = new[]
            {
                "builtin.select", "builtin.roaming", "builtin.eraser", "builtin.eraserByStrokes",
                "builtin.shapeDraw", "builtin.undo", "builtin.redo"
            };
            if (layout.Components.Select(component => component?.Id)
                    .SequenceEqual(previousSharedTopLevel, StringComparer.OrdinalIgnoreCase))
            {
                var previousGroup = layout.Components.FirstOrDefault(component =>
                    string.Equals(component?.Id, "builtin.group", StringComparison.OrdinalIgnoreCase));
                if (previousGroup?.Children != null
                    && previousGroup.Children.Select(component => component?.Id)
                        .SequenceEqual(previousSharedChildren, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            var recentBrokenTopLevel = new[]
            {
                "builtin.cursor", "builtin.pen", "builtin.group", "builtin.quickColorPalette",
                "builtin.inkFreeze", "builtin.separator", "builtin.whiteboard", "builtin.videoBooth",
                "builtin.tools", "builtin.fold", "builtin.gesture", "builtin.exit"
            };
            var recentBrokenChildren = new[]
            {
                "builtin.select", "builtin.roaming", "builtin.clear", "builtin.eraser",
                "builtin.shapeDraw", "builtin.undo", "builtin.redo"
            };
            if (!layout.Components.Select(component => component?.Id)
                    .SequenceEqual(recentBrokenTopLevel, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            var recentBrokenGroup = layout.Components.FirstOrDefault(component =>
                string.Equals(component?.Id, "builtin.group", StringComparison.OrdinalIgnoreCase));
            return recentBrokenGroup?.Children != null
                   && recentBrokenGroup.Children.Select(component => component?.Id)
                       .SequenceEqual(recentBrokenChildren, StringComparer.OrdinalIgnoreCase);
        }

        private static ToolbarLayoutSettings TryDeserializeConfig(string path, string name)
        {
            try
            {
                var json = File.ReadAllText(path);
                var layout = JsonConvert.DeserializeObject<ToolbarLayoutSettings>(json);
                if (layout?.Components == null || layout.Components.Count == 0)
                {
                    LogHelper.WriteLogToFile($"ToolbarRegistry: 配置 [{name}] 内容为空或无效", LogHelper.LogType.Warning);
                    return null;
                }
                return layout;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 加载配置 [{name}] 失败: {ex.Message}", LogHelper.LogType.Error);
                return null;
            }
        }

        public static void SaveConfigFile(string name, ToolbarLayoutSettings layout)
        {
            try
            {
                var dir = GetConfigDirectory();
                if (!Directory.Exists(dir))
                    ProcessProtectionManager.WithWriteAccess(dir, () => Directory.CreateDirectory(dir));

                var path = GetConfigFilePath(name);
                var bakPath = GetBackupFilePath(name);

                if (File.Exists(path))
                {
                    try
                    {
                        ProcessProtectionManager.WithWriteAccess(bakPath, () => File.Copy(path, bakPath, true));
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"ToolbarRegistry: 备份配置 [{name}] 失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                var json = JsonConvert.SerializeObject(layout, Formatting.Indented);
                ProcessProtectionManager.WithWriteAccess(path, () => File.WriteAllText(path, json));
                LogHelper.WriteLogToFile($"ToolbarRegistry: 保存配置 [{name}] 成功", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 保存配置 [{name}] 失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        public static void DeleteConfigFile(string name)
        {
            try
            {
                var path = GetConfigFilePath(name);
                if (File.Exists(path))
                    ProcessProtectionManager.WithWriteAccess(path, () => File.Delete(path));
                var bakPath = GetBackupFilePath(name);
                if (File.Exists(bakPath))
                    ProcessProtectionManager.WithWriteAccess(bakPath, () => File.Delete(bakPath));
                LogHelper.WriteLogToFile($"ToolbarRegistry: 删除配置 [{name}]", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 删除配置 [{name}] 失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private static volatile bool _defaultConfigEnsured;

        public static void EnsureDefaultConfigExists()
        {
            if (_defaultConfigEnsured) return;

            var dir = GetConfigDirectory();
            if (!Directory.Exists(dir))
                ProcessProtectionManager.WithWriteAccess(dir, () => Directory.CreateDirectory(dir));

            var defaultPath = GetConfigFilePath("default");
            if (!File.Exists(defaultPath))
            {
                var layout = CreateDefaultLayout();
                SaveConfigFile("default", layout);
                LogHelper.WriteLogToFile("ToolbarRegistry: 首次启动，创建 default.json", LogHelper.LogType.Info);
            }

            _defaultConfigEnsured = true;
        }

        private static int RemoveLegacyFreezeEntries(List<ToolbarComponentEntry> entries)
        {
            if (entries == null) return 0;
            int removed = 0;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                if (string.Equals(entry?.Id, "builtin.screenBackgroundFreeze", StringComparison.OrdinalIgnoreCase))
                { entries.RemoveAt(i); removed++; continue; }
                if (entry?.Children != null) removed += RemoveLegacyFreezeEntries(entry.Children);
            }
            return removed;
        }

        private static void MigrateFreezeToolbarItem(ToolbarLayoutSettings layout, string configName)
        {
            if (layout?.Components == null) return;
            int removed = RemoveLegacyFreezeEntries(layout.Components);
            bool added = false;
            if (removed > 0 && !ContainsComponent(layout.Components, "builtin.inkFreeze"))
            {
                layout.Components.Add(new ToolbarComponentEntry { Id = "builtin.inkFreeze", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() });
                added = true;
            }
            if (!added && removed == 0) return;
            SaveConfigFile(configName, layout);
            LogHelper.WriteLogToFile($"ToolbarRegistry: 已迁移冻结工具栏配置 [{configName}]", LogHelper.LogType.Info);
        }

        public static ToolbarLayoutSettings LoadActiveConfig()
        {
            var configName = SettingsManager.Settings?.ToolbarConfigName;
            if (string.IsNullOrWhiteSpace(configName))
                configName = "default";

            var layout = LoadConfigFile(configName);
            if (layout != null && layout.Components != null && layout.Components.Count > 0)
            { MigrateFreezeToolbarItem(layout, configName); return layout; }

            var files = ListConfigFiles();
            if (files.Count > 0 && files[0] != configName)
            {
                layout = LoadConfigFile(files[0]);
                if (layout != null && layout.Components != null && layout.Components.Count > 0)
                { MigrateFreezeToolbarItem(layout, files[0]); return layout; }
            }

            var defaultLayout = CreateDefaultLayout();
            MigrateFreezeToolbarItem(defaultLayout, "default");
            return defaultLayout;
        }

        /// <summary>
        /// 修正旧版配置文件中 ConditionId 大小写不一致的问题。
        /// 例如旧版使用 "isPptMode"，新版代码使用 "isPPTMode"，
        /// 导致条件匹配失败，退出按钮在 PPT 模式下不显示。
        /// 修正后会自动将更新后的配置写回文件。
        /// </summary>
        private static readonly Dictionary<string, string> ConditionIdRenames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["isPptMode"] = "isPPTMode",
            ["isPptAnnotationOnly"] = "isPPTAnnotationOnly",
            ["isAnnotatingOrPptGesture"] = "isAnnotatingOrPPTGesture"
        };

        private static void MigrateConditionIdCasing(ToolbarLayoutSettings layout, string configName)
        {
            if (layout?.Components == null) return;

            bool changed = false;
            foreach (var component in layout.Components)
            {
                changed |= MigrateEntryConditionIds(component);
                changed |= MigrateEntryRedStyle(component);
            }

            if (changed)
            {
                SaveConfigFile(configName, layout);
                LogHelper.WriteLogToFile(
                    $"ToolbarRegistry: 已迁移配置 [{configName}] 中的旧版字段（ConditionId 大小写 / 红色强调）",
                    LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 迁移旧的“红色强调”设置：
        /// 旧版单一开关 useRedStyle → 新版 redStyleIcon / redStyleText 两个独立开关；
        /// 旧版 builtin.clear（清除/删除）的红色是硬编码的、配置里没有对应设置，
        /// 迁移时为其补上默认强调，避免升级后失去红色外观。
        /// </summary>
        private static bool MigrateEntryRedStyle(ToolbarComponentEntry entry)
        {
            if (entry == null) return false;
            bool changed = false;

            bool hasLegacy = entry.Settings != null && entry.Settings.ContainsKey(ComponentSettingKeys.UseRedStyle);
            if (hasLegacy)
            {
                bool legacy = entry.GetSettingBool(ComponentSettingKeys.UseRedStyle);
                entry.Settings.Remove(ComponentSettingKeys.UseRedStyle);
                // 关闭也必须保留键，否则下次加载清空组件时会被当作未迁移的旧配置。
                entry.SetSetting(ComponentSettingKeys.RedStyleIcon, legacy);
                entry.SetSetting(ComponentSettingKeys.RedStyleText, legacy);
                changed = true;
            }
            else if (entry.Id == "builtin.clear"
                && (entry.Settings == null || !entry.Settings.ContainsKey(ComponentSettingKeys.RedStyleIcon))
                && (entry.Settings == null || !entry.Settings.ContainsKey(ComponentSettingKeys.RedStyleText)))
            {
                entry.SetSetting(ComponentSettingKeys.RedStyleIcon, true);
                entry.SetSetting(ComponentSettingKeys.RedStyleText, true);
                changed = true;
            }

            if (entry.Children != null)
            {
                foreach (var child in entry.Children)
                {
                    changed |= MigrateEntryRedStyle(child);
                }
            }

            return changed;
        }

        private static bool MigrateEntryConditionIds(ToolbarComponentEntry entry)
        {
            bool changed = false;

            if (entry.HidingRuleset?.Groups != null)
            {
                foreach (var group in entry.HidingRuleset.Groups)
                {
                    if (group.Rules == null) continue;
                    foreach (var rule in group.Rules)
                    {
                        if (rule.ConditionId != null && ConditionIdRenames.TryGetValue(rule.ConditionId, out var newName)
                            && !string.Equals(rule.ConditionId, newName, StringComparison.Ordinal))
                        {
                            LogHelper.WriteLogToFile(
                                $"ToolbarRegistry: 修正 ConditionId [{rule.ConditionId}] -> [{newName}]",
                                LogHelper.LogType.Info);
                            rule.ConditionId = newName;
                            changed = true;
                        }
                    }
                }
            }

            if (entry.Children != null)
            {
                foreach (var child in entry.Children)
                {
                    changed |= MigrateEntryConditionIds(child);
                }
            }

            return changed;
        }

        #endregion

        public static void ClearInjected(Panel container)
        {
            if (container == null) return;
            _inkeysAnimator.ResetForPanel(container);
            var toRemove = container.Children.OfType<FrameworkElement>()
                .Where(e => e.Tag as string == InjectedTag || e.Tag as string == ContentBorderTag)
                .ToList();
            foreach (var element in toRemove)
                container.Children.Remove(element);
        }

        #region Display items and segments

        private class DisplayItem
        {
            public FrameworkElement View { get; set; }
            public ToolbarRuleset Ruleset { get; set; }
            public bool IsSeparateBorder { get; set; }
            public bool IsToolbarButton { get; set; }
        }

        private class Segment
        {
            public bool IsSeparateBorder { get; set; }
            public List<DisplayItem> Items { get; set; } = new();
        }

        private static List<IToolbarItem> ResolveEntryItems(
            ToolbarComponentEntry entry,
            Dictionary<string, IToolbarItem> itemMap,
            HashSet<string> explicitIds = null)
        {
            var resolved = new List<IToolbarItem>();
            foreach (var member in ToolGroupSettings.GetRenderMembers(entry.Id, entry.GetSettingString))
            {
                if (explicitIds != null
                    && !string.Equals(member.Id, entry.Id, StringComparison.OrdinalIgnoreCase)
                    && explicitIds.Contains(member.Id))
                {
                    continue;
                }

                if (!itemMap.TryGetValue(member.Id, out var item)) continue;
                resolved.Add(item is SharedFloatingToolItem shared
                    ? shared.WithGroupMode(member.GroupedMember, member.IntegratedEraser)
                    : item);
            }
            return resolved;
        }

        private static List<DisplayItem> FlattenEntries(IToolbarHost host, List<ToolbarComponentEntry> entries, Dictionary<string, IToolbarItem> itemMap, Orientation orientation = Orientation.Horizontal, bool inheritedRedStyleIcon = false, bool inheritedRedStyleText = false)
        {
            var result = new List<DisplayItem>();
            var explicitTopLevelIds = new HashSet<string>(
                entries.Where(item => item != null && !item.IsGroup && item.Id != null).Select(item => item.Id),
                StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry.IsGroup)
                {
                    var groupRuleset = GetEffectiveRuleset(entry);
                    var groupRedStyleIcon = inheritedRedStyleIcon || entry.GetSettingBool(ComponentSettingKeys.RedStyleIcon);
                    var groupRedStyleText = inheritedRedStyleText || entry.GetSettingBool(ComponentSettingKeys.RedStyleText);
                    var groupContentItems = new List<DisplayItem>();
                    var explicitChildIds = new HashSet<string>(
                        entry.Children.Where(item => item != null && !item.IsGroup && item.Id != null)
                            .Select(item => item.Id),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (var childEntry in entry.Children)
                    {
                        if (childEntry.IsGroup)
                        {
                            if (groupContentItems.Count > 0)
                            {
                                FlushGroupContentItems(result, groupContentItems, groupRuleset, entry.ShowSeparateBorder, orientation);
                                groupContentItems.Clear();
                            }
                            var nestedItems = FlattenEntries(host, new List<ToolbarComponentEntry> { childEntry }, itemMap, orientation, groupRedStyleIcon, groupRedStyleText);
                            foreach (var nestedItem in nestedItems)
                            {
                                result.Add(nestedItem);
                            }
                            continue;
                        }

                        if (!itemMap.ContainsKey(childEntry.Id)) continue;
                        foreach (var item in ResolveEntryItems(childEntry, itemMap, explicitChildIds))
                        {
                            var view = BuildAndRegister(host, item, orientation);
                            if (view == null) continue;
                            view.Tag = InjectedTag;
                            ApplyComponentSettings(view, childEntry);
                            if ((groupRedStyleIcon || groupRedStyleText) && view is ToolbarImageButton groupButton)
                            {
                                ApplyRedStyle(groupButton, groupRedStyleIcon, groupRedStyleText);
                            }
                            var childRuleset = GetEffectiveRuleset(childEntry);
                            SetHidingRuleset(view, childRuleset);

                            if (childEntry.ShowSeparateBorder)
                            {
                                if (groupContentItems.Count > 0)
                                {
                                    FlushGroupContentItems(result, groupContentItems, groupRuleset, entry.ShowSeparateBorder, orientation);
                                    groupContentItems.Clear();
                                }
                                result.Add(new DisplayItem
                                {
                                    View = view,
                                    Ruleset = childRuleset,
                                    IsSeparateBorder = true,
                                    IsToolbarButton = view is ToolbarImageButton
                                });
                            }
                            else
                            {
                                groupContentItems.Add(new DisplayItem
                                {
                                    View = view,
                                    Ruleset = childRuleset,
                                    IsSeparateBorder = false,
                                    IsToolbarButton = view is ToolbarImageButton
                                });
                            }
                        }
                    }

                    if (groupContentItems.Count > 0)
                    {
                        FlushGroupContentItems(result, groupContentItems, groupRuleset, entry.ShowSeparateBorder, orientation);
                    }
                }
                else
                {
                    if (!itemMap.ContainsKey(entry.Id))
                    {
                        LogHelper.WriteLogToFile($"ToolbarRegistry: 未找到条目 [{entry.Id}]", LogHelper.LogType.Warning);
                        continue;
                    }
                    foreach (var item in ResolveEntryItems(entry, itemMap, explicitTopLevelIds))
                    {
                        var view = BuildAndRegister(host, item, orientation);
                        if (view == null) continue;
                        view.Tag = InjectedTag;
                        ApplyComponentSettings(view, entry);
                        if ((inheritedRedStyleIcon || inheritedRedStyleText) && view is ToolbarImageButton inheritedButton)
                        {
                            ApplyRedStyle(inheritedButton, inheritedRedStyleIcon, inheritedRedStyleText);
                        }
                        var ruleset = GetEffectiveRuleset(entry);
                        SetHidingRuleset(view, ruleset);
                        if (entry.GetSettingBool(ComponentSettingKeys.RedStyleIcon) || entry.GetSettingBool(ComponentSettingKeys.RedStyleText))
                            SetUseRedStyle(view, true);
                        result.Add(new DisplayItem
                        {
                            View = view,
                            Ruleset = ruleset,
                            IsSeparateBorder = entry.ShowSeparateBorder,
                            IsToolbarButton = view is ToolbarImageButton
                        });
                    }
                }
            }
            return result;
        }

        private static void FlushGroupContentItems(List<DisplayItem> result, List<DisplayItem> groupContentItems, ToolbarRuleset groupRuleset, bool groupShowSeparateBorder, Orientation orientation = Orientation.Horizontal)
        {
            if (groupContentItems.Count == 0) return;

            if (groupShowSeparateBorder)
            {
                var innerPanel = new StackPanel { Orientation = orientation };
                foreach (var item in groupContentItems)
                {
                    item.View.Margin = new Thickness(0);
                    innerPanel.Children.Add(item.View);
                }
                innerPanel.Tag = InjectedTag;
                SetHidingRuleset(innerPanel, groupRuleset);
                result.Add(new DisplayItem
                {
                    View = innerPanel,
                    Ruleset = groupRuleset,
                    IsSeparateBorder = true,
                    IsToolbarButton = false
                });
            }
            else
            {
                result.Add(CreateGroupContentDisplayItem(groupContentItems, groupRuleset, orientation));
            }
        }

        private static DisplayItem CreateGroupContentDisplayItem(List<DisplayItem> groupContentItems, ToolbarRuleset groupRuleset, Orientation orientation = Orientation.Horizontal)
        {
            var innerPanel = new StackPanel { Orientation = orientation };
            foreach (var item in groupContentItems)
            {
                item.View.Margin = new Thickness(0);
                innerPanel.Children.Add(item.View);
            }
            innerPanel.Tag = InjectedTag;
            SetHidingRuleset(innerPanel, groupRuleset);
            return new DisplayItem
            {
                View = innerPanel,
                Ruleset = groupRuleset,
                IsSeparateBorder = false,
                IsToolbarButton = false
            };
        }

        private static List<Segment> GroupIntoSegments(List<DisplayItem> displayItems)
        {
            var segments = new List<Segment>();
            var currentContentItems = new List<DisplayItem>();

            foreach (var item in displayItems)
            {
                if (item.IsSeparateBorder)
                {
                    if (currentContentItems.Count > 0)
                    {
                        segments.Add(new Segment { IsSeparateBorder = false, Items = new List<DisplayItem>(currentContentItems) });
                        currentContentItems.Clear();
                    }
                    segments.Add(new Segment { IsSeparateBorder = true, Items = new List<DisplayItem> { item } });
                }
                else
                {
                    currentContentItems.Add(item);
                }
            }

            if (currentContentItems.Count > 0)
            {
                segments.Add(new Segment { IsSeparateBorder = false, Items = new List<DisplayItem>(currentContentItems) });
            }

            return segments;
        }

        #endregion

        public static void Populate(IToolbarHost host, Panel rootPanel, ToolbarLayoutSettings layout, Orientation orientation = Orientation.Horizontal)
        {
            if (host == null || rootPanel == null)
            {
                LogHelper.WriteLogToFile("ToolbarRegistry: Populate host/rootPanel 为空", LogHelper.LogType.Warning);
                return;
            }

            // 记下朝向：根面板未必是 StackPanel 的派生类，拿不到 Orientation 时靠它判断动画轴
            _rootOrientation = orientation;

            layout = layout ?? CreateDefaultLayout();
            if (layout.Components == null || layout.Components.Count == 0)
            {
                layout = CreateDefaultLayout();
            }
            layout = ApplyPluginReplacements(layout);

            var discovered = Discover();
            var itemMap = discovered.ToDictionary(i => i.Id, i => i);

            ClearInjected(rootPanel);

            // 下面所有组件都按"可见"建出来，真实显隐要等紧接着的第一次同步才纠正。
            // 那次同步必须瞬时：否则启动瞬间会看到图标冒出来又缩回去。
            _skipAnimationOnNextSync = true;

            var displayItems = FlattenEntries(host, layout.Components, itemMap, orientation);
            var segments = GroupIntoSegments(displayItems);

            bool hasExistingChildren = rootPanel.Children.Count > 0;
            bool isFirst = true;
            foreach (var segment in segments)
            {
                if (segment.IsSeparateBorder)
                {
                    var item = segment.Items[0];
                    var elementToAdd = WrapInSeparateBorder(item.View, item.Ruleset, item.IsToolbarButton, orientation);
                    elementToAdd.Margin = (isFirst && !hasExistingChildren) ? new Thickness(0) :
                        orientation == Orientation.Horizontal ? new Thickness(3, 0, 0, 0) : new Thickness(0, 3, 0, 0);
                    ApplyInitialVisibility(elementToAdd, item.Ruleset);
                    rootPanel.Children.Add(elementToAdd);
                }
                else
                {
                    var contentBorder = CreateContentBorder(segment.Items, orientation);
                    contentBorder.Margin = (isFirst && !hasExistingChildren) ? new Thickness(0) :
                        orientation == Orientation.Horizontal ? new Thickness(3, 0, 0, 0) : new Thickness(0, 3, 0, 0);
                    rootPanel.Children.Add(contentBorder);
                }
                isFirst = false;
            }

            // 全部组件尚处于可见态：立刻采样全展开最大跨度，供工具栏小窗首显即一次性预留，
            // 避免首次切入批注模式时临时撑大 HWND 造成 1~2 帧异线程跳闪。
            _inkeysAnimator.RecordMaximumExtent(rootPanel, orientation == Orientation.Vertical);

            LogHelper.WriteLogToFile(
                $"[Toolbar] 浮动栏已构建: 条目 {displayItems.Count} 个, 分段 {segments.Count} 个, 组件库 {discovered.Count} 个",
                LogHelper.LogType.Info);
        }

        private static Border CreateContentBorder(List<DisplayItem> items, Orientation orientation = Orientation.Horizontal)
        {
            var contentPanel = new StackPanel
            {
                Orientation = orientation,
                Margin = orientation == Orientation.Horizontal ? new Thickness(2, 2, 2, 0) : new Thickness(2, 2, 0, 2),
                Cursor = Cursors.Arrow,
                Tag = ContentPanelTag
            };

            foreach (var item in items)
            {
                ApplyInitialVisibility(item.View, item.Ruleset);
                contentPanel.Children.Add(item.View);
                if (GetUseRedStyle(item.View))
                    SetUseRedStyle(contentPanel, true);
            }

            var border = new Border
            {
                Padding = orientation == Orientation.Horizontal ? new Thickness(2, 0, 2, 0) : new Thickness(0, 2, 0, 2),
                Visibility = Visibility.Visible,
                Height = orientation == Orientation.Horizontal ? 58 : double.NaN,
                Width = orientation == Orientation.Vertical ? 58 : double.NaN,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = contentPanel,
                Tag = ContentBorderTag
            };
            border.SetResourceReference(Border.BackgroundProperty, "FloatingBarBackgroundBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "FloatingBarBorderBrush");

            return border;
        }

        private static Border WrapInSeparateBorder(FrameworkElement view, ToolbarRuleset ruleset, bool isToolbarButton, Orientation orientation = Orientation.Horizontal)
        {
            Border wrapper;

            if (isToolbarButton)
            {
                var contentPanel = new StackPanel
                {
                    Orientation = orientation,
                    Margin = orientation == Orientation.Horizontal ? new Thickness(2, 2, 2, 0) : new Thickness(2, 2, 0, 2),
                    Cursor = Cursors.Arrow,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = ContentPanelTag
                };
                ApplyInitialVisibility(view, ruleset);
                contentPanel.Children.Add(view);

                wrapper = new Border
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(0),
                    MinWidth = orientation == Orientation.Horizontal ? 58 : 0,
                    MinHeight = orientation == Orientation.Vertical ? 58 : 0,
                    Height = orientation == Orientation.Horizontal ? 58 : double.NaN,
                    Width = orientation == Orientation.Vertical ? 58 : double.NaN,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(2),
                    Child = contentPanel,
                    Tag = ContentBorderTag
                };
                wrapper.SetResourceReference(Border.BackgroundProperty, "FloatingBarBackgroundBrush");
                wrapper.SetResourceReference(Border.BorderBrushProperty, "FloatingBarBorderBrush");

                view.HorizontalAlignment = HorizontalAlignment.Center;
                view.VerticalAlignment = VerticalAlignment.Center;
            }
            else
            {
                var contentPanel = new StackPanel
                {
                    Orientation = orientation,
                    Margin = orientation == Orientation.Horizontal ? new Thickness(2, 2, 2, 0) : new Thickness(2, 2, 0, 2),
                    Cursor = Cursors.Arrow,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = ContentPanelTag
                };
                ApplyInitialVisibility(view, ruleset);
                contentPanel.Children.Add(view);

                wrapper = new Border
                {
                    Margin = new Thickness(0),
                    Padding = orientation == Orientation.Horizontal ? new Thickness(2, 0, 2, 0) : new Thickness(0, 2, 0, 2),
                    MinWidth = 0,
                    Height = orientation == Orientation.Horizontal ? 58 : double.NaN,
                    Width = orientation == Orientation.Vertical ? 58 : double.NaN,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(2),
                    Child = contentPanel,
                    Tag = ContentBorderTag
                };
                wrapper.SetResourceReference(Border.BackgroundProperty, "FloatingBarBackgroundBrush");
                wrapper.SetResourceReference(Border.BorderBrushProperty, "FloatingBarBorderBrush");

                view.HorizontalAlignment = HorizontalAlignment.Center;
                view.VerticalAlignment = VerticalAlignment.Center;
            }

            SetHidingRuleset(wrapper, ruleset);
            // 方形胶囊不参与跨度动画（宽 = 高，固定）
            SetSeparateSegment(wrapper, true);
            return wrapper;
        }

        private static void ApplyInitialVisibility(FrameworkElement element, ToolbarRuleset ruleset)
        {
            element.Visibility = Visibility.Visible;
        }

        /// <summary>这个 Border 是不是"独立边框段"（一个组件一个方形胶囊，见 WrapInSeparateBorder）。</summary>
        /// <remarks>
        /// 独立段是固定方形（横向时宽 = 高 = 58，竖向时高 = 宽 = 58），
        /// 跨度永远由布局决定、两个方向都不参与补间（用户 m01461：
        /// 「独立边框的背景宽是固定宽=高的」）。
        /// 收起时的倒放只剩段内组件自己的位移/透明度/缩放，方形背景等它们退完再一起折。
        /// </remarks>
        public static readonly DependencyProperty SeparateSegmentProperty =
            DependencyProperty.RegisterAttached("SeparateSegment", typeof(bool), typeof(ToolbarRegistry),
                new PropertyMetadata(false));

        public static void SetSeparateSegment(FrameworkElement element, bool value)
            => element.SetValue(SeparateSegmentProperty, value);

        public static bool GetSeparateSegment(FrameworkElement element)
            => (bool)element.GetValue(SeparateSegmentProperty);

        private static bool IsSeparateSegment(Border border)
            => border != null && GetSeparateSegment(border);

        internal const int ToolbarItemShowDurationMs = 400;
        internal const double ToolbarItemShowStartOpacity = 0.0;
        internal const double ToolbarItemShowStartScale = 0.82;

        /// <summary>按当前模式同步组件显隐，交由 Inkeys 统一动画批次驱动。</summary>
        public static void UpdateVisibilityByMode(
            Panel rootPanel, bool isAnnotating, bool isPPTMode, bool pinDragHandle = false, bool hasInk = false)
        {
            if (rootPanel == null) return;

            var context = new Dictionary<string, bool>
            {
                ["isAnnotating"] = isAnnotating,
                ["isPPTMode"] = isPPTMode,
                ["isContentCollapsedByUser"] = _isContentCollapsedByUser,
                ["hasInk"] = hasInk
            };

            bool skippingFirstSync = _skipAnimationOnNextSync;
            bool animateThisRound = _animateVisibilityChange && !skippingFirstSync;
            _skipAnimationOnNextSync = false;

            _inkeysAnimator.AnimationEnabled = _animateVisibilityChange;
            bool flipContent = SettingsManager.Settings?.Appearance?.FlipContentOnAutoFlip ?? false;
            bool mirrorIcons = !flipContent && pinDragHandle;

            MotionTrace($"Inkeys同步开始 放动画={animateThisRound} 标注中={isAnnotating} PPT={isPPTMode} 收起={_isContentCollapsedByUser} 把手在末端={pinDragHandle}");
            _inkeysAnimator.SyncVisibility(rootPanel, context, _isContentCollapsedByUser, mirrorIcons, animateThisRound);
        }

        private static FrameworkElement BuildAndRegister(IToolbarHost host, IToolbarItem item, Orientation orientation = Orientation.Horizontal)
        {
            try
            {
                var view = item.BuildView(host);
                if (view == null) return null;
                host.RegisterView(item.Id, view);
                item.ApplyOrientation(view, orientation);
                return view;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ToolbarRegistry: 构建 {item.Id} 失败: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
                return null;
            }
        }

        internal static void ApplyComponentSettings(FrameworkElement view, ToolbarComponentEntry entry)
        {
            if (view == null || entry == null) return;

            var fixedWidth = entry.GetSettingDouble(ComponentSettingKeys.FixedWidth);
            if (fixedWidth.HasValue && fixedWidth.Value > 0)
                view.Width = fixedWidth.Value;
            else
            {
                var minWidth = entry.GetSettingDouble(ComponentSettingKeys.MinWidth);
                if (minWidth.HasValue && minWidth.Value > 0) view.MinWidth = minWidth.Value;
                var maxWidth = entry.GetSettingDouble(ComponentSettingKeys.MaxWidth);
                if (maxWidth.HasValue && maxWidth.Value > 0) view.MaxWidth = maxWidth.Value;
            }

            var fixedHeight = entry.GetSettingDouble(ComponentSettingKeys.FixedHeight);
            if (fixedHeight.HasValue && fixedHeight.Value > 0)
                view.Height = fixedHeight.Value;
            else
            {
                var minHeight = entry.GetSettingDouble(ComponentSettingKeys.MinHeight);
                if (minHeight.HasValue && minHeight.Value > 0) view.MinHeight = minHeight.Value;
                var maxHeight = entry.GetSettingDouble(ComponentSettingKeys.MaxHeight);
                if (maxHeight.HasValue && maxHeight.Value > 0) view.MaxHeight = maxHeight.Value;
            }

            var hAlign = entry.GetSettingString(ComponentSettingKeys.HorizontalAlignment);
            if (!string.IsNullOrEmpty(hAlign))
            {
                view.HorizontalAlignment = hAlign switch
                {
                    "Left" => HorizontalAlignment.Left,
                    "Center" => HorizontalAlignment.Center,
                    "Right" => HorizontalAlignment.Right,
                    "Stretch" => HorizontalAlignment.Stretch,
                    _ => view.HorizontalAlignment
                };
            }

            var vAlign = entry.GetSettingString(ComponentSettingKeys.VerticalAlignment);
            if (!string.IsNullOrEmpty(vAlign))
            {
                view.VerticalAlignment = vAlign switch
                {
                    "Top" => VerticalAlignment.Top,
                    "Center" => VerticalAlignment.Center,
                    "Bottom" => VerticalAlignment.Bottom,
                    "Stretch" => VerticalAlignment.Stretch,
                    _ => view.VerticalAlignment
                };
            }

            var mLeft = entry.GetSettingDouble(ComponentSettingKeys.MarginLeft) ?? 0;
            var mTop = entry.GetSettingDouble(ComponentSettingKeys.MarginTop) ?? 0;
            var mRight = entry.GetSettingDouble(ComponentSettingKeys.MarginRight) ?? 0;
            var mBottom = entry.GetSettingDouble(ComponentSettingKeys.MarginBottom) ?? 0;
            if (mLeft != 0 || mTop != 0 || mRight != 0 || mBottom != 0)
                view.Margin = new Thickness(mLeft, mTop, mRight, mBottom);

            var pLeft = entry.GetSettingDouble(ComponentSettingKeys.PaddingLeft);
            var pTop = entry.GetSettingDouble(ComponentSettingKeys.PaddingTop);
            var pRight = entry.GetSettingDouble(ComponentSettingKeys.PaddingRight);
            var pBottom = entry.GetSettingDouble(ComponentSettingKeys.PaddingBottom);
            if (pLeft.HasValue || pTop.HasValue || pRight.HasValue || pBottom.HasValue)
            {
                if (view is Border border)
                    border.Padding = new Thickness(pLeft ?? 0, pTop ?? 0, pRight ?? 0, pBottom ?? 0);
            }

            var opacity = entry.GetSettingDouble(ComponentSettingKeys.Opacity);
            if (opacity.HasValue) view.Opacity = Math.Clamp(opacity.Value, 0, 1);

            if (view is ToolbarImageButton btn)
            {
                var fontSize = entry.GetSettingDouble(ComponentSettingKeys.FontSize);
                if (fontSize.HasValue && fontSize.Value > 0)
                {
                    btn.LabelFontSize = fontSize.Value;
                    if (btn.LabelTextBlockControl != null)
                    {
                        AutoFontSizeHelper.SetOriginalFontSize(btn.LabelTextBlockControl, fontSize.Value);
                    }
                }

                var iconSize = entry.GetSettingDouble(ComponentSettingKeys.IconSize);
                if (iconSize.HasValue && iconSize.Value > 0)
                    btn.IconHeight = iconSize.Value;

                bool redStyleIcon = entry.GetSettingBool(ComponentSettingKeys.RedStyleIcon);
                bool redStyleText = entry.GetSettingBool(ComponentSettingKeys.RedStyleText);
                if (redStyleIcon || redStyleText)
                {
                    ApplyRedStyle(btn, redStyleIcon, redStyleText);
                }

                if (entry.Id == "builtin.cursorWithDel")
                {
                    var buttonName = entry.GetSettingString(ComponentSettingKeys.ButtonName);
                    bool isLongName = buttonName == "1" || buttonName == FloatingBarStrings.FloatingBar_MouseClear;
                    btn.Label = isLongName
                        ? FloatingBarStrings.FloatingBar_MouseClear
                        : FloatingBarStrings.FloatingBar_ClearAndMouse;

                    double targetFontSize = isLongName
                        ? ((fontSize.HasValue && fontSize.Value > 0) ? Math.Min(fontSize.Value, 8) : 8)
                        : ((fontSize.HasValue && fontSize.Value > 0) ? fontSize.Value : 13);

                    btn.LabelFontSize = targetFontSize;

                    var tb = btn.LabelTextBlockControl;
                    if (tb != null)
                    {
                        if (isLongName)
                        {
                            AutoFontSizeHelper.SetIsEnabled(tb, false);
                            AutoFontSizeHelper.SetOriginalFontSize(tb, targetFontSize);
                        }
                        else
                        {
                            AutoFontSizeHelper.SetOriginalFontSize(tb, targetFontSize);
                            AutoFontSizeHelper.SetIsEnabled(tb, true);
                        }
                    }

                    btn.Loaded += (s, e) =>
                    {
                        if (isLongName)
                        {
                            btn.LabelFontSize = targetFontSize;
                            if (btn.LabelTextBlockControl != null)
                            {
                                AutoFontSizeHelper.SetIsEnabled(btn.LabelTextBlockControl, false);
                                AutoFontSizeHelper.SetOriginalFontSize(btn.LabelTextBlockControl, targetFontSize);
                            }
                        }
                    };
                }
            }

            if (view is QuickColorPaletteControl qcp)
            {
                var displayMode = entry.GetSettingString(ComponentSettingKeys.DisplayMode);
                if (!string.IsNullOrEmpty(displayMode) && int.TryParse(displayMode, out var mode))
                    qcp.DisplayMode = mode;
                else
                    // 如果组件设置中没有找到，回退到全局设置
                    qcp.SyncFromSettings();

                // 强制应用显示模式，确保独立边框模式下也能正确显示
                qcp.ForceApplyDisplayMode();
            }

            // 插件自定义设置：通过 PluginToolbarItemInfo.ApplySettings 回调应用
            var pluginItem = _pluginItems.FirstOrDefault(p => p.Id == entry.Id);
            if (pluginItem != null)
            {
                pluginItem.ApplySettings?.Invoke(view, entry.Settings);
            }
        }

        private static void ApplyRedStyle(ToolbarImageButton btn, bool icon, bool text)
        {
            if (btn == null) return;

            // 仅当图标使用红色强调时标记该按钮，避免主题配色逻辑覆盖红色图标
            SetUseRedStyle(btn, icon);

            var redBrush = btn.TryFindResource("RedBrush") as Brush;
            if (icon)
            {
                if (redBrush != null) btn.IconBrush = redBrush;
                else btn.SetResourceReference(ToolbarImageButton.IconBrushProperty, "RedBrush");
            }
            if (text)
            {
                if (redBrush != null) btn.LabelBrush = redBrush;
                else btn.SetResourceReference(ToolbarImageButton.LabelBrushProperty, "RedBrush");
            }
        }

        public static ToolbarLayoutSettings CreateDefaultLayout()
        {
            return new ToolbarLayoutSettings
            {
                Components = new List<ToolbarComponentEntry>
                {
                    new ToolbarComponentEntry { Id = "builtin.cursor", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.pen", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.quickColorPalette", HidingRuleset = ToolbarRuleset.AnnotationOnly().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.inkFreeze", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry
                    {
                        Id = "builtin.clear",
                        HidingRuleset = ToolbarRuleset.HasInkOnly().WithHideOnCollapsed(),
                        Settings = new Dictionary<string, object>
                        {
                            [ComponentSettingKeys.RedStyleIcon] = true,
                            [ComponentSettingKeys.RedStyleText] = true
                        }
                    },
                    new ToolbarComponentEntry
                    {
                        Id = "builtin.group",
                        HidingRuleset = ToolbarRuleset.AnnotationOnly().WithHideOnCollapsed(),
                        Children = new List<ToolbarComponentEntry>
                        {
                            new ToolbarComponentEntry { Id = "builtin.eraser" },
                            new ToolbarComponentEntry { Id = "builtin.select" },
                            new ToolbarComponentEntry { Id = "builtin.roaming" },
                            new ToolbarComponentEntry { Id = "builtin.shapeDraw" },
                            new ToolbarComponentEntry { Id = "builtin.undo" },
                            new ToolbarComponentEntry { Id = "builtin.redo" },
                            new ToolbarComponentEntry { Id = "builtin.cursorWithDel" }
                        }
                    },
                    new ToolbarComponentEntry { Id = "builtin.separator", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.whiteboard", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.tools", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.fold", HidingRuleset = ToolbarRuleset.AlwaysShow().WithHideOnCollapsed() },
                    new ToolbarComponentEntry { Id = "builtin.gesture", HidingRuleset = ToolbarRuleset.AnnotationOnly(), ShowSeparateBorder = true },
                    new ToolbarComponentEntry { Id = "builtin.exit", HidingRuleset = ToolbarRuleset.PPTOnly(), ShowSeparateBorder = true }
                }
            };
        }
    }

    /// <summary>
    /// 将 PluginToolbarItemInfo 包装为 IToolbarItem，供 ToolbarRegistry 内部使用。
    /// </summary>
    internal class PluginToolbarItemWrapper : IToolbarItem
    {
        private readonly PluginToolbarItemInfo _info;

        public string Id => _info.Id;
        public string Category => ToolbarCategories.Plugins;
        public string DisplayName => _info.DisplayName;
        public string Description => _info.Description;
        public string IconGeometry => _info.IconGeometry;
        public string IconGlyph => null;
        public ToolbarRuleset DefaultHidingRuleset => ToolbarRuleset.AlwaysShow().WithHideOnCollapsed();
        public bool DefaultShowSeparateBorder => false;
        public bool DefaultPreventHideOnDragClick => false;

        public PluginToolbarItemWrapper(PluginToolbarItemInfo info)
        {
            _info = info;
        }

        public FrameworkElement BuildView(IToolbarHost host)
        {
            var view = _info.ViewFactory?.Invoke();
            if (view != null)
                view.Tag = ToolbarRegistry.InjectedTag;

            // 如果提供了弹窗内容工厂，自动创建 Popup 并绑定按钮点击
            if (_info.PopupContentFactory != null && view is ToolbarImageButton btn)
            {
                var popup = new System.Windows.Controls.Primitives.Popup
                {
                    Name = "PluginPopup_" + _info.Id.Replace('.', '_'),
                    AllowsTransparency = true,
                    StaysOpen = true,
                    Focusable = true,
                    IsOpen = false,
                    PlacementTarget = btn,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Custom
                };

                var popupContent = _info.PopupContentFactory();
                if (popupContent != null)
                    popup.Child = popupContent;

                ToolbarPopupPlacementHelper.Configure(popup);

                // 注册 Popup 到 PopupManagerHelper
                btn.Loaded += (s, e) =>
                {
                    ToolbarRegistry.FindOwningMainWindow(btn)?.GetPopupManager()?.RegisterPopup(popup);
                };

                btn.ButtonMouseUp += (s, e) =>
                {
                    if (AnimationsHelper.IsPopupTargetingOpen(popup))
                    {
                        AnimationsHelper.HidePopupWithSlideAndFade(popup);
                    }
                    else
                    {
                        // 关闭主窗口中其他已打开的 Popup
                        ToolbarRegistry.FindOwningMainWindow(btn)?.CloseAllPopups();
                        AnimationsHelper.ShowPopupWithSlideAndFade(popup);
                        popup.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (popup.Child is UIElement child)
                            {
                                child.Focus();
                                Keyboard.Focus(child);
                                child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                            }
                        }), System.Windows.Threading.DispatcherPriority.Input);
                    }
                };

                // 弹窗关闭按钮支持。
                // 直接返回 PopupShellContent（或 PopupTabShellContent）时按原样接线；
                // 插件常返回外层 UserControl、内含 Shell（如 PdfReader 的 ReaderPopupContent），
                // 此时在视觉树里递归查找 Shell 再接线，否则标题栏关闭按钮点了没反应。
                if (popupContent is PopupShellContent shell)
                {
                    // 关闭按钮也要走收起动画：直接置 IsOpen 会截断进行中的动画（画面瞬间消失）。
                    shell.CloseButtonControl.Click += (s, e) => AnimationsHelper.HidePopupWithSlideAndFade(popup);
                }
                else if (popupContent is PopupTabShellContent tabShell)
                {
                    tabShell.CloseButtonControl.Click += (s, e) => AnimationsHelper.HidePopupWithSlideAndFade(popup);
                }
                else if (popupContent is FrameworkElement contentElement)
                {
                    // 立即尝试一次；Popup 未打开时子元素的视觉树可能尚未完全展开，
                    // 因此再在 Opened 后重试一次（视觉树此时一定完整）。
                    WireNestedShellCloseButton(contentElement, popup);
                    popup.Opened += (s, e) => WireNestedShellCloseButton(contentElement, popup);
                }
            }

            return view;
        }

        /// <summary>在弹窗内容里递归查找 PopupShellContent，把它的标题栏关闭按钮接到 popup 收起。</summary>
        private static void WireNestedShellCloseButton(FrameworkElement content, Popup popup)
        {
            if (content == null || popup == null) return;

            foreach (var nestedShell in FindVisualChildren<PopupShellContent>(content))
            {
                var closeButton = nestedShell.CloseButtonControl;
                if (closeButton == null) continue;

                // 用 Tag 记录已接线的 popup，避免 Opened 重试时重复订阅导致连关两次。
                if (ReferenceEquals(closeButton.Tag, popup)) return;
                closeButton.Tag = popup;
                closeButton.Click += (s, e) => AnimationsHelper.HidePopupWithSlideAndFade(popup);
                return; // 只需接最外层那个 Shell
            }
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) yield break;
            int childrenCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childrenCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T result) yield return result;
                foreach (var descendant in FindVisualChildren<T>(child))
                    yield return descendant;
            }
        }

        public void ApplyOrientation(FrameworkElement view, Orientation orientation)
        {
            _info.ApplyOrientation?.Invoke(view, orientation);
        }
    }
}
