using System.Windows.Controls;

namespace Ink_Canvas.Windows.FeedbackPages
{
    /// <summary>
    /// 反馈页面1：环境信息选择页面。
    /// 允许用户选择要包含在反馈中的系统环境信息。
    /// </summary>
    public partial class FeedbackPage1 : UserControl
    {
        public FeedbackPage1()
        {
            InitializeComponent();
            HandyChromeSurfaceResources.Attach(Resources);
        }
    }
}
