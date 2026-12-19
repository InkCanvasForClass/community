# Opt-in desktop regression. Do not use the mouse while the test window is running.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\x64\Debug\net10.0-windows10.0.19041.0\InkCanvas.WinRTInk.Tests.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'Build the WinRT Ink test project in Debug x64 before running this test.'
}
if (-not [Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

public static class WinRTInkRegressionInput
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, Frame, Flags;
        public IntPtr Source, Target;
        public Point Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, History;
        public int Data;
        public uint Keys;
        public ulong Performance;
        public uint ButtonChange;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TouchInfo
    {
        public PointerInfo Pointer;
        public uint Flags, Mask;
        public Rect Contact, ContactRaw;
        public uint Orientation, Pressure;
    }

    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] data, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InitializeTouchInjection(uint count, uint feedback);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InjectTouchInput(uint count, ref TouchInfo data);

    private static void CheckPoint(uint expectedProcess, Point point)
    {
        uint actual;
        if (GetWindowThreadProcessId(GetForegroundWindow(), out actual) == 0 || actual != expectedProcess)
            throw new InvalidOperationException("The test window must be in the foreground; no input sent.");
        if (GetWindowThreadProcessId(WindowFromPoint(point), out actual) == 0 || actual != expectedProcess)
            throw new InvalidOperationException("The point is not over the test process; no input sent.");
    }

    public static void Move(uint process, Point point)
    {
        CheckPoint(process, point);
        if (!SetCursorPos(point.X, point.Y)) throw new Win32Exception();
    }

    private static void MouseButton(bool down)
    {
        var input = new Input { Mouse = new MouseInput { Flags = down ? 2u : 4u } };
        if (SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Input))) != 1) throw new Win32Exception();
    }

    public static void Stroke(uint process, Point start)
    {
        Move(process, start);
        Thread.Sleep(40);
        CheckPoint(process, start);
        MouseButton(true);
        try
        {
            for (var i = 1; i <= 8; i++)
            {
                Thread.Sleep(26);
                Move(process, new Point(start.X + i * 12, start.Y + i * 3));
            }
        }
        finally { MouseButton(false); }
    }

    public static void StartTouch()
    {
        if (!InitializeTouchInjection(1, 3)) throw new Win32Exception();
    }

    public static void Tap(uint process, Point point)
    {
        CheckPoint(process, point);
        var touch = new TouchInfo
        {
            Pointer = new PointerInfo { Type = 2, Flags = 0x10006, Pixel = point }, // Down, in range, in contact.
            Mask = 7, Orientation = 90, Pressure = 512,
            Contact = new Rect { Left = point.X - 2, Top = point.Y - 2, Right = point.X + 2, Bottom = point.Y + 2 }
        };
        if (!InjectTouchInput(1, ref touch)) throw new Win32Exception();
        Thread.Sleep(85);
        touch.Pointer.Flags = 0x40000; // Up.
        if (!InjectTouchInput(1, ref touch)) throw new Win32Exception();
    }
}
'@

function Get-TestElement([string]$id) {
    $elementId = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
    $descendants = [System.Windows.Automation.TreeScope]::Descendants
    $condition = New-Object System.Windows.Automation.PropertyCondition $elementId, $id
    $result = $window.FindFirst($descendants, $condition)
    if ($null -eq $result -and $id -eq 'FloatingBarProbeButton') {
        $processId = [System.Windows.Automation.AutomationElement]::ProcessIdProperty
        $byProcess = New-Object System.Windows.Automation.PropertyCondition $processId, ([int]$process.Id)
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $children = [System.Windows.Automation.TreeScope]::Children
        foreach ($root in $desktop.FindAll($children, $byProcess)) {
            $result = $root.FindFirst($descendants, $condition)
            if ($null -ne $result) { break }
        }
    }
    if ($null -eq $result) { throw "Test control not found: $id" }
    return $result
}

function Get-Center($element) {
    $bounds = $element.Current.BoundingRectangle
    return New-Object WinRTInkRegressionInput+Point ([int]($bounds.Left + $bounds.Width / 2)), ([int]($bounds.Top + $bounds.Height / 2))
}

