using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WindowsFormsApp2.Core;

namespace WindowsFormsApp2
{
    public partial class Form1 : Form
    {
        // ===== 服务 =====
        private ICameraService _camera;

        // ===== Lucy V-TON 远程推理（本地 Python 服务，纯 127.0.0.1）=====
        private const string VtonEndpoint = "http://127.0.0.1:8765";

        private VtonClient _vtonClient;                 // 复用的 HTTP 客户端
        private VtonPipeline _vton;                     // 当前推流管线（含后台工作线程）
        private string _vtonSessionId;                  // 服务端会话 ID
        private volatile bool _vtonActive;              // true 时画面改由 Python 模型渲染

        // ===== 骨架调试（第一步：先只画骨架，验证稳定后再挂衣）=====
        private readonly IPoseEstimator _poseEstimator = new FaceGeometryPoseEstimator();
        private volatile bool _showSkeleton = true;     // 显示骨架调试线（默认开）
        private volatile bool _showGarment;             // 是否把衣服贴到人身上（默认关）
        private UpperBodyPose _lastPose;                // 最近一帧本地几何骨架（Python 骨架不可用时兜底）

        // ===== 全身骨架（Python 服务 /v1/pose 优先，本地几何骨架兜底）=====
        private PoseClient _poseClient;                 // 复用 HTTP 客户端
        private volatile SkeletonPose _skeletonPose;    // 最近一帧全身骨架（15 点 + 包围框）
        private SkeletonPose _prevSkeletonPose;         // 上一帧骨架：用于动作识别与髋部摆动
        private int _poseInFlight;                      // 0/1：同一时间只允许一个骨架请求在途
        private int _poseFrameId;                       // 帧号，便于与服务端日志对照

        // ===== 界面持有的图像（都需要释放）=====
        private Bitmap _previewFrame;     // 当前显示的画面（界面线程持有）
        private Bitmap _clothingImage;    // 原始服装图
        private Bitmap _clothingCutout;   // 去背后的服装（AR 贴合用）

        // ===== AR 实时贴合 =====
        private volatile bool _arEnabled;
        private int _detectTick;                                  // 仅采集线程访问
        private int _detecting;                                   // 0/1，检测任务互斥
        private readonly object _frameLock = new object();
        private Bitmap _pendingFrame;                             // 待渲染的最新帧
        private bool _renderPending;

        private readonly object _faceLock = new object();
        private AutoFitEstimator.FaceBox _faceTarget;             // 最近一次成功检测的人脸框
        private long _faceTargetTicks;                            // 成功检测时间（UTC Ticks）
        private AutoFitEstimator.FaceBox _faceSmooth;             // 平滑后的人脸框
        private bool _faceSmoothValid;

        // ===== 用户微调 =====
        private float _userScale = 1f;
        private float _userRotation;
        private PointF _userOffset;
        private int _offsetX;                     // 滑块微调：X 轴左右偏移（画面像素）
        private int _offsetY;                     // 滑块微调：Y 轴上下偏移（画面像素）
        private bool _dragging;
        private PointF _dragLastPoint;

        // ===== 运行状态 =====
        private bool _busy;
        private int _cutoutVersion;
        private string _trackText = string.Empty;

        // ===== 光流兜底（检测丢失时让服装继续跟人走）=====
        private MotionDriftEstimator _drift;      // 只在检测线程访问
        private int _faceMissCount;               // 连续 Haar 失败次数，只在检测线程访问
        private int _vtonMissCount;               // 连续丢失合成帧次数，只在界面线程访问

        /// <summary>每 N 帧做一次检测，其余帧复用缓存位置并做平滑插值。</summary>
        private const int DetectEveryFrames = 3;

        /// <summary>平滑系数：每帧向最新检测结果靠近的比例。</summary>
        private const float SmoothFactor = 0.35f;

        /// <summary>检测丢失后保留上一次位置的时长，避免单帧漏检导致服装闪烁。</summary>
        private static readonly long FaceHoldTicks = TimeSpan.TicksPerMillisecond * 800;

        /// <summary>Haar 连续失败时最多用光流续期多少次（约 2 秒），超过则丢掉旧框。</summary>
        private const int MaxDriftFrames = 20;

        /// <summary>
        /// 服装宽度相对引导框肩宽的倍率。
        /// 0.70 ×（肩宽 2×2.5r=5r）≈ 3.5r ≈ 0.367 倍画面宽，
        /// 与 Python 端 shoulder = w*0.34、dest_w = shoulder*1.05 的宽松度（≈0.357W）对齐。
        /// </summary>
        private const float GarmentWidthRatio = 0.70f;

        /// <summary>
        /// 用脸宽估算肩宽的经验倍率（Haar 只输出脸框，没有肩部关键点）。
        /// 肩宽比脸高稳定得多，用它做衣领锚点可避免 Haar 框高度抖动导致衣服上下跳。
        /// </summary>
        private const float ShoulderToFaceRatio = 1.9f;

        /// <summary>
        /// 领口在「人脸底部」下方的距离占肩宽的比例（0.09 ≈ 0.17 脸高），
        /// 即 衣领 Y = 人脸底部 + 肩宽 × 0.09，落在脖子根部 / 锁骨位置。
        /// </summary>
        private const float NecklineFromShoulderRatio = 0.09f;

        /// <summary>V-TON 合成帧超过这个时长没更新，就判定为丢帧，回退本地光流跟随。</summary>
        private static readonly long VtonFrameHoldTicks = TimeSpan.TicksPerMillisecond * 350;

        /// <summary>Python 骨架超过这个时长没更新，就回退到本地几何骨架（防止网络抖动导致骨架闪断）。</summary>
        private static readonly long SkeletonHoldTicks = TimeSpan.TicksPerMillisecond * 700;

        /// <summary>服装宽度相对骨架肩宽的倍率（略宽松，避免衣服包不住肩膀）。</summary>
        private const float SkeletonWidthRatio = 1.05f;

        /// <summary>引导框提示文字字体（进程内复用，避免每帧创建 GDI 对象）。</summary>
        private static readonly Font GuideHintFont =
            new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);

