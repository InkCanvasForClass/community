using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using Ink_Canvas.Plugins;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.UInk;
using Ink_Canvas.Windows.SettingsViews.Handy;
using InkCanvasPPTAgent.Contracts;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class MemoryOptimizationTests
    {
        private static Stroke CreateStroke(double x, double y)
        {
            var points = new StylusPointCollection
            {
                new StylusPoint(x, y, 0.5f),
                new StylusPoint(x + 20, y + 10, 0.5f)
            };
            var da = new DrawingAttributes
            {
                Color = Colors.Black,
                Width = 4,
                Height = 4
            };
            return new Stroke(points, da);
        }

        private static void ForceGc()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateAutoFontSizeElementAndCycleLoad()
        {
            var tb = new TextBlock { Text = "Sample", FontSize = 16 };
            AutoFontSizeHelper.SetIsEnabled(tb, true);
            tb.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            tb.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            return new WeakReference(tb);
        }

        [Fact]
        public Task AutoFontSizeHelperReleasesElementAfterUnload() => TestWorkspace.OnSta(() =>
        {
            var weakRef = CreateAutoFontSizeElementAndCycleLoad();
            // Drain queued Loaded-priority TryAdjust callbacks so only genuine event/DPD leaks can keep the element alive.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { },
                System.Windows.Threading.DispatcherPriority.ContextIdle);
            ForceGc();
            Assert.False(weakRef.IsAlive);
        });

        [Fact]
        public Task TimeMachineBoundedCompactionPreservesReplayFidelityAndBaseline() => TestWorkspace.OnSta(() =>
        {
            var tm = new TimeMachine();
            var trackedStrokes = new List<Stroke>();
            var liveElement = new Border();
            var removedElement = new Border();

            var firstStroke = CreateStroke(10, 10);
            trackedStrokes.Add(firstStroke);
            tm.CommitStrokeUserInputHistory(new StrokeCollection { firstStroke });

            var movedPoints = new StylusPointCollection
            {
                new StylusPoint(120, 80, 0.5f),
                new StylusPoint(140, 90, 0.5f)
            };
            var originalPoints = firstStroke.StylusPoints.Clone();
            tm.CommitStrokeManipulationHistory(new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>
            {
                [firstStroke] = Tuple.Create(originalPoints, movedPoints)
            });

            tm.CommitElementInsertHistory(liveElement);
            tm.CommitElementInsertHistory(removedElement);
            tm.CommitElementRemoveHistory(removedElement);

            // Commit a grouped entry that should remain atomic.
            var g1 = CreateStroke(30, 30);
            var g2 = CreateStroke(40, 40);
            trackedStrokes.Add(g1);
            trackedStrokes.Add(g2);
            tm.CommitHistoryGroup(new List<TimeMachineHistory>
            {
                new TimeMachineHistory(new StrokeCollection { g1 }, TimeMachineHistoryType.UserInput, false),
                new TimeMachineHistory(new StrokeCollection { g2 }, TimeMachineHistoryType.UserInput, false)
            });

            for (int i = 0; i < 150; i++)
            {
                var s = CreateStroke(i * 2, i);
                trackedStrokes.Add(s);
                tm.CommitStrokeUserInputHistory(new StrokeCollection { s });
            }

            Assert.True(tm.BaselineCount > 0);
            Assert.True(tm.HistoryCount <= TimeMachine.MaxUndoSteps + TimeMachine.CompactionSlack + tm.BaselineCount);
            Assert.True(tm.HistoryCount - tm.BaselineCount <= TimeMachine.MaxUndoSteps + TimeMachine.CompactionSlack);

            var exported = tm.ExportTimeMachineHistory();
            var snapshot = new UInkHistorySnapshot(exported);
            var visibleStrokes = snapshot.Visible<Stroke>().ToList();
            var visibleElements = snapshot.Visible<UIElement>().ToList();

            Assert.Equal(trackedStrokes.Count, visibleStrokes.Count);
            foreach (var s in trackedStrokes)
                Assert.Contains(s, visibleStrokes);
            Assert.Single(visibleElements);
            Assert.Same(liveElement, visibleElements[0]);

            Assert.True(snapshot.TryGetPoints(firstStroke, out var replayedPoints));
            Assert.Equal(120, replayedPoints[0].X);
            Assert.Equal(80, replayedPoints[0].Y);

            int undoCount = 0;
            while (tm.CanUndo)
            {
                Assert.NotNull(tm.Undo());
                undoCount++;
            }
            Assert.Null(tm.Undo());
            Assert.InRange(undoCount, TimeMachine.MaxUndoSteps, TimeMachine.MaxUndoSteps + TimeMachine.CompactionSlack);

            // Export/Import must preserve BaselineCount and CanUndo semantics.
            var restored = new TimeMachine();
            restored.ImportTimeMachineHistory(exported);
            Assert.Equal(tm.BaselineCount, restored.BaselineCount);
            Assert.True(restored.CanUndo);
            int restoredUndos = 0;
            while (restored.CanUndo)
            {
                Assert.NotNull(restored.Undo());
                restoredUndos++;
            }
            Assert.Equal(undoCount, restoredUndos);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference InsertAndRemoveElement(TimeMachine tm)
        {
            var element = new Border();
            tm.CommitElementInsertHistory(element);
            tm.CommitElementRemoveHistory(element);
            return new WeakReference(element);
        }

        [Fact]
        public Task TimeMachineCompactionReleasesDeletedElements() => TestWorkspace.OnSta(() =>
        {
            var tm = new TimeMachine();
            var elementRef = InsertAndRemoveElement(tm);

            for (int i = 0; i < 130; i++)
                tm.CommitStrokeUserInputHistory(new StrokeCollection { CreateStroke(i, i) });

            ForceGc();
            Assert.False(elementRef.IsAlive);
        });

        [Fact]
        public Task TimeMachineCompactionKeepsUInkGroupHistoryIndexStable() => TestWorkspace.OnSta(() =>
        {
            var groupStroke = CreateStroke(5, 5);
            var group = new UInkGroupHistory(new StrokeCollection { groupStroke }, mediaCount: 0);
            var tm = new TimeMachine();
            tm.ImportTimeMachineHistory(new TimeMachineHistory[] { group });

            for (int i = 0; i < 130; i++)
                tm.CommitStrokeUserInputHistory(new StrokeCollection { CreateStroke(10 + i, 20 + i) });

            var exported = tm.ExportTimeMachineHistory();
            Assert.Same(group, exported[0]);
            Assert.True(tm.BaselineCount > 1);

            var reimported = new TimeMachine();
            reimported.ImportTimeMachineHistory(exported);
            Assert.Equal(tm.BaselineCount, reimported.BaselineCount);
            Assert.Same(group, reimported.ExportTimeMachineHistory()[0]);
        });

        [Fact]
        public void PerformanceMonitorHelperAccumulatorsAreAccurate()
        {
            var helperType = typeof(PerformanceMonitorHelper);
            const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;

            var lockObj = helperType.GetField("_lock", StaticPrivate)!.GetValue(null)!;
            var resetMethod = helperType.GetMethod("ResetAccumulatorsLocked", StaticPrivate)!;
            var cpuPeakField = helperType.GetField("_cpuPeak", StaticPrivate)!;
            var memPeakField = helperType.GetField("_memoryPeak", StaticPrivate)!;

            var sampleCountField = helperType.GetField("_sampleCount", StaticPrivate)!;
            var cpuSumField = helperType.GetField("_cpuSum", StaticPrivate)!;
            var memSumField = helperType.GetField("_memorySum", StaticPrivate)!;

            object savedSampleCount, savedCpuSum, savedCpuPeak, savedMemSum, savedMemPeak;
            int savedPublicCount = PerformanceMonitorHelper.SampleCount;
            double savedAvgCpu = PerformanceMonitorHelper.CurrentAvgCpu;
            double savedMem = PerformanceMonitorHelper.CurrentMemoryMb;

            lock (lockObj)
            {
                savedSampleCount = sampleCountField.GetValue(null)!;
                savedCpuSum = cpuSumField.GetValue(null)!;
                savedCpuPeak = cpuPeakField.GetValue(null)!;
                savedMemSum = memSumField.GetValue(null)!;
                savedMemPeak = memPeakField.GetValue(null)!;

                try
                {
                    resetMethod.Invoke(null, null);
                    double expectedCpuSum = 0;
                    double expectedCpuPeak = 0;
                    double expectedMemPeak = 0;
                    double lastMem = 0;
                    const int count = 2000;

                    for (int i = 0; i < count; i++)
                    {
                        double cpu = i % 100;
                        double mem = 100 + (i % 50);
                        PerformanceMonitorHelper.RecordSampleLocked(cpu, mem);
                        expectedCpuSum += cpu;
                        if (cpu > expectedCpuPeak) expectedCpuPeak = cpu;
                        if (mem > expectedMemPeak) expectedMemPeak = mem;
                        lastMem = mem;
                    }

                    Assert.Equal(count, PerformanceMonitorHelper.SampleCount);
                    Assert.Equal(expectedCpuSum / count, PerformanceMonitorHelper.CurrentAvgCpu, precision: 6);
                    Assert.Equal(lastMem, PerformanceMonitorHelper.CurrentMemoryMb);
                    Assert.Equal(expectedCpuPeak, (double)cpuPeakField.GetValue(null)!);
                    Assert.Equal(expectedMemPeak, (double)memPeakField.GetValue(null)!);
                }
                finally
                {
                    sampleCountField.SetValue(null, savedSampleCount);
                    cpuSumField.SetValue(null, savedCpuSum);
                    cpuPeakField.SetValue(null, savedCpuPeak);
                    memSumField.SetValue(null, savedMemSum);
                    memPeakField.SetValue(null, savedMemPeak);
                    typeof(PerformanceMonitorHelper).GetProperty("SampleCount")!.SetValue(null, savedPublicCount);
                    typeof(PerformanceMonitorHelper).GetProperty("CurrentAvgCpu")!.SetValue(null, savedAvgCpu);
                    typeof(PerformanceMonitorHelper).GetProperty("CurrentMemoryMb")!.SetValue(null, savedMem);
                }
            }
        }

        private sealed class TestSettingsPage : SettingsPage
        {
            public TestSettingsPage()
            {
                AttachSharedTheme();
            }

            public bool HasThemeDictionary()
            {
                foreach (var d in Resources.MergedDictionaries)
                {
                    if (d is HandyControl.Themes.Theme)
                        return true;
                }
                return false;
            }

            public HandyControl.Themes.Theme GetThemeDictionary()
            {
                foreach (var d in Resources.MergedDictionaries)
                {
                    if (d is HandyControl.Themes.Theme t)
                        return t;
                }
                return null;
            }
        }

        [Fact]
        public Task SettingsPageCacheEvictsOldestAndDetachesSharedTheme() => TestWorkspace.OnSta(() =>
        {
            SettingsPageCache.Clear();
            SettingsPage.ReleaseSharedTheme();
            try
            {
                int total = SettingsPageCache.MaxCachedPages + 3;
                var pages = new List<TestSettingsPage>(total);
                for (int i = 0; i < total; i++)
                {
                    var page = new TestSettingsPage();
                    pages.Add(page);
                    SettingsPageCache.Set($"page_{i}", page);
                }

                Assert.Equal(SettingsPageCache.MaxCachedPages, SettingsPageCache.Count);

                for (int i = 0; i < 3; i++)
                {
                    Assert.False(SettingsPageCache.Contains($"page_{i}"));
                    Assert.False(pages[i].HasThemeDictionary());
                }

                HandyControl.Themes.Theme sharedTheme = null;
                for (int i = 3; i < total; i++)
                {
                    Assert.True(SettingsPageCache.Contains($"page_{i}"));
                    var theme = pages[i].GetThemeDictionary();
                    Assert.NotNull(theme);
                    sharedTheme ??= theme;
                    Assert.Same(sharedTheme, theme);
                }
            }
            finally
            {
                SettingsPageCache.Clear();
                SettingsPage.ReleaseSharedTheme();
                Assert.Equal(0, SettingsPageCache.Count);
            }
        });

        private sealed class DelegateTargetHolder
        {
            public Dictionary<string, List<Delegate>> Callbacks = new Dictionary<string, List<Delegate>>();
        }

        private sealed class CollectiblePluginAlc : AssemblyLoadContext
        {
            public CollectiblePluginAlc() : base(isCollectible: true) { }
        }

        [Fact]
        public void PluginDelegateCleanerSweepsDictionaryOfListsWithoutDoubleCounting()
        {
            var alc = new CollectiblePluginAlc();
            try
            {
                string contractPath = typeof(PPTState).Assembly.Location;
                byte[] asmBytes = File.ReadAllBytes(contractPath);
                Assembly pluginAsm;
                using (var ms = new MemoryStream(asmBytes))
                {
                    pluginAsm = alc.LoadFromStream(ms);
                }

                var pluginType = pluginAsm.GetType(typeof(PPTState).FullName!, throwOnError: true)!;
                var pluginInstance = Activator.CreateInstance(pluginType)!;
                var getter = pluginType.GetProperty(nameof(PPTState.PresentationName))!.GetMethod!;
                var pluginDelegate1 = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), pluginInstance, getter);
                var pluginDelegate2 = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), pluginInstance, getter);

                Func<string> hostDelegate = () => "host";

                var holder = new DelegateTargetHolder();
                holder.Callbacks["mixed"] = new List<Delegate> { pluginDelegate1, hostDelegate };
                holder.Callbacks["pluginOnly"] = new List<Delegate> { pluginDelegate2 };

                int removed = PluginDelegateCleaner.Sweep(holder, alc);
                Assert.Equal(2, removed);
                Assert.False(holder.Callbacks.ContainsKey("pluginOnly"));
                Assert.True(holder.Callbacks.ContainsKey("mixed"));
                Assert.Single(holder.Callbacks["mixed"]);
                Assert.Same(hostDelegate, holder.Callbacks["mixed"][0]);
            }
            finally
            {
                alc.Unload();
            }
        }

        [Fact]
        public Task GpuInkD3D11EngineReleasesSceneCacheAndIdleSurfaces() => TestWorkspace.OnSta(() =>
        {
            var allowWarpProp = typeof(GpuInkD3D11Engine).GetProperty(
                "AllowSoftwareRasterizer",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            object previousAllowWarp = allowWarpProp?.GetValue(null);
            allowWarpProp?.SetValue(null, true);
            try
            {
                using var engine = GpuInkD3D11Engine.TryCreate();
                if (engine == null)
                    return; // Skip gracefully if D3D11 / WARP is unavailable in this environment.

                Assert.True(engine.EnsureSurfaceSize(64, 64));
                var stroke = CreateStroke(8, 8);
                var entry = GpuStrokeCacheEntry.Build(stroke);

                engine.RenderFull(new[] { (stroke, entry) }, new System.Numerics.Vector4(1f, 1f, 0f, 0f), System.Numerics.Vector4.Zero, sceneVersion: 1);
                Assert.True(engine.HasSceneCache);

                engine.RenderFull(Array.Empty<(Stroke, GpuStrokeCacheEntry)>(), new System.Numerics.Vector4(1f, 1f, 0f, 0f), System.Numerics.Vector4.Zero, sceneVersion: 2);
                Assert.False(engine.HasSceneCache);

                engine.ReleaseIdleSurfaces();
                Assert.Equal(0, engine.PixelWidth);
                Assert.Equal(0, engine.PixelHeight);
            }
            finally
            {
                allowWarpProp?.SetValue(null, previousAllowWarp);
            }
        });

        [Fact]
        public void HudSettingsAndMemoryDiagnosticsHaveValidDefaults()
        {
            var hud = new HudDisplaySettings();
            Assert.True(hud.ShowGpuInk);
            Assert.True(hud.ShowMemory);

            bool ok = PerformanceMonitorHelper.TryGetCurrentProcessMemoryMb(out double workingSetMb, out double privateMb);
            Assert.True(ok);
            Assert.True(workingSetMb > 0);
            Assert.True(privateMb >= 0);

            var snapshot = new HudRuntimeSnapshot(
                winRtInkActive: false,
                inputPath: "RawInput 进程内",
                inputDetails: null,
                canvasInkBackend: "RawInput 湿墨 · D3D11 GPU 干墨",
                wpfSurface: "WindowChrome · DWM",
                recognitionEngine: "Auto → WinRT",
                environment: "60Hz",
                inkRuntime: "墨迹线程 关闭",
                winRtInkOverlayHandle: IntPtr.Zero,
                gpuInkState: "已启用 · D3D11 硬件 11_1 SM5.0",
                memoryRuntime: "工作集 100MB");
            Assert.Equal("已启用 · D3D11 硬件 11_1 SM5.0", snapshot.GpuInkState);
            Assert.Equal("工作集 100MB", snapshot.MemoryRuntime);
        }

        [Fact]
        public Task GpuInkD3D11EngineDescribeHudStatusFormatsHealthyState() => TestWorkspace.OnSta(() =>
        {
            bool previousAllowWarp = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                using var engine = GpuInkD3D11Engine.TryCreate();
                if (engine == null)
                    return;

                string status = engine.DescribeHudStatus(cachedStrokeCount: 12, hasPreviewTransform: true);
                Assert.Contains("已启用", status);
                Assert.Contains("D3D11", status);
                Assert.Contains("12笔", status);
                Assert.Contains("预览变换", status);
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousAllowWarp;
            }
        });
    }
}
