using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Ink_Canvas;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Xunit;

// App.RootPath 与 SettingsManager.Settings 是进程级状态。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace InkCanvas.PPT.Tests
{
    internal sealed class TestWorkspace : IDisposable
    {
        private readonly string _previousRoot = App.RootPath;
        private readonly Settings _previousSettings = SettingsManager.Settings;
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));

        public TestWorkspace()
        {
            Directory.CreateDirectory(Root);
            App.RootPath = Root + Path.DirectorySeparatorChar;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Advanced.IsLogEnabled = false;
            SettingsManager.Settings.Automation.AutoSavedStrokesLocation = Root;
        }

        public void Dispose()
        {
            SettingsManager.Settings = _previousSettings;
            App.RootPath = _previousRoot;
            Directory.Delete(Root, true);
        }

        public static Task OnSta(Action action)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { action(); done.SetResult(true); }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }
    }
}
