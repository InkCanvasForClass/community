using System;
using Ink_Canvas.Ink.Gpu;

namespace InkCanvas.Calibration.Tests
{
    /// <summary>
    /// 覆盖已知兼容性风险适配器判定。命中时主程序会强制 WriteableBitmap 呈现，
    /// 并在更新交接时给新进程注入保守呈现环境变量。
    /// </summary>
    internal static class GpuAdapterCompatibilityTests
    {
        public static void RunAll()
        {
            // 本问题机型：风华创智 风华二号，DXGI 适配器名为英文 Fantasy II。
            CheckProblematic("Fantasy II", 0, "风华二号应命中风险名单");
            CheckProblematic("fantasy ii", 0, "适配器名匹配必须忽略大小写");
            CheckProblematic("Fantasy II Graphics Adapter", 0, "适配器名允许前缀/后缀");

            CheckProblematic("Zhaoxin ZX Graphics", 0x1D17, "兆芯按厂商 ID 命中");
            CheckProblematic("Jingjia Micro JM7201", 0x0731, "景嘉微按厂商 ID 命中");
            CheckProblematic("Glenfly Arise", 0, "格兰菲按名称命中");
            CheckProblematic("Moore Threads MTT S80", 0, "摩尔线程按名称命中");
            CheckProblematic("Innosilicon Fantasy", 0, "芯动按名称命中");
            CheckProblematic("Microsoft Basic Render Driver", 0, "软件渲染兜底适配器按名称命中");
            CheckProblematic("Unknown Graphics Adapter", 0x1D17, "未知名称但命中厂商 ID 时应保守呈现");

            CheckSafe("NVIDIA GeForce RTX 3060", 0x10DE, "NVIDIA 独立显卡不应降级");
            CheckSafe("Intel(R) UHD Graphics 620", 0x8086, "Intel 核显不应降级");
            CheckSafe("AMD Radeon Graphics", 0x1002, "AMD 显卡不应降级");
            CheckSafe(null, 0, "适配器名为空时应视为安全");
            CheckSafe("", 0, "适配器名为空串时应视为安全");
            CheckSafe("   ", 0, "适配器名全空白时应视为安全");

            Console.WriteLine("  [PASS] GpuAdapterCompatibilityTests");
        }

        private static void CheckProblematic(string adapterName, uint vendorId, string message)
        {
            Check(GpuInkD3D11Engine.IsKnownProblematicAdapter(adapterName, vendorId),
                $"{message} (name={adapterName ?? "null"}, vendor=0x{vendorId:X4})");
        }

        private static void CheckSafe(string adapterName, uint vendorId, string message)
        {
            Check(!GpuInkD3D11Engine.IsKnownProblematicAdapter(adapterName, vendorId),
                $"{message} (name={adapterName ?? "null"}, vendor=0x{vendorId:X4})");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