function Set-TestMode([int]$index) {
    $selector = Get-TestElement 'ModeSelector'
    $expand = $selector.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    try {
        $condition = New-Object System.Windows.Automation.PropertyCondition `
            ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::ListItem)
        $items = $selector.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($items.Count -le $index) { throw "Test mode at index $index was not found." }
        $items[$index].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } finally {
        $expand.Collapse()
    }
}

function Assert-Counters([string]$step, [int]$strokes, [int]$toolbarClicks, [int]$rightClicks = 0, [int]$leftClicks = 0) {
    $deadline = (Get-Date).AddSeconds(2)
    do {
        $text = (Get-TestElement 'CountsText').Current.Name
        $counts = @([regex]::Matches($text, '\d+') | ForEach-Object { [int]$_.Value })
        if ($counts.Count -eq 5 -and $counts[0] -eq $strokes -and $counts[1] -eq $rightClicks -and
            $counts[2] -eq $leftClicks -and $counts[4] -eq $toolbarClicks) {
            Write-Output "PASS ${step}: strokes=$strokes, toolbar clicks=$toolbarClicks, right=$rightClicks, left=$leftClicks, forward attempts=$($counts[3])"
            return
        }
        Start-Sleep -Milliseconds 75
    } while ((Get-Date) -lt $deadline)
    throw "FAIL ${step}: expected strokes=$strokes, toolbar clicks=$toolbarClicks, right=$rightClicks, left=$leftClicks; got $text"
}

[void][WinRTInkRegressionInput]::SetThreadDpiAwarenessContext([IntPtr](-4))
if ([WinRTInkRegressionInput]::GetAsyncKeyState(1) -lt 0) { throw 'Release the left mouse button before running the test.' }
$originalCursor = New-Object WinRTInkRegressionInput+Point
[void][WinRTInkRegressionInput]::GetCursorPos([ref]$originalCursor)
$launch = New-Object Diagnostics.ProcessStartInfo $exe
$launch.UseShellExecute = $false
$launch.CreateNoWindow = $true
$process = [Diagnostics.Process]::Start($launch)
$hwnd = [IntPtr]::Zero
try {
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 120
        $process.Refresh()
        if ($process.HasExited) { throw "The test program exited with code $($process.ExitCode)." }
        $hwnd = $process.MainWindowHandle
    } while ($hwnd -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline)
    if ($hwnd -eq [IntPtr]::Zero) { throw 'The test window did not appear.' }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    if ([WinRTInkRegressionInput]::GetForegroundWindow() -ne $hwnd) {
        [void][WinRTInkRegressionInput]::SetForegroundWindow($hwnd)
        try { $window.SetFocus() } catch { }
    }
    Start-Sleep -Milliseconds 450
    $left = Get-TestElement 'CanvasProbeButton'
    $right = Get-TestElement 'ChromeProbeButton'
    $leftProbe = Get-Center $left
    $rightProbe = Get-Center $right
    $toolbar = Get-Center (Get-TestElement 'FloatingBarProbeButton')
    $leftBounds = $left.Current.BoundingRectangle
    $rightBounds = $right.Current.BoundingRectangle
    $start = New-Object WinRTInkRegressionInput+Point ([int]($leftBounds.Left + 24)), ([int]([Math]::Max($leftBounds.Bottom, $rightBounds.Bottom) + 22))

    [WinRTInkRegressionInput]::StartTouch()
    [WinRTInkRegressionInput]::Move($process.Id, (Get-Center (Get-TestElement 'ModeSelector')))
    [WinRTInkRegressionInput]::Move($process.Id, $start)
    Start-Sleep -Milliseconds 120
    [WinRTInkRegressionInput]::Tap($process.Id, $toolbar)
    Assert-Counters 'Touch after mouse enters canvas' 0 1

    [WinRTInkRegressionInput]::Stroke($process.Id, $start)
    Assert-Counters 'Mouse stroke' 1 1
    [WinRTInkRegressionInput]::Tap($process.Id, $toolbar)
    Assert-Counters 'Touch after mouse stroke' 1 2

    $start.Y += 34
    [WinRTInkRegressionInput]::Stroke($process.Id, $start)
    Assert-Counters 'Mouse stroke after touching toolbar' 2 2

    [WinRTInkRegressionInput]::Tap($process.Id, $rightProbe)
    Assert-Counters 'Touch chrome while the ink overlay is visible' 2 2 1

    Set-TestMode 1
    [WinRTInkRegressionInput]::Tap($process.Id, $leftProbe)
    [WinRTInkRegressionInput]::Tap($process.Id, $rightProbe)
    Assert-Counters 'Full passthrough with overlay visible' 2 2 2 1

    Set-TestMode 2
    [WinRTInkRegressionInput]::Tap($process.Id, $leftProbe)
    [WinRTInkRegressionInput]::Tap($process.Id, $rightProbe)
    Assert-Counters 'Passthrough with overlay hidden' 2 2 3 2
} finally {
    if ($hwnd -ne [IntPtr]::Zero -and [WinRTInkRegressionInput]::GetForegroundWindow() -eq $hwnd) {
        [void][WinRTInkRegressionInput]::SetCursorPos($originalCursor.X, $originalCursor.Y)
    }
    if (-not $process.HasExited) {
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(3500)) { $process.Kill(); $process.WaitForExit() }
    }
    $process.Dispose()
}
