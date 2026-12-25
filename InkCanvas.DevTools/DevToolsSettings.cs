using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace InkCanvas.DevTools
{
    internal sealed class DevToolsSettings
    {
        public string ProjectDirectory { get; set; } = "Ink Canvas";
        public string Mode { get; set; } = nameof(BuildMode.Debug);
        public string Architecture { get; set; } = "x64";
        public string RuntimeMode { get; set; } = nameof(RuntimeSelection.FrameworkDependent);
        public string OutputLayout { get; set; } = "Standard";
        public bool AutoWrap { get; set; }
    }

    internal static class DevToolsSettingsStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        public static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InkCanvasForClass",
            "DevTools",
            "settings.json");

        public static DevToolsSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return new DevToolsSettings();
                string json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<DevToolsSettings>(json, JsonOptions) ?? new DevToolsSettings();
            }
            catch
            {
                return new DevToolsSettings();
            }
        }

        public static void Save(DevToolsSettings settings)
        {
            if (settings == null) return;
            try
            {
                string path = SettingsPath;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonSerializer.Serialize(settings, JsonOptions);
                string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
            }
        }
    }
}
