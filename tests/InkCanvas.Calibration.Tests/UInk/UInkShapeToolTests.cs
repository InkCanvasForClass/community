using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using static Ink_Canvas.UInk.IccShapeDescriptor;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkShapeToolTests
    {
        internal static void Register(UInkSuite suite)
        {
            for (int mode = 1; mode <= 25; mode++)
            {
                int tool = mode;
                suite.Test("HeadEquivalence" + tool.ToString("D2"), _ => HeadEquivalence(tool));
                suite.Test("ShapeTool" + tool.ToString("D2"), c => ToolRoundtrip(c, tool));
            }

            suite.Test(nameof(SnapshotPenStyle), SnapshotPenStyle);
            suite.Test(nameof(DegenerateDash), DegenerateDash);
            suite.Test(nameof(GlyphDrawnGeometry), GlyphDrawnGeometry);
            suite.Test(nameof(IsfCurveAndDots), IsfCurveAndDots);
            suite.Test(nameof(ForeignShapeEdit), ForeignShapeEdit);
            suite.Test(nameof(InterruptedObjectFrames), InterruptedObjectFrames);
            suite.Test(nameof(TangentEllipseRecognition), TangentEllipseRecognition);
            suite.Test(nameof(DescriptorLifetime), DescriptorLifetime);
            suite.Test(nameof(CurveDeviation), CurveDeviation);
            suite.Test(nameof(GlyphWithHole), GlyphWithHole);
            suite.Test(nameof(CurvedGlyphOutline), CurvedGlyphOutline);
            suite.Test(nameof(RecognizedPressure), RecognizedPressure);
            suite.Test(nameof(PublicDashPhase), PublicDashPhase);
            suite.Test(nameof(PrimitiveGeometry), PrimitiveGeometry);
            suite.Test(nameof(DamagedObject), DamagedObject);
            suite.Test(nameof(RecognizedShapes), RecognizedShapes);
            suite.Test(nameof(HyperbolaDeviation), HyperbolaDeviation);
            suite.Test(nameof(PendingShapeUndo), PendingShapeUndo);
            suite.Test(nameof(ParametricConstructionModels), ParametricConstructionModels);
        }

        private static void ParametricConstructionModels(UInkChecks c)
        {
            var center = new Point(480, 270);
            var cases = new[]
            {
                new { Kind = GeometryConstructionKind.Coordinate2D, Points = new[] { center, new Point(720, 270), new Point(480, 65) } },
                new { Kind = GeometryConstructionKind.Coordinate3D, Points = new[] { center, new Point(680, 390), new Point(280, 390), new Point(480, 55) } },
                new { Kind = GeometryConstructionKind.Sine, Points = new[] { center, new Point(710, 270), new Point(480, 180) } },
                new { Kind = GeometryConstructionKind.Cosine, Points = new[] { center, new Point(710, 270), new Point(480, 180) } },
                new { Kind = GeometryConstructionKind.Tangent, Points = new[] { center, new Point(710, 270), new Point(480, 180) } },
                new { Kind = GeometryConstructionKind.Ellipse, Points = new[] { center, new Point(680, 270), new Point(545, 270) } },
                new { Kind = GeometryConstructionKind.Parabola, Points = new[] { center, new Point(480, 190) } },
                new { Kind = GeometryConstructionKind.Hyperbola, Points = new[] { center, new Point(570, 270), new Point(480, 190) } },
                new { Kind = GeometryConstructionKind.Cylinder, Points = new[] { new Point(480, 410), new Point(595, 410), new Point(480, 120) } },
                new { Kind = GeometryConstructionKind.Cone, Points = new[] { new Point(480, 410), new Point(595, 410), new Point(480, 120) } },
                new { Kind = GeometryConstructionKind.Frustum, Points = new[] { new Point(480, 410), new Point(600, 410), new Point(480, 120), new Point(540, 120) } },
                new { Kind = GeometryConstructionKind.Sphere, Points = new[] { center, new Point(620, 270) } },
                new { Kind = GeometryConstructionKind.Prism, Points = new[] { new Point(480, 410), new Point(600, 410), new Point(480, 120) } },
                new { Kind = GeometryConstructionKind.Pyramid, Points = new[] { new Point(480, 410), new Point(600, 410), new Point(480, 120) } },
                new { Kind = GeometryConstructionKind.Box, Points = new[] { new Point(370, 360), new Point(560, 360), new Point(370, 150), new Point(470, 260) } }
            };

            var coordinateOrigin = new Point(300, 300);
            var coordinateHandles = new[] { coordinateOrigin, new Point(500, 300), new Point(300, 100) };
            foreach (int variant in new[] { 11, 12, 13, 14 })
            {
                var coordinateVariantPaths = GeometryConstructionModel.Build(
                    GeometryConstructionKind.Coordinate2D, coordinateHandles, 6, false, variant);
                c.That(coordinateVariantPaths.Count >= 6, "coordinate system " + variant + " creates its two axes");
                if (coordinateVariantPaths.Count >= 6)
                {
                    bool positiveXOnly = variant == 12 || variant == 14;
                    bool positiveYOnly = variant == 13 || variant == 14;
                    c.Equal(positiveXOnly ? coordinateOrigin : new Point(210, 300),
                        coordinateVariantPaths[0].Points[0], "coordinate system " + variant + " preserves X axis extent");
                    c.Equal(positiveYOnly ? coordinateOrigin : new Point(300, 390),
                        coordinateVariantPaths[3].Points[0], "coordinate system " + variant + " preserves Y axis extent");
                }
            }

            var coordinate2DVariant = GeometryConstructionDescriptor.FromDrag(
                GeometryConstructionKind.Coordinate2D, new Point(300, 300), new Point(500, 100), 14);
            c.That(coordinate2DVariant != null && coordinate2DVariant.CoordinateVariant == 14,
                "coordinate system 4 stores its legacy positive-axis variant");
            if (coordinate2DVariant != null)
            {
                var variantStrokes = GeometryConstructionStroke.Build(coordinate2DVariant, Pen());
                c.That(GeometryConstructionStroke.TryRead(variantStrokes[0], out var savedVariant),
                    "coordinate system variant is persisted in object metadata");
                if (savedVariant != null)
                    c.Equal(14, savedVariant.CoordinateVariant, "coordinate system 4 variant survives stroke serialization");
            }

            var coordinate3D = GeometryConstructionDescriptor.FromDrag(
                GeometryConstructionKind.Coordinate3D, new Point(300, 350), new Point(500, 150), 17);
            c.That(coordinate3D != null, "coordinate system 5 maps to the parametric 3D model");
            if (coordinate3D != null)
            {
                c.Equal(17, coordinate3D.CoordinateVariant, "coordinate system 5 stores its legacy variant");
                var coordinate3DPaths = GeometryConstructionModel.Build(
                    coordinate3D.Kind, coordinate3D.GetHandlePoints(), coordinate3D.PolygonSides,
                    false, coordinate3D.CoordinateVariant);
                c.That(coordinate3DPaths.Count >= 9, "coordinate system 5 creates all three axes");
                if (coordinate3DPaths.Count >= 9)
                {
                    c.Equal(new Point(300, 350), coordinate3DPaths[0].Points[0], "coordinate system 5 positive X starts at origin");
                    c.Equal(new Point(300, 350), coordinate3DPaths[3].Points[0], "coordinate system 5 positive Y starts at origin");
                    c.Equal(new Point(300, 350), coordinate3DPaths[6].Points[0], "coordinate system 5 positive Z starts at origin");
                }
            }

            var sinePaths = GeometryConstructionModel.Build(GeometryConstructionKind.Sine,
                new[] { center, new Point(710, 270), new Point(480, 180) }, 6, false);
            c.That(sinePaths.Count > 3, "sine construction includes both axes and a curve");
            c.That(sinePaths[3].Points[1].Y < center.Y, "positive function Y axis points upward");

            foreach (var item in cases)
            {
                var definition = GeometryConstructionDescriptor.FromDrag(
                    item.Kind, new Point(120, 130), new Point(260, 230));
                c.That(definition != null, item.Kind + " can start from an in-canvas drag");
                if (definition == null) continue;

                var objectStrokes = GeometryConstructionStroke.Build(definition, Pen());
                c.That(objectStrokes.Count > 0, item.Kind + " creates a selectable stroke group");
                if (objectStrokes.Count == 0) continue;

                c.That(GeometryConstructionStroke.TryRead(objectStrokes[0], out var stored),
                    item.Kind + " stores editable parameter metadata");
                if (stored == null) continue;
                c.Equal(item.Kind, stored.Kind, item.Kind + " preserves construction kind");
                c.Equal(definition.ObjectId, stored.ObjectId, item.Kind + " preserves stable object identity");
                var serializedInk = UInkConversion.StrokeToInk(objectStrokes[0]);
                c.That(serializedInk.Extra != null &&
                       serializedInk.Extra.ContainsKey(GeometryConstructionStroke.ExtraKey),
                    item.Kind + " metadata is written to the UInk extension field");
                var restoredStroke = UInkConversion.InkToStroke(serializedInk);
                c.That(GeometryConstructionStroke.TryRead(restoredStroke, out var restoredDefinition),
                    item.Kind + " metadata is restored when loading UInk");
                if (restoredDefinition != null)
                    c.Equal(definition.ObjectId, restoredDefinition.ObjectId,
                        item.Kind + " retains its selectable identity after UInk roundtrip");

                if (item.Kind == GeometryConstructionKind.Coordinate2D)
                {
                    var saved = UInkReader.Read(SnapshotBytes(objectStrokes));
                    var persistedInk = saved.Document.Canvases.Single().Blocks.OfType<UInkInk>().FirstOrDefault();
                    c.That(persistedInk?.Extra != null &&
                           persistedInk.Extra.ContainsKey(GeometryConstructionStroke.ExtraKey),
                        "history snapshot preserves editable construction metadata in a saved UInk page");
                    if (persistedInk != null)
                    {
                        var reopenedStroke = UInkConversion.InkToStroke(persistedInk);
                        c.That(GeometryConstructionStroke.TryRead(reopenedStroke, out var reopenedDefinition),
                            "saved UInk page reopens as an editable construction");
                        if (reopenedDefinition != null)
                            c.Equal(definition.ObjectId, reopenedDefinition.ObjectId,
                                "saved UInk page preserves the construction's object identity");
                    }
                }

                foreach (Stroke member in objectStrokes)
                {
                    c.That(GeometryConstructionStroke.TryRead(member, out var memberDefinition),
                        item.Kind + " member can resolve its parent object");
                    if (memberDefinition != null)
                        c.Equal(definition.ObjectId, memberDefinition.ObjectId,
                            item.Kind + " members share the same parent object ID");
                }

                var editedDefinition = stored.Clone();
                Point[] definitionPoints = editedDefinition.GetHandlePoints();
                int editedHandle = definitionPoints.Length - 1;
                Point previousHandle = definitionPoints[editedHandle];
                editedDefinition.SetHandle(editedHandle,
                    new Point(previousHandle.X + 18, previousHandle.Y + 12));
                var editedStrokes = GeometryConstructionStroke.Build(editedDefinition, Pen());
                c.That(editedStrokes.Count > 0, item.Kind + " regenerates after editing a definition point");
                if (editedStrokes.Count > 0)
                {
                    c.That(GeometryConstructionStroke.TryRead(editedStrokes[0], out var editedMetadata),
                        item.Kind + " retains metadata after regeneration");
                    if (editedMetadata != null)
                        c.Equal(definition.ObjectId, editedMetadata.ObjectId,
                            item.Kind + " keeps the same selectable object after regeneration");

                    var editHistory = new TimeMachine();
                    editHistory.CommitStrokeUserInputHistory(objectStrokes);
                    editHistory.CommitStrokeShapeHistory(objectStrokes, editedStrokes);
                    c.Equal(2, editHistory.GetAppliedHistorySnapshot().Length,
                        item.Kind + " control-point edit is one additional undoable replacement");
                    var undone = editHistory.Undo();
                    c.That(undone != null && undone.ReplacedStroke != null &&
                           undone.ReplacedStroke.Count == objectStrokes.Count,
                        item.Kind + " undo restores the entire compound construction");
                }
            }

            var combined = new StrokeCollection();
            foreach (var item in cases)
            {
                var paths = GeometryConstructionModel.Build(item.Kind, item.Points, 6, true);
                c.That(paths.Count > 0, item.Kind + " has construction output");
                foreach (var path in paths)
                {
                    c.That(path.Points.Count >= 2, item.Kind + " path has at least two points");
                    foreach (Point point in path.Points)
                        c.That(double.IsFinite(point.X) && double.IsFinite(point.Y), item.Kind + " path contains finite points");
                }
            }

            var coordinatePaths = GeometryConstructionModel.Build(GeometryConstructionKind.Coordinate2D,
                cases[0].Points, 6, true);
            var attributes = Pen();
            foreach (var path in coordinatePaths)
            {
                var stylus = new StylusPointCollection(path.Points);
                combined.Add(new Stroke(stylus, attributes.Clone()));
            }

            IccShapeDescriptor.Commit(combined, 0);
            c.That(combined.Count > 1, "coordinate construction creates multiple parts");
            c.That(combined[0].ContainsPropertyData(IccShapeDescriptor.Property), "first path stores construction object descriptor");
            c.That(combined[1].ContainsPropertyData(IccShapeDescriptor.Property), "following path stores object part descriptor");
            var firstPart = IccShapeDescriptor.Read((string)combined[0].GetPropertyData(IccShapeDescriptor.Property));
            var secondPart = IccShapeDescriptor.Read((string)combined[1].GetPropertyData(IccShapeDescriptor.Property));
            c.That(firstPart != null && secondPart != null, "compound path descriptors can be read");
            if (firstPart != null && secondPart != null)
            {
                c.That(!string.IsNullOrEmpty(firstPart.ObjectId), "construction has a stable object id");
                c.Equal(firstPart.ObjectId, secondPart.ObjectId, "all paths share one object id");
                c.Equal(1, secondPart.Part, "construction part order");
                c.Equal(combined.Count, firstPart.Count, "construction part count");
            }

            var machine = new TimeMachine();
            machine.CommitStrokeUserInputHistory(combined);
            c.Equal(1, machine.GetAppliedHistorySnapshot().Count(), "all construction paths share one undo operation");
        }

        private static byte[] SnapshotBytes(StrokeCollection strokes)
        {
            var machine = new TimeMachine();
            machine.CommitStrokeUserInputHistory(strokes);
            var input = new UInkPageInput { Canvas = UInkIccMapper.BuildCanvas("", "",
                UInkTestEncoder.PageGuid(0), 0, 1, null, null) };
            new UInkHistorySnapshot(machine.GetAppliedHistorySnapshot()).CaptureStrokes(input, null);
            var doc = UInkIccMapper.BuildDocument(UInkTestEncoder.HeaderGuid, null, null, new[] { input }, 0);
            using var stream = new MemoryStream();
            UInkWriter.Save(doc, stream);
            return stream.ToArray();
        }

        private static void SnapshotPenStyle(UInkChecks c)
        {
            var marker = Build(1, out _)[0];
            marker.DrawingAttributes.StylusTip = StylusTip.Rectangle;
            UInkConversion.SetLogicalPenKind(marker, true);
            var strokes = new StrokeCollection { marker };
            foreach (bool highlighter in new[] { true, false })
            {
                var ink = UInkConversion.StrokeToInk(marker);
                ink.InkType = (int)(highlighter ? UInkInkType.Highlighter : UInkInkType.Pen);
                ink.Opacity = 0.3f;
                strokes.Add(UInkConversion.InkToStroke(ink));
            }
            var blocks = UInkReader.Read(SnapshotBytes(strokes)).Document.Canvases.Single().Blocks;
            c.Equal((int)UInkInkType.Highlighter, ((UInkInk)blocks[0]).InkType, "overlap highlighter");
            c.Equal(0.3f, ((UInkInk)blocks[1]).Opacity, "imported highlighter opacity");
            c.Equal(0.3f, ((UInkInk)blocks[2]).Opacity, "unquantized pen opacity");
        }

        private static void DegenerateDash(UInkChecks c)
        {
            foreach (int mode in new[] { 6, 7, 10 })
            {
                Point a = new(10, 20), b = new(10, 60);
                var strokes = mode == 10 ? Between(Tool.DashedArc, a, a).Preview(Pen()) :
                    IccShapeTools.Solid(mode == 6, a, b, Pen());
                Commit(strokes, mode);
                var read = UInkReader.Read(SnapshotBytes(strokes));
                var blocks = read.Document.Canvases.Single().Blocks;
                int start = mode == 6 ? 2 : mode == 7 ? 1 : 0;
                int segments = mode == 10 ? 26 : 13;
                c.Equal(strokes.Count, blocks.Count, "single native strokes stay in order");
                for (int i = start; i < start + segments; i++)
                {
                    var ink = blocks[i] as UInkInk;
                    c.That(ink != null, "zero-length dashed arc must be Ink");
                    if (ink == null) continue;
                    var points = strokes[i].StylusPoints;
                    c.Equal(points.Count, ink.Points.Length, "native segment point count");
                    for (int j = 0; j < points.Count; j++)
                    {
                        c.Near(points[j].X - (j == 0 ? 0 : points[j-1].X), ink.Points[j].X, "x");
                        c.Near(points[j].Y - (j == 0 ? 0 : points[j-1].Y), ink.Points[j].Y, "y");
                    }
                }
                c.That(blocks.All(block => block.UndoId == blocks[0].UndoId), "single undo group");
                c.That(!read.DiagnosticCounts.ContainsKey("SHAPE-7"), "valid wire dash arrays");
            }
        }

        private static void GlyphDrawnGeometry(UInkChecks c)
        {
            var bounds = new Rect(4, 6, 40, 50);
            var solid = FilledGlyphStroke.TryCreate(new RectangleGeometry(bounds), Pen());
            var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
            ring.Children.Add(new RectangleGeometry(bounds));
            ring.Children.Add(new RectangleGeometry(new Rect(12, 18, 16, 12)));
            var glyph = FilledGlyphStroke.TryCreate(ring, Pen());
            var move = Matrix.Identity;
            move.Translate(80, 25);
            glyph.Transform(move, false);
            var canvas = UInkReader.Read(SnapshotBytes(new StrokeCollection { glyph }));
            var page = UInkIccMapper.BuildPageIndex(canvas, 1, 1).Pages.Single();
            page.EnsureMaterialized();
            var restored = (FilledGlyphStroke)page.FinalStrokes.Single();
            // HEAD 的 FilledGlyphStroke.Transform 只移动命中框，DrawCore 仍画原轮廓；文件按实际绘制位置保存（float32 精度）。
            var want = glyph.GlyphGeometry.Bounds;
            var got = restored.GlyphGeometry.Bounds;
            c.Near(want.X, got.X, "drawn position X");
            c.Near(want.Y, got.Y, "drawn position Y");
            c.Near(want.Width, got.Width, "drawn width");
            c.Near(want.Height, got.Height, "drawn height");
            c.That(!restored.GlyphGeometry.FillContains(new Point(16, 20)), "drawn hole");

            glyph = FilledGlyphStroke.TryCreate(ring, Pen());
            glyph.AddPropertyData(Property, solid.GetPropertyData(Property));
            var blocks = UInkReader.Read(SnapshotBytes(new StrokeCollection { glyph })).Document.Canvases.Single().Blocks;
            // 过期描述符（实心）不能决定几何：按实际轮廓（带洞）写出一个 Polygon。
            c.Equal(1, blocks.Count, "stale descriptor yields one glyph block");
            c.That(blocks.Single() is UInkShape { ShapeType: 6 }, "glyph written as Polygon");
            var reread = UInkIccMapper.BuildPageIndex(UInkReader.Read(SnapshotBytes(new StrokeCollection { glyph })), 1, 1).Pages.Single();
            reread.EnsureMaterialized();
            c.That(reread.FinalStrokes.Single() is FilledGlyphStroke g && !g.GlyphGeometry.FillContains(new Point(16, 20)),
                "actual hole is kept, not the stale solid recipe");
        }

        private static void IsfCurveAndDots(UInkChecks c)
        {
            foreach (var kind in new[] { Tool.Ellipse, Tool.Dot })
            {
                var strokes = Between(kind, new Point(3.47, -7.22), new Point(92.73, 103.88)).Preview(Pen());
                if (kind == Tool.Ellipse) c.Equal(629, strokes[0].StylusPoints.Count, "full ellipse");
                Commit(strokes, kind == Tool.Dot ? 18 : 4);
                using var stream = new MemoryStream();
                strokes.Save(stream);
                stream.Position = 0;
                var pasted = new StrokeCollection(stream);
                c.That(TryExport(pasted, 0, UInkCoordinateMap.Identity, out _, out var shape) &&
                    shape.ShapeType == (int)(kind == Tool.Ellipse ? UInkShapeType.Ellipse : UInkShapeType.Line),
                    "ISF-quantized geometry and pressure");
                var move = Matrix.Identity;
                move.Rotate(23);
                move.Translate(80, 12);
                pasted.Transform(move, false);
                c.That(TryExport(pasted, 0, UInkCoordinateMap.Identity, out _, out _),
                    "affine fit after ISF quantization");
                if (kind == Tool.Ellipse)
                {
                    var point = pasted[0].StylusPoints[81];
                    point.X += 0.2;
                    pasted[0].StylusPoints[81] = point;
                    c.That(!TryExport(pasted, 0, UInkCoordinateMap.Identity, out _, out _),
                        "one independently edited sample fails full verification");
                }
            }
            var dots = Between(Tool.Dot, new Point(2, 4), new Point(5, 8)).Preview(Pen());
            Commit(dots, 18);
            var translation = Matrix.Identity;
            translation.Translate(12, 9);
            dots.Transform(translation, false);
            c.That(TryExport(dots, 0, UInkCoordinateMap.Identity, out _, out var moved), "single dot translation");
            var line = ((UInkLineGeometry)moved.Geometry).Points;
            c.Near(14, line[0].X, "translated start x");
            c.Near(17, line[1].Y, "translated end y");
        }

        private static void ForeignShapeEdit(UInkChecks c)
        {
            var line = new UInkShape { ShapeType = (int)UInkShapeType.Polyline,
                Geometry = new UInkLineGeometry { Points = { new UInkShapePoint(),
                    new UInkShapePoint { X = 30 }, new UInkShapePoint { X = 30, Y = 30 } } },
                Stroke = new UInkStroke { Color = new UInkColor(), Width = 2, DashArray = new() { 5, 5 }, DashOffset = 2 } };
            UInkConversion.BlockToStroke(line, UInkCoordinateMap.Identity, null, out var parts);
            parts.Transform(new Matrix(2, 0, 0, 1, 0, 0), false);
            var blocks = UInkReader.Read(SnapshotBytes(parts)).Document.Canvases.Single().Blocks;
            c.Equal(parts.Count, blocks.Count, "mixed scales preserve native runs");
            c.That(blocks.All(part => part is UInkInk), "ambiguous dash scale falls back");

            // 非等比矩阵作用于两条不同方向的边，但两条边恰好有相同长度比。
            var path = ((UInkLineGeometry)line.Geometry).Points;
            path[1] = new UInkShapePoint { X = 30, Y = 30 };
            path[2] = new UInkShapePoint { X = 60, Y = 0 };
            UInkConversion.BlockToStroke(line, UInkCoordinateMap.Identity, null, out parts);
            parts.Transform(new Matrix(2, 0, 0, 1, 0, 0), false);
            var scaled = (UInkShape)UInkReader.Read(SnapshotBytes(parts)).Document.Canvases.Single().Blocks.Single();
            double ratio = Math.Sqrt(2.5);
            c.Near(5 * ratio, scaled.Stroke.DashArray[0], "shared direction-dependent scale");
            c.Near(2 * ratio, scaled.Stroke.DashOffset, "phase uses the same scale");

            var rect = new UInkShape { ShapeType = (int)UInkShapeType.Rectangle,
                Geometry = new UInkRectGeometry { Width = 40, Height = 30 },
                Stroke = new UInkStroke { Color = new UInkColor(), Width = 2 } };
            var first = UInkConversion.BlockToStroke(rect, UInkCoordinateMap.Identity, null, out parts);
            parts ??= new StrokeCollection { first };
            parts.Transform(new Matrix(1, 0, 0.5, 1, 0, 0), false);
            c.That(TryExport(parts, 0, UInkCoordinateMap.Identity, out _, out var projected) &&
                projected.Geometry is UInkLineGeometry projectedPath && projectedPath.Points.Count == 4,
                "projection itself omits the closing point before the wire formatter");
            var polygon = (UInkShape)UInkReader.Read(SnapshotBytes(parts)).Document.Canvases.Single().Blocks.Single();
            c.Equal((int)UInkShapeType.Polygon, polygon.ShapeType, "sheared public rectangle");
            var corners = ((UInkLineGeometry)polygon.Geometry).Points;
            c.Equal(4, corners.Count, "implicit closing edge");
            c.That(corners[0].X != corners[^1].X || corners[0].Y != corners[^1].Y, "distinct final corner");
        }

        private static void InterruptedObjectFrames(UInkChecks c)
        {
            var strokes = Build(11, out _);
            Commit(strokes, 11);
            var source = SnapshotBytes(strokes);
            var blocks = UInkReader.Read(source).Document.Canvases.Single().Blocks;
            var second = (UInkShape)blocks[1];
            int split = second.StreamOffset.Value;
            foreach (bool unknown in new[] { false, true })
            {
                using var stream = new MemoryStream();
                stream.Write(source, 0, split);
                if (unknown)
                {
                    // 同组的未知块，map {type:uint16(7), undoId:uint32(0)}。
                    stream.Write(new byte[] { 0x82, 0xa4, 116, 121, 112, 101, 0xcd, 0, 7,
                        0xa6, 117, 110, 100, 111, 73, 100, 0xce, 0, 0, 0, 0 });
                }
                else new UInkTestEncoder(stream).Ink(99, second.UndoId, 0,
                    new[] { new UInkTestPoint(0, 0, 1) }, UInkTestInkFault.InvalidWidth);
                stream.Write(source, split, source.Length - split);
                var read = UInkReader.Read(stream.ToArray());
                var page = UInkIccMapper.BuildPageIndex(read, 1, 1).Pages.Single();
                page.EnsureMaterialized();
                c.Equal(blocks.Count, page.Shapes.Count, "all independent parts survive");
                c.That(page.Shapes.All(shape => shape.Object == null), "physical break dissolves object");
                c.That(read.DiagnosticCounts.ContainsKey("SHAPE-14"), "object diagnostic");
                c.Equal(1, page.History.Length, "INK-3 group survives");
            }
        }

        private static StrokeCollection PreviewFromHelpers(int mode, Point start, Point end, DrawingAttributes da,
            bool marks, Point frontStart, Point frontEnd, double slope, StrokeCollection firstStep = null)
        {
            StrokeCollection Part(Tool kind, Point a, Point b) => Between(kind, a, b).Preview(da);
            double dx = end.X - start.X, dy = end.Y - start.Y;
            switch (mode)
            {
                case 1: return Part(Tool.Line, start, end);
                case 2: return Part(Tool.Arrow, start, end);
                case 3: case 19: return new StrokeCollection { IccShapeTools.Rectangle(start, end, mode == 19, da) };
                case 4: return Part(Tool.Ellipse, start, end);
                case 5: case 10:
                    double r = (end - start).Length;
                    var radius = new Vector(r, r);
                    return Part(mode == 5 ? Tool.Ellipse : Tool.DashedArc, start-radius, start+radius);
                case 6: case 7: return IccShapeTools.Solid(mode == 6, start, end, da);
                case 8: return Part(Tool.Dash, start, end);
                case 9: return firstStep == null ? IccShapeTools.CuboidFront(start, end, da) :
                    IccShapeTools.CuboidBack(frontStart, frontEnd, Math.Abs(frontStart.Y-end.Y), da);
                case 11: case 12: case 13: case 14: case 17: return IccShapeTools.Axes(mode, start, end, marks, da);
                case 15: return IccShapeTools.Parallel(start, end, da);
                case 16: return Part(Tool.Ellipse, start-new Vector(dx, dy), end);
                case 18: return Part(Tool.Dot, start, end);
                case 20: case 21: case 22: return IccShapeTools.ParabolaPreview(mode, start, end, da);
                case 23: return IccShapeTools.EllipseWithFoci(start, end, da);
                case 24: case 25:
                    if (Math.Abs(dx) < 0.01 || Math.Abs(dy) < 0.01) return new StrokeCollection();
                    return firstStep == null ? IccShapeTools.HyperbolaAsymptotes(start, end, da) :
                        IccShapeTools.HyperbolaPreview(mode, start, end, slope, firstStep, da);
                default: throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }

        private static void ComparePreview(StrokeCollection expected, StrokeCollection actual, int mode, int sample)
        {
            string label = $"mode {mode}, sample {sample}";
            if (expected.Count != actual.Count) throw new InvalidOperationException(label + " stroke count");
            for (int i = 0; i < expected.Count; i++)
            {
                var a = expected[i];
                var b = actual[i];
                if (!a.DrawingAttributes.Equals(b.DrawingAttributes) || a.StylusPoints.Count != b.StylusPoints.Count)
                    throw new InvalidOperationException($"{label}, stroke {i} DA or point count");
                for (int j = 0; j < a.StylusPoints.Count; j++)
                {
                    var p = a.StylusPoints[j];
                    var q = b.StylusPoints[j];
                    if (!((p.ToPoint()-q.ToPoint()).Length <= 1e-9) || p.PressureFactor != q.PressureFactor)
                        throw new InvalidOperationException($"{label}, stroke {i}, point {j}: {p} vs {q}");
                }
            }
        }

        private static void HeadEquivalence(int mode)
        {
            var random = new Random(357364 + mode);
            double Coordinate() => random.NextDouble()*180-90;
            for (int i = 0; i < 200; i++)
            {
                var start = new Point(Coordinate(), Coordinate());
                double dx = Coordinate(), dy = Coordinate();
                if (i % 10 == 0) dx = 0.00999;
                if (i % 10 == 1) dy = -0.01001;
                var end = start + new Vector(dx, dy);
                var da = Pen();
                da.Width = da.Height = 2 + random.NextDouble()*8;
                da.IgnorePressure = i % 3 == 0;
                bool marks = i % 2 == 0;
                var head = new ShapeToolHeadReference(da, marks);
                var expected = head.Generate(mode, start, end, true, default, default, 0, 0, null);
                var actual = PreviewFromHelpers(mode, start, end, da, marks, default, default, 0);
                if (mode == 5 && marks)
                {
                    expected.Add(ShapeToolHeadReference.CircleCenter(start, da));
                    actual.Add(MainWindow.CircleCenter(start, da));
                }
                ComparePreview(expected, actual, mode, i);
                if (mode != 9 && mode != 24 && mode != 25) continue;
                if (mode != 9 && expected.Count == 0) continue;
                var min = new Point(Math.Min(start.X,end.X), Math.Min(start.Y,end.Y));
                var max = new Point(Math.Max(start.X,end.X), Math.Max(start.Y,end.Y));
                var finish = new Point(Coordinate(), Coordinate());
                double slope = Math.Abs((end.Y-start.Y)/(end.X-start.X));
                var next = head.Generate(mode, start, finish, false, min, max, 1, slope, expected);
                var current = PreviewFromHelpers(mode, start, finish, da, marks, min, max, slope, actual);
                ComparePreview(next, current, mode, i);
                if (mode == 9)
                {
                    expected.Add(next);
                    actual.Add(current);
                    ComparePreview(expected, actual, mode, i);
                    continue;
                }
                if (next.Count == 0) continue;
                // 收尾的四个结果依次覆盖 Yes、No、Ask 后移除、Ask 后保留。
                var option = (i % 4) switch { 0 => OptionalOperation.Yes, 1 => OptionalOperation.No, _ => OptionalOperation.Ask };
                if (i % 4 == 1 || i % 4 == 2) next.Remove(expected);
                MainWindow.ApplyAsymptoteOption(option, i % 4 == 2, new StrokeCollection(current), actual, current);
                ComparePreview(next, current, mode, i);
            }
        }

        private static void TangentEllipseRecognition(UInkChecks c)
        {
            foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                c.Equal(0, Between(Tool.DashedArc, new Point(0, 1), new Point(2, value)).Preview(Pen()).Count,
                    "non-finite dashed ellipse");
            var strokes = IccShapeTools.TangentEllipse(new Point(3, 4), new Point(40, 28), Pen());
            c.Equal(14, strokes.Count, "solid lower arc and thirteen upper dashes");
            for (int i = 0; i < strokes.Count; i++)
                c.Equal(i == 0, strokes[i].ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid),
                    "HEAD recognition set " + i);
        }

        private static DrawingAttributes Pen() => new()
        {
            Color = Color.FromArgb(160, 20, 40, 80),
            Width = 4,
            Height = 4,
            FitToCurve = false
        };
        private static StrokeCollection Build(int mode, out int[] types)
        {
            Point a = new(10, 20), b = new(90, 70);
            var da = Pen();
            StrokeCollection Part(Tool kind, Point start, Point end) => Between(kind, start, end).Preview(da);
            var strokes = new StrokeCollection();
            void Dot(Point p) => strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(p.X, p.Y, 1) }, da.Clone()));
            switch (mode)
            {
                case 1:
                    types = new[]
                    {
                        0
                    };
                    return Part(Tool.Line, a, b);
                case 2:
                    types = new[]
                    {
                        0
                    };
                    return Part(Tool.Arrow, a, b);
                case 3:
                case 19:
                    types = new[]
                    {
                        2
                    };
                    strokes.Add(IccShapeTools.Rectangle(a, b, mode == 19, da));
                    break;
                case 4:
                case 16:
                case 23:
                    types = mode == 23 ? new[]
                    {
                        4,
                        -1,
                        -1
                    }

                    : new[]
                    {
                        4
                    };
                    strokes.Add(Part(Tool.Ellipse, mode == 4 ? a : a + (a - b), b));
                    if (mode == 23)
                    {
                        Dot(new Point(-52.45, 20));
                        Dot(new Point(72.45, 20));
                    }

                    break;
                case 5:
                    types = new[]
                    {
                        5
                    };
                    return Part(Tool.Ellipse, a, new Point(90, 100));
                case 6:
                    types = new[]
                    {
                        4,
                        1,
                        1,
                        0,
                        0
                    };
                    return IccShapeTools.Solid(true, a, b, da);
                case 7:
                    types = new[]
                    {
                        1,
                        1,
                        0,
                        0
                    };
                    return IccShapeTools.Solid(false, a, b, da);
                case 8:
                    types = new[]
                    {
                        0
                    };
                    return Part(Tool.Dash, a, b);
                case 9:
                    types = new int[12];
                    strokes = IccShapeTools.CuboidFront(a, b, da);
                    strokes.Add(IccShapeTools.CuboidBack(a, b, 32, da));
                    break;
                case 10:
                    types = new[]
                    {
                        1
                    };
                    return Part(Tool.DashedArc, a, new Point(90, 100));
                case 11:
                case 12:
                case 13:
                case 14:
                case 17:
                    types = new int[mode == 17 ? 3 : 2];
                    return IccShapeTools.Axes(mode, a, b, false, da);
                case 15:
                    types = new int[4];
                    return IccShapeTools.Parallel(a, b, da);
                case 18:
                    types = new[]
                    {
                        0
                    };
                    return Part(Tool.Dot, a, b);
                case 20:
                case 21:
                case 22:
                    strokes = Parabola(a, 0.03, 60, mode == 20).Preview(da);
                    types = mode == 22 ? new[]
                    {
                        1,
                        -1
                    }

                    : new[]
                    {
                        1
                    };
                    if (mode == 22)
                        Dot(new Point(1, 20));
                    break;
                case 24:
                case 25:
                    strokes.Add(Part(Tool.Dash, a, b));
                    strokes.Add(Part(Tool.Dash, new Point(a.X, b.Y), new Point(b.X, a.Y)));
                    foreach (int side in new[]
                    {
                        1,
                        -1
                    }

                    )
                        strokes.Add(Hyperbola(a, 10, 5, 0.5, 30, true, side).Preview(da));
                    types = mode == 25 ? new[]
                    {
                        0,
                        0,
                        1,
                        1,
                        -1,
                        -1
                    }

                    : new[]
                    {
                        0,
                        0,
                        1,
                        1
                    };
                    if (mode == 25)
                    {
                        Dot(new Point(-1, 20));
                        Dot(new Point(21, 20));
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode));
            }

            return strokes;
        }

        private static void ToolRoundtrip(UInkChecks c, int mode)
        {
            var strokes = Build(mode, out var expected);
            var machine = new TimeMachine();
            MainWindow.CommitDrawnShape(machine, strokes, mode);
            var snapshot = new UInkHistorySnapshot(machine.GetAppliedHistorySnapshot());
            var input = new UInkPageInput
            {
                Canvas = UInkIccMapper.BuildCanvas("", "", "aaaaaaaa-0000-4000-8000-000000000001", 0, 1, null, null)
            };
            snapshot.CaptureStrokes(input, strokes);
            var doc = UInkIccMapper.BuildDocument("aaaaaaaa-0000-4000-8000-000000000002", null, null, new[] { input }, 0, 1.5, 1.5);
            using var stream = new MemoryStream();
            UInkWriter.Save(doc, stream);
            var read = UInkReader.Read(stream.ToArray());
            var blocks = read.Document.Canvases[0].Blocks;
            c.Equal(expected.Length, blocks.Count, "content count");
            int parts = expected.Count(type => type >= 0);
            for (int j = 0; j < blocks.Count && j < expected.Length; j++)
            {
                c.Equal(0u, blocks[j].UndoId, "one creation undo group");
                if (expected[j] < 0)
                {
                    c.That(blocks[j] is UInkInk, "focus remains Ink");
                    continue;
                }

                var shape = blocks[j] as UInkShape;
                c.That(shape != null, "expected Shape " + j);
                if (shape == null)
                    continue;
                c.Equal(expected[j], shape.ShapeType, "shapeType " + j);
                c.Near(160 / 255.0, shape.Stroke.Opacity, "alpha");
                c.Equal(0x142850u, shape.Stroke.Color.Fallback, "color");
                c.Near(mode == 18 ? 8.7 : 6, shape.Stroke.Width, "device width");
                if (parts > 1)
                {
                    var id = ((UInkShape)blocks[0]).Object?.Id;
                    c.That(Guid.TryParse(id, out _), "object head id");
                    if (j == 0)
                        c.Equal((uint)parts, shape.Object?.PartCount ?? 0, "part count");
                    else
                    {
                        c.Equal(id, shape.Object?.Ref, "part ref");
                        c.Equal((uint)j, shape.Object?.PartIndex ?? 0, "part order");
                    }
                }

                if (mode == 2 || mode is 11 or 12 or 13 or 14 or 17)
                    c.Equal(1, shape.Stroke.EndMarker ?? 0, "OpenArrow");
                if (mode == 8 || (mode == 9 && j is 5 or 8 or 10) || ((mode == 24 || mode == 25) && j < 2))
                    c.Floats(new[] { 7.5f, 13.2f }, shape.Stroke.DashArray?.ToArray(), "ICC dash");
                if (mode == 18)
                    c.Floats(new[] { 0f, 12.42f }, shape.Stroke.DashArray?.ToArray(), "ICC dot");
            }

            var index = UInkIccMapper.BuildPageIndex(read, 1.5, 1.5);
            var page = index.Pages.Single();
            page.EnsureMaterialized();
            c.Equal(1, page.History.Length, "one native undo operation");
            SameStrokes(c, strokes, page.FinalStrokes);
            input.Strokes = page.FinalStrokes;
            var again = UInkIccMapper.BuildDocument(doc.Header.Guid, null, null, new[] { input }, 0, 1.5, 1.5);
            using var second = new MemoryStream();
            UInkWriter.Save(again, second);
            c.That(stream.ToArray().SequenceEqual(second.ToArray()), "stable wire fields after reload");
        }

        private static void SameStrokes(UInkChecks c, StrokeCollection a, StrokeCollection b)
        {
            c.Equal(a.Count, b.Count, "native stroke count");
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                var before = a[i];
                var after = b[i];
                c.That(before.DrawingAttributes.Equals(after.DrawingAttributes), "DA " + i);
                c.Equal(before.StylusPoints.Count, after.StylusPoints.Count, "native point count");
                for (int k = 0; k < Math.Min(before.StylusPoints.Count, after.StylusPoints.Count); k++)
                {
                    var p = before.StylusPoints[k];
                    var q = after.StylusPoints[k];
                    if ((p.ToPoint() - q.ToPoint()).Length > 0.001 || Math.Abs(p.PressureFactor - q.PressureFactor) > 1e-6)
                    {
                        c.That(false, "native point " + i + "/" + k);
                        break;
                    }
                }
            }
        }

        private static void DescriptorLifetime(UInkChecks c)
        {
            var strokes = Build(3, out _);
            var machine = new TimeMachine();
            MainWindow.CommitDrawnShape(machine, strokes, 3);
            machine.Undo();
            machine.Redo();
            var clone = machine.GetAppliedHistorySnapshot().Single().CurrentStroke.Clone();
            c.That(clone[0].ContainsPropertyData(Property), "undo/redo/clone keeps property");
            using var isf = new MemoryStream();
            clone.Save(isf);
            isf.Position = 0;
            var paste = new StrokeCollection(isf);
            c.Equal((string)clone[0].GetPropertyData(Property), (string)paste[0].GetPropertyData(Property), "ISF descriptor");
            c.That(TryExport(paste, 0, UInkCoordinateMap.Identity, out _, out var pasted) && pasted.ShapeType == 2,
                "ISF-quantized unedited rectangle still exports as Shape");
            var matrix = Matrix.Identity;
            matrix.Rotate(35);
            matrix.Scale(2, 1);
            matrix.Translate(40, 10);
            clone.Transform(matrix, false);
            c.That(TryExport(clone, 0, UInkCoordinateMap.Identity, out _, out var shape) && shape.ShapeType == 6, "sheared rectangle is Polygon");
            var clipped = strokes[0].GetEraseResult(new[] { new Point(10, 40) }, new EllipseStylusShape(8, 8));
            c.That(clipped.Count > 0, "point erase yielded fragments");
            for (int i = 0; i < clipped.Count; i++)
                c.That(!TryExport(clipped, i, UInkCoordinateMap.Identity, out _, out _), "erased fragment is Ink");
            clone[0].DrawingAttributes.Width += 1;
            c.That(!TryExport(clone, 0, UInkCoordinateMap.Identity, out _, out _), "DA edit invalidates descriptor");
        }

        private static void CurveDeviation(UInkChecks c)
        {
            var center = new Point(0, 0);
            var strokes = Parabola(center, 0.2, 10, true).Preview(Pen());
            Commit(strokes, 20);
            var map = new UInkCoordinateMap(4, 4);
            c.That(TryExport(strokes, 0, map, out _, out var shape), "curve exported");
            var poly = (UInkLineGeometry)shape.Geometry;
            for (int i = 1; i < poly.Points.Count; i++)
            {
                var a = poly.Points[i - 1];
                var b = poly.Points[i];
                double x = (a.X + b.X) / 2;
                c.That(Math.Abs((a.Y + b.Y) / 2 + 0.05 * x * x) <= 0.25001, "device-space chord deviation");
            }
        }

        private static void GlyphWithHole(UInkChecks c)
        {
            var ring = new GeometryGroup
            {
                FillRule = FillRule.EvenOdd
            };
            ring.Children.Add(new RectangleGeometry(new Rect(0, 0, 48, 60)));
            ring.Children.Add(new RectangleGeometry(new Rect(12, 12, 24, 36)));
            var glyph = FilledGlyphStroke.TryCreate(ring, Pen());
            var saved = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { glyph }, 1);
            var shape = UInkReader.Read(saved.Bytes).Document.Canvases[0].Blocks.Single() as UInkShape;
            c.That(shape?.ShapeType == 6 && shape.Fill != null && shape.Stroke == null && shape.Object?.PartCount == 1 && shape.Extra.ContainsKey("icc:glyph/v1"), "filled Polygon under object");
            c.That(saved.Strokes[0] is FilledGlyphStroke, "restored glyph class");
            if (saved.Strokes[0] is FilledGlyphStroke restored)
            {
                c.That(restored.GlyphGeometry.FillContains(new Point(2, 3)), "filled exterior");
                c.That(!restored.GlyphGeometry.FillContains(new Point(20, 20)), "hole remains transparent");
            }
        }

        private static void CurvedGlyphOutline(UInkChecks c)
        {
            var glyph = FilledGlyphStroke.TryCreate(new EllipseGeometry(new Point(50, 50), 30, 40), Pen());
            var page = new UInkPageInput
            {
                Canvas = UInkIccMapper.BuildCanvas("", "", "aaaaaaaa-0000-4000-8000-000000000001", 0, 1, null, null)
            };
            var machine = new TimeMachine();
            machine.CommitStrokeUserInputHistory(new StrokeCollection { glyph });
            new UInkHistorySnapshot(machine.GetAppliedHistorySnapshot()).CaptureStrokes(page, null);
            var reasons = new System.Collections.Generic.List<string>();
            var doc = UInkIccMapper.BuildDocument("aaaaaaaa-0000-4000-8000-000000000002", null, null, new[] { page }, 0, note: reasons.Add);
            var ink = doc.Canvases.Single().Blocks.Single() as UInkInk;
            c.That(ink != null && ink.Points.Length > 4, "fallback uses the curved outline");
            c.That(reasons.Contains("glyphOutline"), "glyph fallback diagnostic");
        }

        private static void RecognizedPressure(UInkChecks c)
        {
            var points = new StylusPointCollection
            {
                new StylusPoint(0, 0, 0.3f),
                new StylusPoint(10, 0, 0.8f)
            };
            var s = new Stroke(points, Pen());
            s.AddPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
            Recognize(s, Tool.Line);
            var saved = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { s }, 1);
            var ink = UInkReader.Read(saved.Bytes).Document.Canvases[0].Blocks.Single() as UInkInk;
            c.That(ink?.Extra?["icc:recognized/v1"] == "1", "variable pressure stays private-marked Ink");
            c.That(saved.Strokes[0].ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid), "recognizer guard restored");
        }

        private static void PrimitiveGeometry(UInkChecks c)
        {
            var da = Pen();
            Point a = new(0, 0), b = new(30, 0);
            var arrow = Between(Tool.Arrow, a, b).Preview(da)[0].StylusPoints;
            c.Near(15, arrow[2].X, "arrow depth");
            c.Near(-10, arrow[2].Y, "arrow first wing");
            c.Near(10, arrow[4].Y, "arrow second wing");
            var dashed = Between(Tool.Dash, a, b).Preview(da);
            c.Equal(3, dashed.Count, "dash count");
            c.Near(5, dashed[0].StylusPoints[1].X, "first dash end");
            c.Near(13.8, dashed[1].StylusPoints[0].X, "second dash start");
            c.Near(30, dashed[2].StylusPoints[1].X, "last dash clipped");
            var dots = Between(Tool.Dot, a, b).Preview(da);
            c.Equal(4, dots.Count, "dot count");
            c.Equal(1, dots[2].StylusPoints.Count, "dot native point count");
            c.Near(16.56, dots[2].StylusPoints[0].X, "third dot");
            c.Near(0.8, dots[2].StylusPoints[0].PressureFactor, "dot pressure");
            var axes = IccShapeTools.Axes(17, a, new Point(100, -90), true, da);
            c.That(axes.Count > 3, "coordinate tick marks");
            c.Near(-95 / 1.76, axes[2].StylusPoints[1].X, "Z axis endpoint");
            var circle = Between(Tool.Ellipse, a, new Point(80, 80)).Preview(da)[0];
            c.Equal(629, circle.StylusPoints.Count, "ICC angle step");
            c.Near(40 + 40 * Math.Sin(1.57), circle.StylusPoints[157].Y, "ICC sample 157");
        }

        private static void DamagedObject(UInkChecks c)
        {
            var strokes = Build(9, out _);
            Commit(strokes, 9);
            strokes[0].DrawingAttributes.Color = Colors.Red;
            var saved = UInkTestApi.SaveStrokesAndReload(strokes, 1);
            var blocks = UInkReader.Read(saved.Bytes).Document.Canvases[0].Blocks;
            c.That(blocks[0] is UInkInk, "modified part stays Ink");
            c.Equal(11, blocks.OfType<UInkShape>().Count(), "intact edges survive");
            c.That(blocks.OfType<UInkShape>().All(shape => shape.Object == null), "no dangling object layer");
        }

        private static void RecognizedShapes(UInkChecks c)
        {
            void Check(Point[] points, Tool kind, int type)
            {
                var stroke = new Stroke(new StylusPointCollection(points), Pen());
                stroke.AddPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
                Recognize(stroke, kind);
                var saved = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { stroke }, 1);
                var shape = UInkReader.Read(saved.Bytes).Document.Canvases[0].Blocks.Single() as UInkShape;
                c.Equal(type, shape?.ShapeType ?? -1, "recognized geometry");
                c.That(saved.Strokes[0].ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid), "recognized Shape restored");
                SameStrokes(c, new StrokeCollection { stroke }, saved.Strokes);
            }

            Check(new[] { new Point(0, 0), new Point(3, 0), new Point(6, 0) }, Tool.Line, 0);
            Check(new[] { new Point(0, 0), new Point(4, 0), new Point(2, 3), new Point(0, 0) }, Tool.Polygon, 6);
            Check(new[] { new Point(0, 0), new Point(4, 0), new Point(4, 3), new Point(0, 3), new Point(0, 0) }, Tool.Polygon, 2);
        }

        private static void HyperbolaDeviation(UInkChecks c)
        {
            var strokes = Hyperbola(new Point(0, 0), 2, 12, 6, 80, true, 1).Preview(Pen());
            Commit(strokes, 24);
            c.That(TryExport(strokes, 0, new UInkCoordinateMap(3, 3), out _, out var shape), "hyperbola exported");
            var path = ((UInkLineGeometry)shape.Geometry).Points;
            for (int i = 1; i < path.Count; i++)
            {
                var p = path[i - 1];
                var q = path[i];
                double t = (Math.Asinh(p.Y / 36.0) + Math.Asinh(q.Y / 36.0)) / 2;
                var mid = new Point(6 * Math.Cosh(t), 36 * Math.Sinh(t));
                var chord = new Point((p.X + q.X) / 2, (p.Y + q.Y) / 2);
                c.That((mid - chord).Length <= 0.25001, "hyperbola device-space deviation");
            }
        }

        private static void PendingShapeUndo(UInkChecks c)
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "UInkPendingShape_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var workspace = new UInkWorkspace { Guid = UInkTestEncoder.WorkspaceGuid,
                    WorkspaceType = (int)UInkWorkspaceType.Whiteboard, CurrentPageIndex = 1 };
                UInkPageInput Page(uint n) => new() { Canvas = UInkIccMapper.BuildCanvas(workspace.Guid, "",
                    UInkTestEncoder.PageGuid(n), n, n + 1, null, null) };
                var context = new UInkCaptureContext { Workspace = workspace, DpiX = 1, DpiY = 1 };
                var first = Page(0);
                var dashed = Build(8, out _);
                var machine = new TimeMachine();
                MainWindow.CommitDrawnShape(machine, dashed, 8);
                machine.CommitStrokeUserInputHistory(new StrokeCollection
                {
                    new Stroke(new StylusPointCollection { new StylusPoint(5, 4) }),
                    new Stroke(new StylusPointCollection { new StylusPoint(6, 4) })
                });
                new UInkHistorySnapshot(machine.GetAppliedHistorySnapshot()).CaptureStrokes(first, null);
                context.Pages.Add(first);
                context.Pages.Add(Page(1));
                string file = System.IO.Path.Combine(dir, "source.uink");
                context.Save(file, false);
                var index = UInkIccMapper.BuildPageIndex(UInkReader.Read(file, new UInkReadOptions { MaterializeContent = false }), 1, 1);
                c.That(!index.Pages[0].IsMaterialized, "dashed sibling page initially lazy");
                var deferred = new UInkCaptureContext { Workspace = workspace, DpiX = 1, DpiY = 1 };
                var page = Page(0);
                deferred.CapturePendingPage(page, index.Pages[0], UInkCoordinateMap.Identity);
                deferred.Pages.Add(page);
                string copy = System.IO.Path.Combine(dir, "copy.uink");
                deferred.Save(copy, false);
                var blocks = UInkReader.Read(copy).Document.Canvases[0].Blocks;
                c.Equal(3, blocks.Count, "one dash followed by a pair of Ink strokes");
                c.That(blocks[0] is UInkShape && blocks[1] is UInkInk && blocks[0].UndoId != blocks[1].UndoId &&
                    blocks[1].UndoId == blocks[2].UndoId,
                    "native expansion preserves following stroke owner");
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void PublicDashPhase(UInkChecks c)
        {
            var line = new UInkShape
            {
                Geometry = new UInkLineGeometry
                {
                    Points =
                    {
                        new UInkShapePoint(),
                        new UInkShapePoint
                        {
                            X = 30
                        }
                    }
                },
                Stroke = new UInkStroke
                {
                    Width = 2,
                    DashArray = new()
                    {
                        5,
                        5
                    },
                    DashOffset = 3
                }
            };
            UInkConversion.BlockToStroke(line, UInkCoordinateMap.Identity, null, out var parts);
            c.Equal(4, parts.Count, "positive phase run count");
            c.Near(2, parts[0].StylusPoints[^1].X, "first shortened dash");
            c.Near(7, parts[1].StylusPoints[0].X, "second dash start");
        }
    }
}
