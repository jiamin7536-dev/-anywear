using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 服装抠图：把纯白/浅色或纯黑/深色背景变成透明，只保留衣服本体，并裁掉四周空白。
    ///
    /// 做法：先从四条边采样估计背景色；背景为浅色（平均亮度 ≥190）或深色（平均亮度 ≤55）时才处理；
    /// 然后从边缘做「容差泛洪填充」，只清除与边缘连通且颜色接近背景的像素，
    /// 这样衣服内部的白色图案（logo、白色衣身）不会被误删。
    ///
    /// 若源图本身已经带 alpha（已抠好的 PNG），直接使用其透明度，不再按背景色二次判断，
    /// 避免把与透明边相邻的深色衣物误删。
    /// </summary>
    public static class ClothingCutout
    {
        /// <summary>与背景色的最大单通道差。</summary>
        private const int ColorTolerance = 48;

        /// <summary>浅色背景：只有足够亮的像素才允许当作背景，避免吃掉深色衣服。</summary>
        private const int MinBackgroundBrightness = 185;

        /// <summary>判定为浅色背景所需的平均亮度。</summary>
        private const int LightBackgroundThreshold = 190;

        /// <summary>判定为深色（纯黑）背景所需的平均亮度上限。</summary>
        private const int DarkBackgroundThreshold = 55;

        /// <summary>深色背景：三个通道都不超过此值才允许当作背景，避免吃掉浅色衣物。</summary>
        private const int MaxDarkPixelBrightness = 60;

        public static Bitmap Create(Bitmap source)
        {
            if (source == null) throw new ArgumentNullException("source");

            var working = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(working))
            {
                // SourceCopy：连同源图 alpha 一起拷贝，JPEG 等无 alpha 的图会被当作不透明
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            }

            // 源图已带透明通道（透明 PNG）：alpha 就是最终结果，只需裁剪空白边
            if (HasTransparency(working))
            {
                Bitmap transparentTrimmed = Trim(working);
                if (transparentTrimmed == null)
                {
                    if (!ReferenceEquals(transparentTrimmed, working)) working.Dispose();
                    return ToOpaque(source);
                }
                if (!ReferenceEquals(transparentTrimmed, working)) working.Dispose();
                return transparentTrimmed;
            }

            bool cut = RemoveBackground(working);

            Bitmap trimmed = Trim(working);
            if (trimmed == null)
            {
                // 全图都被判成背景：说明这张图不适合抠图，退回不透明原图
                if (!ReferenceEquals(trimmed, working)) working.Dispose();
                return ToOpaque(source);
            }

            if (!ReferenceEquals(trimmed, working)) working.Dispose();

            // 抠图失败（没有真正去掉任何像素）也接受，至少是裁剪后的图
            GC.KeepAlive(cut);
            return trimmed;
        }

        private static Bitmap ToOpaque(Bitmap source)
        {
            var bmp = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
            }
            return bmp;
        }

        // ==================== 背景去除 ====================

        /// <summary>返回是否执行了背景去除（浅色或深色背景）。</summary>
        private static bool RemoveBackground(Bitmap bmp)
        {
            int width = bmp.Width;
            int height = bmp.Height;
            var rect = new Rectangle(0, 0, width, height);

            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var buffer = new byte[stride * height];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);

                int bgR, bgG, bgB;
                bool dark;
                if (!TryEstimateBackground(buffer, stride, width, height, out bgR, out bgG, out bgB, out dark))
                    return false;

                var visited = new bool[width * height];
                var queue = new Queue<int>(width * 2 + height * 2);

                Action<int, int> push = (x, y) =>
                {
                    int index = y * width + x;
                    if (visited[index]) return;
                    if (!IsBackgroundLike(buffer, stride, x, y, bgR, bgG, bgB, dark)) return;
                    visited[index] = true;
                    queue.Enqueue(index);
                };

                for (int x = 0; x < width; x++)
                {
                    push(x, 0);
                    push(x, height - 1);
                }
                for (int y = 0; y < height; y++)
                {
                    push(0, y);
                    push(width - 1, y);
                }

                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    int x = index % width;
                    int y = index / width;

                    buffer[y * stride + x * 4 + 3] = 0; // alpha = 0

                    if (x > 0) push(x - 1, y);
                    if (x < width - 1) push(x + 1, y);
                    if (y > 0) push(x, y - 1);
                    if (y < height - 1) push(x, y + 1);
                }

                Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
                return true;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static bool IsBackgroundLike(
            byte[] buffer, int stride, int x, int y, int bgR, int bgG, int bgB, bool dark)
        {
            int o = y * stride + x * 4;
            int b = buffer[o];
            int g = buffer[o + 1];
            int r = buffer[o + 2];

            if (dark)
            {
                // 深色背景：只有整体足够暗的像素才可能是背景，避免吃掉浅色衣服
                if (Math.Max(r, Math.Max(g, b)) > MaxDarkPixelBrightness) return false;
            }
            else
            {
                // 浅色背景：只有足够亮的像素才可能是背景，避免吃掉深色衣服
                if (Math.Min(r, Math.Min(g, b)) < MinBackgroundBrightness) return false;
            }

            return Math.Abs(r - bgR) <= ColorTolerance
                && Math.Abs(g - bgG) <= ColorTolerance
                && Math.Abs(b - bgB) <= ColorTolerance;
        }

        /// <summary>从四条边估计背景色，并判断是浅色背景还是深色（纯黑）背景。</summary>
        private static bool TryEstimateBackground(
            byte[] buffer, int stride, int width, int height,
            out int bgR, out int bgG, out int bgB, out bool dark)
        {
            long sumR = 0, sumG = 0, sumB = 0;
            int count = 0;

            for (int x = 0; x < width; x += 2)
            {
                Accumulate(buffer, stride, x, 0, ref sumR, ref sumG, ref sumB, ref count);
                Accumulate(buffer, stride, x, height - 1, ref sumR, ref sumG, ref sumB, ref count);
            }
            for (int y = 0; y < height; y += 2)
            {
                Accumulate(buffer, stride, 0, y, ref sumR, ref sumG, ref sumB, ref count);
                Accumulate(buffer, stride, width - 1, y, ref sumR, ref sumG, ref sumB, ref count);
            }

            bgR = bgG = bgB = 0;
            dark = false;
            if (count == 0) return false;

            bgR = (int)(sumR / count);
            bgG = (int)(sumG / count);
            bgB = (int)(sumB / count);

            int min = Math.Min(bgR, Math.Min(bgG, bgB));
            int max = Math.Max(bgR, Math.Max(bgG, bgB));

            // 浅色（纯白/浅灰）背景
            if (min >= LightBackgroundThreshold) return true;

            // 深色（纯黑/深灰）背景
            if (max <= DarkBackgroundThreshold)
            {
                dark = true;
                return true;
            }

            return false;
        }

        /// <summary>源图是否已经带有真实透明像素（已抠好的透明 PNG）。</summary>
        private static bool HasTransparency(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var buffer = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);

                for (int y = 0; y < bmp.Height; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        if (buffer[row + x * 4 + 3] < 250) return true;
                    }
                }
                return false;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static void Accumulate(
            byte[] buffer, int stride, int x, int y,
            ref long sumR, ref long sumG, ref long sumB, ref int count)
        {
            int o = y * stride + x * 4;
            sumB += buffer[o];
            sumG += buffer[o + 1];
            sumR += buffer[o + 2];
            count++;
        }

        // ==================== 裁剪透明边 ====================

        /// <summary>按非透明像素范围裁剪；全透明时返回 null。</summary>
        private static Bitmap Trim(Bitmap bmp)
        {
            int width = bmp.Width;
            int height = bmp.Height;
            var rect = new Rectangle(0, 0, width, height);

            int minX = width, minY = height, maxX = -1, maxY = -1;

            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var buffer = new byte[stride * height];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);

                for (int y = 0; y < height; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = 0; x < width; x++)
                    {
                        if (buffer[rowOffset + x * 4 + 3] <= 8) continue;

                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            if (maxX < minX || maxY < minY) return null;

            var crop = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
            if (crop == rect) return bmp;

            return bmp.Clone(crop, PixelFormat.Format32bppArgb);
        }
    }
}
