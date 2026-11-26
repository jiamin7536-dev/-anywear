# -*- coding: utf-8 -*-
"""
Lucy V-TON 本地推理服务（Dynamic Warp + Temporal Attention 实现）

启动：
    cd python
    pip install -r requirements.txt
    python vton_service.py            # 监听 127.0.0.1:8765

==============================================================================
协议规范（与 C# 端 Core/VtonClient.cs 严格一一对应，全二进制、不走 Base64）
==============================================================================
GET    /health
       200  text/plain "ok"                    探活

POST   /v1/sessions
       Content-Type: image/jpeg | image/png
       Body: 服装图原始字节（单件衣服，建议 512~1024 边长；PNG 可带 alpha）
       200  text/plain  <session_id>           会话建立，服务端已提取服装特征
       400  服装图解码失败

POST   /v1/sessions/{session_id}/frames?frame_id=N
       Content-Type: image/jpeg
       Body: 摄像头当前帧（JPEG 字节，建议 640×480、质量 75~85）
       200  image/jpeg                         本帧合成结果（与原帧同尺寸）
       202  空体                               服务端忙 / 本帧过期 → 客户端继续显示上一帧
       404  会话不存在

GET    /v1/sessions/{session_id}
       200  application/json  {"session_id","model","frames","dropped","avg_ms",...}

DELETE /v1/sessions/{session_id}
       204                                     释放会话与显存

==============================================================================
算法：Dynamic Warp（逐帧布料形变）+ Temporal Attention（时序注意力融合）
------------------------------------------------------------------------------
Dynamic Warp —— 让衣服跟着「转身 / 抬手 / 走动」实时形变
  1. 人体锚点：Haar 人脸框给出脖子位置与肩宽，人脸丢失时用光流继续跟随，
     再用指数平滑（0.45）消抖，保证衣服不跳。
  2. 躯干运动：Farneback 稠密光流在下采样灰度图上取上半身区域的中位数，
     得到 (mvx, mvy)，即「这一帧人往哪走、手往哪抬」。
  3. 布料惯性：sway / lift 两个自由度用二阶弹簧-阻尼积分，
        速度 += (目标 - 当前) * 刚度;  速度 *= 阻尼;  当前 += 速度
     所以人一停，下摆还会继续荡两下再静止（这是它看起来像布料的关键）。
  4. 网格形变：把服装归一化为 (u 列, t 行)，t=0 是领口、t=1 是下摆，逐行施加
        flare(t)  —— 运动越快下摆张得越开（摆裙）
        sway(t)   —— 下摆滞后于躯干的水平位移（越靠下越明显，t^1.6）
        lift(t)   —— 上下起伏（抬手臂时衣服上提）
        ripple    —— 褶皱波动，相位随帧推进
     最后用逆映射 + cv2.remap 一次成图：任意幅度弯曲都不会撕裂，且整个过程
     只有两次 remap，CPU 也能跑到几十帧。

Temporal Attention —— 解决「模型每帧结果不一致导致的闪烁/抖动」
  1. 形变后的服装层重采样到固定 224×288 画布，保留最近 5 帧；
  2. 每个像素的权重 = 帧龄衰减 × 运动一致性：
        age_w      = exp(-帧龄 / 2.0)               越新越可信
        consistency= exp(-|本帧 - 历史均值| / 14)    与历史越一致越可信（去闪烁）
        运动加快时再给最新帧加权        （防拖影）
  3. 逐像素归一化后加权融合 → 静止区域变成多帧平均（干净、不闪），
     运动区域自动偏向最新帧（跟手、不糊）。

把这里换成真正的 Lucy V-TON 权重时：继承 BaseVtonModel，在 render() 里输出合成帧即可，
上面的 Dynamic Warp / Temporal Attention 也可以直接复用（作为后处理）。
==============================================================================
"""

import math
import os
import threading
import time
import traceback
import uuid

import cv2
import numpy as np
import uvicorn
from fastapi import FastAPI, Request, Response
from fastapi.responses import JSONResponse, PlainTextResponse
from starlette.concurrency import run_in_threadpool

# ==================== 配置 ====================

HOST = os.environ.get("VTON_HOST", "127.0.0.1")
PORT = int(os.environ.get("VTON_PORT", "8765"))

# warp = Dynamic Warp + Temporal Attention（默认）；placeholder = 静态贴图，仅对比用
MODEL_KIND = os.environ.get("VTON_MODEL", "warp").strip().lower()

JPEG_QUALITY = int(os.environ.get("VTON_JPEG_QUALITY", "82"))

# 单帧超过这个耗时会在控制台打印提示（毫秒），不影响协议
SLOW_FRAME_MS = float(os.environ.get("VTON_SLOW_MS", "120"))


# ==================== 基础工具 ====================

def decode_image(data):
    """字节 → BGR(A) ndarray；失败返回 None。"""
    if not data:
        return None
    buf = np.frombuffer(data, dtype=np.uint8)
    image = cv2.imdecode(buf, cv2.IMREAD_UNCHANGED)  # 保留 alpha（PNG 抠图）
    if image is None or image.size == 0:
        return None
    return image


