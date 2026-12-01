using System;
using System.Windows;
using System.Windows.Controls;
using Ink_Canvas;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using static InkCanvas.Calibration.Tests.CanvasGestureTests;

namespace InkCanvas.Calibration.Tests
{
    internal static class PalmGroupInputTests
    {
        public static void RunAll()
        {
            var previous = SettingsManager.Settings;
            var shutdown = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                CheckPalmSession(false);
                CheckPalmSession(true);
            }
            finally
            {
                SettingsManager.Settings = previous;
                Application.Current.ShutdownMode = shutdown;
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void CheckPalmSession(bool fingerAlreadyPending)
        {
            var settings = new Settings();
            settings.Canvas.EnablePalmEraser = true;
            settings.Canvas.InkStyle = 3;
            settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
            settings.Gesture.IsEnableTwoFingerZoomBoard = false;
            settings.Gesture.IsEnableTwoFingerRotationBoard = false;
            using var fixture = new Fixture(settings);
            long now = Environment.TickCount64;
            fixture.ConfigurePalmGrouping(() => now);
            var canvas = fixture.Canvas;
            int initialChildren = canvas.Children.Count;
            var group = new[] { new Contact(501, canvas, new Point(340, 220)),
                new Contact(502, canvas, new Point(350, 220)), new Contact(503, canvas, new Point(360, 220)) };
            var remaining = new Contact(504, canvas, new Point(345, 225));
            var later = new Contact(505, canvas, new Point(355, 225));
            var next = new Contact(506, canvas, new Point(405, 230));
            try
            {
                foreach (var contact in group) { contact.Down(); Pump(); }
                if (fingerAlreadyPending) { remaining.Down(); Pump(); }
                now += 201;
                foreach (var contact in group) contact.Move(contact.Position + new Vector(1, 0));
                Pump();
                Check(canvas.EditingMode == InkCanvasEditingMode.None, "Palm recognition did not switch to erasing");
                Check(canvas.Children.Count == initialChildren, "Recognized palm contacts retained ink previews");
                if (!fingerAlreadyPending) { remaining.Down(); Pump(); }
                remaining.Move(remaining.Position + new Vector(3, 0));
                Pump();
                Check(canvas.Children.Count == initialChildren, "A finger added during erasing drew a preview");
                foreach (var contact in group) contact.Up();
                Pump();
                remaining.Move(remaining.Position + new Vector(3, 0));
                later.Down();
                later.Move(later.Position + new Vector(2, 0));
                Pump();
                Check(canvas.Children.Count == initialChildren, "Writing resumed before the palm session ended");
                later.Up();
                remaining.Up();
                Pump();
                Check(canvas.Strokes.Count == 1 && canvas.Strokes.Contains(fixture.Ink), "A palm contact committed new ink");
                Check(canvas.EditingMode == InkCanvasEditingMode.Ink, "Lifting all contacts did not restore writing mode");
                next.Down();
                next.Move(next.Position + new Vector(12, 0));
                Pump();
                Check(fixture.HasActiveRealtimeStroke(next.Id), "The first independent stroke after erasing was suppressed");
                Console.WriteLine($"PASS PalmGroupInput (pending={fingerAlreadyPending}, lift order and next stroke)");
            }
            finally
            {
                foreach (var contact in group) contact.Up();
                remaining.Up();
                later.Up();
                next.Up();
                Pump();
            }
        }
    }
}
