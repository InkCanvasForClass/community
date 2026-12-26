using System;
using Ink_Canvas.Helpers;

namespace InkCanvas.RawInputHelper
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Windows7CompatibilityBootstrap.SuppressWindowsLoaderDialogs();

            if (!RawInputHelperHost.IsHelperCommand(args))
                return 2;

            return RawInputHelperHost.Run(args);
        }
    }
}
