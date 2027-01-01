using SharpGen.Runtime;
using System;
using System.Globalization;
using Vortice.DXGI;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// HUD 用的进程显存摘要。Windows 10+ 通过 DXGI 1.4 查询当前进程的本地/共享内存
    /// 占用与预算；Windows 7 或旧驱动不支持 IDXGIAdapter3 时只显示适配器总显存。
    /// </summary>
    internal static class GpuMemoryDiagnostics
    {
        private const double BytesPerMb = 1024.0 * 1024.0;

        internal static string Describe(IDXGIAdapter preferredAdapter = null)
        {
            try
            {
                if (preferredAdapter != null)
                    return DescribeAdapter(preferredAdapter);

                using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                if (factory == null)
                    return "不可用 · 无法创建 DXGI Factory";

                IDXGIAdapter bestAdapter = null;
                ulong bestScore = 0;
                string bestName = null;

                for (uint index = 0; ; index++)
                {
                    Result result = factory.EnumAdapters1(index, out IDXGIAdapter1 candidate);
                    if (result.Failure)
                        break;

                    AdapterDescription description = candidate.Description;
                    bool software =
                        (candidate.Description1.Flags & AdapterFlags.Software) != 0;
                    ulong dedicatedBytes = (ulong)description.DedicatedVideoMemory;
                    ulong score = software
                        ? 0
                        : Math.Max(1UL, dedicatedBytes);

                    if (bestAdapter == null || score > bestScore)
                    {
                        bestAdapter?.Dispose();
                        bestAdapter = candidate;
                        bestScore = score;
                        bestName = description.Description?.Trim();
                    }
                    else
                    {
                        candidate.Dispose();
                    }
                }

                if (bestAdapter == null)
                    return "不可用 · 未发现 DXGI 适配器";

                using (bestAdapter)
                    return DescribeAdapter(bestAdapter, bestName);
            }
            catch (Exception ex)
            {
                return "不可用 · " + ex.Message;
            }
        }

        private static string DescribeAdapter(
            IDXGIAdapter adapter,
            string knownName = null)
        {
            AdapterDescription description = adapter.Description;
            string name = !string.IsNullOrWhiteSpace(knownName)
                ? knownName
                : description.Description?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                name = "未知 GPU";

            try
            {
                using IDXGIAdapter3 adapter3 = adapter.QueryInterface<IDXGIAdapter3>();
                QueryVideoMemoryInfo local = adapter3.QueryVideoMemoryInfo(
                    0,
                    MemorySegmentGroup.Local);
                QueryVideoMemoryInfo nonLocal = adapter3.QueryVideoMemoryInfo(
                    0,
                    MemorySegmentGroup.NonLocal);

                return string.Format(
                    CultureInfo.InvariantCulture,
                    "进程 {0:F0}/{1:F0}MB · 共享 {2:F0}/{3:F0}MB · {4}",
                    ToMegabytes(local.CurrentUsage),
                    ToMegabytes(local.Budget),
                    ToMegabytes(nonLocal.CurrentUsage),
                    ToMegabytes(nonLocal.Budget),
                    name);
            }
            catch
            {
                ulong dedicatedBytes = (ulong)description.DedicatedVideoMemory;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "专用 {0:F0}MB · 动态占用需 DXGI 1.4 · {1}",
                    ToMegabytes(dedicatedBytes),
                    name);
            }
        }

        private static double ToMegabytes(ulong bytes) =>
            bytes / BytesPerMb;
    }
}
