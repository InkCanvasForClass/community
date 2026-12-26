using Ink_Canvas.Helpers;
using System;
using System.Runtime.CompilerServices;

namespace Ink_Canvas
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Helpers.Windows7CompatibilityBootstrap.SuppressWindowsLoaderDialogs();

            // Versioned layout updates run headless: they must finish the handoff before
            // WPF loads any assemblies from the newly activated version directory.
            if (VersionedUpdateManager.TryHandleLayoutUpdateCommand(args, out int layoutUpdateExitCode))
                return layoutUpdateExitCode;

            return RunApplication();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunApplication()
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
            return 0;
        }
    }
}
