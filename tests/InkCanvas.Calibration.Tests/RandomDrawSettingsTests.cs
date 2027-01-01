using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Ink_Canvas.Windows.SettingsViews.Pages;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InkCanvas.Calibration.Tests
{
    internal static class RandomDrawSettingsTests
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void RunAll()
        {
            SettingsDefaultsAndBounds();
            NumberPoolFollowsConfiguredCount();
            SettingsPageNormalizesAndPersists();
            WindowsShareConfiguredTotal();
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static T Field<T>(object target, string name)
        {
            return (T)target.GetType().GetField(name, Members).GetValue(target);
        }

        private static void Set(object target, string name, object value)
        {
            target.GetType().GetField(name, Members).SetValue(target, value);
        }

        private static T Property<T>(object target, string name)
        {
            return (T)target.GetType().GetProperty(name, Members).GetValue(target);
        }

        private static object Call(object target, string name, params object[] args)
        {
            return target.GetType().GetMethod(name, Members).Invoke(target, args);
        }

        private static void SettingsDefaultsAndBounds()
        {
            var settings = new Settings();
            Check(settings.RandSettings.TotalStudents == 60, "Fresh settings must default totalStudents to 60");

            settings.RandSettings.TotalStudents = 1;
            Check(settings.RandSettings.TotalStudents == 10, "totalStudents below 10 must clamp to 10");
            settings.RandSettings.TotalStudents = 201;
            Check(settings.RandSettings.TotalStudents == 200, "totalStudents above 200 must clamp to 200");
            settings.RandSettings.TotalStudents = 47;

            JObject raw = JObject.Parse(JsonConvert.SerializeObject(settings));
            Check(raw["randSettings"]?["totalStudents"]?.Value<int>() == 47,
                "totalStudents was not persisted under randSettings.totalStudents");

            var roundTrip = JsonConvert.DeserializeObject<Settings>(raw.ToString());
            Check(roundTrip?.RandSettings?.TotalStudents == 47, "totalStudents did not round-trip through Settings.json");

            var legacy = JsonConvert.DeserializeObject<Settings>(
                "{\"randSettings\":{\"randWindowOnceMaxStudents\":10}}");
            Check(legacy?.RandSettings?.TotalStudents == 60,
                "Legacy Settings.json without totalStudents must keep the previous 60-student pool");

            var low = JsonConvert.DeserializeObject<Settings>("{\"randSettings\":{\"totalStudents\":3}}");
            var high = JsonConvert.DeserializeObject<Settings>("{\"randSettings\":{\"totalStudents\":500}}");
            Check(low?.RandSettings?.TotalStudents == 10, "Deserialized totalStudents below range was not corrected");
            Check(high?.RandSettings?.TotalStudents == 200, "Deserialized totalStudents above range was not corrected");
        }

        private static void NumberPoolFollowsConfiguredCount()
        {
            List<string> pool47 = RollCallNumberPool.Create(47);
            Check(pool47.Count == 47 && pool47[0] == "1" && pool47[^1] == "47",
                "Number pool did not contain exactly 1..47");
            Check(pool47.Distinct(StringComparer.Ordinal).Count() == 47,
                "Number pool contained duplicate entries");

            List<string> clampedPool = RollCallNumberPool.Create(500);
            Check(clampedPool.Count == 200 && clampedPool[^1] == "200",
                "Number pool did not apply the configured upper bound");

            var random = new Random(821);
            for (int i = 0; i < 500; i++)
            {
                int value = RollCallNumberPool.NextRandomNumber(random, 47);
                Check(value >= 1 && value <= 47, $"Animation drew out-of-range roll-call number {value}");
            }

            Check(RollCallNumberPool.GetTotalStudents(null) == 60,
                "Missing settings must fall back to the 60-student pool");
        }

        private static void SettingsPageNormalizesAndPersists()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                var settings = new Settings();
                settings.RandSettings.TotalStudents = 47;
                SettingsManager.Settings = settings;

                var page = new RandomDrawPage();
                var comboBox = (ComboBox)page.FindName("ComboBoxTotalStudents");
                Check(comboBox != null, "RandomDrawPage is missing ComboBoxTotalStudents");
                Check(comboBox.IsEditable, "Total students selector must accept direct numeric input");
                Check(comboBox.Items.Cast<ComboBoxItem>().Select(item => item.Content?.ToString())
                          .SequenceEqual(new[] { "30", "35", "40", "45", "50", "55", "60", "65", "70" }),
                    "Total students selector presets do not match the requested list");
                Check(comboBox.ReadLocalValue(FrameworkElement.WidthProperty) == DependencyProperty.UnsetValue
                      && comboBox.ReadLocalValue(FrameworkElement.MinWidthProperty) == DependencyProperty.UnsetValue
                      && comboBox.ReadLocalValue(FrameworkElement.MaxWidthProperty) == DependencyProperty.UnsetValue,
                    "Settings-page ComboBox must not hard-code Width, MinWidth, or MaxWidth");

                Call(page, "LoadSettings");
                Check(comboBox.Text == "47", "Settings page did not load the saved totalStudents value");
                Set(page, "_isLoaded", true);

                comboBox.SelectedIndex = 5;
                Check(settings.RandSettings.TotalStudents == 55 && comboBox.Text == "55",
                    "Selecting a preset did not update and display totalStudents");

                comboBox.Text = "9";
                Call(page, "ApplyTotalStudentsSetting");
                Check(settings.RandSettings.TotalStudents == 10 && comboBox.Text == "10",
                    "Entering a value below 10 was not corrected to 10");

                comboBox.Text = "201";
                Call(page, "ApplyTotalStudentsSetting");
                Check(settings.RandSettings.TotalStudents == 200 && comboBox.Text == "200",
                    "Entering a value above 200 was not corrected to 200");

                comboBox.Text = "not-a-number";
                Call(page, "ApplyTotalStudentsSetting");
                Check(settings.RandSettings.TotalStudents == 200 && comboBox.Text == "200",
                    "Invalid totalStudents input did not restore the previous valid value");

                comboBox.Text = "47";
                Call(page, "ApplyTotalStudentsSetting");
                string saved = File.ReadAllText(Path.Combine(App.RootPath, SettingsManager.SettingsFileName));
                var restored = JsonConvert.DeserializeObject<Settings>(saved);
                Check(restored?.RandSettings?.TotalStudents == 47,
                    "Normalized totalStudents value was not saved to Settings.json");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void WindowsShareConfiguredTotal()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                var settings = new Settings();
                settings.RandSettings.TotalStudents = 47;
                settings.RandSettings.RandWindowOnceMaxStudents = 15;
                SettingsManager.Settings = settings;

                var newStyle = (NewStyleRollCallWindow)RuntimeHelpers.GetUninitializedObject(
                    typeof(NewStyleRollCallWindow));
                Set(newStyle, "settings", null);
                Set(newStyle, "singleDrawRandom", new Random(821));
                Check(Property<int>(newStyle, "TotalStudents") == 47,
                    "New-style roll call did not read totalStudents from MainWindow.Settings");

                var selected = (List<string>)Call(newStyle, "SelectMultipleNumbers", 20);
                int[] selectedNumbers = selected.Select(int.Parse).ToArray();
                Check(selectedNumbers.Length == 20 && selectedNumbers.Distinct().Count() == 20
                      && selectedNumbers.All(number => number >= 1 && number <= 47),
                    "New-style roll call did not draw a unique selection from 1..47");

                settings.RandSettings.TotalStudents = 10;
                var limited = (List<string>)Call(newStyle, "SelectMultipleNumbers", 20);
                Check(limited.Count == 10 && limited.Select(int.Parse).OrderBy(number => number)
                          .SequenceEqual(Enumerable.Range(1, 10)),
                    "New-style roll call was not capped by the configured student count");

                settings.RandSettings.TotalStudents = 47;
                var quickDraw = (QuickDrawWindow)RuntimeHelpers.GetUninitializedObject(typeof(QuickDrawWindow));
                Call(quickDraw, "InitializeSettings");
                Check(Field<int>(quickDraw, "_totalStudents") == 47,
                    "Quick draw did not load totalStudents from MainWindow.Settings");

                var legacy = (RandWindow)RuntimeHelpers.GetUninitializedObject(typeof(RandWindow));
                Call(legacy, "ApplySettings", settings);
                Check(Field<int>(legacy, "PeopleCount") == 47,
                    "Legacy random draw did not load totalStudents");
                Check(Field<int>(legacy, "RandMaxPeopleOneTime") == 15,
                    "Legacy random draw changed the independent per-draw limit");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }
    }
}
