using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Effects;
using Ink_Canvas.Windows;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 白板按钮右键二级菜单内容控件
    /// 提供"全屏白板"和"小白板"两个选项
    /// </summary>
    public partial class WhiteboardModeSelectionPopupContent : UserControl
    {
        private readonly DropShadowEffect _shadowEffect;

        public Border FullWhiteboardBtn => FullWhiteboardMenuItem;
        public Border MiniWhiteboardBtn => MiniWhiteboardMenuItem;

        internal Border ShadowBorder => RootBorder;

        public event MouseButtonEventHandler FullWhiteboardClick;
        public event MouseButtonEventHandler MiniWhiteboardClick;

        public WhiteboardModeSelectionPopupContent()
        {
            InitializeComponent();
            _shadowEffect = RootBorder.Effect as DropShadowEffect;
            TapClickHelper.AttachTap(FullWhiteboardMenuItem, e => FullWhiteboardClick?.Invoke(FullWhiteboardMenuItem, e));
            TapClickHelper.AttachTap(MiniWhiteboardMenuItem, e => MiniWhiteboardClick?.Invoke(MiniWhiteboardMenuItem, e));
        }

        internal void AttachExternalShadow(ClickThroughShadowHost host)
        {
            if (_shadowEffect != null)
                host?.RegisterBorderShadow(RootBorder, _shadowEffect);
        }
    }
}
