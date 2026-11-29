using System;

namespace Ink_Canvas.Ink.Native
{
    // net10 分支目前还没有整套原生墨迹子系统（NativeInkModels 等只在 net6 上），
    // 但同步过来的 InkTailPredictor 需要这两个点结构。先按 net6 的定义原样引入，
    // 等原生墨迹整体迁移到 net10 时再合并回 NativeInkModels.cs。

    internal readonly struct RealInkPoint
    {
        public RealInkPoint(double x, double y, float pressure, long timestampMicroseconds)
        {
            X = x;
            Y = y;
            Pressure = pressure;
            TimestampMicroseconds = timestampMicroseconds;
        }

        public double X { get; }
        public double Y { get; }
        public float Pressure { get; }
        public long TimestampMicroseconds { get; }
    }

    internal readonly struct PredictedInkPoint
    {
        public PredictedInkPoint(double x, double y, float pressure, long timestampMicroseconds)
        {
            X = x;
            Y = y;
            Pressure = pressure;
            TimestampMicroseconds = timestampMicroseconds;
        }

        public double X { get; }
        public double Y { get; }
        public float Pressure { get; }
        public long TimestampMicroseconds { get; }
    }
}
