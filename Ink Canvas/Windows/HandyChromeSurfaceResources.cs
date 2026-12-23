using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// Handy chrome 窗口及其内容的表面覆盖层：把 HandyControls 主题里的 RegionBrush /
    /// SecondaryRegionBrush / BorderBrush 等换成低透明度画刷，让 Mica 从窗口和控件背后透出来。
    /// 窗口和独立页面都把它合并在 hc:Theme 之后；<see cref="ReapplyAll"/> 原地更新所有登记字典。
    /// </summary>
    internal static class HandyChromeSurfaceResources
    {
        private static readonly List<WeakReference<ResourceDictionary>> Registries =
            new List<WeakReference<ResourceDictionary>>();

        /// <summary>当前窗口解析出来的深浅色，供新创建的页面直接取用。</summary>
        public static bool CurrentIsDark { get; private set; } = true;

        /// <summary>当前是否有窗口背景效果；无背景时必须回退到 hc 主题的不透明画刷。</summary>
        public static bool CurrentTranslucent { get; private set; } = true;

        private static readonly string[] ThemeBrushKeys =
        {
            "RegionBrush", "SecondaryRegionBrush", "ThirdlyRegionBrush", "BackgroundBrush",
            "BorderBrush", "SecondaryBorderBrush", "DarkDefaultBrush"
        };

        public static ResourceDictionary Create(bool isDark)
        {
            return Create(isDark, CurrentTranslucent);
        }

        public static ResourceDictionary Create(bool isDark, bool translucent)
        {
            var dictionary = new ResourceDictionary();
            Update(dictionary, isDark, translucent);

            lock (Registries)
            {
                Registries.RemoveAll(reference => !reference.TryGetTarget(out _));
                Registries.Add(new WeakReference<ResourceDictionary>(dictionary));
            }

            return dictionary;
        }

        public static ResourceDictionary Attach(ResourceDictionary resources)
        {
            if (resources == null) return null;

            var dictionary = Create(CurrentIsDark, CurrentTranslucent);
            resources.MergedDictionaries.Add(dictionary);
            return dictionary;
        }

        public static void ReapplyAll(bool isDark, bool translucent)
        {
            CurrentIsDark = isDark;
            CurrentTranslucent = translucent;

            lock (Registries)
            {
                Registries.RemoveAll(reference => !reference.TryGetTarget(out _));
                foreach (var reference in Registries)
                {
                    if (reference.TryGetTarget(out var dictionary))
                    {
                        Update(dictionary, isDark, translucent);
                    }
                }
            }
        }

        private static void Update(ResourceDictionary dictionary, bool isDark, bool translucent)
        {
            if (translucent)
            {
                // 深色只留 4%~14% 白，浅色留 12%~26% 白/黑：够区分层级，又能透出 Mica。
                dictionary["RegionBrush"] = Brush(isDark ? (byte)0x1A : (byte)0x33, 0xFF);
                dictionary["SecondaryRegionBrush"] = Brush(isDark ? (byte)0x12 : (byte)0x26, 0xFF);
                dictionary["ThirdlyRegionBrush"] = Brush(isDark ? (byte)0x1F : (byte)0x3D, 0xFF);
                dictionary["BackgroundBrush"] = Brush(isDark ? (byte)0x0A : (byte)0x1A, 0xFF);
                dictionary["BorderBrush"] = isDark
                    ? Brush(0x26, 0xFF)
                    : Brush(0x2E, 0x00);
                dictionary["SecondaryBorderBrush"] = isDark
                    ? Brush(0x1C, 0xFF)
                    : Brush(0x24, 0x00);
                dictionary["DarkDefaultBrush"] = isDark
                    ? Brush(0x12, 0xFF)
                    : Brush(0x1F, 0x00);
            }
            else
            {
                // 无窗口背景时去掉覆盖，让 DynamicResource 回退到 hc 主题的不透明画刷，
                // 否则深色主题会叠在半透明层上，窗口颜色变灰/发白。
                foreach (var key in ThemeBrushKeys)
                {
                    dictionary.Remove(key);
                }
            }

            // 下拉弹层底色：Popup 里叠在页面内容上，需要比 RegionBrush 更实一些才读得清；
            // 保持半透明（不模糊），能隐约看到背后的内容。
            dictionary["SettingsComboBoxDropDownBrush"] = isDark
                ? Frozen(0xC8, 0x1C, 0x1C, 0x1C)
                : Frozen(0xD4, 0xFA, 0xFA, 0xFA);

            // 卡片左侧图标：hc 的 TextIconBrush 固定为白色（原本给强调色按钮用），
            // 浅色主题下白图标会看不见；这里按主题给一个中性图标色，两类卡片共用。
            dictionary["SettingsIconBrush"] = isDark
                ? Frozen(0xE6, 0xFF, 0xFF, 0xFF)
                : Frozen(0xE6, 0x21, 0x21, 0x21);

            // 文字：主文字必须随底层表面一起切换；次要/三级文字再通过透明度拉开层级。
            dictionary["PrimaryTextBrush"] = Brush(0xFF, isDark ? (byte)0xFF : (byte)0x00);
            dictionary["SecondaryTextBrush"] = Brush(0xE6, isDark ? (byte)0xFF : (byte)0x00);
            dictionary["ThirdlyTextBrush"] = Brush(0xE6, isDark ? (byte)0xFF : (byte)0x00);

            // 设置开关：选中轨道用亮蓝色（避免默认深蓝），未选中圆点按主题给中性灰，选中圆点为白色。
            dictionary["SettingsSwitchTrackOnBrush"] = Solid(0x5B, 0x9D, 0xF9);
            dictionary["SettingsSwitchThumbOffBrush"] = isDark
                ? Solid(0xDE, 0xDE, 0xDE)
                : Solid(0x6B, 0x6B, 0x6B);
            dictionary["SettingsSwitchThumbOnBrush"] = Solid(0xFF, 0xFF, 0xFF);
        }

        private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush Solid(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush Brush(byte alpha, byte channel)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, channel, channel, channel));
            brush.Freeze();
            return brush;
        }
    }
}
