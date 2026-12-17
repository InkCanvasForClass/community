using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using iNKORE.UI.WPF.Modern.Common.IconKeys;
using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.FloatingToolbar.Items
{
    internal sealed class VideoBoothToolItem : ToolbarImageButtonItemBase
    {
        public override string Id => "builtin.videoBooth";
        public override string LocalizationKey => "Board_VideoBooth";
        public override string LabelLocalizationKey => "FloatingBar_VideoBoothShort";
        public override ToolbarRuleset DefaultHidingRuleset => ToolbarRuleset.AlwaysShow().WithHideOnCollapsed();
        public override string Description => Strings.GetString("Board_VideoBooth") ?? "视频展台";
        public override string IconGeometry => ToolbarSvgIcons.Current("video-booth");
        public override FontIconData? IconKey => ToolbarSvgIcons.GetOriginalFontIcon("video-booth");

        // 点击要打开白板 + 视频展台侧栏：等工具栏动画落定再执行。
        protected override bool OpensUiOnClick => true;

        protected override void OnClick(IToolbarHost host, object sender, MouseButtonEventArgs e)
        {
            host.Window.Dispatcher.Invoke(() =>
            {
                var mw = host.Window;
                if (mw == null) return;

                var mode = MainWindow.Settings?.Canvas?.VideoBoothMode ?? VideoBoothMode.BuiltIn;
                if (mode == VideoBoothMode.Seewo || (mode == VideoBoothMode.BuiltIn && MainWindow.Settings?.Canvas?.LaunchSeewoVideoShowcaseForWhiteboardBooth == true))
                {
                    // 开启希沃视频展台设置时：直接启动希沃视频展台
                    SoftwareLauncher.LaunchEasiCamera("希沃视频展台");
                }
                else if (mode == VideoBoothMode.Custom)
                {
                    // 开启自定义第三方展台软件时：直接启动自定义软件
                    SoftwareLauncher.LaunchCustomBooth(
                        MainWindow.Settings?.Canvas?.VideoBoothCustomAppPath,
                        MainWindow.Settings?.Canvas?.VideoBoothCustomAppArgs);
                }
                else
                {
                    // 浮动工具栏属于非白板入口：直接进入展台，展台内组件显示「最小化」。
                    mw.HandleVideoBoothToolbarClick(openedFromWhiteboardToolbar: false);
                }
            });
        }

        protected override void AfterBuild(IToolbarHost host, ToolbarImageButton view)
        {
            host.RegisterView(Id, view);
        }
    }
}
