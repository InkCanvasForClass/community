using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 设置页基类：替代旧的 iNKORE `ui:Page`。
    /// 统一提供「标题 + 描述 + 可滚动内容区」，页面本身只写内容，不再各自重复 ScrollViewer/Margin/MaxWidth。
    /// </summary>
    public class SettingsPage : ContentControl
    {
        /// <summary>
        /// 需要从窗口级 hc:Theme 搬到页面资源的原生控件类型。
        /// App 级先合并了 iNKORE ThemeResources，Frame 里的页面默认会拿到 iNKORE 控件样式
        /// （浅色下白字/白底）；HandySettingsWindow 捕获 hc 的隐式样式后，页面初始化时
        /// 放进自己的 Resources，优先于 App 级生效。
        /// </summary>
        private static readonly Type[] ThemedControlTypes =
        {
            typeof(Button), typeof(TextBox), typeof(ComboBox),
            typeof(CheckBox), typeof(RadioButton), typeof(ToggleButton),
            typeof(Slider), typeof(ProgressBar), typeof(ListBox), typeof(ListView)
        };

        private static readonly Dictionary<Type, Style> ThemedControlStyles = new Dictionary<Type, Style>();

        internal static void CaptureControlStyles(FrameworkElement source)
        {
            ThemedControlStyles.Clear();
            foreach (var type in ThemedControlTypes)
            {
                if (source.TryFindResource(type) is Style style)
                {
                    ThemedControlStyles[type] = style;
                }
            }
        }

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(object), typeof(SettingsPage), new PropertyMetadata(null));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(object), typeof(SettingsPage), new PropertyMetadata(null));

        public static readonly DependencyProperty FillViewportProperty = DependencyProperty.Register(
            nameof(FillViewport), typeof(bool), typeof(SettingsPage), new PropertyMetadata(false));

        public static readonly DependencyProperty IsEmbeddedProperty = DependencyProperty.Register(
            nameof(IsEmbedded), typeof(bool), typeof(SettingsPage), new PropertyMetadata(false));

        static SettingsPage()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsPage), new FrameworkPropertyMetadata(typeof(SettingsPage)));
        }

        /// <summary>模板里的滚动容器，供页面（如插件页触摸手势）访问。</summary>
        protected ScrollViewer PageScrollViewer => GetTemplateChild("PART_ScrollViewer") as ScrollViewer;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (PageScrollViewer is ScrollViewer scrollViewer)
            {
                ScrollViewerPanningHelper.SetIsMouseWheelScrollEnabled(scrollViewer, true);
            }
        }

        public object Title
        {
            get => GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public object Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        /// <summary>
        /// 视口模式：为 true 时页面高度固定为视口高度（外层不再整体滚动），
        /// 标题/描述下方的内容区占满剩余高度，供依赖 * 行/列的布局（分栏、内部滚动、底部固定按钮）使用。
        /// 默认 false，保持「自然高度 + 整页滚动」。
        /// </summary>
        public bool FillViewport
        {
            get => (bool)GetValue(FillViewportProperty);
            set => SetValue(FillViewportProperty, value);
        }

        /// <summary>
        /// 作为页内 Tab 的子页使用：隐藏页面标题/描述并去掉外层留白，由宿主页统一展示标题和 Tab。
        /// </summary>
        public bool IsEmbedded
        {
            get => (bool)GetValue(IsEmbeddedProperty);
            set => SetValue(IsEmbeddedProperty, value);
        }

        /// <summary>
        /// WPF 的隐式样式只按元素的“精确类型”查找，页面类型是 SettingsPage 的派生类，
        /// 因此 App 资源里 TargetType=SettingsPage 的隐式样式不会自动落到各页面上。
        /// 这里在初始化时显式套用一次，页面 XAML 就不用逐页写 Style。
        /// </summary>
        private static HandyControl.Themes.Theme _sharedSessionTheme;
        private ResourceDictionary _surfaceDictionary;

        private static HandyControl.Themes.Theme GetOrCreateSharedTheme() =>
            _sharedSessionTheme ??= new HandyControl.Themes.Theme();

        internal void AttachSharedTheme()
        {
            var shared = GetOrCreateSharedTheme();
            bool hasShared = false;
            for (int i = Resources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                if (Resources.MergedDictionaries[i] is HandyControl.Themes.Theme existing)
                {
                    if (ReferenceEquals(existing, shared))
                        hasShared = true;
                    else
                        Resources.MergedDictionaries.RemoveAt(i);
                }
            }
            if (!hasShared)
            {
                Resources.MergedDictionaries.Insert(0, shared);
            }
        }

        internal void DetachSharedTheme()
        {
            for (int i = Resources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                if (Resources.MergedDictionaries[i] is HandyControl.Themes.Theme)
                    Resources.MergedDictionaries.RemoveAt(i);
            }
            if (_surfaceDictionary != null)
            {
                Resources.MergedDictionaries.Remove(_surfaceDictionary);
                _surfaceDictionary = null;
            }
        }

        internal static void ReleaseSharedTheme()
        {
            _sharedSessionTheme = null;
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            if (Style == null && Template == null)
            {
                Style = TryFindResource(typeof(SettingsPage)) as Style;
            }

            // Frame 里的页面解析不到窗口级 hc:Theme，hc:ComboBox 等控件会退化成系统默认样式。
            // 整个设置窗口会话共享同一个 HandyControl.Themes.Theme 实例，避免每页各自复制一份完整主题字典。
            AttachSharedTheme();

            // 低透明度控件表面：放在 hc:Theme 之后（后加入的合并字典优先），
            // 输入框/按钮/下拉框的背景就会透出窗口后面的 Mica。
            _surfaceDictionary = HandyChromeSurfaceResources.Create(
                HandyChromeSurfaceResources.CurrentIsDark);
            Resources.MergedDictionaries.Add(_surfaceDictionary);

            // 下拉框磨砂玻璃：打开时模糊页面，下拉层用半透明画刷透出模糊内容。
            SettingsComboBoxDropDown.Attach(this);

            // 首下触摸由 GlobalTouchInput 统一处理，不再给每种控件单独挂触摸适配。

            foreach (var pair in ThemedControlStyles)
            {
                if (!Resources.Contains(pair.Key))
                {
                    Resources[pair.Key] = pair.Value;
                }
            }
        }
    }

    /// <summary>
    /// 设置卡片：替代旧的 iNKORE `ui:SettingsCard`。
    /// 布局 = 图标 + 标题/描述 + 右侧操作内容；<see cref="IsClickEnabled"/> 为 true 时整卡片可点。
    /// </summary>
    public class SettingsCard : ContentControl
    {
        public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
            nameof(Header), typeof(object), typeof(SettingsCard), new PropertyMetadata(null));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(object), typeof(SettingsCard), new PropertyMetadata(null));

        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(string), typeof(SettingsCard),
            new PropertyMetadata(null, OnIconChanged));

        private static readonly DependencyPropertyKey HasIconPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasIcon), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty HasIconProperty = HasIconPropertyKey.DependencyProperty;

        public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.Register(
            nameof(HeaderIcon), typeof(object), typeof(SettingsCard),
            new PropertyMetadata(null, OnHeaderIconChanged));

        private static readonly DependencyPropertyKey HasHeaderIconPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasHeaderIcon), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty HasHeaderIconProperty = HasHeaderIconPropertyKey.DependencyProperty;

        public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
            nameof(IconSize), typeof(double), typeof(SettingsCard), new PropertyMetadata(20.0));

        public static readonly DependencyProperty IsClickEnabledProperty = DependencyProperty.Register(
            nameof(IsClickEnabled), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty ContentBelowProperty = DependencyProperty.Register(
            nameof(ContentBelow), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty IsExpanderItemProperty = DependencyProperty.Register(
            nameof(IsExpanderItem), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty ShowBottomSeparatorProperty = DependencyProperty.Register(
            nameof(ShowBottomSeparator), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        private static readonly DependencyPropertyKey IsCompactPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsCompact), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false));

        public static readonly DependencyProperty IsCompactProperty = IsCompactPropertyKey.DependencyProperty;

        /// <summary>卡片宽度低于该值时自动把内容换到标题下方（避免标题/描述被压扁）。</summary>
        public static double CompactThreshold { get; set; } = 360;

        static SettingsCard()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsCard), new FrameworkPropertyMetadata(typeof(SettingsCard)));
        }

        public object Header
        {
            get => GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public object Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        /// <summary>Segoe Fluent Icons 字形，例如 `&#xE823;`；由 <see cref="SettingsIcons"/> 提供常用常量。</summary>
        public string Icon
        {
            get => (string)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public bool HasIcon => (bool)GetValue(HasIconProperty);

        /// <summary>自定义图标内容（图片或任意元素）；与 <see cref="Icon"/> 二选一，非空时优先显示。</summary>
        public object HeaderIcon
        {
            get => GetValue(HeaderIconProperty);
            set => SetValue(HeaderIconProperty, value);
        }

        public bool HasHeaderIcon => (bool)GetValue(HasHeaderIconProperty);

        public double IconSize
        {
            get => (double)GetValue(IconSizeProperty);
            set => SetValue(IconSizeProperty, value);
        }

        public bool IsClickEnabled
        {
            get => (bool)GetValue(IsClickEnabledProperty);
            set => SetValue(IsClickEnabledProperty, value);
        }

        /// <summary>内容放到标题下方并横向铺满（适合校准面板等大面积内容），默认放在右侧。</summary>
        public bool ContentBelow
        {
            get => (bool)GetValue(ContentBelowProperty);
            set => SetValue(ContentBelowProperty, value);
        }

        /// <summary>由 SettingsExpander 设置：作为展开区子项时去掉卡片边框/底色。</summary>
        public bool IsExpanderItem
        {
            get => (bool)GetValue(IsExpanderItemProperty);
            set => SetValue(IsExpanderItemProperty, value);
        }

        /// <summary>由 SettingsExpander 设置：在子项底部画一条分隔线（最后一项不画）。</summary>
        public bool ShowBottomSeparator
        {
            get => (bool)GetValue(ShowBottomSeparatorProperty);
            set => SetValue(ShowBottomSeparatorProperty, value);
        }

        /// <summary>卡片当前是否因过窄而使用上下布局（由实际宽度自动计算）。</summary>
        public bool IsCompact => (bool)GetValue(IsCompactProperty);

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);

            bool compact = ActualWidth > 0 && ActualWidth < CompactThreshold;
            if (compact != IsCompact)
            {
                SetValue(IsCompactPropertyKey, compact);
            }
        }

        /// <summary>整卡片点击事件（兼容旧 ui:SettingsCard 的 Click 写法）。</summary>
        public event RoutedEventHandler Click;

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Click?.Invoke(this, new RoutedEventArgs());
        }

        private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var card = (SettingsCard)d;
            card.SetValue(HasIconPropertyKey, !string.IsNullOrEmpty(e.NewValue as string));
        }

        private static void OnHeaderIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SettingsCard)d).SetValue(HasHeaderIconPropertyKey, e.NewValue != null);
        }
    }

    /// <summary>
    /// 可展开的设置分组：替代旧的 iNKORE `ui:SettingsExpander`。
    /// 子项写在 <see cref="Items"/> 里（与旧 XAML 的 `ui:SettingsExpander.Items` 形状一致），展开后显示。
    /// </summary>
    public class SettingsExpander : ContentControl
    {
        public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
            nameof(Header), typeof(object), typeof(SettingsExpander), new PropertyMetadata(null));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(object), typeof(SettingsExpander), new PropertyMetadata(null));

        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(string), typeof(SettingsExpander),
            new PropertyMetadata(null, OnIconChanged));

        private static readonly DependencyPropertyKey HasIconPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasIcon), typeof(bool), typeof(SettingsExpander), new PropertyMetadata(false));

        public static readonly DependencyProperty HasIconProperty = HasIconPropertyKey.DependencyProperty;

        public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.Register(
            nameof(HeaderIcon), typeof(object), typeof(SettingsExpander),
            new PropertyMetadata(null, OnHeaderIconChanged));

        private static readonly DependencyPropertyKey HasHeaderIconPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasHeaderIcon), typeof(bool), typeof(SettingsExpander), new PropertyMetadata(false));

        public static readonly DependencyProperty HasHeaderIconProperty = HasHeaderIconPropertyKey.DependencyProperty;

        public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
            nameof(IsExpanded), typeof(bool), typeof(SettingsExpander), new PropertyMetadata(false, OnIsExpandedChanged));

        private readonly ObservableCollection<object> _items = new ObservableCollection<object>();
        private DockPanel _headerHost;

        public SettingsExpander()
        {
            _items.CollectionChanged += OnItemsChanged;
        }

        /// <summary>
        /// 头部右侧的开关决定分组是否展开：单向绑定，开关只影响展开状态，
        /// 手动展开/收起不会反过来改变开关。
        /// </summary>
        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);

            if (oldContent is Switch)
            {
                BindingOperations.ClearBinding(this, IsExpandedProperty);
            }

            if (newContent is Switch toggle)
            {
                BindingOperations.SetBinding(this, IsExpandedProperty, new Binding(nameof(Switch.IsOn))
                {
                    Source = toggle,
                    Mode = BindingMode.OneWay
                });
            }
        }

        private void OnHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

            // 用 SetCurrentValue 保留开关到 IsExpanded 的单向绑定；直接赋值会把绑定清掉。
            SetCurrentValue(IsExpandedProperty, !IsExpanded);
            e.Handled = true;
        }

        /// <summary>点击头部里的开关、按钮、下拉框等交互控件时交给控件自己处理，不要顺带折叠分组。</summary>
        private bool IsInteractiveSource(DependencyObject source)
        {
            while (source != null && !ReferenceEquals(source, _headerHost))
            {
                if (source is ButtonBase || source is TextBoxBase || source is PasswordBox ||
                    source is ComboBox || source is Selector || source is RangeBase || source is Thumb)
                {
                    return true;
                }

                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            return false;
        }

        private void OnItemsChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            UpdateItemSeparators();
            ScheduleDecorateGeneratedItems();
        }

        private void UpdateItemSeparators()
        {
            var cards = new List<SettingsCard>();
            foreach (var item in _items)
            {
                if (item is SettingsCard card) cards.Add(card);
            }

            ApplyCardSeparators(cards);
        }

        /// <summary>
        /// 只有多张卡片之间才画横线。按实际卡片数量计算，避免 Items 里混入非卡片项时
        /// 最后一张卡也被标成“还有下一项”，从而在底部多出一条横线。
        /// </summary>
        private static void ApplyCardSeparators(IReadOnlyList<SettingsCard> cards)
        {
            for (var i = 0; i < cards.Count; i++)
            {
                cards[i].IsExpanderItem = true;
                cards[i].ShowBottomSeparator = i < cards.Count - 1;
            }
        }

        private void OnItemsHostStatusChanged(object sender, EventArgs e)
        {
            if (_itemsHost?.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            {
                ScheduleDecorateGeneratedItems();
            }
        }

        private void ScheduleDecorateGeneratedItems()
        {
            Dispatcher.BeginInvoke(new Action(DecorateGeneratedItemContainers), DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 展开区子项是数据对象（由 <see cref="ItemTemplate"/> 生成 <see cref="SettingsCard"/>）时，
        /// 真正的卡片在模板容器里，<see cref="UpdateItemSeparators"/> 拿不到，需要在这里补标记，
        /// 否则这些卡片会继续带自己的圆角边框，而不是横线分隔。
        /// </summary>
        private void DecorateGeneratedItemContainers()
        {
            if (_itemsHost == null) return;
            var generator = _itemsHost.ItemContainerGenerator;
            var cards = new List<SettingsCard>();
            for (var i = 0; i < _items.Count; i++)
            {
                var card = _items[i] as SettingsCard;
                if (card == null)
                {
                    var container = generator.ContainerFromIndex(i) as DependencyObject;
                    card = container == null ? null : FindSettingsCard(container);
                }

                if (card != null) cards.Add(card);
            }

            ApplyCardSeparators(cards);
        }

        private static SettingsCard FindSettingsCard(DependencyObject root)
        {
            if (root == null) return null;
            if (root is SettingsCard card) return card;
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var found = FindSettingsCard(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }

            return null;
        }

        static SettingsExpander()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsExpander), new FrameworkPropertyMetadata(typeof(SettingsExpander)));
        }

        public object Header
        {
            get => GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public object Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        public string Icon
        {
            get => (string)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public bool HasIcon => (bool)GetValue(HasIconProperty);

        /// <summary>自定义图标内容（图片或任意元素）；与 <see cref="Icon"/> 二选一，非空时优先显示。</summary>
        public object HeaderIcon
        {
            get => GetValue(HeaderIconProperty);
            set => SetValue(HeaderIconProperty, value);
        }

        public bool HasHeaderIcon => (bool)GetValue(HasHeaderIconProperty);

        public bool IsExpanded
        {
            get => (bool)GetValue(IsExpandedProperty);
            set => SetValue(IsExpandedProperty, value);
        }

        /// <summary>展开时触发（兼容旧 ui:SettingsExpander 的 Expanded 事件）。</summary>
        public event EventHandler Expanded;

        private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SettingsExpander expander && (bool)e.NewValue)
            {
                expander.Expanded?.Invoke(expander, EventArgs.Empty);
            }
        }

        public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
            nameof(ItemTemplate), typeof(object), typeof(SettingsExpander),
            new PropertyMetadata(null, OnItemTemplateChanged));

        private ItemsControl _itemsHost;
        private object _itemTemplate;

        /// <summary>展开区子项的模板：既接受 DataTemplate，也接受 DataTemplateSelector（旧 XAML 两种写法都有）。</summary>
        public object ItemTemplate
        {
            get => GetValue(ItemTemplateProperty);
            set => SetValue(ItemTemplateProperty, value);
        }

        private static void OnItemTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var expander = (SettingsExpander)d;
            expander._itemTemplate = e.NewValue;
            expander.ApplyItemTemplate();
        }

        private void ApplyItemTemplate()
        {
            if (_itemsHost == null) return;

            _itemsHost.ItemTemplate = _itemTemplate as DataTemplate;
            _itemsHost.ItemTemplateSelector = _itemTemplate as DataTemplateSelector;
        }

        /// <summary>展开区的子项（通常是若干 <see cref="SettingsCard"/>）。</summary>
        public ObservableCollection<object> Items => _items;

        /// <summary>兼容旧代码：把集合内容作为展开项。</summary>
        public System.Collections.IEnumerable ItemsSource
        {
            get => _items;
            set
            {
                _items.Clear();
                if (value == null) return;
                foreach (var item in value) _items.Add(item);
            }
        }

        private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var expander = (SettingsExpander)d;
            expander.SetValue(HasIconPropertyKey, !string.IsNullOrEmpty(e.NewValue as string));
        }

        private static void OnHeaderIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SettingsExpander)d).SetValue(HasHeaderIconPropertyKey, e.NewValue != null);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            if (_headerHost != null)
            {
                _headerHost.MouseLeftButtonUp -= OnHeaderMouseLeftButtonUp;
            }

            _headerHost = GetTemplateChild("HeaderHost") as DockPanel;
            if (_headerHost != null)
            {
                _headerHost.MouseLeftButtonUp += OnHeaderMouseLeftButtonUp;
            }

            if (GetTemplateChild("PART_Items") is ItemsControl host)
            {
                if (_itemsHost != null && !ReferenceEquals(_itemsHost, host))
                {
                    _itemsHost.ItemContainerGenerator.StatusChanged -= OnItemsHostStatusChanged;
                }
                _itemsHost = host;
                host.ItemsSource = _items;
                host.ItemContainerGenerator.StatusChanged -= OnItemsHostStatusChanged;
                host.ItemContainerGenerator.StatusChanged += OnItemsHostStatusChanged;
                ApplyItemTemplate();
                ScheduleDecorateGeneratedItems();
            }
        }
    }
    /// <summary>
    /// 信息条：替代 iNKORE 的 InfoBar，用于设置页顶部的说明 / 警告提示。
    /// 支持 Title、Message、Severity（Informational/Warning/Success/Error）、IsOpen、IsClosable、IsIconVisible。
    /// </summary>
    public class InfoBar : ContentControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(object), typeof(InfoBar), new PropertyMetadata(null));

        public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
            nameof(Message), typeof(object), typeof(InfoBar), new PropertyMetadata(null));

        public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
            nameof(Severity), typeof(string), typeof(InfoBar), new PropertyMetadata("Informational"));

        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
            nameof(IsOpen), typeof(bool), typeof(InfoBar), new PropertyMetadata(true));

        public static readonly DependencyProperty IsClosableProperty = DependencyProperty.Register(
            nameof(IsClosable), typeof(bool), typeof(InfoBar), new PropertyMetadata(false));

        public static readonly DependencyProperty IsIconVisibleProperty = DependencyProperty.Register(
            nameof(IsIconVisible), typeof(bool), typeof(InfoBar), new PropertyMetadata(true));

        public object Title
        {
            get => GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public object Message
        {
            get => GetValue(MessageProperty);
            set => SetValue(MessageProperty, value);
        }

        /// <summary>Informational / Warning / Success / Error。</summary>
        public string Severity
        {
            get => (string)GetValue(SeverityProperty);
            set => SetValue(SeverityProperty, value);
        }

        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public bool IsClosable
        {
            get => (bool)GetValue(IsClosableProperty);
            set => SetValue(IsClosableProperty, value);
        }

        public bool IsIconVisible
        {
            get => (bool)GetValue(IsIconVisibleProperty);
            set => SetValue(IsIconVisibleProperty, value);
        }

        private Button _closeButton;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            if (_closeButton != null)
            {
                _closeButton.Click -= CloseButton_Click;
                _closeButton = null;
            }

            if (GetTemplateChild("PART_CloseButton") is Button closeButton)
            {
                _closeButton = closeButton;
                closeButton.Click += CloseButton_Click;
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            IsOpen = false;
        }
    }
}
