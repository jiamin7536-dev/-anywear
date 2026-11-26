using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// 骨架关键点客户端（.NET Framework 4.8 兼容）。
    ///
    /// 协议（与 python/vton_service.py 的 /v1/pose 对应）：
    ///   POST /v1/pose?frame_id=N   body=当前帧 JPEG
    ///        -> 200 JSON: { "source": "mediapipe|haar", "stale": false,
    ///                       "bbox": [x,y,w,h],
    ///                       "keypoints": { "Nose": [x,y,conf], "Neck": [...], ... } }
    /// 与服务端繁忙时不排队，直接沿用上一帧骨架，避免延迟累积。
    /// </summary>
    public sealed class PoseClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _baseUrl;

        public PoseClient(string baseUrl)
        {
            _baseUrl = string.IsNullOrWhiteSpace(baseUrl)
                ? "http://127.0.0.1:8765"
                : baseUrl.TrimEnd('/');

            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        }

        /// <summary>请求一帧骨架；失败/服务未启动时返回 null（调用方继续用上一帧或本地兜底）。</summary>
        public async Task<SkeletonPose> EstimateAsync(byte[] jpeg, int frameId, CancellationToken token)
        {
            if (jpeg == null || jpeg.Length == 0) return null;

            try
            {
                using (var content = new ByteArrayContent(jpeg))
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");

                    string url = _baseUrl + "/v1/pose?frame_id=" + frameId;
                    using (HttpResponseMessage response =
                        await _http.PostAsync(url, content, token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) return null;

                        byte[] json = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        return Parse(json);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static SkeletonPose Parse(byte[] json)
        {
            PoseDto dto;
            var settings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
            var serializer = new DataContractJsonSerializer(typeof(PoseDto), settings);

            using (var stream = new MemoryStream(json))
            {
                dto = serializer.ReadObject(stream) as PoseDto;
            }

            if (dto == null || dto.Keypoints == null || dto.Keypoints.Count == 0) return null;

            var pose = new SkeletonPose
            {
                Source = dto.Source,
                Stale = dto.Stale,
                ReceivedTicks = DateTime.UtcNow.Ticks
            };

            if (dto.BBox != null && dto.BBox.Length >= 4)
            {
                pose.BBox = new RectangleF(
                    (float)dto.BBox[0], (float)dto.BBox[1],
                    (float)dto.BBox[2], (float)dto.BBox[3]);
            }

            foreach (KeyValuePair<string, double[]> pair in dto.Keypoints)
            {
                if (pair.Value == null || pair.Value.Length < 2) continue;
                float confidence = pair.Value.Length > 2 ? (float)pair.Value[2] : 1f;
                pose.Set(pair.Key, (float)pair.Value[0], (float)pair.Value[1], confidence);
            }
            return pose;
        }

        public void Dispose()
        {
            _http.Dispose();
        }

        [DataContract]
        private sealed class PoseDto
        {
            [DataMember(Name = "source")] public string Source { get; set; }
            [DataMember(Name = "stale")] public bool Stale { get; set; }
            [DataMember(Name = "bbox")] public double[] BBox { get; set; }
            [DataMember(Name = "keypoints")] public Dictionary<string, double[]> Keypoints { get; set; }
        }
    }
}
