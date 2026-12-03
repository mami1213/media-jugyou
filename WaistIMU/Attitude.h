#pragma once

#include <math.h>
#include "Sensors.h"

#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__)
#define WAIST_SMALL_AVR 1
#endif

// 体軸は +X 前、+Y 左、+Z 上。q は体軸から世界座標への回転。
struct Quaternion {
  float w, x, y, z;
};

inline ImuVector toBody(const ImuVector &board) {
  // 基板の加速度軸 +X を右、+Y を頭、+Z を背中の外側に取り付ける。
  return {-board.z, -board.x, board.y};
}

inline float norm3(const ImuVector &v) {
  return sqrtf(v.x * v.x + v.y * v.y + v.z * v.z);
}

#ifdef WAIST_SMALL_AVR
// 4 成分とも同じ内積を使い、ATmega168 のフラッシュに演算を一度だけ置く。
static __attribute__((noinline)) float weightedSum(const Quaternion &a,
                                                   float w, float x, float y, float z) {
  return a.w*w + a.x*x + a.y*y + a.z*z;
}
#endif

inline Quaternion multiplyQ(const Quaternion &a, const Quaternion &b) {
#ifdef WAIST_SMALL_AVR
  return {weightedSum(a, b.w, -b.x, -b.y, -b.z), weightedSum(a, b.x, b.w, b.z, -b.y),
          weightedSum(a, b.y, -b.z, b.w, b.x), weightedSum(a, b.z, b.y, -b.x, b.w)};
#else
  return {a.w*b.w - a.x*b.x - a.y*b.y - a.z*b.z,
          a.w*b.x + a.x*b.w + a.y*b.z - a.z*b.y,
          a.w*b.y - a.x*b.z + a.y*b.w + a.z*b.x,
          a.w*b.z + a.x*b.y - a.y*b.x + a.z*b.w};
#endif
}

#ifdef WAIST_SMALL_AVR
inline Quaternion conjugateQ(const Quaternion &q) {
  return {q.w, -q.x, -q.y, -q.z};
}

// 168では重力・地磁気・姿勢表示の回転に同じクォータニオン積を使う。
static __attribute__((noinline)) Quaternion rotateVectorQ(const Quaternion &q, const Quaternion &v) {
  return multiplyQ(multiplyQ(q, v), conjugateQ(q));
}

static __attribute__((noinline)) Quaternion upInBody(const Quaternion &q) {
  return rotateVectorQ(conjugateQ(q), {0, 0, 0, 1});
}
#endif

class WaistAttitude {
 public:
  void reset(const ImuVector &upBody) {
#ifdef WAIST_SMALL_AVR
    // 重力方向から直接初期化する。水平回転の原点は z を送った姿勢。
    const float g = norm3(upBody);
    if (g > 0) {
      const float diagonal = g + fabsf(upBody.z);
      const float inv = 1.0f / sqrtf(2.0f*g*diagonal);
      if (upBody.z >= 0) {
        q = {diagonal*inv, upBody.y*inv, -upBody.x*inv, 0};
      } else {
        q = {upBody.y*inv, diagonal*inv, 0, upBody.x*inv};
      }
    } else {
      q = {1, 0, 0, 0};
    }
#else
    const float roll = atan2f(upBody.y, upBody.z);
    const float pitch = atan2f(-upBody.x, hypotf(upBody.y, upBody.z));
    const float cr = cosf(roll * 0.5f), sr = sinf(roll * 0.5f);
    const float cp = cosf(pitch * 0.5f), sp = sinf(pitch * 0.5f);
    q = {cp*cr, cp*sr, sp*cr, -sp*sr};
#endif
    inverseNeutral = {q.w, -q.x, -q.y, -q.z};
    haveNorth = false;
  }

