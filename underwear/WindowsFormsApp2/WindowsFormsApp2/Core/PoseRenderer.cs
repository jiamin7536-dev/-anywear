using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 骨架调试线绘制（纯 GDI+，.NET Framework 4.8 兼容）。
    ///
    /// 所有 Pen / Brush / Font 都是进程级复用对象，绘制过程中零分配，
    /// 不会因为每帧 new 出大量 GDI 句柄导致内存上涨。
    /// 只在 UI 线程调用（与 PictureBox 绘制同线程），因此无需加锁。
    /// </summary>
    public static class PoseRenderer
    {
        private const float KeyRadius = 4.5f;

        private static readonly Pen ShoulderPen =
            CreatePen(Color.FromArgb(255, 0, 230, 160), 2f, DashStyle.Solid);

        private static readonly Pen SpinePen =
            CreatePen(Color.FromArgb(255, 255, 205, 0), 2f, DashStyle.Solid);

        private static readonly Pen HipPen =
            CreatePen(Color.FromArgb(255, 130, 170, 255), 2f, DashStyle.Dash);

        private static readonly SolidBrush KeyBrush =
            new SolidBrush(Color.FromArgb(255, 255, 80, 80));

        private static readonly SolidBrush ShoulderBrush =
            new SolidBrush(Color.FromArgb(255, 0, 230, 160));

        private static readonly SolidBrush NeckBrush =
            new SolidBrush(Color.FromArgb(255, 255, 205, 0));

        private static readonly SolidBrush HipBrush =
            new SolidBrush(Color.FromArgb(255, 130, 170, 255));

        private static readonly SolidBrush LabelBackBrush =
            new SolidBrush(Color.FromArgb(165, 0, 0, 0));

        private static readonly SolidBrush LabelBrush =
            new SolidBrush(Color.White);

        private static readonly Font LabelFont =
            new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);

        private static readonly Font StatusFont =
            new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);

        private static Pen CreatePen(Color color, float width, DashStyle style)
        {
            var pen = new Pen(color, width);
            pen.DashStyle = style;
            return pen;
        }

        /// <summary>把骨架画到画布上（内部创建并释放 Graphics 与画布位图无关）。</summary>
        public static void DrawOn(Bitmap canvas, UpperBodyPose pose)
        {
            if (canvas == null || pose == null || !pose.Visible) return;

            using (Graphics g = Graphics.FromImage(canvas))
            {
                Draw(g, pose, canvas.Size);
            }
        }

        /// <summary>
        /// 绘制骨架：左右肩连线、颈→肩线中点→躯干中线、躯干→髋部连线，
        /// 以及关键点圆点与名称、左上角状态标注。
        /// </summary>
        public static void Draw(Graphics g, UpperBodyPose pose, Size frameSize)
        {
            if (g == null || pose == null || !pose.Visible) return;

            SmoothingMode oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            PointF neck = pose.Neck;
            PointF shoulderCenter = pose.ShoulderCenter;
            PointF chest = pose.Chest;
            PointF leftShoulder = pose.LeftShoulder;
            PointF rightShoulder = pose.RightShoulder;

            // 1) 左右肩连线
            g.DrawLine(ShoulderPen, leftShoulder, rightShoulder);

            // 2) 颈 → 肩线中点 → 胸膛（脊柱中线）
            g.DrawLine(SpinePen, neck, shoulderCenter);
            g.DrawLine(SpinePen, shoulderCenter, chest);

            // 3) 躯干 → 髋部（推算值用虚线 + 空心点标注）
            Pen hipPen = pose.HipsEstimated ? HipPen : ShoulderPen;
            g.DrawLine(hipPen, chest, new PointF(pose.CenterX, pose.HipY));
            if (pose.HipsVisible)
                g.DrawLine(hipPen, pose.LeftHip, pose.RightHip);

            // 4) 关键点 + 名称
            DrawKey(g, neck, NeckBrush, false);
            DrawKey(g, leftShoulder, ShoulderBrush, false);
            DrawKey(g, rightShoulder, ShoulderBrush, false);
            DrawKey(g, chest, KeyBrush, false);

            DrawLabel(g, neck, "颈");
            DrawLabel(g, leftShoulder, "左肩");
            DrawLabel(g, rightShoulder, "右肩");
            DrawLabel(g, chest, "胸");

            if (pose.HipsVisible)
            {
                DrawKey(g, pose.LeftHip, HipBrush, pose.HipsEstimated);
                DrawKey(g, pose.RightHip, HipBrush, pose.HipsEstimated);
                DrawLabel(g, pose.LeftHip, pose.HipsEstimated ? "左髋(推)" : "左髋");
                DrawLabel(g, pose.RightHip, pose.HipsEstimated ? "右髋(推)" : "右髋");
            }

            // 5) 左上角状态标注
            DrawStatus(g, pose);

            g.SmoothingMode = oldSmoothing;
        }

        private static void DrawKey(Graphics g, PointF point, SolidBrush brush, bool hollow)
        {
            var rect = new RectangleF(
                point.X - KeyRadius,
                point.Y - KeyRadius,
                KeyRadius * 2f,
                KeyRadius * 2f);

            if (hollow)
            {
                using (var ring = new Pen(brush.Color, 1.6f))
                    g.DrawEllipse(ring, rect);
            }
            else
            {
                g.FillEllipse(brush, rect);
                using (var outline = new Pen(Color.FromArgb(220, 20, 20, 20), 1f))
                    g.DrawEllipse(outline, rect);
            }
        }

        private static void DrawLabel(Graphics g, PointF point, string text)
        {
            SizeF size = g.MeasureString(text, LabelFont);
            float x = point.X + KeyRadius + 3f;
            float y = point.Y - size.Height - 2f;

            var back = new RectangleF(x, y, size.Width + 6f, size.Height + 2f);
            g.FillRectangle(LabelBackBrush, back);
            g.DrawString(text, LabelFont, LabelBrush, x + 3f, y + 1f);
        }

        private static void DrawStatus(Graphics g, UpperBodyPose pose)
        {
            string text = string.Format("骨架：人脸几何估算 | 肩宽 {0:F0}px | 置信度 {1:F0}%{2}",
                pose.ShoulderWidth,
                pose.Confidence * 100f,
                pose.HipsEstimated ? " | 髋部：推算" : string.Empty);

            SizeF size = g.MeasureString(text, StatusFont);
            var back = new RectangleF(8f, 8f, size.Width + 12f, size.Height + 4f);

            g.FillRectangle(LabelBackBrush, back);
            g.DrawString(text, StatusFont, LabelBrush, 14f, 10f);
        }
    }
}
