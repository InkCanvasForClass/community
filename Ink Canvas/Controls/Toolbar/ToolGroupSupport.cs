using Ink_Canvas.Properties;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls.Toolbar
{
    internal sealed class ToolGroupMember
    {
        public string Id { get; init; }
        public int? PenVariant { get; init; }
        public int? EraserVariant { get; init; }
        public bool GroupedMember { get; init; }
        public bool IntegratedEraser { get; init; }
        public bool TemporaryWhenActive { get; init; }
    }

    internal static class ToolGroupSettings
    {
        public const string ModeKey = "toolGroupMode";
        public const string ShowPrimaryKey = "toolGroupShowPrimary";
        public const string ShowSecondaryKey = "toolGroupShowSecondary";
        public const string ShowTertiaryKey = "toolGroupShowTertiary";

        public static bool IsPenController(string id)
            => id is "builtin.pen" or "board.pen";

        public static bool IsEraserController(string id)
            => id is "builtin.eraser" or "board.eraser";

        public static bool IsController(string id)
            => IsPenController(id) || IsEraserController(id);

        public static bool IsIntegrated(string id, Func<string, string> getSetting)
        {
            var mode = getSetting?.Invoke(ModeKey);
            if (string.Equals(mode, "integrated", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(mode, "grouped", StringComparison.OrdinalIgnoreCase)) return false;
            return IsPenController(id);
        }

        public static bool GetBool(Func<string, string> getSetting, string key, bool defaultValue)
        {
            var value = getSetting?.Invoke(key);
            return bool.TryParse(value, out var parsed) ? parsed : defaultValue;
        }

        public static IReadOnlyList<ToolGroupMember> GetRenderMembers(
            string id,
            Func<string, string> getSetting)
            => GetRenderMembers(id, getSetting, includeTemporary: false);

        public static IReadOnlyList<ToolGroupMember> GetRenderMembers(
            string id,
            Func<string, string> getSetting,
            bool includeTemporary)
        {
            if (IsPenController(id))
            {
                if (IsIntegrated(id, getSetting))
                {
                    return new[]
                    {
                        new ToolGroupMember { Id = id }
                    };
                }

                var isBoard = id.StartsWith("board.", StringComparison.OrdinalIgnoreCase);
                var prefix = isBoard ? "board." : "builtin.";
                var showPrimary = GetBool(getSetting, ShowPrimaryKey, true);
                var showSecondary = GetBool(getSetting, ShowSecondaryKey, false);
                var showTertiary = GetBool(getSetting, ShowTertiaryKey, false);
                if (!showPrimary && !showSecondary && !showTertiary)
                    showPrimary = true;

                var members = new List<ToolGroupMember>(3);
                if (showPrimary || includeTemporary)
                {
                    members.Add(new ToolGroupMember
                    {
                        Id = id,
                        PenVariant = 0,
                        GroupedMember = true,
                        TemporaryWhenActive = !showPrimary
                    });
                }
                if (showSecondary || includeTemporary)
                {
                    members.Add(new ToolGroupMember
                    {
                        Id = prefix + "highlighter",
                        PenVariant = 1,
                        GroupedMember = true,
                        TemporaryWhenActive = !showSecondary
                    });
                }
                if (showTertiary || includeTemporary)
                {
                    members.Add(new ToolGroupMember
                    {
                        Id = prefix + "laserPen",
                        PenVariant = 2,
                        GroupedMember = true,
                        TemporaryWhenActive = !showTertiary
                    });
                }

                return members;
            }

            if (IsEraserController(id))
            {
                if (IsIntegrated(id, getSetting))
                {
                    return new[]
                    {
                        new ToolGroupMember
                        {
                            Id = id,
                            IntegratedEraser = true
                        }
                    };
                }

                var isBoard = id.StartsWith("board.", StringComparison.OrdinalIgnoreCase);
                var showPrimary = GetBool(getSetting, ShowPrimaryKey, true);
                var showSecondary = GetBool(getSetting, ShowSecondaryKey, false);
                if (!showPrimary && !showSecondary)
                    showPrimary = true;

                var members = new List<ToolGroupMember>(2);
                if (showPrimary || includeTemporary)
                {
                    members.Add(new ToolGroupMember
                    {
                        Id = id,
                        EraserVariant = 0,
                        GroupedMember = true,
                        TemporaryWhenActive = !showPrimary
                    });
                }
                if (showSecondary || includeTemporary)
                {
                    members.Add(new ToolGroupMember
                    {
                        Id = isBoard ? "board.strokeEraser" : "builtin.eraserByStrokes",
                        EraserVariant = 1,
                        GroupedMember = true,
                        TemporaryWhenActive = !showSecondary
                    });
                }

                return members;
            }

            return new[] { new ToolGroupMember { Id = id } };
        }
    }

    internal static class ToolGroupViewProperties
    {
        private const int NoVariant = -1;

        public static readonly DependencyProperty PenVariantProperty = DependencyProperty.RegisterAttached(
            "PenVariant",
            typeof(int),
            typeof(ToolGroupViewProperties),
            new PropertyMetadata(NoVariant));

        public static readonly DependencyProperty EraserVariantProperty = DependencyProperty.RegisterAttached(
            "EraserVariant",
            typeof(int),
            typeof(ToolGroupViewProperties),
            new PropertyMetadata(NoVariant));

        public static readonly DependencyProperty IntegratedEraserProperty = DependencyProperty.RegisterAttached(
            "IntegratedEraser",
            typeof(bool),
            typeof(ToolGroupViewProperties),
            new PropertyMetadata(false));

        public static readonly DependencyProperty TemporaryWhenActiveProperty = DependencyProperty.RegisterAttached(
            "TemporaryWhenActive",
            typeof(bool),
            typeof(ToolGroupViewProperties),
            new PropertyMetadata(false));

        public static int GetPenVariant(DependencyObject obj)
            => (int)obj.GetValue(PenVariantProperty);

        public static void SetPenVariant(DependencyObject obj, int value)
            => obj.SetValue(PenVariantProperty, value);

        public static int? TryGetPenVariant(DependencyObject obj)
        {
            if (obj == null) return null;
            var value = GetPenVariant(obj);
            return value >= 0 ? value : (int?)null;
        }

        public static int GetEraserVariant(DependencyObject obj)
            => (int)obj.GetValue(EraserVariantProperty);

        public static void SetEraserVariant(DependencyObject obj, int value)
            => obj.SetValue(EraserVariantProperty, value);

        public static int? TryGetEraserVariant(DependencyObject obj)
        {
            if (obj == null) return null;
            var value = GetEraserVariant(obj);
            return value >= 0 ? value : (int?)null;
        }

        public static bool GetIntegratedEraser(DependencyObject obj)
            => (bool)obj.GetValue(IntegratedEraserProperty);

        public static void SetIntegratedEraser(DependencyObject obj, bool value)
            => obj.SetValue(IntegratedEraserProperty, value);

        public static bool GetTemporaryWhenActive(DependencyObject obj)
            => obj != null && (bool)obj.GetValue(TemporaryWhenActiveProperty);

        public static void SetTemporaryWhenActive(DependencyObject obj, bool value)
            => obj.SetValue(TemporaryWhenActiveProperty, value);

        /// <summary>
        /// 拆分模式下用户关闭的成员按钮平时隐藏，但当用户在菜单中切换到该笔型或橡皮类型时临时显示并承载高亮。
        /// </summary>
        public static bool ShouldHideTemporaryView(
            DependencyObject obj,
            string activeToolMode,
            int activePenType)
        {
            if (obj == null || !GetTemporaryWhenActive(obj))
                return false;

            if (TryGetPenVariant(obj) is int penVariant)
            {
                bool isPenTool = string.Equals(activeToolMode, "pen", StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(activeToolMode, "color", StringComparison.OrdinalIgnoreCase);
                return !(isPenTool && activePenType == penVariant);
            }

            if (TryGetEraserVariant(obj) is int eraserVariant)
            {
                if (eraserVariant == 0)
                    return !string.Equals(activeToolMode, "eraser", StringComparison.OrdinalIgnoreCase);
                if (eraserVariant == 1)
                    return !string.Equals(activeToolMode, "eraserByStrokes", StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }
    }

    internal static class ToolGroupSettingsPanelBuilder
    {
        private sealed class GroupOption
        {
            public string Key { get; init; }
            public string Label { get; init; }
            public bool DefaultValue { get; init; }
            public CheckBox CheckBox { get; set; }
        }

        public static FrameworkElement Build(
            string componentId,
            Func<string, string> getSetting,
            Action<string, object> setSetting,
            Action onChanged)
        {
            if (!ToolGroupSettings.IsController(componentId)
                || getSetting == null
                || setSetting == null
                || onChanged == null)
            {
                return null;
            }

            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };

            var modeCombo = new ComboBox
            {
                MinWidth = 120,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            modeCombo.Items.Add(new ComboBoxItem
            {
                Content = FloatingBarStrings.ToolbarComponent_Integrated,
                Tag = "integrated"
            });
            modeCombo.Items.Add(new ComboBoxItem
            {
                Content = FloatingBarStrings.ToolbarComponent_Grouped,
                Tag = "grouped"
            });
            modeCombo.SelectedIndex = ToolGroupSettings.IsIntegrated(componentId, getSetting) ? 0 : 1;

            var modeCard = new Windows.SettingsViews.Handy.SettingsCard
            {
                Header = FloatingBarStrings.ToolbarPage_DisplayMode,
                Description = FloatingBarStrings.ToolbarComponent_DisplayModeDesc,
                Content = modeCombo
            };
            panel.Children.Add(modeCard);

            var options = new List<GroupOption>();
            if (ToolGroupSettings.IsPenController(componentId))
            {
                options.Add(new GroupOption
                {
                    Key = ToolGroupSettings.ShowPrimaryKey,
                    Label = FloatingBarStrings.Board_WritingPen,
                    DefaultValue = true
                });
                options.Add(new GroupOption
                {
                    Key = ToolGroupSettings.ShowSecondaryKey,
                    Label = FloatingBarStrings.Board_Highlighter,
                    DefaultValue = false
                });
                options.Add(new GroupOption
                {
                    Key = ToolGroupSettings.ShowTertiaryKey,
                    Label = FloatingBarStrings.Board_LaserPen,
                    DefaultValue = false
                });
            }
            else
            {
                options.Add(new GroupOption
                {
                    Key = ToolGroupSettings.ShowPrimaryKey,
                    Label = FloatingBarStrings.FloatingBar_AreaEraser,
                    DefaultValue = true
                });
                options.Add(new GroupOption
                {
                    Key = ToolGroupSettings.ShowSecondaryKey,
                    Label = FloatingBarStrings.Board_StrokeEraser,
                    DefaultValue = false
                });
            }

            var optionsPanel = new WrapPanel();
            var optionsCard = new Windows.SettingsViews.Handy.SettingsCard
            {
                Header = FloatingBarStrings.ToolbarComponent_GroupedItems,
                Description = FloatingBarStrings.ToolbarComponent_GroupedItemsDesc,
                ContentBelow = true,
                Content = optionsPanel,
                Visibility = modeCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed
            };

            var suppress = false;
            foreach (var option in options)
            {
                var checkBox = new CheckBox
                {
                    Content = option.Label,
                    IsChecked = ToolGroupSettings.GetBool(getSetting, option.Key, option.DefaultValue),
                    Margin = new Thickness(0, 0, 16, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                option.CheckBox = checkBox;
                var captured = option;
                checkBox.Checked += (_, _) => SaveOption(captured);
                checkBox.Unchecked += (_, _) => SaveOption(captured);
                optionsPanel.Children.Add(checkBox);
            }

            void SaveOption(GroupOption option)
            {
                if (suppress) return;

                var anyChecked = false;
                foreach (var candidate in options)
                {
                    if (candidate.CheckBox.IsChecked == true)
                    {
                        anyChecked = true;
                        break;
                    }
                }

                if (!anyChecked)
                {
                    suppress = true;
                    option.CheckBox.IsChecked = true;
                    suppress = false;
                    return;
                }

                setSetting(option.Key, option.CheckBox.IsChecked == true);
                onChanged();
            }

            modeCombo.SelectionChanged += (_, _) =>
            {
                if (suppress) return;
                var grouped = modeCombo.SelectedIndex == 1;
                setSetting(ToolGroupSettings.ModeKey, grouped ? "grouped" : "integrated");
                optionsCard.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
                onChanged();
            };

            panel.Children.Add(optionsCard);
            return panel;
        }
    }
}
