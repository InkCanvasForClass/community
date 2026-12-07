using System;
using System.Reflection;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 反射调用 WPF 内部笔迹几何算法（<c>StrokeNodeIterator</c> + <c>StrokeRenderer.CalcGeometryAndBounds</c>）。
    /// 墨水线程用它算「湿墨」几何，和 InkPresenter 提交后绘制笔迹用的是同一套算法，
    /// 不再用直线段 + 固定粗细近似，实时观感与定稿一致；EasiNote 的动态渲染线程也是这么做的。
    /// 内部 API 不存在时 <see cref="IsAvailable"/> 为 false，调用方回退到直线段绘制。
    /// </summary>
    internal static class InkStrokeGeometry
    {
        private static readonly MethodInfo GetIteratorMethod;
        private static readonly MethodInfo CalcGeometryAndBoundsMethod;

        static InkStrokeGeometry()
        {
            try
            {
                // 两个类型都在 PresentationCore 里，和 Visual 同一程序集。
                var core = typeof(Visual).Assembly;
                var iteratorType = core.GetType("MS.Internal.Ink.StrokeNodeIterator");
                var rendererType = core.GetType("MS.Internal.Ink.StrokeRenderer");
                if (iteratorType != null && rendererType != null)
                {
                    GetIteratorMethod = iteratorType.GetMethod(
                        "GetIterator",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                        null,
                        new[] { typeof(StylusPointCollection), typeof(DrawingAttributes) },
                        null);
                    CalcGeometryAndBoundsMethod = rendererType.GetMethod(
                        "CalcGeometryAndBounds",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InkStrokeGeometry] 反射初始化失败: " + ex);
            }

            IsAvailable = GetIteratorMethod != null && CalcGeometryAndBoundsMethod != null;
        }

        /// <summary>内部算法是否可用；false 时墨水线程回退到直线段近似。</summary>
        internal static bool IsAvailable { get; }

        /// <summary>
        /// 用给定点集与笔属性算出笔迹轮廓几何。必须在持有这些 WPF 对象的线程上调用。
        /// </summary>
        internal static Geometry BuildGeometry(StylusPointCollection points, DrawingAttributes attributes)
        {
            if (!IsAvailable || points == null || points.Count == 0) return null;

            var iterator = GetIteratorMethod.Invoke(null, new object[] { points, attributes });
            if (iterator == null) return null;

            var args = new object[] { iterator, attributes, false, null, default(Rect) };
            CalcGeometryAndBoundsMethod.Invoke(null, args);
            return args[3] as Geometry;
        }
    }
}
