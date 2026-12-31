using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WPFMediaKit.DirectShow.MediaPlayers;
using DirectShowLib;

namespace WPFMediaKit.DirectShow.Controls
{
    /// <summary>
    /// The VideoCaptureElement is a WPF control that
    /// displays video from a capture device, such as
    /// a web cam.
    /// </summary>
    public class VideoCaptureElement : MediaElementBase
    {
        public VideoCaptureElement()
        {
            CommandBindings.Add(new CommandBinding(ShowPropertyPagesCommand, OnShowPropertyPagesCommand));
        }

        #region DesiredPixelWidth

        public static readonly DependencyProperty DesiredPixelWidthProperty =
            DependencyProperty.Register("DesiredPixelWidth", typeof(int), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(0));

        public int DesiredPixelWidth
        {
            get { return (int)GetValue(DesiredPixelWidthProperty); }
            set { SetValue(DesiredPixelWidthProperty, value); }
        }

        #endregion

        #region DesiredPixelHeight

        public static readonly DependencyProperty DesiredPixelHeightProperty =
            DependencyProperty.Register("DesiredPixelHeight", typeof(int), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(0));

        public int DesiredPixelHeight
        {
            get { return (int)GetValue(DesiredPixelHeightProperty); }
            set { SetValue(DesiredPixelHeightProperty, value); }
        }

        #endregion

        #region FPS

        public static readonly DependencyProperty FPSProperty =
            DependencyProperty.Register("FPS", typeof(int), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(30));

        public int FPS
        {
            get { return (int)GetValue(FPSProperty); }
            set { SetValue(FPSProperty, value); }
        }

        #endregion

        #region Commands
        public static readonly RoutedCommand ShowPropertyPagesCommand = new RoutedCommand();

        private void OnShowPropertyPagesCommand(object sender, ExecutedRoutedEventArgs e)
        {
            ShowPropertyPage();
        }
        #endregion

        #region VideoCaptureSource

        public static readonly DependencyProperty VideoCaptureSourceProperty =
            DependencyProperty.Register("VideoCaptureSource", typeof(string), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata("",
                    new PropertyChangedCallback(OnVideoCaptureSourceChanged)));

        private bool m_sourceChanged;

        public string VideoCaptureSource
        {
            get { return (string)GetValue(VideoCaptureSourceProperty); }
            set { SetValue(VideoCaptureSourceProperty, value); }
        }


        public static readonly DependencyProperty VideoCaptureDeviceProperty =
            DependencyProperty.Register("VideoCaptureDevice", typeof(DsDevice), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(null, new PropertyChangedCallback(OnVideoCaptureSourceChanged)));

        private bool m_DeviceChanged;

        public DsDevice VideoCaptureDevice
        {
            get { return (DsDevice)GetValue(VideoCaptureDeviceProperty); }
            set { SetValue(VideoCaptureDeviceProperty, value); }
        }

