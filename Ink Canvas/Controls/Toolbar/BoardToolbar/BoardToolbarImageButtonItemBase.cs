using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Properties;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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
        public virtual string IconGlyph => null;
        public virtual bool DefaultShowSeparateBorder => false;
        public virtual bool DefaultRedStyleIcon => false;
        public virtual bool DefaultRedStyleText => false;
        public virtual FloatingToolbar.ToolbarRuleset DefaultHidingRuleset => null;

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

            var iconGlyph = IconGlyph;
            if (!string.IsNullOrEmpty(iconGlyph))
            {
                btn.Loaded += (s, e) => btn.Dispatcher.BeginInvoke(
                    new Action(() => ReplaceImageWithGlyph(btn, iconGlyph)));
            }
            else if (!string.IsNullOrEmpty(IconGeometry))
                btn.IconGeometry = IconGeometry;

            btn.ButtonMouseUp += (s, e) => OnClick(host, s, e);
            AfterBuild(host, btn);
            return btn;
        }

        private static void ReplaceImageWithGlyph(BoardToolbarButton btn, string glyph)
        {
            if (btn?.ButtonBorderControl?.Child is not Grid grid) return;

            Image oldIcon = null;
            foreach (var child in grid.Children)
            {
                if (child is DependencyObject dependencyObject
                    && ToolbarGlyphVisual.IsGlyphElement(dependencyObject))
                {
                    return;
                }
                if (child is Image image)
                {
                    oldIcon = image;
                    break;
                }
            }

            if (oldIcon == null) return;

            var glyphElement = ToolbarGlyphVisual.Create(glyph, 20, new Thickness(0));
            if (BoardToolbarRegistry.GetUseRedStyleIcon(btn))
            {
                var redBrush = BoardToolbarRegistry.ResolveRedStyleBrush(btn);
                if (redBrush != null)
                    glyphElement.Foreground = redBrush;
            }

            int index = grid.Children.IndexOf(oldIcon);
            if (index < 0) return;
            grid.Children.RemoveAt(index);
            grid.Children.Insert(index, glyphElement);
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
