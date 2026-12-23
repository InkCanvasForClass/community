using System.Windows.Controls;

namespace Ink_Canvas.Windows.FeedbackPages
{
    /// <summary>
    /// 反馈页面2：环境信息预览页面。
    /// 展示用户选择要包含在反馈中的系统环境信息。
    /// </summary>
    public partial class FeedbackPage2 : UserControl
    {
        public FeedbackPage2()
        {
            InitializeComponent();
            HandyChromeSurfaceResources.Attach(Resources);
        }
    }
}
