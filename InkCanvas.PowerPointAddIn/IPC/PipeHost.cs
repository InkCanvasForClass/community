using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using InkCanvasPPTAgent.Contracts;

namespace InkCanvas.PowerPointAddIn.IPC
{
    public sealed class PipeHost : IDisposable
    {
        private readonly Func<string, string> _dispatch;
        private readonly string _pipeName;
        private readonly object _lifecycleLock = new object();
        private readonly object _sendLock = new object();
        private readonly SemaphoreSlim _sendGate = new SemaphoreSlim(1, 1);
        private int _queuedFrames;
        private CancellationTokenSource _cts;
        private volatile NamedPipeServerStream _currentPipe;
        private volatile bool _clientConnected;
        private bool _disposed;

        public bool IsEnabled => _clientConnected;

        public PipeHost(Func<string, string> dispatch) : this(dispatch, PipeConstants.PipeName) { }

        internal PipeHost(Func<string, string> dispatch, string pipeName)
        {
            _dispatch = dispatch;
            _pipeName = pipeName;
        }

        /// <summary>
        /// 向当前连接的客户端主动推送消息（状态/事件）。
        /// 线程安全，可从任意线程调用。
        /// </summary>
        public void SendFrame(string json)
        {
            var pipe = _currentPipe;
            if (pipe == null || !pipe.IsConnected || string.IsNullOrEmpty(json)) return;
            if (Interlocked.Increment(ref _queuedFrames) > 64)
            {
                Interlocked.Decrement(ref _queuedFrames);
                return;
            }
            _ = SendFrameAsync(pipe, json);
        }

        private async Task SendFrameAsync(NamedPipeServerStream pipe, string json)
        {
            bool entered = false;
            using (var timeout = new CancellationTokenSource(PipeConstants.RequestTimeoutMilliseconds))
            {
                try
                {
                    await _sendGate.WaitAsync(timeout.Token).ConfigureAwait(false);
                    entered = true;
                    using (timeout.Token.Register(() => { try { pipe.Dispose(); } catch { } }))
                    {
                        if (!ReferenceEquals(pipe, _currentPipe)) return;
                        await InkCanvasPPTAgent.Contracts.PipeFrame.WriteFrameAsync(pipe, json, timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                finally
                {
                    if (entered) _sendGate.Release();
                    Interlocked.Decrement(ref _queuedFrames);
                }
            }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _cts != null) return;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                Task.Run(() => AcceptLoop(token));
            }
        }

        public void Stop()
        {
            lock (_lifecycleLock)
            {
                try { _cts?.Cancel(); } catch { }
                _cts?.Dispose();
                _cts = null;
                _clientConnected = false;
                // 取消令牌可结束等待连接，但已连接的 ReadFrame 必须通过关闭管道解除。
                try { _currentPipe?.Dispose(); } catch { }
                _currentPipe = null;
            }
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
                Stop();
            }
        }

        private async Task AcceptLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    lock (_lifecycleLock)
                    {
                        if (token.IsCancellationRequested) return;
                        pipe = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.InOut,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous);
                        _currentPipe = pipe;
                    }

                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    lock (_lifecycleLock)
                    {
                        if (token.IsCancellationRequested) return;
                        _clientConnected = true;
                    }
                    System.Diagnostics.Debug.WriteLine("ICC PPT Agent: client connected");

                    HandleClient(pipe, token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"ICC PPT Agent pipe error: {ex.Message}");
                }
                finally
                {
                    lock (_lifecycleLock)
                    {
                        if (ReferenceEquals(_currentPipe, pipe))
                        {
                            _clientConnected = false;
                            _currentPipe = null;
                        }
                        try { pipe?.Dispose(); } catch { }
                    }
                }
            }
        }

        private void HandleClient(NamedPipeServerStream pipe, CancellationToken token)
        {
            while (!token.IsCancellationRequested && pipe.IsConnected)
            {
                try
                {
                    string requestJson = PipeFrame.ReadFrame(pipe);
                    string responseJson = _dispatch.Invoke(requestJson);
                    if (!string.IsNullOrEmpty(responseJson))
                    {
                        SendFrame(responseJson);
                    }
                }
                catch (IOException) { break; }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"ICC PPT Agent handle error: {ex.Message}");
                    break;
                }
            }
        }
    }
}
