using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar.Items;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar
{
    internal static class ToolbarCategories
    {
        public const string Drawing = "书写与选择";
        public const string Editing = "编辑与历史";
        public const string Content = "内容与文件";
        public const string Teaching = "教学辅助";
        public const string PageAndCanvas = "页面与画布";
        public const string System = "系统与工具栏";
        public const string VideoBooth = "视频展台";
        public const string Layout = "布局辅助";
        public const string Plugins = "插件";

        public static string ForFloatingId(string id)
        {
            return id switch
            {
                "builtin.cursor" or "builtin.pen" or "builtin.highlighter" or "builtin.laserPen"
                    or "builtin.select" or "builtin.roaming"
                    or "builtin.eraser" or "builtin.eraserByStrokes" or "builtin.shapeDraw"
                    or "builtin.quickColorPalette" => Drawing,
                "builtin.inkFreeze" or "builtin.undo" or "builtin.redo" or "builtin.clear"
                    or "builtin.cursorWithDel" => Editing,
                "builtin.insertImage" or "builtin.save" or "builtin.open" or "builtin.replay"
                    or "builtin.screenshot" => Content,
                "builtin.timer" or "builtin.randomDraw" or "builtin.singleDraw" or "builtin.manual" => Teaching,
                "builtin.separator" or "builtin.group" => Layout,
                _ => System
            };
        }

        public static string ForBoardId(string id)
        {
            if (id != null && id.StartsWith("board.booth", StringComparison.OrdinalIgnoreCase))
                return VideoBooth;

            return id switch
            {
                "board.select" or "board.pen" or "board.highlighter" or "board.laserPen"
                    or "board.roaming" or "board.eraser"
                    or "board.strokeEraser" or "board.shape" => Drawing,
                "board.undo" or "board.redo" or "board.clear" => Editing,
                "board.insertImage" or "board.save" or "board.open" or "board.replay"
                    or "board.screenshot" => Content,
                "board.timer" or "board.randomDraw" or "board.singleDraw" or "board.manual" => Teaching,
                "board.previousPage" or "board.pageInfo" or "board.nextPage"
                    or "board.addNewPage" or "board.backgroundColor" => PageAndCanvas,
                _ => System
            };
        }
    }

    internal enum SharedToolbarAction
    {
        Select,
        Pen,
        Roaming,
        Eraser,
        StrokeEraser,
        Shape,
        Undo,
        Redo,
        Clear,
        InkFreeze,
        Gesture,
        Tools,
        InsertImage,
        Save,
        Open,
        Replay,
        Screenshot,
        Timer,
        RandomDraw,
        SingleDraw,
        MiniWhiteboard,
        Manual,
        Settings
    }

    internal sealed class SharedToolbarComponentDefinition
    {
        public SharedToolbarAction Action { get; set; }
        public string FloatingId { get; set; }
        public string BoardId { get; set; }
        public string LocalizationKey { get; set; }
        public string FloatingLabelKey { get; set; }
        public string BoardLabelKey { get; set; }
        public string VideoBoothLabelKey { get; set; }
        public string Description { get; set; }
        public string IconName { get; set; }
        public string FloatingIconName { get; set; }
        public string BoardIconName { get; set; }
        public string VideoBoothIconName { get; set; }
        public string Category { get; set; }
        public bool FloatingAnnotationOnly { get; set; }
        public bool FloatingHideOnCollapsed { get; set; } = true;
        public bool FloatingShowSeparateBorder { get; set; }
        public bool FloatingPreventHideOnDragClick { get; set; }
        public bool FloatingOpensUi { get; set; }
        public bool HasScreenshotSettings { get; set; }
        public ButtonPosition BoardDefaultPosition { get; set; } = ButtonPosition.Middle;
        public bool HiddenFromLibrary { get; set; }
        public int? PenVariant { get; set; }
        public int? EraserVariant { get; set; }
    }

    internal static class SharedToolbarComponents
    {
        public static readonly IReadOnlyList<SharedToolbarComponentDefinition> Definitions =
            new List<SharedToolbarComponentDefinition>
            {
                new()
                {
                    Action = SharedToolbarAction.Select,
                    FloatingId = "builtin.select",
                    BoardId = "board.select",
                    LocalizationKey = "FloatingBar_LassoSelect",
                    BoardLabelKey = "Board_Select",
                    FloatingLabelKey = "FloatingBar_LassoSelect",
                    VideoBoothLabelKey = "FloatingBar_LassoSelect",
                    Description = "套索选择",
                    IconName = "lasso",
                    FloatingIconName = "lasso",
                    BoardIconName = "board-select",
                    VideoBoothIconName = "lasso",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    BoardDefaultPosition = ButtonPosition.First
                },
                new()
                {
                    Action = SharedToolbarAction.Pen,
                    FloatingId = "builtin.pen",
                    BoardId = "board.pen",
                    LocalizationKey = "Board_Pen",
                    FloatingLabelKey = "FloatingBar_Annotate",
                    Description = "画笔工具",
                    IconName = "pen",
                    BoardIconName = "board-pen",
                    Category = ToolbarCategories.Drawing,
                    PenVariant = 0
                },
                new()
                {
                    Action = SharedToolbarAction.Pen,
                    FloatingId = "builtin.highlighter",
                    BoardId = "board.highlighter",
                    LocalizationKey = "Board_Highlighter",
                    Description = "荧光笔",
                    IconName = "highlight",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    HiddenFromLibrary = true,
                    PenVariant = 1
                },
                new()
                {
                    Action = SharedToolbarAction.Pen,
                    FloatingId = "builtin.laserPen",
                    BoardId = "board.laserPen",
                    LocalizationKey = "Board_LaserPen",
                    Description = "激光笔",
                    IconName = "laser-pen",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    HiddenFromLibrary = true,
                    PenVariant = 2
                },
                new()
                {
                    Action = SharedToolbarAction.Roaming,
                    FloatingId = "builtin.roaming",
                    BoardId = "board.roaming",
                    LocalizationKey = "Board_Roaming",
                    VideoBoothLabelKey = "Booth_Move",
                    Description = "使用鼠标、触控笔或单指移动内容",
                    IconName = "roaming",
                    VideoBoothIconName = "board-select",
                    Category = ToolbarCategories.Drawing
                },
                new()
                {
                    Action = SharedToolbarAction.Eraser,
                    FloatingId = "builtin.eraser",
                    BoardId = "board.eraser",
                    LocalizationKey = "FloatingBar_AreaEraser",
                    Description = "区域橡皮擦",
                    IconName = "eraser",
                    BoardIconName = "board-eraser",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    EraserVariant = 0
                },
                new()
                {
                    Action = SharedToolbarAction.StrokeEraser,
                    FloatingId = "builtin.eraserByStrokes",
                    BoardId = "board.strokeEraser",
                    LocalizationKey = "Board_StrokeEraser",
                    Description = "笔画橡皮擦",
                    IconName = "stroke-eraser",
                    BoardIconName = "board-stroke-eraser",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    HiddenFromLibrary = true,
                    EraserVariant = 1
                },
                new()
                {
                    Action = SharedToolbarAction.Shape,
                    FloatingId = "builtin.shapeDraw",
                    BoardId = "board.shape",
                    LocalizationKey = "Board_Shape",
                    Description = "几何图形",
                    IconName = "shapes",
                    BoardIconName = "board-shape",
                    Category = ToolbarCategories.Drawing,
                    FloatingAnnotationOnly = true,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Undo,
                    FloatingId = "builtin.undo",
                    BoardId = "board.undo",
                    LocalizationKey = "Board_Undo",
                    Description = "撤销",
                    IconName = "undo",
                    BoardIconName = "board-undo",
                    Category = ToolbarCategories.Editing,
                    FloatingAnnotationOnly = true
                },
                new()
                {
                    Action = SharedToolbarAction.Redo,
                    FloatingId = "builtin.redo",
                    BoardId = "board.redo",
                    LocalizationKey = "Board_Redo",
                    Description = "重做",
                    IconName = "redo",
                    BoardIconName = "board-redo",
                    Category = ToolbarCategories.Editing,
                    FloatingAnnotationOnly = true,
                    BoardDefaultPosition = ButtonPosition.Last
                },
                new()
                {
                    Action = SharedToolbarAction.Clear,
                    FloatingId = "builtin.clear",
                    BoardId = "board.clear",
                    LocalizationKey = "FloatingBar_Clear",
                    Description = "清除墨迹",
                    IconName = "clear",
                    Category = ToolbarCategories.Editing
                },
                new()
                {
                    Action = SharedToolbarAction.InkFreeze,
                    FloatingId = "builtin.inkFreeze",
                    LocalizationKey = "FloatingBar_Freeze",
                    Description = "墨迹冻结",
                    IconName = "freeze",
                    BoardIconName = "board-ink-freeze",
                    Category = ToolbarCategories.Editing
                },
                new()
                {
                    Action = SharedToolbarAction.Gesture,
                    FloatingId = "builtin.gesture",
                    BoardId = "board.gesture",
                    LocalizationKey = "Board_Gesture",
                    Description = "手势操作",
                    IconName = "gesture-disabled",
                    Category = ToolbarCategories.System,
                    FloatingAnnotationOnly = true,
                    FloatingHideOnCollapsed = false,
                    FloatingShowSeparateBorder = true,
                    FloatingPreventHideOnDragClick = true,
                    FloatingOpensUi = true,
                    BoardDefaultPosition = ButtonPosition.First
                },
                new()
                {
                    Action = SharedToolbarAction.Tools,
                    FloatingId = "builtin.tools",
                    BoardId = "board.tools",
                    LocalizationKey = "Board_Tools",
                    Description = "工具",
                    IconName = "tools",
                    BoardIconName = "board-tools",
                    Category = ToolbarCategories.System,
                    FloatingOpensUi = true,
                    BoardDefaultPosition = ButtonPosition.First
                },
                new()
                {
                    Action = SharedToolbarAction.InsertImage,
                    FloatingId = "builtin.insertImage",
                    BoardId = "board.insertImage",
                    LocalizationKey = "Board_InsertImage",
                    Description = "插入图片",
                    IconName = "insert-image",
                    Category = ToolbarCategories.Content,
                    FloatingAnnotationOnly = true,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Save,
                    FloatingId = "builtin.save",
                    BoardId = "board.save",
                    LocalizationKey = "Tools_Save",
                    Description = "保存",
                    IconName = "save",
                    Category = ToolbarCategories.Content,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Open,
                    FloatingId = "builtin.open",
                    BoardId = "board.open",
                    LocalizationKey = "Tools_Open",
                    Description = "打开",
                    IconName = "open",
                    Category = ToolbarCategories.Content,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Replay,
                    FloatingId = "builtin.replay",
                    BoardId = "board.replay",
                    LocalizationKey = "Tools_Replay",
                    Description = "回放",
                    IconName = "replay",
                    Category = ToolbarCategories.Content,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Screenshot,
                    FloatingId = "builtin.screenshot",
                    BoardId = "board.screenshot",
                    LocalizationKey = "Tools_Screenshot",
                    Description = "截屏",
                    IconName = "screenshot",
                    Category = ToolbarCategories.Content,
                    FloatingOpensUi = true,
                    HasScreenshotSettings = true
                },
                new()
                {
                    Action = SharedToolbarAction.Timer,
                    FloatingId = "builtin.timer",
                    BoardId = "board.timer",
                    LocalizationKey = "QuickPanel_Timer",
                    Description = "计时器",
                    IconName = "timer",
                    Category = ToolbarCategories.Teaching,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.RandomDraw,
                    FloatingId = "builtin.randomDraw",
                    BoardId = "board.randomDraw",
                    LocalizationKey = "Tools_RandomDraw",
                    Description = "随机抽",
                    IconName = "random-draw",
                    Category = ToolbarCategories.Teaching,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.SingleDraw,
                    FloatingId = "builtin.singleDraw",
                    BoardId = "board.singleDraw",
                    LocalizationKey = "QuickPanel_SingleDraw",
                    Description = "单次抽",
                    IconName = "single-draw",
                    Category = ToolbarCategories.Teaching,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.MiniWhiteboard,
                    FloatingId = "builtin.miniWhiteboard",
                    BoardId = "board.miniWhiteboard",
                    LocalizationKey = "FloatingBar_MiniWhiteboard",
                    Description = "小白板",
                    IconName = "mini-whiteboard",
                    Category = ToolbarCategories.System,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Manual,
                    FloatingId = "builtin.manual",
                    BoardId = "board.manual",
                    LocalizationKey = "Tools_Manual",
                    Description = "使用指南",
                    IconName = "manual",
                    Category = ToolbarCategories.Teaching,
                    FloatingOpensUi = true
                },
                new()
                {
                    Action = SharedToolbarAction.Settings,
                    FloatingId = "builtin.settings",
                    BoardId = "board.settings",
                    LocalizationKey = "Settings_Title",
                    Description = "设置",
                    IconName = "settings",
                    Category = ToolbarCategories.System,
                    FloatingOpensUi = true
                }
            };

        public static IEnumerable<IToolbarItem> CreateFloatingItems()
        {
            return Definitions
                .Where(definition => !string.IsNullOrEmpty(definition.FloatingId))
                .Select(definition => new SharedFloatingToolItem(definition));
        }

        public static IEnumerable<IBoardToolbarItem> CreateBoardItems()
        {
            return Definitions
                .Where(definition => !string.IsNullOrEmpty(definition.BoardId))
                .Select(definition => new SharedBoardToolItem(definition));
        }

        public static bool IsLibraryVisible(string id)
        {
            var definition = Definitions.FirstOrDefault(candidate =>
                string.Equals(candidate.FloatingId, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.BoardId, id, StringComparison.OrdinalIgnoreCase));
            return definition == null || !definition.HiddenFromLibrary;
        }
    }

    internal sealed class SharedFloatingToolItem : ToolbarImageButtonItemBase
    {
        private readonly SharedToolbarComponentDefinition _definition;
        private readonly bool _groupedMember;
        private readonly bool _integratedEraser;
        private readonly bool _temporaryWhenActive;

        public SharedFloatingToolItem(SharedToolbarComponentDefinition definition)
            : this(definition, false, false, false)
        {
        }

        public SharedFloatingToolItem(
            SharedToolbarComponentDefinition definition,
            bool groupedMember,
            bool integratedEraser,
            bool temporaryWhenActive = false)
        {
            _definition = definition;
            _groupedMember = groupedMember;
            _integratedEraser = integratedEraser;
            _temporaryWhenActive = temporaryWhenActive;
        }

        public override string Id => _definition.FloatingId;
        public override string LocalizationKey => _definition.LocalizationKey;
        public override string LabelLocalizationKey =>
            _definition.FloatingLabelKey ?? _definition.LocalizationKey;
        public override string Description => _definition.Description;
        public override string Category => _definition.Category;
        public override string IconGlyph =>
            ToolbarSvgIcons.GetOriginalGlyph(_definition.FloatingIconName ?? _definition.IconName);
        public override string IconGeometry =>
            ToolbarSvgIcons.Current(_definition.FloatingIconName ?? _definition.IconName);
        public override bool DefaultShowSeparateBorder => _definition.FloatingShowSeparateBorder;
        public override bool DefaultPreventHideOnDragClick => _definition.FloatingPreventHideOnDragClick;
        public override bool DefaultRedStyleIcon => _definition.Action == SharedToolbarAction.Clear;
        public override bool DefaultRedStyleText => _definition.Action == SharedToolbarAction.Clear;
        protected override bool OpensUiOnClick => _definition.FloatingOpensUi;
        public override Func<FrameworkElement> CustomSettingsPanelFactory => _definition.Action switch
        {
            SharedToolbarAction.Screenshot => ScreenshotSettingsPanelBuilder.Build,
            SharedToolbarAction.MiniWhiteboard => MiniWhiteboardSettingsPanelBuilder.Build,
            _ => null
        };

        public override ToolbarRuleset DefaultHidingRuleset
        {
            get
            {
                var ruleset = _definition.Action == SharedToolbarAction.Clear
                    ? ToolbarRuleset.HasInkOnly()
                    : _definition.FloatingAnnotationOnly
                        ? ToolbarRuleset.AnnotationOnly()
                        : ToolbarRuleset.AlwaysShow();
                return _definition.FloatingHideOnCollapsed ? ruleset.WithHideOnCollapsed() : ruleset;
            }
        }

        public SharedFloatingToolItem WithGroupMode(bool groupedMember, bool integratedEraser)
            => WithGroupMode(groupedMember, integratedEraser, false);

        public SharedFloatingToolItem WithGroupMode(
            bool groupedMember,
            bool integratedEraser,
            bool temporaryWhenActive)
            => _groupedMember == groupedMember
               && _integratedEraser == integratedEraser
               && _temporaryWhenActive == temporaryWhenActive
                ? this
                : new SharedFloatingToolItem(_definition, groupedMember, integratedEraser, temporaryWhenActive);

        protected override void OnClick(IToolbarHost host, object sender, MouseButtonEventArgs e)
            => SharedToolbarActions.Execute(_definition.Action, host.Window, true, sender, e);

        protected override void AfterBuild(IToolbarHost host, ToolbarImageButton view)
        {
            if (_definition.PenVariant.HasValue
                && (_groupedMember || _definition.PenVariant.Value != 0))
            {
                ToolGroupViewProperties.SetPenVariant(view, _definition.PenVariant.Value);
            }
            if (_integratedEraser)
            {
                ToolGroupViewProperties.SetIntegratedEraser(view, true);
                view.Label = Strings.GetString("Board_Eraser") ?? view.Label;
            }
            else if (_definition.EraserVariant.HasValue)
            {
                ToolGroupViewProperties.SetEraserVariant(view, _definition.EraserVariant.Value);
            }
            if (_groupedMember
                && _definition.Action == SharedToolbarAction.Pen
                && _definition.PenVariant == 0)
            {
                view.Label = Strings.GetString("Board_WritingPen") ?? view.Label;
            }
            if (_temporaryWhenActive)
            {
                ToolGroupViewProperties.SetTemporaryWhenActive(view, true);
            }

            SharedToolbarActions.AfterBuildFloating(_definition.Action, host.Window, view);
        }
    }

    internal sealed class SharedBoardToolItem : BoardToolbarImageButtonItemBase
    {
        private readonly SharedToolbarComponentDefinition _definition;
        private readonly bool _videoBooth;
        private readonly bool _groupedMember;
        private readonly bool _integratedEraser;
        private readonly bool _temporaryWhenActive;

        public SharedBoardToolItem(
            SharedToolbarComponentDefinition definition,
            bool videoBooth = false,
            bool groupedMember = false,
            bool integratedEraser = false,
            bool temporaryWhenActive = false)
        {
            _definition = definition;
            _videoBooth = videoBooth;
            _groupedMember = groupedMember;
            _integratedEraser = integratedEraser;
            _temporaryWhenActive = temporaryWhenActive;
        }

        public override string Id => _definition.BoardId;
        public override string LocalizationKey => _definition.LocalizationKey;
        public override string DisplayName => Strings.GetString(LabelLocalizationKey) ?? LocalizationKey;
        public override string LabelLocalizationKey =>
            _videoBooth
                ? _definition.VideoBoothLabelKey ?? _definition.BoardLabelKey ?? _definition.LocalizationKey
                : _definition.BoardLabelKey ?? _definition.LocalizationKey;
        public override string Description => _definition.Description;
        public override string Category => _definition.Category;
        public override string IconGlyph =>
            ToolbarSvgIcons.GetOriginalGlyph(_videoBooth
                ? _definition.VideoBoothIconName ?? _definition.BoardIconName ?? _definition.IconName
                : _definition.BoardIconName ?? _definition.IconName);
        public override string IconGeometry =>
            ToolbarSvgIcons.Current(_videoBooth
                ? _definition.VideoBoothIconName ?? _definition.BoardIconName ?? _definition.IconName
                : _definition.BoardIconName ?? _definition.IconName);
        public override ButtonPosition DefaultPosition => _definition.BoardDefaultPosition;
        public override bool DefaultRedStyleIcon => _definition.Action == SharedToolbarAction.Clear;
        public override bool DefaultRedStyleText => _definition.Action == SharedToolbarAction.Clear;
        public override Func<FrameworkElement> CustomSettingsPanelFactory => _definition.Action switch
        {
            SharedToolbarAction.Screenshot => ScreenshotSettingsPanelBuilder.Build,
            SharedToolbarAction.MiniWhiteboard => MiniWhiteboardSettingsPanelBuilder.Build,
            _ => null
        };

        public SharedBoardToolItem ForScope(bool videoBooth)
            => _videoBooth == videoBooth
                ? this
                : new SharedBoardToolItem(_definition, videoBooth, _groupedMember, _integratedEraser, _temporaryWhenActive);

        public SharedBoardToolItem WithGroupMode(bool groupedMember, bool integratedEraser)
            => WithGroupMode(groupedMember, integratedEraser, false);

        public SharedBoardToolItem WithGroupMode(
            bool groupedMember,
            bool integratedEraser,
            bool temporaryWhenActive)
            => _groupedMember == groupedMember
               && _integratedEraser == integratedEraser
               && _temporaryWhenActive == temporaryWhenActive
                ? this
                : new SharedBoardToolItem(_definition, _videoBooth, groupedMember, integratedEraser, temporaryWhenActive);

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => SharedToolbarActions.Execute(_definition.Action, host.Window, false, sender, e);

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
        {
            if (_definition.PenVariant.HasValue
                && (_groupedMember || _definition.PenVariant.Value != 0))
            {
                ToolGroupViewProperties.SetPenVariant(view, _definition.PenVariant.Value);
            }
            if (_integratedEraser)
            {
                ToolGroupViewProperties.SetIntegratedEraser(view, true);
                view.Label = Strings.GetString("Board_Eraser") ?? view.Label;
            }
            else if (_definition.EraserVariant.HasValue)
            {
                ToolGroupViewProperties.SetEraserVariant(view, _definition.EraserVariant.Value);
            }
            if (_groupedMember
                && _definition.Action == SharedToolbarAction.Pen
                && _definition.PenVariant == 0)
            {
                view.Label = Strings.GetString("Board_WritingPen") ?? view.Label;
            }
            if (_temporaryWhenActive)
            {
                ToolGroupViewProperties.SetTemporaryWhenActive(view, true);
            }

            SharedToolbarActions.AfterBuildBoard(_definition.Action, Id, host, view);
        }
    }

    internal static class SharedToolbarActions
    {
        public static void Execute(
            SharedToolbarAction action,
            MainWindow window,
            bool floating,
            object sender,
            MouseButtonEventArgs e)
        {
            if (window == null) return;

            switch (action)
            {
                case SharedToolbarAction.Select:
                    if (sender is FrameworkElement selectTarget)
                        window.SetSelectionOptionsPopupPlacementTarget(selectTarget);
                    if (floating) window.SymbolIconSelect_MouseUp(sender, e);
                    else window.SelectTool();
                    break;
                case SharedToolbarAction.Pen:
                    if (ToolGroupViewProperties.TryGetPenVariant(sender as DependencyObject) is int penVariant)
                    {
                        if (floating)
                            window.PenVariantIcon_Click(penVariant, sender, e);
                        else
                            window.SelectBoardPenVariant(penVariant, sender as FrameworkElement);
                    }
                    else if (floating)
                    {
                        window.PenIcon_Click(sender, e);
                    }
                    else
                    {
                        window.SelectPen();
                    }
                    break;
                case SharedToolbarAction.Roaming:
                    if (sender is FrameworkElement roamingTarget)
                        window.SetBoardRoamingPopupPlacementTarget(roamingTarget);
                    window.SelectRoaming();
                    break;
                case SharedToolbarAction.Eraser:
                    if (sender is DependencyObject eraserView
                        && ToolGroupViewProperties.GetIntegratedEraser(eraserView))
                    {
                        window.HandleIntegratedEraserClick(sender as FrameworkElement, e);
                    }
                    else if (floating)
                    {
                        window.EraserVariantIcon_Click(0, sender as FrameworkElement, e);
                    }
                    else
                    {
                        window.SelectBoardEraserVariant(0, sender as FrameworkElement);
                    }
                    break;
                case SharedToolbarAction.StrokeEraser:
                    if (floating)
                    {
                        window.EraserVariantIcon_Click(1, sender as FrameworkElement, e);
                    }
                    else
                    {
                        window.SelectBoardEraserVariant(1, sender as FrameworkElement);
                    }
                    break;
                case SharedToolbarAction.Shape:
                    if (floating) window.ImageDrawShape_MouseUp(sender, e);
                    else window.SelectShape();
                    break;
                case SharedToolbarAction.Undo:
                    if (!window.ConsumeUndoLongPressClick()) return;
                    window.SymbolIconUndo_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Redo:
                    window.SymbolIconRedo_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Clear:
                    window.SymbolIconDelete_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.InkFreeze:
                    if (floating) window.ToggleFreezeMode_MouseUp(sender, e);
                    else window.ToggleInkFreeze();
                    break;
                case SharedToolbarAction.Gesture:
                    if (floating) window.TwoFingerGestureBorder_MouseUp(sender, e);
                    else window.ToggleGesture();
                    break;
                case SharedToolbarAction.Tools:
                    window.SymbolIconTools_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.InsertImage:
                    window.InsertImageOptions_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Save:
                    window.SaveInkCanvasStrokesFromToolbar();
                    break;
                case SharedToolbarAction.Open:
                    _ = window.OpenInkCanvasStrokesFromToolbarAsync();
                    break;
                case SharedToolbarAction.Replay:
                    window.GridInkReplayButton_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Screenshot:
                    window.SymbolIconScreenshot_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Timer:
                    window.ImageCountdownTimer_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.RandomDraw:
                    window.SymbolIconRand_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.SingleDraw:
                    window.SymbolIconRandOne_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.MiniWhiteboard:
                    window.ToggleMiniWhiteboard();
                    break;
                case SharedToolbarAction.Manual:
                    window.OperatingGuideWindowIcon_MouseUp(sender, e);
                    break;
                case SharedToolbarAction.Settings:
                    window.SymbolIconSettings_Click(sender, e);
                    break;
            }
        }

        public static void AfterBuildFloating(
            SharedToolbarAction action,
            MainWindow window,
            ToolbarImageButton view)
        {
            if (window == null) return;

            switch (action)
            {
                case SharedToolbarAction.Pen:
                    window.AttachPenIconView(view);
                    break;
                case SharedToolbarAction.Select:
                    window.AttachSymbolIconSelect(view);
                    break;
                case SharedToolbarAction.Roaming:
                    window.AttachRoamingIconView(view);
                    break;
                case SharedToolbarAction.Eraser:
                    window.AttachEraserIcon(view);
                    break;
                case SharedToolbarAction.StrokeEraser:
                    window.AttachEraserByStrokesIcon(view);
                    break;
                case SharedToolbarAction.Shape:
                    window.AttachShapeDrawBtn(view);
                    break;
                case SharedToolbarAction.Undo:
                    window.AttachSymbolIconUndo(view);
                    view.SetBinding(UIElement.IsEnabledProperty,
                        new Binding(nameof(MainWindow.IsUndoEnabled)) { Source = window });
                    break;
                case SharedToolbarAction.Redo:
                    window.AttachSymbolIconRedo(view);
                    view.SetBinding(UIElement.IsEnabledProperty,
                        new Binding(nameof(MainWindow.IsRedoEnabled)) { Source = window });
                    break;
                case SharedToolbarAction.Clear:
                    window.AttachSymbolIconDelete(view);
                    break;
                case SharedToolbarAction.InkFreeze:
                    window.AttachInkFreezeBtn(view);
                    break;
                case SharedToolbarAction.Gesture:
                    window.AttachGestureBtn(view);
                    break;
                case SharedToolbarAction.Tools:
                    window.AttachToolsBtn(view);
                    break;
                case SharedToolbarAction.MiniWhiteboard:
                    window.AttachMiniWhiteboardBtn(view);
                    break;
            }
        }

        public static void AfterBuildBoard(
            SharedToolbarAction action,
            string id,
            IBoardToolbarHost host,
            BoardToolbarButton view)
        {
            host?.RegisterView(id, view);
            var window = host?.Window;
            switch (action)
            {
                case SharedToolbarAction.Pen:
                    window?.UpdateBoardPenIconColor();
                    break;
                case SharedToolbarAction.Undo:
                    if (window != null)
                        view.SetBinding(BoardToolbarButton.IsEnabledBindingProperty,
                            new Binding(nameof(MainWindow.IsUndoEnabled)) { Source = window });
                    break;
                case SharedToolbarAction.Redo:
                    if (window != null)
                        view.SetBinding(BoardToolbarButton.IsEnabledBindingProperty,
                            new Binding(nameof(MainWindow.IsRedoEnabled)) { Source = window });
                    break;
                case SharedToolbarAction.InkFreeze:
                    window?.AttachBoardInkFreezeBtn(view);
                    break;
            }
        }
    }

    internal static class MiniWhiteboardSettingsPanelBuilder
    {
        public static FrameworkElement Build()
        {
            var settings = SettingsManager.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();
            var dict = new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/InkCanvasForClass;component/Controls/Toolbar/FloatingToolbar/Items/MiniWhiteboardSettingsPanel.xaml",
                    UriKind.Absolute)
            };
            var template = dict["MiniWhiteboardSettingsPanelTemplate"] as DataTemplate;
            if (template == null) return new StackPanel();
            var panel = (StackPanel)template.LoadContent();

            var enableCard = (Ink_Canvas.Controls.LabeledSettingsCard)panel.FindName("EnableCard");
            var syncPptCard = (Ink_Canvas.Controls.LabeledSettingsCard)panel.FindName("SyncPptCard");
            var sizeText = (TextBlock)panel.FindName("SizeText");
            var widthSlider = (Slider)panel.FindName("WidthSlider");
            var heightSlider = (Slider)panel.FindName("HeightSlider");
            var opacityText = (TextBlock)panel.FindName("OpacityText");
            var opacitySlider = (Slider)panel.FindName("OpacitySlider");

            enableCard.IsOn = settings.IsEnabled;
            syncPptCard.IsOn = settings.SyncWithPPTPages;
            widthSlider.Value = settings.DefaultWidth;
            heightSlider.Value = settings.DefaultHeight;
            opacitySlider.Value = settings.DefaultOpacity;

            UpdateSizeText();
            UpdateOpacityText();

            enableCard.Toggled += (_, _) =>
            {
                SettingsManager.Settings.MiniWhiteboard.IsEnabled = enableCard.IsOn;
                SettingsManager.SaveSettingsToFile();
            };
            syncPptCard.Toggled += (_, _) =>
            {
                SettingsManager.Settings.MiniWhiteboard.SyncWithPPTPages = syncPptCard.IsOn;
                SettingsManager.SaveSettingsToFile();
            };
            widthSlider.ValueChanged += (_, _) =>
            {
                UpdateSizeText();
                SettingsManager.Settings.MiniWhiteboard.DefaultWidth = widthSlider.Value;
                SettingsManager.SaveSettingsToFile();
            };
            heightSlider.ValueChanged += (_, _) =>
            {
                UpdateSizeText();
                SettingsManager.Settings.MiniWhiteboard.DefaultHeight = heightSlider.Value;
                SettingsManager.SaveSettingsToFile();
            };
            opacitySlider.ValueChanged += (_, _) =>
            {
                UpdateOpacityText();
                SettingsManager.Settings.MiniWhiteboard.DefaultOpacity = opacitySlider.Value;
                SettingsManager.SaveSettingsToFile();
            };

            return panel;

            void UpdateSizeText()
            {
                sizeText.Text = $"{(int)widthSlider.Value} × {(int)heightSlider.Value}";
            }

            void UpdateOpacityText()
            {
                opacityText.Text = $"{Math.Round(opacitySlider.Value * 100):0}%";
            }
        }
    }
}
