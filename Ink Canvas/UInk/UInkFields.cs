using System;
using System.Collections.Generic;
using System.Text;
using MessagePack;

namespace Ink_Canvas.UInk
{
    // 必填键在前，requiredMask 与字段次序一起声明。键字节仅在静态 schema 初始化时分配。
    internal sealed class UInkSchema
    {
        internal readonly string[] Names;
        internal readonly byte[][] Keys;
        internal readonly int RequiredMask;

        internal UInkSchema(int required, string names)
        {
            Names = names.Split(' ');
            Keys = Array.ConvertAll(Names, Encoding.UTF8.GetBytes);
            RequiredMask = (1 << required) - 1;
        }

        internal int Key(ref MessagePackReader reader)
        {
            if (reader.NextMessagePackType != MessagePackType.String)
            {
                reader.Skip();
                return -1;
            }
            if (!reader.TryReadStringSpan(out var key)) return Array.IndexOf(Names, reader.ReadString());
            for (int i = 0; i < Keys.Length; i++)
                if (key.SequenceEqual(Keys[i])) return i;
            return -1;
        }
    }

    internal readonly struct UInkValue
    {
        private readonly ReadOnlyMemory<byte> bytes;
        internal UInkValue(ReadOnlyMemory<byte> value) => bytes = value;
        internal UInkValue Suffix(int offset) => new(bytes.Slice(offset));
        internal ReadOnlySpan<byte> Span => bytes.Span;
        internal bool Present => !bytes.IsEmpty;
        internal MessagePackReader Reader() => Present ? new MessagePackReader(bytes) : throw new UInkFieldException();
        internal static UInkValue Take(ref MessagePackReader r) => new(r.ReadRaw().First);

        internal string Text()
        {
            var r = Reader();
            if (r.NextMessagePackType != MessagePackType.String) throw new UInkFieldException();
            return r.ReadString();
        }

        internal string GuidText()
        {
            string s = Text();
            return s.Length == 36 && Guid.TryParseExact(s, "D", out _) ? s.ToLowerInvariant() : throw new UInkFieldException();
        }

        internal int Int() { var r = Reader(); return UInkNumeric.Int32(ref r); }
        internal uint UInt() { var r = Reader(); return (uint)UInkNumeric.Unsigned(ref r, uint.MaxValue); }
        internal ulong ULong() { var r = Reader(); return UInkNumeric.Unsigned(ref r); }
        internal float Float() { var r = Reader(); return UInkNumeric.Single(ref r); }
        internal double Double() { var r = Reader(); return UInkNumeric.Double(ref r); }
        internal float Positive() { float f = Float(); return f > 0 ? f : throw new UInkFieldException(); }
        internal bool Bool()
        {
            var r = Reader();
            return r.NextMessagePackType == MessagePackType.Boolean ? r.ReadBoolean() : throw new UInkFieldException();
        }

        internal float Unit(UInkReadResult result, string rule)
        {
            float f = Float();
            if (f >= 0 && f <= 1) return f;
            result.Note(rule);
            return Math.Clamp(f, 0, 1);
        }

        internal int? Enum(UInkReadResult result, int max, string rule)
        {
            if (!Present) return null;
            int i = Int();
            if (i >= 0 && i <= max) return i;
            result.Note(rule);
            return 0;
        }

        internal float[] Vector(int size)
        {
            var r = Reader();
            if (r.NextMessagePackType != MessagePackType.Array || r.ReadArrayHeader() != size)
                throw new UInkFieldException();
            var values = new float[size];
            for (int i = 0; i < size; i++) values[i] = UInkNumeric.Single(ref r);
            return values;
        }
    }

    internal sealed class UInkFields
    {
        private readonly UInkSchema schema;
        private readonly UInkValue[] values;
        internal UInkValue this[string name] => values[Array.IndexOf(schema.Names, name)];

        internal UInkFields(UInkValue raw, UInkSchema schema, UInkReadResult result)
        {
            this.schema = schema;
            var r = raw.Reader();
            if (r.NextMessagePackType != MessagePackType.Map) throw new UInkFieldException();
            int n = r.ReadMapHeader(), seenMask = 0;
            values = new UInkValue[schema.Keys.Length];
            for (int i = 0; i < n; i++)
            {
                int key = schema.Key(ref r);
                // TYPE-8：整个切片已通过有界 scanner；Skip 不可能越过已验证的帧。
                if (key < 0) { r.Skip(); result.Note("TYPE-8"); continue; }
                int bit = 1 << key;
                if ((seenMask & bit) != 0) throw new UInkDuplicateKey();
                seenMask |= bit;
                // 最后一项的结束位置就是已验证的 Map 末尾。常见的 points 数组无需再扫描一次。
                values[key] = i == n - 1 ? raw.Suffix((int)r.Consumed) : UInkValue.Take(ref r);
            }
            if ((seenMask & schema.RequiredMask) != schema.RequiredMask) throw new UInkFieldException();
        }

        internal string Text(string name) => this[name].Present ? this[name].Text() : null;
        internal uint? UInt(string name) => this[name].Present ? this[name].UInt() : null;
        internal int? Int(string name) => this[name].Present ? this[name].Int() : null;
        internal float? Float(string name) => this[name].Present ? this[name].Float() : null;

        internal static Dictionary<string, string> Strings(UInkValue raw, bool privateOnly, UInkReadResult result)
        {
            if (!raw.Present) return null;
            var r = raw.Reader();
            if (r.NextMessagePackType != MessagePackType.Map) { result.Note("TYPE-4"); return null; }
            int n = r.ReadMapHeader(), total = 0;
            Dictionary<string, string> map = null;
            for (int i = 0; i < n; i++)
            {
                if (r.NextMessagePackType != MessagePackType.String) { r.Skip(); r.Skip(); result.Note("TYPE-8"); continue; }
                var key = r.ReadStringSequence().Value;
                // TYPE-4：ICC 拥有 icc: 命名空间，保留其中任意键的字符串值。
                if ((privateOnly && !key.FirstSpan.StartsWith(PrivatePrefix)) ||
                    r.NextMessagePackType != MessagePackType.String)
                {
                    r.Skip();
                    result.Note("TYPE-8");
                    continue;
                }
                var value = r.ReadStringSequence().Value;
                if (privateOnly && (key.Length > 65536 || value.Length > 65536 || total + key.Length + value.Length > (1 << 20)))
                {
                    result.LimitExceeded = true;
                    result.FailureOffset ??= result.Offset;
                    result.Note("extra-limit");
                    continue;
                }
                total += (int)(key.Length + value.Length);
                (map ??= new(StringComparer.Ordinal))[Encoding.UTF8.GetString(key.FirstSpan)] =
                    Encoding.UTF8.GetString(value.FirstSpan);
            }
            return map;
        }
        private static readonly byte[] PrivatePrefix = Encoding.UTF8.GetBytes("icc:");
    }
}
