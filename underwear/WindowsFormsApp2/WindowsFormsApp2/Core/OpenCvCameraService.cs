using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 基于 OpenCvSharp4 的本地摄像头实现。
    ///
    /// 设计要点：
    ///  - 每次开启摄像头生成一个 Session，采集线程只认自己的 Session，
    ///    避免「关闭后立刻打开」时新旧两个采集线程互相干扰；
    ///  - 关闭时保证释放原生句柄：采集线程没能在限定时间内退出，就交给后台线程等它退出后再释放，
    ///    绝不因为 Join 超时就把设备永久占住；
    ///  - 打开设备时按 DSHOW → MSMF → ANY 依次尝试，并做短暂重试，
    ///    应对「设备刚被释放、驱动还没准备好」的瞬时失败。
    /// </summary>
    public sealed class OpenCvCameraService : ICameraService
    {
        private readonly object _sync = new object();

        private Session _session;
        private Bitmap _latestFrame;
        private bool _disposed;

        /// <summary>一次采集会话。</summary>
        private sealed class Session
        {
            public VideoCapture Capture;
            public volatile bool Running = true;
            public Thread Worker;
        }

        public bool IsRunning
        {
            get
            {
                Session session = _session;
                return session != null && session.Running;
            }
        }

        public bool HasFrame
        {
            get
            {
                lock (_sync)
                {
                    return _latestFrame != null;
                }
            }
        }

        public event EventHandler<FrameEventArgs> FrameReady;

        // ==================== 设备枚举 ====================

        public string[] EnumerateDevices()
        {
            List<string> names = TryGetNamesFromWmi();
            if (names.Count > 0)
                return names.ToArray();

            // WMI 拿不到时，退化为逐个索引探测（最多 4 个）
            var probed = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    using (var probe = new VideoCapture(i, VideoCaptureAPIs.DSHOW))
                    {
                        if (probe.IsOpened())
                            probed.Add("摄像头 " + i);
                    }
                }
                catch
                {
                    // 探测失败继续下一个索引
                }
            }
            return probed.ToArray();
        }

        /// <summary>通过 WMI 读取设备友好名称，顺序通常与 OpenCV 设备索引一致。</summary>
        private static List<string> TryGetNamesFromWmi()
        {
            var list = new List<string>();
            try
            {
                const string query =
                    "SELECT Name FROM Win32_PnPEntity WHERE PNPClass = 'Camera' OR PNPClass = 'Image'";
                using (var searcher = new ManagementObjectSearcher(query))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementBaseObject item in results)
                    {
                        using (item)
                        {
                            string name = item["Name"] as string;
                            if (!string.IsNullOrWhiteSpace(name))
                                list.Add(name.Trim());
                        }
                    }
                }
            }
            catch
            {
                // 部分系统禁用了 WMI 或权限不足，直接走探测分支
            }
            return list;
        }

        // ==================== 启停 ====================

        public void Start(int deviceIndex)
        {
            if (_disposed) throw new ObjectDisposedException("OpenCvCameraService");
            if (IsRunning) throw new InvalidOperationException("摄像头已经在运行中。");
            if (deviceIndex < 0) throw new ArgumentOutOfRangeException("deviceIndex");

            // 清理上一次会话的残留（可能还在后台收尾）
            Stop();

            Exception lastError;
            VideoCapture capture = TryOpenWithRetry(deviceIndex, out lastError);
            if (capture == null)
            {
                throw new InvalidOperationException(
                    "无法打开摄像头（设备索引 " + deviceIndex + "）。\n" +
                    "1. 确认摄像头没有被其他程序占用（微信、钉钉、Teams、浏览器等），也检查是否已有一个本程序实例在运行；\n" +
                    "2. 系统设置 → 隐私 → 相机，允许桌面应用访问；\n" +
                    "3. 在下拉框里换一个设备再试；\n" +
                    "4. 必须 64 位运行，当前进程：" + (IntPtr.Size * 8) + " 位（项目已设 Prefer32Bit=false）。" +
                    (lastError == null ? "" : "\n\n底层错误：" + lastError.Message));
            }

            // 注意：这里不要强制设置分辨率。
            // 实测这颗 USB 摄像头在 1280x720 下驱动经常卡死（5 次里 3 次读不到帧，首帧要 3 秒以上），
            // 用设备默认分辨率（640x480）则稳定 5/5、首帧约 1 秒。

            var session = new Session { Capture = capture };
            session.Worker = new Thread(() => CaptureLoop(session));
            session.Worker.IsBackground = true;
            session.Worker.Name = "OpenCvCameraLoop";

            _session = session;
            session.Worker.Start();
        }

        /// <summary>按后端依次尝试，并做有限次重试。</summary>
        private static VideoCapture TryOpenWithRetry(int deviceIndex, out Exception lastError)
        {
            VideoCaptureAPIs[] backends =
            {
                VideoCaptureAPIs.DSHOW,
                VideoCaptureAPIs.MSMF,
                VideoCaptureAPIs.ANY
            };

            lastError = null;

            // 第一次失败往往是上一次占用的驱动还没完全释放，短暂等待后重试即可
            for (int attempt = 0; attempt < 3; attempt++)
            {
                foreach (VideoCaptureAPIs backend in backends)
                {
                    try
                    {
                        var candidate = new VideoCapture(deviceIndex, backend);
                        if (candidate.IsOpened())
                            return candidate;
                        candidate.Dispose();
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                    }
                }

                if (attempt < 2)
                    Thread.Sleep(250);
            }

            return null;
        }

        public void Stop()
        {
            Session session = _session;
            _session = null;

            if (session != null)
            {
                session.Running = false;

                bool joined = false;
                try
                {
                    // 正常情况下采集线程一轮 Read 就会退出
                    joined = session.Worker.Join(1500);
                }
                catch
                {
                }

                if (joined)
                {
                    ReleaseSession(session);
                }
                else
                {
                    // 采集线程卡在 Read 上：等它自己退出后再释放，不能拖住界面，也不能漏放设备
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { session.Worker.Join(); } catch { }
                        ReleaseSession(session);
                    });
                }
            }

            ClearLatestFrame();
        }

        private static void ReleaseSession(Session session)
        {
            if (session == null || session.Capture == null) return;
            try { session.Capture.Release(); } catch { }
            try { session.Capture.Dispose(); } catch { }
        }

        private void ClearLatestFrame()
        {
            lock (_sync)
            {
                if (_latestFrame != null)
                {
                    _latestFrame.Dispose();
                    _latestFrame = null;
                }
            }
        }

        // ==================== 采集循环 ====================

        private void CaptureLoop(Session session)
        {
            using (var mat = new Mat())
            {
                while (session.Running && !_disposed)
                {
                    bool ok;
                    try
                    {
                        ok = session.Capture.Read(mat) && !mat.Empty();
                    }
                    catch
                    {
                        break;
                    }

                    if (!ok)
                    {
                        Thread.Sleep(20);
                        continue;
                    }

                    Bitmap frame;
                    try
                    {
                        frame = MatToBitmap(mat);
                    }
                    catch
                    {
                        Thread.Sleep(20);
                        continue;
                    }

                    // 更新最新帧缓存（供抓拍使用）
                    lock (_sync)
                    {
                        if (_latestFrame != null)
                            _latestFrame.Dispose();
                        _latestFrame = frame;
                    }

                    // 推送给界面（克隆一份，避免界面释放后影响缓存）
                    EventHandler<FrameEventArgs> handler = FrameReady;
                    if (handler != null)
                    {
                        Bitmap forUi;
                        try
                        {
                            forUi = (Bitmap)frame.Clone();
                        }
                        catch
                        {
                            continue;
                        }

                        try
                        {
                            handler(this, new FrameEventArgs(forUi));
                        }
                        catch
                        {
                            forUi.Dispose();
                        }
                    }
                }
            }
        }

        public Bitmap CaptureFrame()
        {
            lock (_sync)
            {
                if (_latestFrame == null)
                    throw new InvalidOperationException("还没有收到画面，请稍候再试。");
                return (Bitmap)_latestFrame.Clone();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }

        // ==================== Mat -> Bitmap ====================

        /// <summary>
        /// 把 OpenCV 的 Mat 转成 GDI+ Bitmap（避免引入 OpenCvSharp4.Extensions 及其额外依赖）。
        /// </summary>
        internal static Bitmap MatToBitmap(Mat mat)
        {
            if (mat == null || mat.Empty())
                throw new ArgumentException("图像为空。", "mat");

            Mat converted = null;
            Mat source = mat;
            try
            {
                if (mat.Channels() == 4)
                {
                    converted = new Mat();
                    Cv2.CvtColor(mat, converted, ColorConversionCodes.BGRA2BGR);
                    source = converted;
                }
                else if (mat.Channels() == 1)
                {
                    converted = new Mat();
                    Cv2.CvtColor(mat, converted, ColorConversionCodes.GRAY2BGR);
                    source = converted;
                }

                int width = source.Width;
                int height = source.Height;
                int rowBytes = width * 3;

                var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                BitmapData data = bitmap.LockBits(
                    new Rectangle(0, 0, width, height),
                    ImageLockMode.WriteOnly,
                    PixelFormat.Format24bppRgb);
                try
                {
                    if (source.IsContinuous() && data.Stride == rowBytes)
                    {
                        var buffer = new byte[rowBytes * height];
                        Marshal.Copy(source.Data, buffer, 0, buffer.Length);
                        Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
                    }
                    else
                    {
                        var row = new byte[rowBytes];
                        int step = (int)source.Step();
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(source.Data + y * step, row, 0, rowBytes);
                            Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
                        }
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                return bitmap;
            }
            finally
            {
                if (converted != null)
                    converted.Dispose();
            }
        }
    }
}