  // クォータニオン相補フィルタ。地磁気は水平回転の補正だけに使う。
  // 戻り値は今回、地磁気の水平成分を利用できたか。
  bool update(const ImuVector &acc, const ImuVector &gyro,
              const ImuVector *mag, float dt) {
    ImuVector rate = gyro;
#ifdef WAIST_SMALL_AVR
    const Quaternion up = upInBody(q);
#else
    const ImuVector up = {2*(q.x*q.z - q.w*q.y),
                          2*(q.y*q.z + q.w*q.x),
                          1 - 2*(q.x*q.x + q.y*q.y)};
#endif

    // 加速度の大きさが 1 g から離れたときは傾き補正を弱める。
    const float g = norm3(acc);
    const float weight = 1.0f - fabsf(g - 1.0f) / 0.20f;
    if (weight > 0) {
      const float k = 2.0f * weight / g;
      rate.x += k * (acc.y*up.z - acc.z*up.y);
      rate.y += k * (acc.z*up.x - acc.x*up.z);
      rate.z += k * (acc.x*up.y - acc.y*up.x);
    }

    bool usedMag = false;
    if (mag) {
#ifdef WAIST_SMALL_AVR
      const Quaternion worldMag = rotateVectorQ(q, {0, mag->x, mag->y, mag->z});
      const float mx = worldMag.x, my = worldMag.y;
      const float horizontal = sqrtf(mx*mx + my*my);
#else
      const float mx = (1 - 2*(q.y*q.y + q.z*q.z))*mag->x
                       + 2*(q.x*q.y - q.w*q.z)*mag->y
                       + 2*(q.x*q.z + q.w*q.y)*mag->z;
      const float my = 2*(q.x*q.y + q.w*q.z)*mag->x
                       + (1 - 2*(q.x*q.x + q.z*q.z))*mag->y
                       + 2*(q.y*q.z - q.w*q.x)*mag->z;
      const float horizontal = hypotf(mx, my);
#endif
      if (horizontal > 5.0f) {  // µT
        if (!haveNorth) {
          northX = mx / horizontal;
          northY = my / horizontal;
          haveNorth = true;
        }
        const float headingError = (mx*northY - my*northX) / horizontal;
        const float correction = 1.5f * headingError;
        rate.x += correction * up.x;
        rate.y += correction * up.y;
        rate.z += correction * up.z;
        usedMag = true;
      }
    }

    const Quaternion omega = {0, rate.x, rate.y, rate.z};
    const Quaternion dq = multiplyQ(q, omega);
    const float h = dt * 0.5f;
    q.w += h*dq.w; q.x += h*dq.x; q.y += h*dq.y; q.z += h*dq.z;
    const float inv = 1.0f / sqrtf(q.w*q.w + q.x*q.x + q.y*q.y + q.z*q.z);
    q.w *= inv; q.x *= inv; q.y *= inv; q.z *= inv;
    return usedMag;
  }

  // 基準姿勢からの Z-Y-X オイラー角。戻り値の順は右傾、前傾、左旋回。
  ImuVector angles() const {
    const Quaternion r = multiplyQ(inverseNeutral, q);
#ifdef WAIST_SMALL_AVR
    const Quaternion up = upInBody(r);
    const Quaternion forward = rotateVectorQ(r, {0, 1, 0, 0});
    const float horizontal = sqrtf(forward.x*forward.x + forward.y*forward.y);
    return {angleDegrees(up.y, up.z), angleDegrees(-up.x, horizontal), angleDegrees(forward.y, forward.x)};
#else
    const float sinPitch = fmaxf(-1.0f, fminf(1.0f, 2*(r.w*r.y - r.z*r.x)));
    const float deg = 57.2957795f;
    return {deg * atan2f(2*(r.w*r.x + r.y*r.z), 1 - 2*(r.x*r.x + r.y*r.y)),
            deg * asinf(sinPitch),
            deg * atan2f(2*(r.w*r.z + r.x*r.y), 1 - 2*(r.y*r.y + r.z*r.z))};
#endif
  }

 private:
#ifdef WAIST_SMALL_AVR
  // 第一八分円の atan を三次式で近似してから象限を戻す。誤差は約 0.09 度以内。
  static float angleDegrees(float y, float x) {
    const float ax = fabsf(x), ay = fabsf(y);
    if (ax == 0 && ay == 0) return 0;
    const bool steep = ay > ax;
    const float t = steep ? ax / ay : ay / ax;
    float a = t * (45 + (1 - t) * (14.0206f + 3.7987f*t));
    if (steep) a = 90 - a;
    if (x < 0) a = 180 - a;
    return y < 0 ? -a : a;
  }
#endif
  Quaternion q = {1, 0, 0, 0};
  Quaternion inverseNeutral = {1, 0, 0, 0};
  bool haveNorth = false;
  float northX = 0, northY = 0;
};
