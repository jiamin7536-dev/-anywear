using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using OpenCvSharp;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 全局位移估计（Farneback 稠密光流的中位数）。
    ///
    /// 仅在 Haar 人脸检测失败时启用：用画面整体运动量平移上一次的人脸框，
    /// 让服装在「识别暂时丢失」的短时间内继续跟着人走，而不是钉在原地。
    ///
    /// 只在检测线程（单任务、串行）里调用，内部状态不需要额外加锁。
    /// </summary>
    public sealed class MotionDriftEstimator : IDisposable
    {
        /// <summary>光流计算分辨率：越小越快，128×96 对上半身位移估计足够。</summary>
        private const int FlowWidth = 128;
        private const int FlowHeight = 96;

        /// <summary>只统计「真的在动」的像素，静止背景不会把位移压成 0。</summary>
        private const float MotionThreshold = 0.35f;

        /// <summary>运动像素少于该数量时认为画面基本静止，返回零位移。</summary>
        private const int MinMotionPixels = 16;

        /// <summary>只统计画面上部区域（约上半身），避免下半身杂物干扰。</summary>
        private const double UpperBandRatio = 0.78;

        private Mat _prevGray;

        /// <summary>
        /// 输入当前帧，返回相对上一帧的中位位移（原始画面像素）。
        /// 首帧或画面几乎静止时返回 (0, 0)。
        /// </summary>
        public PointF Update(Bitmap frame)
        {
            if (frame == null) return PointF.Empty;

            PointF drift = PointF.Empty;
            try
            {
                using (Mat gray = ToGraySmall(frame))
                {
                    if (_prevGray == null || _prevGray.Size() != gray.Size())
                    {
                        ReplacePrev(gray);
                        return PointF.Empty;
                    }

                    using (var flow = new Mat())
                    {
                        Cv2.CalcOpticalFlowFarneback(
                            _prevGray, gray, flow,
                            0.5, 3, 15, 3, 5, 1.2, OpticalFlowFlags.None);

                        drift = MedianMotion(flow, frame.Width, frame.Height);
                    }

                    ReplacePrev(gray);
                }
            }
            catch
            {
                // 光流失败只影响兜底质量，不影响主流程
            }

            return drift;
        }

        /// <summary>丢弃历史参考帧（重新开始追踪时调用）。</summary>
        public void Reset()
        {
            try
            {
                if (_prevGray != null)
                {
                    _prevGray.Dispose();
                    _prevGray = null;
                }
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            Reset();
        }

        // ==================== 内部实现 ====================

        private void ReplacePrev(Mat gray)
        {
            Mat old = _prevGray;
            _prevGray = gray.Clone();
            if (old != null)
            {
                try { old.Dispose(); } catch { }
            }
        }

        private static Mat ToGraySmall(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            using (Bitmap copy = bmp.Clone(rect, PixelFormat.Format24bppRgb))
            {
                BitmapData data = copy.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    using (Mat view = Mat.FromPixelData(
                        bmp.Height, bmp.Width, MatType.CV_8UC3, data.Scan0, (long)data.Stride))
                    using (var small = new Mat())
                    {
                        Cv2.Resize(view, small, new OpenCvSharp.Size(FlowWidth, FlowHeight),
                            0, 0, InterpolationFlags.Area);

                        var gray = new Mat();
                        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
                        return gray;
                    }
                }
                finally
                {
                    copy.UnlockBits(data);
                }
            }
        }

        /// <summary>统计运动像素的水平 / 垂直中位位移，并折算回原始画面尺度。</summary>
        private static PointF MedianMotion(Mat flow, int frameWidth, int frameHeight)
        {
            int bandHeight = (int)(FlowHeight * UpperBandRatio);
            var xs = new List<float>(FlowWidth * bandHeight / 4);
            var ys = new List<float>(FlowWidth * bandHeight / 4);

            var indexer = flow.GetGenericIndexer<Vec2f>();
            for (int y = 0; y < bandHeight; y += 2)
            {
                for (int x = 0; x < FlowWidth; x += 2)
                {
                    Vec2f v = indexer[y, x];
                    float magnitude = (float)Math.Sqrt(v.Item0 * v.Item0 + v.Item1 * v.Item1);
                    if (magnitude <= MotionThreshold) continue;

                    xs.Add(v.Item0);
                    ys.Add(v.Item1);
                }
            }

            if (xs.Count < MinMotionPixels) return PointF.Empty;

            float scaleX = frameWidth / (float)FlowWidth;
            float scaleY = frameHeight / (float)FlowHeight;
            return new PointF(Median(xs) * scaleX, Median(ys) * scaleY);
        }

        private static float Median(List<float> values)
        {
            values.Sort();
            int middle = values.Count / 2;
            if ((values.Count & 1) == 1) return values[middle];
            return (values[middle - 1] + values[middle]) * 0.5f;
        }
    }
}
