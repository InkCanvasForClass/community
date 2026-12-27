using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkMappingTests
    {
        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(CoordinatesAndMediaMatrix), CoordinatesAndMediaMatrix);
            suite.Test(nameof(PublicWidthsAndDeltas), PublicWidthsAndDeltas);
            suite.Test(nameof(ExportTipAndLogicalKind), ExportTipAndLogicalKind);
            suite.Test(nameof(FitToCurvePressureUsesStableInterpolation), FitToCurvePressureUsesStableInterpolation);
            suite.Test(nameof(OutOfRangeStrokeDoesNotAbortDocumentSave), OutOfRangeStrokeDoesNotAbortDocumentSave);
            suite.Test(nameof(CurrentPageFirst), CurrentPageFirst);
            suite.Test(nameof(RegistryFallbackAndLayerCuts), RegistryFallbackAndLayerCuts);
            suite.Test(nameof(CompositeUndo), CompositeUndo);
            suite.Test(nameof(InkeysEraseBidirectionalInterop), InkeysEraseBidirectionalInterop);
            suite.Test(nameof(HighlighterCenterHoleAndEdgeClipUInkRoundTrip), HighlighterCenterHoleAndEdgeClipUInkRoundTrip);
            UInkReviewFixTests.Register(suite);
            suite.Test(nameof(WorkerStrokeOnSta), WorkerStrokeOnSta);
        }

        private static void CoordinatesAndMediaMatrix(UInkChecks c)
        {
            var vp = new UInkViewport { X = 10, Y = 20, Scale = 3 };
            var map = new UInkCoordinateMap(2, 4, vp);
            var dip = map.ToDip(14, 32);
            c.Equal(new Point(6, 9), dip, "axis-specific DIP");
            c.Equal(new Point(14, 32), map.FromDip(dip.X, dip.Y), "inverse point");
            c.Near(3 / Math.Sqrt(8), map.LengthToDip(1), "width DPI");
            var local = new Point(4, 2);
            // (4,2) DIP → (8,8) px → (6,48) canvas → (-6,21) DIP。
            var matrix = map.MapMediaMatrix(new float[] { 0, 2, -1, 0, 14, 32 });
            c.Equal(new Point(-6, 21), matrix.Transform(local), "D M V D^-1");
            c.Equal(map.ToDip(8, 8), map.MapMediaMatrix(null).Transform(local), "identity media");
            vp.Scale = float.NaN;
            c.Equal(new Point(7, 8), new UInkCoordinateMap(2, 4, vp).ToDip(14, 32), "invalid viewport");

            var shape = new UInkShape
            {
                ShapeType = 0, Stroke = new UInkStroke { Width = 8 },
                Geometry = new UInkLineGeometry { Points = new List<UInkShapePoint>
                    { new() { X = 14, Y = 32 }, new() { X = 24, Y = 40 } } }
            };
            var outline = UInkConversion.ShapeToStroke(shape, map);
            c.Equal(dip, outline.StylusPoints[0].ToPoint(), "mapped shape");
            c.Near(24 / Math.Sqrt(8), outline.DrawingAttributes.Width, "mapped outline width");
        }

        private static void PublicWidthsAndDeltas(UInkChecks c)
        {
            var ink = new UInkInk
            {
                Points = new[] { new UInkPoint(16777216, 0, 1), new UInkPoint(1, 0, 70), new UInkPoint(-16777216, 2, 7) },
                Color = new UInkColor { Fallback = 0x123456 }, Opacity = 0.25f,
                InkType = 3, Nib = new UInkNib { Shape = 1, Aspect = 0.5f, Orientation = 1 },
                Extra = new() { ["icc:da"] = "Width=42;Color=#FFFFFFFF;IgnorePressure=True;FitToCurve=True" }
            };
            var notes = new List<string>();
            var stroke = UInkConversion.InkToStroke(ink, new UInkCoordinateMap(2, 2), notes.Add);
            c.Equal(new Point(0.5, 1), stroke.StylusPoints[2].ToPoint(), "double delta accumulation");
            var da = stroke.DrawingAttributes;
            c.Equal(Color.FromArgb(64, 0x12, 0x34, 0x56), da.Color, "public color and alpha");
            c.That(!da.IgnorePressure && !da.FitToCurve && da.IsHighlighter, "public ink attributes");
            c.Near(20, da.Height, "B after DPI");
            c.Near(10, da.Width, "aspect times B");
            c.Near(0, stroke.StylusPoints[0].PressureFactor, "unrepresentable width clamp");
            c.Near(1, stroke.StylusPoints[1].PressureFactor, "maximum pressure");
            c.Equal(1, notes.FindAll(s => s == "widthRangeApprox").Count, "one range diagnostic");
            c.That(notes.Contains("nibDirectionApprox"), "FollowDirection diagnostic");
            ink.InkType = 200;
            ink.Points = new[] { new UInkPoint(5, 4, 8) };
            stroke = UInkConversion.InkToStroke(ink);
            c.That(!stroke.DrawingAttributes.IsHighlighter && stroke.DrawingAttributes.IgnorePressure, "constant fallback pen");
            ink.InkType = 0;
            c.That(UInkConversion.InkToStroke(ink) == null, "Erase skipped");
        }

        private static void ExportTipAndLogicalKind(UInkChecks c)
        {
            var pts = new StylusPointCollection
            {
                new StylusPoint(0, 0, 0.1f), new StylusPoint(12, 18, 0.6f),
                new StylusPoint(25, 3, 0.3f), new StylusPoint(38, 24, 0.9f)
            };
            var da = new DrawingAttributes { Width = 8, Height = 2, IgnorePressure = true, FitToCurve = false };
            var stroke = new Stroke(pts, da);
            stroke.AddPropertyData(UInkConversion.LogicalPenKindGuid, 2);
            var notes = new List<string>();
            var ink = UInkConversion.StrokeToInk(stroke, note: notes.Add);
            c.Near(4, ink.Points[0].Width, "equal area diameter");
            c.That(notes.Contains("ellipseWidthApprox"), "ellipse diagnostic");
            c.Equal(2, ink.InkType, "logical highlighter");
            c.That(ink.Extra == null || !ink.Extra.ContainsKey("icc:da"), "no private DA");
            double cos = Math.Sqrt(0.5);
            da.StylusTipTransform = new Matrix(cos, cos, -cos, cos, 0, 0);
            c.Near(4, UInkConversion.StrokeToInk(stroke).Points[0].Width, "rotated ellipse diameter");
            da.StylusTipTransform = new Matrix(2 * cos, 2 * cos, -3 * cos, 3 * cos, 0, 0);
            c.Near(Math.Sqrt(96), UInkConversion.StrokeToInk(stroke).Points[0].Width, "affine ellipse diameter");
            da.StylusTip = StylusTip.Rectangle;
            da.StylusTipTransform = new Matrix(2, 0, 0, 3, 0, 0);
            ink = UInkConversion.StrokeToInk(stroke);
            c.Near(6, ink.Points[0].Width, "scaled rectangle height");
            c.Near(16.0 / 6, ink.Nib.Aspect, "scaled rectangle aspect");
            c.Equal<int?>(null, ink.Cap, "rectangle cap omitted");
            da.StylusTipTransform = new Matrix(1, 0.5, -1, 1, 0, 0);
            da.FitToCurve = true;
            ink = UInkConversion.StrokeToInk(stroke, note: notes.Add);
            c.Near(6, ink.Points[0].Width, "transformed bounding height");
            c.Near(10.0 / 6, ink.Nib.Aspect, "transformed bounding aspect");
            c.That(notes.Contains("tipTransformApprox"), "non-axis-aligned diagnostic");
            var fitted = stroke.GetBezierStylusPoints();
            c.That(fitted.Count != pts.Count, "fixture distinguishes fitted and raw points");
            c.Equal(fitted.Count, ink.Points.Length, "per-stroke Bezier samples");
            da.IgnorePressure = false;
            ink = UInkConversion.StrokeToInk(stroke);
            double x = 0, y = 0;
            for (int i = 0; i < fitted.Count; i++)
            {
                x += ink.Points[i].X;
                y += ink.Points[i].Y;
                c.Near(fitted[i].X, x, $"Bezier {i} X");
                c.Near(fitted[i].Y, y, $"Bezier {i} Y");
                c.Near(6 * (0.25 + 1.5 * fitted[i].PressureFactor), ink.Points[i].Width, $"Bezier {i} pressure width");
            }
            stroke.AddPropertyData(InkFadeManager.LaserRenderModeGuid, true);
            var (pages, bytes) = UInkTestApi.SavePagesAndReload(new[] { new StrokeCollection { stroke } }, 1);
            c.Equal(0, pages[0].Count, "laser excluded from saved page");
            c.That(!UInkWireInspection.Read(bytes, c).Exists(b => b.Type == 3), "no laser on wire");
        }

        private static void OutOfRangeStrokeDoesNotAbortDocumentSave(UInkChecks c)
        {
            var invalid = new Stroke(new StylusPointCollection { new StylusPoint(1, 1) },
                new DrawingAttributes { Width = 2, Height = 2, IgnorePressure = true });
            var valid = new Stroke(new StylusPointCollection { new StylusPoint(0, 0) },
                new DrawingAttributes { Width = 2, Height = 2, IgnorePressure = true });
            var page = new UInkPageInput
            {
                Canvas = new UInkCanvas(),
                Strokes = new StrokeCollection { invalid, valid }
            };
            var notes = new List<string>();

            // Extreme but finite anisotropic DPI makes only the first stroke's mapped X
            // exceed float32; the second stroke remains representable.
            var document = UInkIccMapper.BuildDocument(
                UInkIccMapper.NewFileGuid(), null, null, new[] { page }, 1,
                1e308, 1e-308, notes.Add);

            c.Equal(1, document.Canvases[0].Blocks.Count, "valid stroke retained after invalid stroke");
            c.That(document.Canvases[0].Blocks[0] is UInkInk, "remaining content is ink");
            c.That(notes.Exists(n => n.StartsWith("strokeSkipped:0:", StringComparison.Ordinal)),
                "invalid stroke is reported");
            c.Equal(2, page.Strokes.Count, "source strokes are not modified");
        }

        private static void FitToCurvePressureUsesStableInterpolation(UInkChecks c)
        {
            var points = new StylusPointCollection
            {
                new StylusPoint(0, 0, 0.1f),
                new StylusPoint(100000, 0, 0.3f),
                new StylusPoint(100000.001, 0.001, 0.9f),
                new StylusPoint(100000.001, 0.001, 0.6f),
                new StylusPoint(100010, 100, 0.2f),
                new StylusPoint(99990, 100, 0.8f)
            };
            var stroke = new Stroke(points, new DrawingAttributes
            {
                Width = 4, Height = 4, IgnorePressure = false, FitToCurve = true
            });
            var fitted = stroke.GetBezierStylusPoints();
            bool hasNonFiniteWpfPressure = false;
            foreach (var sample in fitted)
                if (!float.IsFinite(sample.PressureFactor))
                {
                    hasNonFiniteWpfPressure = true;
                    break;
                }
            c.That(hasNonFiniteWpfPressure,
                "fixture reproduces WPF non-finite pressure interpolation");
            var ink = UInkConversion.StrokeToInk(stroke);

            c.Equal(fitted.Count, ink.Points.Length, "Bezier geometry is retained");
            c.Near(1.6, ink.Points[0].Width, "first fitted pressure is preserved");
            c.Near(5.8, ink.Points[^1].Width, "last fitted pressure is preserved");
            for (int i = 0; i < ink.Points.Length; i++)
                c.That(float.IsFinite(ink.Points[i].Width) && ink.Points[i].Width > 0,
                    $"fitted pressure produces positive finite width {i}");

            var (_, bytes) = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { stroke }, 1);
            var read = UInkReader.Read(bytes);
            var saved = (UInkInk)read.Document.Canvases[0].Blocks[0];
            c.Equal(fitted.Count, saved.Points.Length, "Bezier samples survive UInk save");
            c.That(Array.TrueForAll(saved.Points, p => float.IsFinite(p.Width) && p.Width > 0),
                "saved pressure widths are all valid");
        }

        private static void CurrentPageFirst(UInkChecks c)
        {
            static UInkReadResult ReadFixture(string name) => UInkReader.Read(
                Path.Combine(AppContext.BaseDirectory, "TestData", "UInk", "v11", name + ".uink"),
                new UInkReadOptions { MaterializeContent = false });
            var read = ReadFixture("standard-ppt");
            var projection = UInkIccMapper.BuildPageIndex(read, 1, 1);
            c.Equal(1, projection.CurrentPageDisplayIndex, "selected page");
            c.That(projection.Pages[1].IsMaterialized && !projection.Pages[0].IsMaterialized, "only current page ready");
            c.That(projection.Pages[1].IsUnbound && !projection.Pages[2].IsUnbound, "disconnected SlideID and PageIndex");
            c.That(!projection.RetainedPages[0].IsMaterialized, "retained page remains lazy");
            projection.Pages[0].EnsureMaterialized();
            var strokes = projection.Pages[0].FinalStrokes;
            projection.Pages[0].EnsureMaterialized();
            c.That(ReferenceEquals(strokes, projection.Pages[0].FinalStrokes), "materialization idempotent");
            read = ReadFixture("full-layers-devices");
            projection = UInkIccMapper.BuildPageIndex(read, 1, 1);
            c.Equal(2, read.Pending, "other Device and Workspace content not decoded");
            c.That(projection.RequiresSaveAs, "undisplayed content requires Save As");
        }

        private static void RegistryFallbackAndLayerCuts(UInkChecks c)
        {
            string Id(uint n) => UInkTestEncoder.PageGuid(n);
            var empty = new UInkWorkspace { Guid = Id(80), WorkspaceType = 1 };
            var board = new UInkWorkspace { Guid = Id(81), WorkspaceType = 1, CurrentPageIndex = 99 };
            var ext = new UInkHeaderExtension
            {
                WorkspacesDeclared = true, DevicesDeclared = true, Workspaces = new() { empty, board },
                Devices = new() { new() { Guid = Id(90) }, new() { Guid = Id(91) } }
            };
            var doc = new UInkDocument { HeaderExtension = ext };
            UInkCanvasRecord Record(string ws, string device, uint page, uint layer)
            {
                var record = new UInkCanvasRecord { Canvas = new UInkCanvas
                {
                    WorkspaceGuid = ws, DeviceGuid = device, PageGuid = Id(page),
                    PageIndex = 7, PageNumber = page, LayerIndex = layer
                }, StreamOrdinal = doc.Canvases.Count };
                doc.Canvases.Add(record);
                return record;
            }
            Record(Id(83), Id(90), 1, 0);
            var top = Record(board.Guid, Id(91), 4, 1);
            top.Blocks.Add(new UInkMedia { Path = "cleared.png" });
            top.Blocks.Add(new UInkClear { UndoId = 1 });
            top.Blocks.Add(new UInkInk { UndoId = 2, Points = new[] { new UInkPoint(16, 10, 4) } });
            Record(board.Guid, Id(99), 4, 0).Blocks.Add(new UInkMedia { Path = "wrong-device.png" });
            Record(board.Guid, Id(91), 3, 0);
            var bottom = Record(board.Guid, Id(91), 4, 0);
            bottom.Canvas.Viewport = new UInkViewport { X = 10, Y = 2, Scale = 3 };
            bottom.Blocks.Add(new UInkMedia { Path = "kept.png" });
            Record("", Id(90), 5, 0);
            var read = new UInkReadResult { Document = doc };
            var projection = UInkIccMapper.BuildPageIndex(read, 1.5, 1.5);
            c.Equal(board.Guid, projection.Workspace.Guid, "first registered root with pages");
            c.Equal(3, projection.UndisplayedWorkspaces.Count, "empty root and two temporary workspaces");
            c.Equal((empty.Guid, 1, 0), projection.UndisplayedWorkspaces[0], "registration before temporary items");
            c.Equal((Id(83), 1, 1), projection.UndisplayedWorkspaces[1], "first referenced temporary root");
            c.Equal(("", 1, 1), projection.UndisplayedWorkspaces[2], "missing reference kept separate");
            c.That(read.DiagnosticCounts.ContainsKey("FILE-23") && read.DiagnosticCounts.ContainsKey("HEXT-10"),
                "temporary registry and stale current page diagnostics");
            c.Equal(0, projection.CurrentPageDisplayIndex, "out-of-range current page");
            c.Equal(2, projection.Pages.Count, "one logical page per GUID");
            c.Equal(Id(3), projection.Pages[0].Canvas.PageGuid, "equal pageIndex ordered by last layer");
            c.Equal(0, projection.Pages[0].FinalStrokes.Count, "empty page preserved");
            var page = projection.Pages[1];
            page.EnsureMaterialized();
            c.Equal(2, page.History.Length, "Clear cuts its own layer only");
            c.Equal(1, page.Media.Count, "only selected device and surviving media");
            c.Equal("kept.png", page.Media[0].Path, "bottom layer unaffected");
            c.Equal(new Point(12, 16), page.FinalStrokes[0].StylusPoints[0].ToPoint(), "upper layer inherits viewport");
            c.Near(8, page.FinalStrokes[0].DrawingAttributes.Width, "upper layer inherits width scale");
        }

        private static void CompositeUndo(UInkChecks c)
        {
            var rec = new UInkCanvasRecord { Canvas = new UInkCanvas() };
            UInkInk Ink(uint group, int kind = 1, float x = 0, float y = 0) => new() { UndoId = group, InkType = kind,
                Points = new[] { new UInkPoint(x, y, 5) } };
            var first = Ink(7);
            first.RenderOnlyWhenLatest = true;
            rec.Blocks.Add(first);
            rec.Blocks.Add(Ink(8, 0, 200, 200));
            rec.Blocks.Add(Ink(7));
            rec.Blocks.Add(new UInkMedia { UndoId = 7, Path = "missing.png" });
            var read = new UInkReadResult { Document = new UInkDocument { Canvases = new() { rec } } };
            var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages[0];
            c.Equal(2, page.History.Length, "Erase-only group splits equal undo IDs");
            c.Equal(2, page.FinalStrokes.Count, "visible strokes");
            var machine = new TimeMachine();
            machine.ImportTimeMachineHistory(page.History);
            var group = (UInkGroupHistory)page.History[1];
            c.Equal(1, group.Elements.Length, "missing media owns a placeholder");
            c.That(ReferenceEquals(page.FinalStrokes[1], group.CurrentStroke[0]), "same visible stroke reference");
            group.Elements[0] = new Border();
            var canvas = new WpfInkCanvas();
            ((UInkGroupHistory)page.History[0]).ApplyTo(canvas, true);
            group.ApplyTo(canvas, true);
            ((UInkGroupHistory)machine.Undo()).ApplyTo(canvas, true);
            c.Equal(0, canvas.Children.Count, "one undo removes group's element");
            c.Equal(1, canvas.Strokes.Count, "one undo removes group's stroke");
            c.That(ReferenceEquals(page.FinalStrokes[0], canvas.Strokes[0]), "earlier group remains");
            ((UInkGroupHistory)machine.Redo()).ApplyTo(canvas, true);
            c.That(canvas.Children.Contains(group.Elements[0]) && ReferenceEquals(page.FinalStrokes[1], canvas.Strokes[1]),
                "one redo restores both references");

            canvas.Strokes.Remove(group.CurrentStroke[0]);
            ((UInkGroupHistory)machine.Undo()).ApplyTo(canvas, true);
            c.Equal(1, canvas.Strokes.Count, "undo of an already missing group member keeps other strokes");
            c.Equal(0, canvas.Children.Count, "missing stroke still allows undo of the group's elements");
        }

        private static void InkeysEraseBidirectionalInterop(UInkChecks c)
        {
            // Simulate an Inkeys UInk 1.1 document containing:
            //   0: Red horizontal pen stroke (100,100)->(500,100)
            //   1: Yellow highlighter stroke (100,220)->(500,220)
            //   2: Media block (must NOT be affected by Erase per INK-11)
            //   3: Circle Erase (inkType=0) crossing Red at x=300
            //   4: Rectangle Erase (inkType=0, nib shape=1 aspect=2/3) crossing Highlighter at x=300
            //   5: Blue stroke drawn AFTER erases across (260,80)->(340,120) (must stay uncut)
            var rec = new UInkCanvasRecord { Canvas = new UInkCanvas { PageGuid = Guid.NewGuid().ToString("D") } };
            rec.Blocks.Add(new UInkInk
            {
                UndoId = 0, InkType = (int)UInkInkType.Pen,
                Color = new UInkColor { Fallback = 0xFF0000 }, Opacity = 1f,
                Points = new[] { new UInkPoint(100, 100, 6), new UInkPoint(400, 0, 6) }
            });
            rec.Blocks.Add(new UInkInk
            {
                UndoId = 1, InkType = (int)UInkInkType.Highlighter,
                Color = new UInkColor { Fallback = 0xFFFF00 }, Opacity = 0.4f,
                Nib = new UInkNib { Shape = 1, Aspect = 0.125f, Orientation = 0 },
                Points = new[] { new UInkPoint(100, 220, 24), new UInkPoint(400, 0, 24) }
            });
            rec.Blocks.Add(new UInkMedia { UndoId = 2, Path = "keep.png", MimeType = "image/png" });
            rec.Blocks.Add(new UInkInk
            {
                UndoId = 3, InkType = (int)UInkInkType.Erase,
                Color = new UInkColor { Fallback = 0 }, Opacity = 1f,
                Points = new[] { new UInkPoint(300, 60, 40), new UInkPoint(0, 80, 40) }
            });
            rec.Blocks.Add(new UInkInk
            {
                UndoId = 4, InkType = (int)UInkInkType.Erase,
                Color = new UInkColor { Fallback = 0 }, Opacity = 1f,
                Nib = new UInkNib { Shape = 1, Aspect = 0.6666667f, Orientation = 0 },
                Points = new[] { new UInkPoint(300, 180, 45), new UInkPoint(0, 80, 45) }
            });
            rec.Blocks.Add(new UInkInk
            {
                UndoId = 5, InkType = (int)UInkInkType.Pen,
                Color = new UInkColor { Fallback = 0x0000FF }, Opacity = 1f,
                Points = new[] { new UInkPoint(260, 80, 6), new UInkPoint(80, 40, 6) }
            });

            var read = new UInkReadResult { Document = new UInkDocument { Canvases = new() { rec } } };
            var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages[0];

            // Red split into 2, Highlighter split into 2, Blue intact = 5 strokes total; Media intact.
            c.Equal(5, page.FinalStrokes.Count, "circle and rect Inkeys erases split red and highlighter into 2 pieces each");
            c.Equal(1, page.Media.Count, "media untouched by Erase per INK-11");
            c.That(UInkConversion.IsLogicalHighlighter(page.FinalStrokes[2])
                   && UInkConversion.IsLogicalHighlighter(page.FinalStrokes[3]),
                "cut highlighter fragments retain logical highlighter metadata");
            c.That(page.FinalStrokes[0].GetBounds().Right < 290 && page.FinalStrokes[1].GetBounds().Left > 310,
                "red stroke has exact erased gap around x=300");
            c.That(page.FinalStrokes[4].GetBounds().Left <= 265 && page.FinalStrokes[4].GetBounds().Right >= 335,
                "blue stroke drawn after Erase remains uncut");

            // Re-exporting from ICC yields pure Core-level UInk 1.1 Pen/Highlighter/Polygon blocks
            // with zero Erase blocks, so every UInk 1.1 reader (Core/Basic/Full/Inkeys) renders identically.
            var exportedDoc = UInkIccMapper.BuildDocument(
                Guid.NewGuid().ToString("D"),
                null,
                null,
                new[] { new UInkPageInput { Canvas = page.Canvas, Strokes = page.FinalStrokes } },
                1_700_000_000UL);
            using var ms = new MemoryStream();
            UInkWriter.Save(exportedDoc, ms);
            var reread = UInkReader.Read(ms.ToArray());
            var exportedBlocks = reread.Document.Canvases[0].Blocks;
            c.Equal(5, exportedBlocks.Count, "exported UInk 1.1 preserves all 5 surviving clipped/truncated strokes");
            foreach (var block in exportedBlocks)
            {
                bool universalInk = block is UInkInk ink && ink.InkType != (int)UInkInkType.Erase;
                bool universalFilledPolygon = block is UInkShape shape
                    && shape.ShapeType == (int)UInkShapeType.Polygon
                    && shape.Fill != null && shape.Stroke == null;
                c.That(universalInk || universalFilledPolygon,
                    "exported UInk 1.1 contains only universal Core Pen/Highlighter/Polygon blocks readable by all viewers");
            }

            // Re-importing the exported UInk 1.1 back into ICC preserves all 5 surviving pieces.
            var reimportedPage = UInkIccMapper.BuildPageIndex(reread, 1, 1).Pages[0];
            c.Equal(5, reimportedPage.FinalStrokes.Count, "re-imported UInk 1.1 preserves all 5 surviving strokes");
        }

        private static void HighlighterCenterHoleAndEdgeClipUInkRoundTrip(UInkChecks c)
        {
            // Wide horizontal highlighter (W=20, H=40, y=180..220, x=90..410) with a small 12x12 center hole at (250,200).
            var hl = new Stroke(
                new StylusPointCollection { new StylusPoint(100, 200, 0.5f), new StylusPoint(400, 200, 0.5f) },
                new DrawingAttributes
                {
                    Color = Color.FromArgb(128, 255, 255, 0),
                    Width = 20,
                    Height = 40,
                    StylusTip = StylusTip.Rectangle,
                    IsHighlighter = true,
                    IgnorePressure = true,
                    FitToCurve = false
                });
            hl.AddPropertyData(UInkConversion.LogicalPenKindGuid, 1);
            var strokes = new StrokeCollection { hl };

            var eraseResult = Ink_Canvas.Ink.StrokeEraseHelper.ApplyAreaErase(
                strokes,
                new[] { new Ink_Canvas.Ink.EraserSample(new Point(250, 200), 12, 12) },
                isCircle: true);

            c.That(eraseResult.HasChanges, "erasing center of highlighter must produce a clipped result");
            c.Equal(1, strokes.Count, "carving a small center hole in a wide highlighter must NOT split or delete the segment");
            var clipped = strokes[0] as FilledGlyphStroke;
            c.That(clipped != null && clipped.GlyphGeometry != null, "clipped highlighter must be a FilledGlyphStroke with exact 2D geometry");
            c.That(!clipped.GlyphGeometry.FillContains(new Point(250, 200)), "erased center point must be hollow");
            c.That(clipped.GlyphGeometry.FillContains(new Point(250, 185))
                   && clipped.GlyphGeometry.FillContains(new Point(250, 215)),
                "untouched top and bottom bands above/below the erased center must remain filled");

            // Export to UInk 1.1 and verify it becomes a Core-level Polygon Shape with translucent yellow Fill, then re-import.
            var doc = UInkIccMapper.BuildDocument(
                Guid.NewGuid().ToString("D"),
                null,
                null,
                new[] { new UInkPageInput { Canvas = new UInkCanvas { PageGuid = Guid.NewGuid().ToString("D") }, Strokes = strokes } },
                1_700_000_000UL);
            using var ms = new MemoryStream();
            UInkWriter.Save(doc, ms);
            var reread = UInkReader.Read(ms.ToArray());
            var blocks = reread.Document.Canvases[0].Blocks;
            c.Equal(1, blocks.Count, "clipped highlighter exports as 1 UInk 1.1 Core Polygon Shape");
            var shape = blocks[0] as UInkShape;
            c.That(shape != null && shape.ShapeType == (int)UInkShapeType.Polygon
                   && shape.Fill != null && shape.Stroke == null,
                "exported clipped highlighter must be a filled Polygon with no stroke");
            c.Near(128f / 255f, shape.Fill.Opacity, "exported Polygon preserves highlighter opacity", 0.02);

            var reimported = UInkIccMapper.BuildPageIndex(reread, 1, 1).Pages[0].FinalStrokes;
            c.Equal(1, reimported.Count, "re-imported clipped highlighter yields 1 stroke");
            var restored = reimported[0] as FilledGlyphStroke;
            c.That(restored != null && restored.GlyphGeometry != null, "re-imported Polygon restores FilledGlyphStroke");
            c.That(!restored.GlyphGeometry.FillContains(new Point(250, 200)), "re-imported Polygon preserves center hole");
            c.That(restored.GlyphGeometry.FillContains(new Point(250, 185))
                   && restored.GlyphGeometry.FillContains(new Point(250, 215)),
                "re-imported Polygon preserves top and bottom highlighter bands");
        }

        private static void WorkerStrokeOnSta(UInkChecks c)
        {
            c.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState(), "consumer STA");
            Stroke stroke = null;
            Exception error = null;
            var worker = new Thread(() =>
            {
                try
                {
                    var points = new StylusPointCollection(2) { new StylusPoint(8, 12), new StylusPoint(40, 12) };
                    stroke = new Stroke(points, new DrawingAttributes { Color = Colors.Red, Width = 6, Height = 6, IgnorePressure = true });
                }
                catch (Exception ex) { error = ex; }
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.MTA);
            UInkSuites.ObserveWorker(worker);
            worker.Start();
            if (!worker.Join(TimeSpan.FromSeconds(10))) throw new TimeoutException("Stroke worker");
            if (error != null) throw new InvalidOperationException("Worker stroke construction", error);

            var canvas = new WpfInkCanvas { Width = 64, Height = 64, Background = Brushes.Transparent };
            canvas.Strokes.Add(stroke);
            c.Equal(1, canvas.Strokes.HitTest(new Point(24, 12)).Count, "hit worker stroke on STA");
            var clone = stroke.Clone();
            stroke.Transform(new Matrix(1, 0, 0, 1, 0, 16), true);
            c.That(clone.HitTest(new Point(24, 12)) && stroke.HitTest(new Point(24, 28)), "independent clone and transform");

            // 离屏布局并验证变换后的红色像素，全程不创建 Window。
            canvas.Measure(new Size(64, 64));
            canvas.Arrange(new Rect(0, 0, 64, 64));
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var pixels = new byte[64 * 64 * 4];
            bitmap.CopyPixels(pixels, 64 * 4, 0);
            int pixel = (28 * 64 + 24) * 4;
            c.That(pixels[pixel + 2] > 200 && pixels[pixel + 1] < 30 && pixels[pixel + 3] > 200, "rendered stroke pixel");
        }
    }
}
