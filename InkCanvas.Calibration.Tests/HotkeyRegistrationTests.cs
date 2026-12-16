using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Input;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Plugins;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Handy;
using Ink_Canvas.Windows.SettingsViews.Pages;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;

namespace InkCanvas.Calibration.Tests
{
    internal static class HotkeyRegistrationTests
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void RunAll()
        {
            SettingsRoundTripPreservesPluginFallback();
            HotkeyPageShowsPluginFallbackOnlyWhenMasterSwitchIsOff();
            PluginHotkeyFollowsMasterSwitchFallback();
            PluginHotkeyRemainsAvailableWhenMasterSwitchIsOn();
        }

        private static void SettingsRoundTripPreservesPluginFallback()
        {
            var defaults = new Settings();
            Check(!defaults.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff,
                "Plugin hotkeys must remain disabled by default when the master switch is off");

            defaults.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = true;
            string json = JsonConvert.SerializeObject(defaults);
            Check(json.Contains("\"allowPluginHotkeysWhenGlobalHotkeysOff\":true"),
                "Settings JSON must persist the plugin fallback option");

            var restored = JsonConvert.DeserializeObject<Settings>(json);
            Check(restored.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff,
                "Plugin fallback option must survive a settings round trip");
        }

        private static void HotkeyPageShowsPluginFallbackOnlyWhenMasterSwitchIsOff()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = CreateSettings(masterEnabled: false, pluginFallbackEnabled: true);
                var page = new HotkeyPage();
                var allowCard = (LabeledSettingsCard)page.FindName("CardAllowPluginHotkeysWhenGlobalHotkeysOff");
                Check(allowCard != null, "Hotkey page must contain the plugin fallback card");
                var undoItem = (HotkeyItem)page.FindName("UndoHotkey");
                Check(undoItem?.FindName("RootCard") is SettingsCard,
                    "Hotkey rows must use the settings-center card template");

                typeof(HotkeyPage).GetMethod("LoadMouseModeSetting", Members).Invoke(page, null);
                Check(allowCard.IsOn, "Plugin fallback card must reflect the saved setting");
                Check(allowCard.ShowWhen && allowCard.Visibility == Visibility.Visible,
                    "Plugin fallback card must be visible while the master switch is off");

