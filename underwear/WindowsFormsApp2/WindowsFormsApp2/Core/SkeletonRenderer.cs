using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// OpenPose / COCO 风格的骨架绘制：彩色关节点、分色骨骼连线、绿色人体包围框。
    /// 全部使用进程级复用的 Pen / Brush / Font，绘制过程零分配。
    /// </summary>
    public static class SkeletonRenderer
    {
        private const float KeyRadius = 4.5f;
        private const float MinBoneConfidence = 0.20f;

        private sealed class BoneDef
        {
            public string A;
            public string B;
            public Pen Pen;
        }

        // ===== 分色骨骼（参考 OpenPose 配色）=====
        private static readonly BoneDef[] Bones =
        {
            NewBone(SkeletonPose.Neck, SkeletonPose.Nose, Color.FromArgb(255, 90, 90)),
            NewBone(SkeletonPose.Neck, SkeletonPose.LShoulder, Color.FromArgb(255, 150, 0)),
            NewBone(SkeletonPose.Neck, SkeletonPose.RShoulder, Color.FromArgb(255, 200, 0)),
            NewBone(SkeletonPose.Neck, SkeletonPose.MidHip, Color.FromArgb(235, 80, 235)),
            NewBone(SkeletonPose.LShoulder, SkeletonPose.LElbow, Color.FromArgb(0, 220, 120)),
            NewBone(SkeletonPose.RShoulder, SkeletonPose.RElbow, Color.FromArgb(0, 190, 160)),
            NewBone(SkeletonPose.LElbow, SkeletonPose.LWrist, Color.FromArgb(0, 220, 230)),
            NewBone(SkeletonPose.RElbow, SkeletonPose.RWrist, Color.FromArgb(90, 150, 255)),
            NewBone(SkeletonPose.MidHip, SkeletonPose.LHip, Color.FromArgb(150, 110, 255)),
            NewBone(SkeletonPose.MidHip, SkeletonPose.RHip, Color.FromArgb(120, 140, 255)),
            NewBone(SkeletonPose.LHip, SkeletonPose.LKnee, Color.FromArgb(0, 230, 170)),
            NewBone(SkeletonPose.RHip, SkeletonPose.RKnee, Color.FromArgb(0, 200, 200)),
            NewBone(SkeletonPose.LKnee, SkeletonPose.LAnkle, Color.FromArgb(120, 255, 120)),
            NewBone(SkeletonPose.RKnee, SkeletonPose.RAnkle, Color.FromArgb(180, 240, 90)),
        };

        private static readonly Pen BBoxPen = NewPen(Color.FromArgb(255, 60, 220, 60), 2f);

        private static readonly SolidBrush BBoxFill =
            new SolidBrush(Color.FromArgb(28, 60, 220, 60));

        private static readonly SolidBrush NeckBrush = new SolidBrush(Color.FromArgb(255, 235, 200, 0));
        private static readonly SolidBrush NoseBrush = new SolidBrush(Color.FromArgb(255, 255, 90, 90));
        private static readonly SolidBrush ShoulderBrush = new SolidBrush(Color.FromArgb(255, 255, 150, 0));
        private static readonly SolidBrush ElbowBrush = new SolidBrush(Color.FromArgb(255, 0, 210, 140));
        private static readonly SolidBrush WristBrush = new SolidBrush(Color.FromArgb(255, 80, 200, 255));
        private static readonly SolidBrush HipBrush = new SolidBrush(Color.FromArgb(255, 170, 120, 255));
        private static readonly SolidBrush KneeBrush = new SolidBrush(Color.FromArgb(255, 90, 230, 200));
        private static readonly SolidBrush AnkleBrush = new SolidBrush(Color.FromArgb(255, 190, 245, 110));

        private static readonly SolidBrush LabelBackBrush = new SolidBrush(Color.FromArgb(165, 0, 0, 0));
        private static readonly SolidBrush LabelBrush = new SolidBrush(Color.White);
        private static readonly Font LabelFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        private static readonly Font StatusFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        private static readonly Pen LabelOutlinePen = new Pen(Color.FromArgb(200, 20, 20, 20), 1f);

        private static BoneDef NewBone(string a, string b, Color color)
        {
            return new BoneDef { A = a, B = b, Pen = NewPen(color, 2.4f) };
        }

        private static Pen NewPen(Color color, float width)
        {
            return new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        }

        /// <summary>直接在 Bitmap 上绘制（V-TON 合成帧叠加用），内部释放 Graphics。</summary>
        public static void DrawOn(Bitmap canvas, SkeletonPose pose)
        {
            if (canvas == null || pose == null) return;
            using (Graphics g = Graphics.FromImage(canvas))
            {
                Draw(g, pose, canvas.Size);
            }
        }

        public static void Draw(Graphics g, SkeletonPose pose, Size frameSize)
        {
            if (g == null || pose == null) return;

            SmoothingMode oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 1) 绿色人体包围框
            if (pose.BBox.Width > 4f && pose.BBox.Height > 4f)
            {
                g.FillRectangle(BBoxFill, pose.BBox);
                g.DrawRectangle(BBoxPen,
                    pose.BBox.X, pose.BBox.Y, pose.BBox.Width, pose.BBox.Height);
            }

            // 2) 分色骨骼连线（任一端置信度不足就不画）
            foreach (BoneDef bone in Bones)
            {
                PoseKeypoint from, to;
                if (!pose.TryGet(bone.A, out from) || !pose.TryGet(bone.B, out to)) continue;
                if (from.Confidence < MinBoneConfidence || to.Confidence < MinBoneConfidence) continue;
                g.DrawLine(bone.Pen, from.Point, to.Point);
            }

            // 3) 关节点圆圈
            DrawJoint(g, pose, SkeletonPose.Nose, NoseBrush);
            DrawJoint(g, pose, SkeletonPose.Neck, NeckBrush);
            DrawJoint(g, pose, SkeletonPose.LShoulder, ShoulderBrush);
            DrawJoint(g, pose, SkeletonPose.RShoulder, ShoulderBrush);
            DrawJoint(g, pose, SkeletonPose.LElbow, ElbowBrush);
            DrawJoint(g, pose, SkeletonPose.RElbow, ElbowBrush);
            DrawJoint(g, pose, SkeletonPose.LWrist, WristBrush);
            DrawJoint(g, pose, SkeletonPose.RWrist, WristBrush);
            DrawJoint(g, pose, SkeletonPose.MidHip, HipBrush);
            DrawJoint(g, pose, SkeletonPose.LHip, HipBrush);
            DrawJoint(g, pose, SkeletonPose.RHip, HipBrush);
            DrawJoint(g, pose, SkeletonPose.LKnee, KneeBrush);
            DrawJoint(g, pose, SkeletonPose.RKnee, KneeBrush);
            DrawJoint(g, pose, SkeletonPose.LAnkle, AnkleBrush);
            DrawJoint(g, pose, SkeletonPose.RAnkle, AnkleBrush);

            // 4) 关键部位名称（只标注躯干，避免画面太乱）
            DrawLabel(g, pose, SkeletonPose.Neck, "颈");
            DrawLabel(g, pose, SkeletonPose.LShoulder, "左肩");
            DrawLabel(g, pose, SkeletonPose.RShoulder, "右肩");
            DrawLabel(g, pose, SkeletonPose.MidHip, "髋");

            // 5) 状态行
            DrawStatus(g, pose, frameSize);

            g.SmoothingMode = oldSmoothing;
        }

        private static void DrawJoint(Graphics g, SkeletonPose pose, string name, SolidBrush brush)
        {
            PoseKeypoint keypoint;
            if (!pose.TryGet(name, out keypoint)) return;

            var rect = new RectangleF(
                keypoint.X - KeyRadius, keypoint.Y - KeyRadius,
                KeyRadius * 2f, KeyRadius * 2f);

            g.FillEllipse(brush, rect);
            g.DrawEllipse(LabelOutlinePen, rect);
        }

        private static void DrawLabel(Graphics g, SkeletonPose pose, string name, string text)
        {
            PoseKeypoint keypoint;
            if (!pose.TryGet(name, out keypoint)) return;

            SizeF size = g.MeasureString(text, LabelFont);
            float x = keypoint.X + KeyRadius + 3f;
            float y = keypoint.Y - size.Height - 2f;

            g.FillRectangle(LabelBackBrush, x, y, size.Width + 6f, size.Height + 2f);
            g.DrawString(text, LabelFont, LabelBrush, x + 3f, y + 1f);
        }

        private static void DrawStatus(Graphics g, SkeletonPose pose, Size frameSize)
        {
            string source = string.IsNullOrEmpty(pose.Source) ? "python" : pose.Source;
            string text = string.Format(
                "骨架({0})：{1}/15 点 | 肩角 {2:F1}°{3}",
                source,
                pose.CountValid(0.20f),
                pose.ShoulderAngleDeg,
                pose.Stale ? " | 沿用上一帧" : string.Empty);

            SizeF size = g.MeasureString(text, StatusFont);
            g.FillRectangle(LabelBackBrush, 8f, 8f, size.Width + 12f, size.Height + 4f);
            g.DrawString(text, StatusFont, LabelBrush, 14f, 10f);
        }
    }
}
