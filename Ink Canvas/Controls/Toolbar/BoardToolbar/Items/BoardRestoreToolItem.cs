using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    /// <summary>
    /// 白板工具栏「恢复」按钮：打开按天恢复实时保存墨迹的窗口。
    /// </summary>
    internal sealed class BoardRestoreToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => BoardToolbarRegistry.RestoreItemId;
        public override string LocalizationKey => "Board_Restore";
        public override string Description => "恢复按天实时保存的白板墨迹";
        public override string IconGeometry => XamlGraphicsIconGeometries.OpenIconGeometry;

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.Window.ShowRealtimeInkRestoreDialog();
    }
}
