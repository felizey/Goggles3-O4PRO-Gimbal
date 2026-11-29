#pragma once

#include <stddef.h>
#include <stdint.h>

// MSP v1, MSP_RC (105). Channel indexes are zero-based: AUX1 is index 4.
class MspAux {
 public:
  static constexpr uint8_t Command = 105;
  static constexpr uint8_t Request[] = {'$', 'M', '<', 0, Command, Command};

  bool push(uint8_t byte) {
    switch (state_) {
      case 0: restart(byte); break;
      case 1: if (byte == 'M') state_ = 2; else restart(byte); break;
      case 2: if (byte == '>') state_ = 3; else restart(byte); break;
      case 3:
        length_ = checksum_ = byte;
        used_ = 0;
        state_ = 4;
        break;
      case 4:
        command_ = byte;
        checksum_ ^= byte;
        state_ = length_ ? 5 : 6;
        break;
      case 5:
        if (used_ < sizeof(data_)) data_[used_] = byte;
        checksum_ ^= byte;
        if (++used_ == length_) state_ = 6;
        break;
      case 6:
        if (byte == checksum_ && command_ == Command &&
            length_ <= sizeof(data_) && length_ % 2 == 0) {
          reset();
          return true;
        }
        restart(byte);
        break;
    }
    return false;
  }

  uint16_t channel(size_t index) const {
    if (index >= length_ / 2) return 0;
    return uint16_t(data_[index * 2]) | (uint16_t(data_[index * 2 + 1]) << 8);
  }

  void reset() { state_ = 0; }

 private:
  void restart(uint8_t byte) { state_ = byte == '$' ? 1 : 0; }

  uint8_t state_ = 0, length_ = 0, checksum_ = 0, command_ = 0;
  size_t used_ = 0;
  uint8_t data_[64] = {};
};
