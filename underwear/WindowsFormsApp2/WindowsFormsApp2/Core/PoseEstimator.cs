using System;
using System.Drawing;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 上半身骨架关键点（画面像素坐标）。
    /// 当前由人脸框按人体比例推算，髋部始终为「推算值」，用于先调骨架稳定性。
    /// </summary>
    public sealed class UpperBodyPose
    {
        /// <summary>躯干中线（水平中心）。</summary>
        public float CenterX;

        /// <summary>颈部 / 锁骨中点 Y。</summary>
        public float NeckY;

        /// <summary>左右肩连线 Y（肩线）。</summary>
        public float ShoulderY;

        /// <summary>胸膛 / 躯干中心 Y。</summary>
        public float ChestY;

        /// <summary>左右髋连线 Y。</summary>
        public float HipY;

        /// <summary>肩宽（像素）。</summary>
        public float ShoulderWidth;

        /// <summary>髋宽（像素，按肩宽推算）。</summary>
        public float HipWidth;

        /// <summary>髋线是否落在画面内（画面外就不画髋部）。</summary>
        public bool HipsVisible;

        /// <summary>髋部是否为推算值（真人关键点模型接入后可为 false）。</summary>
        public bool HipsEstimated;

        /// <summary>骨架置信度 0~1，用于调试标注。</summary>
        public float Confidence;

        /// <summary>本帧是否有可用骨架。</summary>
        public bool Visible;

        public PointF Neck { get { return new PointF(CenterX, NeckY); } }
        public PointF Chest { get { return new PointF(CenterX, ChestY); } }
        public PointF ShoulderCenter { get { return new PointF(CenterX, ShoulderY); } }
        public PointF LeftShoulder { get { return new PointF(CenterX - ShoulderWidth * 0.5f, ShoulderY); } }
        public PointF RightShoulder { get { return new PointF(CenterX + ShoulderWidth * 0.5f, ShoulderY); } }
        public PointF LeftHip { get { return new PointF(CenterX - HipWidth * 0.5f, HipY); } }
        public PointF RightHip { get { return new PointF(CenterX + HipWidth * 0.5f, HipY); } }
    }

    /// <summary>
    /// 骨架提取接口。
    /// 现在是「人脸几何估算」实现；以后接 DNN / MediaPipe 关键点模型时，
    /// 只需新增一个实现类并在窗体里替换实例，绘制与 UI 层无需改动。
    /// </summary>
    public interface IPoseEstimator
    {
        UpperBodyPose Estimate(AutoFitEstimator.FaceBox face, Size frameSize);
    }

    /// <summary>
    /// 纯 C# 骨架估算（OpenCvSharp 模块内，.NET Framework 4.8 兼容，无额外模型文件）。
    ///
    /// Haar 只能给出人脸框，这里按成年人躯干比例把脸框展开成上半身骨架：
    ///   肩宽   = 脸宽 × 1.9
    ///   肩线   = 下巴（脸框下沿）+ 0.45 脸高
    ///   髋线   = 肩线 + 0.90 肩宽
    ///   髋宽   = 肩宽 × 0.86
    /// 全部是纯算术，单帧开销可忽略，不会影响摄像头帧率。
    /// </summary>
    public sealed class FaceGeometryPoseEstimator : IPoseEstimator
    {
        /// <summary>肩宽 / 脸宽。</summary>
        public const float ShoulderToFaceRatio = 1.9f;

        /// <summary>肩线在人脸下沿之下的距离（相对脸高）。</summary>
        public const float ShoulderBelowFaceRatio = 0.45f;

        /// <summary>躯干长度 / 肩宽（肩线到髋线）。</summary>
        public const float TorsoToShoulderRatio = 0.90f;

        /// <summary>髋宽 / 肩宽。</summary>
        public const float HipToShoulderRatio = 0.86f;

        /// <summary>领口（颈点）在人脸下沿之下的距离（相对肩宽），与服装锚点保持一致。</summary>
        public const float NeckFromShoulderRatio = 0.09f;

        public UpperBodyPose Estimate(AutoFitEstimator.FaceBox face, Size frameSize)
        {
            var pose = new UpperBodyPose();

            if (face.Width < 8f || face.Height < 8f) return pose;

            float shoulderWidth = Math.Max(24f, face.Width * ShoulderToFaceRatio);

            pose.CenterX = face.CenterX;
            pose.ShoulderWidth = shoulderWidth;
            pose.HipWidth = shoulderWidth * HipToShoulderRatio;

            pose.NeckY = face.Bottom + shoulderWidth * NeckFromShoulderRatio;
            pose.ShoulderY = face.Bottom + face.Height * ShoulderBelowFaceRatio;
            pose.HipY = pose.ShoulderY + shoulderWidth * TorsoToShoulderRatio;
            pose.ChestY = pose.ShoulderY + (pose.HipY - pose.ShoulderY) * 0.42f;

            pose.HipsEstimated = true;
            pose.HipsVisible = pose.HipY <= frameSize.Height - 2f;

            // 脸越大、检测越可信（Haar 没有分数，用脸宽占比做一个直观的置信度标注）
            float faceRatio = face.Width / Math.Max(1f, frameSize.Width);
            float confidence = 0.45f + faceRatio * 2.2f;
            if (confidence < 0.45f) confidence = 0.45f;
            if (confidence > 0.95f) confidence = 0.95f;
            pose.Confidence = confidence;

            pose.Visible = true;
            return pose;
        }
    }
}
