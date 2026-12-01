namespace Ink_Canvas.Ink.WinRT;

// Coordinate tests exercise message delivery against their own test HWND.
internal sealed class WetInkOverlayWindow
{
    public System.IntPtr FindUnderlyingWindow(int x, int y) => throw new System.NotSupportedException();
    public System.IntPtr OverlayHandle => throw new System.NotSupportedException();
    public System.Windows.Threading.Dispatcher UiDispatcher => throw new System.NotSupportedException();
}
