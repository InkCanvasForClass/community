using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace InkCanvas.WinRTInk.Tests
{
    public static class Strings
    {
        private static readonly ResourceManager Resources = new ResourceManager(typeof(Strings));

        public static string WindowTitle => Get();
        public static string ModeLabel => Get();
        public static string WriteMode => Get();
        public static string PassThroughMode => Get();
        public static string HiddenMode => Get();
        public static string ResetButton => Get();
        public static string ScenarioHint => Get();
        public static string CanvasTitle => Get();
        public static string CanvasProbe => Get();
        public static string TargetTitle => Get();
        public static string TargetHint => Get();
        public static string ChromeProbe => Get();
        public static string FloatingBarToggle => Get();
        public static string FloatingBarTitle => Get();
        public static string FloatingBarProbe => Get();
        public static string CountsFormat => Get();
        public static string NoGateInput => Get();
        public static string LastGateFormat => Get();
        public static string MouseInput => Get();
        public static string TouchInput => Get();
        public static string PenInput => Get();
        public static string AllowInk => Get();
        public static string BlockAndForward => Get();
        public static string BlockSilently => Get();
        public static string Starting => Get();
        public static string Ready => Get();
        public static string InkFailureFormat => Get();
        public static string PresenterNotReady => Get();
        public static string SmokeCheckFormat => Get();
        public static string OverlayStillAlive => Get();
        public static string SmokePassed => Get();
        public static string SmokeFailedFormat => Get();

        internal static string Format(string key, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, Get(key), args);

        private static string Get([CallerMemberName] string key = null)
        {
            var culture = CultureInfo.CurrentUICulture;
            if (culture.TwoLetterISOLanguageName == "en" && culture.Name != "en-US")
                culture = CultureInfo.GetCultureInfo("en-US");

            return Resources.GetString(key, culture) ?? throw new MissingManifestResourceException(key);
        }
    }
}
