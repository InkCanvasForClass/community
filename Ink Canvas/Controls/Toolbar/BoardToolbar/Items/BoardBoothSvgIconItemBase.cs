using iNKORE.UI.WPF.Modern.Common.IconKeys;
using iNKORE.UI.WPF.Modern.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    /// <summary>
    /// 视频展台专用工具栏组件的公共基类。图标统一从嵌入式 SVG 图标库读取，
    /// 由全局工具栏图标样式决定使用镂空或实心版本。
    /// </summary>
    internal abstract class BoardBoothSvgIconItemBase : BoardToolbarImageButtonItemBase
    {
        protected abstract string IconName { get; }

        public override string IconGeometry => ToolbarSvgIcons.Current(IconName);
        public override FontIconData? IconKey => ToolbarSvgIcons.GetOriginalFontIcon(IconName);

        /// <summary>
        /// 开关类组件的选中外观：背景用与「漫游/笔/橡皮」等选中组件相同的
        /// <c>FloatingBarAccentBrush</c>，文字与图标转为白色；未选中时恢复透明与常规前景色。
        /// </summary>
        protected static void SetActiveAppearance(BoardToolbarButton view, bool active)
        {
            if (view == null) return;

            var accent = Application.Current?.TryFindResource("FloatingBarAccentBrush") as Brush
                         ?? new SolidColorBrush(Color.FromRgb(37, 99, 235));
            var normal = Application.Current?.TryFindResource("FloatingBarForegroundBrush") as Brush
                         ?? Brushes.White;

            view.Background = active ? accent : Brushes.Transparent;
            view.IconBrush = active ? Brushes.White : normal;
            view.Foreground = active ? Brushes.White : normal;

            // 原版视频展台图标是 Fluent FontIcon，需要同步前景色。
            if (view.ButtonBorderControl?.Child is Grid grid)
            {
                foreach (var child in grid.Children)
                {
                    if (child is FontIcon fontIcon)
                        fontIcon.Foreground = active ? Brushes.White : normal;
                }
            }
        }
    }
}
