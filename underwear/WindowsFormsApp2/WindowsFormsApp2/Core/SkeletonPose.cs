using System;
using System.Collections.Generic;
using System.Drawing;

namespace WindowsFormsApp2.Core
{
    /// <summary>单个关键点：画面像素坐标 + 置信度。</summary>
    public struct PoseKeypoint
    {
        public float X;
        public float Y;
        public float Confidence;

        public bool Valid { get { return Confidence > 0.05f; } }
        public PointF Point { get { return new PointF(X, Y); } }
    }

    /// <summary>
    /// 一帧全身骨架（OpenPose / COCO 风格 15 点 + 人体包围框）。
    /// 关键点名称与 Python 端 /v1/pose 返回的 key 完全一致。
    /// </summary>
    public sealed class SkeletonPose
    {
        public const string Nose = "Nose";
        public const string Neck = "Neck";
        public const string LShoulder = "LShoulder";
        public const string RShoulder = "RShoulder";
        public const string LElbow = "LElbow";
        public const string RElbow = "RElbow";
        public const string LWrist = "LWrist";
        public const string RWrist = "RWrist";
        public const string MidHip = "MidHip";
        public const string LHip = "LHip";
        public const string RHip = "RHip";
        public const string LKnee = "LKnee";
        public const string RKnee = "RKnee";
        public const string LAnkle = "LAnkle";
        public const string RAnkle = "RAnkle";

        private readonly Dictionary<string, PoseKeypoint> _points =
            new Dictionary<string, PoseKeypoint>(StringComparer.OrdinalIgnoreCase);

        public RectangleF BBox { get; set; }
        public string Source { get; set; }
        public bool Stale { get; set; }
        public long ReceivedTicks { get; set; }

        public bool IsFresh(long holdTicks)
        {
            return ReceivedTicks > 0 && DateTime.UtcNow.Ticks - ReceivedTicks <= holdTicks;
        }

        public void Set(string name, float x, float y, float confidence)
        {
            _points[name] = new PoseKeypoint { X = x, Y = y, Confidence = confidence };
        }

        public bool TryGet(string name, out PoseKeypoint keypoint)
        {
            return _points.TryGetValue(name, out keypoint) && keypoint.Valid;
        }

        public bool Has(string name, float minConfidence)
        {
            PoseKeypoint keypoint;
            return _points.TryGetValue(name, out keypoint) && keypoint.Confidence >= minConfidence;
        }

        /// <summary>置信度不低于阈值的关键点数量，用于调试标注。</summary>
        public int CountValid(float minConfidence)
        {
            int count = 0;
            foreach (PoseKeypoint keypoint in _points.Values)
                if (keypoint.Confidence >= minConfidence) count++;
            return count;
        }

        /// <summary>颈部：优先用 Neck，缺失时用左右肩中点。</summary>
        public PointF NeckPoint
        {
            get
            {
                PoseKeypoint neck;
                if (TryGet(Neck, out neck)) return neck.Point;

                PoseKeypoint left, right;
                if (TryGet(LShoulder, out left) && TryGet(RShoulder, out right))
                    return new PointF((left.X + right.X) * 0.5f, (left.Y + right.Y) * 0.5f);

                return PointF.Empty;
            }
        }

        /// <summary>髋部中点：优先用 MidHip，缺失时用左右髋中点。</summary>
        public PointF MidHipPoint
        {
            get
            {
                PoseKeypoint mid;
                if (TryGet(MidHip, out mid)) return mid.Point;

                PoseKeypoint left, right;
                if (TryGet(LHip, out left) && TryGet(RHip, out right))
                    return new PointF((left.X + right.X) * 0.5f, (left.Y + right.Y) * 0.5f);

                return PointF.Empty;
            }
        }

        /// <summary>左右肩距离（像素）；不可用时返回 0。</summary>
        public float ShoulderWidth
        {
            get
            {
                PoseKeypoint left, right;
                if (!TryGet(LShoulder, out left) || !TryGet(RShoulder, out right)) return 0f;
                return Distance(left.Point, right.Point);
            }
        }

        /// <summary>左右肩连线角度（度）：0 = 水平，正值表示右肩更低。</summary>
        public float ShoulderAngleDeg
        {
            get
            {
                PoseKeypoint left, right;
                if (!TryGet(LShoulder, out left) || !TryGet(RShoulder, out right)) return 0f;
                return (float)(Math.Atan2(right.Y - left.Y, right.X - left.X) * 180.0 / Math.PI);
            }
        }

        /// <summary>颈部到髋部中点的躯干长度（像素）；不可用时返回 0。</summary>
        public float TorsoLength
        {
            get
            {
                PointF neck = NeckPoint;
                PointF hip = MidHipPoint;
                if (neck.IsEmpty || hip.IsEmpty) return 0f;
                return Distance(neck, hip);
            }
        }

        public bool HipsVisible { get { return Has(LHip, 0.2f) || Has(RHip, 0.2f) || Has(MidHip, 0.2f); } }
        public bool KneesVisible { get { return Has(LKnee, 0.2f) || Has(RKnee, 0.2f); } }
        public bool AnklesVisible { get { return Has(LAnkle, 0.2f) || Has(RAnkle, 0.2f); } }

        /// <summary>肩-肘-腕夹角（度）：越小说明手臂越弯曲/抬起。</summary>
        public float ElbowAngleDeg(bool left)
        {
            PoseKeypoint shoulder, elbow, wrist;

            if (left)
            {
                if (!TryGet(LShoulder, out shoulder)
                    || !TryGet(LElbow, out elbow)
                    || !TryGet(LWrist, out wrist))
                    return 180f;
            }
            else
            {
                if (!TryGet(RShoulder, out shoulder)
                    || !TryGet(RElbow, out elbow)
                    || !TryGet(RWrist, out wrist))
                    return 180f;
            }

            float ax = shoulder.X - elbow.X, ay = shoulder.Y - elbow.Y;
            float bx = wrist.X - elbow.X, by = wrist.Y - elbow.Y;
            float la = (float)Math.Sqrt(ax * ax + ay * ay);
            float lb = (float)Math.Sqrt(bx * bx + by * by);
            if (la < 1f || lb < 1f) return 180f;

            float cos = (ax * bx + ay * by) / (la * lb);
            if (cos > 1f) cos = 1f;
            if (cos < -1f) cos = -1f;
            return (float)(Math.Acos(cos) * 180.0 / Math.PI);
        }

        public static float Distance(PointF a, PointF b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
