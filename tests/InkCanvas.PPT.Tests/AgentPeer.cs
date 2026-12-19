using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using InkCanvas.PowerPointAddIn.Core;
using InkCanvas.PowerPointAddIn.IPC;
using InkCanvasPPTAgent.Contracts;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    // Only the Office side of the connection is simulated. Both ends use product framing and a real pipe.
    internal sealed class AgentPeer : IDisposable
    {
        internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);
        private readonly PipeHost _host;
        private readonly Channel<JObject> _commands = Channel.CreateUnbounded<JObject>();
        private readonly PPTState _initialState;

        public string PipeName { get; }
        public PPTStatePublisher Publisher { get; }

        public AgentPeer(PPTState initialState = null, string pipeName = null)
        {
            _initialState = initialState ?? new PPTState();
            PipeName = pipeName ?? "icc-ppt-test-" + Guid.NewGuid().ToString("N");
            _host = new PipeHost(Dispatch, PipeName);
            Publisher = new PPTStatePublisher(_host.SendFrame);
            _host.Start();
        }

        private string Dispatch(string json)
        {
            var request = JObject.Parse(json);
            _commands.Writer.TryWrite(request);
            return (string)request["Cmd"] == "state" ? Response(request, _initialState) : null;
        }

        public async Task<JObject> ExpectCommandAsync(string command)
        {
            using var timeout = new CancellationTokenSource(Deadline);
            var request = await _commands.Reader.ReadAsync(timeout.Token);
            Assert.Equal(1, (int)request["Version"]);
            Assert.Equal("cmd", (string)request["Type"]);
            Assert.Equal(command, (string)request["Cmd"]);
            Assert.False(string.IsNullOrEmpty((string)request["RequestId"]));
            return request;
        }

        public void Reply(JObject request, object data) => _host.SendFrame(Response(request, data));

        public void Reject(JObject request) => _host.SendFrame(Publisher.SendError((string)request["RequestId"], "Not available"));

        private string Response(JObject request, object data) =>
            Publisher.SendResponse((string)request["Cmd"], data, (string)request["RequestId"]);

        public void Dispose() => _host.Dispose();
    }
}
