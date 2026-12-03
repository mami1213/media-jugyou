// Arduino Nano (ATmega168 / ATmega328P) + MPU-92/65。計測用シリアルは115200 bps。
// m: センサー一式を手で全方向に回して地磁気校正。z: 腰に装着して直立・静止。
// 正の角度は、腰の前傾・本人の右への傾き・上から見て左回り。
#if defined(WAIST_RADIO_DESK)
#include "WaistRadioDesk.h"
#else
#include <EEPROM.h>
#include <stddef.h>
#include "Attitude.h"
#include "WaistServos.h"
#if defined(WAIST_RADIO_BELT)
#include "WaistRadioBelt.h"
#endif

// 168では短い状態コードを使い、詳しい説明はPC側のGUIで表示する。
#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__) || defined(WAIST_RADIO_BELT)
#define WAIST_STATUS(shortText, fullText) F(shortText)
#else
#define WAIST_STATUS(shortText, fullText) F(fullText)
#endif

WaistSensors sensors;
WaistAttitude attitude;
ImuVector gyroBias;
bool tracking = false;
bool calibratedMag = false;
bool magRecent = false;
uint32_t sampleTimeUs, pollTimeUs, printTimeMs, magTimeMs;
uint32_t servoContactMs;
bool servoPoseInRange = false;
bool paperMode = false;
uint8_t pendingPaperBytes = 0;
int8_t pendingPaperLeft = 0, paperLeft = 0, paperRight = 0;
constexpr uint32_t magFreshMs = 250UL;
constexpr uint32_t realtimeMagDriveLimitMs = magFreshMs + 2000UL;

void reportLeftPulse() {
#if defined(WAIST_RADIO_BELT)
  // 無線版は短い姿勢フレームと状態コードだけを下流に送る。
  return;
#else
  // OCR1A の設定値を µs で通知する。出力停止中は 0。
  static uint16_t lastPulseUs = 0;
  const uint16_t pulseUs = WaistServos::active() ? OCR1A / 2U : 0;
  if (pulseUs == lastPulseUs) return;
  lastPulseUs = pulseUs;
  Serial.print(F("#P"));
  Serial.println(pulseUs);
#endif
}

void servoStatus(char code) {
  Serial.print(F("#S"));
  Serial.println(code);
  reportLeftPulse();
}

void reportServoMode() {
  if (!WaistServos::useRightServo) servoStatus('L');
  else if (WaistServos::useBenchRange) servoStatus('B');
}

void stopAndReport(char reason) {
  WaistServos::stop();
  pendingPaperBytes = 0;
  servoStatus(reason);
}

void stopIfDriving(char reason) {
  if (WaistServos::active()) stopAndReport(reason);
}

void requestServoStart(bool paper) {
  const bool driving = WaistServos::active();
  if (driving && paperMode != paper) return;
  reportServoMode();
  if (!WaistServos::configured()) { servoStatus('C'); return; }
  if (!tracking || !magRecent || millis() - magTimeMs >= magFreshMs
      || micros() - sampleTimeUs >= 100000UL) { servoStatus('N'); return; }
  if (!servoPoseInRange) { servoStatus('R'); return; }
  if (!driving || !paper) servoContactMs = millis();
  if (!driving) {
    paperMode = paper;
    paperLeft = paperRight = -50;
    WaistServos::arm();
  }
  servoStatus('1');
}

// 最後の数十バイトに地磁気校正を保存する。センサーを交換したら m で再校正。
struct MagCalibration {
  uint16_t version;
  uint8_t chip;
  float offset[3], scale[3];  // MPU 座標系 x, y, z
  float fieldUT;
  uint16_t checksum;
};
MagCalibration magCal = {};

uint16_t calibrationChecksum() {
  uint16_t crc = 0xffff;
  const uint8_t *p = reinterpret_cast<const uint8_t *>(&magCal);
  for (size_t i = 0; i < offsetof(MagCalibration, checksum); ++i) {
    crc ^= p[i];
    for (uint8_t bit = 0; bit < 8; ++bit) {
      crc = (crc & 1) ? ((crc >> 1) ^ 0xa001) : (crc >> 1);
    }
  }
  return crc;
}

