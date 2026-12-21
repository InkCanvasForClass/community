using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// UInk 规范集成（保存/打开）。保存走两阶段提交（先 .uink.extra 后主文件）；
    /// 打开按 Workspace 类型恢复到对应模式（PPT/白板/屏幕批注），媒体资源经预算检查解压并拷贝到持久缓存目录。
    /// </summary>
    public partial class MainWindow
    {
        // ==================== 保存 ====================

        private sealed class UInkBoardSlot
        {
            internal string Guid = System.Guid.NewGuid().ToString();
            internal bool Imported;
            internal UInkBackground Background;
            internal UInkPageData Pending;
            internal UInkCoordinateMap MediaCoordinates;
            internal TimeMachineHistory[] SavedHistory;
        }

        private readonly UInkBoardSlot[] _uinkBoard = new UInkBoardSlot[101];
        private readonly string[] _uinkWorkspaceIds = new string[3];
        internal sealed class UInkSession
        {
            private readonly string sourcePath;
            internal readonly UInkPageProjection Projection;

            internal UInkSession(string path = null, UInkPageProjection projection = null)
            {
                sourcePath = path == null ? null : UInkSaveService.NormalizeTarget(path);
                Projection = projection;
            }

            internal string Save(UInkCaptureContext context, string target, bool timed, UInkShowArchive archive = null, Action<string> committed = null) =>
                context.Save(target, timed, sourcePath, archive, committed);
        }

        private readonly UInkSession[] _uinkSessions = new UInkSession[3];
        private UInkShowArchive _showArchive;
        private string _uinkPptPath, _uinkPptName;
        private readonly UInkSaveQueue _uinkSaves = new();
        private UInkMediaRestoreCache _boardResources, _preservedPptResources;
        private readonly Dictionary<PptPageKey, UInkMediaRestoreCache> _pptPageResources = new();
        private readonly Dictionary<PptPageKey, string> _pptPageGuids = new();
        private readonly Dictionary<PptPageKey, UInkPageData> _pendingPptMedia = new();
        private readonly Dictionary<UInkPageData, string> _preservedPptGuids = new();
        private readonly List<UInkPageData> _preservedPptPages = new();
        private readonly Dictionary<FrameworkElement, PptPageKey> _quickPanelOwners = new();
        private readonly Dictionary<PptPageKey, List<FrameworkElement>> _pptElements = new();

        private void RememberQuickPanelOwners()
        {
            if (PPTQuickPanel == null) return;
            foreach (var element in _quickPanelOwners.Keys.Where(e => !PPTQuickPanel.SlideImageOwners.ContainsKey(e)).ToArray())
                _quickPanelOwners.Remove(element);
            foreach (var pair in PPTQuickPanel.SlideImageOwners)
                _quickPanelOwners.TryAdd(pair.Key, pair.Value == _currentSlideShowPosition ? _canvasSlide :
                    _observedShowKeys.GetValueOrDefault(pair.Value, PptPageKey.At(pair.Value, null)));
        }

        // Quick Panel 的离页元素仍在画布上；导入后离页的元素则由放映存储单独持有。
        internal static Dictionary<PptPageKey, List<UIElement>> CollectPptElements(IEnumerable<UIElement> children,
            IReadOnlyDictionary<FrameworkElement, PptPageKey> owners,
            Dictionary<PptPageKey, List<FrameworkElement>> detached, PptPageKey current)
        {
            var result = new Dictionary<PptPageKey, List<UIElement>>();
            List<UIElement> For(PptPageKey key)
            {
                if (!result.TryGetValue(key, out var items)) result[key] = items = new();
                return items;
            }
            foreach (var child in children)
                For(child is FrameworkElement fe && owners.TryGetValue(fe, out var key) ? key : current).Add(child);
            foreach (var pair in detached)
                if (pair.Key != current) For(pair.Key).AddRange(pair.Value);
            return result;
        }

        private void LeavePptUInkMedia(PptPageKey key)
        {
            if (!_pptElements.TryGetValue(key, out var elements)) return;
            var attached = inkCanvas.Children.Cast<UIElement>().ToHashSet();
            elements.RemoveAll(e => !attached.Contains(e));
            foreach (var element in elements) inkCanvas.Children.Remove(element);
        }

        private void EnterPptUInkMedia(PptPageKey key)
        {
            if (_pendingPptMedia.Remove(key, out var page))
            {
                _ = RestoreUInkMediaForPage(page, _pptPageResources.GetValueOrDefault(key), null);
                TrackPptElements(key, page);
            }
            else if (_pptElements.TryGetValue(key, out var elements))
                foreach (var element in elements) inkCanvas.Children.Add(element);
        }

        private void TrackPptElements(PptPageKey key, UInkPageData page)
        {
            _pptElements[key] = page.History.OfType<UInkGroupHistory>().SelectMany(g => g.Elements)
                .OfType<FrameworkElement>().ToList();
        }

        private void ResetPptUInkPages()
        {
            foreach (var elements in _pptElements.Values)
                foreach (var element in elements)
                {
                    if (element is CanvasMediaControl control) control.Shutdown();
                    inkCanvas.Children.Remove(element);
                }
            _pptElements.Clear();
            _pendingPptMedia.Clear();
            _preservedPptPages.Clear();
            _preservedPptGuids.Clear();
            _pptPageGuids.Clear();
            _uinkWorkspaceIds[(int)UInkWorkspaceType.Presentation] = null;
            _quickPanelOwners.Clear();
            foreach (var lease in _pptPageResources.Values) lease.Dispose();
            _pptPageResources.Clear();
            _preservedPptResources?.Dispose();
            _preservedPptResources = null;
        }

        private UInkWorkspaceType ActiveUInkWorkspace => currentMode != 0 ? UInkWorkspaceType.Whiteboard :
            IsInPPTPresentationMode && _pptManager?.IsConnected == true ? UInkWorkspaceType.Presentation : UInkWorkspaceType.ScreenAnnotation;

        private UInkSession CurrentUInkSession(UInkSession opened = null, UInkWorkspaceType? workspace = null)
        {
            var type = workspace ?? ActiveUInkWorkspace;
            if (type == UInkWorkspaceType.Presentation)
            {
                string path = workspace.HasValue ? _presentationFullNameSnapshot :
                    _pptManager is PPTAgentLinkManager agent ? agent.CurrentState.PresentationFullName : _pptManager.GetPresentationPath();
                string name = workspace.HasValue ? _presentationNameSnapshot : _pptManager.GetPresentationName();
                // 有些宿主只在开始放映时给出完整路径；同场且名称仍吻合时可沿用。
                if (!workspace.HasValue && string.IsNullOrWhiteSpace(path) && _canvasSlide != default &&
                    !string.IsNullOrWhiteSpace(name) && string.Equals(name, _presentationNameSnapshot, StringComparison.OrdinalIgnoreCase))
                    path = _presentationFullNameSnapshot;
                if (!string.Equals(path, _uinkPptPath, StringComparison.OrdinalIgnoreCase) || name != _uinkPptName)
                {
                    _uinkPptPath = path;
                    _uinkPptName = name;
                    _uinkSessions[(int)type] = null;
                }
            }
            if (opened != null) _uinkSessions[(int)type] = opened;
            return _uinkSessions[(int)type] ??= new UInkSession();
        }

        internal async Task SaveCurrentStateToUInk(string path, bool newNotice, bool timed = false, bool upload = true,
            int? pptArchiveSlideCount = null)
        {
            try
            {
                bool archiving = pptArchiveSlideCount.HasValue;
                var session = CurrentUInkSession(workspace: archiving ? UInkWorkspaceType.Presentation : null);
                // 放映结束可能早于恢复续体，入队时固定状态，不借用下一场的权限。
                var archive = archiving ? (_showArchive == null || _showArchive.State == UInkShowArchive.RestoreState.Pending ||
                    !ReferenceEquals(_showArchive.Projection, session.Projection)
                    ? new UInkShowArchive() : _showArchive) : null;
                path = Path.GetFullPath(path);
                var context = pptArchiveSlideCount.HasValue ? CaptureUInkWorkspace(pptArchiveSlideCount) : CaptureUInk();
                string actual = null;
                // Agent 宿主可能只报告同名演示，无法确认文档身份时保留每次定时请求。
                bool show = !archiving && ActiveUInkWorkspace == UInkWorkspaceType.Presentation;
                bool coalesce = timed && (!show || (!string.IsNullOrWhiteSpace(_uinkPptPath) && Path.IsPathFullyQualified(_uinkPptPath)));
                object document = show ? (session, _showGeneration) : session;
                await _uinkSaves.Enqueue(document, path, coalesce, () =>
                {
                    try { actual = session.Save(context, path, timed, archive, upload ? UploadHelper.QueueUInkSnapshot : null); }
                    catch (Exception ex)
                    {
                        // Dispatcher 可能正在退出，失败结果在后台落日志。
                        LogHelper.WriteLogToFile($"UInk 保存失败 | {ex}", LogHelper.LogType.Error);
                        throw;
                    }
                }, context.ReleaseResources);
                if (actual != null)
                    LogHelper.WriteLogToFile($"[UInk] 保存完成: {actual}, {context.Pages.Count} 页", LogHelper.LogType.Info);
                int byPosition = context.Workspace.WorkspaceType == (int)UInkWorkspaceType.Presentation
                    ? context.Pages.Count(page => page.Canvas.Binding == 1 && page.Canvas.PageKind != 1 && page.Canvas.PageState != 1) : 0;
                if (actual != null && (byPosition > 0 || newNotice || (!timed && context.DroppedMediaCount != 0) ||
                    !string.Equals(actual, path, StringComparison.OrdinalIgnoreCase)))
                {
                    string message = string.Format(archiving && !string.Equals(actual, path, StringComparison.OrdinalIgnoreCase)
                        ? UInkText("PptArchiveCopy") : MainWindowStrings.Main_Strokes_SaveUInkSuccess, actual);
                    if (context.DroppedMediaCount != 0)
                        message += Environment.NewLine + string.Format(UInkText("MediaDropped"), context.DroppedMediaCount);
                    if (byPosition > 0) message += Environment.NewLine + string.Format(UInkText("PptByPosition"), byPosition);
                    ShowNotification(message);
                }
            }
            catch (Exception ex) { ReportUInkSaveFailure(ex); }
        }

        private void ReportUInkSaveFailure(Exception ex)
        {
            ShowNotification(MainWindowStrings.Main_Strokes_SaveUInkFailed);
            LogHelper.WriteLogToFile($"UInk 保存失败 | {ex}", LogHelper.LogType.Error);
        }

        internal bool HasSavableDocumentContent()
        {
            bool HasInk(IEnumerable<Stroke> strokes) => strokes != null &&
                strokes.Any(s => !s.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid));
            if (HasInk(inkCanvas.Strokes) || inkCanvas.Children.Cast<UIElement>().Any(IsSavableUInkElement)) return true;
            if (currentMode != 0)
            {
                for (int i = 1; i <= WhiteboardTotalCount; i++)
                {
                    if (i == CurrentWhiteboardIndex) continue;
                    var pending = GetUInkSlot(i)?.Pending;
                    // 索引页只作候选；后台解码后再次判空，不能为了定时器提前展开整本白板。
                    if (pending != null)
                    {
                        if (pending.HasIndexedContent) return true;
                        continue;
                    }
                    var history = new UInkHistorySnapshot(TimeMachineHistories[i]);
                    if (HasInk(history.Visible<Stroke>()) || history.Visible<UIElement>().Any(IsSavableUInkElement)) return true;
                }
            }
            else if (IsInPPTPresentationMode && _pptManager?.IsConnected == true)
            {
                if (_unclaimedArchivePages.Count > 0 || _preservedPptPages.Any(page => page.HasIndexedContent) || _pendingPptMedia.Count != 0 ||
                    _pptElements.Any(pair => pair.Key != _canvasSlide && pair.Value.Count != 0)) return true;
                foreach (var key in _memoryStreams.InkedKeys())
                    if (key != _canvasSlide && HasInk(PptSlideStorage.Decode(_memoryStreams.Read(key)))) return true;
            }
            return false;
        }

        private UInkCaptureContext CaptureUInk() => CaptureUInkWorkspace(null);

        private UInkCaptureContext CaptureUInkWorkspace(int? pptArchiveSlideCount)
        {
            EndBoardTouchpadGesture();
            if (_canvasGestureOwnsTouchInput) ResetCanvasGestureInput();
            EndBoardRoaming();
            bool board = currentMode != 0 && !pptArchiveSlideCount.HasValue;
            bool ppt = pptArchiveSlideCount.HasValue || (!board && IsInPPTPresentationMode && _pptManager?.IsConnected == true);
            // 结束放映时白板可能仍开启，放映画布已备份在历史槽 0。
            bool archiveFromBoard = pptArchiveSlideCount.HasValue && currentMode != 0;
            var liveHistory = archiveFromBoard ? TimeMachineHistories[0] : timeMachine.GetAppliedHistorySnapshot();
            var type = board ? UInkWorkspaceType.Whiteboard : ppt ? UInkWorkspaceType.Presentation : UInkWorkspaceType.ScreenAnnotation;
            int total = pptArchiveSlideCount ?? (board ? WhiteboardTotalCount : ppt ? Math.Max(1, _pptManager.SlidesCount) : 1);
            int current = board ? CurrentWhiteboardIndex : 1;
            Dictionary<PptPageKey, List<UIElement>> pptElements = null;
            if (ppt)
            {
                RememberQuickPanelOwners();
                if (!pptArchiveSlideCount.HasValue) ReadShowSlides();
                if (_showSlides.Count > 0) total = _showSlides.Count;
                current = _canvasSlide.SlideId is int id ? _showSlides.Resolve(id) ?? 0 : _canvasSlide.Position;
                var children = archiveFromBoard ? new UInkHistorySnapshot(liveHistory).Visible<UIElement>() :
                    inkCanvas.Children.Cast<UIElement>();
                pptElements = CollectPptElements(children, _quickPanelOwners, _pptElements, _canvasSlide);
            }
            var dpi = VisualTreeHelper.GetDpi(inkCanvas);
            string workspaceId = _uinkWorkspaceIds[(int)type] ??= Guid.NewGuid().ToString();
            var context = new UInkCaptureContext
            {
                Devices = UInkIccMapper.BuildDisplayDevices(), DpiX = dpi.DpiScaleX, DpiY = dpi.DpiScaleY,
                Workspace = new UInkWorkspace { Guid = workspaceId, WorkspaceType = (int)type,
                    HostId = ppt ? PptHostHint() : null,
                    Name = board ? "白板" : ppt ? "演示" : "屏幕批注", CurrentPageIndex = (uint)Math.Max(0, current - 1) }
            };
            string device = context.Devices.FirstOrDefault()?.Guid ?? "";
            var occupied = ppt ? _memoryStreams.InkedKeys().Concat(pptElements.Where(pair => pair.Value.Any(IsPersistentUInkElement))
                .Select(pair => pair.Key)).Concat(_pendingPptMedia.Keys) : null;
            if (ppt)
            {
                occupied = occupied.Concat(_unclaimedArchivePages.Select(i => PptPageKey.At(i, null)));
                if (archiveFromBoard || inkCanvas.Strokes.Count > 0) occupied = occupied.Append(_canvasSlide);
            }
            var pptKeys = ppt ? _showSlides.CaptureOrder(total, occupied, i => ExportSlideKey(_showSlides, i)) : null;
            for (int i = 1; i <= (ppt ? pptKeys.Count : total); i++)
            {
                var key = ppt ? pptKeys[i - 1] : default;
                bool livePage = ppt ? key == _canvasSlide : i == current;
                var slot = board ? GetUInkSlot(i) ?? (_uinkBoard[i] = new UInkBoardSlot { SavedHistory = TimeMachineHistories[i] }) : null;
                string guid;
                if (!ppt) guid = slot?.Guid ?? Guid.NewGuid().ToString();
                else if (!_pptPageGuids.TryGetValue(key, out guid))
                    _pptPageGuids[key] = guid = Guid.NewGuid().ToString();
                var page = new UInkPageInput
                {
                    Canvas = ppt ? PptSlideMap.CaptureCanvas(workspaceId, device, guid, key, i, total)
                        : UInkIccMapper.BuildCanvas(workspaceId, device, guid, (uint)(i - 1), (uint)i, null, null)
                };
                if (ppt)
                {
                    if (livePage) context.CurrentPptCanvas = page.Canvas;
                    // 不完整的 ID 表不能证明页已删除；被位置页挤出的有效 ID 也仍属正常页。
                    if (i > total && key.SlideId is int knownId && (!_confirmedSlides.Complete ||
                        _idsSinceConfirmedMap.Contains(knownId) || _confirmedSlides.Resolve(knownId) != null ||
                        _showSlides.Resolve(knownId) != null))
                        page.Canvas.PageState = null;
                }
                context.Pages.Add(page);
                if (ppt && !livePage && _pendingPptMedia.TryGetValue(key, out var pendingMedia))
                {
                    context.CapturePendingPage(page, pendingMedia,
                        UInkMediaMapper.PageCoordinates(pendingMedia.Canvas, dpi.DpiScaleX, dpi.DpiScaleY));
                    // 导入后从未显示的媒体和新插入的 Quick Panel 图片可以共存。
                    page.PendingMediaOnly = true;
                    CaptureUInkPage(page, null, PptSlideStorage.Decode(ReadExportInk(key)), pptElements.GetValueOrDefault(key));
                    continue;
                }
                if (board)
                {
                    var background = i == current ? CurrentUInkBackground(slot) : slot.Background ?? DefaultUInkBackground();
                    page.Canvas.Background = new UInkBackground { Pattern = background.Pattern, Color = new UInkColor
                    {
                        Fallback = background.Color.Fallback, Space = background.Color.Space,
                        Components = (float[])background.Color.Components?.Clone()
                    } };
                }
                if (i != current && slot?.Pending != null)
                {
                    context.CapturePendingPage(page, slot.Pending, slot.MediaCoordinates ??
                        UInkMediaMapper.PageCoordinates(slot.Pending.Canvas, dpi.DpiScaleX, dpi.DpiScaleY));
                    continue;
                }

                var live = livePage && !archiveFromBoard ? inkCanvas.Strokes :
                    livePage && liveHistory != null ? null : ppt ? PptSlideStorage.Decode(ReadExportInk(key)) : null;
                CaptureUInkPage(page, livePage ? liveHistory : board ? TimeMachineHistories[i] : null,
                    live, ppt ? (IEnumerable<UIElement>)pptElements.GetValueOrDefault(key) ?? Array.Empty<UIElement>() :
                    livePage ? inkCanvas.Children.Cast<UIElement>() : null);
            }
            if (ppt)
            {
                var identities = context.Pages.Select(page => page.Canvas).ToList();
                foreach (var saved in _preservedPptPages)
                {
                    context.CapturePreservedPptPage(saved, device);
                    var canvas = context.Pages[^1].Canvas;
                    if (_preservedPptGuids.TryGetValue(saved, out var guid)) canvas.PageGuid = guid;
                    identities.Add(canvas);
                }
                for (int i = 0; i < pptKeys.Count; i++)
                    context.UsePageResources(context.Pages[i], _pptPageResources.GetValueOrDefault(pptKeys[i]));
                context.Resources = _preservedPptResources?.Retain();
                context.FinalizePptLayout();
                // CANVAS-1：发生冲突后分配的新身份在后续完整保存中继续使用。
                for (int i = 0; i < pptKeys.Count; i++) _pptPageGuids[pptKeys[i]] = identities[i].PageGuid;
                for (int i = 0; i < _preservedPptPages.Count; i++)
                    _preservedPptGuids[_preservedPptPages[i]] = identities[pptKeys.Count + i].PageGuid;
            }
            if (board) context.Resources = _boardResources?.Retain();
            return context;
        }

        internal static void CaptureUInkPage(UInkPageInput page, TimeMachineHistory[] entries, StrokeCollection live,
            IEnumerable<UIElement> liveElements)
        {
            var history = new UInkHistorySnapshot(entries);
            history.CaptureStrokes(page, live);
            foreach (var child in liveElements ?? history.Visible<UIElement>())
                if (IsPersistentUInkElement(child))
                    page.Elements.Add(CaptureUInkElement((FrameworkElement)child, history.Owner(child),
                        liveElements != null ? null : history.ElementTransforms.GetValueOrDefault(child)));
        }

        internal static StrokeCollection SnapshotWhiteboardPageStrokes(int pageIndex, int currentPageIndex,
            StrokeCollection live, TimeMachineHistory[] history)
        {
            var page = new UInkPageInput();
            CaptureUInkPage(page, history, pageIndex == currentPageIndex ? live : null, Array.Empty<UIElement>());
            return page.Strokes;
        }

        internal List<StrokeCollection> CollectLegacyWhiteboardStrokes()
        {
            var pages = new List<StrokeCollection>(WhiteboardTotalCount);
            for (int i = 1; i <= WhiteboardTotalCount; i++)
            {
                if (i == CurrentWhiteboardIndex) pages.Add(inkCanvas.Strokes.Clone());
                else if (GetUInkSlot(i)?.Pending is UInkPageData page)
                {
                    // 独立解码，不占用首次翻页的安装槽。
                    if (page.IsMaterialized) pages.Add(page.FinalStrokes.Clone());
                    else
                    {
                        var decoded = new UInkPageData();
                        page.Materialize(decoded);
                        pages.Add(decoded.FinalStrokes);
                    }
                }
                else pages.Add(new UInkHistorySnapshot(TimeMachineHistories[i]).CloneLegacyStrokes());
            }
            return pages;
        }

        private static bool IsPersistentUInkElement(UIElement child) =>
            child is PdfEmbeddedView or CanvasMediaControl or MediaElement or UInkMissingMedia ||
            child is Image img && !Equals(img.Tag, VideoPresenterLiveFrameTag);

        private static bool IsSavableUInkElement(UIElement child) => IsPersistentUInkElement(child) &&
            child is not UInkMissingMedia and not UInkBitmapImage { Source: null } and
                not ContentControl { Content: UInkMissingMedia };

        private static UInkCapturedElement CaptureUInkElement(FrameworkElement child, int owner, Transform editedTransform)
        {
            var info = new CanvasElementInfo
            {
                Width = double.IsNaN(child.Width) ? child.ActualWidth : child.Width,
                Height = double.IsNaN(child.Height) ? child.ActualHeight : child.Height,
                Left = InkCanvas.GetLeft(child), Top = InkCanvas.GetTop(child)
            };
            if (double.IsNaN(info.Left)) info.Left = 0;
            if (double.IsNaN(info.Top)) info.Top = 0;
            var captured = new UInkCapturedElement { Info = info, Owner = owner, Opacity = child.Opacity,
                Origin = child.RenderTransformOrigin, Transform = (editedTransform ?? child.RenderTransform)?.Value ?? Matrix.Identity };
            bool hasLayoutTransform = child.LayoutTransform != null && !child.LayoutTransform.Value.IsIdentity;
            bool bitmapLayout = child is Image { Source: BitmapSource } image &&
                (image.Stretch != Stretch.Fill || image.Clip != null);
            if (hasLayoutTransform || bitmapLayout)
            {
                // 布局变换和对齐都会改变视觉原点，已排列的元素直接记录到画布的仿射映射。
                if (editedTransform == null || editedTransform.Value == child.RenderTransform.Value)
                    captured.LayoutMatrix = CaptureUInkLayoutMatrix(child, bitmapLayout && !hasLayoutTransform);
                captured.LayoutDegraded = hasLayoutTransform && !captured.LayoutMatrix.HasValue;
            }

            if (child.Tag is UInkWaitingMedia waiting)
            {
                captured.PendingMedia = waiting.Media;
                captured.LocalUnits = waiting.Coordinates;
                if (child is CanvasMediaControl && waiting.Media.Width is float width && waiting.Media.Height is float height)
                {
                    var preview = waiting.Coordinates.MediaBoxToDip(width, height);
                    if (UInkMediaMapper.TryGetNativeVideoLayout(waiting.Media, preview, out _, out var inset))
                        captured.VideoPreview = new Rect(inset, preview);
                }
                return captured;
            }
            if (child is UInkMissingMedia or ContentControl { Content: UInkMissingMedia })
                return captured;

            if (child is Image img)
            {
                info.Type = "Image";
                captured.Stretch = img.Stretch;
                if (img is UInkBitmapImage mapped)
                {
                    info.SourcePath = mapped.SourcePath;
                    captured.BitmapStamp = mapped.SourceStamp;
                }
                else if (img.Source is BitmapImage { UriSource: { IsAbsoluteUri: true, IsFile: true } uri,
                    Rotation: Rotation.Rotate0 } file && file.SourceRect.IsEmpty &&
                    file.DecodePixelWidth == 0 && file.DecodePixelHeight == 0)
                    info.SourcePath = uri.LocalPath;
                if (img.Source is BitmapSource bitmap)
                {
                    captured.Bitmap = bitmap.IsFrozen ? bitmap : bitmap.CloneCurrentValue();
                    if (!captured.Bitmap.IsFrozen)
                    {
                        if (captured.Bitmap.CanFreeze) captured.Bitmap.Freeze();
                        else
                        {
                            captured.Bitmap = null;
                            info.SourcePath = null;
                        }
                    }
                    if (bitmapLayout) CaptureNativeBitmapLayout(img, bitmap, captured);
                }
            }
            else if (child is PdfEmbeddedView pdf)
            {
                info.Type = "Pdf";
                info.SourcePath = pdf.PdfPath;
                info.PdfCurrentPage = (int)pdf.CurrentPageIndex;
                info.PdfPageCount = (int)pdf.PageCount;
                captured.Stretch = Stretch.Uniform;
                if (pdf.Tag is UInkPdfState pending)
                {
                    captured.Stretch = UInkMediaMapper.StretchFromFit(pending.Media.Fit);
                    // PDF 初始化期间仍可从已验证的缓存路径保存原字节。
                    info.SourcePath ??= pending.Info.SourcePath;
                    if (pdf.PdfPath == null)
                    {
                        info.PdfCurrentPage = pending.Info.PdfCurrentPage;
                        info.PdfPageCount = pending.Info.PdfPageCount;
                    }
                }
            }
            else
            {
                info.Type = "Media";
                TryGetMediaSourcePath(child, out string file);
                info.SourcePath = file;
                if (child is CanvasMediaControl control)
                {
                    captured.IgnoreFit = true;
                    if (file != null && UInkMediaMapper.IsVideo(UInkExtraArchive.MimeForPath(file)))
                        CaptureNativeVideoPreview(control, captured);
                    info.MediaPositionSeconds = control.GetPlaybackPositionOrNull()?.TotalSeconds;
                    info.MediaSpeedRatio = control.PlaybackRate;
                    info.MediaVolume = control.VolumeLevel;
                    if (control.Tag is UInkPlaybackState state)
                    {
                        var imported = state.Media;
                        captured.Autoplay = imported.Autoplay;
                        captured.Loop = imported.Loop;
                        if (!state.SettingsApplied)
                        {
                            info.MediaPositionSeconds = imported.StartTime;
                            info.MediaSpeedRatio = imported.PlaybackRate;
                            info.MediaVolume = imported.Volume;
                        }
                        else if (control.MediaPlayer.Source == null) info.MediaPositionSeconds = imported.StartTime;
                        else info.MediaSpeedRatio = control.MediaPlayer.SpeedRatio;
                    }
                }
                else if (child is MediaElement media)
                {
                    captured.Stretch = media.Stretch;
                    info.MediaPositionSeconds = media.Position.TotalSeconds;
                    info.MediaSpeedRatio = media.SpeedRatio;
                    info.MediaVolume = media.Volume;
                    captured.Autoplay = media.LoadedBehavior == MediaState.Play;
                }
            }
            return captured;
        }

        private static void CaptureNativeVideoPreview(CanvasMediaControl control, UInkCapturedElement captured)
        {
            var info = captured.Info;
            if (!(info.Width > 0 && info.Height > 0) || control.FindName("PreviewHost") is not FrameworkElement preview)
                return;

            // 离页控件没有布局父级时，使用原生控件自身的 Measure/Arrange 得到控制栏占用后的预览框。
            if (!control.IsArrangeValid)
            {
                if (VisualTreeHelper.GetParent(control) == null)
                {
                    var size = new Size(info.Width, info.Height);
                    control.Measure(size);
                    control.Arrange(new Rect(size));
                }
                else control.UpdateLayout();
            }
            if (preview.RenderSize.Width > 0 && preview.RenderSize.Height > 0)
                captured.VideoPreview = new Rect(preview.TranslatePoint(new Point(), control), preview.RenderSize);
        }

        private static Matrix? CaptureUInkLayoutMatrix(FrameworkElement element, bool useDetachedBitmapLayout)
        {
            if (!element.IsArrangeValid || element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0) return null;
            var visualParent = VisualTreeHelper.GetParent(element);
            for (var parent = visualParent; parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is not InkCanvas canvas) continue;
                var transform = element.TransformToAncestor(canvas);
                if (transform.TryTransform(new Point(), out var o) &&
                    transform.TryTransform(new Point(1, 0), out var x) &&
                    transform.TryTransform(new Point(0, 1), out var y))
                    return new Matrix(x.X - o.X, x.Y - o.Y, y.X - o.X, y.Y - o.Y, o.X, o.Y);
                break;
            }
            if (useDetachedBitmapLayout && visualParent == null)
            {
                // 白板离页保留上次排列的视觉偏移；普通位图无需 LayoutTransform 的布局补偿。
                var offset = VisualTreeHelper.GetOffset(element);
                double x = element.RenderTransformOrigin.X * element.RenderSize.Width;
                double y = element.RenderTransformOrigin.Y * element.RenderSize.Height;
                var matrix = Matrix.Identity;
                matrix.Translate(-x, -y);
                matrix.Append(element.RenderTransform.Value);
                matrix.Translate(x + offset.X, y + offset.Y);
                return matrix;
            }
            return null;
        }

        private static void CaptureNativeBitmapLayout(Image image, BitmapSource bitmap, UInkCapturedElement captured)
        {
            var info = captured.Info;
            if (!(bitmap.Width > 0 && bitmap.Height > 0 && info.Width > 0 && info.Height > 0)) return;
            var frame = new Rect(0, 0, info.Width, info.Height);
            // MEDIA-1/3：写实际可见的 DIP 框。原生布局有裁切时，后台将可见区域编码为独立 PNG。
            bool arranged = captured.LayoutMatrix.HasValue;
            var placed = arranged ? new Rect(image.RenderSize) :
                UInkMediaMapper.FitBox(frame.Size, new Size(bitmap.Width, bitmap.Height), image.Stretch);
            var drawing = new Rect(placed.Size);
            var visible = drawing;
            if (arranged)
            {
                if (LayoutInformation.GetLayoutClip(image) is Geometry layoutClip) visible.Intersect(layoutClip.Bounds);
            }
            else visible.Intersect(new Rect(-placed.X, -placed.Y, frame.Width, frame.Height));
            if (image.Clip is RectangleGeometry clip && clip.RadiusX == 0 && clip.RadiusY == 0 &&
                clip.Transform.Value.IsIdentity) visible.Intersect(clip.Rect);
            if (visible.IsEmpty || visible.Width == 0 || visible.Height == 0) return;
            if (visible != drawing)
            {
                double sx = bitmap.PixelWidth / drawing.Width, sy = bitmap.PixelHeight / drawing.Height;
                captured.BitmapRegion = new Rect((visible.X - drawing.X) * sx, (visible.Y - drawing.Y) * sy,
                    visible.Width * sx, visible.Height * sy);
                info.SourcePath = null;
            }
            else if (placed == frame && image.Stretch != Stretch.None && bitmap.DpiX == bitmap.DpiY)
                return;

            var matrix = Matrix.Identity;
            matrix.Translate(visible.X, visible.Y);
            matrix.Append(captured.LayoutMatrix ?? UInkMediaMapper.ElementMatrix(captured, drawing.Size));
            // 无排列结果时，对齐偏移属于布局位置，在 RenderTransform 之后应用。
            if (!arranged) matrix.Translate(placed.X, placed.Y);
            captured.LayoutMatrix = matrix;
            captured.Stretch = Stretch.Fill;
            info.Width = visible.Width;
            info.Height = visible.Height;
        }

        private string PptHostHint()
        {
            if (string.IsNullOrEmpty(_presentationFullNameSnapshot) && string.IsNullOrEmpty(_presentationNameSnapshot))
                return null;
            int count = _showSlides.Count > 0 ? _showSlides.Count : _presentationSlideCountSnapshot;
            return $"ICC-PPT:{_presentationFullNameSnapshot}|{_presentationNameSnapshot}|{count}";
        }

        // 页数变化可能仅因删页。弱提示相等也必须继续向当前放映查询 SlideID。
        internal static bool DifferentPptSource(string source, string current)
        {
            if (source?.StartsWith("ICC-PPT:", StringComparison.Ordinal) != true || current == null) return false;
            int end = source.LastIndexOf('|'), currentEnd = current.LastIndexOf('|');
            return end > 0 && currentEnd > 0 && !string.Equals(source.Substring(0, end),
                current.Substring(0, currentEnd), StringComparison.OrdinalIgnoreCase);
        }

        // ==================== 打开 ====================

        // 请求编号决定谁可以安装；媒体回调只观察已经安装的文档代次。
        private int _uinkOpenGeneration;
        private int _uinkOpenRequest;
        private int BeginCanvasOpen() => ++_uinkOpenRequest;

        private void ReleaseLegacyReplacedDocument(UInkWorkspaceType type)
        {
            _uinkSessions[(int)type] = null;
            _uinkWorkspaceIds[(int)type] = null;
            if (type == UInkWorkspaceType.Presentation) ResetPptUInkPages();
            if (type != UInkWorkspaceType.Whiteboard) return;
            ReleaseUInkBoardSlots();
            _boardResources?.Dispose();
            _boardResources = null;
        }

        private void ReleaseUInkBoardSlot(UInkBoardSlot slot)
        {
            if (slot == null) return;
            slot.Pending?.ReleaseUnmaterializedSource();
            slot.Pending = null;
            slot.SavedHistory = null;
        }

        private void ReleaseUInkBoardSlots()
        {
            // 槽 0 是屏幕批注备份，不属于白板 UInk 文档。
            for (int i = 1; i < _uinkBoard.Length; i++)
            {
                ReleaseUInkBoardSlot(_uinkBoard[i]);
                _uinkBoard[i] = null;
            }
            ReleaseUnusedUInkBoardResources();
        }

        private void ReleaseUnusedUInkBoardResources()
        {
            if (_boardResources == null) return;
            for (int i = 1; i < _uinkBoard.Length; i++)
            {
                var pending = _uinkBoard[i]?.Pending;
                if (pending != null && !pending.IsMaterialized && pending.HasIndexedMedia) return;
            }
            _boardResources.Dispose();
            _boardResources = null;
        }

        private void ReleaseWhiteboardPageMemory(int index)
        {
            if (index <= 0 || index >= _uinkBoard.Length) return;
            var slot = _uinkBoard[index];
            if (slot != null) slot.SavedHistory = null;
            TimeMachineHistories[index] = null;
            ReleaseUnusedUInkBoardResources();
        }

        private int _explicitClearMemoryTrimInFlight;

        private void ScheduleExplicitClearMemoryTrim()
        {
            // 清空/删页会释放大块 LOH（原始 UInk 点数组、GPU 镜射段和 WPF 笔迹集合）。
            // 低频操作完成后在后台合并执行一次整理，避免同步 finalizer/压缩 GC 把 UI 卡死；
            // 连续点击清空或清空按钮内部重复触发时只保留一个任务。
            if (System.Threading.Interlocked.CompareExchange(
                    ref _explicitClearMemoryTrimInFlight, 1, 0) != 0)
                return;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    System.Threading.Volatile.Write(ref _explicitClearMemoryTrimInFlight, 0);
                    return;
                }
                if (inkCanvas?.Strokes?.Count != 0)
                {
                    System.Threading.Volatile.Write(ref _explicitClearMemoryTrimInFlight, 0);
                    return;
                }
                _ = Task.Run(() =>
                {
                    try
                    {
                        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                        GC.WaitForPendingFinalizers();
                        System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                            System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"[Memory] 后台清空整理失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                    finally
                    {
                        System.Threading.Volatile.Write(ref _explicitClearMemoryTrimInFlight, 0);
                    }
                });
            }));
        }

        private void ReleaseWhiteboardPageSlotAfterDelete(UInkBoardSlot removedSlot)
        {
            ReleaseUInkBoardSlot(removedSlot);
            ReleaseUnusedUInkBoardResources();
        }

        private const int UInkWhiteboardLimit = 99;
        private static readonly Dictionary<string, FileStream> UInkMediaCacheLeases = new(StringComparer.OrdinalIgnoreCase);

        private static void RetainUInkMediaCache(string cacheDirectory)
        {
            cacheDirectory = Path.GetFullPath(cacheDirectory);
            lock (UInkMediaCacheLeases)
            {
                if (UInkMediaCacheLeases.ContainsKey(cacheDirectory)) return;
                Directory.CreateDirectory(cacheDirectory);
                // 控件、历史和后台保存可共用缓存路径，租约随进程退出由系统关闭。
                DelAutoSavedFiles.WithUInkMediaCacheGate(() =>
                    UInkMediaCacheLeases.Add(cacheDirectory, DelAutoSavedFiles.OpenUInkMediaCacheLease(cacheDirectory, exclusive: false)));
            }
        }

        private async Task<bool> OpenUInkFromEntryAsync(string path)
        {
            if (TryBlockFrozenPageMutation("打开 UInk 文件")) return false;
            WatchUInkResourcesOnClose();
            var opening = OpenUInkFileAsync(path);
            int generation = _uinkOpenRequest;
            string notice = await opening;
            if (generation != _uinkOpenRequest) return false;
            if (notice != null) ShowNotification(notice);
            return true;
        }

        private void WatchUInkResourcesOnClose()
        {
            Closed -= CloseUInkBoardResources;
            Closed += CloseUInkBoardResources;
        }

        internal Task<string> RestorePptShowUInkAsync(string path, int count) =>
            OpenUInkFileAsync(path, count);

        internal async Task<string> OpenUInkFileAsync(string path, int? pptArchiveSlideCount = null)
        {
            int generation = BeginCanvasOpen();
            var dpi = VisualTreeHelper.GetDpi(inkCanvas);
            string cacheDir = Path.Combine(Settings.Automation.AutoSavedStrokesLocation, UInkMediaRestoreCache.CacheDirectoryName);
            bool pptArchive = pptArchiveSlideCount.HasValue;
            int pptCount = pptArchiveSlideCount ??
                (IsInPPTPresentationMode && _pptManager?.IsConnected == true ? _pptManager.SlidesCount : 0);
            int showGeneration = _showGeneration;
            var slideMap = pptCount > 0 ? ReadShowSlides() : new PptSlideMap(null);
            var archive = pptArchive ? new UInkShowArchive() : null;
            if (pptArchive) _showArchive = archive;
            UInkMediaRestoreCache resources = null;
            try
            {
                var projection = await Task.Run(() =>
                {
                    var pair = UInkSaveService.OpenReadPair(path);
                    UInkReadResult read;
                    using (pair.Main)
                    {
                        var extraError = pair.ExtraError;
                        try
                        {
                            resources = UInkMediaRestoreCache.FromStream(pair.Extra, cacheDir);
                            if (pair.Extra != null) RetainUInkMediaCache(cacheDir);
                        }
                        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                        {
                            resources?.Dispose();
                            resources = new UInkMediaRestoreCache(null, null, cacheDir);
                            extraError = ex;
                        }
                        read = UInkReader.Read(pair.Main, new UInkReadOptions { MaterializeContent = false });
                        if (extraError != null)
                        {
                            read.Note("EXTRA-11");
                            LogHelper.WriteLogToFile($"UInk 资源包不可用: {extraError.Message}", LogHelper.LogType.Warning);
                        }
                    }
                    if (read.Status == UInkReadStatus.Rejected)
                    {
                        LogHelper.WriteLogToFile($"[UInk] 打开失败: {path}, {string.Join(", ", read.Diagnostics)}", LogHelper.LogType.Warning);
                        return null;
                    }
                    if (pptArchive) archive.MainDigest = System.Security.Cryptography.SHA256.HashData(read.Bytes.Span);
                    var index = UInkPageProjection.Build(read, dpi.DpiScaleX, dpi.DpiScaleY, slideMap.Resolve,
                        UInkConversion.BlockToStroke, whiteboardLimit: UInkWhiteboardLimit, preserveUnbound: pptArchive);
                    if (index.Workspace?.WorkspaceType == (int)UInkWorkspaceType.Presentation && pptCount > 0)
                    {
                        var bound = SelectPptRestorePages(index.Pages, pptCount, out _);
                        var preparing = pptArchive ? index.Pages.Concat(index.RetainedPages) : bound;
                        foreach (var page in preparing)
                        {
                            page.EnsureMaterialized();
                            if (page.Media.Count > 0) PrepareUInkMediaFiles(page, resources);
                        }
                    }
                    else if (index.Pages.Count > 0)
                        PrepareUInkMediaFiles(index.Pages[index.CurrentPageDisplayIndex], resources);
                    return index;
                });
                if (generation != _uinkOpenRequest ||
                    (pptArchive && (showGeneration != _showGeneration || _pptPresentationEndRequested || currentMode != 0))) return null;
                if (TryBlockFrozenPageMutation("打开 UInk 文件")) return null;
                if (projection?.Workspace == null || projection.Pages.Count + projection.RetainedPages.Count == 0 ||
                    (pptArchive && projection.Workspace.WorkspaceType != (int)UInkWorkspaceType.Presentation))
                    return MainWindowStrings.Main_Strokes_UInkInvalid;

                var pages = projection.Pages;
                int current = projection.CurrentPageDisplayIndex;
                int installed = pages.Count;
                string notification = null;
                if (projection.Workspace.WorkspaceType == (int)UInkWorkspaceType.Whiteboard && pages.Count > 0)
                {
                    for (int i = 1; i <= WhiteboardTotalCount; i++)
                        if (IsPageFrozen(i))
                            return MainWindowStrings.Main_Freeze_PageFrozen;
                    if (currentMode == 0) ImageBlackboard_MouseUp(null, null);
                    if (currentMode == 0) return MainWindowStrings.Main_Strokes_OpenFailed;
                    installed = Math.Min(UInkWhiteboardLimit, pages.Count);
                    RestoreUInkToWhiteboard(projection, installed, resources, dpi);
                    if (installed < pages.Count)
                    {
                        projection.ReadResult.Note("whiteboardCapacity");
                        notification = string.Format(UInkText("Capacity"), installed, pages.Count - installed);
                    }
                }
                else if (projection.Workspace.WorkspaceType == (int)UInkWorkspaceType.Presentation &&
                    (pptArchive || (IsInPPTPresentationMode && _pptManager?.IsConnected == true)))
                {
                    // CANVAS-13/14：放映归档与手动打开使用同一套 PPT 绑页及未绑定页保留逻辑。
                    if (pptCount == 0 || showGeneration != _showGeneration)
                        return MainWindowStrings.Main_Strokes_OpenFailed;
                    var (unbound, restored, byPosition) = RestoreUInkToPPT(projection, resources, dpi);
                    notification = string.Format(UInkText("PptRestored"), unbound, restored);
                    if (byPosition > 0) notification += Environment.NewLine + string.Format(UInkText("PptByPosition"), byPosition);
                    string hint = PptHostHint();
                    if (hint != null && projection.Workspace.HostId is string source &&
                        !string.Equals(source, hint, StringComparison.OrdinalIgnoreCase))
                        notification += Environment.NewLine + source + " → " + hint;
                }
                else if (pages.Count > 0)
                {
                    RestoreUInkToAnnotation(pages[current], resources, dpi);
                    if (projection.Workspace.WorkspaceType == (int)UInkWorkspaceType.Presentation)
                        notification = string.Format(UInkText("PptRestored"), pages.Count + projection.RetainedPages.Count, 0);
                }

                // 来源与投影（含后续解码的降级状态）属于本次打开，文件内的 Workspace GUID 可重复。
                var opened = CurrentUInkSession(new UInkSession(path, projection),
                    pptArchive ? UInkWorkspaceType.Presentation : null);
                if (pptArchive)
                {
                    archive.Projection = projection;
                    archive.State = projection.RequiresSaveAs ? UInkShowArchive.RestoreState.Lossy : UInkShowArchive.RestoreState.Complete;
                    if (projection.RequiresSaveAs)
                    {
                        // 部分恢复的旧内容本身不触发另存；记录安装后的可保存内容供结束时比较。
                        var baseline = CaptureUInkWorkspace(pptArchiveSlideCount);
                        archive.RestoredContent = Task.Run(() =>
                        {
                            try { return baseline.ArchiveContentDigest(); }
                            finally { baseline.ReleaseResources(); }
                        });
                    }
                }
                notification ??= string.Format(MainWindowStrings.Main_Strokes_OpenUInkSuccess, installed);
                if (pages.Any(p => p.HasLayerOrderFallback))
                    notification += Environment.NewLine + UInkText("LayerOrder");
                string mediaNotice = TakeUInkMediaNotice(projection.ReadResult, resources);
                if (mediaNotice != null) notification += Environment.NewLine + mediaNotice;
                if (mediaNotice == null && opened.Projection.RequiresSaveAs) notification += Environment.NewLine + UInkText("SaveAs");
                KeyValuePair<string, int>[] diagnostics;
                lock (projection.ReadResult) diagnostics = projection.ReadResult.DiagnosticCounts.ToArray();
                foreach (var diagnostic in diagnostics)
                    LogHelper.WriteLogToFile($"UInk {diagnostic.Key}: {diagnostic.Value}", LogHelper.LogType.Warning);
                LogHelper.WriteLogToFile(
                    $"[UInk] 打开完成: {path}, 文档 {pages.Count} 页, workspaceType={projection.Workspace.WorkspaceType}",
                    LogHelper.LogType.Info);
                projection.ReleasePages();
                return notification;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UInk 打开失败: {ex}", LogHelper.LogType.Error);
                return generation == _uinkOpenRequest && (!pptArchive || showGeneration == _showGeneration)
                    ? MainWindowStrings.Main_Strokes_OpenFailed : null;
            }
            finally
            {
                if (pptArchive && archive.State == UInkShowArchive.RestoreState.Pending) archive.State = UInkShowArchive.RestoreState.Failed;
                resources?.Dispose();
            }
        }

        private static string UInkText(string key) => CanvasStrings.GetString("Canvas_UInk" + key);

        private void RestoreUInkToAnnotation(UInkPageData page, UInkMediaRestoreCache resources, DpiScale dpi)
        {
            _uinkOpenGeneration++;
            ClearStrokes(true);
            ShutdownAllCanvasMediaElements();
            for (int i = inkCanvas.Children.Count - 1; i >= 0; i--)
                if (inkCanvas.Children[i] is UInkMissingMedia or ContentControl { Content: UInkMissingMedia } ||
                    IsPersistentUInkElement(inkCanvas.Children[i])) inkCanvas.Children.RemoveAt(i);
            _ = InstallUInkPage(page, resources, UInkMediaMapper.PageCoordinates(page.Canvas, dpi.DpiScaleX, dpi.DpiScaleY));
        }

        internal Task InstallUInkPage(UInkPageData page, UInkMediaRestoreCache resources, UInkCoordinateMap coordinates = null)
        {
            page.EnsureMaterialized();
            var previous = _currentCommitType;
            _currentCommitType = CommitReason.CodeInput;
            try
            {
                if (page.FinalStrokes.Count != 0) inkCanvas.Strokes.Add(page.FinalStrokes);
                var preparing = RestoreUInkMediaForPage(page, resources, coordinates);
                timeMachine.ImportTimeMachineHistory(page.History);
                return preparing;
            }
            finally { _currentCommitType = previous; }
        }

        private void RestoreUInkToWhiteboard(UInkPageProjection projection, int count, UInkMediaRestoreCache resources, DpiScale dpi)
        {
            _uinkOpenGeneration++;
            ClearStrokes(true);
            _boardResources?.Dispose();
            _boardResources = null;
            IndexUInkWhiteboard(projection, count, dpi);
            _boardResources = resources?.Retain();
            WhiteboardTotalCount = count;
            CurrentWhiteboardIndex = projection.CurrentPageDisplayIndex + 1;
            RestoreStrokes(throwOnError: true);
            ReleaseUnusedUInkBoardResources();
            UpdateIndexInfoDisplay();
        }

        internal void IndexUInkWhiteboard(UInkPageProjection projection, int count, DpiScale? dpi = null)
        {
            // 槽 0 是进入白板前的批注，不能随白板文档清掉。
            Array.Clear(TimeMachineHistories, 1, TimeMachineHistories.Length - 1);
            ReleaseUInkBoardSlots();
            for (int i = 1; i <= count; i++)
            {
                var page = projection.Pages[i - 1];
                var slot = new UInkBoardSlot
                {
                    Pending = page, Imported = true, Background = page.Canvas.LayerIndex == 0 ? page.Canvas.Background : null,
                    // 离页墨迹沿用打开时的 DPI，媒体须共享同一映射，即使首访前换了屏幕。
                    MediaCoordinates = dpi.HasValue
                        ? UInkMediaMapper.PageCoordinates(page.Canvas, dpi.Value.DpiScaleX, dpi.Value.DpiScaleY) : null
                };
                if (Guid.TryParse(page.Canvas.PageGuid, out var guid)) slot.Guid = guid.ToString();
                _uinkBoard[i] = slot;
                TimeMachineHistories[i] = slot.SavedHistory = new TimeMachineHistory[0];
            }
            _uinkWorkspaceIds[(int)UInkWorkspaceType.Whiteboard] = Guid.TryParse(projection.Workspace.Guid, out var ws)
                ? ws.ToString() : Guid.NewGuid().ToString();
        }

        private void CloseUInkBoardResources(object sender, EventArgs e)
        {
            BeginCanvasOpen();
            _uinkOpenGeneration++;
            ResetPptUInkPages();
            ReleaseUInkBoardSlots();
            _boardResources?.Dispose();
            _boardResources = null;
        }

        private bool InstallPendingUInkPage(int index)
        {
            var slot = GetUInkSlot(index);
            ApplyUInkBackground(slot);
            var page = slot?.Pending;
            if (page == null) return false;
            bool firstVisit = !page.IsMaterialized;
            _ = InstallUInkPage(page, _boardResources, slot.MediaCoordinates);
            TimeMachineHistories[index] = slot.SavedHistory = page.History;
            slot.Pending = null;
            ReleaseUnusedUInkBoardResources();
            RestoreMultiTouchModeState(index);
            SyncPdfPageSidebarWithCanvas();
            if (firstVisit && page.HasLayerOrderFallback)
                ShowNotification(UInkText("LayerOrder") + Environment.NewLine + UInkText("SaveAs"));
            return true;
        }

        private UInkBoardSlot GetUInkSlot(int index)
        {
            var slot = _uinkBoard[index];
            // 其它格式也可直接替换白板历史；标记不再匹配时不得安装旧文档的离页。
            if (slot != null && TimeMachineHistories[index] != slot.SavedHistory)
                _uinkBoard[index] = slot = null;
            return slot;
        }

        private TimeMachineHistory[] ShiftUInkBoardHistory(int index)
        {
            var source = TimeMachineHistories[index + 1];
            var slot = _uinkBoard[index]; // 槽位元数据已随 Array.Copy 前移。
            if (slot != null && slot.SavedHistory != source) _uinkBoard[index] = slot = null;
            // 导入页持有复合媒体组或离页标记，移位时保留原有引用。
            var history = slot?.Imported == true ? source : FlattenPageHistory(source);
            if (slot != null) slot.SavedHistory = history;
            return history;
        }

        private Color? _activeBackgroundColor;
        private int _activeBackgroundPattern;

        private static int NormalizeBackgroundPattern(int pattern) =>
            pattern == 1 ? 1 : pattern == 2 ? 2 : 0;

        private static Brush CreateBackgroundBrush(Color color, int pattern)
        {
            pattern = NormalizeBackgroundPattern(pattern);
            var fill = new SolidColorBrush(color);
            fill.Freeze();
            if (pattern == 0) return fill;

            // CANVAS-9：使用同一逻辑尺寸的平铺图案，色差随背景亮度调整。
            var tile = new Rect(0, 0, 20, 20);
            var detail = new SolidColorBrush(color.R + color.G + color.B > 384
                ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(60, 255, 255, 255));
            detail.Freeze();
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(fill, null, tile);
                if (pattern == 1)
                    dc.DrawEllipse(detail, null, new Point(10, 10), 1, 1);
                else
                {
                    dc.DrawRectangle(detail, null, new Rect(0, 0, 20, 1));
                    dc.DrawRectangle(detail, null, new Rect(0, 1, 1, 19));
                }
            }
            drawing.Freeze();
            var brush = new DrawingBrush(drawing)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = tile
            };
            brush.Freeze();
            return brush;
        }

        private void ApplyBackgroundPresentation(Color color, int pattern)
        {
            pattern = NormalizeBackgroundPattern(pattern);
            GridBackgroundCover.Background = CreateBackgroundBrush(color, pattern);
            _activeBackgroundColor = color;
            _activeBackgroundPattern = pattern;
        }

        private static UInkBackground BackgroundFromColor(Color color, int pattern = 0)
        {
            pattern = NormalizeBackgroundPattern(pattern);
            return new UInkBackground
            {
                Color = new UInkColor { Fallback = (uint)(color.R << 16 | color.G << 8 | color.B) },
                Pattern = pattern == 0 ? null : pattern
            };
        }

        private UInkBackground DefaultUInkBackground()
        {
            if (_boardResources == null && GridBackgroundCover.Background is SolidColorBrush native)
                return BackgroundFromColor(native.Color);
            return BackgroundFromColor(
                CustomBackgroundColor ?? (Settings.Canvas.UsingWhiteboard
                    ? Color.FromRgb(234, 235, 237) : Color.FromRgb(22, 41, 36)),
                CustomBackgroundPattern);
        }

        private UInkBackground CurrentUInkBackground(UInkBoardSlot slot)
        {
            if (GridBackgroundCover.Background is SolidColorBrush solid)
                return BackgroundFromColor(solid.Color);
            if (GridBackgroundCover.Background is DrawingBrush && _activeBackgroundColor.HasValue)
                return BackgroundFromColor(_activeBackgroundColor.Value, _activeBackgroundPattern);
            return slot.Background ?? DefaultUInkBackground();
        }

        private void ApplyUInkBackground(UInkBoardSlot slot)
        {
            if (_boardResources == null && slot?.Background == null && GridBackgroundCover.Background is not DrawingBrush) return;
            var background = slot?.Background ?? DefaultUInkBackground();
            uint rgb = background.Color.Fallback;
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            ApplyBackgroundPresentation(color, background.Pattern ?? 0);
        }

        private (int Unbound, int Restored, int ByPosition) RestoreUInkToPPT(UInkPageProjection projection, UInkMediaRestoreCache resources, DpiScale dpi)
        {
            var map = ReadShowSlides();
            int count = map.Count > 0 ? map.Count : _pptManager.SlidesCount;
            string hint = PptHostHint();
            string source = projection.Workspace.HostId;
            bool mismatch = DifferentPptSource(source, hint);
            int? Resolve(int id)
            {
                if (mismatch) return null;
                if (_pptManager is PPTAgentLinkManager) return map.Resolve(id);
                try { return GetSingleShowWindow()?.Presentation.Slides.FindBySlideID(id)?.SlideIndex; }
                catch (System.Runtime.InteropServices.COMException) { return null; }
            }

            var candidates = BindPptPages(projection.Pages, count, Resolve);
            if (!mismatch && !map.Complete)
            {
                // 当前放映拿不到完整 SlideID 表时，缺 ID 不能当作幻灯片已删除；
                // 否则每次进出放映都会把同一页再保留一份，未绑定页数持续累加。
                // 只要当前位置没有已知且冲突的 SlideID，就按原 PageIndex 临时恢复并记录观测 ID。
                var boundPositions = new HashSet<int>(
                    candidates.Where(page => page.SlideIndex.HasValue).Select(page => page.SlideIndex.Value));
                foreach (var page in projection.Pages)
                {
                    if (candidates.Contains(page) || page.PageKind != 0) continue;
                    int position = page.Canvas.PageIndex < int.MaxValue ? (int)page.Canvas.PageIndex + 1 : 0;
                    if (position <= 0 || position > count || boundPositions.Contains(position)) continue;
                    if (map.Count >= position && map.Key(position).SlideId is int knownId &&
                        (!page.SlideId.HasValue || page.SlideId.Value != knownId))
                        continue;

                    page.SlideIndex = position;
                    page.IsUnbound = false;
                    candidates.Add(page);
                    boundPositions.Add(position);
                    if (page.SlideId is int id)
                        ObserveShowPage(position, PptPageKey.At(position, id));
                }
            }
            var retained = projection.Pages.Except(candidates).Concat(projection.RetainedPages).ToList();
            // 所有 ISF 编码成功后再发布，避免异常留下半个文档。
            var writes = candidates.Select(page =>
            {
                page.EnsureMaterialized();
                // CANVAS-13：显式页码查询文稿表；只有放映位置的观测值不能证明文稿索引。
                var key = page.Binding == 1 ? map.Key(page.SlideIndex.Value) : PptPageKey.At(0, page.SlideId);
                return (Page: page, Key: key, Ink: PptSlideStorage.Encode(page.FinalStrokes));
            }).ToArray();
            _uinkOpenGeneration++;
            RememberQuickPanelOwners();
            var replaced = writes.Select(item => item.Key).ToHashSet();
            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>().Where(IsPersistentUInkElement).ToArray())
            {
                var owner = _quickPanelOwners.GetValueOrDefault(child, _canvasSlide);
                if (!replaced.Contains(owner)) continue;
                if (child is CanvasMediaControl control) control.Shutdown();
                inkCanvas.Children.Remove(child);
            }
            // 只替换实际命中的页。导入完全未绑定的文档时，现有放映画布和离页资源仍然有效。
            foreach (var key in replaced)
            {
                if (_pptElements.Remove(key, out var oldElements) && key != _canvasSlide)
                    foreach (var control in oldElements.OfType<CanvasMediaControl>()) control.Shutdown();
                _pendingPptMedia.Remove(key);
                if (_pptPageResources.Remove(key, out var old)) old.Dispose();
            }
            _preservedPptPages.Clear();
            _preservedPptGuids.Clear();
            _preservedPptResources?.Dispose();
            _preservedPptResources = retained.Count > 0 ? resources?.Retain() : null;
            _preservedPptPages.AddRange(retained);
            _uinkWorkspaceIds[(int)UInkWorkspaceType.Presentation] = projection.Workspace.Guid;
            foreach (var item in writes)
            {
                _memoryStreams.Write(item.Key, item.Ink);
                if (item.Key.Position > 0) _unclaimedArchivePages.Remove(item.Key.Position);
                if (item.Page.Media.Count > 0 && resources != null) _pptPageResources[item.Key] = resources.Retain();
                _pptPageGuids[item.Key] = item.Page.Canvas.PageGuid;
                if (item.Key == _canvasSlide)
                {
                    ClearStrokes(true);
                    timeMachine.ClearStrokeHistory();
                    _ = InstallUInkPage(item.Page, resources, UInkMediaMapper.PageCoordinates(item.Page.Canvas, dpi.DpiScaleX, dpi.DpiScaleY));
                    TrackPptElements(item.Key, item.Page);
                }
                else if (item.Page.Media.Count > 0) _pendingPptMedia[item.Key] = item.Page;
            }
            return (retained.Count(p => p.PageKind == 0), writes.Length, candidates.Count(p => p.Binding == 1));
        }

        internal static List<UInkPageData> BindPptPages(List<UInkPageData> pages, int count, Func<int, int?> resolve)
        {
            foreach (var page in pages)
            {
                if (page.PageKind != 0) continue;
                int? target = page.Binding == 1
                    ? page.Canvas.PageIndex < int.MaxValue ? (int)page.Canvas.PageIndex + 1 : null
                    : page.SlideId is int id ? resolve(id) : null;
                page.SlideIndex = target > 0 && target <= count ? target : null;
                page.IsUnbound = !page.SlideIndex.HasValue;
            }
            // 一个目标不能覆盖两份批注；冲突页作为未绑定页完整保留。
            var bound = SelectPptRestorePages(pages, count, out _);
            foreach (var group in bound.GroupBy(page => page.SlideIndex).Where(group => group.Count() > 1))
                foreach (var page in group)
                {
                    page.IsUnbound = true;
                    page.SlideIndex = null;
                }
            bound.RemoveAll(page => page.IsUnbound);
            return bound;
        }

        internal static List<UInkPageData> SelectPptRestorePages(List<UInkPageData> pages, int slideCount, out int unbound)
        {
            // CANVAS-14：空 resolver 保留按 SlideID 绑定的页；只写入放映中有效的绑定位置。
            var bound = pages.Where(p => p.PageKind == 0 && p.Canvas.PageState != 1 && !p.IsUnbound &&
                p.SlideIndex > 0 && p.SlideIndex <= slideCount).ToList();
            unbound = pages.Count(p => p.PageKind == 0) - bound.Count;
            return bound;
        }

        internal static void PrepareUInkMediaFiles(UInkPageData page, UInkMediaRestoreCache resources)
        {
            if (page.MediaFiles != null) return;
            var files = new string[page.Media.Count];
            for (int i = 0; i < files.Length; i++)
            {
                var media = page.Media[i];
                // MEDIA-1/3、COMPAT-3/4：保留文件字段供诊断，ICC 只显示原生布局。
                lock (page.ReadResult)
                {
                    if (media.Crop != null) page.ReadResult.Note("mediaCropIgnored");
                    // 旧文件无全局 ICC 作者标记。自产视频由与公共框匹配的私有布局识别。
                    if (UInkMediaMapper.IsVideo(media.MimeType))
                    {
                        var box = new Size(media.Width ?? 0, media.Height ?? 0);
                        if (!UInkMediaMapper.TryGetNativeVideoLayout(media, box, out _, out _))
                            page.ReadResult.Note("mediaVideoFitIgnored");
                    }
                    else if (media.Fit is 2 or 3 && (media.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                        media.MimeType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)))
                        page.ReadResult.Note("mediaVisualFitApproximation");
                    if (UInkMediaMapper.IsSvg(media.MimeType)) page.ReadResult.Note("MEDIA-7");
                }
                try
                {
                    string file = resources?.GetVerifiedPath(media.Path, media.MimeType);
                    if (file != null && media.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                        resources.GetBitmap(file) == null)
                        file = null;

                    files[i] = file;
                    // Windows 可延迟更新访问时间，恢复成功时显式续期。
                    if (file != null)
                    {
                        try { File.SetLastAccessTimeUtc(file, DateTime.UtcNow); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                catch (Exception ex) when (UInkMediaMapper.IsResourceFailure(ex))
                {
                    LogHelper.WriteLogToFile($"UInk 媒体读取失败: {ex.Message}", LogHelper.LogType.Warning);
                }
                if (files[i] == null) lock (page.ReadResult) page.ReadResult.Note("EXTRA-11");
            }
            page.MediaFiles = files;
        }

        private static string TakeUInkMediaNotice(UInkReadResult result, UInkMediaRestoreCache resources)
        {
            if (resources == null) return null;
            lock (result)
            {
                bool missing = (result.DiagnosticCounts.ContainsKey("EXTRA-11") || result.DiagnosticCounts.ContainsKey("MEDIA-6")) &&
                    resources.TryTakeMissingNotice();
                bool layout = (result.DiagnosticCounts.ContainsKey("mediaCropIgnored") ||
                    result.DiagnosticCounts.ContainsKey("mediaVideoFitIgnored") ||
                    result.DiagnosticCounts.ContainsKey("mediaVisualFitApproximation")) && resources.TryTakeLayoutNotice();
                if (missing) return UInkMissingMediaNotice() + Environment.NewLine + UInkText("SaveAs");
                return layout ? UInkText("SaveAs") : null;
            }
        }

        private static string UInkMissingMediaNotice() =>
            string.Format(MainWindowStrings.Main_MediaInsert_InsertFailed, new FileNotFoundException().Message);

        private sealed record UInkWaitingMedia(UInkMedia Media, UInkCoordinateMap Coordinates);
        private sealed record UInkPdfState(CanvasElementInfo Info, UInkMedia Media, Action<Exception> Failed);
        private sealed record UInkPlaybackState(UInkMedia Media)
        {
            internal bool SettingsApplied;
        }

        private System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> _uinkBoundElements;

        private bool WasUInkElementBound(FrameworkElement element)
        {
            if (!(element is UInkBitmapImage or UInkMissingMedia || element.Tag is UInkPdfState or UInkPlaybackState or UInkWaitingMedia))
                return false;
            // 翻页会再次走公共绑定入口，导入元素复用同一实例及事件。
            var bound = _uinkBoundElements ??= new();
            if (bound.TryGetValue(element, out _)) return true;
            bound.Add(element, this);
            return false;
        }

        // MEDIA-4/6：先占组内位置，后台完成后只更换内容，撤销和离页历史仍持有原引用。
        private Task RestoreUInkMediaForPage(UInkPageData page, UInkMediaRestoreCache resources, UInkCoordinateMap coordinates)
        {
            if (page.Media.Count == 0) return Task.CompletedTask;
            var dpi = VisualTreeHelper.GetDpi(inkCanvas);
            coordinates ??= UInkMediaMapper.PageCoordinates(page.Canvas, dpi.DpiScaleX, dpi.DpiScaleY);
            var owner = PdfPageIdentity();
            bool preparing = page.MediaFiles == null;
            var pptKey = _canvasSlide;
            bool pptLease = resources != null && ReferenceEquals(resources, _pptPageResources.GetValueOrDefault(pptKey));
            bool OwnsPage()
            {
                // PPT 离页仍持有原元素；仅在该页资源被替换后取消后台完成回调。
                if (pptLease) return ReferenceEquals(resources, _pptPageResources.GetValueOrDefault(pptKey));
                if (owner.Generation != _uinkOpenGeneration) return false;
                if (owner.Slot == null) return owner == PdfPageIdentity();
                int slotIndex = Array.IndexOf(_uinkBoard, owner.Slot);
                return slotIndex > 0 && GetUInkSlot(slotIndex) == owner.Slot &&
                    string.Equals(owner.Slot.Guid, page.Canvas.PageGuid, StringComparison.OrdinalIgnoreCase);
            }

            var complete = new List<Action<string>>(page.Media.Count);
            int previousGroup = -1, elementIndex = 0;
            foreach (var item in page.Items)
            {
                if (item.Block is not UInkMedia media) continue;
                if (previousGroup != item.Group) { previousGroup = item.Group; elementIndex = 0; }
                var group = (UInkGroupHistory)page.History[item.Group];
                int index = elementIndex++;
                string cached = preparing ? null : page.MediaFiles[complete.Count];
                FrameworkElement element;
                Action<string> finish = null;

                bool Owns(FrameworkElement candidate) => group.Elements[index] == candidate && OwnsPage();

                void Failed(ContentControl control, Exception ex)
                {
                    if (!Owns(control)) return;
                    control.Content = new UInkMissingMedia(media.Path);
                    lock (page.ReadResult) page.ReadResult.Note("MEDIA-6");
                    ReportUInkMediaNotice(page, resources);
                    if (ex != null) LogHelper.WriteLogToFile($"UInk 媒体恢复失败: {ex.Message}", LogHelper.LogType.Warning);
                    if (control is PdfEmbeddedView) SyncPdfPageSidebarWithCanvas();
                }

                if (UInkMediaMapper.IsSvg(media.MimeType) || (!preparing && cached == null))
                {
                    element = new UInkMissingMedia(media.Path);
                }
                else if (media.MimeType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var pdf = new PdfEmbeddedView { EnableStrokesPersistence = false, MinWidth = 0, MinHeight = 0 };
                    var placeholder = new UInkMissingMedia(media.Path);
                    var grid = (Grid)pdf.Content;
                    ((Image)grid.Children[0]).Stretch = UInkMediaMapper.StretchFromFit(media.Fit);
                    grid.Children.Add(placeholder);
                    element = pdf;
                    finish = file =>
                    {
                        if (file == null) { Failed(pdf, null); return; }
                        var info = new CanvasElementInfo { Type = "Pdf", SourcePath = file,
                            PdfCurrentPage = (int?)Math.Min(media.PageIndex ?? 0, int.MaxValue),
                            PdfPageCount = media.PageCount.HasValue ? (int?)Math.Min(media.PageCount.Value, int.MaxValue) : null };
                        var state = new UInkPdfState(info, media, ex => Failed(pdf, ex));
                        pdf.Tag = state;
                        _ = InitializeUInkPdfAsync(pdf, state, placeholder, page.ReadResult, owner.Generation, () => Owns(pdf));
                    };
                }
                else if (media.MimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
                    media.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                {
                    var control = new CanvasMediaControl();
                    var layout = control.Content;
                    if (preparing) control.Content = new UInkMissingMedia(media.Path);
                    element = control;
                    finish = file =>
                    {
                        if (file == null) { Failed(control, null); return; }
                        var state = new UInkPlaybackState(media);
                        control.Tag = state;
                        control.Content = layout;
                        UInkPlayback.Configure(control, file, media, () => state.SettingsApplied = true, ex =>
                        {
                            if (!Owns(control)) return;
                            control.Shutdown();
                            Failed(control, ex);
                        });
                        double width = control.Width, height = control.Height;
                        control.Initialize(file, Path.GetFileName(media.Path));
                        // 原生初始化会设置音频默认高度，导入仍使用文件中的元素框。
                        control.Width = width;
                        control.Height = height;
                    };
                }
                else if (media.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    var image = new UInkBitmapImage(media);
                    element = image;
                    finish = file =>
                    {
                        if (file != null && resources.GetPreparedBitmap(file, out var stamp) is BitmapSource bitmap)
                            image.SetBitmap(bitmap, file, stamp);
                    };
                }
                else element = new UInkMissingMedia(media.Path);

                UInkMediaMapper.ApplyLayout(element, media, coordinates);
                // 保留初始化器创建的操作槽，在最前面承载导入矩阵供鼠标/触摸继续组合。
                var imported = element.RenderTransform;
                InitializeElementTransform(element);
                ((TransformGroup)element.RenderTransform).Children.Insert(0, imported);
                if (finish != null) element.Tag = new UInkWaitingMedia(media, coordinates);
                BindElementEvents(element);
                group.Elements[index] = element;
                inkCanvas.Children.Add(element);
                complete.Add(finish == null ? null : file =>
                {
                    if (!Owns(element)) return;
                    try { finish(file); }
                    catch (Exception ex) when (UInkMediaMapper.IsResourceFailure(ex))
                    {
                        if (element is ContentControl control) Failed(control, ex);
                        else
                        {
                            lock (page.ReadResult) page.ReadResult.Note("MEDIA-6");
                            LogHelper.WriteLogToFile($"UInk 媒体恢复失败: {ex.Message}", LogHelper.LogType.Warning);
                        }
                    }
                    finally { if (element.Tag is UInkWaitingMedia) element.Tag = null; }
                });
            }

            if (preparing) return CompleteUInkMediaAsync(page, resources, complete, OwnsPage);
            for (int i = 0; i < complete.Count; i++) complete[i]?.Invoke(page.MediaFiles[i]);
            return Task.CompletedTask;
        }

        private async Task CompleteUInkMediaAsync(UInkPageData page, UInkMediaRestoreCache resources,
            List<Action<string>> complete, Func<bool> ownsPage)
        {
            using var lease = resources?.Retain();
            await Task.Run(() => PrepareUInkMediaFiles(page, lease)).ConfigureAwait(false);
            await inkCanvas.Dispatcher.InvokeAsync(() =>
            {
                if (!ownsPage()) return;
                for (int i = 0; i < complete.Count; i++) complete[i]?.Invoke(page.MediaFiles[i]);
                ReportUInkMediaNotice(page, resources);
            });
        }

        private void ReportUInkMediaNotice(UInkPageData page, UInkMediaRestoreCache resources)
        {
            string notice = TakeUInkMediaNotice(page.ReadResult, resources);
            if (notice != null) ShowNotification(notice);
        }

        internal static async Task NavigateRestoredPdfAsync(PdfEmbeddedView view, bool previous)
        {
            Func<Task> navigate = previous ? view.GoToPreviousPageAsync : view.GoToNextPageAsync;
            if (view.Tag is not UInkPdfState state)
            {
                await navigate();
                return;
            }
            try { await PdfWinRtHelper.WithUInkRenderBudgetAsync(navigate); }
            catch (Exception ex) { state.Failed(ex); }
        }

        private async Task InitializeUInkPdfAsync(PdfEmbeddedView view, UInkPdfState state,
            UInkMissingMedia placeholder, UInkReadResult read, int generation, Func<bool> ownsPage)
        {
            var (info, media, failed) = state;
            try
            {
                bool restored = await RestorePdfFromElementInfoAsync(info, view, ownsPage, count =>
                {
                    if (media.PageCount.HasValue && media.PageCount.Value != count)
                    {
                        lock (read) read.Note("MEDIA-9");
                        LogHelper.WriteLogToFile($"UInk MEDIA-9: PDF 页数 {media.PageCount.Value} → {count}", LogHelper.LogType.Warning);
                    }
                }, media.PageIndex ?? 0);
                if (!ownsPage()) return;
                if (!restored || view.Content is not Grid grid || grid.Children[0] is not Image { Source: BitmapSource })
                {
                    failed(null);
                    return;
                }
                grid.Children.Remove(placeholder);
                CompleteRestoredPdf(view, generation);
            }
            catch (Exception ex) { failed(ex); }
        }
    }
}
