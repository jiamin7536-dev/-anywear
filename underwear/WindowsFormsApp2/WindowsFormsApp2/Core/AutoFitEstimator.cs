using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using OpenCvSharp;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 实时人脸检测（方案 A：纯 C# / OpenCV Haar 级联）。
    ///
    /// 每帧只负责回答「脸在哪、多大」，输出 FaceBox；
    /// 服装的位置与比例由 <see cref="TryOnGuide"/> 的引导框决定，
    /// 不再根据识别框盲目放大，避免画面忽大忽小。
    ///
    /// 想换成方案 B（MediaPipe 肩膀关键点）时，只要用同样的 FaceBox
    /// （或再加一组肩点）替换 TryDetectFace 的实现即可，界面层无需改动。
    /// </summary>
    public static class AutoFitEstimator
    {
        private const string CascadeRelativePath = @"data\haarcascade_frontalface_default.xml";

        private static readonly object ClassifierLock = new object();
        private static CascadeClassifier _classifier;
        private static bool _classifierLoaded;

        /// <summary>人脸框（人像像素坐标）。Bottom 为脸框下沿，约等于下巴位置。</summary>
        public struct FaceBox
        {
            public float CenterX;
            public float Bottom;
            public float Width;
            public float Height;
        }

        /// <summary>检测画面中最大的一张人脸；失败返回 false。</summary>
        public static bool TryDetectFace(Bitmap person, out FaceBox face)
        {
            float centerX, bottom, width, height;
            bool found = TryDetectLargestFace(person, out centerX, out bottom, out width, out height);

            face = new FaceBox
            {
                CenterX = centerX,
                Bottom = bottom,
                Width = width,
                Height = height
            };
            return found;
        }

        // ==================== Haar 人脸检测 ====================

        private static bool TryDetectLargestFace(
            Bitmap person,
            out float centerX,
            out float bottom,
            out float faceWidth,
            out float faceHeight)
        {
            centerX = 0f;
            bottom = 0f;
            faceWidth = 0f;
            faceHeight = 0f;

            CascadeClassifier classifier = GetClassifier();
            if (classifier == null) return false;

            try
            {
                using (Mat bgr = BitmapToMat(person))
                using (var gray = new Mat())
                {
                    Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);

                    // 直方图均衡对偏暗的画面更稳，但对高对比/纯色背景反而会漏检，
                    // 所以先用均衡图检测，没有结果再用原灰度图兜一次。
                    Rect[] faces;
                    using (var equalized = new Mat())
                    {
                        Cv2.EqualizeHist(gray, equalized);
                        faces = classifier.DetectMultiScale(equalized, 1.1, 5);
                    }
                    if (faces == null || faces.Length == 0)
                        faces = classifier.DetectMultiScale(gray, 1.1, 5);
                    if (faces == null || faces.Length == 0) return false;

                    Rect best = faces[0];
                    foreach (Rect face in faces)
                    {
                        if ((long)face.Width * face.Height > (long)best.Width * best.Height)
                            best = face;
                    }

                    if (best.Width < 24) return false;

                    centerX = best.X + best.Width / 2f;
                    bottom = best.Y + best.Height;
                    faceWidth = best.Width;
                    faceHeight = best.Height;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static CascadeClassifier GetClassifier()
        {
            lock (ClassifierLock)
            {
                if (_classifierLoaded) return _classifier;
                _classifierLoaded = true;

                try
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, CascadeRelativePath);
                    if (File.Exists(path))
                    {
                        var classifier = new CascadeClassifier(path);
                        if (!classifier.Empty())
                            _classifier = classifier;
                    }
                }
                catch
                {
                    _classifier = null;
                }

                return _classifier;
            }
        }

        /// <summary>Bitmap -> OpenCV Mat（24 位 BGR，独立拷贝）。</summary>
        private static Mat BitmapToMat(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            using (Bitmap copy = bmp.Clone(rect, PixelFormat.Format24bppRgb))
            {
                BitmapData data = copy.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    using (Mat view = Mat.FromPixelData(bmp.Height, bmp.Width, MatType.CV_8UC3, data.Scan0, (long)data.Stride))
                    {
                        return view.Clone();
                    }
                }
                finally
                {
                    copy.UnlockBits(data);
                }
            }
        }
    }
}
