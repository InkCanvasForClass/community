using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Ink_Canvas.Helpers;
using InkCanvasPPTAgent.Contracts;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class AgentLinkTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(12345)]
        public async Task JoiningAnAlreadyRunningShowSynchronizesWithoutAnotherOfficeEvent(int showWindowHandle)
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer(new PPTState
            {
                PresentationName = "地理.pptx", SlideIndex = 7, TotalSlides = 12, IsRunning = true,
                SlideShowWindowHandle = showWindowHandle
            });
            using var manager = new PPTAgentLinkManager(peer.PipeName);
            var begin = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.SlideShowBegin += _ => begin.TrySetResult(true);
            manager.StartMonitoring();
            await peer.ExpectCommandAsync("state");
            await begin.Task.WaitAsync(AgentPeer.Deadline);

            Assert.True(manager.IsInSlideShow);
            Assert.Equal("地理.pptx", manager.GetPresentationName());
            Assert.Equal(7, manager.GetCurrentSlideNumber());
            Assert.Equal(12, manager.SlidesCount);
            Assert.Equal(showWindowHandle, manager.CurrentState.SlideShowWindowHandle);
        }

        [Fact]
        public async Task MirroredSnapshotsDoNotRepeatOfficeEvents()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var manager = new PPTAgentLinkManager(peer.PipeName);
            var changes = new ConcurrentQueue<string>();
            var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.PresentationOpen += state => changes.Enqueue("open:" + ((PPTState)state).PresentationName);
            manager.SlideShowBegin += state => changes.Enqueue("begin:" + ((PPTState)state).SlideIndex);
            manager.SlideShowNextSlide += state => changes.Enqueue("slide:" + ((PPTState)state).SlideIndex);
            manager.SlideShowEnd += _ => changes.Enqueue("end");
            manager.PresentationClose += _ =>
            {
                changes.Enqueue("close");
                closed.TrySetResult(true);
            };
            manager.StartMonitoring();
            await peer.ExpectCommandAsync("state");

            PPTState ShowState(int page, bool running) => new PPTState
            {
                PresentationName = "Lesson.pptx", TotalSlides = 4, SlideIndex = page, IsRunning = running
            };
            peer.Publisher.RaiseEvent("presentationOpen", ShowState(0, false));
            peer.Publisher.PublishState(ShowState(0, false));
            peer.Publisher.RaiseEvent("slideShowBegin", ShowState(1, true));
            peer.Publisher.PublishState(ShowState(1, true));
            peer.Publisher.RaiseEvent("slideShowNextSlide", ShowState(2, true));
            peer.Publisher.PublishState(ShowState(2, true));
            peer.Publisher.PublishState(ShowState(4, true)); // Polling alone can also detect a new page.
            peer.Publisher.RaiseEvent("slideShowEnd", ShowState(0, false));
            peer.Publisher.PublishState(ShowState(0, false));
            peer.Publisher.RaiseEvent("presentationClose", new PPTState());

            await closed.Task.WaitAsync(AgentPeer.Deadline);
            Assert.Equal(new[] { "open:Lesson.pptx", "begin:1", "slide:2", "slide:4", "end", "close" }, changes.ToArray());
            Assert.False(manager.IsInSlideShow);
            Assert.Empty(manager.GetPresentationName());
        }

        [Fact]
        public async Task NavigationSendsTheExpectedCommandsAndOneBasedPage()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var manager = new PPTAgentLinkManager(peer.PipeName);
            manager.StartMonitoring();
            await peer.ExpectCommandAsync("state");

            Assert.False(manager.TryNavigateToSlide(0));
            Assert.False(manager.TryNavigateToSlide(-1));
            Assert.True(manager.TryStartSlideShow());
            await peer.ExpectCommandAsync("startSlideShow");
            Assert.True(manager.TryNavigateNext());
            await peer.ExpectCommandAsync("next");
            Assert.True(manager.TryNavigatePrevious());
            await peer.ExpectCommandAsync("prev");
            Assert.True(manager.TryNavigateToSlide(3));
            var jump = await peer.ExpectCommandAsync("gotoSlide");
            Assert.Equal(3, (int)jump["Data"]["SlideNumber"]);
            Assert.True(manager.TryShowSlideNavigation());
            await peer.ExpectCommandAsync("showSlideNavigation");
            Assert.True(manager.TryUnhideHiddenSlides());
            await peer.ExpectCommandAsync("unhideHiddenSlides");
            Assert.True(manager.TryDisableAutoPlayTimings());
            await peer.ExpectCommandAsync("disableAutoPlayTimings");
            Assert.True(manager.TryEndSlideShow());
            await peer.ExpectCommandAsync("endSlideShow");
        }

        [Fact]
        public async Task SmartRegionsRetainSlideIdentityCoordinatesAndFullWindowHandle()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var manager = new PPTAgentLinkManager(peer.PipeName);
            manager.StartMonitoring();
            await peer.ExpectCommandAsync("state");

            var regions = Task.Run(manager.GetSmartRegions);
            var request = await peer.ExpectCommandAsync("getSmartRegions");
            // An independent version-1 payload, not a round-trip of the receiving DTO.
            peer.Reply(request, JObject.Parse(@"{
                'SlideIndex': 5, 'SlideShowWindowHandle': 4294967297, 'SlideWidth': 960, 'SlideHeight': 540,
                'Regions': [{'X': 120.5, 'Y': 80, 'Width': 320, 'Height': 180, 'ShapeName': '视频', 'MediaType': 3}]
            }"));
            var result = await regions.WaitAsync(AgentPeer.Deadline);
            var video = Assert.Single(result.Regions);
            Assert.Equal(5, result.SlideIndex);
            Assert.Equal(4294967297L, result.SlideShowWindowHandle);
            Assert.Equal((960f, 540f), (result.SlideWidth, result.SlideHeight));
            Assert.Equal((120.5, 80d, 320d, 180d), (video.X, video.Y, video.Width, video.Height));
            Assert.Equal(("视频", 3), (video.ShapeName, video.MediaType));
        }

        [Fact]
        public async Task AgentWithoutThumbnailExportReturnsEmptyRatherThanFakePages()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var manager = new PPTAgentLinkManager(peer.PipeName);
            manager.StartMonitoring();
            await peer.ExpectCommandAsync("state");

            var export = Task.Run(() => manager.ExportSlideThumbnails(160, 90));
            var request = await peer.ExpectCommandAsync("exportSlideThumbnails");
            Assert.Equal(160, (int)request["Data"]["Width"]);
            Assert.Equal(90, (int)request["Data"]["Height"]);
            peer.Reply(request, new ExportSlideThumbnailsResponse());
            Assert.Empty(await export.WaitAsync(AgentPeer.Deadline));
        }

        [Fact]
        public async Task EndingTheHostResetsShowStateAndNextConnectionUsesItsOwnPresentation()
        {
            using var workspace = new TestWorkspace();
            using var firstPeer = new AgentPeer(new PPTState
            {
                PresentationName = "First.pptx", SlideIndex = 7, TotalSlides = 12, IsRunning = true
            });
            using var manager = new PPTAgentLinkManager(firstPeer.PipeName);
            var firstShow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var disconnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var nextShow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.SlideShowBegin += payload =>
            {
                if (payload is PPTState state && state.PresentationName == "First.pptx") firstShow.TrySetResult(true);
                if (payload is PPTState next && next.PresentationName == "Second.pptx") nextShow.TrySetResult(true);
            };
            manager.PPTConnectionChanged += connected =>
            {
                if (!connected) disconnected.TrySetResult(true);
            };
            manager.StartMonitoring();
            await firstShow.Task.WaitAsync(AgentPeer.Deadline);

            firstPeer.Dispose();
            await disconnected.Task.WaitAsync(AgentPeer.Deadline);
            Assert.False(manager.IsConnected);
            Assert.False(manager.IsInSlideShow);
            Assert.Equal(0, manager.GetCurrentSlideNumber());
            Assert.Equal(0, manager.SlidesCount);
            Assert.Empty(manager.GetPresentationName());

            using var secondPeer = new AgentPeer(new PPTState
            {
                PresentationName = "Second.pptx", SlideIndex = 2, TotalSlides = 3, IsRunning = true
            }, firstPeer.PipeName);
            await nextShow.Task.WaitAsync(AgentPeer.Deadline);
            Assert.Equal("Second.pptx", manager.GetPresentationName());
            Assert.Equal(2, manager.GetCurrentSlideNumber());
            Assert.Equal(3, manager.SlidesCount);
        }
    }
}
