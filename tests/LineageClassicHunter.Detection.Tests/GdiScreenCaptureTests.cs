using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LineageClassicHunter.Abstractions.Geometry;
using LineageClassicHunter.Detection.Capture;

namespace LineageClassicHunter.Detection.Tests;

/// <summary>
/// Real capture: puts a solid-colour, topmost window on screen and reads its pixels back through GDI.
/// </summary>
public sealed partial class GdiScreenCaptureTests
{
    [Fact]
    public void Capture_ReadsTheRealScreenPixelsOfAWindow()
    {
        RunOnStaThread(() =>
        {
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                ShowActivated = false,
                Width = 200,
                Height = 150,
                Left = 120,
                Top = 120,
                Background = new SolidColorBrush(Color.FromRgb(200, 40, 90)), // BGR in OpenCV: (90, 40, 200)
            };
            window.Show();
            try
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Thread.Sleep(300); // Let the compositor present the frame.

                Assert.True(GetWindowRect(new WindowInteropHelper(window).Handle, out var rect));
                var area = new ScreenRectangle(rect.Left + 20, rect.Top + 20, 40, 30);

                using var frame = new GdiScreenCapture().Capture(area);

                Assert.NotNull(frame);
                Assert.Equal((30, 40, 3), (frame.Rows, frame.Cols, frame.Channels()));
                var pixel = frame.At<OpenCvSharp.Vec3b>(15, 20);
                Assert.InRange(pixel.Item0, 80, 100);  // B
                Assert.InRange(pixel.Item1, 30, 50);   // G
                Assert.InRange(pixel.Item2, 190, 210); // R
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Capture_EmptyArea_ReturnsNull()
    {
        Assert.Null(new GdiScreenCapture().Capture(new ScreenRectangle(0, 0, 0, 10)));
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out Rect rect);
}
