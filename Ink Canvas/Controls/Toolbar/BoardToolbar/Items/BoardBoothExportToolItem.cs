using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    /// <summary>
    /// 视频展台：把展台相册里的照片导出成图片文件。
    /// 打开导出窗口后由用户勾选要导出的照片，默认全选。
    /// 仅在展台模式显示（showInBoothOnly）。
    /// </summary>
    internal sealed class BoardBoothExportToolItem : BoardBoothSvgIconItemBase
    {
        public override string Id => BoardToolbarRegistry.BoothExportItemId;
        public override string LocalizationKey => "Booth_Export";
        public override string Description => "视频展台导出照片";
        public override ButtonPosition DefaultPosition => ButtonPosition.Single;

        protected override string IconName => "booth-export";

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
        {
            host.Window.OpenBoothExportDialog();
        }
    }
}