def encode_jpeg(image):
    """ndarray → JPEG 字节（统一输出 3 通道 BGR）。"""
    if image is None or image.size == 0:
        raise ValueError("空图像")
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)
    elif image.shape[2] == 4:
        image = cv2.cvtColor(image, cv2.COLOR_BGRA2BGR)

    ok, buf = cv2.imencode(".jpg", image, [int(cv2.IMWRITE_JPEG_QUALITY), JPEG_QUALITY])
    if not ok:
        raise RuntimeError("JPEG 编码失败")
    return buf.tobytes()


def clamp(value, low, high):
    return low if value < low else (high if value > high else value)


def extract_garment(image):
    """
    服装图 → (BGR, alpha)。PNG 直接用自带 alpha；JPG 按四边背景色估计浅色背景并抠掉。
    最后按 alpha 裁掉透明边，避免衣服在画面里显得偏小。
    """
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)

    if image.shape[2] == 4:
        alpha = image[:, :, 3].copy()
        bgr = image[:, :, :3].copy()
    else:
        bgr = image.copy()
        alpha = estimate_background_alpha(bgr)

    ys, xs = np.where(alpha > 8)
    if len(xs) > 0:
        x0, x1 = int(xs.min()), int(xs.max()) + 1
        y0, y1 = int(ys.min()), int(ys.max()) + 1
        bgr = bgr[y0:y1, x0:x1]
        alpha = alpha[y0:y1, x0:x1]

    return np.ascontiguousarray(bgr), np.ascontiguousarray(alpha)


def estimate_background_alpha(bgr):
    """把与四边背景色接近的像素判为透明（浅色 / 深色背景都支持）。

    与 C# 端 ClothingCutout 保持一致：
      - 浅色背景：平均亮度 ≥ 190，只有足够亮的像素才可能被抠掉；
      - 深色（纯黑）背景：平均亮度 ≤ 55，只有三通道都足够暗的像素才可能被抠掉。
    C# 端上传的是已抠好的透明 PNG，服务端会直接使用其 alpha，这里主要兜底 JPG 上传。
    """
    h, w = bgr.shape[:2]
    border = np.concatenate(
        [bgr[0, :, :], bgr[h - 1, :, :], bgr[:, 0, :], bgr[:, w - 1, :]]
    ).astype(np.int32)
    bg = border.mean(axis=0)

    diff = np.abs(bgr.astype(np.int32) - bg).max(axis=2)

    is_light_bg = float(bg.min()) >= 190
    is_dark_bg = float(bg.max()) <= 55
    if not (is_light_bg or is_dark_bg):
        # 背景既不是浅色也不是纯黑：不做抠图，保持原样
        return np.full((h, w), 255, dtype=np.uint8)

    if is_light_bg:
        candidate = bgr.min(axis=2) >= 185
    else:
        candidate = bgr.max(axis=2) <= 60

    return np.where((diff <= 48) & candidate, 0, 255).astype(np.uint8)


def alpha_blend(dst, bgr, alpha, x0, y0):
    """把 (bgr, alpha) 以左上角 (x0, y0) 叠到 dst 上，自动裁剪越界部分。"""
    h, w = dst.shape[:2]
    sh, sw = bgr.shape[:2]

    dx0, dy0 = max(0, x0), max(0, y0)
    dx1, dy1 = min(w, x0 + sw), min(h, y0 + sh)
    if dx1 <= dx0 or dy1 <= dy0:
        return dst

    sx0, sy0 = dx0 - x0, dy0 - y0
    sx1, sy1 = sx0 + (dx1 - dx0), sy0 + (dy1 - dy0)

    roi = dst[dy0:dy1, dx0:dx1].astype(np.float32)
    patch = bgr[sy0:sy1, sx0:sx1].astype(np.float32)
    a = (alpha[sy0:sy1, sx0:sx1].astype(np.float32) / 255.0)[:, :, None]

    dst[dy0:dy1, dx0:dx1] = np.clip(patch * a + roi * (1.0 - a), 0, 255).astype(np.uint8)
    return dst


# ==================== 模型接入点 ====================

class BaseVtonModel(object):
    """
    Lucy V-TON 模型抽象。一个会话一个实例，可以持有该会话的时序状态。

    prepare(clothing)  : 会话建立时调用一次，提取服装特征（颜色/纹理/掩码）
    render(frame, fid) : 每帧调用，输入当前摄像头帧（BGR），返回合成帧（BGR，同尺寸）
    close()            : 会话结束时释放资源（显存等）
    """

    MODEL_NAME = "base"

    def prepare(self, clothing):
        raise NotImplementedError

    def render(self, frame, frame_id):
        raise NotImplementedError

    def close(self):
        pass


