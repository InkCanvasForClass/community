using System;
using System.Collections.Generic;

namespace Ink_Canvas.UInk
{
    public enum UInkReadStatus { Ok, Rejected, Recovered }
    public sealed class UInkReadOptions
    {
        public bool MaterializeContent { get; set; } = true;
    }

    public sealed class UInkReadResult
    {
        public UInkReadStatus Status { get; internal set; }
        public UInkDocument Document { get; internal set; }
        public ushort? Version { get; internal set; }
        public bool TruncatedTail { get; internal set; }
        public bool StoppedOnCorruption { get; internal set; }
        public bool LimitExceeded { get; internal set; }
        public long? FailureOffset { get; internal set; }
        public int SkippedBlocks { get; internal set; }
        public int UnknownBlocks { get; internal set; }
        private bool lossy;
        public bool RequiresSaveAs => lossy || Pending > 0;
        public Dictionary<string, int> DiagnosticCounts { get; } = new();
        public List<string> Diagnostics { get; } = new();

        internal readonly Dictionary<string, int> FirstWorkspaceReference = new();
        internal readonly Dictionary<string, int> FirstDeviceReference = new();
        internal ReadOnlyMemory<byte> Bytes;
        internal int Offset, Points, Pending;

        internal void MarkLossy() => lossy = true;

        // 键仅取自解码器固定的规则编号；样本文本有界，不保存输入文件的任意字符串。
        internal void Note(string rule, bool loss = true)
        {
            DiagnosticCounts.TryGetValue(rule, out int count);
            DiagnosticCounts[rule] = count + 1;
            if (Diagnostics.Count < 64) Diagnostics.Add($"{rule} @ {Offset}");
            if (loss) lossy = true;
        }

        internal void Skip(string rule)
        {
            SkippedBlocks++;
            FailureOffset ??= Offset;
            Note(rule);
        }

        internal void StopAtLimit(string rule)
        {
            FailureOffset = Offset;
            LimitExceeded = true;
            Status = UInkReadStatus.Recovered;
            Note(rule);
        }

        internal void ReservePoints(int count)
        {
            if (count > UInkBlockScanner.MaxContainer || count > UInkBlockScanner.MaxPoints - Points)
                throw new UInkBudgetException();
            Points += count;
        }
    }
}
