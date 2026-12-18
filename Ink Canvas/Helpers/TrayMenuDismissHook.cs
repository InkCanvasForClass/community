using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 无焦点 / 置顶场景下的低级鼠标钩子：点击给定命中区域以外的任意位置时回调，
    /// 用于收起托盘菜单、快捷面板等"点外面就该消失"的元素。
    /// <para>
    /// WPF 的 ContextMenu / 分层窗口靠鼠标捕获感知"点到了外面"，但本应用常处于无焦点 / 置顶模式，
    /// 弹窗拿不到捕获，点桌面或别的程序不会消失（只有点回自己的窗口才行）。
    /// 低级鼠标钩子是全局的，不依赖谁在前台，因此能可靠地识别外部点击（含任务栏、托盘、其它显示器）。
    /// </para>
    /// <para>
    /// 钩子回调运行在安装它的线程（UI 线程）上，回调里只做派发，不直接操作 UI 状态；
    /// 也不会吞掉点击（始终 CallNextHookEx）。
    /// </para>
    /// </summary>
    internal sealed class TrayMenuDismissHook : IDisposable
    {
        private const int WH_MOUSE_LL = 14;

        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;

        // 安装瞬间仍在路上的那一下点击（打开菜单的托盘点击）不应立刻把菜单关掉
        private const int SuppressWindowMs = 250;

        private readonly Dispatcher _dispatcher;
        private readonly Action _onOutsideMouseDown;
        private readonly Func<IReadOnlyList<Rect>> _hitAreasProvider;
        private readonly LowLevelMouseProc _hookProc;

        private IntPtr _hookHandle = IntPtr.Zero;
        private Rect _menuScreenRect = Rect.Empty;
        private int _suppressUntilTick;
        private bool _isDisposed;

        internal TrayMenuDismissHook(Dispatcher dispatcher, Action onOutsideMouseDown)
            : this(dispatcher, onOutsideMouseDown, null)
        {
        }

        /// <param name="hitAreasProvider">
        /// 动态命中区域（屏幕物理像素），每次鼠标按下实时求值，窗口移动/缩放后无需手工刷新。
        /// 返回 null 或空集合表示矩形未知，此时不做外部判定；传 null 则退回
        /// <see cref="UpdateMenuRect"/> 设置的单一矩形（托盘菜单用法）。
        /// </param>
        internal TrayMenuDismissHook(Dispatcher dispatcher, Action onOutsideMouseDown,
            Func<IReadOnlyList<Rect>> hitAreasProvider)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _onOutsideMouseDown = onOutsideMouseDown ?? throw new ArgumentNullException(nameof(onOutsideMouseDown));
            _hitAreasProvider = hitAreasProvider;
            _hookProc = HookCallback;
        }

        internal bool IsInstalled => _hookHandle != IntPtr.Zero;

        /// <summary>更新菜单在屏幕上的矩形（物理像素）。传 Rect.Empty 时视为不可用，不做外部判定。</summary>
        internal void UpdateMenuRect(Rect screenRect)
        {
            _menuScreenRect = screenRect;
        }

        internal bool Install()
        {
            if (_isDisposed || IsInstalled) return IsInstalled;

            IntPtr moduleHandle = GetModuleHandle(null);
            _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, moduleHandle, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                LogHelper.WriteLogToFile(
                    $"安装托盘菜单鼠标钩子失败: {new Win32Exception(error).Message} ({error})",
                    LogHelper.LogType.Warning);
                return false;
            }

            _suppressUntilTick = Environment.TickCount + SuppressWindowMs;
            return true;
        }

        internal void Uninstall()
        {
            if (!IsInstalled) return;

            IntPtr handle = _hookHandle;
            _hookHandle = IntPtr.Zero;
            _menuScreenRect = Rect.Empty;

            if (!UnhookWindowsHookEx(handle))
            {
                int error = Marshal.GetLastWin32Error();
                LogHelper.WriteLogToFile(
                    $"卸载托盘菜单鼠标钩子失败: {new Win32Exception(error).Message} ({error})",
                    LogHelper.LogType.Warning);
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            Uninstall();
            _isDisposed = true;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int message = wParam.ToInt32();
                if ((message == WM_LBUTTONDOWN || message == WM_RBUTTONDOWN || message == WM_MBUTTONDOWN) &&
                    unchecked(Environment.TickCount - _suppressUntilTick) >= 0)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (IsOutsideHitAreas(info.pt.X, info.pt.Y))
                    {
                        _dispatcher.BeginInvoke(_onOutsideMouseDown, DispatcherPriority.Input);
                    }
                }
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        /// <summary>
        /// 命中区域未知时返回 false（不做外部判定）——误判会让菜单/面板没法点。
        /// 点在任一区域内（含菜单项、面板及把手）也不算外部。
        /// </summary>
        private bool IsOutsideHitAreas(int x, int y)
        {
            if (_hitAreasProvider != null)
            {
                var rects = _hitAreasProvider();
                if (rects == null || rects.Count == 0) return false;

                foreach (var rect in rects)
                {
                    if (!rect.IsEmpty && rect.Contains(x, y)) return false;
                }

                return true;
            }

            if (_menuScreenRect == Rect.Empty || _menuScreenRect.IsEmpty) return false;
            return !_menuScreenRect.Contains(x, y);
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook,
            LowLevelMouseProc lpfn,
            IntPtr hMod,
            uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}