        private static void OnVideoCaptureSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VideoCaptureElement)d).OnVideoCaptureSourceChanged(e);
        }

        protected virtual void OnVideoCaptureSourceChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.Property == VideoCaptureSourceProperty)
                m_sourceChanged = true;
            else if (e.Property == VideoCaptureDeviceProperty)
                m_DeviceChanged = true;

            if (HasInitialized)
                PlayerVideoCaptureSource();
        }

        private void PlayerVideoCaptureSource()
        {
            if (m_sourceChanged)
            {
                string videoSource = VideoCaptureSource;
                VideoCapturePlayer.Dispatcher.BeginInvoke((Action)delegate
                {
                    VideoCapturePlayer.VideoCaptureSource = videoSource;
                });
                m_sourceChanged = false;
            }
            else if (m_DeviceChanged)
            {
                DsDevice device = VideoCaptureDevice;
                VideoCapturePlayer.Dispatcher.BeginInvoke((Action)delegate
                {
                    VideoCapturePlayer.VideoCaptureDevice = device;
                });
                m_DeviceChanged = false;
            }

            //Dispatcher.BeginInvoke((Action)delegate
            //{
            if (IsLoaded)
                ExecuteMediaState(LoadedBehavior);
            //else
            //    ExecuteMediaState(UnloadedBehavior);
            //});
        }

        #endregion

        #region EnableSampleGrabbing

        public static readonly DependencyProperty EnableSampleGrabbingProperty =
            DependencyProperty.Register("EnableSampleGrabbing", typeof(bool), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata((bool)false,
                    new PropertyChangedCallback(OnEnableSampleGrabbingChanged)));

        public bool EnableSampleGrabbing
        {
            get { return (bool)GetValue(EnableSampleGrabbingProperty); }
            set { SetValue(EnableSampleGrabbingProperty, value); }
        }

        private static void OnEnableSampleGrabbingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VideoCaptureElement)d).OnEnableSampleGrabbingChanged(e);
        }

        protected virtual void OnEnableSampleGrabbingChanged(DependencyPropertyChangedEventArgs e)
        {
            VideoCapturePlayer.EnableSampleGrabbing = (bool)e.NewValue;
        }

        #endregion

        #region UseYuv

        public static readonly DependencyProperty UseYuvProperty =
            DependencyProperty.Register("UseYuv", typeof(bool), typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata((bool)false,
                    new PropertyChangedCallback(OnUseYuvChanged)));

        public bool UseYuv
        {
            get { return (bool)GetValue(UseYuvProperty); }
            set { SetValue(UseYuvProperty, value); }
        }

        /// <summary>
        /// Handles changes to the UseYuv property.
        /// </summary>
        private static void OnUseYuvChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VideoCaptureElement)d).OnUseYuvChanged(e);
        }

        /// <summary>
        /// Provides derived classes an opportunity to handle changes to the UseYuv property.
        /// </summary>
        protected virtual void OnUseYuvChanged(DependencyPropertyChangedEventArgs e)
        {
        }

        #endregion

        #region Decoder selection

        public static readonly DependencyProperty DisableMjpegAsDefaultProperty =
            DependencyProperty.Register(
                "DisableMjpegAsDefault",
                typeof(bool),
                typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(false, OnDisableMjpegAsDefaultChanged));

        public bool DisableMjpegAsDefault
        {
            get { return (bool)GetValue(DisableMjpegAsDefaultProperty); }
            set { SetValue(DisableMjpegAsDefaultProperty, value); }
        }

        private static void OnDisableMjpegAsDefaultChanged(
            DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var element = (VideoCaptureElement)d;
            if (element.VideoCapturePlayer != null)
                element.VideoCapturePlayer.DisableMjpegAsDefault = (bool)e.NewValue;
        }

        public static readonly DependencyProperty EnableLavDecoderProperty =
            DependencyProperty.Register(
                "EnableLavDecoder",
                typeof(bool),
                typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(false, OnEnableLavDecoderChanged));

        public bool EnableLavDecoder
        {
            get { return (bool)GetValue(EnableLavDecoderProperty); }
            set { SetValue(EnableLavDecoderProperty, value); }
        }

        private static void OnEnableLavDecoderChanged(
            DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var element = (VideoCaptureElement)d;
            if (element.VideoCapturePlayer != null)
                element.VideoCapturePlayer.EnableLavDecoder = (bool)e.NewValue;
        }

        public static readonly DependencyProperty PreferH264Property =
            DependencyProperty.Register(
                "PreferH264",
                typeof(bool),
                typeof(VideoCaptureElement),
                new FrameworkPropertyMetadata(false, OnPreferH264Changed));

        public bool PreferH264
        {
            get { return (bool)GetValue(PreferH264Property); }
            set { SetValue(PreferH264Property, value); }
        }

        private static void OnPreferH264Changed(
            DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var element = (VideoCaptureElement)d;
            if (element.VideoCapturePlayer != null)
                element.VideoCapturePlayer.PreferH264 = (bool)e.NewValue;
        }

        #endregion

        public static readonly DependencyProperty OutputFileNameProperty = DependencyProperty.Register("OutputFileName", typeof(string), typeof(VideoCaptureElement), new FrameworkPropertyMetadata(string.Empty, new PropertyChangedCallback(OnOutputFileNameChanged)));

        protected static void OnOutputFileNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VideoCaptureElement)d).OnOutputFileNameChanged(e);
        }

        protected virtual void OnOutputFileNameChanged(DependencyPropertyChangedEventArgs e)
        {
            this.VideoCapturePlayer.FileName = (string)e.NewValue;
        }

        public string OutputFileName
        {
            get { return (string)GetValue(OutputFileNameProperty); }
            set { SetValue(OutputFileNameProperty, value); }
        }

        #region FileName



        #endregion

        public override void EndInit()
        {
            SetParameters();
            PlayerVideoCaptureSource();
            base.EndInit();
        }

        public override void Play()
        {
            SetParameters();
            base.Play();
        }

        public event EventHandler<VideoSampleArgs> NewVideoSample;

        private void InvokeNewVideoSample(VideoSampleArgs e)
        {
            EventHandler<VideoSampleArgs> sample = NewVideoSample;
            if (sample != null) sample(this, e);
        }

        private void PlayerNewVideoSample(object sender, VideoSampleArgs e)
        {
            InvokeNewVideoSample(e);
        }

        private bool _enableSharedTextureOutput;

        public bool EnableSharedTextureOutput
        {
            get => _enableSharedTextureOutput;
            set
            {
                if (_enableSharedTextureOutput == value)
                    return;
                _enableSharedTextureOutput = value;
                var player = VideoCapturePlayer;
                if (player == null)
                    return;
                player.Dispatcher.BeginInvoke(
                    new Action(() => player.EnableSharedTextureOutput = value));
            }
        }

        public event EventHandler<SharedVideoTextureFrameEventArgs> SharedTextureFrameAvailable;

        private void PlayerSharedTextureFrameAvailable(
            object sender,
            SharedVideoTextureFrameEventArgs e)
        {
            SharedTextureFrameAvailable?.Invoke(this, e);
        }

        protected override void InitializeMediaPlayer()
        {
            base.InitializeMediaPlayer();

            VideoCapturePlayer.NewVideoSample += PlayerNewVideoSample;
            VideoCapturePlayer.SharedTextureFrameAvailable += PlayerSharedTextureFrameAvailable;
        }

        protected VideoCapturePlayer VideoCapturePlayer
        {
            get
            {
                return MediaPlayerBase as VideoCapturePlayer;
            }
        }

        public string ActiveVideoSubType
        {
            get { return VideoCapturePlayer?.ActiveVideoSubType; }
        }

        public string ActiveDecoderName
        {
            get { return VideoCapturePlayer?.ActiveDecoderName; }
        }

        /// <summary>
        /// Sets the parameters to the video capture player
        /// </summary>
        private void SetParameters()
        {
            int height = DesiredPixelHeight;
            int width = DesiredPixelWidth;
            int fps = FPS;
            bool useYuv = UseYuv;
            bool disableMjpegAsDefault = DisableMjpegAsDefault;
            bool enableLavDecoder = EnableLavDecoder;
            bool preferH264 = PreferH264;
            string filename = OutputFileName;
            bool enableSharedTextureOutput = EnableSharedTextureOutput;

            if (VideoCapturePlayer != null)
            {
                VideoCapturePlayer.DisableMjpegAsDefault = disableMjpegAsDefault;
                VideoCapturePlayer.EnableLavDecoder = enableLavDecoder;
                VideoCapturePlayer.PreferH264 = preferH264;
            }

            VideoCapturePlayer.Dispatcher.BeginInvoke((Action)delegate
            {
                VideoCapturePlayer.UseYuv = useYuv;
                VideoCapturePlayer.DisableMjpegAsDefault = disableMjpegAsDefault;
                VideoCapturePlayer.EnableLavDecoder = enableLavDecoder;
                VideoCapturePlayer.PreferH264 = preferH264;
                VideoCapturePlayer.FPS = fps;
                VideoCapturePlayer.DesiredWidth = width;
                VideoCapturePlayer.DesiredHeight = height;
                VideoCapturePlayer.FileName = filename;
                VideoCapturePlayer.EnableSharedTextureOutput = enableSharedTextureOutput;
            });
        }

        public void ShowPropertyPage()
        {
            var window = Window.GetWindow(this);
            var hwnd = IntPtr.Zero;

            if (window != null)
            {
                hwnd = new WindowInteropHelper(window).Handle;
            }

            MediaPlayerBase.Dispatcher.BeginInvoke((Action)(() => VideoCapturePlayer.ShowCapturePropertyPages(hwnd)));
        }

        /// <summary>
        /// Queues an IAMVideoProcAmp write on the capture graph's own dispatcher.
        /// Returns false before the graph owns a running video source, allowing the host
        /// to fall back to its idle property-probe graph.
        /// </summary>
        public bool QueueVideoProcAmp(
            VideoProcAmpProperty property,
            int value,
            VideoProcAmpFlags flags)
        {
            var player = VideoCapturePlayer;
            if (player == null || !HasVideo) return false;
            player.Dispatcher.BeginInvoke(new Action(() => player.SetVideoProcAmp(property, value, flags)));
            return true;
        }

        /// <summary>
        /// Queues an IAMCameraControl write on the capture graph's own dispatcher.
        /// </summary>
        public bool QueueCameraControl(
            CameraControlProperty property,
            int value,
            CameraControlFlags flags)
        {
            var player = VideoCapturePlayer;
            if (player == null || !HasVideo) return false;
            player.Dispatcher.BeginInvoke(new Action(() => player.SetCameraControl(property, value, flags)));
            return true;
        }

        protected override MediaPlayerBase OnRequestMediaPlayer()
        {
            return new VideoCapturePlayer();
        }
    }
}
