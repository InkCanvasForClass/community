using Ink_Canvas.Properties;
using iNKORE.UI.WPF.Modern.Common.IconKeys;
using iNKORE.UI.WPF.Modern.Controls;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar
{
    internal abstract class BoardToolbarImageButtonItemBase : IBoardToolbarItem
    {
        public abstract string Id { get; }
        public virtual string Category => ToolbarCategories.ForBoardId(Id);
        public abstract string LocalizationKey { get; }
        public virtual ButtonPosition DefaultPosition => ButtonPosition.Middle;
        public virtual string Description => "";

        public virtual string DisplayName => Strings.GetString(LocalizationKey) ?? LocalizationKey;
        public virtual string LabelLocalizationKey => LocalizationKey;

        public virtual string IconGeometry => null;
        public virtual FontIconData? IconKey => null;

        public virtual Func<FrameworkElement> CustomSettingsPanelFactory => null;

        protected abstract void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e);

        protected virtual void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view) { }

        public FrameworkElement BuildView(IBoardToolbarHost host)
        {
            var btn = new BoardToolbarButton
            {
                Label = Strings.GetString(LabelLocalizationKey)
                        ?? Strings.GetString(LocalizationKey)
                        ?? LocalizationKey,
                Position = DefaultPosition
            };

            var iconKey = IconKey;
            if (iconKey != null)
            {
                btn.Loaded += (s, e) => btn.Dispatcher.BeginInvoke(
                    new Action(() => ReplaceImageWithFontIcon(btn, iconKey.Value)));
            }
            else if (!string.IsNullOrEmpty(IconGeometry))
                btn.IconGeometry = IconGeometry;

            btn.ButtonMouseUp += (s, e) => OnClick(host, s, e);
            AfterBuild(host, btn);
            return btn;
        }

        private static void ReplaceImageWithFontIcon(BoardToolbarButton btn, FontIconData icon)
        {
            if (btn?.ButtonBorderControl?.Child is not Grid grid) return;

            Image oldIcon = null;
            foreach (var child in grid.Children)
            {
                if (child is FontIcon) return;
                if (child is Image image)
                {
                    oldIcon = image;
                    break;
                }
            }

            if (oldIcon == null) return;

            var fontIcon = new FontIcon
            {
                Icon = icon,
                Width = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = 24,
                Margin = new Thickness(0, -1, 0, 0)
            };
            if (btn.Foreground is Brush foreground)
                fontIcon.Foreground = foreground;

            int index = grid.Children.IndexOf(oldIcon);
            if (index < 0) return;
            grid.Children.RemoveAt(index);
            grid.Children.Insert(index, fontIcon);
        }

        public void ApplyPosition(FrameworkElement view, ButtonPosition position)
        {
            if (view is BoardToolbarButton btn)
            {
                btn.Position = position;
            }
        }
    }
}
