using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class LoopbackHttpRequest
    {
        public string Method { get; set; }
        public string Target { get; set; }
        public Dictionary<string, string> Headers { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body { get; set; }
    }

    internal sealed class LoopbackHttpResponse
    {
        public int StatusCode { get; set; } = 200;
        public string ReasonPhrase { get; set; } = "OK";
        public string ContentType { get; set; } = "text/html; charset=utf-8";
        public string Body { get; set; } = string.Empty;
        public bool StopServer { get; set; }

        internal static LoopbackHttpResponse Html(string body, bool stopServer = false)
        {
            return new LoopbackHttpResponse
            {
                Body = body,
                StopServer = stopServer
            };
        }

        internal static LoopbackHttpResponse Text(string body, int statusCode = 200, bool stopServer = false)
        {
            return new LoopbackHttpResponse
            {
                StatusCode = statusCode,
                ReasonPhrase = statusCode == 200 ? "OK" : "Error",
                ContentType = "text/plain; charset=utf-8",
                Body = body,
                StopServer = stopServer
            };
        }
    }

    internal sealed class LoopbackHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation;
        private readonly Func<LoopbackHttpRequest, LoopbackHttpResponse> _handler;
        private readonly Task _runTask;

        internal LoopbackHttpServer(
            int port,
            Func<LoopbackHttpRequest, LoopbackHttpResponse> handler,
            CancellationToken cancellationToken)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _runTask = RunAsync();
        }

        internal Task Completion => _runTask;

        public void Dispose()
        {
            try
            {
                _cancellation.Cancel();
                _listener.Stop();
                _runTask.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // The callback listener is already shutting down.
            }
            finally
            {
                _cancellation.Dispose();
            }
        }

        private async Task RunAsync()
        {
            try
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_cancellation.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (SocketException) when (_cancellation.IsCancellationRequested)
                    {
                        break;
                    }

                    using (client)
                    {
                        bool stop = await HandleClientAsync(client, _cancellation.Token)
                            .ConfigureAwait(false);
                        if (stop)
                            break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected while closing the login window.
            }
            catch
            {
                // The awaiting flow observes timeouts or validation errors separately.
            }
        }

        private async Task<bool> HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using NetworkStream stream = client.GetStream();
            LoopbackHttpRequest request = await ReadRequestAsync(stream, cancellationToken)
                .ConfigureAwait(false);
            LoopbackHttpResponse response;
            try
            {
                response = _handler(request) ?? LoopbackHttpResponse.Text("Not found", 404);
            }
            catch (Exception ex)
            {
                response = LoopbackHttpResponse.Text("Callback error: " + ex.Message, 500, true);
            }
            await WriteResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
            return response.StopServer;
        }

        private static async Task<LoopbackHttpRequest> ReadRequestAsync(
            Stream stream,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[8192];
            using var headerBuffer = new MemoryStream();
            int headerEnd = -1;
            while (headerBuffer.Length < 64 * 1024 && headerEnd < 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                    break;
                int oldLength = (int)headerBuffer.Length;
                headerBuffer.Write(buffer, 0, read);
                byte[] current = headerBuffer.GetBuffer();
                for (int i = Math.Max(0, oldLength - 3); i <= (int)headerBuffer.Length - 4; i++)
                {
                    if (current[i] == '\r' && current[i + 1] == '\n' &&
                        current[i + 2] == '\r' && current[i + 3] == '\n')
                    {
                        headerEnd = i + 4;
                        break;
                    }
                }
            }

            if (headerEnd < 0)
                throw new InvalidDataException("Incomplete HTTP request.");

            byte[] all = headerBuffer.ToArray();
            string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
                throw new InvalidDataException("Empty HTTP request.");
            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2)
                throw new InvalidDataException("Invalid HTTP request line.");

            var request = new LoopbackHttpRequest
            {
                Method = requestLine[0],
                Target = requestLine[1]
            };
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    request.Headers[lines[i].Substring(0, colon).Trim()] =
                        lines[i].Substring(colon + 1).Trim();
                }
            }

            int contentLength = 0;
            if (request.Headers.TryGetValue("Content-Length", out string lengthText))
                int.TryParse(lengthText, out contentLength);
            contentLength = Math.Clamp(contentLength, 0, 64 * 1024);

            using var bodyBuffer = new MemoryStream();
            int existingBody = all.Length - headerEnd;
            if (existingBody > 0)
                bodyBuffer.Write(all, headerEnd, Math.Min(existingBody, contentLength));
            while (bodyBuffer.Length < contentLength)
            {
                int remaining = contentLength - (int)bodyBuffer.Length;
                int read = await stream.ReadAsync(
                        buffer.AsMemory(0, Math.Min(buffer.Length, remaining)),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                    break;
                bodyBuffer.Write(buffer, 0, read);
            }
            request.Body = Encoding.UTF8.GetString(bodyBuffer.ToArray());
            return request;
        }

        private static async Task WriteResponseAsync(
            Stream stream,
            LoopbackHttpResponse response,
            CancellationToken cancellationToken)
        {
            byte[] body = Encoding.UTF8.GetBytes(response.Body ?? string.Empty);
            string header =
                "HTTP/1.1 " + response.StatusCode + " " + response.ReasonPhrase + "\r\n" +
                "Content-Type: " + response.ContentType + "\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (body.Length > 0)
                await stream.WriteAsync(body.AsMemory(), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
