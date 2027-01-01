using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using DirectShowLib;

namespace WPFMediaKit.DirectShow.MediaPlayers
{
    public class VideoSampleArgs : EventArgs
    {
        public Bitmap VideoFrame { get; internal set; }
    }

    public enum RawVideoPixelFormat
    {
        Unknown,
        Bgrx32,
        Bgr24,
        Yuy2,
        Nv12,
        Mjpeg
    }

    public sealed class RawVideoFrameEventArgs : EventArgs
    {
        public RawVideoFrameEventArgs(
            IntPtr buffer,
            int width,
            int height,
            int stride,
            long frameId)
            : this(
                buffer,
                width,
                height,
                stride,
                frameId,
                RawVideoPixelFormat.Bgrx32)
        {
        }

        public RawVideoFrameEventArgs(
            IntPtr buffer,
            int width,
            int height,
            int stride,
            long frameId,
            RawVideoPixelFormat pixelFormat)
            : this(buffer, width, height, stride, frameId, pixelFormat,
                Math.Max(0, stride) * Math.Max(0, height))
        {
        }

        public RawVideoFrameEventArgs(
            IntPtr buffer,
            int width,
            int height,
            int stride,
            long frameId,
            RawVideoPixelFormat pixelFormat,
            int bufferLength)
        {
            Buffer = buffer;
            Width = width;
            Height = height;
            Stride = stride;
            FrameId = frameId;
            PixelFormat = pixelFormat;
            BufferLength = bufferLength;
        }

        /// <summary>Pointer is valid only for the duration of the callback.</summary>
        public IntPtr Buffer { get; }
        public int Width { get; }
        public int Height { get; }
        public int Stride { get; }
        public long FrameId { get; }
        public RawVideoPixelFormat PixelFormat { get; }
        public int BufferLength { get; }
    }

