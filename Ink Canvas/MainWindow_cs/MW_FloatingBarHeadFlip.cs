using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using System;
using System.Diagnostics;
using System.Windows;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏换边（AutoFlip）的单次两段关键帧过渡（借鉴 Inkeys <c>UiKeyframeTimelineClass</c>）。
    /// 在单个 400ms 批次内完成「EaseInCubic 收拢至 0/全透明 → 同帧中点原子换边 → EaseOutBack 从新一侧展开」，
    /// 全程无 Dispatcher 空隙、无 HWND 挪动、拖动把手 0px 漂移。
    /// </summary>
    public partial class MainWindow
    {
        private bool _floatingBarHeadFlipActive;
        private int _floatingBarHeadFlipVersion;

        internal bool IsFloatingBarHeadFlipAnimating => _floatingBarHeadFlipActive || ToolbarRegistry.IsSideSwitching;

        /// <summary>按当前尺寸缓存判断换边后把手是否该落在整条栏的另一端。</summary>
        private bool ShouldFlipFloatingBarHead(double head, bool useExpandedExtentWhenCollapsed = false)
        {
            if (!Settings.Appearance.AutoFlipWhenSpaceInsufficient) return false;

            bool vertical = IsVerticalToolbar;
            double extent = useExpandedExtentWhenCollapsed
                ? GetFloatingBarEffectiveFlipExtent(vertical)
                : (vertical ? _cachedFloatingBarHeight : _cachedFloatingBarWidth);
            double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
            double screenExtent = vertical ? _cachedScreenHeight : _cachedScreenWidth;
            if (!(extent > 0.5) || !(screenExtent > 0.5)) return false;

            bool atEnd = FloatingBarHeadAtEnd;
            bool next = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head, extent, headExtent, screenExtent, atEnd, PreferredFloatingBarHeadAtEnd,
                Settings.Appearance.AutoFlipBackWhenSpaceSufficient);
            return next != atEnd;
        }

        /// <summary>
        /// 拖动抬手后需要换边时，启动单次 400ms 关键帧换边动画。
        /// 返回 true 表示换边动画已接管收尾（高光、Popup 跟随、屏内约束与居中吸附将在落定时完成）。
        /// </summary>
        private bool TryStartFloatingBarHeadFlipAnimation(double head, bool isExpanding)
        {
            if (!isExpanding) return false;
            if (!IsLoaded) return false;

            var window = _floatingToolbarWindow;
            if (window == null || !window.IsLoaded) return false;
            if (FloatingBarRootPanel == null) return false;

            if (_floatingBarHeadFlipActive || ToolbarRegistry.IsSideSwitching)
            {
                CancelFloatingBarHeadFlipAnimation();
            }

            // 若在收起/展开或模式切换动画尚未结束时就拖到边缘松手，
            // 先保持把手在当前松手位置原地不动并落定进行中的跨度补间，再无缝接入完整 400ms 换边关键帧，
            // 避免因 IsExtentAnimating 直接退化为无动画瞬移闪动。
            if (ToolbarRegistry.IsExtentAnimating)
            {
                SettleExtentAnimationKeepingHead(head);
            }

            try { ViewboxFloatingBar.UpdateLayout(); } catch { }
            RefreshFloatingBarSizeCache(true);
            if (!ShouldFlipFloatingBarHead(head)) return false;

            bool nextHeadAtEnd = !FloatingBarHeadAtEnd;
            bool mirrorContent = !Settings.Appearance.FlipContentOnAutoFlip;
            bool vertical = IsVerticalToolbar;
            double extent = vertical ? _cachedFloatingBarHeight : _cachedFloatingBarWidth;
            double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;

            // 确保当前 HWND 同时包住换边前后两端（3× 预算下通常零调用），杜绝换边中途裁切与落定搬窗闪动。
            EnsureFloatingBarWindowCoversFlipSpan(head, extent, headExtent, nextHeadAtEnd);

            // 锁定当前基准与把手锚点，避免换边期间任何偏移漂移
            SyncFloatingBarCenterFollowBaseline();
            SetFloatingBarAnimationPinnedHead(head + headExtent / 2.0);
            HideAllSelectionHighlights();

            int version = ++_floatingBarHeadFlipVersion;
            _floatingBarHeadFlipActive = true;

            FloatingBarTrace($"flip-keyframe-start head={head:F1} nextAtEnd={nextHeadAtEnd} {FloatingBarGeoSnapshot()}");

            bool started = ToolbarRegistry.StartSideSwitch(
                FloatingBarRootPanel,
                nextHeadAtEnd,
                mirrorContent,
                onMidpointFlip: () =>
                {
                    if (version != _floatingBarHeadFlipVersion) return;
                    // 此刻全部内容 Extent=0、Opacity=0，只剩 58×58 拖动把手可见：
                    // 1) 同帧把前半程位移落进 Margin 并将基准切至 58px（keepWindow 命中，零 HWND 挪动）；
                    // 2) 重排子项顺序与内容镜像，不触发额外几何重排或高光闪烁。
                    OnFloatingBarSideSwitchMidpoint(nextHeadAtEnd);
                    SetFloatingBarHeadPlacement(nextHeadAtEnd, suppressHighlightAndGeometry: true);
                },
                onCompleted: () =>
                {
                    if (version != _floatingBarHeadFlipVersion) return;
                    FinishFloatingBarHeadFlipAnimation(version);
                });

            if (!started)
            {
                _floatingBarHeadFlipActive = false;
                return false;
            }

            return true;
        }

        /// <summary>落定进行中的跨度动画，同时把拖动把手严格钉在指定 owner 坐标不产生跳变。</summary>
        private void SettleExtentAnimationKeepingHead(double headAlongOwnerDip)
        {
            ToolbarRegistry.SettleExtentAnimations(FloatingBarRootPanel);
            try { ViewboxFloatingBar.UpdateLayout(); } catch { }
            RefreshFloatingBarSizeCache(true);

            bool vertical = IsVerticalToolbar;
            double extent = vertical ? _cachedFloatingBarHeight : _cachedFloatingBarWidth;
            double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
            double origin = headAlongOwnerDip - (FloatingBarHeadAtEnd ? Math.Max(0, extent - headExtent) : 0);

            var cur = FloatingBarTargetMargin;
            var next = vertical
                ? new Thickness(cur.Left, origin, -2000, -200)
                : new Thickness(origin, cur.Top, -2000, -200);

            FloatingBarTargetMargin = next;
            UpdateFloatingBarWindowGeometry(force: true);
            SyncFloatingBarCenterFollowBaseline();
        }

        private void FinishFloatingBarHeadFlipAnimation(int version)
        {
            if (version != _floatingBarHeadFlipVersion) return;

            _floatingBarHeadFlipActive = false;

            try
            {
                RefreshFloatingBarSizeCache(true);
                SaveFloatingBarHeadPosition(new Point(GetCurrentFloatingBarHeadLeft(), GetCurrentFloatingBarHeadTop()));
                ConstrainFloatingBarToScreenAfterSettle();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FloatingBar] 换边收尾落位失败: {ex.Message}");
            }

            SetFloatingBarHighlightPosition(_currentToolMode);
            _popupManager?.MarkNeedsUpdate();
            TrySnapFloatingBarToCenteredPosition();
            FloatingBarTraceSnapshot("flip-keyframe-finish");
        }

        /// <summary>打断换边动画（开始新拖动、点击折叠/展开、重新落位时调用），保持把手留在当前屏幕位置不瞬移。</summary>
        private void CancelFloatingBarHeadFlipAnimation()
        {
            if (!_floatingBarHeadFlipActive && !ToolbarRegistry.IsSideSwitching) return;

            _floatingBarHeadFlipVersion++;
            _floatingBarHeadFlipActive = false;
            FloatingBarTrace("flip-keyframe-cancel");

            // 捕获打断瞬间把手的真实 owner 坐标（含尚未提交的 RenderTransform 补偿），
            // 防止在换边后半程抓起把手时清零 shift 导致把手瞬移一整条工具栏宽度。
            bool vertical = IsVerticalToolbar;
            bool hasLiveHead = TryGetFloatingBarHeadOwnerAxis(vertical, out double liveHeadCenter);
            double headExtentBefore = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
            if (!(headExtentBefore > 0.5))
                headExtentBefore = vertical ? GetFloatingBarHeadScaledHeight() : GetFloatingBarHeadScaledWidth();

            ToolbarRegistry.CancelSideSwitch();
            try
            {
                ViewboxFloatingBar.UpdateLayout();
                RefreshFloatingBarSizeCache(true);

                if (hasLiveHead && double.IsFinite(liveHeadCenter))
                {
                    double headOrigin = liveHeadCenter - headExtentBefore / 2.0;
                    double extent = vertical ? _cachedFloatingBarHeight : _cachedFloatingBarWidth;
                    double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
                    double barOrigin = headOrigin - (FloatingBarHeadAtEnd ? Math.Max(0, extent - headExtent) : 0);
                    var cur = FloatingBarTargetMargin;
                    FloatingBarTargetMargin = vertical
                        ? new Thickness(cur.Left, barOrigin, -2000, -200)
                        : new Thickness(barOrigin, cur.Top, -2000, -200);
                    UpdateFloatingBarWindowGeometry(force: true);
                }

                SyncFloatingBarCenterFollowBaseline();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FloatingBar] 取消换边收尾失败: {ex.Message}");
            }
        }
    }
}
