using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// Lucy V-TON 异步推流管线（Buffer Pipeline）。
    ///
    /// 线程模型：
    ///   采集线程  --SubmitFrame-->  「最新帧」槽位（只保留一帧）  --SemaphoreSlim-->  后台工作线程
    ///   后台工作线程：Bitmap → JPEG → HTTP 推给本地 Python 服务 → 收到合成帧 → 存入显示槽位
    ///   界面线程  --TakeDisplayFrame-->  取一帧显示图（内部做帧间交叉淡入）
    ///
    /// 关键设计：
    ///   1. 最新帧优先：界面/网络来不及处理时，旧帧直接丢弃，绝不排队积压（避免延迟越拖越大）。
    ///   2. 帧间平滑：模型帧率（10~15）低于摄像头帧率（30），显示时把「上一张合成帧 → 最新合成帧」
    ///      按时间做交叉淡入（Cross-fade），画面看起来是连续的，不会一秒跳几次。
    ///   3. 所有权明确：SubmitFrame 之后帧归管线所有；TakeDisplayFrame 返回的新位图由调用方释放。
    /// </summary>
    public sealed class VtonPipeline : IDisposable
    {
        /// <summary>交叉淡入时长：合成帧到达后的这段时间内，从上一帧渐变到本帧。</summary>
        private const double BlendSeconds = 0.08;

        private readonly VtonClient _client;
        private readonly string _sessionId;
        private readonly int _jpegQuality;

        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0, 1);
        private readonly object _queueLock = new object();
        private readonly object _renderLock = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Task _worker;

        private Bitmap _pending;        // 待发送的最新帧
        private Bitmap _renderCurr;     // 最新合成帧
        private Bitmap _renderPrev;     // 上一张合成帧（交叉淡入用）
        private long _renderCurrTicks;

        private int _frameId;
        private int _sent;
        private int _dropped;
        private int _latencyMs;
        private string _lastError;
        private int _disposed;

        public VtonPipeline(VtonClient client, string sessionId, int jpegQuality)
        {
            if (client == null) throw new ArgumentNullException("client");
            if (string.IsNullOrEmpty(sessionId)) throw new ArgumentException("sessionId 为空", "sessionId");

            _client = client;
            _sessionId = sessionId;
            _jpegQuality = jpegQuality <= 0 ? 80 : Math.Min(jpegQuality, 95);

            _worker = Task.Run(() => RunAsync());
        }

        public VtonPipeline(VtonClient client, string sessionId)
            : this(client, sessionId, 80)
        {
        }

        // ==================== 对外状态 ====================

        /// <summary>是否已经产出过至少一张合成帧（没有时界面应继续显示原始摄像头画面）。</summary>
        public bool HasOutput
        {
            get
            {
                lock (_renderLock) { return _renderCurr != null; }
            }
        }

        /// <summary>最近一次成功合成帧的时间（UTC Ticks），用于判断画面是否已过期。</summary>
        public long LastOutputTicks
        {
            get
            {
                lock (_renderLock) { return _renderCurrTicks; }
            }
        }

        /// <summary>
        /// 合成帧是否仍然新鲜：最后一次合成距今不超过 holdTicks。
        /// 网络丢包 / 推理临时卡住时用它触发「回退本地光流跟随」。
        /// </summary>
        public bool IsOutputFresh(long holdTicks)
        {
            lock (_renderLock)
            {
                if (_renderCurr == null) return false;
                return (DateTime.UtcNow.Ticks - _renderCurrTicks) <= holdTicks;
            }
        }

        /// <summary>已成功合成并显示的帧数。</summary>
        public int SentFrames { get { return Volatile.Read(ref _sent); } }

        /// <summary>被服务端丢弃（202 忙）的帧数。</summary>
        public int DroppedFrames { get { return Volatile.Read(ref _dropped); } }

        /// <summary>最近一次推理往返耗时（毫秒）。</summary>
        public int LatencyMs { get { return Volatile.Read(ref _latencyMs); } }

        /// <summary>最近一次错误（成功一次后自动清空），无错误时为 null。</summary>
        public string LastError { get { return Volatile.Read(ref _lastError); } }

        // ==================== 采集线程 → 管线 ====================

        /// <summary>
        /// 投递一帧（接管所有权，调用方不要再释放）。
        /// 只保留最新的一帧：来不及处理时旧帧立即释放，保证低延迟。
        /// </summary>
        public void SubmitFrame(Bitmap frame)
        {
            if (frame == null) return;

            if (Volatile.Read(ref _disposed) != 0)
            {
                try { frame.Dispose(); } catch { }
                return;
            }

            lock (_queueLock)
            {
                if (_pending != null)
                {
                    try { _pending.Dispose(); } catch { }
                }
                _pending = frame;
            }

            try
            {
                // 槽位里已经有信号就不用再发；上限 1 防止溢出
                if (_signal.CurrentCount == 0) _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // ==================== 界面线程 ← 管线 ====================

        /// <summary>
        /// 取一帧用于显示（返回新位图，调用方负责 Dispose）。
        /// 还没有合成结果时返回 null，界面应继续显示原始摄像头帧。
        /// 有上一张合成帧时按时间做交叉淡入，弥补模型帧率不足造成的卡顿感。
        /// </summary>
        public Bitmap TakeDisplayFrame()
        {
            lock (_renderLock)
            {
                if (_renderCurr == null) return null;

                double elapsed = (DateTime.UtcNow.Ticks - _renderCurrTicks) / (double)TimeSpan.TicksPerSecond;
                float t = (float)Math.Min(1.0, elapsed / BlendSeconds);

                if (_renderPrev == null || t >= 0.999f || _renderPrev.Size != _renderCurr.Size)
                    return (Bitmap)_renderCurr.Clone();

                var blended = new Bitmap(_renderCurr.Width, _renderCurr.Height, PixelFormat.Format24bppRgb);
                try
                {
                    using (var g = Graphics.FromImage(blended))
                    {
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;

                        // 先铺上一帧，再把本帧按 alpha=t 叠上去
                        g.DrawImageUnscaled(_renderPrev, 0, 0);

                        var matrix = new ColorMatrix();
                        matrix.Matrix33 = t;

                        using (var attributes = new ImageAttributes())
                        {
                            attributes.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(_renderCurr,
                                new Rectangle(0, 0, _renderCurr.Width, _renderCurr.Height),
                                0, 0, _renderCurr.Width, _renderCurr.Height,
                                GraphicsUnit.Pixel, attributes);
                        }
                    }
                    return blended;
                }
                catch
                {
                    try { blended.Dispose(); } catch { }
                    return (Bitmap)_renderCurr.Clone();
                }
            }
        }

        // ==================== 后台工作线程 ====================

        private async Task RunAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await _signal.WaitAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                Bitmap frame;
                lock (_queueLock)
                {
                    frame = _pending;
                    _pending = null;
                }
                if (frame == null) continue;

                byte[] jpeg;
                try
                {
                    jpeg = EncodeJpeg(frame, _jpegQuality);
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref _lastError, "JPEG 编码失败：" + ex.Message);
                    continue;
                }
                finally
                {
                    try { frame.Dispose(); } catch { }
                }

                int id = Interlocked.Increment(ref _frameId);
                long startTicks = Stopwatch.GetTimestamp();
                byte[] rendered;

                try
                {
                    rendered = await _client
                        .SendFrameAsync(_sessionId, id, jpeg, _cts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref _lastError, ex.Message);
                    continue;
                }

                Volatile.Write(ref _latencyMs, (int)((Stopwatch.GetTimestamp() - startTicks)
                    * 1000L / Stopwatch.Frequency));

                if (rendered == null)
                {
                    // 服务端忙 → 本帧丢弃，界面继续渐变显示上一张
                    Interlocked.Increment(ref _dropped);
                    continue;
                }

                Bitmap result = Decode(rendered);
                if (result == null)
                {
                    Volatile.Write(ref _lastError, "合成帧解码失败");
                    continue;
                }

                Volatile.Write(ref _lastError, null);
                Interlocked.Increment(ref _sent);
                PushRendered(result);
            }
        }

        /// <summary>把最新合成帧放入显示槽位，原来的「最新」降级为「上一张」供淡入使用。</summary>
        private void PushRendered(Bitmap frame)
        {
            lock (_renderLock)
            {
                if (_renderPrev != null)
                {
                    try { _renderPrev.Dispose(); } catch { }
                }

                _renderPrev = _renderCurr;
                _renderCurr = frame;
                _renderCurrTicks = DateTime.UtcNow.Ticks;
            }
        }

        // ==================== 停止 / 释放 ====================

        /// <summary>停止推流并等待工作线程退出（可重复调用）。</summary>
        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                await WaitWorkerAsync().ConfigureAwait(false);
                return;
            }

            try { _cts.Cancel(); } catch { }

            Bitmap pending;
            lock (_queueLock)
            {
                pending = _pending;
                _pending = null;
            }
            if (pending != null)
            {
                try { pending.Dispose(); } catch { }
            }

            await WaitWorkerAsync().ConfigureAwait(false);
            ClearRenderFrames();
        }

        private async Task WaitWorkerAsync()
        {
            try
            {
                Task worker = _worker;
                if (worker != null) await worker.ConfigureAwait(false);
            }
            catch
            {
                // 取消导致的异常属于正常退出
            }
        }

        private void ClearRenderFrames()
        {
            lock (_renderLock)
            {
                if (_renderPrev != null)
                {
                    try { _renderPrev.Dispose(); } catch { }
                    _renderPrev = null;
                }
                if (_renderCurr != null)
                {
                    try { _renderCurr.Dispose(); } catch { }
                    _renderCurr = null;
                }
            }
        }

        /// <summary>同步释放（窗体关闭时用）：取消后最多等 1 秒，不让关闭卡死。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { _cts.Cancel(); } catch { }

                try { _worker.Wait(1000); } catch { }

                Bitmap pending;
                lock (_queueLock)
                {
                    pending = _pending;
                    _pending = null;
                }
                if (pending != null)
                {
                    try { pending.Dispose(); } catch { }
                }
            }

            ClearRenderFrames();

            try { _signal.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
        }

        // ==================== 编码 / 解码 ====================

        /// <summary>Bitmap → JPEG 字节（压缩在后台线程做，不占界面线程）。</summary>
        public static byte[] EncodeJpeg(Bitmap frame, int quality)
        {
            if (frame == null) throw new ArgumentNullException("frame");

            ImageCodecInfo codec = FindJpegCodec();
            if (codec == null)
            {
                using (var fallback = new MemoryStream())
                {
                    frame.Save(fallback, ImageFormat.Jpeg);
                    return fallback.ToArray();
                }
            }

            using (var parameters = new EncoderParameters(1))
            using (var qualityParameter = new EncoderParameter(
                System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(10, Math.Min(quality, 100))))
            {
                parameters.Param[0] = qualityParameter;

                using (var ms = new MemoryStream())
                {
                    frame.Save(ms, codec, parameters);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>
        /// Bitmap → PNG 字节（保留 alpha 通道）。
        /// 服装图统一以透明 PNG 上传，服务端直接使用其 alpha，
        /// 避免纯黑/纯白背景在合成帧里变成一块实心底色。
        /// </summary>
        public static byte[] EncodePng(Bitmap frame)
        {
            if (frame == null) throw new ArgumentNullException("frame");

            using (var ms = new MemoryStream())
            {
                frame.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        /// <summary>JPEG 字节 → 独立 Bitmap（不依赖 MemoryStream 生命周期）。</summary>
        private static Bitmap Decode(byte[] data)
        {
            if (data == null || data.Length == 0) return null;

            try
            {
                using (var ms = new MemoryStream(data, false))
                using (Image image = Image.FromStream(ms))
                {
                    return new Bitmap(image);
                }
            }
            catch
            {
                return null;
            }
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            foreach (ImageCodecInfo codec in codecs)
            {
                if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
            }
            return null;
        }
    }
}
