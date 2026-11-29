using System;
using MessagePack;

namespace Ink_Canvas.UInk
{
    internal class UInkFieldException : Exception { }
    internal sealed class UInkDuplicateKey : UInkFieldException { }
    internal sealed class UInkBudgetException : Exception { }

    internal static class UInkNumeric
    {
        // TYPE-5/6：保留整数原型直到比较完成，不能先转 double（2^53+1 会丢位）。
        private static bool Signed(byte code) => code >= 0xe0 || (code >= 0xd0 && code <= 0xd3);
        private const double U64End = 18446744073709551616d;
        private const double I64End = 9223372036854775808d;

        internal static ulong Unsigned(ref MessagePackReader r, ulong max = ulong.MaxValue)
        {
            ulong value;
            if (r.NextMessagePackType == MessagePackType.Integer)
            {
                if (Signed(r.NextCode))
                {
                    long i = r.ReadInt64();
                    if (i < 0) throw new UInkFieldException();
                    value = (ulong)i;
                }
                else value = r.ReadUInt64();
            }
            else
            {
                double d = Floating(ref r);
                if (d < 0 || d >= U64End || Math.Truncate(d) != d) throw new UInkFieldException();
                value = (ulong)d;
            }
            return value <= max ? value : throw new UInkFieldException();
        }

        internal static int Int32(ref MessagePackReader r)
        {
            if (r.NextMessagePackType == MessagePackType.Integer && !Signed(r.NextCode))
                return (int)Unsigned(ref r, int.MaxValue);
            if (r.NextMessagePackType == MessagePackType.Integer)
            {
                long i = r.ReadInt64();
                return i >= int.MinValue && i <= int.MaxValue ? (int)i : throw new UInkFieldException();
            }
            double d = Floating(ref r);
            return d >= int.MinValue && d <= int.MaxValue && Math.Truncate(d) == d ?
                (int)d : throw new UInkFieldException();
        }

        private static double Floating(ref MessagePackReader r)
        {
            if (r.NextMessagePackType != MessagePackType.Float) throw new UInkFieldException();
            double d = r.ReadDouble();
            return double.IsFinite(d) ? d : throw new UInkFieldException();
        }

        internal static double Double(ref MessagePackReader r)
        {
            if (r.NextMessagePackType != MessagePackType.Integer) return Floating(ref r);
            if (Signed(r.NextCode))
            {
                long i = r.ReadInt64();
                double d = i;
                return d < I64End && (long)d == i ? d : throw new UInkFieldException();
            }
            ulong u = r.ReadUInt64();
            double v = u;
            return v < U64End && (ulong)v == u ? v : throw new UInkFieldException();
        }

        internal static float Single(ref MessagePackReader r)
        {
            if (r.NextCode == 0xca)
            {
                float f = r.ReadSingle();
                return float.IsFinite(f) ? f : throw new UInkFieldException();
            }
            double d = Double(ref r);
            return (double)(float)d == d ? (float)d : throw new UInkFieldException();
        }
    }
}
