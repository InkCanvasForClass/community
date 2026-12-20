using Ink_Canvas.WorkflowAutomation.Models;

namespace Ink_Canvas.WorkflowAutomation.Rules
{
    /// <summary>
    /// PPT放映中规则设置
    /// </summary>
    public class IsPPTSlideshowRuleSettings
    {
    }

    /// <summary>
    /// 判断当前是否处于PPT放映模式的规则。
    /// </summary>
    public static class IsPPTSlideshowRule
    {
        public const string RuleId = "inkcanvas.ispptslideshow";

        public static RuleRegistryInfo Register()
        {
            var info = new RuleRegistryInfo(RuleId, "PPT放映中", "Presentation")
            {
                SettingsType = typeof(IsPPTSlideshowRuleSettings)
            };

            info.Handle = Evaluate;

            return info;
        }

        public static bool Evaluate(object settings)
        {
            System.Diagnostics.Process[] pptProcs = null;
            System.Diagnostics.Process[] wppProcs = null;
            try
            {
                // 检测 PowerPoint 放映窗口
                pptProcs = System.Diagnostics.Process.GetProcessesByName("POWERPNT");
                foreach (var proc in pptProcs)
                {
                    if (proc.MainWindowTitle.Contains("PowerPoint Slide Show") ||
                        proc.MainWindowTitle.Contains("幻灯片放映"))
                    {
                        return true;
                    }
                }
                // 也检测 WPS 演示放映
                wppProcs = System.Diagnostics.Process.GetProcessesByName("wpp");
                foreach (var proc in wppProcs)
                {
                    if (proc.MainWindowTitle.Length > 0)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pptProcs != null)
                    foreach (var p in pptProcs)
                        try { p.Dispose(); } catch { }
                if (wppProcs != null)
                    foreach (var p in wppProcs)
                        try { p.Dispose(); } catch { }
            }
        }
    }
}
