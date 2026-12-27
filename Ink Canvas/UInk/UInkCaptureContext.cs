using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    // UI 线程固定布局、资源来源和冻结位图，供后台生成媒体块。
    internal sealed class UInkCapturedElement
    {
        internal CanvasElementInfo Info;
        internal int Owner;
        internal BitmapSource Bitmap;
        internal UInkBitmapFileStamp? BitmapStamp;
        internal Matrix Transform;
        internal Point Origin;
        internal double Opacity;
        internal Stretch Stretch;
        internal Rect? BitmapRegion;
        internal Rect? VideoPreview;
        internal Matrix? LayoutMatrix;
        internal UInkMedia PendingMedia;
        internal bool LayoutDegraded;
        internal UInkCoordinateMap LocalUnits;
        internal bool Autoplay, Loop, IgnoreFit;
    }

    internal sealed class UInkCaptureContext
    {
        internal List<UInkDevice> Devices;
        internal UInkWorkspace Workspace;
        internal readonly List<UInkPageInput> Pages = new();
        internal UInkCanvas CurrentPptCanvas;
        internal double DpiX, DpiY;
        internal UInkMediaRestoreCache Resources;
        private readonly Dictionary<UInkPageInput, UInkMediaRestoreCache> _pageResources = new();
        private readonly HashSet<UInkMediaRestoreCache> _leases = new();

        internal void UsePageResources(UInkPageInput page, UInkMediaRestoreCache cache)
        {
            if (cache == null) return;
            _pageResources[page] = cache;
            if (_leases.Add(cache)) cache.Retain();
        }

        internal void ReleaseResources()
        {
            Resources?.Dispose();
            foreach (var lease in _leases) lease.Dispose();
        }
        internal int DroppedMediaCount { get; private set; }
        private readonly Dictionary<UInkPageInput, UInkCoordinateMap> _pendingMediaCoordinates = new();

        internal void CapturePendingPage(UInkPageInput captured, UInkPageData pending, UInkCoordinateMap coordinates)
        {
            captured.DecodePending = pending.Materialize ?? pending.ReplayPptPage;
            _pendingMediaCoordinates.Add(captured, coordinates);
        }

        internal void CapturePreservedPptPage(UInkPageData saved, string device)
        {
            var canvas = UInkIccMapper.BuildCanvas(Workspace.Guid, device, saved.Canvas.PageGuid,
                saved.Canvas.PageIndex, saved.Canvas.PageNumber, saved.SlideId, null);
            canvas.Binding = saved.Binding;
            canvas.PageKind = saved.PageKind;
            canvas.PageState = saved.PageKind == 1 ? saved.Canvas.PageState : 1;
            var page = new UInkPageInput { Canvas = canvas };
            Pages.Add(page);
            CapturePendingPage(page, saved, UInkMediaMapper.PageCoordinates(saved.Canvas, DpiX, DpiY));
        }

        private bool _pptLayoutFinalized;

        internal void FinalizePptLayout()
        {
            // CANVAS-3、SAVE-14：完整保存先固定正常页序，保留页与结束页随后独立编号。
            var ordered = Pages.OrderBy(p => p.Canvas.PageKind == 1 ? 2 : p.Canvas.PageState == 1 ? 1 : 0).ToList();
            var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (CurrentPptCanvas != null) guids.Add(CurrentPptCanvas.PageGuid);
            Workspace.CurrentPageIndex = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var canvas = ordered[i].Canvas;
                canvas.PageIndex = (uint)i;
                if (canvas == CurrentPptCanvas)
                {
                    if (canvas.PageState != 1) Workspace.CurrentPageIndex = (uint)i;
                }
                else if (!guids.Add(canvas.PageGuid))
                {
                    // FILE-8：两份独立内容不得写成同一 Canvas 的两次更新。
                    do { canvas.PageGuid = Guid.NewGuid().ToString(); } while (!guids.Add(canvas.PageGuid));
                }
            }
            Pages.Clear();
            Pages.AddRange(ordered);
            _pptLayoutFinalized = true;
        }

        internal string Save(string path, bool timed, string sourcePath = null, UInkShowArchive archive = null,
            Action<string> committed = null)
        {
            using var resources = new UInkMediaWorkSet();
            var doc = BuildSnapshot(resources);
            if (timed && !doc.Canvases.Exists(c => c.Blocks.Count > 0)) return null;
            if (archive != null) return archive.Save(doc, path, resources.Resources, sourcePath, DroppedMediaCount);
            return UInkSaveService.SaveSnapshot(doc, path, resources.Resources, sourcePath, committed);
        }

        internal byte[] ArchiveContentDigest()
        {
            using var resources = new UInkMediaWorkSet();
            return UInkShowArchive.ContentDigest(BuildSnapshot(resources));
        }

        private UInkDocument BuildSnapshot(UInkMediaWorkSet resources)
        {
            if (!_pptLayoutFinalized && Workspace?.WorkspaceType == (int)UInkWorkspaceType.Presentation)
                FinalizePptLayout();
            var coordinates = new UInkCoordinateMap(DpiX, DpiY);
            var notes = new Dictionary<string, int>();
            void Note(string key) => notes[key] = notes.GetValueOrDefault(key) + 1;

            DroppedMediaCount = 0;
            void Drop(string rule)
            {
                DroppedMediaCount++;
                Note(rule);
            }

            string ArchiveImported(UInkMedia media, UInkMediaRestoreCache cache)
            {
                try
                {
                    string file = cache?.GetVerifiedPath(media.Path, media.MimeType);
                    if (file == null) return null;
                    if (!media.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        return resources.Add(file, null, media.MimeType);
                    var bitmap = cache.GetBitmap(file);
                    if (bitmap == null) return null;
                    cache.GetPreparedBitmap(file, out var stamp);
                    string entry = resources.Add(file, bitmap, media.MimeType, stamp);
                    if (entry != null) return entry;
                    media.MimeType = "image/png";
                    return resources.Add(null, bitmap, media.MimeType);
                }
                catch (Exception ex) when (UInkMediaMapper.IsResourceFailure(ex))
                {
                    return null;
                }
            }

            var output = new List<UInkPageInput>(Pages.Count);
            foreach (var captured in Pages)
            {
                var cache = _pageResources.GetValueOrDefault(captured) ?? Resources;
                var page = new UInkPageInput { Canvas = captured.Canvas, Strokes = captured.Strokes,
                    GlyphFallbacks = captured.GlyphFallbacks };
                page.StrokeOwners.AddRange(captured.StrokeOwners);
                output.Add(page);
                if (captured.DecodePending != null)
                {
                    // 未翻到的页只读原始索引，在工作线程生成独占笔迹，绝不借用即将显示的对象。
                    var decoded = new UInkPageData();
                    captured.DecodePending(decoded);
                    if (!captured.PendingMediaOnly) page.Strokes = decoded.FinalStrokes;
                    var imported = _pendingMediaCoordinates.GetValueOrDefault(captured) ?? coordinates;
                    // 一个公共 Shape 可能展开成多条原生笔画；Erase 块也可能截断前序笔画，按回放后的创建组填写。
                    if (!captured.PendingMediaOnly)
                    {
                        var strokeOwners = new Dictionary<Stroke, int>();
                        for (int group = 0; group < decoded.History.Length; group++)
                        {
                            var h = decoded.History[group];
                            if (h.CommitType == TimeMachineHistoryType.Clear && h.StrokeHasBeenCleared)
                            {
                                if (h.CurrentStroke != null)
                                    foreach (Stroke removed in h.CurrentStroke)
                                        strokeOwners.Remove(removed);
                                if (h.ReplacedStroke != null)
                                    foreach (Stroke added in h.ReplacedStroke)
                                        strokeOwners[added] = group;
                            }
                            else if (h.CurrentStroke != null)
                            {
                                foreach (Stroke s in h.CurrentStroke)
                                    strokeOwners[s] = group;
                            }
                        }
                        if (decoded.FinalStrokes != null)
                        {
                            foreach (Stroke s in decoded.FinalStrokes)
                                page.StrokeOwners.Add(strokeOwners.TryGetValue(s, out int owner) ? owner : -1);
                        }
                    }
                    foreach (var item in decoded.Items)
                    {
                        if (item.Block is UInkMedia original)
                        {
                            var media = original.CopyForSave();
                            media.Path = ArchiveImported(media, cache);
                            if (media.Path == null) { Drop("EXTRA-11"); continue; }
                            // 离页也要把原视口烘焙入矩阵，局部框和资源 crop 保持原单位。
                            media.Transform = coordinates.MediaMatrixFromDip(imported.MapMediaMatrix(original.Transform), imported);
                            page.Media.Add(media);
                            page.MediaOwners.Add(item.Group);
                        }
                    }
                }

                foreach (var element in captured.Elements)
                {
                    if (element.LayoutDegraded) Note("mediaLayoutTransform");
                    var pending = element.PendingMedia;
                    if (pending == null && element.Info.SourcePath == null && element.Bitmap == null)
                    {
                        Drop("EXTRA-11");
                        continue;
                    }
                    string mime = pending?.MimeType ?? (element.Info.SourcePath == null ? "image/png" :
                        UInkExtraArchive.MimeForPath(element.Info.SourcePath));
                    var media = UInkMediaMapper.Capture(element, coordinates, mime);
                    if (media == null) { Note("MEDIA-13"); continue; }

                    if (pending != null)
                    {
                        var layout = media;
                        media = pending.CopyForSave();
                        media.Width = pending.Width.HasValue ? layout.Width : null;
                        media.Height = pending.Height.HasValue ? layout.Height : null;
                        media.Transform = layout.Transform;
                        media.Opacity = layout.Opacity;
                        if (element.VideoPreview.HasValue) media.Extra = layout.Extra;
                        media.Path = ArchiveImported(media, cache);
                    }
                    else
                    {
                        media.Path = element.Info.SourcePath == null ? null :
                            resources.Add(element.Info.SourcePath, element.Bitmap, mime, element.BitmapStamp);
                        if (media.Path == null && element.Bitmap != null)
                        {
                            // EXTRA-10：用已冻结的画布位图；原生布局的可见区域在写端打包。
                            media.MimeType = "image/png";
                            var bitmap = element.BitmapRegion is Rect region
                                ? UInkMediaMapper.BakeBitmapRegion(element.Bitmap, region) : element.Bitmap;
                            media.Path = resources.Add(null, bitmap, media.MimeType);
                        }
                    }
                    if (media.Path == null) { Drop("EXTRA-11"); continue; }
                    page.Media.Add(media);
                    page.MediaOwners.Add(element.Owner);
                }
            }

            var doc = UInkIccMapper.BuildDocument(UInkIccMapper.NewFileGuid(), Devices, new[] { Workspace },
                output, (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DpiX, DpiY, Note);
            foreach (var entry in notes)
                Helpers.LogHelper.WriteLogToFile($"UInk {entry.Key}: {entry.Value}", Helpers.LogHelper.LogType.Warning);
            return doc;
        }
    }
}
