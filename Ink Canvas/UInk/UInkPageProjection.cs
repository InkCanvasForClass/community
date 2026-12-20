using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Ink;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    internal delegate Stroke UInkBlockConverter(IUInkContentBlock block, UInkCoordinateMap map,
        Action<string> note, out StrokeCollection parts);
    internal delegate Stroke UInkPageConverter(IUInkContentBlock block, out StrokeCollection parts);

    public sealed class UInkPageProjection
    {
        public UInkWorkspace Workspace { get; private set; }
        public readonly List<UInkPageData> Pages = new();
        public readonly List<UInkPageData> RetainedPages = new();
        public readonly List<(string Guid, int WorkspaceType, int PageCount)> UndisplayedWorkspaces = new();
        public int CurrentPageDisplayIndex { get; private set; }
        public UInkReadResult ReadResult { get; private set; }
        public bool RequiresSaveAs => ReadResult.RequiresSaveAs;

        internal void ReleasePages()
        {
            Pages.Clear();
            RetainedPages.Clear();
        }

        private sealed class WorkspacePages
        {
            internal readonly UInkWorkspace Workspace;
            internal readonly Dictionary<string, List<(int Device, UInkCanvasRecord Record)>> Pages = new();
            internal readonly int FirstReference;
            internal WorkspacePages(UInkWorkspace workspace, int firstReference)
            {
                Workspace = workspace;
                FirstReference = firstReference;
            }
        }

        internal static UInkPageProjection Build(UInkReadResult read, double dpiX, double dpiY,
            Func<int, int?> resolveSlide, UInkBlockConverter convert,
            Action<UInkCanvasRecord> decode = null, int whiteboardLimit = int.MaxValue, bool preserveUnbound = false)
        {
            decode ??= UInkReader.MaterializeContent;
            var projection = new UInkPageProjection { ReadResult = read };
            var ext = read.Document.HeaderExtension;
            var workspaces = new List<WorkspacePages>();
            var byId = new Dictionary<string, WorkspacePages>();
            void Register(string key, UInkWorkspace workspace, int firstReference = -1)
            {
                var entry = new WorkspacePages(workspace, firstReference);
                byId.Add(key, entry);
                workspaces.Add(entry);
            }
            if (ext?.Workspaces != null)
                foreach (var ws in ext.Workspaces) Register(ws.Guid, ws);
            if (ext?.WorkspacesDeclared != true) Register("", new UInkWorkspace());

            var devices = new Dictionary<string, int>();
            if (ext?.Devices != null)
                foreach (var device in ext.Devices) devices.Add(device.Guid, devices.Count);
            if (ext?.DevicesDeclared != true) devices.Add("", 0);
            int registeredDeviceCount = devices.Count;

            foreach (var rec in read.Document.Canvases)
            {
                var c = rec.Canvas;
                // FILE-23/24：临时项用替代前的首次引用排序；缺失引用沿用该 Canvas 的身份。
                string Key(string id, bool declared) => !declared ? "" : id.Length > 0 ? id : "#" + rec.StreamOrdinal;
                var wsKey = Key(c.WorkspaceGuid, ext?.WorkspacesDeclared == true);
                if (!byId.TryGetValue(wsKey, out var entry))
                {
                    Register(wsKey, new UInkWorkspace { Guid = c.WorkspaceGuid, WorkspaceType = (int)UInkWorkspaceType.Whiteboard },
                        read.FirstWorkspaceReference.GetValueOrDefault(wsKey, rec.StreamOrdinal));
                    entry = byId[wsKey];
                    read.Note("FILE-23");
                }
                var deviceKey = Key(c.DeviceGuid, ext?.DevicesDeclared == true);
                if (!devices.TryGetValue(deviceKey, out int rank))
                {
                    rank = registeredDeviceCount + read.FirstDeviceReference.GetValueOrDefault(deviceKey, rec.StreamOrdinal);
                    devices.Add(deviceKey, rank);
                    read.Note("FILE-23");
                }
                if (!entry.Pages.TryGetValue(c.PageGuid, out var layers))
                    entry.Pages.Add(c.PageGuid, layers = new());
                layers.Add((rank, rec));
            }

            // 注册项同为 -1，稳定排序保留其注册顺序。
            workspaces = workspaces.OrderBy(w => w.FirstReference).ToList();
            // ICC 选择注册顺序中首个有页面的根 Workspace；其余仅保留索引，不解码内容。
            var selected = workspaces.Find(w => w.Pages.Count != 0 && string.IsNullOrEmpty(w.Workspace.ParentWorkspaceGuid));
            foreach (var entry in workspaces)
                if (entry != selected)
                {
                    projection.UndisplayedWorkspaces.Add((entry.Workspace.Guid, entry.Workspace.WorkspaceType, entry.Pages.Count));
                    read.Note("undisplayedWorkspace");
                }
            if (selected == null)
            {
                foreach (var rec in read.Document.Canvases) UInkReader.DiscardRecord(rec);
                return projection;
            }
            projection.Workspace = selected.Workspace;
            var reachableRecords = new HashSet<UInkCanvasRecord>();
            if (dpiX != dpiY) read.Note("nonUniformDpi");
            foreach (var candidates in selected.Pages.Values)
            {
                // FILE-9 / CANVAS-8：先按页选设备，再叠加该设备的图层。布局只从第 0 层取得。
                int device = candidates.Min(x => x.Device);
                var layers = candidates.Where(x => x.Device == device).Select(x => x.Record)
                    .OrderBy(r => r.Canvas.LayerIndex).ToArray();
                if (layers.Length < candidates.Count) read.Note("undisplayedDevice");
                foreach (var layer in layers) reachableRecords.Add(layer);
                var c = layers[0].Canvas;
                var page = new UInkPageData { Canvas = c, ReadResult = read, LastPosition = layers.Max(r => r.StreamOrdinal) };
                page.HasIndexedContent = layers.Any(r => r.Blocks.Count > 0 || r.ContentEnd > r.ContentStart);
                page.HasIndexedMedia = layers.Any(r =>
                    r.Blocks.OfType<UInkMedia>().Any() ||
                    r.Frames?.Any(frame => frame.Type == (int)UInkBlockType.Media) == true);
                var map = new UInkCoordinateMap(dpiX, dpiY, c.LayerIndex == 0 ? c.Viewport : null);
                bool ppt = projection.Workspace.WorkspaceType == (int)UInkWorkspaceType.Presentation;
                if (ppt && page.PageKind == 0)
                {
                    if (page.Binding == 1)
                    {
                        if (c.PageIndex < int.MaxValue) page.SlideIndex = (int)c.PageIndex + 1;
                    }
                    else if (page.SlideId.HasValue)
                        page.SlideIndex = resolveSlide?.Invoke(page.SlideId.Value);
                    page.IsUnbound = !(page.SlideIndex > 0);
                    if (page.IsUnbound) read.Note("CANVAS-14", !preserveUnbound);
                }
                page.Materialize = target =>
                {
                    // 每文档共享 P1 的预算和诊断。只在成功后发布整页，调用者可安全重试。
                    lock (read)
                    {
                        var data = new UInkPageData();
                        var final = new UInkStrokeCollection();
                        var history = new List<TimeMachineHistory>();
                        Action<string> note = rule => read.Note(rule);
                        Stroke ToStroke(IUInkContentBlock block, out StrokeCollection parts)
                        {
                            if (block is UInkContentBlock { StreamOffset: int offset }) read.Offset = offset;
                            return convert(block, map, note, out parts);
                        }
                        foreach (var record in layers)
                        {
                            decode(record);
                            UInkUndoAdapter.AppendCanvas(record, data, final, history, ToStroke, note,
                                map, (offset, rule) => { read.Offset = offset; read.Note(rule); });
                        }
                        bool sawInk = false;
                        foreach (var item in data.Items)
                        {
                            if (item.Stroke != null) sawInk = true;
                            else if (sawInk && item.Block is UInkMedia)
                            {
                                target.HasLayerOrderFallback = true;
                                note("FILE-14");
                                break;
                            }
                        }
                        target.FinalStrokes = final;
                        target.History = history.ToArray();
                        target.Items = data.Items;
                        target.Shapes = data.Shapes;
                        target.Media = data.Media;
                    }
                    // PPT pages can be replayed again when preserved/off-screen capture runs;
                    // whiteboard pages are captured from live strokes/history after installation.
                    if (ReferenceEquals(target, page) && !ppt)
                    {
                        lock (read)
                        {
                            // 页面已转换为 WPF 笔画；原始块只在首次物化时需要。继续挂在
                            // UInkSession 的文档模型上会让清除页面后仍保留数百 MB 点数组。
                            foreach (var record in layers)
                            {
                                record.Blocks.Clear();
                                record.Frames = null;
                            }
                        }
                        page.DiscardSource = null;
                    }
                };
                page.DiscardSource = () =>
                {
                    foreach (var record in layers) UInkReader.DiscardRecord(record);
                };
                if (ppt) page.ReplayPptPage = page.Materialize;
                (c.PageState == 1 ? projection.RetainedPages : projection.Pages).Add(page);
            }

            foreach (var list in new[] { projection.Pages, projection.RetainedPages })
            {
                list.Sort((a, b) =>
                {
                    int order = a.Canvas.PageIndex.CompareTo(b.Canvas.PageIndex);
                    return order != 0 ? order : a.LastPosition.CompareTo(b.LastPosition);
                });
                for (int i = 0; i < list.Count; i++) list[i].DisplayIndex = i;
            }
            uint? current = projection.Workspace.CurrentPageIndex;
            if (current.HasValue && current.Value < projection.Pages.Count)
                projection.CurrentPageDisplayIndex = (int)current.Value;
            else read.Note("HEXT-10", false);
            if (projection.Workspace.WorkspaceType == (int)UInkWorkspaceType.Whiteboard &&
                projection.CurrentPageDisplayIndex >= whiteboardLimit) projection.CurrentPageDisplayIndex = 0;
            foreach (var rec in read.Document.Canvases)
                if (!reachableRecords.Contains(rec)) UInkReader.DiscardRecord(rec);
            if (projection.Pages.Count > 0) projection.Pages[projection.CurrentPageDisplayIndex].EnsureMaterialized();
            return projection;
        }
    }
}
