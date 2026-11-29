#pragma once

#include <stdint.h>
#include <stdlib.h>

class HeadTrackingAxis {
 public:
  static constexpr int Center = 992;
  static constexpr uint16_t DefaultSensitivity = 100;

  void sample(uint16_t value, uint16_t sensitivityPercent = DefaultSensitivity, int deadband = 0) {
    if (!referenceReady_) {
      if (!initialized_) {
        target_ = limit(Center * Scale + (int32_t(value) - Center) * sensitivityPercent);
        initialized_ = true;
      }
      previous_ = value;
      filtered_ = value;
      referenceReady_ = true;
      return;
    }

    if (abs(int(value) - previous_) > MaxFrameStep) {
      if (!jumpPending_ || abs(int(value) - candidate_) > MaxFrameStep) {
        candidate_ = value;
        jumpPending_ = true;
        return;
      }
      // A second consistent sample confirms a new input reference. Keep the
      // camera position through the jump and follow motion from the new value.
      filtered_ = candidate_;
    }
    jumpPending_ = false;
    previous_ = value;

    // Hold the last filtered input while it is within the current noise band.
    const int low = int(value) - deadband;
    const int high = int(value) + deadband;
    int filtered = filtered_;
    if (filtered < low) filtered = low;
    else if (filtered > high) filtered = high;
    const int delta = filtered - filtered_;
    filtered_ = filtered;

    // Discard movement beyond the travel limit so a reversal takes effect
    // immediately, even if the head kept moving while the camera was at the stop.
    target_ = limit(target_ + int32_t(delta) * sensitivityPercent);
  }

  void recenter(uint16_t value) {
    target_ = Center * Scale;
    previous_ = value;
    filtered_ = value;
    initialized_ = true;
    referenceReady_ = true;
    jumpPending_ = false;
  }

  void loseSignal() {
    referenceReady_ = false;
    jumpPending_ = false;
  }

  void holdPosition() {
    initialized_ = true;
    loseSignal();
  }

  uint16_t targetPulseUs() const {
    return 1000 + ((target_ - Minimum) * 1000 + Span / 2) / Span;
  }

 private:
  // Keep fractions of an SBUS count when sensitivity is below 100%.
  static constexpr int32_t Scale = 100;
  static constexpr int32_t Minimum = 172 * Scale;
  static constexpr int32_t Maximum = 1811 * Scale;
  static constexpr int32_t Span = Maximum - Minimum;
  // A step over 15% of the normal SBUS span between frames is a discontinuity.
  static constexpr int MaxFrameStep = 256;

  static int32_t limit(int32_t value) {
    if (value < Minimum) return Minimum;
    if (value > Maximum) return Maximum;
    return value;
  }

  int32_t target_ = Center * Scale;
  uint16_t previous_ = 0;
  int filtered_ = 0;
  uint16_t candidate_ = 0;
  bool initialized_ = false;
  bool referenceReady_ = false;
  bool jumpPending_ = false;
};
