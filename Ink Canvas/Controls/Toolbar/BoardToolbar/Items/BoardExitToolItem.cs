using Ink_Canvas.Properties;
using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    internal sealed class BoardExitToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => "board.exit";
        public override string LocalizationKey => "OldUI_Exit";
        public override string Description => "退出";
        public override ButtonPosition DefaultPosition => ButtonPosition.Last;

        public override string IconGeometry => ToolbarSvgIcons.Current("board-exit");

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
        {
            // 展台模式下「退出」= 彻底退出展台并回到桌面（清空照片与墨迹）；白板模式下为退出白板回到桌面
            if (host.Window.IsVideoBoothActive)
                host.Window.ExitVideoBoothAndClear();
            else
                host.ExitWhiteboard();
        }

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
        {
            UpdateLabel(view, host.Window);
            view.Loaded += (s, e) => UpdateLabel(view, host.Window);
            host.RegisterView(Id, view);
        }

        internal static void UpdateLabel(BoardToolbarButton view, MainWindow window)
        {
            if (view == null) return;

            view.Label = Strings.GetStringOrFallback("OldUI_Exit", "退出");
        }
    }
}