int calibrationAddress() {
  return EEPROM.length() - sizeof(MagCalibration);
}

void calibrateMag() {
  if (!sensors.hasMag()) {
    Serial.println(WAIST_STATUS("#M-", "# No AK8963. Use z for 6-axis tracking."));
    return;
  }
  tracking = false;
  Serial.println(WAIST_STATUS("#M", "# Rotate the whole sensor assembly slowly in ALL directions for 30 s."));
  float lo[3] = {1e6f, 1e6f, 1e6f}, hi[3] = {-1e6f, -1e6f, -1e6f};
  uint16_t count = 0;
  const uint32_t start = millis();
  while (millis() - start < 30000UL) {
#if defined(WAIST_RADIO_BELT)
    Serial.service();
#endif
    ImuVector m;
    if (sensors.readMag(m)) {
      const float value[] = {m.x, m.y, m.z};
      for (uint8_t axis = 0; axis < 3; ++axis) {
        lo[axis] = fminf(lo[axis], value[axis]);
        hi[axis] = fmaxf(hi[axis], value[axis]);
      }
      ++count;
    }
    delay(5);
  }

  float radius[3];
  for (uint8_t axis = 0; axis < 3; ++axis) radius[axis] = (hi[axis] - lo[axis]) / 2;
  const float smallest = fminf(radius[0], fminf(radius[1], radius[2]));
  const float largest = fmaxf(radius[0], fmaxf(radius[1], radius[2]));
  if (count < 300 || smallest < 15 || largest > 100 || largest > 2.5f*smallest) {
    Serial.println(WAIST_STATUS("#MF", "# Mag calibration rejected. Move away from metal and retry m; or use z."));
    return;
  }
  magCal.version = 0x5701;
  magCal.chip = sensors.chipId();
  magCal.fieldUT = (radius[0] + radius[1] + radius[2]) / 3;
  for (uint8_t axis = 0; axis < 3; ++axis) {
    magCal.offset[axis] = (hi[axis] + lo[axis]) / 2;
    magCal.scale[axis] = magCal.fieldUT / radius[axis];
  }
  magCal.checksum = calibrationChecksum();
  EEPROM.put(calibrationAddress(), magCal);
  calibratedMag = true;
  Serial.println(WAIST_STATUS("#MS", "# Mag calibration saved. Mount on waist, stand still and send z."));
}

void setNeutral() {
  tracking = false;
  servoPoseInRange = false;
  Serial.println(WAIST_STATUS("#Z", "# Stand upright and still for 2 s."));
  ImuVector sumA = {0, 0, 0}, sumG = {0, 0, 0}, firstA = {0, 0, 0};
  const uint16_t samples = 200;
  for (uint16_t i = 0; i < samples; ++i) {
#if defined(WAIST_RADIO_BELT)
    Serial.service();
#endif
    ImuVector a, g;
    if (!sensors.readMotion(a, g)) {
      Serial.println(WAIST_STATUS("#ER", "# IMU read error. Check wiring and retry z."));
      return;
    }
    if (i == 0) firstA = a;
    const ImuVector delta = {a.x-firstA.x, a.y-firstA.y, a.z-firstA.z};
    if (fabsf(norm3(a) - 1) > 0.12f || norm3(delta) > 0.09f || norm3(g) > 0.10f) {
      Serial.println(WAIST_STATUS("#ZM", "# Motion detected. Stand still and retry z."));
      return;
    }
    sumA.x += a.x; sumA.y += a.y; sumA.z += a.z;
    sumG.x += g.x; sumG.y += g.y; sumG.z += g.z;
    delay(10);
  }
  gyroBias = {sumG.x/samples, sumG.y/samples, sumG.z/samples};
  attitude.reset(toBody(sumA));  // 方向だけを使う
  magRecent = false;
  tracking = true;
  Serial.println(WAIST_STATUS("#OK", "ms,forward_deg,right_deg,left_turn_deg,axes"));
  Serial.println(F("#SP"));
  sampleTimeUs = pollTimeUs = micros();
  printTimeMs = millis();
}