        private static readonly StringFormat GuideHintFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };

        public Form1()
        {
            InitializeComponent();

            // 设计器模式下不创建服务实例
            if (DesignMode) return;

            _camera = new OpenCvCameraService();
            _camera.FrameReady += Camera_FrameReady;
            _drift = new MotionDriftEstimator();
            _poseClient = new PoseClient(VtonEndpoint);
            UpdateArUi();
        }

        // ==================== 生命周期 ====================

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (DesignMode || _camera == null) return;
            Task ignored = LoadDevicesAsync();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Cleanup();
            base.OnFormClosing(e);
        }

        /// <summary>
        /// 最大化 / 改变窗口尺寸后重新校正分割条位置并强制重绘右侧面板。
        /// SplitContainer 在极端尺寸下可能把 Panel2 压到 0，导致右侧 UI 整体不可见。
        /// </summary>
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (DesignMode) return;

            ClampSplitter(splitMain, true);
            ClampSplitter(splitRight, false);

            resultPanel.PerformLayout();
            resultPanel.Invalidate(true);
        }

        /// <summary>把分割条位置钳制在两个面板的最小尺寸之间。</summary>
        private static void ClampSplitter(SplitContainer container, bool horizontal)
        {
            if (container == null) return;

            int total = horizontal ? container.ClientSize.Width : container.ClientSize.Height;
            int min1 = container.Panel1MinSize;
            int min2 = container.Panel2MinSize;
            int thickness = container.SplitterWidth;

            int max = total - min2 - thickness;
            if (max < min1) max = min1;

            int distance = container.SplitterDistance;
            if (distance < min1) distance = min1;
            if (distance > max) distance = max;

            if (distance != container.SplitterDistance)
            {
                try { container.SplitterDistance = distance; } catch { }
            }
        }

        private void Cleanup()
        {
            _arEnabled = false;
            _detecting = 1;

            // 先停掉远程推理管线，避免后台线程还在往已关闭的窗体投递帧
            _vtonActive = false;
            if (_vton != null)
            {
                try { _vton.Dispose(); } catch { }
                _vton = null;
            }

            VtonClient vtonClient = _vtonClient;
            string vtonSession = _vtonSessionId;
            _vtonClient = null;
            _vtonSessionId = null;
            if (vtonClient != null)
            {
                if (vtonSession != null)
                {
                    // 尽力释放服务端会话，不阻塞窗体关闭
                    Task.Run(async () =>
                    {
                        try { await vtonClient.CloseSessionAsync(vtonSession, CancellationToken.None); }
                        catch { }
                        vtonClient.Dispose();
                    });
                }
                else
                {
                    vtonClient.Dispose();
                }
            }

            if (_camera != null)
            {
                _camera.FrameReady -= Camera_FrameReady;
                try { _camera.Stop(); } catch { }
                try { _camera.Dispose(); } catch { }
                _camera = null;
            }

            MotionDriftEstimator drift = _drift;
            _drift = null;
            if (drift != null)
            {
                try { drift.Dispose(); } catch { }
            }

            PoseClient poseClient = _poseClient;
            _poseClient = null;
            _skeletonPose = null;
            if (poseClient != null)
            {
                try { poseClient.Dispose(); } catch { }
            }

            lock (_frameLock)
            {
                if (_pendingFrame != null)
                {
                    try { _pendingFrame.Dispose(); } catch { }
                    _pendingFrame = null;
                }
            }

            picPreview.Image = null;
            picClothing.Image = null;

            DisposeBitmap(ref _previewFrame);
            DisposeBitmap(ref _clothingImage);
            DisposeBitmap(ref _clothingCutout);
        }

        // ==================== 设备 ====================

        private async void btnRefresh_Click(object sender, EventArgs e)
        {
            await LoadDevicesAsync();
        }

        private async Task LoadDevicesAsync()
        {
            if (_busy || _camera == null) return;

            SetBusy(true);
            SetStatus("正在枚举摄像头设备...");
            try
            {
                string[] devices = await Task.Run(() => _camera.EnumerateDevices());

                cmbDevice.Items.Clear();
                foreach (string name in devices)
                    cmbDevice.Items.Add(name);
                if (cmbDevice.Items.Count > 0)
                    cmbDevice.SelectedIndex = 0;

                SetStatus(devices.Length == 0
                    ? "未发现摄像头设备，请检查设备连接与隐私权限（设置 → 隐私 → 相机）"
                    : string.Format("就绪，共发现 {0} 个摄像头设备（{1} 位进程）",
                        devices.Length, IntPtr.Size * 8));
            }
            catch (Exception ex)
            {
                SetStatus("枚举设备失败：" + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ==================== 打开 / 关闭摄像头 ====================

        private async void btnOpenClose_Click(object sender, EventArgs e)
        {
            if (_busy || _camera == null) return;

            if (_camera.IsRunning)
            {
                if (_vtonActive) await StopVtonAsync();

                await Task.Run(() => _camera.Stop());
                ClearPendingFrames();

                Bitmap old = _previewFrame;
                _previewFrame = null;
                picPreview.Image = null;
                if (old != null) old.Dispose();

                btnOpenClose.Text = "打开摄像头";
                UpdateArUi();
                SetStatus("摄像头已关闭");
                return;
            }

            if (cmbDevice.SelectedIndex < 0)
            {
                MessageBox.Show(this, "请先选择摄像头设备（可点击“刷新”重新枚举）。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int index = cmbDevice.SelectedIndex;
            SetBusy(true);
            SetStatus("正在打开摄像头...");
            try
            {
                // 打开 DirectShow 设备可能耗时几百毫秒，放到后台线程，避免界面卡顿
                await Task.Run(() => _camera.Start(index));
                btnOpenClose.Text = "关闭摄像头";

                SetStatus("摄像头已开启，正在等待第一帧画面...");
                bool gotFrame = await WaitForFirstFrameAsync(TimeSpan.FromSeconds(6));

                if (!gotFrame && _camera.IsRunning)
                {
                    // 这颗 USB 摄像头偶尔首帧要 3~4 秒甚至更久，重开一次通常立刻出图
                    SetStatus("首帧超时，正在重新打开摄像头...");
                    await Task.Run(() => _camera.Stop());
                    await Task.Run(() => _camera.Start(index));
                    gotFrame = await WaitForFirstFrameAsync(TimeSpan.FromSeconds(8));
                }

                if (gotFrame)
                {
                    SetStatus(_previewFrame != null
                        ? string.Format("预览中：{0}×{1}", _previewFrame.Width, _previewFrame.Height)
                        : "预览中");
                }
                else
                {
                    await Task.Run(() => _camera.Stop());
                    btnOpenClose.Text = "打开摄像头";
                    SetStatus("摄像头已打开但始终没有画面");
                    MessageBox.Show(this,
                        "摄像头设备能打开，但一直收不到画面。\n" +
                        "请拔插一次摄像头，或关掉可能占用它的程序（相机、微信、钉钉、Teams 等）后重试。",
                        "没有画面", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                SetStatus("打开摄像头失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "打开失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>轮询等待首帧，不阻塞界面。</summary>
        private async Task<bool> WaitForFirstFrameAsync(TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (DateTime.UtcNow < deadline)
            {
                if (_camera == null || !_camera.IsRunning)
                    return false;
                if (_camera.HasFrame)
                    return true;
                await Task.Delay(120);
            }
            return _camera != null && _camera.HasFrame;
        }

        private void ClearPendingFrames()
        {
            lock (_frameLock)
            {
                if (_pendingFrame != null)
                {
                    try { _pendingFrame.Dispose(); } catch { }
                    _pendingFrame = null;
                }
            }
        }

        // ==================== 视频帧回调（实时 AR 入口）====================

        /// <summary>
        /// 采集线程每帧回调：只做「投递最新帧 + 按频率触发一次检测」，
        /// 真正的绘制交给界面线程，避免阻塞采集导致掉帧。
        /// </summary>
        private void Camera_FrameReady(object sender, FrameEventArgs e)
        {
            if (IsDisposed || Disposing)
            {
                e.Frame.Dispose();
                return;
            }

            VtonPipeline pipeline = _vtonActive ? _vton : null;

            // V-TON 模式：把「副本」交给推流管线（所有权转移给后台线程压缩上传），
            // 原始帧仍进入 _pendingFrame——用于「合成帧丢失时回退本地光流跟随」的兜底渲染。
            if (pipeline != null)
            {
                Bitmap forPipeline = null;
                try { forPipeline = (Bitmap)e.Frame.Clone(); } catch { }
                if (forPipeline != null) pipeline.SubmitFrame(forPipeline);
            }

            // 0) 全身骨架：只要勾选「显示骨架」就按帧请求 Python /v1/pose（同一时刻最多一个在途）
            if (_showSkeleton)
                RequestSkeletonPose(e.Frame);

            // 1) 降低识别频率：每 N 帧检测一次，且同一时间只跑一个检测任务
            //    V-TON 模式也继续检测：丢帧回退到本地叠加时立刻就有锚点可用；
            //    只看骨架时也要检测：Python 骨架不可用时用本地几何骨架兜底。
            bool needTrack = _arEnabled || _vtonActive || _showSkeleton;
            bool needClothing = _arEnabled || _vtonActive;
            if (needTrack && (!needClothing || _clothingCutout != null) && ShouldDetect())
            {
                Bitmap snapshot = null;
                try { snapshot = (Bitmap)e.Frame.Clone(); } catch { }

                if (snapshot == null)
                {
                    Interlocked.Exchange(ref _detecting, 0);
                }
                else
                {
                    Task.Run(() =>
                    {
                        try { DetectFace(snapshot); }
                        finally
                        {
                            snapshot.Dispose();
                            Interlocked.Exchange(ref _detecting, 0);
                        }
                    });
                }
            }

            // 2) 只保留最新一帧，界面来不及绘制时自动丢弃旧帧
            lock (_frameLock)
            {
                if (_pendingFrame != null) _pendingFrame.Dispose();
                _pendingFrame = e.Frame;
            }

            RequestRender();
        }

        private bool ShouldDetect()
        {
            _detectTick++;
            if (_detectTick % DetectEveryFrames != 0) return false;
            return Interlocked.CompareExchange(ref _detecting, 1, 0) == 0;
        }

        /// <summary>
        /// 后台线程：把当前帧编码成 JPEG 发给 Python /v1/pose，取回 15 点骨架 + 人体包围框。
        /// 每帧最多一个请求在途：上一帧还没回来就直接跳过本帧（不排队、不积压）。
        /// 返回值整体替换 <see cref="_skeletonPose"/>，界面线程读到的永远是一份完整骨架。
        /// </summary>
        private void RequestSkeletonPose(Bitmap frame)
        {
            PoseClient client = _poseClient;
            if (frame == null || client == null) return;
            if (Interlocked.CompareExchange(ref _poseInFlight, 1, 0) != 0) return;

            Bitmap snapshot = null;
            try { snapshot = (Bitmap)frame.Clone(); } catch { }
            if (snapshot == null)
            {
                Interlocked.Exchange(ref _poseInFlight, 0);
                return;
            }

            int frameId = Interlocked.Increment(ref _poseFrameId);
            Task.Run(async () =>
            {
                try
                {
                    byte[] jpeg = null;
                    try { jpeg = VtonPipeline.EncodeJpeg(snapshot, 85); }
                    finally { snapshot.Dispose(); }

                    if (jpeg == null || jpeg.Length == 0) return;

                    SkeletonPose pose = await client
                        .EstimateAsync(jpeg, frameId, CancellationToken.None)
                        .ConfigureAwait(false);

                    if (pose != null) _skeletonPose = pose;
                }
                catch
                {
                    // 服务未启动 / 单帧失败：保持上一帧骨架，本地几何骨架兜底
                }
                finally
                {
                    Interlocked.Exchange(ref _poseInFlight, 0);
                }
            });
        }

        /// <summary>
        /// 后台线程：Haar 人脸检测；失败时用光流把上一次的人脸框平移过去（drift 兜底），
        /// 让服装在识别短暂丢失的 1~2 秒里继续跟着人走，而不是钉在原地。
        /// </summary>
        private void DetectFace(Bitmap frame)
        {
            try
            {
                AutoFitEstimator.FaceBox face;
                if (AutoFitEstimator.TryDetectFace(frame, out face) && face.Width >= 24f)
                {
                    _faceMissCount = 0;
                    lock (_faceLock)
                    {
                        _faceTarget = face;
                        _faceTargetTicks = DateTime.UtcNow.Ticks;
                    }

                    // 保持光流参考帧连续，避免下次丢失时首帧没有可用于比较的历史图
                    MotionDriftEstimator warmup = _drift;
                    if (warmup != null) warmup.Update(frame);
                    return;
                }

                // Haar 失败 → 光流跟随
                _faceMissCount++;
                MotionDriftEstimator drift = _drift;
                if (drift == null || _faceMissCount > MaxDriftFrames) return;

                PointF motion = drift.Update(frame);
                if (Math.Abs(motion.X) < 0.01f && Math.Abs(motion.Y) < 0.01f) return;

                lock (_faceLock)
                {
                    if (_faceTarget.Width <= 0f) return;

                    _faceTarget.CenterX += motion.X;
                    _faceTarget.Bottom += motion.Y;
                    // 续期：只要光流还在更新，就认为追踪仍然有效
                    _faceTargetTicks = DateTime.UtcNow.Ticks;
                }
            }
            catch
            {
                // 单帧检测失败不影响后续帧
            }
        }

        /// <summary>合并渲染请求：界面还没画完就只保留一个待处理请求。</summary>
        private void RequestRender()
        {
            if (_renderPending) return;
            _renderPending = true;

            try
            {
                if (IsDisposed || Disposing)
                {
                    _renderPending = false;
                    return;
                }
                BeginInvoke(new Action(RenderArFrame));
            }
            catch
            {
                _renderPending = false;
            }
        }

        // ==================== 界面线程：叠加绘制 ====================

        private void RenderArFrame()
        {
            _renderPending = false;
            if (IsDisposed || Disposing) return;

            Bitmap frame;
            lock (_frameLock)
            {
                frame = _pendingFrame;
                _pendingFrame = null;
            }

            // V-TON 模式：优先显示 Python 合成帧，丢帧时回退到本地光流跟随
            if (_vtonActive)
            {
                RenderVtonFrame(frame);
                return;
            }

            if (frame == null) return;

            // 未开启 AR 且不显示骨架：直接显示原始帧
            if (!_arEnabled && !_showSkeleton)
            {
                _faceSmoothValid = false;
                SetTrackInfo("追踪：未开启");
                ShowFrame(frame);
                return;
            }

            Bitmap canvas = BuildLocalCanvas(frame, true);
            if (canvas != null)
            {
                frame.Dispose();
                ShowFrame(canvas);
            }
            else
            {
                ShowFrame(frame);
            }
        }

        /// <summary>
        /// V-TON 模式渲染：
        ///   1) 合成帧新鲜（≤350ms）→ 直接显示（内部已含 _warp_garment / _temporal_fuse 动态布料）。
        ///   2) 合成帧过期（网络丢包 / 推理卡住）→ 回退本地渲染 + 光流跟随，
        ///      并在最初两帧与上一张合成帧做半透明过渡，避免画面硬切。
        /// </summary>
        private void RenderVtonFrame(Bitmap frame)
        {
            VtonPipeline pipeline = _vton;
            if (pipeline == null)
            {
                if (frame != null) frame.Dispose();
                SetTrackInfo("V-TON：正在切换...");
                return;
            }

            Bitmap composited = null;
            try { composited = pipeline.TakeDisplayFrame(); } catch { }

            bool fresh = pipeline.IsOutputFresh(VtonFrameHoldTicks);
            if (fresh && composited != null)
            {
                _vtonMissCount = 0;
                if (frame != null) frame.Dispose();

                // 骨架同样叠到 V-TON 合成帧上：优先 Python 全身骨架，过期时退回本地几何骨架
                if (_showSkeleton)
                {
                    SkeletonPose skeleton = _skeletonPose;
                    if (skeleton != null && skeleton.IsFresh(SkeletonHoldTicks))
                    {
                        SkeletonRenderer.DrawOn(composited, skeleton);
                    }
                    else if (IsTrackFresh())
                    {
                        UpdateSmoothFace();
                        if (_faceSmoothValid)
                        {
                            UpperBodyPose pose = _poseEstimator.Estimate(_faceSmooth, composited.Size);
                            _lastPose = pose;
                            PoseRenderer.DrawOn(composited, pose);
                        }
                    }
                }
                else
                {
                    _lastPose = null;
                }

                ShowFrame(composited);

                string error = pipeline.LastError;
                if (error != null)
                {
                    if (error.Length > 70) error = error.Substring(0, 70) + "...";
                    SetTrackInfo("V-TON 异常：" + error);
                }
                else
                {
                    SetTrackInfo(string.Format("V-TON 推理中：{0} ms / 合成 {1} 帧 / 丢弃 {2} 帧",
                        pipeline.LatencyMs, pipeline.SentFrames, pipeline.DroppedFrames));
                }
                return;
            }

            // ---- 合成帧丢失 / 尚未出图：本地光流跟随兜底 ----
            if (frame == null)
            {
                if (composited != null) composited.Dispose();
                return;   // 连原始帧都没有，保持上一张
            }

            _vtonMissCount++;
            Bitmap canvas = BuildLocalCanvas(frame, false);
            if (canvas == null)
            {
                if (composited != null) composited.Dispose();
                ShowFrame(frame);
                return;
            }
            frame.Dispose();

            // 刚丢失的前两帧：把上一张合成帧按 alpha 叠上去，做平滑过渡
            if (composited != null && _vtonMissCount <= 2)
            {
                try
                {
                    using (var g = Graphics.FromImage(canvas))
                    using (var attributes = new ImageAttributes())
                    {
                        var matrix = new ColorMatrix();
                        matrix.Matrix33 = _vtonMissCount == 1 ? 0.55f : 0.25f;
                        attributes.SetColorMatrix(
                            matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);

                        g.DrawImage(composited,
                            new Rectangle(0, 0, canvas.Width, canvas.Height),
                            0, 0, composited.Width, composited.Height,
                            GraphicsUnit.Pixel, attributes);
                    }
                }
                catch
                {
                }
            }
            if (composited != null) composited.Dispose();

            ShowFrame(canvas);

            SetTrackInfo(pipeline.HasOutput
                ? "V-TON 丢帧：已平滑切换到本地光流跟随"
                : "V-TON：等待首帧合成...");
        }

        /// <summary>
        /// 本地叠加渲染：frame → 服装 → 引导框 → 提示，返回新画布（失败返回 null）。
        /// drawUi=false 时用于 V-TON 丢帧兜底：不画引导框/提示，只要有人脸锚点就把衣服贴上，
        /// 渲染结果与 V-TON 画面视觉上尽量接近。
        /// </summary>
        private Bitmap BuildLocalCanvas(Bitmap frame, bool drawUi)
        {
            try
            {
                // 追踪只用于「人物位置」。骨架不依赖服装图，没选衣服也能先调骨架。
                bool tracking = IsTrackFresh();
                if (tracking) UpdateSmoothFace();
                else _faceSmoothValid = false;

                Size frameSize = frame.Size;
                TryOnGuide guide = TryOnGuide.For(frameSize);
                bool aligned = tracking && _faceSmoothValid && guide.Matches(_faceSmooth);

                // 骨架：优先使用 Python /v1/pose 的全身关键点；
                // 过期（700ms）或服务未启动时，退回本地「人脸几何」骨架
                SkeletonPose skeleton = _skeletonPose;
                bool skeletonFresh = skeleton != null && skeleton.IsFresh(SkeletonHoldTicks);

                UpperBodyPose pose = null;
                if (_showSkeleton && !skeletonFresh && tracking && _faceSmoothValid)
                {
                    pose = _poseEstimator.Estimate(_faceSmooth, frameSize);
                    _lastPose = pose;
                }
                else
                {
                    _lastPose = null;
                }

                // 动作识别（抬手 / 张开手臂 / 髋部摆动 / 裙摆区域）
                SkeletonAction action = skeletonFresh
                    ? SkeletonGarmentSolver.SolveAction(skeleton, _prevSkeletonPose)
                    : null;
                if (skeletonFresh) _prevSkeletonPose = skeleton;

                // 正常模式：对准虚线框或有可靠骨架就穿衣服；兜底模式：只要追踪有效就贴
                bool drawGarment = _showGarment
                    && _clothingCutout != null
                    && (drawUi ? (aligned || skeletonFresh) : (tracking || skeletonFresh));

                GarmentPlacement placement = skeletonFresh
                    ? SkeletonGarmentSolver.SolveUpper(skeleton, SkeletonWidthRatio)
                    : default(GarmentPlacement);

                if (drawUi)
                {
                    string modeText = _showGarment
                        ? (_showSkeleton ? "骨架+挂衣" : "纯挂衣")
                        : "仅骨架";

                    string poseText;
                    if (skeletonFresh)
                    {
                        string armText = action.LeftArmRaised || action.RightArmRaised
                            ? "｜抬手"
                            : action.ArmsSpread ? "｜张开手臂" : string.Empty;

                        poseText = string.Format("｜骨架({0}) {1}/15 点｜肩宽 {2:F0}px{3}",
                            string.IsNullOrEmpty(skeleton.Source) ? "python" : skeleton.Source,
                            skeleton.CountValid(0.20f),
                            skeleton.ShoulderWidth,
                            armText);
                    }
                    else if (pose != null)
                    {
                        poseText = string.Format("｜肩宽 {0:F0}px{1}",
                            pose.ShoulderWidth,
                            pose.HipsVisible ? string.Empty : "（髋出画）");
                    }
                    else
                    {
                        poseText = string.Empty;
                    }

                    SetTrackInfo(string.Format("{0}｜{1}{2}",
                        aligned ? "追踪：已对准虚线框"
                            : tracking ? "追踪：请将头部对准虚线框"
                            : "追踪：未检测到人脸，请正对镜头",
                        modeText,
                        poseText));
                }

                var canvas = new Bitmap(frame.Width, frame.Height, PixelFormat.Format24bppRgb);
                try
                {
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.DrawImage(frame, new Rectangle(0, 0, frame.Width, frame.Height));

                        // 1) 把衣服贴到人身上：优先用骨架锚点（颈 / 肩宽 / 肩线角度），
                        //    骨架不可用时退回人脸锚点
                        if (drawGarment)
                        {
                            if (placement.Valid)
                            {
                                // 长款服装（裙 / 长衣）随髋部摆动做小幅倾斜，避免像一块硬板
                                if (action != null && action.SkirtValid
                                    && _clothingCutout != null && _clothingCutout.Width > 0)
                                {
                                    float aspect = (float)_clothingCutout.Height / _clothingCutout.Width;
                                    if (aspect > 1.2f) placement.AngleDeg += action.SwayDeg;
                                }
                                DrawGarmentPlacement(g, placement);
                            }
                            else
                            {
                                float anchorX, anchorY, bodyScale;
                                ResolveGarmentTransform(guide, out anchorX, out anchorY, out bodyScale);
                                DrawGarment(g, guide, anchorX, anchorY, bodyScale);
                            }
                        }

                        // 2) 绘制骨架：优先 Python 全身骨架（彩色关节点 + 分色骨骼 + 绿色包围框），
                        //    否则画本地几何骨架调试线
                        if (_showSkeleton)
                        {
                            if (skeletonFresh) SkeletonRenderer.Draw(g, skeleton, frameSize);
                            else if (pose != null) PoseRenderer.Draw(g, pose, frameSize);
                        }

                        if (drawUi)
                        {
                            // 3) 引导轮廓叠在最上层，保证虚线框始终可见（不被服装盖住）
                            DrawGuide(g, guide);

                            // 4) 底部提示文字
                            DrawGuideHint(g, frameSize, aligned);
                        }
                    }
                    return canvas;
                }
                catch
                {
                    canvas.Dispose();
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 计算服装的「身体锚点 + 身体比例」，全部以人脸框为基准（不再被引导框的静态坐标拖偏）：
        ///   1) 水平：衣服中心严格等于人脸中心，消除左右偏置；
        ///   2) 肩宽：由脸宽估算（肩宽 = 脸宽 × 1.9），比脸高稳定，用它做领口锚点；
        ///   3) 垂直：领口 = 人脸底部 + 肩宽 × 0.09（脖子根部 / 锁骨位置）；
        ///   4) 远近：按人脸宽度相对标准脸宽做软映射，衣服随人同步缩放。
        /// 没有可靠检测时退回引导框基准（只影响极短的首帧）。
        /// </summary>
        private void ResolveGarmentTransform(
            TryOnGuide guide, out float anchorX, out float anchorY, out float bodyScale)
        {
            anchorX = guide.CenterX;
            anchorY = guide.NeckY;
            bodyScale = 1f;

            if (!_faceSmoothValid || _faceSmooth.Width <= 0f || _faceSmooth.Height <= 0f) return;

            // 1) 水平：衣服中心 = 人脸中心（衣领不会偏左/偏右）
            anchorX = _faceSmooth.CenterX;

            // 2) 用脸宽估算肩宽（比脸高稳定，不受 Haar 框高度抖动影响）
            float shoulderWidth = Math.Max(24f, _faceSmooth.Width * ShoulderToFaceRatio);

            // 3) 垂直：领口 = 人脸底部 + 肩宽 × 0.09
            anchorY = _faceSmooth.Bottom + shoulderWidth * NecklineFromShoulderRatio;

            // 4) 远近：人物越近（脸越大）衣服整体越大
            float ratio = _faceSmooth.Width / Math.Max(1f, guide.FaceRefWidth);
            bodyScale = Clamp((float)Math.Pow(ratio, 0.6f), 0.85f, 1.22f);
        }

        /// <summary>
        /// 把去背后的服装画到领口锚点上：
        ///   宽度 = 引导框肩宽 × 0.70 × 身体比例 × 用户滚轮比例
        ///   衣领顶端 = anchorY + 滑块 Y 偏移（Draw_Y = 计算值 + User_OffsetY）
        ///   水平中心 = anchorX + 滑块 X 偏移（Draw_X = 人脸中心 + User_OffsetX）
        /// 再用 Matrix 叠加用户旋转与拖拽偏移。
        /// </summary>
        private void DrawGarment(
            Graphics g, TryOnGuide guide, float anchorX, float anchorY, float bodyScale)
        {
            if (_clothingCutout == null) return;

            float width = guide.ShoulderHalfWidth * 2f * GarmentWidthRatio * bodyScale * _userScale;
            float aspect = (float)_clothingCutout.Height / _clothingCutout.Width;
            if (aspect <= 0f || float.IsNaN(aspect) || float.IsInfinity(aspect)) aspect = 1f;
            float height = width * aspect;

            // 滑块偏移 + 鼠标拖拽偏移一起叠加，锚点 anchorY 是「衣领顶端」
            float centerX = anchorX + _userOffset.X + _offsetX;
            float centerY = anchorY + _userOffset.Y + _offsetY + height / 2f;

            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceOver;
            g.CompositingQuality = CompositingQuality.HighSpeed;

            GraphicsState state = g.Save();
            try
            {
                using (var matrix = new Matrix())
                {
                    // 先移动到服装中心，再旋转，最后按用户比例缩放
                    matrix.Translate(centerX, centerY);
                    matrix.Rotate(_userRotation);
                    matrix.Scale(_userScale, _userScale);

                    g.Transform = matrix;
                    // 32bppArgb 抠图 → SourceOver 透明混合，黑色底块不会再出现
                    g.DrawImage(_clothingCutout, new RectangleF(-width / 2f, -height / 2f, width, height));
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        /// <summary>
        /// 按骨架解算结果绘制服装：
        ///   顶边中点（衣领）挂在 TopCenter，按 AngleDeg（左右肩连线角度）+ 用户旋转微调，
        ///   再左移半个衣宽，最后叠加滑块 X/Y 偏移与用户缩放。
        /// </summary>
        private void DrawGarmentPlacement(Graphics g, GarmentPlacement placement)
        {
            if (_clothingCutout == null || !placement.Valid) return;

            float width = placement.Width * _userScale;
            float aspect = (float)_clothingCutout.Height / _clothingCutout.Width;
            if (aspect <= 0f || float.IsNaN(aspect) || float.IsInfinity(aspect)) aspect = 1f;
            float height = width * aspect;

            float topX = placement.TopCenter.X + _userOffset.X + _offsetX;
            float topY = placement.TopCenter.Y + _userOffset.Y + _offsetY;

            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceOver;
            g.CompositingQuality = CompositingQuality.HighSpeed;

            GraphicsState state = g.Save();
            try
            {
                using (var matrix = new Matrix())
                {
                    matrix.Translate(topX, topY);
                    matrix.Rotate(placement.AngleDeg + _userRotation);
                    matrix.Translate(-width / 2f, 0f);
                    g.Transform = matrix;

                    // 32bppArgb 抠图 → SourceOver 透明混合
                    g.DrawImage(_clothingCutout, new RectangleF(0f, 0f, width, height));
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        // ==================== 人体引导轮廓（Human Outline UI）====================
        /// <summary>绘制半透明头部圆形 + 肩部弧线 + 肩膀基准线。</summary>
        private static void DrawGuide(Graphics g, TryOnGuide guide)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var outline = new Pen(Color.FromArgb(190, 255, 255, 255), 2f))
            {
                outline.DashStyle = DashStyle.Dash;
                outline.DashPattern = new float[] { 6f, 5f };

                // 头部圆形
                g.DrawEllipse(outline,
                    guide.CenterX - guide.HeadRadius,
                    guide.HeadCenterY - guide.HeadRadius,
                    guide.HeadRadius * 2f,
                    guide.HeadRadius * 2f);

                // 肩部弧线
                using (GraphicsPath shoulders = BuildShoulderPath(guide))
                    g.DrawPath(outline, shoulders);
            }

            // 肩膀基准线：服装衣领顶端就对齐这条线
            using (var anchor = new Pen(Color.FromArgb(120, 255, 255, 255), 1.5f))
            {
                anchor.DashStyle = DashStyle.Dot;
                g.DrawLine(anchor,
                    guide.CenterX - guide.ShoulderHalfWidth, guide.NeckY,
                    guide.CenterX + guide.ShoulderHalfWidth, guide.NeckY);
            }

            g.SmoothingMode = SmoothingMode.None;
        }

        /// <summary>肩膀轮廓：左肩 → 脖子凹口 → 右肩，凹口与衣领基准线对齐。</summary>
        private static GraphicsPath BuildShoulderPath(TryOnGuide guide)
        {
            float cx = guide.CenterX;
            float half = guide.ShoulderHalfWidth;
            float r = guide.HeadRadius;
            float notchY = guide.NeckY;
            float endY = notchY + r * 0.75f;
            float neckHalf = r * 0.62f;

            var path = new GraphicsPath();
            path.AddBezier(
                cx - half, endY,
                cx - half * 0.62f, notchY + r * 0.08f,
                cx - neckHalf, notchY + r * 0.08f,
                cx - neckHalf, notchY);
            path.AddLine(cx - neckHalf, notchY, cx + neckHalf, notchY);
            path.AddBezier(
                cx + neckHalf, notchY,
                cx + neckHalf, notchY + r * 0.08f,
                cx + half * 0.62f, notchY + r * 0.08f,
                cx + half, endY);
            return path;
        }

        /// <summary>画面底部提示文字。</summary>
        private static void DrawGuideHint(Graphics g, Size frameSize, bool aligned)
        {
            string text = aligned
                ? "已对准虚线框：可拖拽 / 滚轮微调"
                : "请将头部和肩膀对准虚线框";

            SizeF textSize = g.MeasureString(text, GuideHintFont);
            float boxWidth = textSize.Width + 28f;
            float boxHeight = textSize.Height + 16f;
            var box = new RectangleF(
                (frameSize.Width - boxWidth) / 2f,
                frameSize.Height - boxHeight - 18f,
                boxWidth,
                boxHeight);

            using (var background = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                g.FillRectangle(background, box);

            using (var brush = new SolidBrush(aligned
                ? Color.FromArgb(255, 170, 255, 170)
                : Color.White))
            {
                g.DrawString(text, GuideHintFont, brush, box, GuideHintFormat);
            }
        }

        /// <summary>平滑插值：让服装跟着人移动时不会一跳一跳。</summary>
        private void UpdateSmoothFace()
        {
            AutoFitEstimator.FaceBox target;
            lock (_faceLock) { target = _faceTarget; }
            if (target.Width <= 0f) return;

            if (!_faceSmoothValid)
            {
                _faceSmooth = target;
                _faceSmoothValid = true;
                return;
            }

            _faceSmooth.CenterX += (target.CenterX - _faceSmooth.CenterX) * SmoothFactor;
            _faceSmooth.Bottom += (target.Bottom - _faceSmooth.Bottom) * SmoothFactor;
            _faceSmooth.Width += (target.Width - _faceSmooth.Width) * SmoothFactor;
            _faceSmooth.Height += (target.Height - _faceSmooth.Height) * SmoothFactor;
        }

        /// <summary>
        /// 最近一次检测是否仍然有效（允许短暂丢帧）。
        /// 注意：这里不能依赖 _faceSmoothValid——它是在 UpdateSmoothFace 里才置位的，
        /// 若在此处判断会与渲染流程互相等待，导致永远画不出来。
        /// </summary>
        private bool IsTrackFresh()
        {
            AutoFitEstimator.FaceBox target;
            long ticks;
            lock (_faceLock)
            {
                target = _faceTarget;
                ticks = _faceTargetTicks;
            }

            if (target.Width <= 0f) return false;
            return ticks != 0 && (DateTime.UtcNow.Ticks - ticks) <= FaceHoldTicks;
        }

        // ==================== 抓拍（仅保存，不再触发合成）====================

        private void btnCapture_Click(object sender, EventArgs e)
        {
            if (_camera == null) return;

            if (!_camera.IsRunning)
            {
                MessageBox.Show(this, "请先打开摄像头。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                // 优先保存当前屏幕上的画面（开启 AR 时即带贴合的合成图）
                Bitmap shot = _previewFrame != null
                    ? (Bitmap)_previewFrame.Clone()
                    : _camera.CaptureFrame();

                using (shot)
                {
                    string savedPath = SaveCaptureToDisk(shot);
                    byte[] jpeg = ToJpegBytes(shot);
                    string base64 = Convert.ToBase64String(jpeg);

                    SetStatus(string.Format(
                        "抓拍成功 {0}×{1}，已保存：{2}（JPEG {3} KB，Base64 {4} 字符）",
                        shot.Width, shot.Height, savedPath,
                        jpeg.Length / 1024, base64.Length));
                }
            }
            catch (Exception ex)
            {
                SetStatus("抓拍失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "抓拍失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string SaveCaptureToDisk(Bitmap frame)
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                "TryOnDemoCaptures");
            Directory.CreateDirectory(folder);

            string file = Path.Combine(folder,
                "person_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".jpg");
            frame.Save(file, ImageFormat.Jpeg);
            return file;
        }

        private static byte[] ToJpegBytes(Bitmap frame)
        {
            using (var ms = new MemoryStream())
            {
                frame.Save(ms, ImageFormat.Jpeg);
                return ms.ToArray();
            }
        }

        // ==================== 选择服装图 ====================

        private async void btnSelectClothing_Click(object sender, EventArgs e)
        {
            if (_busy) return;
            if (ofdClothing.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                // 从文件流加载后立刻复制成独立位图，及时释放文件句柄
                Bitmap loaded;
                using (var fs = new FileStream(ofdClothing.FileName, FileMode.Open, FileAccess.Read))
                using (var temp = Image.FromStream(fs))
                {
                    loaded = new Bitmap(temp);
                }

                Bitmap old = _clothingImage;
                _clothingImage = loaded;
                picClothing.Image = loaded;
                if (old != null && !ReferenceEquals(old, loaded)) old.Dispose();

                SetStatus("已选择服装图：" + Path.GetFileName(ofdClothing.FileName)
                    + "（" + loaded.Width + "×" + loaded.Height + "）");

                // 已开启 V-TON 时，用新服装重建一次推理会话
                if (_vtonActive)
                {
                    await StopVtonAsync();
                    await StartVtonAsync();
                    return;
                }

                // 已开启实时贴合时，立刻重算抠图，避免继续用旧衣服
                if (_arEnabled)
                {
                    SetBusy(true);
                    SetStatus("正在重新抠图...");
                    try
                    {
                        if (await RebuildCutoutAsync())
                        {
                            ResetArAdjust();
                            SetStatus("已更换服装并更新实时贴合");
                        }
                    }
                    finally
                    {
                        SetBusy(false);
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus("加载服装图失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "加载失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>后台抠图并替换 _clothingCutout；并发调用时旧结果自动丢弃。</summary>
        private async Task<bool> RebuildCutoutAsync()
        {
            if (_clothingImage == null) return false;

            int version = ++_cutoutVersion;
            Bitmap source = (Bitmap)_clothingImage.Clone();

            Bitmap cutout;
            try
            {
                cutout = await Task.Run(() =>
                {
                    using (source) return ClothingCutout.Create(source);
                });
            }
            catch (Exception ex)
            {
                SetStatus("服装抠图失败：" + ex.Message);
                return false;
            }

            if (version != _cutoutVersion)
            {
                cutout.Dispose();
                return false;
            }

            DisposeBitmap(ref _clothingCutout);
            _clothingCutout = cutout;
            return true;
        }

        // ==================== 实时贴合开关 ====================

        private async void btnTryOn_Click(object sender, EventArgs e)
        {
            if (_busy) return;

            if (_vtonActive)
            {
                await StopVtonAsync();
                UpdateArUi();
                SetStatus("Lucy V-TON 实时推理已关闭，恢复原始画面");
                return;
            }

            if (_arEnabled)
            {
                _arEnabled = false;
                _faceSmoothValid = false;
                UpdateArUi();
                SetStatus("实时贴合已关闭，恢复原始画面");
                return;
            }

            if (_clothingImage == null)
            {
                MessageBox.Show(this, "请先「选择本地服装图」。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 勾选了 V-TON：走本地 Python 服务逐帧渲染
            if (chkVton.Checked)
            {
                await StartVtonAsync();
                return;
            }

            SetBusy(true);
            SetStatus("正在抠图，准备实时贴合...");
            try
            {
                if (!await RebuildCutoutAsync()) return;

                ResetArAdjust();
                lock (_faceLock)
                {
                    _faceTarget = default(AutoFitEstimator.FaceBox);
                    _faceTargetTicks = 0;
                }
                _faceSmoothValid = false;
                _faceMissCount = 0;
                if (_drift != null) _drift.Reset();
                _detectTick = 0;
                _arEnabled = true;
                UpdateArUi();
                SetStatus("实时贴合已开启：请与摄像头保持一臂距离，并让肩部进入画面");
            }
            catch (Exception ex)
            {
                SetStatus("开启实时贴合失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ==================== Lucy V-TON 远程推理开关 ====================

        /// <summary>
        /// 连通本地 Python 服务 → 上传服装图建会话 → 启动推流管线。
        /// 全程异步，界面不卡；失败给出明确提示（服务没启动 / 端口不对）。
        /// </summary>
        private async Task<bool> StartVtonAsync()
        {
            if (_clothingImage == null)
            {
                MessageBox.Show(this, "请先「选择本地服装图」。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            SetBusy(true);
            SetStatus("正在连接本地 Lucy V-TON 推理服务（" + VtonEndpoint + "）...");
            try
            {
                if (_vtonClient == null) _vtonClient = new VtonClient(VtonEndpoint);

                if (!await _vtonClient.PingAsync(CancellationToken.None))
                {
                    SetStatus("未检测到 V-TON 服务：" + VtonEndpoint + "（请先双击 python\\start_vton.bat）");
                    MessageBox.Show(this,
                        "没有连上本地推理服务。\n\n" +
                        "启动方式（任选一种）：\n" +
                        "① 双击：" + VtonScriptPath() + "\n" +
                        "② 命令行：\n" +
                        "     cd /d \"" + Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "python") + "\"\n" +
                        "     python vton_service.py\n\n" +
                        "看到 “Uvicorn running on " + VtonEndpoint + "” 后再点「开启实时贴合」。\n" +
                        "首次运行会先安装 fastapi / uvicorn / opencv-python 依赖。",
                        "未连接推理服务", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                // 服装图只上传一次：先确保已有「透明抠图」，再以 PNG 上传，
                // 服务端直接使用其 alpha，纯黑/纯白背景就不会在合成帧里留下底块。
                if (_clothingCutout == null)
                {
                    SetStatus("正在抠图，准备 V-TON 会话...");
                    if (!await RebuildCutoutAsync())
                    {
                        SetStatus("服装抠图失败，无法建立 V-TON 会话");
                        return false;
                    }
                }

                byte[] clothingPng = VtonPipeline.EncodePng(_clothingCutout);
                _vtonSessionId = await _vtonClient.CreateSessionAsync(clothingPng, CancellationToken.None);

                _vton = new VtonPipeline(_vtonClient, _vtonSessionId, 80);
                _faceSmoothValid = false;
                _vtonMissCount = 0;
                _vtonActive = true;
                UpdateArUi();
                SetStatus("Lucy V-TON 实时推理已开启：会话 " + _vtonSessionId);
                return true;
            }
            catch (Exception ex)
            {
                await StopVtonAsync();
                SetStatus("开启 V-TON 失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "开启失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>停止管线（等后台线程退出）并释放服务端会话。</summary>
        private async Task StopVtonAsync()
        {
            _vtonActive = false;
            _faceSmoothValid = false;
            _vtonMissCount = 0;

            VtonPipeline pipeline = _vton;
            _vton = null;
            if (pipeline != null)
            {
                try { await pipeline.StopAsync(); }
                catch { }
                try { pipeline.Dispose(); }
                catch { }
            }

            string sessionId = _vtonSessionId;
            _vtonSessionId = null;
            VtonClient client = _vtonClient;
            if (client != null && sessionId != null)
            {
                try { await client.CloseSessionAsync(sessionId, CancellationToken.None); }
                catch { }
            }
        }

        /// <summary>输出目录下的 python\start_vton.bat（csproj 会随程序一起复制到输出目录）。</summary>
        private static string VtonScriptPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "python", "start_vton.bat");
        }

        // ==================== 手动微调 ====================

        private void tbRotation_Scroll(object sender, EventArgs e)
        {
            _userRotation = tbRotation.Value;
            UpdateAdjustInfo();
        }

        /// <summary>X 轴左右微调：正值右移、负值左移（画面像素）。</summary>
        private void tbOffsetX_Scroll(object sender, EventArgs e)
        {
            _offsetX = tbOffsetX.Value;
            UpdateAdjustInfo();
        }

        /// <summary>Y 轴上下微调：正值下移、负值上移（画面像素），用来把衣服一键拉到脖子上。</summary>
        private void tbOffsetY_Scroll(object sender, EventArgs e)
        {
            _offsetY = tbOffsetY.Value;
            UpdateAdjustInfo();
        }

        /// <summary>缩放比例滑块：100 = 原始比例（鼠标滚轮同样会同步这个滑块）。</summary>
        private void tbScale_Scroll(object sender, EventArgs e)
        {
            _userScale = tbScale.Value / 100f;
            UpdateAdjustInfo();
        }

        // ==================== 显示模式（骨架 / 挂衣） ====================

        /// <summary>
        /// 切换显示模式：
        ///   0 仅显示骨架 → 画骨架、不挂衣；
        ///   1 骨架 + 挂衣 → 两者都画；
        ///   2 纯挂衣     → 只挂衣、不画骨架。
        /// </summary>
        private void cmbMode_SelectedIndexChanged(object sender, EventArgs e)
        {
            int index = cmbMode.SelectedIndex;
            _showSkeleton = index != 2;
            _showGarment = index != 0;

            if (chkSkeleton.Checked != _showSkeleton)
                chkSkeleton.Checked = _showSkeleton;
        }

        /// <summary>单独开关骨架调试线（不影响是否挂衣）。</summary>
        private void chkSkeleton_CheckedChanged(object sender, EventArgs e)
        {
            _showSkeleton = chkSkeleton.Checked;
        }

        private void picPreview_MouseDown(object sender, MouseEventArgs e)
        {
            if (!_arEnabled || e.Button != MouseButtons.Left) return;

            PointF p;
            if (!TryClientToImage(picPreview, e.Location, out p)) return;

            _dragging = true;
            _dragLastPoint = p;
            picPreview.Cursor = Cursors.SizeAll;
        }

        private void picPreview_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;

            PointF p;
            if (!TryClientToImage(picPreview, e.Location, out p)) return;

            _userOffset.X += p.X - _dragLastPoint.X;
            _userOffset.Y += p.Y - _dragLastPoint.Y;
            _dragLastPoint = p;
        }

        private void picPreview_MouseUp(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            picPreview.Cursor = Cursors.Default;
        }

        private void picPreview_MouseWheel(object sender, MouseEventArgs e)
        {
            if (!_arEnabled) return;

            float factor = e.Delta > 0 ? 1.08f : 1f / 1.08f;
            _userScale = Clamp(_userScale * factor, 0.2f, 3f);

            // 滚轮与「缩放比例」滑块保持同步
            int percent = (int)Math.Round(_userScale * 100f);
            if (percent < tbScale.Minimum) percent = tbScale.Minimum;
            if (percent > tbScale.Maximum) percent = tbScale.Maximum;
            tbScale.Value = percent;

            UpdateAdjustInfo();
        }

        private void ResetArAdjust()
        {
            _userScale = 1f;
            _userRotation = 0f;
            _userOffset = PointF.Empty;
            _offsetX = 0;
            _offsetY = 0;
            tbRotation.Value = 0;
            tbOffsetX.Value = 0;
            tbOffsetY.Value = 0;
            tbScale.Value = 100;
            UpdateAdjustInfo();
        }

        // ==================== 界面状态 ====================

        private void ShowFrame(Bitmap frame)
        {
            if (IsDisposed || Disposing)
            {
                frame.Dispose();
                return;
            }

            Bitmap old = _previewFrame;
            _previewFrame = frame;
            picPreview.Image = frame;
            if (old != null && !ReferenceEquals(old, frame)) old.Dispose();
        }

        private void SetTrackInfo(string text)
        {
            if (_trackText == text) return;
            _trackText = text;
            lblTrackInfo.Text = text;
        }

        private void UpdateAdjustInfo()
        {
            lblAdjustInfo.Text = string.Format("缩放 {0:F0}% / 旋转 {1:F0}°",
                _userScale * 100f, _userRotation);

            if (lblOffsetInfo != null)
            {
                lblOffsetInfo.Text = string.Format("X 偏移 {0:+0;-0;0} px / Y 偏移 {1:+0;-0;0} px",
                    _offsetX, _offsetY);
            }
        }

        private void UpdateArUi()
        {
            bool active = _arEnabled || _vtonActive;

            btnTryOn.Text = active ? "关闭实时贴合" : "开启实时贴合";
            tbRotation.Enabled = _arEnabled && !_busy && !_vtonActive;
            tbOffsetX.Enabled = !_busy;
            tbOffsetY.Enabled = !_busy;
            tbScale.Enabled = !_busy;
            chkSkeleton.Enabled = !_busy;
            cmbMode.Enabled = !_busy;
            chkVton.Enabled = !_busy && !_arEnabled && !_vtonActive;

            if (!active) SetTrackInfo("追踪：未开启");
            else if (_vtonActive) SetTrackInfo("V-TON：等待首帧合成...");
        }

        private void SetStatus(string text)
        {
            if (IsDisposed || Disposing) return;

            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(SetStatus), text); } catch { }
                return;
            }

            lblStatus.Text = text;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;

            btnRefresh.Enabled = !busy;
            btnOpenClose.Enabled = !busy;
            btnCapture.Enabled = !busy;
            btnSelectClothing.Enabled = !busy;
            btnTryOn.Enabled = !busy;
            cmbDevice.Enabled = !busy;
            tbRotation.Enabled = _arEnabled && !busy && !_vtonActive;
            tbOffsetX.Enabled = !busy;
            tbOffsetY.Enabled = !busy;
            tbScale.Enabled = !busy;
            chkSkeleton.Enabled = !busy;
            cmbMode.Enabled = !busy;
            chkVton.Enabled = !busy && !_arEnabled && !_vtonActive;

            btnTryOn.Text = (_arEnabled || _vtonActive)
                ? "关闭实时贴合"
                : (busy ? "处理中..." : "开启实时贴合");
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        // ==================== 辅助 ====================

        /// <summary>PictureBox(Zoom) 里图像实际显示的区域（客户端坐标）。</summary>
        private static Rectangle GetImageDisplayRect(PictureBox box, Size imageSize)
        {
            if (imageSize.Width <= 0 || imageSize.Height <= 0) return Rectangle.Empty;

            Size client = box.ClientSize;
            float scale = Math.Min(
                (float)client.Width / imageSize.Width,
                (float)client.Height / imageSize.Height);

            int width = (int)Math.Round(imageSize.Width * scale);
            int height = (int)Math.Round(imageSize.Height * scale);
            return new Rectangle((client.Width - width) / 2, (client.Height - height) / 2, width, height);
        }

        /// <summary>客户端坐标 → 图像像素坐标。</summary>
        private static bool TryClientToImage(PictureBox box, Point clientPoint, out PointF imagePoint)
        {
            imagePoint = PointF.Empty;

            Image image = box.Image;
            if (image == null) return false;

            Size size = image.Size;
            Rectangle display = GetImageDisplayRect(box, size);
            if (display.Width <= 0 || display.Height <= 0) return false;

            imagePoint = new PointF(
                (clientPoint.X - display.X) * (float)size.Width / display.Width,
                (clientPoint.Y - display.Y) * (float)size.Height / display.Height);
            return true;
        }

        private static void DisposeBitmap(ref Bitmap bmp)
        {
            if (bmp == null) return;
            try { bmp.Dispose(); } catch { }
            bmp = null;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