                SettingsManager.Settings.Appearance.EnableGlobalHotkeys = true;
                typeof(HotkeyPage).GetMethod("LoadMouseModeSetting", Members).Invoke(page, null);
                Check(!allowCard.ShowWhen && allowCard.Visibility == Visibility.Collapsed,
                    "Plugin fallback card must collapse while the master switch is on");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void PluginHotkeyFollowsMasterSwitchFallback()
        {
            var previousSettings = SettingsManager.Settings;
            MainWindow window = null;
            GlobalHotkeyManager manager = null;
            try
            {
                SettingsManager.Settings = CreateSettings(masterEnabled: false, pluginFallbackEnabled: false);
                (window, manager) = CreateManager();
                var service = new HotkeyService(window);

                const string hotkeyId = "tests.plugin.fallback";
                uint modifiers = (uint)(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
                uint key = (uint)KeyInterop.VirtualKeyFromKey(Key.F24);

                bool registered = service.Register(hotkeyId, modifiers, key, () => { });
                Check(!registered, "Plugin hotkey should not activate while both switches are off");
                Check(manager.RegisteredHotkeyCount == 0 && manager.RegisteredPluginHotkeyCount == 0,
                    "No hotkey should be registered while both switches are off");
                Check(GetPluginRequests(manager).ContainsKey(hotkeyId),
                    "Host must remember a pending plugin hotkey request");
                Check(!service.IsRegistered(hotkeyId), "Pending plugin hotkey must report inactive");

                SettingsManager.Settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = true;
                manager.RefreshHotkeyRegistrationFromSettings();
                Check(manager.RegisteredHotkeyCount == 0,
                    "Built-in hotkeys must stay off while the master switch is off");
                Check(manager.RegisteredPluginHotkeyCount == 1 && service.IsRegistered(hotkeyId),
                    "Plugin hotkey must activate when the fallback option is enabled");

                manager.UpdateHotkeyStateForToolMode(isMouseMode: true);
                Check(manager.RegisteredHotkeyCount == 0 && manager.RegisteredPluginHotkeyCount == 1,
                    "Mouse mode must not disable plugin hotkeys");

                manager.DisableHotkeyRegistration();
                Check(manager.RegisteredPluginHotkeyCount == 0 && GetPluginRequests(manager).ContainsKey(hotkeyId),
                    "Explicit disable must unregister active plugin hotkeys but keep their request");

                manager.EnableHotkeyRegistration();
                Check(manager.RegisteredHotkeyCount == 0 && manager.RegisteredPluginHotkeyCount == 1,
                    "Re-enabling must restore only plugin hotkeys while the master switch is off");

                SettingsManager.Settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = false;
                manager.RefreshHotkeyRegistrationFromSettings();
                Check(manager.RegisteredPluginHotkeyCount == 0 && !service.IsRegistered(hotkeyId),
                    "Disabling the fallback option must unregister active plugin hotkeys");

                SettingsManager.Settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = true;
                manager.RefreshHotkeyRegistrationFromSettings();
                Check(manager.RegisteredPluginHotkeyCount == 1 && service.IsRegistered(hotkeyId),
                    "Re-enabling the fallback option must restore the pending plugin hotkey");

                Check(service.Unregister(hotkeyId), "Plugin hotkey request should be removable");
                Check(manager.RegisteredPluginHotkeyCount == 0 && !GetPluginRequests(manager).ContainsKey(hotkeyId),
                    "Unregister must remove both active registration and pending request");
            }
            finally
            {
                Dispose(manager, window, previousSettings);
            }
        }

        private static void PluginHotkeyRemainsAvailableWhenMasterSwitchIsOn()
        {
            var previousSettings = SettingsManager.Settings;
            MainWindow window = null;
            GlobalHotkeyManager manager = null;
            try
            {
                SettingsManager.Settings = CreateSettings(masterEnabled: true, pluginFallbackEnabled: false);
                (window, manager) = CreateManager();
                var service = new HotkeyService(window);

                const string hotkeyId = "tests.plugin.master-on";
                uint modifiers = (uint)(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
                uint key = (uint)KeyInterop.VirtualKeyFromKey(Key.F23);

                Check(service.Register(hotkeyId, modifiers, key, () => { }),
                    "Plugin hotkey should register when the master switch is on");
                Check(manager.RegisteredPluginHotkeyCount == 1 && service.IsRegistered(hotkeyId),
                    "Plugin hotkey should be active while the master switch is on");

                Check(service.Unregister(hotkeyId), "Master-switch plugin hotkey should unregister");
                Check(manager.RegisteredPluginHotkeyCount == 0 && !service.IsRegistered(hotkeyId),
                    "Unregister must remove the active master-switch plugin hotkey");
            }
            finally
            {
                Dispose(manager, window, previousSettings);
            }
        }

        private static Settings CreateSettings(bool masterEnabled, bool pluginFallbackEnabled)
        {
            var settings = new Settings();
            settings.Advanced.EnableMultiScreenSupport = false;
            settings.Appearance.EnableGlobalHotkeys = masterEnabled;
            settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = pluginFallbackEnabled;
            return settings;
        }

        private static (MainWindow Window, GlobalHotkeyManager Manager) CreateManager()
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            typeof(Window).GetConstructor(Type.EmptyTypes).Invoke(window, Array.Empty<object>());
            var manager = new GlobalHotkeyManager(window);
            typeof(MainWindow).GetField("_globalHotkeyManager", Members).SetValue(window, manager);
            return (window, manager);
        }

        private static Dictionary<string, GlobalHotkeyManager.HotkeyInfo> GetPluginRequests(GlobalHotkeyManager manager)
        {
            return (Dictionary<string, GlobalHotkeyManager.HotkeyInfo>)typeof(GlobalHotkeyManager)
                .GetField("_pluginHotkeyRequests", Members)
                .GetValue(manager);
        }

        private static void Dispose(GlobalHotkeyManager manager, MainWindow window, Settings previousSettings)
        {
            try
            {
                manager?.Dispose();
            }
            finally
            {
                if (window != null)
                {
                    window.Close();
                }
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