bool readBodyMag(ImuVector &body) {
  ImuVector m;
  if (!calibratedMag || !sensors.readMag(m)) return false;
  const ImuVector corrected = {(m.x-magCal.offset[0]) * magCal.scale[0],
                               (m.y-magCal.offset[1]) * magCal.scale[1],
                               (m.z-magCal.offset[2]) * magCal.scale[2]};
  // 基準強度から大きく外れた地磁気は、姿勢の補正に使わない。
  const float field = norm3(corrected);
  if (fabsf(field - magCal.fieldUT) > 0.30f * magCal.fieldUT) return false;
  body = toBody(corrected);
  return true;
}

void setup() {
  WaistServos::stop();
  Serial.begin(115200);
  if (!sensors.begin()) {
#if defined(WAIST_RADIO_BELT)
    Serial.println(F("#EINIT"));
#else
    Serial.print(WAIST_STATUS("#EINIT ", "# MPU init failed. WHO_AM_I=0x"));
    Serial.println(sensors.chipId(), HEX);
#endif
#if !defined(__AVR_ATmega168__) && !defined(__AVR_ATmega168P__)
    Serial.println(F("# Check power, level shifting, A4/A5 and CS. Then reset Nano."));
#endif
    return;
  }
#if defined(WAIST_RADIO_BELT)
  Serial.println(F("#BOOT"));
#else
  Serial.print(WAIST_STATUS("#BOOT ", "# WHO_AM_I=0x")); Serial.print(sensors.chipId(), HEX);
  Serial.print(F(" I2C=0x")); Serial.println(sensors.address(), HEX);
#endif
  Serial.println(F("#SP"));
  reportServoMode();
  if (sensors.hasMag()) {
    EEPROM.get(calibrationAddress(), magCal);
    calibratedMag = magCal.version == 0x5701 && magCal.chip == sensors.chipId()
                    && magCal.checksum == calibrationChecksum();
    if (calibratedMag) Serial.println(WAIST_STATUS("#M1", "# AK8963 ready; saved calibration loaded."));
    else Serial.println(WAIST_STATUS("#M0", "# AK8963 ready. Send m to enable 9-axis; z alone starts 6-axis."));
  } else {
    Serial.println(WAIST_STATUS("#M-", "# No usable AK8963. 6-axis mode; heading will drift."));
  }
#if !defined(__AVR_ATmega168__) && !defined(__AVR_ATmega168P__)
  Serial.println(F("# Mount +X right, +Y up, +Z back. Stand still and send z to start."));
#endif
}

#if !defined(WAIST_RADIO_BELT)
void printAngle(float degrees) {
  // 値の範囲は±180°。小数1桁を整数で出力し、168のフラッシュを節約する。
  const uint16_t tenths = static_cast<uint16_t>(fabsf(degrees) * 10.0f + 0.5f);
  if (signbit(degrees) && tenths != 0) Serial.write('-');
  Serial.print(tenths / 10);
  Serial.write('.');
  Serial.write('0' + tenths % 10);
}
#endif

