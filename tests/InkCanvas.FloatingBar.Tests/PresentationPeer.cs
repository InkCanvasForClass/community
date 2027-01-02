using System;
using System.Threading.Tasks;
using Ink_Canvas.Helpers;
using InkCanvas.PowerPointAddIn.Core;
using InkCanvas.PowerPointAddIn.IPC;
using InkCanvasPPTAgent.Contracts;
using Newtonsoft.Json.Linq;

namespace InkCanvas.FloatingBar.Tests
{
    // Simulates the Office endpoint only; framing, transport and host manager are production code.
    internal sealed class PresentationPeer : IDisposable
    {
        private readonly PipeHost _host;
        private readonly bool _alreadyRunning;
        private readonly TaskCompletionSource<bool> _initialRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string PipeName { get; } = "icc-toolbar-test-" + Guid.NewGuid().ToString("N");
        internal PPTStatePublisher Publisher { get; }
        internal PresentationPeer(bool alreadyRunning)
        {
            _alreadyRunning = alreadyRunning;
            _host = new PipeHost(Dispatch, PipeName);
            Publisher = new PPTStatePublisher(_host.SendFrame);
            _host.Start();
        }

        internal static PPTState State(bool running) => new()
        {
            IsRunning = running, SlideIndex = 1, SlideId = 256, TotalSlides = 3,
            PresentationName = "Toolbar.pptx", PresentationFullName = @"C:\fixture\Toolbar.pptx"
        };

        private string Dispatch(string json)
        {
            var request = JObject.Parse(json);
            if ((string)request["Cmd"] != "state") return null;
            _initialRead.TrySetResult(true);
            return Publisher.SendResponse("state", State(_alreadyRunning), (string)request["RequestId"]);
        }

        internal async Task Begin(PPTAgentLinkManager manager)
        {
            manager.StartMonitoring();
            await _initialRead.Task.WaitAsync(Frames.Deadline);
            await Frames.Until("Agent initial response applied", () => manager.GetPresentationName() == "Toolbar.pptx");
            if (!_alreadyRunning) Publisher.RaiseEvent(PPTEvents.SlideShowBegin, State(true));
        }

        public void Dispose() => _host.Dispose();
    }
}
