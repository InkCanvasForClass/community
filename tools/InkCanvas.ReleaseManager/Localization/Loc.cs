using System;
using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace InkCanvas.ReleaseManager.Localization
{
    internal static class Loc
    {
        private static readonly ResourceManager ResourceManager =
            new ResourceManager(
                "InkCanvas.ReleaseManager.Properties.ReleaseManagerStrings",
                typeof(Loc).Assembly);

        internal static string Get(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return string.Empty;
            return ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;
        }

        internal static string Format(string key, params object[] args)
        {
            string pattern = Get(key);
            return args == null || args.Length == 0
                ? pattern
                : string.Format(CultureInfo.CurrentCulture, pattern, args);
        }
    }

    [MarkupExtensionReturnType(typeof(string))]
    internal sealed class LocExtension : MarkupExtension
    {
        public LocExtension()
        {
        }

        public LocExtension(string key)
        {
            Key = key;
        }

        public string Key { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            return Loc.Get(Key);
        }
    }
}
