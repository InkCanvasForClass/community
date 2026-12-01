using System;
using System.Buffers.Binary;

namespace Ink_Canvas.UInk
{
    internal enum UInkFrame { Complete, Truncated, Malformed, LimitExceeded }

    internal static class UInkBlockScanner
    {
        internal const int MaxFile = 128 << 20, MaxObject = 32 << 20, MaxString = 8 << 20;
        internal const int MaxContainer = 1_000_000, MaxDepth = 32, MaxPoints = 4_000_000;

        // FILE-16/17：只从已知边界进入，不在失败位置后搜索可疑的块头。
        internal static UInkFrame Scan(ReadOnlySpan<byte> bytes, out int length)
        {
            Span<int> remaining = stackalloc int[MaxDepth + 1];
            int depth = 0;
            remaining[0] = 1;
            length = 0;
            while (depth >= 0)
            {
                if (remaining[depth]-- == 0) { depth--; continue; }
                if (length >= MaxObject) return UInkFrame.LimitExceeded;
                if (length == bytes.Length) return UInkFrame.Truncated;
                byte code = bytes[length++];
                if (code < 0x80 || code >= 0xe0) continue;

                int children = 0, prefix = 0;
                uint payload = 0;
                if (code < 0x90) children = 2 * (code & 15);
                else if (code < 0xa0) children = code & 15;
                else if (code < 0xc0) payload = (uint)(code & 31);
                else switch (code)
                {
                    case 0xc0: case 0xc2: case 0xc3: continue;
                    case 0xc1: return UInkFrame.Malformed;
                    case 0xcc: case 0xd0: payload = 1; break;
                    case 0xcd: case 0xd1: payload = 2; break;
                    case 0xce: case 0xd2: case 0xca: payload = 4; break;
                    case 0xcf: case 0xd3: case 0xcb: payload = 8; break;
                    case 0xd4: case 0xd5: case 0xd6: case 0xd7: case 0xd8:
                        payload = 1u + (1u << (code - 0xd4)); break;
                    case 0xc4: case 0xc7: case 0xd9: prefix = 1; break;
                    case 0xc5: case 0xc8: case 0xda: case 0xdc: case 0xde: prefix = 2; break;
                    default: prefix = 4; break;
                }
                if (prefix != 0)
                {
                    if (length + prefix > MaxObject) return UInkFrame.LimitExceeded;
                    if (bytes.Length - length < prefix) return UInkFrame.Truncated;
                    var header = bytes.Slice(length, prefix);
                    uint count = prefix == 1 ? header[0] : prefix == 2 ?
                        BinaryPrimitives.ReadUInt16BigEndian(header) : BinaryPrimitives.ReadUInt32BigEndian(header);
                    length += prefix;
                    if (code >= 0xdc)
                    {
                        if (count > MaxContainer) return UInkFrame.LimitExceeded;
                        children = (int)count * (code >= 0xde ? 2 : 1);
                    }
                    else
                    {
                        if (count > MaxObject || (code >= 0xd9 && count > MaxString)) return UInkFrame.LimitExceeded;
                        payload = count + (code >= 0xc7 && code <= 0xc9 ? 1u : 0u);
                    }
                }
                if (length + (long)payload > MaxObject) return UInkFrame.LimitExceeded;
                if (payload > bytes.Length - length) return UInkFrame.Truncated;
                length += (int)payload;
                // 空容器也有一层深度，不能用最后一个空 Map 绕过深度上限。
                if (depth == MaxDepth && (code < 0xa0 || code >= 0xdc)) return UInkFrame.LimitExceeded;
                if (children > 0) remaining[++depth] = children;
            }
            return UInkFrame.Complete;
        }
    }
}