class DynamicWarpVtonModel(BaseVtonModel):
    """
    Dynamic Warp + Temporal Attention（无权重、纯几何/统计实现，CPU 实时）。

    换成真正 Lucy V-TON 网络的做法：保持同样接口，把 _estimate_pose() 换成网络关键点，
    把 _warp_garment() 换成网络输出的形变场，_temporal_fuse() 可直接继续复用。
    """

    MODEL_NAME = "dynamic-warp+ temporal-attention"

    # ---- 时序注意力 ----
    HISTORY_LEN = 5            # 保留的历史帧数
    AGE_TAU = 2.0              # 帧龄衰减常数（越小越偏向最新帧）
    CONSISTENCY_K = 14.0       # 运动一致性敏感度（越大越容忍差异）
    CANON_SIZE = (160, 208)    # 时序融合用的固定画布 (w, h)，越小越快

    # ---- 布料惯性（弹簧-阻尼）----
    SWAY_STIFFNESS = 0.16
    SWAY_DAMPING = 0.78
    LIFT_STIFFNESS = 0.22
    LIFT_DAMPING = 0.70

    # ---- 光流 ----
    FLOW_SIZE = (128, 96)
    FLOW_SCALE = 0.05          # 光流(像素/帧) → 摆动幅度 的换算系数

    # ---- 检测频率 ----
    DETECT_EVERY = 3

    def __init__(self):
        self._cloth = None
        self._cloth_rgba = None        # 4 通道打包，形变时一次 remap 搞定
        self._aspect = 1.0

        self._face_cascade = None
        self._face = None              # (x, y, w, h) 平滑后的人脸框（原图坐标）
        self._face_tick = 0
        self._last_detect_tick = -99
        self._face_miss = 0

        self._anchor = None            # [cx, neck_y, shoulder_w]
        self._prev_gray = None

        self._sway = 0.0
        self._sway_vel = 0.0
        self._lift = 0.0
        self._lift_vel = 0.0
        self._phase = 0.0
        self._speed = 0.0

        self._history = []             # 最近 N 帧的形变后服装层（RGBA float32 画布）

    # ---------------- 会话初始化 ----------------

    def prepare(self, clothing):
        bgr, alpha = extract_garment(clothing)
        self._cloth = bgr
        self._cloth_rgba = np.ascontiguousarray(np.dstack([bgr, alpha]))
        self._aspect = float(bgr.shape[0]) / float(max(1, bgr.shape[1]))
        return self

    def close(self):
        self._history.clear()
        self._cloth = None
        self._cloth_rgba = None

    # ---------------- 每帧入口 ----------------

    def render(self, frame, frame_id):
        if self._cloth is None:
            return frame

        h, w = frame.shape[:2]

        # 1) 躯干运动（光流）+ 人体锚点（人脸 / 光流跟随）
        mvx, mvy = self._estimate_motion(frame)
        speed = math.hypot(mvx, mvy)
        self._speed = self._speed * 0.6 + speed * 0.4

        cx, neck, shoulder = self._estimate_anchor(frame, mvx, mvy)

        # 2) 布料惯性积分（关键：人停下后下摆继续荡）
        target_sway = clamp(-mvx * self.FLOW_SCALE, -0.30, 0.30)
        target_lift = clamp(-mvy * self.FLOW_SCALE * 0.8, -0.18, 0.18)

        self._sway_vel += (target_sway - self._sway) * self.SWAY_STIFFNESS
        self._sway_vel *= self.SWAY_DAMPING
        self._sway += self._sway_vel

        self._lift_vel += (target_lift - self._lift) * self.LIFT_STIFFNESS
        self._lift_vel *= self.LIFT_DAMPING
        self._lift += self._lift_vel

        self._phase += 0.10 + min(0.22, self._speed * 0.02)

        # 3) Dynamic Warp：服装网格形变（RGBA 一次完成）
        rgba, ox, oy = self._warp_garment(cx, neck, shoulder)

        # 4) Temporal Attention：多帧融合，去闪烁 / 防拖影
        rgba = self._temporal_fuse(rgba)

        # 5) 贴回画面
        out = frame.copy()
        alpha_blend(out, rgba[:, :, :3], rgba[:, :, 3], ox, oy)
        return out

    # ---------------- 运动估计 ----------------

    def _estimate_motion(self, frame):
        """上半身区域的中位光流（像素/帧，已折算回原图尺度）。"""
        fw, fh = self.FLOW_SIZE
        h, w = frame.shape[:2]

        small = cv2.resize(frame, (fw, fh), interpolation=cv2.INTER_AREA)
        gray = cv2.cvtColor(small, cv2.COLOR_BGR2GRAY)

        if self._prev_gray is None:
            self._prev_gray = gray
            return 0.0, 0.0

        flow = cv2.calcOpticalFlowFarneback(
            self._prev_gray, gray, None, 0.5, 2, 13, 3, 5, 1.1, 0)
        self._prev_gray = gray

        # 只统计躯干/手臂区域，并只看「真的在动」的像素：
        # 大面积静止背景会把中位数压成 0，导致衣服不跟人走。
        band_h = int(fh * 0.78)
        band = flow[:band_h, :, :]
        magnitude = np.hypot(band[:, :, 0], band[:, :, 1])
        moving = magnitude > 0.35
        if int(np.count_nonzero(moving)) < 16:
            return 0.0, 0.0

        mvx = float(np.median(band[:, :, 0][moving])) * (w / float(fw))
        mvy = float(np.median(band[:, :, 1][moving])) * (h / float(fh))
        return mvx, mvy

    def _estimate_anchor(self, frame, mvx, mvy):
        """返回 (脖子中心 X, 脖子 Y, 肩宽)。人脸优先，丢失时用光流让衣服继续跟着人。"""
        h, w = frame.shape[:2]

        self._face_tick += 1
        if self._face_tick - self._last_detect_tick >= self.DETECT_EVERY:
            self._last_detect_tick = self._face_tick
            detected = self._detect_face(frame)
            if detected is not None:
                self._face_miss = 0
                if self._face is None:
                    self._face = detected
                else:
                    self._face = tuple(
                        a + (b - a) * 0.45 for a, b in zip(self._face, detected))
            else:
                self._face_miss += 1
                # 连续丢失约 0.5 秒就放弃旧框，改用光流跟随，避免衣服钉在原地
                if self._face_miss >= 5:
                    self._face = None

        if self._face is not None:
            fx, fy, fw, fh = self._face
            # 水平：衣服中心严格对齐人脸中心，避免左右偏置
            cx = fx + fw / 2.0
            # 肩宽由脸宽估算（比脸高稳定）；领口 = 人脸底部 + 肩宽 × 0.09
            shoulder = max(24.0, fw * 1.9)
            neck = fy + fh + shoulder * 0.09

            if self._anchor is None:
                self._anchor = [cx, neck, shoulder]
            else:
                self._anchor[0] += (cx - self._anchor[0]) * 0.35
                self._anchor[1] += (neck - self._anchor[1]) * 0.35
                self._anchor[2] += (shoulder - self._anchor[2]) * 0.25
        elif self._anchor is None:
            # 完全没有人体信息时给一个保守的默认站位（人站在画面中上部、约占 1/3 宽）
            self._anchor = [w / 2.0, h * 0.36, w * 0.34]
        else:
            # 没有人脸：按光流平移，并做边界约束，避免衣服飘出画面
            self._anchor[0] += mvx * 0.85
            self._anchor[1] += mvy * 0.85

        self._anchor[0] = clamp(self._anchor[0], w * 0.12, w * 0.88)
        self._anchor[1] = clamp(self._anchor[1], h * 0.16, h * 0.86)
        self._anchor[2] = clamp(self._anchor[2], w * 0.16, w * 1.05)
        return self._anchor[0], self._anchor[1], self._anchor[2]

    def _detect_face(self, frame):
        if self._face_cascade is None:
            path = cv2.data.haarcascades + "haarcascade_frontalface_default.xml"
            DynamicWarpVtonModel._face_cascade = cv2.CascadeClassifier(path)

        classifier = DynamicWarpVtonModel._face_cascade
        if classifier is None or classifier.empty():
            return None

        # 半分辨率检测再放大坐标：耗时省 3/4，精度对「人离镜头一臂」足够
        h, w = frame.shape[:2]
        small = cv2.resize(frame, (max(1, w // 2), max(1, h // 2)),
                           interpolation=cv2.INTER_AREA)
        gray = cv2.cvtColor(small, cv2.COLOR_BGR2GRAY)
        faces = classifier.detectMultiScale(gray, 1.1, 4, minSize=(16, 16))
        if faces is None or len(faces) == 0:
            return None

        best = max(faces, key=lambda r: int(r[2]) * int(r[3]))
        if best[2] < 16:
            return None
        return (float(best[0]) * 2.0, float(best[1]) * 2.0,
                float(best[2]) * 2.0, float(best[3]) * 2.0)

    # ---------------- Dynamic Warp ----------------

    def _warp_garment(self, cx, neck, shoulder):
        """
        把服装按网格形变画到一块局部画布上，返回 (RGBA 画布, 左上角 x, y)。
        画布比衣服本身四周多留边距，给摆裙/飘动留出空间。
        """
        cloth_h, cloth_w = self._cloth.shape[:2]

        dest_w = max(32.0, shoulder * 1.05)
        dest_h = max(32.0, dest_w * self._aspect)

        margin_x = int(dest_w * 0.16)
        margin_y = int(dest_h * 0.10)
        canvas_w = int(dest_w) + margin_x * 2
        canvas_h = int(dest_h) + margin_y * 2

        # 画布像素 → 服装归一化坐标 (u, t)，t=0 领口、t=1 下摆
        # 注意：形变场是「可分离」的——每列的缩放/平移只跟行号 t 有关，
        # 所以先算两组一维数组，再用广播展开，比逐像素算 sin/pow 快好几倍。
        u1 = np.arange(canvas_w, dtype=np.float32)
        t1 = np.arange(canvas_h, dtype=np.float32)
        ud = (u1 - margin_x) / max(1.0, float(dest_w))
        td = (t1 - margin_y) / max(1.0, float(dest_h))
        tc = np.clip(td, 0.0, 1.0)

        # 摆裙：运动越快下摆张得越开
        flare = 1.0 + (0.05 + 0.25 * min(1.0, self._speed / 6.0)) * np.power(tc, 1.3)

        # 惯性形变：下摆滞后（水平）、整体起伏（垂直）、褶皱波动
        sway = self._sway * np.power(tc, 1.6)
        lift = self._lift * np.power(tc, 1.2)
        ripple = (0.012 * (1.0 + min(1.0, self._speed / 5.0))
                  * np.sin(td * 5.2 + self._phase) * tc)

        # 逆映射：目标像素 → 服装源像素（us = (ud + bias) * inv + 0.5）
        inv = 1.0 / np.maximum(flare, 0.35)
        bias = (-0.5 - sway - ripple) * inv + 0.5

        map_x = ud[None, :] * (inv * (cloth_w - 1))[:, None] \
            + (bias * (cloth_w - 1))[:, None]
        map_y_row = (td - lift) * (cloth_h - 1)
        map_y = np.empty((canvas_h, canvas_w), np.float32)
        map_y[:] = map_y_row[:, None]

        map_x = map_x.astype(np.float32, copy=False)

        # 定点映射（CV_16SC2）比浮点快一倍多，精度损失在 1/32 像素以内
        map1, map2 = cv2.convertMaps(map_x, map_y, cv2.CV_16SC2)
        warped = cv2.remap(self._cloth_rgba, map1, map2, cv2.INTER_LINEAR,
                           borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))

        origin_x = int(round(cx - dest_w / 2.0)) - margin_x
        origin_y = int(round(neck)) - margin_y
        return warped, origin_x, origin_y

    # ---------------- Temporal Attention ----------------

    def _temporal_fuse(self, rgba):
        canvas_w, canvas_h = self.CANON_SIZE

        small = cv2.resize(rgba, (canvas_w, canvas_h), interpolation=cv2.INTER_AREA)
        small = small.astype(np.float32)

        self._history.append(small)
        while len(self._history) > self.HISTORY_LEN:
            self._history.pop(0)

        if len(self._history) == 1:
            return rgba

        n = len(self._history)
        stack = np.stack(self._history, axis=0)                     # (n, h, w, 4)

        # 帧龄衰减：最新帧 age=0
        ages = np.arange(n - 1, -1, -1, dtype=np.float32)
        age_w = np.exp(-ages / self.AGE_TAU).reshape(n, 1, 1, 1)

        # 运动一致性：与该像素历史均值差得越远，权重越低（抑制闪烁/噪点）
        rgb = stack[:, :, :, :3]
        mean_rgb = rgb.mean(axis=0, keepdims=True)
        deviation = np.abs(rgb - mean_rgb).mean(axis=-1, keepdims=True)
        consistency = np.exp(-deviation / self.CONSISTENCY_K)

        weight = age_w * consistency

        # 运动越大越信任最新帧，否则快速挥手时会出现拖影
        if self._speed > 0.8:
            weight[-1] *= 1.0 + min(2.5, self._speed / 3.5)

        weight += 1e-6
        weight /= weight.sum(axis=0, keepdims=True)

        fused_rgb = (rgb * weight).sum(axis=0)
        fused_alpha = (stack[:, :, :, 3] * weight[:, :, :, 0]).sum(axis=0)

        fused = np.dstack([fused_rgb, fused_alpha])
        fused = np.clip(fused, 0, 255).astype(np.uint8)

        # 回到本帧实际需要的尺寸
        if (fused.shape[1], fused.shape[0]) != (rgba.shape[1], rgba.shape[0]):
            fused = cv2.resize(fused, (rgba.shape[1], rgba.shape[0]),
                               interpolation=cv2.INTER_LINEAR)

        return fused


class PlaceholderOverlayModel(BaseVtonModel):
    """静态贴图版（VTON_MODEL=placeholder），仅用于对比调试，无动态形变。"""

    MODEL_NAME = "placeholder"

    def __init__(self):
        self._cloth = None
        self._cloth_alpha = None
        self._aspect = 1.0
        self._face_cascade = None

    def prepare(self, clothing):
        self._cloth, self._cloth_alpha = extract_garment(clothing)
        self._aspect = float(self._cloth.shape[0]) / float(max(1, self._cloth.shape[1]))
        return self

    def render(self, frame, frame_id):
        if self._cloth is None:
            return frame

        h, w = frame.shape[:2]
        face = self._detect_face(frame)

        if face is not None:
            fx, fy, fw, fh = face
            # 水平对齐人脸中心；肩宽由脸宽估算，领口 = 人脸底部 + 肩宽 × 0.09
            cx = fx + fw // 2
            shoulder = int(fw * 1.9)
            neck = fy + fh + int(shoulder * 0.09)
        else:
            # 没检测到人脸时的保守默认站位（与 DynamicWarp 模型保持一致）
            cx = w // 2
            shoulder = int(w * 0.34)
            neck = int(h * 0.36)

        dest_w = max(24, min(shoulder, w))
        dest_h = max(24, int(dest_w * self._aspect))

        cloth = cv2.resize(self._cloth, (dest_w, dest_h), interpolation=cv2.INTER_AREA)
        alpha = cv2.resize(self._cloth_alpha, (dest_w, dest_h), interpolation=cv2.INTER_AREA)

        out = frame.copy()
        alpha_blend(out, cloth, alpha, cx - dest_w // 2, neck)
        return out

    def _detect_face(self, frame):
        if self._face_cascade is None:
            path = cv2.data.haarcascades + "haarcascade_frontalface_default.xml"
            PlaceholderOverlayModel._face_cascade = cv2.CascadeClassifier(path)

        classifier = PlaceholderOverlayModel._face_cascade
        if classifier is None or classifier.empty():
            return None

        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        faces = classifier.detectMultiScale(gray, 1.1, 5)
        if faces is None or len(faces) == 0:
            return None

        best = max(faces, key=lambda r: int(r[2]) * int(r[3]))
        if best[2] < 24:
            return None
        return tuple(int(v) for v in best)


def _create_model():
    """模型工厂：换成真实 Lucy V-TON 权重时只改这里。"""
    if MODEL_KIND in ("warp", "dynamic", "dynamic-warp", "temporal"):
        return DynamicWarpVtonModel()

    if MODEL_KIND in ("placeholder", "mock", "overlay"):
        return PlaceholderOverlayModel()

    raise RuntimeError(
        "未知模型 VTON_MODEL=%s（可选：warp / placeholder）" % MODEL_KIND)


# ==================== 会话 ====================

class Session(object):
    """一个试衣会话：服装特征 + 时序状态 + 统计。"""

    __slots__ = ("id", "model", "lock", "frames", "dropped", "total_ms",
                 "last_frame_id", "created", "last_error")

    def __init__(self, session_id, model):
        self.id = session_id
        self.model = model
        self.lock = threading.Lock()      # non-blocking 使用
        self.frames = 0
        self.dropped = 0
        self.total_ms = 0.0
        self.last_frame_id = -1
        self.created = time.time()
        self.last_error = None

    def process(self, data, frame_id):
        """在工作线程里执行：返回 JPEG 字节；忙碌/过期/解码失败返回 None。"""
        if not self.lock.acquire(blocking=False):
            self.dropped += 1
            return None
        try:
            if frame_id <= self.last_frame_id:
                # 重传或乱序的旧帧，直接丢弃
                self.dropped += 1
                return None

            frame = decode_image(data)
            if frame is None:
                self.dropped += 1
                return None

            if frame.ndim == 2:
                frame = cv2.cvtColor(frame, cv2.COLOR_GRAY2BGR)
            elif frame.shape[2] == 4:
                frame = cv2.cvtColor(frame, cv2.COLOR_BGRA2BGR)

            start = time.perf_counter()
            try:
                rendered = self.model.render(frame, frame_id)
                self.last_error = None
            except Exception:
                # 模型单帧异常不应该让客户端黑屏：原样返回输入帧
                traceback.print_exc()
                self.last_error = "model error"
                rendered = frame
            elapsed_ms = (time.perf_counter() - start) * 1000.0

            if rendered is None or rendered.size == 0:
                rendered = frame
            if rendered.shape[1] != frame.shape[1] or rendered.shape[0] != frame.shape[0]:
                rendered = cv2.resize(rendered, (frame.shape[1], frame.shape[0]))

            self.frames += 1
            self.total_ms += elapsed_ms
            self.last_frame_id = frame_id

            if elapsed_ms > SLOW_FRAME_MS:
                print("[vton] 慢帧 %.1f ms（frame_id=%d）" % (elapsed_ms, frame_id))

            return encode_jpeg(rendered)
        finally:
            self.lock.release()


_sessions = {}
_sessions_lock = threading.Lock()


def get_session(session_id):
    with _sessions_lock:
        return _sessions.get(session_id)


# ==================== HTTP 接口 ====================

# ==================== 人体骨架关键点（OpenPose / COCO 风格） ====================

POSE_KEYPOINTS = (
    "Nose", "Neck",
    "LShoulder", "RShoulder", "LElbow", "RElbow", "LWrist", "RWrist",
    "MidHip", "LHip", "RHip", "LKnee", "RKnee", "LAnkle", "RAnkle",
)


class BasePoseBackend(object):
    name = "base"

    def estimate(self, bgr):
        """返回 {"keypoints": {name: [x, y, conf]}, "bbox": [x, y, w, h]} 或 None。"""
        raise NotImplementedError


class MediaPipePoseBackend(BasePoseBackend):
    """真正的全身关键点。已安装 mediapipe 时自动启用：
           python -m pip install mediapipe
    """

    name = "mediapipe"

    _INDEX = {
        "Nose": 0,
        "LShoulder": 11, "RShoulder": 12,
        "LElbow": 13, "RElbow": 14,
        "LWrist": 15, "RWrist": 16,
        "LHip": 23, "RHip": 24,
        "LKnee": 25, "RKnee": 26,
        "LAnkle": 27, "RAnkle": 28,
    }

    def __init__(self):
        import mediapipe as mp
        self._pose = mp.solutions.pose.Pose(
            static_image_mode=False,
            model_complexity=1,
            smooth_landmarks=True,
            min_detection_confidence=0.5,
            min_tracking_confidence=0.5,
        )

    def estimate(self, bgr):
        h, w = bgr.shape[:2]
        result = self._pose.process(cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
        if not result.pose_landmarks:
            return None

        landmarks = result.pose_landmarks.landmark
        points = {}
        for name, index in self._INDEX.items():
            lm = landmarks[index]
            points[name] = [float(lm.x * w), float(lm.y * h), float(getattr(lm, "visibility", 1.0))]

        neck = _midpoint(points.get("LShoulder"), points.get("RShoulder"))
        if neck is not None:
            points["Neck"] = neck
        midhip = _midpoint(points.get("LHip"), points.get("RHip"))
        if midhip is not None:
            points["MidHip"] = midhip

        return {"keypoints": points, "bbox": _bbox_from_points(points, w, h)}


class HaarPoseBackend(BasePoseBackend):
    """无 mediapipe 时的兜底：人脸 + 上半身/全身 Haar + 人体比例展开，
    输出与 OpenPose 相同的 15 个关键点（推算点置信度低，便于上层判断）。
    """

    name = "haar"

    def __init__(self):
        base = cv2.data.haarcascades
        self._face = cv2.CascadeClassifier(base + "haarcascade_frontalface_default.xml")
        self._upper = cv2.CascadeClassifier(base + "haarcascade_upperbody.xml")
        self._full = cv2.CascadeClassifier(base + "haarcascade_fullbody.xml")

    def estimate(self, bgr):
        h, w = bgr.shape[:2]
        gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
        gray = cv2.equalizeHist(gray)

        faces = self._face.detectMultiScale(gray, 1.15, 5, minSize=(40, 40))
        if len(faces) == 0:
            return None

        fx, fy, fw, fh = max(faces, key=lambda r: r[2] * r[3])
        cx = fx + fw * 0.5

        uppers = self._upper.detectMultiScale(gray, 1.1, 4, minSize=(int(w * 0.2), int(h * 0.2)))
        fulls = self._full.detectMultiScale(gray, 1.1, 4, minSize=(int(w * 0.3), int(h * 0.4)))

        if len(uppers) > 0:
            ux, uy, uw, uh = max(uppers, key=lambda r: r[2] * r[3])
            shoulder_w = uw * 0.82
            shoulder_y = uy + uh * 0.16
            hip_y = uy + uh * 0.96
            upper_conf = 0.62
        else:
            shoulder_w = max(24.0, fw * 1.9)
            shoulder_y = fy + fh + fh * 0.45
            hip_y = shoulder_y + shoulder_w * 0.90
            upper_conf = 0.42

        torso = max(1.0, hip_y - shoulder_y)
        knee_y = hip_y + torso * 0.95
        ankle_y = hip_y + torso * 1.85
        hip_w = shoulder_w * 0.86

        points = {
            "Nose": [cx, fy + fh * 0.55, 0.80],
            "Neck": [cx, fy + fh + shoulder_w * 0.09, upper_conf],
            "LShoulder": [cx - shoulder_w * 0.5, shoulder_y, upper_conf],
            "RShoulder": [cx + shoulder_w * 0.5, shoulder_y, upper_conf],
            "LElbow": [cx - shoulder_w * 0.62, shoulder_y + torso * 0.52, upper_conf * 0.7],
            "RElbow": [cx + shoulder_w * 0.62, shoulder_y + torso * 0.52, upper_conf * 0.7],
            "LWrist": [cx - shoulder_w * 0.68, shoulder_y + torso * 0.98, upper_conf * 0.5],
            "RWrist": [cx + shoulder_w * 0.68, shoulder_y + torso * 0.98, upper_conf * 0.5],
            "MidHip": [cx, hip_y, upper_conf * 0.8],
            "LHip": [cx - hip_w * 0.5, hip_y, upper_conf * 0.8],
            "RHip": [cx + hip_w * 0.5, hip_y, upper_conf * 0.8],
            "LKnee": [cx - hip_w * 0.45, knee_y, upper_conf * 0.6],
            "RKnee": [cx + hip_w * 0.45, knee_y, upper_conf * 0.6],
            "LAnkle": [cx - hip_w * 0.40, ankle_y, upper_conf * 0.45],
            "RAnkle": [cx + hip_w * 0.40, ankle_y, upper_conf * 0.45],
        }

        if len(fulls) > 0:
            bx, by, bw, bh = max(fulls, key=lambda r: r[2] * r[3])
            bbox = [float(bx), float(by), float(bw), float(bh)]
        else:
            bbox = _bbox_from_points(points, w, h)

        return {"keypoints": points, "bbox": bbox}


def _midpoint(a, b):
    if a is None or b is None:
        return None
    if a[2] <= 0.1 or b[2] <= 0.1:
        return None
    return [(a[0] + b[0]) * 0.5, (a[1] + b[1]) * 0.5, min(a[2], b[2])]


def _bbox_from_points(points, width, height):
    xs = [p[0] for p in points.values() if p[2] > 0.05]
    ys = [p[1] for p in points.values() if p[2] > 0.05]
    if not xs or not ys:
        return [0.0, 0.0, float(width), float(height)]

    pad_x = (max(xs) - min(xs)) * 0.10 + 8.0
    pad_y = (max(ys) - min(ys)) * 0.08 + 8.0
    x0 = max(0.0, min(xs) - pad_x)
    y0 = max(0.0, min(ys) - pad_y)
    x1 = min(float(width), max(xs) + pad_x)
    y1 = min(float(height), max(ys) + pad_y)
    return [x0, y0, x1 - x0, y1 - y0]


class PoseSmoother(object):
    """逐关键点 EMA + 短暂保持：检测抖动或丢帧时输出连续坐标，避免骨架跳动。"""

    def __init__(self, alpha=0.45, hold_seconds=0.6):
        self._alpha = alpha
        self._hold = hold_seconds
        self._smooth = {}
        self._stamp = {}

    def apply(self, raw):
        now = time.time()
        if raw is None:
            fresh = {k: [v[0], v[1], 0.0, now] for k, v in self._smooth.items()
                     if now - self._stamp.get(k, 0.0) <= self._hold}
            if not fresh:
                return None
            return {k: [v[0], v[1], v[2]] for k, v in fresh.items()}

        out = {}
        for name, point in raw.items():
            x, y, conf = float(point[0]), float(point[1]), float(point[2])
            prev = self._smooth.get(name)
            if prev is None or conf < 0.15:
                x, y = (prev[0], prev[1]) if prev is not None else (x, y)
            else:
                a = self._alpha if conf >= prev[2] else self._alpha * 0.6
                x = prev[0] + (x - prev[0]) * a
                y = prev[1] + (y - prev[1]) * a
            self._smooth[name] = (x, y, conf)
            self._stamp[name] = now
            out[name] = [x, y, conf]
        return out


class PoseService(object):
    def __init__(self):
        self._lock = threading.Lock()
        self._smoother = PoseSmoother()
        self._backend = self._create_backend()
        self._last = None
        self._last_time = 0.0

    def _create_backend(self):
        try:
            import mediapipe  # noqa: F401
            backend = MediaPipePoseBackend()
            print("[pose] 使用 mediapipe 全身关键点")
            return backend
        except Exception as exc:
            print("[pose] 未启用 mediapipe（%s），改用 Haar 兜底骨架" % exc)
            return HaarPoseBackend()

    def estimate(self, bgr):
        with self._lock:
            try:
                raw = self._backend.estimate(bgr)
            except Exception:
                traceback.print_exc()
                raw = None

            keypoints = self._smoother.apply(raw)
            if keypoints is None:
                if self._last is not None and time.time() - self._last_time <= 0.6:
                    data = dict(self._last)
                    data["stale"] = True
                    return data
                return {"keypoints": {}, "bbox": [0.0, 0.0, float(bgr.shape[1]), float(bgr.shape[0])],
                        "source": self._backend.name, "stale": True}

            bbox = _bbox_from_keypoints_dict(keypoints, bgr.shape[1], bgr.shape[0]) \
                if raw is None else raw["bbox"]

            data = {
                "keypoints": keypoints,
                "bbox": bbox,
                "source": self._backend.name,
                "stale": False,
            }
            self._last = data
            self._last_time = time.time()
            return data


def _bbox_from_keypoints_dict(keypoints, width, height):
    return _bbox_from_points(keypoints, width, height)


POSE_SERVICE = PoseService()


app = FastAPI(title="Lucy V-TON local service", version="1.0")


@app.post("/v1/pose")
async def pose(request: Request, frame_id: int = 0):
    """输入一帧 JPEG，返回 OpenPose/COCO 风格关键点 + 人体包围框。

    响应示例：
      {"ok": true, "frame_id": 12, "source": "haar", "stale": false,
       "bbox": [x, y, w, h],
       "keypoints": {"Nose": [x, y, conf], "Neck": [...], "LShoulder": [...], ...}}
    """
    data = await request.body()
    image = await run_in_threadpool(decode_image, data)
    if image is None:
        return JSONResponse({"ok": False, "error": "bad image"}, status_code=400)

    result = await run_in_threadpool(POSE_SERVICE.estimate, image)
    result["ok"] = True
    result["frame_id"] = frame_id
    return JSONResponse(result)


@app.get("/health")
def health():
    return PlainTextResponse("ok")


@app.post("/v1/sessions")
async def create_session(request: Request):
    data = await request.body()
    clothing = decode_image(data)
    if clothing is None:
        return PlainTextResponse("服装图解码失败", status_code=400)

    try:
        model = _create_model()
        await run_in_threadpool(model.prepare, clothing)
    except Exception as ex:
        traceback.print_exc()
        return PlainTextResponse("模型初始化失败：%s" % ex, status_code=500)

    session_id = uuid.uuid4().hex[:16]
    with _sessions_lock:
        _sessions[session_id] = Session(session_id, model)

    print("[vton] 新建会话 %s（模型=%s，服装 %dx%d）"
          % (session_id, getattr(model, "MODEL_NAME", MODEL_KIND),
             clothing.shape[1], clothing.shape[0]))
    return PlainTextResponse(session_id)


@app.post("/v1/sessions/{session_id}/frames")
async def push_frame(session_id: str, request: Request, frame_id: int = 0):
    session = get_session(session_id)
    if session is None:
        return PlainTextResponse("会话不存在", status_code=404)

    data = await request.body()
    payload = await run_in_threadpool(session.process, data, frame_id)
    if payload is None:
        # 202：告诉客户端「这帧没算，继续显示上一张」
        return Response(status_code=202)

    return Response(content=payload, media_type="image/jpeg")


@app.get("/v1/sessions/{session_id}")
def session_stats(session_id: str):
    session = get_session(session_id)
    if session is None:
        return PlainTextResponse("会话不存在", status_code=404)

    avg_ms = session.total_ms / session.frames if session.frames else 0.0
    return JSONResponse({
        "session_id": session.id,
        "model": getattr(session.model, "MODEL_NAME", MODEL_KIND),
        "frames": session.frames,
        "dropped": session.dropped,
        "avg_ms": round(avg_ms, 2),
        "uptime_s": round(time.time() - session.created, 1),
        "last_frame_id": session.last_frame_id,
        "last_error": session.last_error,
    })


@app.delete("/v1/sessions/{session_id}")
def delete_session(session_id: str):
    with _sessions_lock:
        session = _sessions.pop(session_id, None)

    if session is not None:
        try:
            session.model.close()
        except Exception:
            traceback.print_exc()
        print("[vton] 释放会话 %s（合成 %d 帧 / 丢弃 %d 帧）"
              % (session.id, session.frames, session.dropped))

    return Response(status_code=204)


if __name__ == "__main__":
    print("Lucy V-TON 本地服务： http://%s:%d  （模型=%s）" % (HOST, PORT, MODEL_KIND))
    uvicorn.run(app, host=HOST, port=PORT, log_level="info")
