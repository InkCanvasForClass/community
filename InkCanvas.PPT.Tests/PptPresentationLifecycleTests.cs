using Ink_Canvas.Helpers;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class PptPresentationLifecycleTests
    {
        [Fact]
        public void DuplicateBeginEventsOnlyCreateOneSession()
        {
            var lifecycle = new PptPresentationLifecycle();

            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out var token));
            Assert.False(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out _));
            Assert.True(lifecycle.TryActivate(token));

            Assert.Equal(PptPresentationPhase.Active, lifecycle.Phase);
            Assert.Equal(PptPresentationKind.PowerPoint, lifecycle.Kind);
            Assert.Equal(token.Generation, lifecycle.Generation);
        }

        [Fact]
        public void EndDuringStartIsCoalescedAndPreventsLateActivation()
        {
            var lifecycle = new PptPresentationLifecycle();
            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out var token));

            Assert.True(lifecycle.TryEnd(out var ending));
            Assert.Equal(token, ending);
            Assert.False(lifecycle.TryEnd(out _));
            Assert.False(lifecycle.TryActivate(token));
            Assert.Equal(PptPresentationPhase.Ending, lifecycle.Phase);

            Assert.True(lifecycle.TryCompleteEnd(token, out var pending));
            Assert.Null(pending);
            Assert.Equal(PptPresentationPhase.Idle, lifecycle.Phase);
            Assert.Equal(PptPresentationKind.None, lifecycle.Kind);
        }

        [Fact]
        public void BeginReceivedDuringEndIsReplayedAfterFinalization()
        {
            var lifecycle = new PptPresentationLifecycle();
            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "first", new object(),
                out var first));
            Assert.True(lifecycle.TryActivate(first));
            Assert.True(lifecycle.TryEnd(out var ending));

            var nextPayload = new object();
            Assert.False(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "second", nextPayload,
                out _));
            Assert.True(lifecycle.TryCompleteEnd(ending, out var pending));
            Assert.NotNull(pending);
            Assert.Equal(PptPresentationKind.PowerPoint, pending.Value.Kind);
            Assert.Equal("second", pending.Value.PresentationKey);
            Assert.Same(nextPayload, pending.Value.Payload);
        }

        [Fact]
        public void ANewSessionGetsANewGenerationAfterTheOldOneEnds()
        {
            var lifecycle = new PptPresentationLifecycle();
            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "first", new object(),
                out var first));
            Assert.True(lifecycle.TryActivate(first));
            Assert.True(lifecycle.TryEnd(out var ending));
            Assert.True(lifecycle.TryCompleteEnd(ending, out _));

            Assert.True(lifecycle.TryBegin(PptPresentationKind.External, "pdf", new object(),
                out var second));
            Assert.True(second.Generation > first.Generation);
            Assert.Equal(PptPresentationKind.External, second.Kind);
        }

        [Fact]
        public void ExternalSourcesAreRejectedWhilePowerPointIsEnding()
        {
            var lifecycle = new PptPresentationLifecycle();
            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out var first));
            Assert.True(lifecycle.TryActivate(first));
            Assert.True(lifecycle.TryEnd(out var ending));

            Assert.False(lifecycle.TryBegin(PptPresentationKind.External, "plugin-pdf", new object(),
                out _));
            Assert.True(lifecycle.TryCompleteEnd(ending, out var pending));
            Assert.Null(pending);
            Assert.Equal(PptPresentationPhase.Idle, lifecycle.Phase);
        }

        [Fact]
        public void DuplicateBeginForTheEndingPresentationIsNotReplayed()
        {
            var lifecycle = new PptPresentationLifecycle();
            Assert.True(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out var first));
            Assert.True(lifecycle.TryActivate(first));
            Assert.True(lifecycle.TryEnd(out var ending));

            Assert.False(lifecycle.TryBegin(PptPresentationKind.PowerPoint, "lesson", new object(),
                out _));
            Assert.True(lifecycle.TryCompleteEnd(ending, out var pending));
            Assert.Null(pending);
        }
    }
}
