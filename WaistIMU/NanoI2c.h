#pragma once

// ATmega168 Nano用のI²Cマスター。受信データを呼び出し元の配列に直接格納する。
#include <Arduino.h>
#include <util/twi.h>

namespace NanoI2c {
constexpr uint8_t scl = _BV(PC5), sda = _BV(PC4);
constexpr uint8_t run = _BV(TWEN) | _BV(TWINT);

inline void begin() {
  DDRC &= ~(scl | sda);
  PORTC |= scl | sda;  // Wire.begin()と同様にNano側の内部プルアップを有効にする
  TWSR = 0;            // 分周比 1
  TWBR = (F_CPU / 400000UL - 16) / 2;
  TWCR = _BV(TWEN);    // ポーリング動作。TWI割り込みは使用しない
}

inline void recover() {
  TWCR = 0;            // TWIを切り離してピンを解放
  DDRC &= ~(scl | sda);
  PORTC &= ~(scl | sda);  // 以下のパルスでは外部I²Cプルアップを使う
  // 読み出し途中でSDAを保持しているスレーブに最大9クロックを送る。
  for (uint8_t i = 0; i < 9 && !(PINC & sda) && (PINC & scl); ++i) {
    DDRC |= scl;
    delayMicroseconds(5);
    DDRC &= ~scl;
    delayMicroseconds(5);
  }
  if (PINC & scl) {
    DDRC |= scl;
    DDRC |= sda;
    delayMicroseconds(5);
    DDRC &= ~scl;
    delayMicroseconds(5);
    DDRC &= ~sda;      // SCLがHighのときにSDAを解放してSTOP
    delayMicroseconds(5);
  }
  begin();
}

inline bool waitBit(uint8_t bit, bool high) {
  const uint16_t start = micros();
  while (bool(TWCR & bit) != high) {
    if (static_cast<uint16_t>(micros() - start) >= 5000U) {
      recover();
      return false;
    }
  }
  return true;
}

inline bool stop() {
  TWCR = run | _BV(TWSTO);
  return waitBit(_BV(TWSTO), false);  // STOP完了時にはTWINTが立たない
}

inline bool step(uint8_t flags, uint8_t expected) {
  TWCR = run | flags;
  if (!waitBit(_BV(TWINT), true)) return false;
  const uint8_t status = TW_STATUS;
  if (status == expected) return true;
  if (status == TW_MT_ARB_LOST) TWCR = run;  // バス所有権喪失時はSTOPしない
  else stop();  // アドレスNACK・データNACKなど
  return false;
}

inline bool send(uint8_t value, uint8_t expected) {
  TWDR = value;
  return step(0, expected);
}

inline bool selectRegister(uint8_t addr, uint8_t reg) {
  return step(_BV(TWSTA), TW_START)
      && send(addr << 1, TW_MT_SLA_ACK)
      && send(reg, TW_MT_DATA_ACK);
}

inline bool writeByte(uint8_t addr, uint8_t reg, uint8_t value) {
  return selectRegister(addr, reg) && send(value, TW_MT_DATA_ACK) && stop();
}

inline bool readBytes(uint8_t addr, uint8_t reg, uint8_t *data, uint8_t count) {
  if (!count || !selectRegister(addr, reg)) return false;
  if (!step(_BV(TWSTA), TW_REP_START) || !send((addr << 1) | 1, TW_MR_SLA_ACK)) return false;
  for (uint8_t i = 0; i < count; ++i) {
    const bool last = i + 1 == count;
    if (!step(last ? 0 : _BV(TWEA), last ? TW_MR_DATA_NACK : TW_MR_DATA_ACK)) return false;
    data[i] = TWDR;
  }
  return stop();
}
}  // namespace NanoI2c
