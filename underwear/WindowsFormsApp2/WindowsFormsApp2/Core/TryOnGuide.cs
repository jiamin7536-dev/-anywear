using System;
using System.Drawing;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 人体引导框（Human Outline UI）的坐标基准。
    ///
    /// 画面中央固定一个标准「头部圆形 + 肩部弧线」轮廓：
    ///   - 头部圆形：给人脸套框，判断距离是否合适
    ///   - 肩线 / 脖子基准线：服装的衣领顶端与宽度都以它为基准
    ///
    /// 服装尺寸不再由识别框直接放大，而是绑定到这里，所以画面不会忽大忽小。
    /// </summary>
    public struct TryOnGuide
    {
        /// <summary>引导框水平中心（画面像素）。</summary>
        public float CenterX;

        /// <summary>头部圆心 Y。</summary>
        public float HeadCenterY;

        /// <summary>头部圆形半径。</summary>
        public float HeadRadius;

        /// <summary>脖子基准线 Y：衣领顶端与肩部弧线的凹口都对齐这条线。</summary>
        public float NeckY;

        /// <summary>肩宽的一半：服装宽度按它计算。</summary>
        public float ShoulderHalfWidth;

        /// <summary>标准人脸框宽度（约等于头宽的 0.68），用于判断人物远近是否合适。</summary>
        public float FaceRefWidth;

        /// <summary>按画面尺寸生成居中的引导框。</summary>
        public static TryOnGuide For(System.Drawing.Size frame)
        {
            float w = frame.Width;
            float h = frame.Height;

            float headRadius = Math.Min(w * 0.105f, h * 0.145f);
            float centerX = w * 0.5f;
            float headCenterY = h * 0.235f;

            return new TryOnGuide
            {
                CenterX = centerX,
                HeadCenterY = headCenterY,
                HeadRadius = headRadius,
                NeckY = headCenterY + headRadius * 1.45f,
                ShoulderHalfWidth = headRadius * 2.5f,
                FaceRefWidth = headRadius * 1.35f
            };
        }

        /// <summary>人脸是否落在引导框内（位置居中 + 远近合适）。</summary>
        public bool Matches(AutoFitEstimator.FaceBox face)
        {
            if (face.Width <= 0f) return false;

            float faceCenterY = face.Bottom - face.Height * 0.5f;

            if (Math.Abs(face.CenterX - CenterX) > HeadRadius * 0.95f) return false;
            if (Math.Abs(faceCenterY - HeadCenterY) > HeadRadius * 1.25f) return false;

            // 人脸框宽度需与引导框匹配，避免太近（衣服显小）或太远（衣服显大）
            float ratio = face.Width / FaceRefWidth;
            return ratio >= 0.70f && ratio <= 1.45f;
        }
    }
}
