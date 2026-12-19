using System;
using System.Threading.Tasks;
using Ink_Canvas.IPC;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class AgentPipeClientTests
    {
        [Fact]
        public async Task ConcurrentRequestsForTheSameCommandMatchResponsesByRequestId()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var client = new PPTAgentPipeClient(peer.PipeName);
            client.Start();
            await peer.ExpectCommandAsync("state");

            var first = client.SendRequestAsync<string>("getSmartRegions");
            var request1 = await peer.ExpectCommandAsync("getSmartRegions");
            var second = client.SendRequestAsync<string>("getSmartRegions");
            var request2 = await peer.ExpectCommandAsync("getSmartRegions");
            Assert.NotEqual((string)request1["RequestId"], (string)request2["RequestId"]);

            peer.Reply(request2, "second");
            peer.Reply(request1, "first");
            Assert.Equal("first", await first.WaitAsync(AgentPeer.Deadline));
            Assert.Equal("second", await second.WaitAsync(AgentPeer.Deadline));
        }

        [Fact]
        public async Task TimedOutResponseDoesNotCompleteTheNextRequest()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var client = new PPTAgentPipeClient(peer.PipeName);
            client.Start();
            await peer.ExpectCommandAsync("state");

            var pending = client.SendRequestAsync<string>("getSmartRegions", timeoutMilliseconds: 100);
            var oldRequest = await peer.ExpectCommandAsync("getSmartRegions");
            Assert.Null(await pending.WaitAsync(AgentPeer.Deadline));

            var next = client.SendRequestAsync<string>("getSmartRegions");
            var newRequest = await peer.ExpectCommandAsync("getSmartRegions");
            peer.Reply(oldRequest, "expired");
            peer.Reply(newRequest, "current");
            Assert.Equal("current", await next.WaitAsync(AgentPeer.Deadline));
        }

        [Fact]
        public async Task ErrorCompletesTheRequestAndLeavesConnectionUsable()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var client = new PPTAgentPipeClient(peer.PipeName);
            client.Start();
            await peer.ExpectCommandAsync("state");

            var rejected = client.SendRequestAsync<string>("getSmartRegions", timeoutMilliseconds: 30000);
            peer.Reject(await peer.ExpectCommandAsync("getSmartRegions"));
            Assert.Null(await rejected.WaitAsync(AgentPeer.Deadline));

            var retry = client.SendRequestAsync<string>("getSmartRegions");
            peer.Reply(await peer.ExpectCommandAsync("getSmartRegions"), "available");
            Assert.Equal("available", await retry.WaitAsync(AgentPeer.Deadline));
        }

        [Fact]
        public async Task DisconnectReleasesRequestsWithoutWaitingForTheirTimeout()
        {
            using var workspace = new TestWorkspace();
            using var peer = new AgentPeer();
            using var client = new PPTAgentPipeClient(peer.PipeName);
            client.Start();
            await peer.ExpectCommandAsync("state");

            var pending = client.SendRequestAsync<string>("getSmartRegions", timeoutMilliseconds: 30000);
            await peer.ExpectCommandAsync("getSmartRegions");
            peer.Dispose();

            Assert.Null(await pending.WaitAsync(AgentPeer.Deadline));
            Assert.False(client.IsConnected);
        }
    }
}