    /// <summary>
    /// A Player that plays video from a video capture device.
    /// </summary>
    public class VideoCapturePlayer : MediaPlayerBase, ISampleGrabberCB
    {
        [DllImport("Kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr destination, IntPtr source, [MarshalAs(UnmanagedType.U4)] int length);

        #region Locals
        /// <summary>
        /// The video capture pixel height
        /// </summary>
        private int m_desiredHeight = 240;

        /// <summary>
        /// The video capture pixel width
        /// </summary>
        private int m_desiredWidth = 320;

        /// <summary>
        /// The video capture's frames per second
        /// </summary>
        private int m_fps = 30;

        /// <summary>
        /// Our DirectShow filter graph
        /// </summary>
        private IGraphBuilder m_graph;

        /// <summary>
        /// The DirectShow video renderer
        /// </summary>
        private IBaseFilter m_renderer;

        /// <summary>
        /// The capture device filter
        /// </summary>
        private IBaseFilter m_captureDevice;
        private IAMVideoProcAmp m_videoProcAmp;
        private IAMCameraControl m_cameraControl;

        /// <summary>
        /// The name of the video capture source device
        /// </summary>
        private string m_videoCaptureSource;

        /// <summary>
        /// Flag to detect if the capture source has changed
        /// </summary>
        private bool m_videoCaptureSourceChanged;

        /// <summary>
        /// The video capture device
        /// </summary>
        private DsDevice m_videoCaptureDevice;

        /// <summary>
        /// Flag to detect if the capture source device has changed
        /// </summary>
        private bool m_videoCaptureDeviceChanged;

        /// <summary>
        /// The sample grabber interface used for getting samples in a callback
        /// </summary>
        private ISampleGrabber m_sampleGrabber;
        private IBaseFilter m_sampleGrabberFilter;

        private IBaseFilter m_lavVideoDecoder;

        private string m_fileName;
        private int m_rawFrameWidth;
        private int m_rawFrameHeight;
        private int m_rawFrameStride;
        private long m_rawFrameId;
        private RawVideoPixelFormat m_rawFramePixelFormat = RawVideoPixelFormat.Unknown;
        private Guid m_rawCaptureSubType = Guid.Empty;

#if DEBUG
        private DsROTEntry m_rotEntry;
#endif
        #endregion

        /// <summary>
        /// Gets or sets if the instance fires an event for each of the samples
        /// </summary>
        public bool EnableSampleGrabbing { get; set; }

        /// <summary>
        /// Fires when a new video sample is ready
        /// </summary>
        public event EventHandler<VideoSampleArgs> NewVideoSample;

        /// <summary>
        /// When enabled, no D3D9/VMR9 renderer is inserted. The capture graph ends in
        /// SampleGrabber -> NullRenderer and emits top-down RGB32 frames for direct D3D11 upload.
        /// </summary>
        public bool EnableRawFrameOutput { get; set; }

        /// <summary>
        /// Prefer a capture pin format that can be uploaded directly (YUY2/RGB)
        /// instead of forcing an RGB32 conversion inside DirectShow.
        /// </summary>
        public bool PreferNativeRawFormat { get; set; } = true;

        public bool RawFrameOutputTopDown { get; private set; }

        public RawVideoPixelFormat RawFramePixelFormat => m_rawFramePixelFormat;

        public event EventHandler<RawVideoFrameEventArgs> RawVideoFrameAvailable;

        private void InvokeNewVideoSample(VideoSampleArgs e)
        {
            EventHandler<VideoSampleArgs> sample = NewVideoSample;
            if (sample != null) sample(this, e);
        }

        /// <summary>
        /// The name of the video capture source to use
        /// </summary>
        public string VideoCaptureSource
        {
            get
            {
                VerifyAccess();
                return m_videoCaptureSource;
            }
            set
            {
                VerifyAccess();
                m_videoCaptureSource = value;
                m_videoCaptureSourceChanged = true;

                /* Free our unmanaged resources when
                 * the source changes */
                FreeResources();
            }
        }

        public DsDevice VideoCaptureDevice
        {
            get
            {
                VerifyAccess();
                return m_videoCaptureDevice;
            }
            set
            {
                VerifyAccess();
                m_videoCaptureDevice = value;
                m_videoCaptureDeviceChanged = true;

                /* Free our unmanaged resources when
                 * the source changes */
                FreeResources();
            }
        }

        /// <summary>
        /// The frames per-second to play
        /// the capture device back at
        /// </summary>
        public int FPS
        {
            get
            {
                VerifyAccess();
                return m_fps;
            }
            set
            {
                VerifyAccess();

                /* We support only a minimum of
                 * one frame per second */
                if (value < 1)
                    value = 1;

                m_fps = value;
            }
        }

        /// <summary>
        /// Gets or sets if Yuv is the prefered color space
        /// </summary>
        public bool UseYuv { get; set; }

        public bool DisableMjpegAsDefault { get; set; }

        public bool EnableLavDecoder { get; set; }

        public bool PreferH264 { get; set; }

        public string ActiveVideoSubType { get; private set; } = "DriverDefault";

        public string ActiveDecoderName { get; private set; } = "System";

        /// <summary>
        /// The desired pixel width of the video
        /// </summary>
        public int DesiredWidth
        {
            get
            {
                VerifyAccess();
                return m_desiredWidth;
            }
            set
            {
                VerifyAccess();
                m_desiredWidth = value;
            }
        }

        /// <summary>
        /// The desired pixel height of the video
        /// </summary>
        public int DesiredHeight
        {
            get
            {
                VerifyAccess();
                return m_desiredHeight;
            }
            set
            {
                VerifyAccess();
                m_desiredHeight = value;
            }
        }

        public string FileName
        {
            get
            {
                //VerifyAccess();
                return m_fileName;
            }
            set
            {
                //VerifyAccess();
                m_fileName = value;
            }
        }

        /// <summary>
        /// Plays the video capture device
        /// </summary>
        public override void Play()
        {
            VerifyAccess();

            if (m_graph == null)
                SetupGraph();

            base.Play();
        }

        /// <summary>
        /// Pauses the video capture device
        /// </summary>
        public override void Pause()
        {
            VerifyAccess();

            if (m_graph == null)
                SetupGraph();

            base.Pause();
        }

        public void ShowCapturePropertyPages(IntPtr hwndOwner)
        {
            VerifyAccess();

            if (m_captureDevice == null)
                return;

            using (var dialog = new PropertyPageHelper(m_captureDevice))
            {
                dialog.Show(hwndOwner);
            }
        }

        /// <summary>
        /// Applies an IAMVideoProcAmp value to the capture filter owned by this running graph.
        /// Some drivers keep ProcAmp state per filter instance, so writing through the graph
        /// that is actually presenting frames is more reliable than a second idle source filter.
        /// </summary>
        public bool SetVideoProcAmp(
            VideoProcAmpProperty property,
            int value,
            VideoProcAmpFlags flags)
        {
            VerifyAccess();
            if (m_videoProcAmp != null)
            {
                try
                {
                    if (m_videoProcAmp.Set(property, value, flags) == 0)
                        return true;
                }
                catch
                {
                    // Fall through to the filter/pin lookup below.
                }
            }
            return WithCaptureInterface<IAMVideoProcAmp>(videoProcAmp =>
            {
                try
                {
                    return videoProcAmp.Set(property, value, flags) == 0;
                }
                catch
                {
                    return false;
                }
            });
        }

        /// <summary>
        /// Applies an IAMCameraControl value to the capture filter owned by this running graph.
        /// </summary>
        public bool SetCameraControl(
            CameraControlProperty property,
            int value,
            CameraControlFlags flags)
        {
            VerifyAccess();
            if (m_cameraControl != null)
            {
                try
                {
                    if (m_cameraControl.Set(property, value, flags) == 0)
                        return true;
                }
                catch
                {
                    // Fall through to the filter/pin lookup below.
                }
            }
            return WithCaptureInterface<IAMCameraControl>(cameraControl =>
            {
                try
                {
                    return cameraControl.Set(property, value, flags) == 0;
                }
                catch
                {
                    return false;
                }
            });
        }

        private bool WithCaptureInterface<T>(Func<T, bool> action) where T : class
        {
            if (m_captureDevice == null || action == null) return false;

            if (m_captureDevice is T direct)
            {
                return action(direct);
            }

            IPin capturePin = null;
            try
            {
                capturePin = DsFindPin.ByCategory(m_captureDevice, PinCategory.Capture, 0);
                return capturePin is T fromPin && action(fromPin);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (capturePin != null)
                {
                    try { Marshal.ReleaseComObject(capturePin); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Configures the DirectShow graph to play the selected video capture
        /// device with the selected parameters
        /// </summary>
        private void SetupGraph()
        {
            SetupGraph(allowH264Fallback: true);
        }

        private void SetupGraph(bool allowH264Fallback)
        {
            /* Clean up any messes left behind */
            FreeResources();

            try
            {
                /* Create a new graph */
                m_graph = (IGraphBuilder)new FilterGraphNoThread();

#if DEBUG
                m_rotEntry = new DsROTEntry(m_graph);
#endif

                /* Create a capture graph builder to help
                 * with rendering a capture graph */
                var graphBuilder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();

                /* Set our filter graph to the capture graph */
                int hr = graphBuilder.SetFiltergraph(m_graph);
                DsError.ThrowExceptionForHR(hr);

                /* Add our capture device source to the graph */
                if (m_videoCaptureSourceChanged)
                {
                    m_captureDevice = AddFilterByName(m_graph,
                                                      FilterCategory.VideoInputDevice,
                                                      VideoCaptureSource);

                    m_videoCaptureSourceChanged = false;
                }
                else if (m_videoCaptureDeviceChanged)
                {
                    m_captureDevice = AddFilterByDevicePath(m_graph,
                                                            FilterCategory.VideoInputDevice,
                                                            VideoCaptureDevice.DevicePath);

                    m_videoCaptureDeviceChanged = false;
                }

                /* If we have a null capture device, we have an issue */
                if (m_captureDevice == null)
                    throw new WPFMediaKitException(string.Format("Capture device {0} not found or could not be created", VideoCaptureSource));

                InitializeCaptureInterfaces(graphBuilder, m_captureDevice);

                if (EnableRawFrameOutput && PreferNativeRawFormat)
                {
                    SelectNativeRawFormat(graphBuilder);
                }
                else if (UseYuv && !EnableSampleGrabbing)
                {
                    /* Configure the video output pin with our parameters and if it fails
                     * then just use the default media subtype*/
                    if (!SetVideoCaptureParameters(graphBuilder, m_captureDevice, MediaSubType.YUY2))
                        SetVideoCaptureParameters(graphBuilder, m_captureDevice, Guid.Empty);
                    ActiveVideoSubType = "YUY2";
                }
                else
                {
                    bool supportsMjpeg = CheckVideoFormatSupported(
                        m_captureDevice, MediaSubType.MJPG);
                    bool supportsRgb = CheckVideoFormatSupported(
                        m_captureDevice, MediaSubType.RGB24)
                        || CheckVideoFormatSupported(m_captureDevice, MediaSubType.RGB32);

                    bool lavDecoderAdded;
                    if (supportsMjpeg || !supportsRgb)
                        lavDecoderAdded = AddLavVideoDecoder();
                    else
                        lavDecoderAdded = m_lavVideoDecoder != null;

                    bool selected;
                    if (PreferH264 && CheckVideoFormatSupported(
                            m_captureDevice, MediaSubType.Video.H264)
                            && lavDecoderAdded)
                    {
                        selected = SetVideoCaptureParameters(
                            graphBuilder, m_captureDevice, MediaSubType.Video.H264);
                        ActiveVideoSubType = selected ? "H264" : "DriverDefault";
                    }
                    else
                    {
                        selected = false;
                    }

                    if (!selected)
                    {
                        if (!DisableMjpegAsDefault && supportsMjpeg)
                        {
                            selected = SetVideoCaptureParameters(
                                graphBuilder, m_captureDevice, MediaSubType.MJPG);
                            ActiveVideoSubType = selected ? "MJPG" : "DriverDefault";
                        }

                        if (!selected)
                        {
                            SetVideoCaptureParameters(
                                graphBuilder, m_captureDevice, Guid.Empty);
                            ActiveVideoSubType = supportsRgb ? "RGB" : "DriverDefault";
                        }
                    }
                }

                if (EnableRawFrameOutput)
                {
                    SetupRawFrameOutput(graphBuilder);
                }
                else
                {
                    var rendererType = VideoRendererType.VideoMixingRenderer9;

                    /* Creates a video renderer and register the allocator with the base class */
                    m_renderer = CreateVideoRenderer(rendererType, m_graph, 1);

                    if (rendererType == VideoRendererType.VideoMixingRenderer9)
                    {
                        var mixer = m_renderer as IVMRMixerControl9;

                        if (mixer != null && !EnableSampleGrabbing && UseYuv)
                        {
                            VMR9MixerPrefs dwPrefs;
                            mixer.GetMixingPrefs(out dwPrefs);
                            dwPrefs &= ~VMR9MixerPrefs.RenderTargetMask;
                            dwPrefs |= VMR9MixerPrefs.RenderTargetYUV;
                            /* Prefer YUV */
                            mixer.SetMixingPrefs(dwPrefs);
                        }
                    }

                    if (EnableSampleGrabbing)
                    {
                        m_sampleGrabber = (ISampleGrabber)new SampleGrabber();
                        SetupSampleGrabber(m_sampleGrabber);
                        hr = m_graph.AddFilter(m_sampleGrabber as IBaseFilter, "SampleGrabber");
                        DsError.ThrowExceptionForHR(hr);
                    }
                }

                IBaseFilter mux = null;
                IFileSinkFilter sink = null;
                if (!string.IsNullOrEmpty(this.m_fileName))
                {
                    hr = graphBuilder.SetOutputFileName(MediaSubType.Asf, this.m_fileName, out mux, out sink);
                    DsError.ThrowExceptionForHR(hr);

                    hr = graphBuilder.RenderStream(PinCategory.Capture, MediaType.Video, m_captureDevice, null, mux);
                    DsError.ThrowExceptionForHR(hr);

                    // use the first audio device
                    var audioDevices = DsDevice.GetDevicesOfCat(FilterCategory.AudioInputDevice);
                    try
                    {
                        if (audioDevices.Length > 0)
                        {
                            var audioDevice = AddFilterByDevicePath(m_graph,
                                                                FilterCategory.AudioInputDevice,
                                                                audioDevices[0].DevicePath);

                            hr = graphBuilder.RenderStream(PinCategory.Capture, MediaType.Audio, audioDevice, null, mux);
                            DsError.ThrowExceptionForHR(hr);
                        }
                    }
                    finally
                    {
                        if (audioDevices != null)
                        {
                            foreach (var d in audioDevices) d?.Dispose();
                        }
                    }
                }

                if (!EnableRawFrameOutput)
                {
                    bool manuallyConnected = false;
                    if (m_lavVideoDecoder != null)
                    {
                        try
                        {
                            manuallyConnected =
                                ConnectFilters(m_captureDevice, m_lavVideoDecoder, m_graph)
                                && ConnectFilters(m_lavVideoDecoder, m_renderer, m_graph);
                        }
                        catch (Exception)
                        {
                            manuallyConnected = false;
                        }
                    }

                    if (!manuallyConnected)
                    {
                        ActiveDecoderName = "System";
                        hr = graphBuilder.RenderStream(PinCategory.Preview,
                                                       MediaType.Video,
                                                       m_captureDevice,
                                                       null,
                                                       m_renderer);

                        DsError.ThrowExceptionForHR(hr);
                    }
                    else
                    {
                        ActiveDecoderName = "LAV";
                    }
                }

                /* Register the filter graph
                 * with the base classes */
                SetupFilterGraph(m_graph);

                /* Sets the NaturalVideoWidth/Height */
                if (EnableRawFrameOutput)
                {
                    NaturalVideoWidth = m_rawFrameWidth;
                    NaturalVideoHeight = m_rawFrameHeight;
                }
                else
                {
                    SetNativePixelSizes(m_renderer);
                }

                HasVideo = true;

                /* Make sure we Release() this COM reference */
                if (mux != null)
                {
                    Marshal.ReleaseComObject(mux);
                }
                if (sink != null)
                {
                    Marshal.ReleaseComObject(sink);
                }

                Marshal.ReleaseComObject(graphBuilder);
            }
            catch (Exception ex)
            {
                /* Something got fuct up */
                bool retryWithMjpeg = allowH264Fallback && PreferH264;
                DsDevice retryDevice = m_videoCaptureDevice;
                string retrySource = m_videoCaptureSource;
                FreeResources();

                if (retryWithMjpeg)
                {
                    PreferH264 = false;
                    ActiveVideoSubType = "MJPG";
                    ActiveDecoderName = "System";
                    if (retryDevice != null)
                    {
                        m_videoCaptureDevice = retryDevice;
                        m_videoCaptureDeviceChanged = true;
                    }
                    else
                    {
                        m_videoCaptureSource = retrySource;
                        m_videoCaptureSourceChanged = true;
                    }
                    SetupGraph(allowH264Fallback: false);
                    return;
                }

                InvokeMediaFailed(new MediaFailedEventArgs(ex.Message, ex));
            }

            /* Success */
            InvokeMediaOpened();
        }

        /// <summary>
        /// Sets the capture parameters for the video capture device
        /// </summary>
        private void SelectNativeRawFormat(ICaptureGraphBuilder2 capGraph)
        {
            if (TrySetVideoFormat(
                    capGraph, m_captureDevice, MediaSubType.YUY2,
                    DesiredWidth, DesiredHeight, FPS))
            {
                m_rawCaptureSubType = MediaSubType.YUY2;
                ActiveVideoSubType = "YUY2";
                return;
            }

            if (TrySetVideoFormat(
                    capGraph, m_captureDevice, MediaSubType.RGB32,
                    DesiredWidth, DesiredHeight, FPS))
            {
                m_rawCaptureSubType = MediaSubType.RGB32;
                ActiveVideoSubType = "RGB32";
                return;
            }

            if (TrySetVideoFormat(
                    capGraph, m_captureDevice, MediaSubType.RGB24,
                    DesiredWidth, DesiredHeight, FPS))
            {
                m_rawCaptureSubType = MediaSubType.RGB24;
                ActiveVideoSubType = "RGB24";
                return;
            }

            if (!DisableMjpegAsDefault
                && TrySetVideoFormat(
                    capGraph, m_captureDevice, MediaSubType.MJPG,
                    DesiredWidth, DesiredHeight, FPS))
            {
                AddLavVideoDecoder();
                m_rawCaptureSubType = MediaSubType.RGB32;
                ActiveVideoSubType = "MJPG";
                return;
            }

            SetVideoCaptureParameters(capGraph, m_captureDevice, Guid.Empty);
            m_rawCaptureSubType = MediaSubType.RGB32;
            ActiveVideoSubType = "DriverDefault";
        }

        private bool TrySetVideoFormat(
            ICaptureGraphBuilder2 capGraph,
            IBaseFilter captureFilter,
            Guid mediaSubType,
            int desiredWidth,
            int desiredHeight,
            int desiredFps)
        {
            if (desiredWidth <= 0 || desiredHeight <= 0)
                return false;

            object streamConfig = null;
            try
            {
                int hr = capGraph.FindInterface(
                    PinCategory.Capture,
                    MediaType.Video,
                    captureFilter,
                    typeof(IAMStreamConfig).GUID,
                    out streamConfig);
                if (hr < 0 || streamConfig is not IAMStreamConfig config)
                    return false;

                hr = config.GetNumberOfCapabilities(out int count, out int size);
                if (hr < 0 || count <= 0 || size <= 0)
                    return false;

                IntPtr caps = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        AMMediaType media = null;
                        try
                        {
                            hr = config.GetStreamCaps(i, out media, caps);
                            if (hr < 0 || media == null || media.subType != mediaSubType
                                || media.formatPtr == IntPtr.Zero)
                            {
                                continue;
                            }

                            int width;
                            int height;
                            if (media.formatType == FormatType.VideoInfo2)
                            {
                                var video = Marshal.PtrToStructure<VideoInfoHeader2>(media.formatPtr);
                                width = video.BmiHeader.Width;
                                height = Math.Abs(video.BmiHeader.Height);
                            }
                            else if (media.formatType == FormatType.VideoInfo)
                            {
                                var video = Marshal.PtrToStructure<VideoInfoHeader>(media.formatPtr);
                                width = video.BmiHeader.Width;
                                height = Math.Abs(video.BmiHeader.Height);
                            }
                            else
                            {
                                continue;
                            }

                            if (width != desiredWidth || height != desiredHeight)
                                continue;

                            long originalTicks = ReadAvgTimePerFrame(media);
                            long requestedTicks = desiredFps > 0
                                ? Math.Max(1L, (long)Math.Round(
                                    10_000_000d / desiredFps,
                                    MidpointRounding.AwayFromZero))
                                : 0L;
                            if (requestedTicks > 0 && requestedTicks != originalTicks)
                            {
                                ApplyAvgTimePerFrame(media, requestedTicks);
                                if (config.SetFormat(media) >= 0)
                                    return true;
                                ApplyAvgTimePerFrame(media, originalTicks);
                            }

                            // Software virtual cameras often expose a continuous
                            // range but only one nominal capability entry.
                            if (config.SetFormat(media) >= 0)
                                return true;
                        }
                        finally
                        {
                            if (media != null)
                                DsUtils.FreeAMMediaType(media);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(caps);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (streamConfig != null)
                    Marshal.ReleaseComObject(streamConfig);
            }

            return false;
        }

        private static void ApplyAvgTimePerFrame(AMMediaType media, long ticks)
        {
            if (media?.formatPtr == IntPtr.Zero || ticks <= 0)
                return;
            if (media.formatType == FormatType.VideoInfo2)
            {
                var video = Marshal.PtrToStructure<VideoInfoHeader2>(media.formatPtr);
                video.AvgTimePerFrame = ticks;
                Marshal.StructureToPtr(video, media.formatPtr, false);
            }
            else if (media.formatType == FormatType.VideoInfo)
            {
                var video = Marshal.PtrToStructure<VideoInfoHeader>(media.formatPtr);
                video.AvgTimePerFrame = ticks;
                Marshal.StructureToPtr(video, media.formatPtr, false);
            }
        }

        private static long ReadAvgTimePerFrame(AMMediaType media)
        {
            if (media?.formatPtr == IntPtr.Zero)
                return 0;
            if (media.formatType == FormatType.VideoInfo2)
                return Marshal.PtrToStructure<VideoInfoHeader2>(media.formatPtr).AvgTimePerFrame;
            if (media.formatType == FormatType.VideoInfo)
                return Marshal.PtrToStructure<VideoInfoHeader>(media.formatPtr).AvgTimePerFrame;
            return 0;
        }

        private bool SetVideoCaptureParameters(ICaptureGraphBuilder2 capGraph, IBaseFilter captureFilter, Guid mediaSubType)
        {
            /* The stream config interface */
            object streamConfig = null;
            AMMediaType media = null;
            try
            {
                /* Get the stream's configuration interface */
                int hr = capGraph.FindInterface(PinCategory.Capture,
                                                MediaType.Video,
                                                captureFilter,
                                                typeof(IAMStreamConfig).GUID,
                                                out streamConfig);

                DsError.ThrowExceptionForHR(hr);

                var videoStreamConfig = streamConfig as IAMStreamConfig;

                /* If QueryInterface fails... */
                if (videoStreamConfig == null)
                {
                    throw new WPFMediaKitException("Failed to get IAMStreamConfig");
                }

                /* Get the AMMediaType for the video out pin */
                hr = videoStreamConfig.GetFormat(out media);
                DsError.ThrowExceptionForHR(hr);

                /* Make the VIDEOINFOHEADER 'readable' */
                var videoInfo = new VideoInfoHeader();
                Marshal.PtrToStructure(media.formatPtr, videoInfo);

                /* Setup the VIDEOINFOHEADER with the parameters we want */
                videoInfo.AvgTimePerFrame = DSHOW_ONE_SECOND_UNIT / FPS;
                videoInfo.BmiHeader.Width = DesiredWidth;
                videoInfo.BmiHeader.Height = DesiredHeight;

                if (mediaSubType != Guid.Empty)
                {
                    int fourCC = 0;
                    byte[] b = mediaSubType.ToByteArray();
                    fourCC = b[0];
                    fourCC |= b[1] << 8;
                    fourCC |= b[2] << 16;
                    fourCC |= b[3] << 24;

                    videoInfo.BmiHeader.Compression = fourCC;
                    media.subType = mediaSubType;
                }

                /* Copy the data back to unmanaged memory */
                Marshal.StructureToPtr(videoInfo, media.formatPtr, false);

                /* Set the format */
                hr = videoStreamConfig.SetFormat(media);

                if (hr < 0)
                    return false;

                return true;
            }
            finally
            {
                if (media != null)
                    DsUtils.FreeAMMediaType(media);
                if (streamConfig != null)
                    Marshal.ReleaseComObject(streamConfig);
            }
        }

        private bool CheckVideoFormatSupported(IBaseFilter captureFilter, Guid mediaSubType)
        {
            IPin capturePin = null;
            try
            {
                capturePin = DsFindPin.ByCategory(captureFilter, PinCategory.Capture, 0);
                var config = capturePin as IAMStreamConfig;
                if (config == null) return false;

                int hr = config.GetNumberOfCapabilities(out int count, out int size);
                if (hr < 0 || count <= 0 || size <= 0) return false;

                IntPtr caps = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        AMMediaType mediaType = null;
                        try
                        {
                            hr = config.GetStreamCaps(i, out mediaType, caps);
                            if (hr >= 0 && mediaType != null
                                && mediaType.subType == mediaSubType)
                                return true;
                        }
                        finally
                        {
                            if (mediaType != null)
                                DsUtils.FreeAMMediaType(mediaType);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(caps);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (capturePin != null)
                    Marshal.ReleaseComObject(capturePin);
            }

            return false;
        }

        private bool AddLavVideoDecoder()
        {
            if (!EnableLavDecoder)
                return false;
            if (m_lavVideoDecoder != null)
                return true;
            try
            {
                var decoder = new LAVVideoDecoder() as IBaseFilter;
                if (decoder == null) return false;

                int hr = m_graph.AddFilter(decoder, "LAV Video Decoder");
                DsError.ThrowExceptionForHR(hr);
                m_lavVideoDecoder = decoder;
                return true;
            }
            catch
            {
                m_lavVideoDecoder = null;
                return false;
            }
        }

        private static bool FindFirstPin(
            IBaseFilter filter, PinDirection direction, out IPin pin)
        {
            pin = null;
            int hr = filter.EnumPins(out var pinEnumerator);
            if (hr < 0 || pinEnumerator == null) return false;

            try
            {
                var pins = new IPin[1];
                while (pinEnumerator.Next(1, pins, IntPtr.Zero) == 0)
                {
                    var candidate = pins[0];
                    if (candidate == null) continue;
                    PinInfo info = default;
                    bool hasInfo = candidate.QueryPinInfo(out info) >= 0;
                    try
                    {
                        if (hasInfo && info.dir == direction)
                        {
                            pin = candidate;
                            return true;
                        }
                    }
                    finally
                    {
                        if (hasInfo) DsUtils.FreePinInfo(info);
                    }
                    Marshal.ReleaseComObject(candidate);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(pinEnumerator);
            }

            return false;
        }

        private static bool ConnectFilters(
            IBaseFilter source, IBaseFilter destination, IGraphBuilder graph)
        {
            IPin output = null;
            IPin input = null;
            try
            {
                if (!FindFirstPin(source, PinDirection.Output, out output)
                    || !FindFirstPin(destination, PinDirection.Input, out input))
                    return false;

                return graph.Connect(output, input) >= 0;
            }
            finally
            {
                if (output != null) Marshal.ReleaseComObject(output);
                if (input != null) Marshal.ReleaseComObject(input);
            }
        }

        private Bitmap m_videoFrame;

        private void InitializeCaptureInterfaces(
            ICaptureGraphBuilder2 captureGraphBuilder,
            IBaseFilter captureFilter)
        {
            try
            {
                int hr = captureGraphBuilder.FindInterface(
                    PinCategory.Capture,
                    MediaType.Video,
                    captureFilter,
                    typeof(IAMVideoProcAmp).GUID,
                    out object videoProcAmp);
                if (hr >= 0)
                {
                    m_videoProcAmp = videoProcAmp as IAMVideoProcAmp;
                    if (m_videoProcAmp == null && videoProcAmp != null)
                        Marshal.ReleaseComObject(videoProcAmp);
                }
            }
            catch
            {
                m_videoProcAmp = null;
            }

            try
            {
                int hr = captureGraphBuilder.FindInterface(
                    PinCategory.Capture,
                    MediaType.Video,
                    captureFilter,
                    typeof(IAMCameraControl).GUID,
                    out object cameraControl);
                if (hr >= 0)
                {
                    m_cameraControl = cameraControl as IAMCameraControl;
                    if (m_cameraControl == null && cameraControl != null)
                        Marshal.ReleaseComObject(cameraControl);
                }
            }
            catch
            {
                m_cameraControl = null;
            }
        }

        private void InitializeBitmapFrame(int width, int height)
        {
            if (m_videoFrame != null)
            {
                m_videoFrame.Dispose();
            }

            m_videoFrame = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        }

        #region ISampleGrabberCB Members

        int ISampleGrabberCB.SampleCB(double sampleTime, IMediaSample pSample)
        {
            if (EnableRawFrameOutput)
            {
                try
                {
                    EmitRawFrame(pSample);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "VideoCapturePlayer raw sample callback failed: " + ex.Message);
                }
                finally
                {
                    if (pSample != null)
                        Marshal.ReleaseComObject(pSample);
                }
                return 0;
            }

            var mediaType = new AMMediaType();
            try
            {
                /* We query for the media type the sample grabber is using */
                int hr = m_sampleGrabber.GetConnectedMediaType(mediaType);
                if (hr < 0 || mediaType.formatPtr == IntPtr.Zero)
                    return 0;

                var videoInfo = new VideoInfoHeader();

                /* 'Cast' the pointer to our managed struct */
                Marshal.PtrToStructure(mediaType.formatPtr, videoInfo);

                /* The stride is "How many bytes across for each pixel line (0 to width)" */
                int stride = Math.Abs(videoInfo.BmiHeader.Width * (videoInfo.BmiHeader.BitCount / 8 /* eight bits per byte */));
                int width = videoInfo.BmiHeader.Width;
                int height = videoInfo.BmiHeader.Height;

                if (m_videoFrame == null)
                    InitializeBitmapFrame(width, height);

                if (m_videoFrame == null)
                    return 0;

                BitmapData bmpData = m_videoFrame.LockBits(new Rectangle(0, 0, width, height),
                                                           ImageLockMode.ReadWrite,
                                                           PixelFormat.Format24bppRgb);
                try
                {
                    /* Get the pointer to the pixels */
                    IntPtr pBmp = bmpData.Scan0;

                    IntPtr samplePtr;

                    /* Get the native pointer to the sample */
                    pSample.GetPointer(out samplePtr);

                    int pSize = stride * height;

                    /* Copy the memory from the sample pointer to our bitmap pixel pointer */
                    CopyMemory(pBmp, samplePtr, pSize);
                }
                finally
                {
                    m_videoFrame.UnlockBits(bmpData);
                }

                InvokeNewVideoSample(new VideoSampleArgs { VideoFrame = m_videoFrame });
                return 0;
            }
            finally
            {
                DsUtils.FreeAMMediaType(mediaType);
                /* Dereference the sample COM object */
                if (pSample != null)
                    Marshal.ReleaseComObject(pSample);
            }
        }

        int ISampleGrabberCB.BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)
        {
            try
            {
                EmitRawFrame(pBuffer, bufferLen);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "VideoCapturePlayer raw frame callback failed: " + ex.Message);
            }
            return 0;
        }

        private void EmitRawFrame(IMediaSample sample)
        {
            if (sample == null || !EnableRawFrameOutput)
                return;
            if (sample.GetPointer(out IntPtr pointer) < 0)
                return;
            EmitRawFrame(pointer, sample.GetActualDataLength());
        }

        private void EmitRawFrame(IntPtr pointer, int bufferLength)
        {
            if (!EnableRawFrameOutput || pointer == IntPtr.Zero
                || m_rawFrameWidth <= 0 || m_rawFrameHeight <= 0
                || m_rawFramePixelFormat == RawVideoPixelFormat.Unknown)
            {
                return;
            }

            int stride = m_rawFrameStride > 0
                ? m_rawFrameStride
                : m_rawFrameWidth * 4;
            int required = m_rawFramePixelFormat == RawVideoPixelFormat.Mjpeg
                ? 1
                : checked(stride * m_rawFrameHeight);
            if (bufferLength < required)
                return;

            RawVideoFrameAvailable?.Invoke(
                this,
                new RawVideoFrameEventArgs(
                    pointer,
                    m_rawFrameWidth,
                    m_rawFrameHeight,
                    stride,
                    Interlocked.Increment(ref m_rawFrameId),
                    m_rawFramePixelFormat,
                    bufferLength));
            InvokeNewAllocatorFrame();
        }

        #endregion

        private void SetupSampleGrabber(ISampleGrabber sampleGrabber)
        {
            var mediaType = new DirectShowLib.AMMediaType
            {
                majorType = MediaType.Video,
                subType = MediaSubType.RGB24,
                formatType = FormatType.VideoInfo
            };

            int hr = sampleGrabber.SetMediaType(mediaType);

            DsUtils.FreeAMMediaType(mediaType);
            DsError.ThrowExceptionForHR(hr);

            hr = sampleGrabber.SetCallback(this, 0);
            DsError.ThrowExceptionForHR(hr);
        }

        private void SetupRawFrameOutput(ICaptureGraphBuilder2 graphBuilder)
        {
            m_sampleGrabberFilter = (IBaseFilter)new SampleGrabber();
            m_sampleGrabber = (ISampleGrabber)m_sampleGrabberFilter;
            ConfigureRawSampleGrabber(m_sampleGrabber);
            int hr = m_graph.AddFilter(m_sampleGrabberFilter, "SampleGrabber");
            DsError.ThrowExceptionForHR(hr);

            var nullRenderer = (IBaseFilter)new NullRenderer();
            hr = m_graph.AddFilter(nullRenderer, "NullRenderer");
            DsError.ThrowExceptionForHR(hr);
            m_renderer = nullRenderer;

            bool connected = false;
            bool usedLav = false;
            if (m_lavVideoDecoder != null)
            {
                try
                {
                    connected =
                        ConnectFilters(m_captureDevice, m_lavVideoDecoder, m_graph)
                        && ConnectFilters(m_lavVideoDecoder, m_sampleGrabberFilter, m_graph);
                    usedLav = connected;
                }
                catch
                {
                    connected = false;
                }
            }

            if (!connected && m_lavVideoDecoder != null)
            {
                IBaseFilter failedDecoder = m_lavVideoDecoder;
                m_lavVideoDecoder = null;
                try { m_graph.RemoveFilter(failedDecoder); } catch { }
                try { Marshal.FinalReleaseComObject(failedDecoder); } catch { }
            }

            if (!connected && graphBuilder != null)
            {
                try
                {
                    connected = graphBuilder.RenderStream(
                        PinCategory.Capture,
                        MediaType.Video,
                        m_captureDevice,
                        null,
                        m_sampleGrabberFilter) >= 0;
                }
                catch
                {
                    connected = false;
                }
            }

            if (!connected
                && !ConnectFilters(m_captureDevice, m_sampleGrabberFilter, m_graph))
            {
                throw new WPFMediaKitException(
                    "Unable to connect capture source to the raw frame SampleGrabber.");
            }
            if (!ConnectFilters(m_sampleGrabberFilter, nullRenderer, m_graph))
            {
                throw new WPFMediaKitException(
                    "Unable to connect the raw frame SampleGrabber to NullRenderer.");
            }

            ActiveDecoderName = usedLav ? "LAV" : "System";
            ReadRawFrameFormat();
        }

        private void ConfigureRawSampleGrabber(ISampleGrabber grabber)
        {
            Guid subtype = m_rawCaptureSubType == Guid.Empty
                ? MediaSubType.RGB32
                : m_rawCaptureSubType;
            int bitCount = subtype == MediaSubType.YUY2
                ? 16
                : subtype == MediaSubType.RGB24
                    ? 24
                    : 32;
            int width = Math.Max(0, DesiredWidth);
            int height = Math.Max(0, DesiredHeight);
            int imageSize = width > 0 && height > 0
                ? ((width * bitCount + 31) / 32) * 4 * height
                : 0;
            var videoInfo = new VideoInfoHeader
            {
                AvgTimePerFrame = FPS > 0 ? 10_000_000L / FPS : 0L,
                BmiHeader = new BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = height,
                    Planes = 1,
                    BitCount = (short)bitCount,
                    Compression = subtype == MediaSubType.RGB24
                        || subtype == MediaSubType.RGB32
                        ? 0
                        : BitConverter.ToInt32(subtype.ToByteArray(), 0),
                    ImageSize = imageSize
                }
            };
            IntPtr format = Marshal.AllocHGlobal(Marshal.SizeOf<VideoInfoHeader>());
            Marshal.StructureToPtr(videoInfo, format, false);
            var mediaType = new AMMediaType
            {
                majorType = MediaType.Video,
                subType = subtype,
                formatType = FormatType.VideoInfo,
                formatPtr = format,
                formatSize = Marshal.SizeOf<VideoInfoHeader>(),
                fixedSizeSamples = true,
                sampleSize = imageSize
            };
            int hr;
            try
            {
                hr = grabber.SetMediaType(mediaType);
            }
            finally
            {
                Marshal.FreeHGlobal(format);
            }
            DsError.ThrowExceptionForHR(hr);
            hr = grabber.SetBufferSamples(false);
            DsError.ThrowExceptionForHR(hr);
            grabber.SetOneShot(false);
            hr = grabber.SetCallback(this, 0);
            DsError.ThrowExceptionForHR(hr);
        }

        private void ReadRawFrameFormat()
        {
            var mediaType = new AMMediaType();
            try
            {
                int hr = m_sampleGrabber.GetConnectedMediaType(mediaType);
                DsError.ThrowExceptionForHR(hr);
                if (mediaType.formatPtr == IntPtr.Zero)
                    throw new WPFMediaKitException("SampleGrabber has no negotiated video format.");

                int width;
                int signedHeight;
                if (mediaType.formatType == FormatType.VideoInfo2)
                {
                    var videoInfo = Marshal.PtrToStructure<VideoInfoHeader2>(mediaType.formatPtr);
                    width = videoInfo.BmiHeader.Width;
                    signedHeight = videoInfo.BmiHeader.Height;
                }
                else
                {
                    var videoInfo = Marshal.PtrToStructure<VideoInfoHeader>(mediaType.formatPtr);
                    width = videoInfo.BmiHeader.Width;
                    signedHeight = videoInfo.BmiHeader.Height;
                }
                int height = Math.Abs(signedHeight);
                if (width <= 0 || height <= 0)
                    throw new WPFMediaKitException("SampleGrabber negotiated an invalid frame size.");

                RawVideoPixelFormat pixelFormat = GetRawPixelFormat(mediaType.subType);
                if (pixelFormat == RawVideoPixelFormat.Unknown)
                    throw new WPFMediaKitException(
                        $"Unsupported raw capture subtype {mediaType.subType}.");

                m_rawFrameWidth = width;
                m_rawFrameHeight = height;
                m_rawFramePixelFormat = pixelFormat;
                m_rawFrameStride = CalculateRawStride(
                    pixelFormat, width, height, mediaType.sampleSize);
                RawFrameOutputTopDown = signedHeight < 0;
            }
            finally
            {
                DsUtils.FreeAMMediaType(mediaType);
            }
        }

        private static RawVideoPixelFormat GetRawPixelFormat(Guid subtype)
        {
            if (subtype == MediaSubType.YUY2)
                return RawVideoPixelFormat.Yuy2;
            if (subtype == MediaSubType.RGB24)
                return RawVideoPixelFormat.Bgr24;
            if (subtype == MediaSubType.RGB32)
                return RawVideoPixelFormat.Bgrx32;
            if (subtype == MediaSubType.NV12)
                return RawVideoPixelFormat.Nv12;
            if (subtype == MediaSubType.MJPG)
                return RawVideoPixelFormat.Mjpeg;
            return RawVideoPixelFormat.Unknown;
        }

        private static int CalculateRawStride(
            RawVideoPixelFormat format,
            int width,
            int height,
            int sampleSize)
        {
            switch (format)
            {
                case RawVideoPixelFormat.Yuy2:
                    return ((width * 16 + 31) / 32) * 4;
                case RawVideoPixelFormat.Bgr24:
                    return ((width * 24 + 31) / 32) * 4;
                case RawVideoPixelFormat.Bgrx32:
                    return width * 4;
                case RawVideoPixelFormat.Nv12:
                    return ((width + 3) / 4) * 4;
                case RawVideoPixelFormat.Mjpeg:
                    return Math.Max(1, sampleSize);
                default:
                    return width * 4;
            }
        }

        protected override void FreeResources()
        {
            /* We run the StopInternal() to avoid any
             * Dispatcher VeryifyAccess() issues */
            StopInternal();

            /* Let's clean up the base
             * class's stuff first */
            base.FreeResources();

#if DEBUG
            if (m_rotEntry != null)
                m_rotEntry.Dispose();

            m_rotEntry = null;
#endif
            if (m_videoFrame != null)
            {
                m_videoFrame.Dispose();
                m_videoFrame = null;
            }
            if (m_renderer != null)
            {
                Marshal.FinalReleaseComObject(m_renderer);
                m_renderer = null;
            }
            var videoProcAmp = m_videoProcAmp;
            var cameraControl = m_cameraControl;
            var captureDevice = m_captureDevice;
            m_videoProcAmp = null;
            m_cameraControl = null;
            if (videoProcAmp != null)
            {
                if (!ReferenceEquals(videoProcAmp, captureDevice))
                    Marshal.ReleaseComObject(videoProcAmp);
            }
            if (cameraControl != null)
            {
                if (!ReferenceEquals(cameraControl, captureDevice)
                    && !ReferenceEquals(cameraControl, videoProcAmp))
                    Marshal.ReleaseComObject(cameraControl);
            }
            if (m_captureDevice != null)
            {
                Marshal.FinalReleaseComObject(m_captureDevice);
                m_captureDevice = null;
            }
            if (m_sampleGrabber != null)
            {
                Marshal.FinalReleaseComObject(m_sampleGrabber);
                m_sampleGrabber = null;
            }
            if (m_lavVideoDecoder != null)
            {
                Marshal.FinalReleaseComObject(m_lavVideoDecoder);
                m_lavVideoDecoder = null;
            }
            m_rawFrameWidth = 0;
            m_rawFrameHeight = 0;
            m_rawFrameStride = 0;
            m_rawFramePixelFormat = RawVideoPixelFormat.Unknown;
            m_rawCaptureSubType = Guid.Empty;
            m_sampleGrabberFilter = null;
            RawFrameOutputTopDown = false;
            if (m_graph != null)
            {
                Marshal.FinalReleaseComObject(m_graph);
                m_graph = null;

                InvokeMediaClosed(new EventArgs());
            }
        }
    }
}
