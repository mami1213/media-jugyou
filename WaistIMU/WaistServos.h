#pragma once

#include <Arduino.h>

// Classic Nano 16 MHz: D9 = OC1A (左腰), D10 = OC1B (右腰)。
namespace WaistServos {
struct PulseRange {
  int16_t compressed, center, extended;
};

// 単位 µs。並びは「パッド間隔が狭い端・中立・広い端」。
// 左右とも、パルスを増やすとパッド間隔が狭まる。
constexpr bool useBenchRange = false;
constexpr bool useRightServo = true;  // false は左D9のみ。
constexpr PulseRange leftBenchPulses  = {1520, 1500, 1480};
constexpr PulseRange rightBenchPulses = {1550, 1500, 1450};

// 使用する側の実測値を記録してから useBenchRange を false にする。0 は未測定。
constexpr PulseRange leftMeasuredPulses  = {1850, 1410, 995};  // 固定柱の左端から可動柱の右端まで15、31.5、48 mm
constexpr PulseRange rightMeasuredPulses = {1650, 1185, 900};  // 同じ測り方で14、30.5、47 mm
constexpr PulseRange leftPulses = useBenchRange ? leftBenchPulses : leftMeasuredPulses;
constexpr PulseRange rightPulses = useBenchRange ? rightBenchPulses : rightMeasuredPulses;

constexpr uint8_t signalPins = _BV(PB1) | _BV(PB2);
constexpr uint8_t compareOutputs = _BV(COM1A1) | (useRightServo ? _BV(COM1B1) : 0);
constexpr uint8_t pwmMode = _BV(WGM13) | _BV(WGM12);
constexpr uint16_t frameTop = 39999;  // 16 MHz / 8 / 40000 = 50 Hz
static_assert(F_CPU == 16000000UL, "WaistServos requires a 16 MHz classic Nano");

constexpr bool valid(const PulseRange &s) {
  // 500～2500 は入力値の妥当性確認用。出力範囲は選択した三点値で決まる。
  return s.compressed >= 500 && s.compressed <= 2500 && s.extended >= 500 && s.extended <= 2500 &&
         ((s.compressed < s.center && s.center < s.extended) ||
          (s.compressed > s.center && s.center > s.extended));
}

constexpr bool configured() {
  return valid(leftPulses) && (!useRightServo || valid(rightPulses));
}

static bool enabled = false;
static int8_t leftPosition = 0, rightPosition = 0;
static int8_t leftStart = 0, rightStart = 0;
static int8_t leftTarget = 0, rightTarget = 0;
static uint16_t rampStartedMs = 0;

inline bool active() { return enabled; }

inline void stop() {
  if (enabled) {
    // 現在のパルスを完了し、次の立ち上がりの手前で停止する。
    for (uint16_t attempt = 0; attempt < 4096; ++attempt) {
      if (static_cast<uint16_t>(TCNT1 - 5002) < frameTop - 64 - 5002) break;
    }
  }
  TCCR1B = 0;
  PORTB &= ~signalPins;
  // 通常モードで比較出力を強制的にLOWにしてから切り離す。
  TCCR1A = compareOutputs;
  TCCR1C = _BV(FOC1A) | _BV(FOC1B);
  TCCR1A = 0;
  DDRB |= signalPins;
  enabled = false;
}

inline bool arm() {
  if (!configured()) { stop(); return false; }
  if (enabled) return true;
  stop();
  // 比較値は通常モードで設定し、TOPはクロックを止めたままモード14で設定する。
  OCR1A = 2U * leftPulses.center;
  if (useRightServo) OCR1B = 2U * rightPulses.center;
  TCCR1A = _BV(WGM11);
  TCCR1B = pwmMode;
  ICR1 = frameTop;
  // TCNT1への書き込み直後にTOP一致を取りこぼさない位置から始める。
  TCNT1 = frameTop - 32;
  TCCR1A = compareOutputs | _BV(WGM11);
  TCCR1B = pwmMode | _BV(CS11);
  leftPosition = rightPosition = 0;
  leftTarget = rightTarget = 0;
  enabled = true;
  return true;
}

inline int8_t stepToward(int8_t value, int8_t target) {
  return constrain(target, value - 4, value + 4);
}

constexpr bool fitsShortProduct(const PulseRange &s) {
  return s.compressed - s.center <= 655 && s.center - s.compressed <= 655 &&
         s.extended - s.center <= 655 && s.center - s.extended <= 655;
}

inline uint16_t pulseTicks(const PulseRange &s, int8_t percent) {
  const int16_t span = (percent < 0 ? s.compressed : s.extended) - s.center;
  const uint8_t amount = abs(percent);
  // 実測した幅は積が16ビットに収まる。より広い校正にも同じ式を使える。
  if (fitsShortProduct(leftPulses) && (!useRightServo || fitsShortProduct(rightPulses))) {
    const uint16_t offset = static_cast<uint16_t>(abs(span)) * amount / 100U;
    return 2U * (span < 0 ? s.center - offset : s.center + offset);
  }
  return 2U * (s.center + static_cast<int32_t>(span) * amount / 100);
}

// +100はパッド間隔が広い端。WaistIMUは約50 msごとに両側を更新する。
inline void update(int8_t left, int8_t right, uint16_t nowMs, bool paper) {
  if (paper) {
    if (leftPosition != leftTarget || rightPosition != rightTarget) {
      const uint16_t elapsedMs = nowMs - rampStartedMs;
      const int16_t step = elapsedMs < 500U ? elapsedMs / 50U : 10;
      leftPosition = leftStart + (leftTarget - leftStart) * step / 10;
      rightPosition = rightStart + (rightTarget - rightStart) * step / 10;
    }
    if (left != leftTarget || right != rightTarget) {
      leftStart = leftPosition;
      rightStart = rightPosition;
      leftTarget = left;
      rightTarget = right;
      rampStartedMs = nowMs;
    }
  } else {
    leftPosition = stepToward(leftPosition, left);
    rightPosition = stepToward(rightPosition, right);
  }
  const uint16_t leftTicks = pulseTicks(leftPulses, leftPosition);
  if (useRightServo) {
    const uint16_t rightTicks = pulseTicks(rightPulses, rightPosition);
    // BOTTOMで両側の比較値が同時に反映されるよう、周期の終端を避ける。
    const uint8_t interruptState = SREG;
    noInterrupts();
    while (TCNT1 >= frameTop - 32) {}
    OCR1A = leftTicks;
    OCR1B = rightTicks;
    SREG = interruptState;
  } else {
    OCR1A = leftTicks;
  }
}
}
