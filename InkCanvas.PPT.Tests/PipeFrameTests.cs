using System;
using System.IO;
using Xunit;
using AddInFrame = InkCanvas.PowerPointAddIn.IPC.PipeFrame;
using ContractsFrame = InkCanvasPPTAgent.Contracts.PipeFrame;

namespace InkCanvas.PPT.Tests
{
    public class PipeFrameTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WritesLittleEndianUtf8ByteCount(bool fromAddIn)
        {
            using var stream = new MemoryStream();
            Write(fromAddIn, stream, "\"页\"");

            Assert.Equal(new byte[] { 5, 0, 0, 0, 0x22, 0xE9, 0xA1, 0xB5, 0x22 }, stream.ToArray());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BothEndpointsReadConsecutiveFramesFromFragmentedStream(bool fromAddIn)
        {
            using var wire = new MemoryStream();
            Write(fromAddIn, wire, "{\"Data\":\"第 3 页\"}");
            Write(fromAddIn, wire, "{\"Data\":4}");
            using var stream = new FragmentedStream(wire.ToArray());

            Assert.Equal("{\"Data\":\"第 3 页\"}", Read(!fromAddIn, stream));
            Assert.Equal("{\"Data\":4}", Read(!fromAddIn, stream));
            Assert.Equal(stream.Length, stream.Position);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IncompleteHeaderOrBodyReportsClosedStream(bool atAddIn)
        {
            using var header = new MemoryStream(new byte[] { 3, 0 });
            using var body = new MemoryStream(new byte[] { 3, 0, 0, 0, 0x41, 0x42 });

            Assert.Throws<IOException>(() => Read(atAddIn, header));
            Assert.Throws<IOException>(() => Read(atAddIn, body));
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(true, 0)]
        [InlineData(false, -1)]
        [InlineData(true, -1)]
        [InlineData(false, 1048577)]
        [InlineData(true, 1048577)]
        public void LengthOutsideProtocolLimitIsRejectedBeforeReadingBody(bool atAddIn, int length)
        {
            using var stream = new MemoryStream(BitConverter.GetBytes(length));
            Assert.Throws<InvalidOperationException>(() => Read(atAddIn, stream));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ExactlyOneMiBIsAllowedButEmptyAndLargerFramesAreNot(bool fromAddIn)
        {
            using var stream = new MemoryStream();
            Assert.Throws<InvalidOperationException>(() => Write(fromAddIn, stream, ""));
            Assert.Throws<InvalidOperationException>(() => Write(fromAddIn, stream, new string('x', 1048577)));
            Assert.Equal(0, stream.Length);

            string largest = new string('x', 1048576);
            Write(fromAddIn, stream, largest);
            stream.Position = 0;
            Assert.Equal(largest, Read(!fromAddIn, stream));
        }

        private static string Read(bool atAddIn, Stream stream) =>
            atAddIn ? AddInFrame.ReadFrame(stream) : ContractsFrame.ReadFrame(stream);

        private static void Write(bool atAddIn, Stream stream, string json)
        {
            if (atAddIn) AddInFrame.WriteFrame(stream, json);
            else ContractsFrame.WriteFrame(stream, json);
        }

        private sealed class FragmentedStream : MemoryStream
        {
            public FragmentedStream(byte[] bytes) : base(bytes) { }

            public override int Read(byte[] buffer, int offset, int count) =>
                base.Read(buffer, offset, Math.Min(1, count));
        }
    }
}
