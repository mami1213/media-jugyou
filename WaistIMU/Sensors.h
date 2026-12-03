#pragma once

#include <Arduino.h>
#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__)
#include "NanoI2c.h"
#else
#include <Wire.h>
#endif

struct ImuVector {
  float x, y, z;
};

class WaistSensors {
 public:
  bool begin() {
    motionReady_ = false;
    magReady_ = false;
    address_ = 0;
    chip_ = 0;
#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__)
    NanoI2c::begin();
#else
    Wire.begin();
    Wire.setClock(400000UL);
#if defined(ARDUINO_ARCH_AVR) || defined(WIRE_HAS_TIMEOUT)
    Wire.setWireTimeout(5000UL, true);  // Arduino AVR Boards 1.8.3 以降
#endif
#endif
    delay(100);
    for (uint8_t candidate = 0x68; candidate <= 0x69; ++candidate) {
      uint8_t id;
      if (!readBytes(candidate, WHO_AM_I, &id, 1)) continue;
      address_ = candidate;
      chip_ = id;
      if (id == 0x70 || id == 0x71 || id == 0x73) break;
    }
    if (chip_ != 0x70 && chip_ != 0x71 && chip_ != 0x73) return false;
    if (!writeByte(address_, PWR_MGMT_1, 0x80)) return false;
    delay(100);  // リセット完了を待つ
    if (!writeByte(address_, PWR_MGMT_1, 0x01)) return false;
    delay(50);   // ジャイロの起動待ち
    // 0x19から順に200 Hz、20 Hz帯域、±500 °/s、±4 g、約20 Hz帯域。
    for (uint8_t reg = SMPLRT_DIV; reg <= ACCEL_CONFIG2; ++reg) {
      const bool range = reg == GYRO_CONFIG || reg == ACCEL_CONFIG;
      if (!writeByte(address_, reg, range ? 0x08 : 0x04)) return false;
    }
    motionReady_ = true;
    if (chip_ != 0x70) magReady_ = beginMag();
    return motionReady_;
  }

  bool hasMag() const { return magReady_; }
  uint8_t chipId() const { return chip_; }
  uint8_t address() const { return address_; }

  bool readMotion(ImuVector &accelG, ImuVector &gyroRadS) {
    uint8_t data[14];  // 加速度6バイト、温度2バイト、角速度6バイト
    if (!motionReady_ || !readBytes(address_, ACCEL_XOUT_H, data, 14)) return false;
    readAxes(data, 1.0f / 8192.0f, accelG);
    readAxes(data + 8, 0.01745329252f / 65.5f, gyroRadS);
    return true;
  }

  bool readMag(ImuVector &magUT) {
    uint8_t status;
    if (!magReady_ || !readBytes(AK_ADDRESS, AK_ST1, &status, 1) || !(status & 0x01)) return false;
    uint8_t data[7];  // ST2まで読むと次の測定データを取得できる
    if (!readBytes(AK_ADDRESS, AK_HXL, data, 7)) return false;
    if ((data[6] & 0x18) != 0x10) return false;  // 16ビット測定かつオーバーフローなし
    // ST1のDORは前のサンプルの欠落を表す。最新の有効サンプルは使用できる。
    magUT.x = scaledWord(data[3], data[2], magScale_[1]);
    magUT.y = scaledWord(data[1], data[0], magScale_[0]);
    magUT.z = -scaledWord(data[5], data[4], magScale_[2]);  // AK8963 → MPU座標系
    return true;
  }

 private:
  enum : uint8_t {
    SMPLRT_DIV = 0x19, CONFIG = 0x1A, GYRO_CONFIG = 0x1B,
    ACCEL_CONFIG = 0x1C, ACCEL_CONFIG2 = 0x1D, INT_PIN_CFG = 0x37,
    ACCEL_XOUT_H = 0x3B, USER_CTRL = 0x6A, PWR_MGMT_1 = 0x6B, WHO_AM_I = 0x75,
    AK_ADDRESS = 0x0C, AK_WIA = 0x00, AK_ST1 = 0x02, AK_HXL = 0x03,
    AK_CNTL1 = 0x0A, AK_ASAX = 0x10
  };

  uint8_t address_ = 0, chip_ = 0;
  bool motionReady_ = false, magReady_ = false;
  float magScale_[3];

  static int16_t signedWord(uint8_t hi, uint8_t lo) {
    return static_cast<int16_t>((static_cast<uint16_t>(hi) << 8) | lo);
  }

  static __attribute__((noinline)) float scaledWord(uint8_t hi, uint8_t lo, float scale) {
    return signedWord(hi, lo) * scale;
  }

  static __attribute__((noinline)) void readAxes(const uint8_t *data, float scale, ImuVector &axes) {
    axes.x = scaledWord(data[0], data[1], scale);
    axes.y = scaledWord(data[2], data[3], scale);
    axes.z = scaledWord(data[4], data[5], scale);
  }

  static bool writeByte(uint8_t addr, uint8_t reg, uint8_t value) {
#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__)
    return NanoI2c::writeByte(addr, reg, value);
#else
    Wire.beginTransmission(addr);
    Wire.write(reg);
    Wire.write(value);
    return Wire.endTransmission() == 0;
#endif
  }

  static bool readBytes(uint8_t addr, uint8_t reg, uint8_t *data, uint8_t count) {
#if defined(__AVR_ATmega168__) || defined(__AVR_ATmega168P__)
    return NanoI2c::readBytes(addr, reg, data, count);
#else
    Wire.beginTransmission(addr);
    Wire.write(reg);
    if (Wire.endTransmission(false) != 0 || Wire.requestFrom(addr, count) != count) return false;
    for (uint8_t i = 0; i < count; ++i) data[i] = Wire.read();
    return true;
#endif
  }

  static bool setMagMode(uint8_t mode) {
    if (!writeByte(AK_ADDRESS, AK_CNTL1, mode)) return false;
    delay(1);  // モード切り替えには最小100 µs必要
    return true;
  }

  bool beginMag() {
    // バイパスによりNanoからAK8963へ直接アクセスする。
    if (!writeByte(address_, USER_CTRL, 0x00) || !writeByte(address_, INT_PIN_CFG, 0x02)) return false;
    delay(5);
    uint8_t id, asa[3];
    if (!readBytes(AK_ADDRESS, AK_WIA, &id, 1) || id != 0x48) return false;
    if (!setMagMode(0x00) || !setMagMode(0x0F)) return false;
    bool readTrim = readBytes(AK_ADDRESS, AK_ASAX, asa, 3);
    if (!setMagMode(0x00) || !readTrim) return false;
    for (uint8_t i = 0; i < 3; ++i) {
      magScale_[i] = (asa[i] + 128) * (0.15f / 256.0f);
    }
    return setMagMode(0x16);  // 16ビット、連続測定100 Hz
  }
};