void readServoCommand(uint8_t command) {
  // t、左、右の順。各値は 0～100% に 128 を加える。左右がそろった時点で反映する。
  const uint8_t stretch = command - 128;
  if (pendingPaperBytes && stretch <= 100) {
    const int8_t target = 2 * stretch - 100;
    if (--pendingPaperBytes) {
      pendingPaperLeft = target;
    } else {
      paperLeft = pendingPaperLeft;
      paperRight = target;
      servoContactMs = millis();
    }
    return;
  }
  pendingPaperBytes = 0;
  switch (command) {
    case 'm': case 'M':
    case 'z': case 'Z':
      stopIfDriving('0');
#if defined(WAIST_RADIO_BELT)
      Serial.invalidatePose();
#endif
      if (command == 'm' || command == 'M') calibrateMag();
      else setNeutral();
#if defined(WAIST_RADIO_BELT)
      Serial.discardInput();  // Ignore commands queued during calibration.
#endif
      break;
    case 's': case 'p': requestServoStart(command == 'p'); break;
    case 't': if (WaistServos::active() && paperMode) pendingPaperBytes = 2; break;
    case 'k': if (WaistServos::active() && !paperMode) servoContactMs = millis(); break;
    case 'x': stopAndReport('0'); break;
  }
}

void loop() {
  if (WaistServos::active()) {
    const uint32_t nowMs = millis();
    if (nowMs - servoContactMs >= 900UL) stopIfDriving('0');
    // pモードでは、地磁気補正が途切れても新しい6軸姿勢で連動を続ける。
    else if (!paperMode && nowMs - magTimeMs >= realtimeMagDriveLimitMs) stopIfDriving('N');
  }
  if (Serial.available()) readServoCommand(Serial.read());
  if (!tracking) return;
  const uint32_t nowUs = micros();
  if (nowUs - pollTimeUs < 10000UL) return;  // 推定 約100 Hz
  pollTimeUs = nowUs;
  ImuVector a, g;
  if (nowUs - sampleTimeUs > 100000UL) {
    tracking = false;
#if defined(WAIST_RADIO_BELT)
    Serial.invalidatePose();
#endif
    stopIfDriving('N');
    Serial.println(WAIST_STATUS("#EG", "# IMU data gap. Check wiring, stand still and send z."));
    return;
  }
  if (!sensors.readMotion(a, g)) return;
  const float dt = (nowUs - sampleTimeUs) * 1e-6f;
  sampleTimeUs = nowUs;
  g.x -= gyroBias.x; g.y -= gyroBias.y; g.z -= gyroBias.z;
  ImuVector magBody;
  const bool haveMag = readBodyMag(magBody);
  const bool usedMag = attitude.update(toBody(a), toBody(g), haveMag ? &magBody : nullptr, dt);
  const uint32_t nowMs = millis();
  if (usedMag) {
    magRecent = true;
    magTimeMs = nowMs;
  } else if (nowMs - magTimeMs >= magFreshMs) {
    // 地磁気が欠けている間は、加速度とジャイロによる姿勢を6軸として送信する。
    magRecent = false;
  }
  if (nowMs - printTimeMs < 50UL) return;  // CSV 約20 Hz
  printTimeMs = nowMs;
  const ImuVector e = attitude.angles();
  // ±180°の折り返しと、旋回角が不定になる垂直姿勢に入る手前で止める。
  servoPoseInRange = fabsf(e.z) < 150 && fabsf(e.y) < 70;
  if (WaistServos::active()) {
    if (servoPoseInRange) {
      int8_t left = paperLeft, right = paperRight;
      if (!paperMode) {
        // Imaginary Joint 図3・条件1。e.z は左旋回が正、仮想の尾は右曲げが正。
        const int16_t yawPercent = static_cast<int16_t>(e.z * (100.0f / 90.0f));
        right = constrain(yawPercent, -100, 100);
        left = -right;
      }
      WaistServos::update(left, right, nowMs, paperMode);
      reportLeftPulse();
    } else {
      stopIfDriving('R');
    }
  }
#if defined(WAIST_RADIO_BELT)
  Serial.pose(nowMs, e.y, e.x, e.z, magRecent ? 9 : 6);
#else
  Serial.print(nowMs); Serial.print(',');
  printAngle(e.y); Serial.print(',');
  printAngle(e.x); Serial.print(',');
  printAngle(e.z); Serial.print(',');
  Serial.println(magRecent ? '9' : '6');
#endif
}
#endif
