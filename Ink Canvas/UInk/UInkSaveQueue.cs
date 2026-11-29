using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Ink_Canvas.UInk
{
    internal sealed class UInkSaveQueue
    {
        private sealed class Job
        {
            internal object Key;
            internal bool Timed;
            internal Action Write;
            internal Action Release;
            internal readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly LinkedList<Job> jobs = new();
        private readonly Dictionary<object, LinkedListNode<Job>> pending = new();
        private Task worker;

        internal Task Enqueue(object document, string target, bool timed, Action write, Action release)
        {
            var job = new Job { Key = document, Timed = timed,
                Write = write, Release = release };
            lock (jobs)
            {
                // 只合并同一文档尚未开始的定时任务；新快照按实际接收顺序入队。
                if (timed && pending.Remove(job.Key, out var superseded))
                {
                    jobs.Remove(superseded);
                    superseded.Value.Release?.Invoke();
                    superseded.Value.Completion.SetResult(false);
                }
                var node = jobs.AddLast(job);
                Debug.WriteLine($"UInk 保存队列长度 {jobs.Count}");
                if (timed) pending.Add(job.Key, node);
                worker ??= Task.Run(Run);
            }
            return job.Completion.Task;
        }

        internal Task DrainAsync()
        {
            lock (jobs) return worker ?? Task.CompletedTask;
        }

        private void Run()
        {
            while (true)
            {
                Job job;
                lock (jobs)
                {
                    if (jobs.First == null)
                    {
                        worker = null;
                        return;
                    }
                    job = jobs.First.Value;
                    jobs.RemoveFirst();
                    if (job.Timed) pending.Remove(job.Key);
                }
                try
                {
                    var elapsed = Stopwatch.StartNew();
                    try { job.Write(); }
                    finally
                    {
                        Debug.WriteLine($"UInk 后台保存 {elapsed.ElapsedMilliseconds} ms");
                        job.Release?.Invoke();
                    }
                    job.Completion.SetResult(true);
                }
                catch (Exception ex) { job.Completion.SetException(ex); }
            }
        }
    }
}
