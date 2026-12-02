using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Ink;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    /// <summary>一个页面的映射结果（加载方向）：Canvas + 最终墨迹 + 撤回链 + 媒体 + Shape。</summary>
    public sealed class UInkPageData
    {
        public UInkCanvas Canvas;
        public int Binding => Canvas.LayerIndex == 0 ? Canvas.Binding ?? 0 : 0;
        public int? SlideId => Canvas.LayerIndex == 0 ? Canvas.SlideId : null;
        public int PageKind => Canvas.LayerIndex == 0 ? Canvas.PageKind ?? 0 : 0;
        public int DisplayIndex { get; internal set; }
        public int? SlideIndex { get; internal set; }
        public bool IsUnbound { get; internal set; }
        internal UInkReadResult ReadResult;
        internal int LastPosition;
        internal bool HasIndexedContent, HasLayerOrderFallback;
        internal string[] MediaFiles;
        internal Action<UInkPageData> Materialize;
        internal Action<UInkPageData> ReplayPptPage;
        internal List<(IUInkContentBlock Block, Stroke Stroke, int Group)> Items = new();
        public bool IsMaterialized => Materialize == null;

        public void EnsureMaterialized()
        {
            lock (this)
            {
                Materialize?.Invoke(this);
                Materialize = null;
            }
        }

        public StrokeCollection FinalStrokes;
        public TimeMachineHistory[] History;
        public List<UInkMedia> Media = new List<UInkMedia>();
        public List<UInkShape> Shapes = new List<UInkShape>();
    }

    /// <summary>保存方向的一页输入：Canvas 元数据 + 该页墨迹 + 该页媒体。</summary>
    public sealed class UInkPageInput
    {
        public UInkCanvas Canvas;
        public StrokeCollection Strokes;
        public List<UInkMedia> Media = new List<UInkMedia>();
        internal readonly List<UInkCapturedElement> Elements = new();
        internal Action<UInkPageData> DecodePending;
        internal bool PendingMediaOnly;
        internal Dictionary<Stroke, System.Windows.Media.Geometry> GlyphFallbacks;
        internal readonly List<int> StrokeOwners = new();
        internal readonly List<int> MediaOwners = new();
    }

    /// <summary>
    /// ICC 运行态 ⇄ UInkDocument 的结构映射（屏幕→Display Device、模式→Workspace、页/PPT 幻灯片→Canvas、viewport）。
    /// 设备/工作区/页 GUID 规则见规范：pageGuid 全程唯一；(workspaceKey, deviceKey, pageGuid, layerIndex) 是 Canvas 唯一键。
    /// 写侧按可见对象的创建操作分组，区间交错时维持画布顺序。
    /// </summary>
    public static class UInkIccMapper
    {
        // ==================== 保存方向 ====================

        /// <summary>把系统屏幕映射为 Display Device 列表（逻辑像素，支持负原点/多显示器）。</summary>
        public static List<UInkDevice> BuildDisplayDevices()
        {
            var devices = new List<UInkDevice>();
            foreach (Screen screen in Screen.AllScreens)
            {
                var bounds = screen.Bounds;
                devices.Add(new UInkDevice
                {
                    Guid = Guid.NewGuid().ToString(),
                    DeviceType = (int)UInkDeviceType.Display,
                    Name = screen.DeviceName,
                    DisplayX = bounds.X,
                    DisplayY = bounds.Y,
                    DisplayWidth = (uint)bounds.Width,
                    DisplayHeight = (uint)bounds.Height,
                });
            }
            return devices;
        }

        /// <summary>把一个 Workspace 注册项加入列表（同 GUID 去重）。</summary>
        public static UInkWorkspace EnsureWorkspace(List<UInkWorkspace> workspaces, UInkWorkspace ws)
        {
            var exist = workspaces.FirstOrDefault(x => x.Guid == ws.Guid);
            if (exist != null) return exist;
            workspaces.Add(ws);
            return ws;
        }

        /// <summary>构建一个 Canvas（用于写侧）。workspaceGuid/deviceGuid 为空时省略（隐式单例）。</summary>
        public static UInkCanvas BuildCanvas(string workspaceGuid, string deviceGuid,
            string pageGuid, uint pageIndex, uint pageNumber, int? slideId, UInkViewport viewport)
        {
            return new UInkCanvas
            {
                WorkspaceGuid = workspaceGuid ?? "",
                DeviceGuid = deviceGuid ?? "",
                PageGuid = pageGuid,
                PageIndex = pageIndex,
                PageNumber = pageNumber,
                LayerIndex = 0,
                LayerNumber = 0,
                SlideId = slideId,
                Viewport = viewport,
            };
        }

        internal static UInkCanvas BuildPptCanvas(string workspaceGuid, string deviceGuid, string pageGuid,
            uint pageIndex, int? slideId)
        {
            var canvas = BuildCanvas(workspaceGuid, deviceGuid, pageGuid, pageIndex, pageIndex + 1,
                slideId > 0 ? slideId : null, null);
            // CANVAS-13：没有可靠 SlideID 的自产普通页明确按页码绑定。
            canvas.Binding = canvas.SlideId.HasValue ? 0 : 1;
            return canvas;
        }

        /// <summary>默认 viewport：ICC 无持久画布变换时用恒等 {0,0,1}。</summary>
        public static UInkViewport IdentityViewport() => new UInkViewport { X = 0f, Y = 0f, Scale = 1f };

        /// <summary>汇总为 UInkDocument：写 Header/HeaderExtension、逐页写 Canvas+内容块、重算 Header 统计。</summary>
        public static UInkDocument BuildDocument(string headerGuid,
            IReadOnlyList<UInkDevice> devices, IReadOnlyList<UInkWorkspace> workspaces,
            IReadOnlyList<UInkPageInput> pages, ulong nowUnixSeconds,
            double dpiScaleX = 1, double dpiScaleY = 1, Action<string> note = null)
        {
            var doc = new UInkDocument { Header = new UInkHeader { Guid = headerGuid, Time = nowUnixSeconds } };
            if ((devices != null && devices.Count > 0) || (workspaces != null && workspaces.Count > 0))
            {
                doc.HeaderExtension = new UInkHeaderExtension
                {
                    Devices = devices?.ToList(),
                    Workspaces = workspaces?.ToList(),
                };
            }

            var map = new UInkCoordinateMap(dpiScaleX, dpiScaleY);
            if (dpiScaleX != dpiScaleY) note?.Invoke("nonUniformDpi");
            foreach (var page in pages)
            {
                var record = new UInkCanvasRecord { Canvas = page.Canvas };
                var owners = new List<int>();
                void Append(IUInkContentBlock block, List<int> groups, int index)
                {
                    block.ContentId = (uint)record.Blocks.Count;
                    int owner = index < groups.Count ? groups[index] : -1;
                    // 无历史对象各占一组；负数与历史序号不相交。
                    owners.Add(owner >= 0 ? owner : -1 - owners.Count);
                    record.Blocks.Add(block);
                }

                // FILE-14 / Q3：ICC 的媒体位于墨迹下方。
                if (page.Media != null)
                    for (int i = 0; i < page.Media.Count; i++)
                        Append(page.Media[i], page.MediaOwners, i);
                int objectStart = -1, expected = 0;
                string objectId = null;
                ulong revision = 1;
                bool edited = false;
                HashSet<string> usedIds = null;
                if (page.Strokes != null)
                    for (int i = 0; i < page.Strokes.Count; i++)
                    {
                        try
                        {
                        var geometry = (page.Strokes[i] as FilledGlyphStroke)?.GlyphGeometry;
                        if (geometry == null && page.GlyphFallbacks != null)
                            page.GlyphFallbacks.TryGetValue(page.Strokes[i], out geometry);
                        if (IccShapeDescriptor.TryExport(page.Strokes, i, map, out var descriptor, out var shape, geometry))
                        {
                            Append(shape, page.StrokeOwners, i);
                            // SHAPE-11/14：直到末件通过校验才发布对象层。缺件时有效部件各自独立。
                            if (descriptor.Part == 0 && descriptor.Count > 0 && descriptor.ObjectId != null)
                            {
                                objectStart = record.Blocks.Count - 1;
                                expected = descriptor.Count;
                                objectId = descriptor.ObjectId;
                                revision = descriptor.Revision;
                                edited = false;
                            }
                            if (objectStart >= 0 && descriptor.Part == record.Blocks.Count - 1 - objectStart &&
                                (descriptor.Count == expected || descriptor.Count == 0) && descriptor.ObjectId == objectId)
                            {
                                edited |= descriptor.Edited;
                                if (descriptor.Part + 1 == expected)
                                {
                                    usedIds ??= new HashSet<string>();
                                    if (!usedIds.Add(objectId))
                                    {
                                        objectId = Guid.NewGuid().ToString();
                                        usedIds.Add(objectId);
                                    }
                                    if (edited && revision < ulong.MaxValue) revision++;
                                    for (int j = 0; j < expected; j++)
                                    {
                                        var part = (UInkShape)record.Blocks[objectStart + j];
                                        part.Object = j == 0 ? new UInkShapeObject { Id = objectId, Revision = revision, PartCount = (uint)expected } :
                                            new UInkShapeObject { Ref = objectId, PartIndex = (uint)j };
                                        owners[objectStart + j] = owners[objectStart];
                                    }
                                    objectStart = -1;
                                }
                            }
                            else objectStart = -1;
                            i += descriptor.Members - 1;
                            continue;
                        }
                        objectStart = -1;
                        if (geometry != null)
                        {
                            note?.Invoke("glyphOutline");
                            // Convert the complete glyph outline before appending anything, so a bad
                            // segment cannot leave a partially exported glyph in the document.
                            var glyphInks = new List<UInkInk>();
                            foreach (var outline in IccShapeDescriptor.OutlineGlyph(geometry, page.Strokes[i].DrawingAttributes))
                            {
                                var glyphInk = UInkConversion.StrokeToInk(outline, map: map, note: note);
                                if (glyphInk != null) glyphInks.Add(glyphInk);
                            }
                            foreach (var glyphInk in glyphInks)
                                Append(glyphInk, page.StrokeOwners, i);
                            continue;
                        }
                        var ink = UInkConversion.StrokeToInk(page.Strokes[i], map: map, note: note);
                        if (ink != null) Append(ink, page.StrokeOwners, i);
                        }
                        catch (Exception ex) when (ex is InvalidOperationException ||
                            ex is ArgumentException || ex is ArithmeticException)
                        {
                            // A malformed/out-of-range stroke must not abort the complete document snapshot.
                            // Keep the original WPF stroke untouched and continue with the remaining content.
                            note?.Invoke($"strokeSkipped:{i}:{ex.GetType().Name}");
                        }
                    }

                // INK-3：交错的插入组必须合并。区间内遇到另一组则延长到其末端。
                var last = new Dictionary<int, int>();
                for (int i = 0; i < owners.Count; i++) last[owners[i]] = i;
                int end = -1;
                uint undo = 0;
                for (int i = 0; i < owners.Count; i++)
                {
                    if (i > end && i > 0) undo++;
                    end = Math.Max(end, last[owners[i]]);
                    record.Blocks[i].UndoId = undo;
                }
                doc.Canvases.Add(record);
            }

            var (deviceNum, workspaceNum, pageNum) = UInkWriter.ComputeStats(doc);
            doc.Header.DeviceNum = deviceNum;
            doc.Header.WorkspaceNum = workspaceNum;
            doc.Header.PageNum = pageNum;
            return doc;
        }

        // ==================== 加载方向 ====================

        public static UInkPageProjection BuildPageIndex(UInkReadResult read, double dpiScaleX, double dpiScaleY,
            Func<int, int?> resolveSlide = null)
        {
            return UInkPageProjection.Build(read, dpiScaleX, dpiScaleY, resolveSlide, UInkConversion.BlockToStroke);
        }

        /// <summary>每次完整保存生成新的快照 UUID（Header.guid）。</summary>
        public static string NewFileGuid() => Guid.NewGuid().ToString();
    }
}
