using System;
using System.Drawing;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 摄像头服务抽象。界面层只依赖这个接口，方便替换底层实现或做单元测试。
    /// </summary>
    public interface ICameraService : IDisposable
    {
        /// <summary>是否正在预览。</summary>
        bool IsRunning { get; }

        /// <summary>是否已经收到过至少一帧画面。</summary>
        bool HasFrame { get; }

        /// <summary>枚举本机可用摄像头，返回的设备名按索引顺序对应 Start 的设备号。</summary>
        string[] EnumerateDevices();

        /// <summary>打开指定索引的摄像头并开始预览。</summary>
        void Start(int deviceIndex);

        /// <summary>停止预览并释放摄像头。</summary>
        void Stop();

        /// <summary>预览帧事件（在后台线程触发，界面层需自行 Invoke）。</summary>
        event EventHandler<FrameEventArgs> FrameReady;

        /// <summary>抓取当前一帧的独立副本，调用方负责 Dispose。</summary>
        Bitmap CaptureFrame();
    }

    /// <summary>预览帧事件参数。</summary>
    public class FrameEventArgs : EventArgs
    {
        /// <summary>当前帧，事件接收方负责 Dispose。</summary>
        public Bitmap Frame { get; private set; }

        public FrameEventArgs(Bitmap frame)
        {
            Frame = frame;
        }
    }
}
