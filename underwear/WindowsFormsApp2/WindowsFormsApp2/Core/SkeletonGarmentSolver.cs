using System;
using System.Drawing;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 服装挂载变换：以「顶边中点」为锚（衣领中心），附带宽度与旋转角。
    /// 绘制时先平移到 TopCenter，再按 AngleDeg 旋转，最后左移半个衣宽。
    /// </summary>
    public struct GarmentPlacement
    {
        public PointF TopCenter;   // 衣领中心（服装顶边中点，画面像素）
        public float Width;        // 服装绘制宽度（像素）
        public float AngleDeg;     // 旋转角（度，顺时针为正，与左右肩连线角度一致）
        public bool Valid;
    }

    /// <summary>一帧骨架的动作识别结果（抬手 / 张开手臂 / 髋部摆动 / 裙摆区域）。</summary>
    public sealed class SkeletonAction
    {
        public float LeftElbowAngleDeg = 180f;
        public float RightElbowAngleDeg = 180f;
        public bool LeftArmRaised;
        public bool RightArmRaised;
        public bool ArmsSpread;
        public float HipSwayPx;        // 髋部中点相对上一帧的横向位移
        public float SwayDeg;          // 由髋部相对脚踝的偏移换算出的裙摆倾斜角
        public RectangleF SkirtRegion; // 下装 / 裙摆区域（髋 → 膝/踝）
        public bool SkirtValid;
    }

    /// <summary>
    /// 基于骨架关键点解算服装位置（替代「人脸框 + 经验倍率」的估算）：
    ///   衣领中心  = 颈部（Neck）沿 neck → MidHip 方向轻微下沉；
    ///   服装宽度  = 左右肩距离 × 系数 × 躯干比例；
    ///   旋转角    = 左右肩连线角度（单肩缺失时用躯干倾斜角兜底）。
    /// </summary>
    public static class SkeletonGarmentSolver
    {
        private const float MinShoulderWidth = 12f;

        /// <summary>
        /// 解算上衣挂载变换。
        /// </summary>
        /// <param name="pose">当前帧骨架。</param>
        /// <param name="widthRatio">服装宽度相对肩宽的倍率（默认 1.05，衣服略宽松）。</param>
        public static GarmentPlacement SolveUpper(SkeletonPose pose, float widthRatio)
        {
            var placement = new GarmentPlacement();
            if (pose == null) return placement;

            PointF neck = pose.NeckPoint;
            if (neck.IsEmpty) return placement;

            // 1) 肩宽基准：左右肩距离；肩点不可用时退化为包围框宽度
            float shoulderWidth = pose.ShoulderWidth;
            if (shoulderWidth < MinShoulderWidth)
            {
                if (pose.BBox.Width > MinShoulderWidth) shoulderWidth = pose.BBox.Width * 0.55f;
                else return placement;
            }

            // 2) 躯干长度：颈部 → 髋部中点；髋不可用时按肩宽比例推算
            PointF hip = pose.MidHipPoint;
            float torso = pose.TorsoLength;
            if (torso < 1f) torso = shoulderWidth * 0.90f;

            // 3) 躯干方向：用于把衣领中心轻微下沉到锁骨下方
            PointF dir;
            if (!hip.IsEmpty)
                dir = Normalize(new PointF(hip.X - neck.X, hip.Y - neck.Y));
            else
                dir = new PointF(0f, 1f);

            // 4) 远近比例：躯干相对肩宽的典型比例是 1.7，
            //    只允许在这个基准上「变大」（避免衣服被缩得比肩膀还窄）
            float bodyScale = Clamp(torso / Math.Max(1f, shoulderWidth * 1.70f), 1.00f, 1.25f);

            placement.TopCenter = new PointF(
                neck.X + dir.X * torso * 0.05f,
                neck.Y + dir.Y * torso * 0.05f);
            placement.Width = shoulderWidth * widthRatio * bodyScale;

            // 5) 旋转：优先左右肩连线角度；肩点不足时用躯干倾斜角
            if (pose.Has(SkeletonPose.LShoulder, 0.05f) && pose.Has(SkeletonPose.RShoulder, 0.05f))
            {
                placement.AngleDeg = pose.ShoulderAngleDeg;
            }
            else
            {
                placement.AngleDeg = (float)(Math.Atan2(dir.X, dir.Y) * 180.0 / Math.PI);
            }

            placement.Valid = placement.Width >= MinShoulderWidth;
            return placement;
        }

        /// <summary>
        /// 动作识别：肩-肘-腕夹角、腕高于肩 = 抬手、腕水平外扩 = 张开手臂、髋部位移、裙摆区域。
        /// </summary>
        public static SkeletonAction SolveAction(SkeletonPose pose, SkeletonPose previous)
        {
            var action = new SkeletonAction();
            if (pose == null) return action;

            action.LeftElbowAngleDeg = pose.ElbowAngleDeg(true);
            action.RightElbowAngleDeg = pose.ElbowAngleDeg(false);

            float shoulderWidth = pose.ShoulderWidth;
            if (shoulderWidth < MinShoulderWidth && pose.BBox.Width > MinShoulderWidth)
                shoulderWidth = pose.BBox.Width * 0.55f;

            action.LeftArmRaised = IsArmRaised(pose, true, shoulderWidth);
            action.RightArmRaised = IsArmRaised(pose, false, shoulderWidth);
            action.ArmsSpread = IsArmSpread(pose, true, shoulderWidth) || IsArmSpread(pose, false, shoulderWidth);

            PointF hip = pose.MidHipPoint;
            PointF prevHip = previous != null ? previous.MidHipPoint : PointF.Empty;
            if (!hip.IsEmpty && !prevHip.IsEmpty) action.HipSwayPx = hip.X - prevHip.X;

            RectangleF region;
            float swayDeg;
            if (SolveSkirtRegion(pose, out region, out swayDeg))
            {
                action.SkirtRegion = region;
                action.SwayDeg = swayDeg;
                action.SkirtValid = true;
            }
            return action;
        }

        /// <summary>
        /// 下装 / 裙摆区域：髋部两点为顶边，膝（优先踝）为底边，向外留出余量。
        /// 同时输出髋部相对脚踝中心的横向偏移换算出的倾斜角（±10°），供长款服装摆动。
        /// </summary>
        public static bool SolveSkirtRegion(SkeletonPose pose, out RectangleF region, out float swayDeg)
        {
            region = RectangleF.Empty;
            swayDeg = 0f;
            if (pose == null) return false;

            PoseKeypoint leftHipKp, rightHipKp;
            bool hasLeftHip = pose.TryGet(SkeletonPose.LHip, out leftHipKp);
            bool hasRightHip = pose.TryGet(SkeletonPose.RHip, out rightHipKp);

            PointF hipCenter = pose.MidHipPoint;
            float hipWidth;
            float hipY;

            if (hasLeftHip && hasRightHip)
            {
                hipCenter = new PointF(
                    (leftHipKp.X + rightHipKp.X) * 0.5f,
                    (leftHipKp.Y + rightHipKp.Y) * 0.5f);
                hipWidth = SkeletonPose.Distance(leftHipKp.Point, rightHipKp.Point);
                hipY = hipCenter.Y;
            }
            else if (!hipCenter.IsEmpty)
            {
                hipWidth = Math.Max(24f, pose.ShoulderWidth * 0.86f);
                hipY = hipCenter.Y;
            }
            else
            {
                return false;
            }

            if (hipWidth < MinShoulderWidth) return false;

            // 裙摆底部：踝 > 膝 > 按髋宽推算
            float bottomY;
            PointF leftBottom, rightBottom;
            PoseKeypoint leftAnkle, rightAnkle, leftKnee, rightKnee;

            if (pose.TryGet(SkeletonPose.LAnkle, out leftAnkle) && pose.TryGet(SkeletonPose.RAnkle, out rightAnkle))
            {
                leftBottom = leftAnkle.Point;
                rightBottom = rightAnkle.Point;
                bottomY = Math.Max(leftAnkle.Y, rightAnkle.Y);
            }
            else if (pose.TryGet(SkeletonPose.LKnee, out leftKnee) && pose.TryGet(SkeletonPose.RKnee, out rightKnee))
            {
                leftBottom = leftKnee.Point;
                rightBottom = rightKnee.Point;
                bottomY = Math.Max(leftKnee.Y, rightKnee.Y);
            }
            else
            {
                bottomY = hipY + hipWidth * 1.6f;
                leftBottom = new PointF(hipCenter.X - hipWidth * 0.6f, bottomY);
                rightBottom = new PointF(hipCenter.X + hipWidth * 0.6f, bottomY);
            }

            if (bottomY - hipY < 8f) return false;   // 只看到髋部，画不出裙摆

            // 顶边 = 髋部稍微上提（盖住腰线），底边 = 结束点再下探一点
            float top = hipY - hipWidth * 0.10f;
            float bottom = bottomY + (bottomY - hipY) * 0.05f;

            float left = Math.Min(hipCenter.X - hipWidth * 0.5f, leftBottom.X) - hipWidth * 0.10f;
            float right = Math.Max(hipCenter.X + hipWidth * 0.5f, rightBottom.X) + hipWidth * 0.10f;

            region = new RectangleF(left, top, right - left, bottom - top);

            // 摆动：髋中心相对脚踝中点的横向偏移 → 倾斜角
            float ankleCenterX = (leftBottom.X + rightBottom.X) * 0.5f;
            float dx = hipCenter.X - ankleCenterX;
            swayDeg = Clamp(dx / Math.Max(1f, hipWidth) * 12f, -10f, 10f);
            return true;
        }

        // ==================== 动作判定 ====================

        /// <summary>腕部高于肩部（抬手上举，如换衣/举手）。</summary>
        private static bool IsArmRaised(SkeletonPose pose, bool left, float shoulderWidth)
        {
            PoseKeypoint shoulder, wrist;
            if (left)
            {
                if (!pose.TryGet(SkeletonPose.LShoulder, out shoulder)
                    || !pose.TryGet(SkeletonPose.LWrist, out wrist))
                    return false;
            }
            else
            {
                if (!pose.TryGet(SkeletonPose.RShoulder, out shoulder)
                    || !pose.TryGet(SkeletonPose.RWrist, out wrist))
                    return false;
            }

            return wrist.Y < shoulder.Y - shoulderWidth * 0.10f;
        }

        /// <summary>腕部水平外扩超过肩宽的 0.6 倍（张开手臂）。</summary>
        private static bool IsArmSpread(SkeletonPose pose, bool left, float shoulderWidth)
        {
            PoseKeypoint shoulder, wrist;
            if (left)
            {
                if (!pose.TryGet(SkeletonPose.LShoulder, out shoulder)
                    || !pose.TryGet(SkeletonPose.LWrist, out wrist))
                    return false;
            }
            else
            {
                if (!pose.TryGet(SkeletonPose.RShoulder, out shoulder)
                    || !pose.TryGet(SkeletonPose.RWrist, out wrist))
                    return false;
            }

            return Math.Abs(wrist.X - shoulder.X) > shoulderWidth * 0.60f;
        }

        // ==================== 辅助 ====================

        private static PointF Normalize(PointF v)
        {
            float length = (float)Math.Sqrt(v.X * v.X + v.Y * v.Y);
            if (length < 0.001f) return new PointF(0f, 1f);
            return new PointF(v.X / length, v.Y / length);
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
