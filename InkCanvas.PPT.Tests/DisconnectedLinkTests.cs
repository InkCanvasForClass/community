using System;
using Ink_Canvas.Helpers;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class DisconnectedLinkTests
    {
        [Theory]
        [InlineData("COM")]
        [InlineData("ROT")]
        [InlineData("Agent")]
        public void WithNoConnectionQueriesAndCommandsHaveSafeDefaults(string mode)
        {
            using var workspace = new TestWorkspace();
            using IPPTLinkManager manager = mode switch
            {
                "COM" => new ComPPTLinkManager(),
                "ROT" => new ROTPPTManager(),
                "Agent" => new PPTAgentLinkManager(),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };

            // Do not start monitoring: this test must not attach to any Office instance.
            Assert.False(manager.IsConnected);
            Assert.False(manager.IsInSlideShow);
            Assert.Equal(0, manager.GetCurrentSlideNumber());
            Assert.Equal(0, manager.SlidesCount);
            Assert.True(string.IsNullOrEmpty(manager.GetPresentationName()));
            Assert.True(string.IsNullOrEmpty(manager.GetPresentationPath()));
            Assert.Null(manager.GetCurrentActivePresentation());
            Assert.False(manager.TryStartSlideShow());
            Assert.False(manager.TryEndSlideShow());
            Assert.False(manager.TryNavigateNext());
            Assert.False(manager.TryNavigatePrevious());
            Assert.False(manager.TryNavigateToSlide(1));
            Assert.False(manager.TryShowSlideNavigation());
            Assert.Empty(manager.ExportSlideThumbnails(160, 90));
        }
    }
}
