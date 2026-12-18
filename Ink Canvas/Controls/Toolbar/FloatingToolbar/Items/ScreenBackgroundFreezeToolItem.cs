using Ink_Canvas.Properties;
using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.FloatingToolbar.Items
{
    internal sealed class ScreenBackgroundFreezeToolItem : ToolbarImageButtonItemBase
    {
        public override string Id => "builtin.screenBackgroundFreeze";
        public override string LocalizationKey => "FloatingBar_FreezeBackground";
        public override ToolbarRuleset DefaultHidingRuleset => ToolbarRuleset.AnnotationOnly().WithHideOnCollapsed();
        public override string Description => FloatingBarStrings.ToolbarItem_Desc_FreezeBackground;
        public override string IconGeometry => XamlGraphicsIconGeometries.FreezeIconGeometry;

        protected override void OnClick(IToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.Window.ToggleScreenBackgroundFreeze_MouseUp(sender, e);

        protected override void AfterBuild(IToolbarHost host, ToolbarImageButton view)
            => host.Window.AttachScreenBackgroundFreezeButton(view);
    }
}
