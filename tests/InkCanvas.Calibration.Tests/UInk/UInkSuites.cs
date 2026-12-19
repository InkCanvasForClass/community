using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal sealed class UInkChecks
    {
        public readonly List<string> Failures = new();
        internal string SkipReason { get; set; }

        public void That(bool condition, string reason)
        {
            if (!condition) Failures.Add(reason);
        }

        public void Equal<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                Failures.Add(FormattableString.Invariant($"{label}: expected {expected}, got {actual}"));
        }

        public void Near(double expected, double? actual, string label, double tolerance = 1e-4)
        {
            if (!actual.HasValue || !double.IsFinite(actual.Value) || Math.Abs(expected - actual.Value) > tolerance)
                Failures.Add(FormattableString.Invariant($"{label}: expected {expected:G9} ± {tolerance:G3}, got {actual:G9}"));
        }

        public void Floats(float[] expected, float[] actual, string label, double tolerance = 1e-4)
        {
            Equal(expected?.Length ?? 0, actual?.Length ?? 0, label + " length");
            if (expected == null || actual == null) return;
            for (int i = 0; i < Math.Min(expected.Length, actual.Length); i++)
                Near(expected[i], actual[i], $"{label}[{i}]", tolerance);
        }
    }

    internal sealed class UInkSuite
    {
        private readonly string _name;
        private int _passed, _failed, _skipped;

        public UInkSuite(string name) => _name = name;

        // 诊断用：UINK_ONLY=名称1,名称2 时只运行名称包含任一子串的用例。
        private static readonly string[] OnlyFilter =
            Environment.GetEnvironmentVariable("UINK_ONLY")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        public bool Test(string name, Action<UInkChecks> test)
        {
            if (UInkSuites.IsChild
                ? !string.Equals(name, Environment.GetEnvironmentVariable("UINK_ONLY"), StringComparison.Ordinal)
                : OnlyFilter is { Length: > 0 } && !Array.Exists(OnlyFilter, f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
                return true;
            var checks = new UInkChecks();
            try { test(checks); }
            catch (Exception ex) { checks.Failures.Add(ex.GetBaseException().ToString()); }

            if (checks.Failures.Count == 0)
            {
                if (checks.SkipReason != null)
                {
                    _skipped++;
                    Console.WriteLine("SKIP " + name + ": " + checks.SkipReason);
                    return true;
                }
                _passed++;
                Console.WriteLine("PASS " + name);
                return true;
            }
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + string.Join(" | ", checks.Failures));
            return false;
        }

        public int Finish()
        {
            Console.WriteLine(FormattableString.Invariant($"UInk {_name}: {_passed} passed, {_failed} failed, {_skipped} skipped"));
            return _failed == 0 ? 0 : 1;
        }
    }

    internal static class UInkSuites
    {
        private static readonly string[] Switches =
            { "--uink-fixtures", "--uink-roundtrip", "--uink-robust", "--uink-bench", "--uink-all" };

        private static readonly List<Thread> WorkerThreads = new();

        internal static void ObserveWorker(Thread worker) => WorkerThreads.Add(worker);

        internal static bool IsChild => Environment.GetEnvironmentVariable("UINK_CHILD") == "1";

        internal static void RunIsolated(UInkSuite suite, string name, Action<UInkChecks> test)
        {
            // PDF 与后续 WPF 渲染分属不同进程，避免驱动在套件退出时挂起。
            suite.Test(name, IsChild ? test : checks =>
            {
                var start = new ProcessStartInfo(Environment.ProcessPath)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true
                };
                if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(UInkSuites).Assembly.Location);
                start.ArgumentList.Add("--uink-roundtrip");
                start.Environment["UINK_CHILD"] = "1";
                start.Environment["UINK_ONLY"] = name;
                using var child = Process.Start(start);
                var output = child.StandardOutput.ReadToEndAsync();
                var errors = child.StandardError.ReadToEndAsync();
                if (!Task.WhenAll(child.WaitForExitAsync(), output, errors).Wait(TimeSpan.FromSeconds(120)))
                {
                    checks.That(false, "isolated test timeout (120 s)");
                    try { child.Kill(); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                    return;
                }

                string[] lines = output.Result.Split('\n');
                if (child.ExitCode == 0 && Array.Exists(lines, line => line.TrimEnd('\r') == "PASS " + name))
                    return;
                string failure = Array.Find(lines, line => line.StartsWith("FAIL " + name + ":", StringComparison.Ordinal));
                string tail = (output.Result + Environment.NewLine + errors.Result).Trim();
                if (tail.Length > 2000) tail = tail.Substring(tail.Length - 2000);
                checks.That(false, $"isolated exit {child.ExitCode}: {failure?.TrimEnd() ?? tail}");
            });
        }

        public static bool IsRequested(string[] args) => Array.Exists(args, arg => Array.IndexOf(Switches, arg) >= 0);

        public static int Run(string[] args, Func<int> runRemaining)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

            string fixtureDir = Path.Combine(AppContext.BaseDirectory, "TestData", "UInk", "v11");
            string outDir = Path.Combine(Path.GetTempPath(), "ICC-UInk-bench");
            bool fixtures = false, roundtrip = false, robust = false, bench = false;
            int rounds = 5;
            ushort version = 11;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--uink-fixtures":
                        fixtures = true;
                        fixtureDir = OptionalPath(args, ref i, fixtureDir);
                        break;
                    case "--uink-roundtrip": roundtrip = true; break;
                    case "--uink-robust": robust = true; break;
                    case "--uink-bench":
                        bench = true;
                        outDir = OptionalPath(args, ref i, outDir);
                        break;
                    case "--uink-all": fixtures = roundtrip = robust = true; break;
                    case "--rounds":
                        if (++i == args.Length || !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out rounds) || rounds < 1)
                            return UsageError("--rounds requires a positive integer.");
                        break;
                    case "--version":
                        if (++i == args.Length || !ushort.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out version)
                            || (version != 10 && version != 11))
                            return UsageError("--version requires 10 or 11.");
                        break;
                    default: return UsageError("Unknown UInk argument " + args[i]);
                }
            }

            var threadsAtStart = SnapshotNativeThreads();
            int exitCode = 0;
            try
            {
                if (fixtures) exitCode |= UInkFixtureTests.Run(fixtureDir);
                if (roundtrip) exitCode |= UInkRoundtripTests.Run();
                if (robust) exitCode |= UInkRobustTests.Run(fixtureDir);
                if (bench) exitCode |= UInkBench.Run(outDir, rounds, version);
                if (!IsChild) exitCode |= runRemaining();
                return exitCode;
            }
            finally
            {
                try
                {
                    // 测试入口没有调用 Application.Run。先服务应用退出，再主动释放 STA 调度器。
                    var dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
                    if (dispatcher != null && !dispatcher.HasShutdownStarted)
                    {
                        Application.Current?.Shutdown(exitCode);
                        dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        dispatcher.InvokeShutdown();
                    }
                }
                finally { LogRemainingThreads(threadsAtStart); }
            }
        }

        private static Dictionary<int, System.Diagnostics.ThreadState> SnapshotNativeThreads()
        {
            var result = new Dictionary<int, System.Diagnostics.ThreadState>();
            try
            {
                using var process = Process.GetCurrentProcess();
                foreach (ProcessThread thread in process.Threads)
                {
                    using (thread)
                    {
                        try { result.Add(thread.Id, thread.ThreadState); }
                        catch (InvalidOperationException) { } // 线程可能在枚举后结束。
                    }
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Console.Error.WriteLine("UInk thread diagnostics: " + ex.Message);
            }
            return result;
        }

        private static void LogRemainingThreads(Dictionary<int, System.Diagnostics.ThreadState> threadsAtStart)
        {
            foreach (var worker in WorkerThreads)
                if (worker.IsAlive && !worker.IsBackground)
                    Console.Error.WriteLine($"UInk foreground thread still alive: {worker.ManagedThreadId} ({worker.Name ?? "unnamed"})");
            WorkerThreads.Clear();

            // .NET 6 不能枚举任意托管 Thread；列出新增 OS 线程以协助定位 WinRT/WPF，状态不代表前后台。
            var additional = new List<string>();
            foreach (var thread in SnapshotNativeThreads())
                if (!threadsAtStart.ContainsKey(thread.Key)) additional.Add($"{thread.Key} ({thread.Value})");
            if (additional.Count != 0)
                Console.Error.WriteLine("UInk native thread candidates at exit: " + string.Join(", ", additional));
        }

        private static string OptionalPath(string[] args, ref int index, string fallback) =>
            index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[++index] : fallback;

        private static int UsageError(string reason)
        {
            Console.WriteLine("FAIL UInk arguments: " + reason);
            return 2;
        }
    }
}
