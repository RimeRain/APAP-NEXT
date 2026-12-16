using System.Runtime.InteropServices.WindowsRuntime;
using APAPNext.Core.Vision;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace APAPNext.Windows.Capture;

public sealed class WgcCapture(GameWindow game, FrameSlot slot)
{
    private long count;
    public long Count => Interlocked.Read(ref count);

    public async Task RunAsync(CancellationToken token)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("当前系统不支持 WGC");
        using var device = GraphicsInterop.Device();
        var item = GraphicsInterop.Item(game.Handle);
        var size = item.Size;
        const DirectXPixelFormat format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, format, 2, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        var ready = new SemaphoreSlim(0, 1);
        void Arrived(Direct3D11CaptureFramePool sender, object args)
        {
            lock (ready) { if (ready.CurrentCount == 0) ready.Release(); }
        }
        pool.FrameArrived += Arrived;
        try
        {
            session.StartCapture();
            while (game.Alive)
            {
                token.ThrowIfCancellationRequested();
                if (!await ready.WaitAsync(250, token)) continue;
                using var frame = pool.TryGetNextFrame();
                if (frame == null || game.Minimized) continue;
                var next = frame.ContentSize;
                if (next.Width <= 0 || next.Height <= 0) continue;
                if (next.Width != size.Width || next.Height != size.Height)
                {
                    size = next;
                    slot.Clear();
                    frame.Dispose();
                    pool.Recreate(device, format, 2, size);
                    continue;
                }
                var area = game.Geometry().Area;
                if (area.Left + area.Width > size.Width || area.Top + area.Height > size.Height) continue;
                using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                var bytes = GC.AllocateUninitializedArray<byte>(checked(size.Width * size.Height * 4));
                bitmap.CopyToBuffer(bytes.AsBuffer());
                var stride = size.Width * 4;
                slot.Publish(new FrameSnapshot(bytes, stride, ContentArea.Detect(bytes, stride, area)));
                Interlocked.Increment(ref count);
            }
            throw new InvalidOperationException("目标窗口已关闭");
        }
        finally
        {
            pool.FrameArrived -= Arrived;
            slot.Clear();
        }
    }
}
