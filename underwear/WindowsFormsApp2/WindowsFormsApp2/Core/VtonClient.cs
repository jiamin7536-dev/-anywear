using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsFormsApp2.Core
{
    /// <summary>
    /// Lucy V-TON 本地推理服务的 HTTP 客户端（纯本地，无外网依赖）。
    ///
    /// 协议（与 python/vton_service.py 完全对应）：
    ///   GET    /health                                  -> 200 text/plain "ok"
    ///   POST   /v1/sessions            body=服装图二进制 -> 200 text/plain session_id
    ///   POST   /v1/sessions/{id}/frames?frame_id=N  body=当前帧 JPEG
    ///                                                  -> 200 image/jpeg 合成帧
    ///                                                  -> 202 空体（服务端忙，本帧丢弃）
    ///   DELETE /v1/sessions/{id}                        -> 释放会话
    ///
    /// 全二进制传输（不走 Base64），单帧开销比 Base64 低约 33%。
    /// </summary>
    public sealed class VtonClient : IDisposable
    {
        private readonly HttpClient _http;

        public VtonClient(string baseUrl)
        {
            BaseUrl = string.IsNullOrWhiteSpace(baseUrl)
                ? "http://127.0.0.1:8765"
                : baseUrl.TrimEnd('/');

            _http = new HttpClient
            {
                // 视频模型单帧可能比普通接口慢，给足超时；真正的等待由管线异步化吸收
                Timeout = TimeSpan.FromSeconds(30)
            };
        }

        public string BaseUrl { get; private set; }

        /// <summary>探测服务是否已启动。</summary>
        public async Task<bool> PingAsync(CancellationToken cancellationToken)
        {
            try
            {
                using (HttpResponseMessage response =
                    await _http.GetAsync(BaseUrl + "/health", cancellationToken).ConfigureAwait(false))
                {
                    return response.IsSuccessStatusCode;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>用服装图创建推理会话，返回 session_id。服装图建议上传透明 PNG（保留 alpha）。</summary>
        public async Task<string> CreateSessionAsync(byte[] clothingPng, CancellationToken cancellationToken)
        {
            if (clothingPng == null || clothingPng.Length == 0)
                throw new ArgumentException("服装图数据为空", "clothingPng");

            using (var content = new ByteArrayContent(clothingPng))
            {
                // PNG 才能携带 alpha；服务端按 IMREAD_UNCHANGED 解码后直接使用透明通道
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");

                using (HttpResponseMessage response =
                    await _http.PostAsync(BaseUrl + "/v1/sessions", content, cancellationToken).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException(
                            "创建会话失败：" + (int)response.StatusCode + " " + body);

                    string sessionId = body.Trim();
                    if (sessionId.Length == 0)
                        throw new InvalidOperationException("服务端未返回 session_id");
                    return sessionId;
                }
            }
        }

        /// <summary>
        /// 推送一帧并同步拿回合成帧。
        /// 服务端返回 202（忙、丢弃本帧）时返回 null，由上层继续显示上一帧。
        /// </summary>
        public async Task<byte[]> SendFrameAsync(
            string sessionId, int frameId, byte[] jpeg, CancellationToken cancellationToken)
        {
            if (jpeg == null || jpeg.Length == 0) return null;

            string url = BaseUrl + "/v1/sessions/" + Uri.EscapeDataString(sessionId)
                + "/frames?frame_id=" + frameId;

            using (var content = new ByteArrayContent(jpeg))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");

                using (HttpResponseMessage response =
                    await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Accepted) return null;

                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("推理失败：" + (int)response.StatusCode);

                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        public async Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(sessionId)) return;

            try
            {
                using (await _http.DeleteAsync(
                    BaseUrl + "/v1/sessions/" + Uri.EscapeDataString(sessionId), cancellationToken)
                    .ConfigureAwait(false))
                {
                }
            }
            catch
            {
                // 关闭会话属于尽力而为，服务端已退出时忽略
            }
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
