using Ink_Canvas.Helpers;
using Ink_Canvas.WorkflowAutomation.Abstractions;
using Ink_Canvas.WorkflowAutomation.Actions;
using System;
using System.Diagnostics;

namespace Ink_Canvas.WorkflowAutomation.ActionHandlers
{
    public class KillProcessActionHandler
    {
        public KillProcessActionHandler(IActionService actionService)
        {
            actionService.RegisterActionHandler("inkcanvas.killprocess", (settings, guid) =>
            {
                var s = settings as KillProcessActionSettings;
                if (s == null || string.IsNullOrEmpty(s.ProcessName)) return;

                Process[] processes = null;
                try
                {
                    processes = Process.GetProcessesByName(s.ProcessName);
                    foreach (var process in processes)
                    {
                        try { process.Kill(); }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[Automation] 结束进程 处理器: 结束进程 \"{s.ProcessName}\" 中的某个进程失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Automation] 结束进程 处理器: 枚举进程 \"{s.ProcessName}\" 失败: {ex.Message}", LogHelper.LogType.Info);
                }
                finally
                {
                    if (processes != null)
                        foreach (var p in processes)
                            try { p.Dispose(); } catch { }
                }
            });
        }
    }
}
