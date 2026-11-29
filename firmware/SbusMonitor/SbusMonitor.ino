#include <Arduino.h>
#include <Preferences.h>
#include <driver/gpio.h>
#include <stdlib.h>
#include <string.h>
#include "HeadTrackingAxis.h"
#include "MspAux.h"

#if ARDUINO_USB_MODE && defined(CONFIG_IDF_TARGET_ESP32C3)
#include <hal/usb_serial_jtag_ll.h>
#include <soc/usb_serial_jtag_reg.h>
#endif

#if !ARDUINO_USB_CDC_ON_BOOT
#error Enable USB CDC On Boot: UART0 is reserved for MSP.
#endif

constexpr bool SBUS_INVERTED = true;
constexpr bool USE_PLOTTER = false; // Plot CH1–CH4 instead of printing all channels
constexpr uint32_t SIGNAL_TIMEOUT_MS = 250;
constexpr uint32_t SBUS_PROBE_MS = 750;
constexpr uint8_t SBUS_ACQUIRE_FRAMES = 3;
constexpr uint32_t NO_SBUS_REPORT_INTERVAL_MS = 100;
constexpr uint32_t AUX_REPORT_INTERVAL_MS = 100;
constexpr uint32_t CONFIG_REPORT_INTERVAL_MS = 1000;
enum SerialPin { MSP_RX, MSP_TX, SBUS_RX, SERIAL_PIN_COUNT };
constexpr uint16_t DEFAULT_SERIAL_PINS[SERIAL_PIN_COUNT] = {20, 21, 4};
constexpr uint16_t SERIAL_PIN_CHOICES[] = {0, 1, 3, 4, 5, 6, 7, 10, 20, 21};
constexpr char SERIAL_PIN_KEY[] = "uart-pins-v1";
constexpr int AUX_COUNT = 14;
constexpr uint8_t DEFAULT_SERVO_PINS[] = {5, 6, 7};
constexpr size_t SERVO_COUNT = sizeof(DEFAULT_SERVO_PINS);
constexpr uint16_t SERVO_PIN_CHOICES[] = {0, 1, 3, 5, 6, 7, 10};
constexpr uint32_t SERVO_FREQUENCY_HZ = 50;
constexpr uint32_t SERVO_PERIOD_US = 1000000 / SERVO_FREQUENCY_HZ;
constexpr uint8_t SERVO_PWM_BITS = 14;
constexpr uint32_t SERVO_PWM_TICKS = 1U << SERVO_PWM_BITS;
constexpr uint32_t SERVO_UPDATE_MS = 1000 / SERVO_FREQUENCY_HZ;
constexpr float SERVO_MAX_STEP_US = 24.0f;
constexpr float SERVO_SMOOTHING = 0.35f;
constexpr uint8_t SBUS_ANALOG_CHANNELS = 16;
constexpr uint8_t PITCH_CHANNEL = 14;
constexpr uint8_t YAW_CHANNEL = 15;
constexpr uint8_t ROLL_CHANNEL = 16;
// At the measured pitch extremes the goggles report coupled yaw/roll jumps.
// Measure from the neutral SBUS code before servo centering or sensitivity.
constexpr int YAW_FADE_PITCH = 155;
constexpr int YAW_RESUME_PITCH = 185;
constexpr int YAW_HOLD_PITCH = 230;
// Filter measured cross-axis jitter in raw SBUS counts before applying sensitivity.
constexpr int PITCH_IDLE_DEADBAND = 3;
constexpr int PITCH_TURN_DEADBAND = 22;
constexpr int YAW_MOTION_THRESHOLD = 8;
constexpr uint32_t PITCH_TURN_HOLD_MS = 240;
constexpr uint32_t PITCH_TURN_RELEASE_MS = 550;
constexpr size_t AXIS_COUNT = ROLL_CHANNEL - PITCH_CHANNEL + 1;
constexpr char SERVO_CONFIG_KEY[] = "servo-v6";
constexpr char SERVO_TRIM_CONFIG_KEY[] = "servo-v5";
constexpr char SERVO_TRAVEL_CONFIG_KEY[] = "servo-v4";
constexpr char SERVO_SENSITIVITY_CONFIG_KEY[] = "servo-v3";
constexpr char SERVO_REVERSE_CONFIG_KEY[] = "servo-v2";
constexpr char SERVO_LEGACY_CONFIG_KEY[] = "servo-v1";
constexpr uint16_t SERVO_REVERSE_MASK = (1U << SERVO_COUNT) - 1;
constexpr uint16_t SERVO_MIN_SENSITIVITY = 25;
constexpr uint16_t SERVO_MAX_SENSITIVITY = 1000;
constexpr size_t SERVO_BASIC_FIELDS = SERVO_COUNT + 2;
constexpr size_t SERVO_TRAVEL_FIELDS = SERVO_BASIC_FIELDS + 1 + 2 * SERVO_COUNT;
constexpr size_t SERVO_TRIM_FIELDS = SERVO_TRAVEL_FIELDS + AXIS_COUNT;
constexpr size_t SERVO_AXIS_FIELDS = SERVO_TRIM_FIELDS + AXIS_COUNT - 1;
constexpr size_t SERVO_SETTING_COUNT = SERVO_AXIS_FIELDS + SERVO_COUNT;
constexpr int SERVO_AXIS_HALF_US = 500;
constexpr uint16_t SERVO_MIN_PULSE_US = 500;
constexpr uint16_t SERVO_NEUTRAL_US = 1500;
constexpr uint16_t SERVO_MAX_PULSE_US = 2500;
constexpr int AUTO_CENTER_TOLERANCE = 8;
constexpr int USB_COMMAND_SPACE = 256;
// Reserve enough USB buffer space for a complete configuration reply.
constexpr int USB_CONFIG_SPACE = 576;
constexpr int SBUS_REPORT_SPACE = 288;
constexpr uint32_t MSP_INTERVAL_MS = 50;
constexpr uint32_t MSP_TIMEOUT_MS = 300;

HardwareSerial sbus(1);
MspAux msp;
Preferences prefs;
bool storageReady = false;
enum Setting { CENTER_AUX, CENTER_MIN, CENTER_MAX, GAIN_AUX, GAIN_MIN, GAIN_MID, GAIN_MAX, SETTING_COUNT };
uint16_t config[SETTING_COUNT] = {1, 1700, 2200, 2, 1000, 1500, 2000};
uint16_t aux[AUX_COUNT] = {};
uint16_t serialPins[SERIAL_PIN_COUNT] = {DEFAULT_SERIAL_PINS[MSP_RX], DEFAULT_SERIAL_PINS[MSP_TX], DEFAULT_SERIAL_PINS[SBUS_RX]};
struct ServoSettings {
  uint16_t channels[SERVO_COUNT] = {}; // 0 = output off, 14–16 = SBUS channel
  uint16_t reverseMask = 0;
  uint16_t pitchSensitivity = HeadTrackingAxis::DefaultSensitivity;
  uint16_t autoCenterSeconds = 0; // 0 = disabled
  uint16_t travelUs[SERVO_COUNT][2] = {{1000, 2000}, {1000, 2000}, {1000, 2000}};
  uint16_t trimAux[AXIS_COUNT] = {}; // Pitch, Yaw, Roll. 0 = off.
  // v5 settings end here. Keeping that prefix allows migration without losing settings.
  uint16_t yawAndRollSensitivity[AXIS_COUNT - 1] = {
      HeadTrackingAxis::DefaultSensitivity, HeadTrackingAxis::DefaultSensitivity};
  uint16_t pins[SERVO_COUNT] = {DEFAULT_SERVO_PINS[0], DEFAULT_SERVO_PINS[1], DEFAULT_SERVO_PINS[2]};

  uint16_t sensitivityForAxis(size_t axis) const {
    return axis == 0 ? pitchSensitivity : yawAndRollSensitivity[axis - 1];
  }

  void setSharedSensitivity(uint16_t value) {
    pitchSensitivity = value;
    for (auto &sensitivity : yawAndRollSensitivity) sensitivity = value;
  }
};
static_assert(sizeof(ServoSettings) == SERVO_SETTING_COUNT * sizeof(uint16_t));
ServoSettings servoSettings = {};
bool servoPwmReady[SERVO_COUNT] = {};
uint16_t servoPulseUs[SERVO_COUNT] = {};
float servoPositionUs[SERVO_COUNT] = {1500.0f, 1500.0f, 1500.0f};
HeadTrackingAxis trackingAxes[AXIS_COUNT];
uint32_t lastServoFrame = 0;
uint32_t lastServoUpdate = 0;
bool servoSignal = false;
uint8_t servoGoodFrames = 0;
bool centerOnRecovery = false;
bool yawHeld = false;
int yawMotionAnchor = -1;
uint32_t lastYawMotion = 0;
char usbLine[96];
size_t usbUsed = 0;
bool usbOverflow = false;
uint8_t frame[25];
size_t used = 0;
uint16_t channels[SBUS_ANALOG_CHANNELS];
struct SbusProbe {
  uint32_t startedAt = 0;
  uint32_t bytes = 0;
  uint32_t frames = 0;
  uint8_t levels = 0;
  bool active = false;
};
SbusProbe sbusProbe;
uint8_t flags = 0;
bool received = false;
uint32_t lastFrame = 0;
uint32_t lastNoSbusReport = 0;
uint32_t lastAuxReport = 0;
bool sbusReportPending = false;
bool configReportPending = false;
uint32_t lastConfigReport = 0;
uint32_t lastRequest = 0;
uint32_t lastAux = 0;
bool auxSeen = false;
bool centerArmed = false;
bool calibrated = false;
int center[AXIS_COUNT] = {HeadTrackingAxis::Center, HeadTrackingAxis::Center, HeadTrackingAxis::Center};
int gainPercent = 100;
uint16_t autoCenterReference[AXIS_COUNT];
uint32_t autoCenterSince = 0;
bool autoCenterTracking = false;
bool autoCentered = false;

bool usableSbus(uint32_t now) {
  return received && now - lastFrame < SIGNAL_TIMEOUT_MS && !(flags & 0x0C);
}

void setAutoCenterReference(uint32_t now, bool centered) {
  memcpy(autoCenterReference, channels + PITCH_CHANNEL - 1, sizeof(autoCenterReference));
  autoCenterSince = now;
  autoCenterTracking = true;
  autoCentered = centered;
}

bool centerServos(uint32_t now) {
  if (!servoSignal || !usableSbus(now)) return false;
  for (size_t i = 0; i < AXIS_COUNT; ++i) {
    const uint16_t value = channels[PITCH_CHANNEL - 1 + i];
    center[i] = value;
    trackingAxes[i].recenter(value);
  }
  calibrated = true;
  setAutoCenterReference(now, true);
  return true;
}

void serviceAutoCenter(uint32_t now) {
  if (!servoSettings.autoCenterSeconds) return;
  bool stable = autoCenterTracking;
  for (size_t i = 0; stable && i < AXIS_COUNT; ++i) {
    const int delta = int(channels[PITCH_CHANNEL - 1 + i]) - autoCenterReference[i];
    stable = abs(delta) <= AUTO_CENTER_TOLERANCE;
  }
  if (!stable) setAutoCenterReference(now, false);
  else if (!autoCentered && now - autoCenterSince >= 1000UL * servoSettings.autoCenterSeconds) centerServos(now);
}

uint32_t servoDuty(uint16_t pulseUs) {
  return (uint32_t(pulseUs) * SERVO_PWM_TICKS + SERVO_PERIOD_US / 2) / SERVO_PERIOD_US;
}

void writeServoPulse(size_t output, uint16_t pulseUs) {
  if (!servoPwmReady[output] || servoPulseUs[output] == pulseUs) return;
  if (ledcWrite(servoSettings.pins[output], servoDuty(pulseUs))) servoPulseUs[output] = pulseUs;
}

void reportServoPwm() {
  uint32_t pulses[SERVO_COUNT] = {};
  uint32_t frequencies[SERVO_COUNT] = {};
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    if (!servoPwmReady[i]) continue;
    const uint8_t pin = servoSettings.pins[i];
    const uint32_t duty = ledcRead(pin);
    frequencies[i] = ledcReadFreq(pin);
    if (!frequencies[i]) continue;
    const uint32_t periodUs = 1000000 / frequencies[i];
    pulses[i] = (duty * periodUs + SERVO_PWM_TICKS / 2) / SERVO_PWM_TICKS;
  }
  Serial.printf("SERVO PWM %lu %lu %lu HZ=%lu,%lu,%lu LINK=%u MS=%lu GPIO=%u,%u,%u\n",
                (unsigned long)pulses[0], (unsigned long)pulses[1], (unsigned long)pulses[2],
                (unsigned long)frequencies[0], (unsigned long)frequencies[1], (unsigned long)frequencies[2],
                unsigned(servoSignal), (unsigned long)millis(), unsigned(servoSettings.pins[0]),
                unsigned(servoSettings.pins[1]), unsigned(servoSettings.pins[2]));
}

void loseServoSignal() {
  if (servoSignal) centerOnRecovery = true;
  servoSignal = false;
  servoGoodFrames = 0;
  autoCenterTracking = false;
  yawHeld = false;
  yawMotionAnchor = -1;
}

bool validServoChannel(uint16_t channel) {
  return channel == 0 || (channel >= PITCH_CHANNEL && channel <= ROLL_CHANNEL);
}

int pitchDeadband(uint16_t yaw, uint32_t now) {
  if (yawHeld) {
    yawMotionAnchor = -1;
    return PITCH_IDLE_DEADBAND;
  }
  if (yawMotionAnchor < 0) {
    yawMotionAnchor = yaw;
    lastYawMotion = now - PITCH_TURN_RELEASE_MS;
  } else if (abs(int(yaw) - yawMotionAnchor) >= YAW_MOTION_THRESHOLD) {
    yawMotionAnchor = yaw;
    lastYawMotion = now;
  }

  const uint32_t elapsed = now - lastYawMotion;
  if (elapsed >= PITCH_TURN_RELEASE_MS) return PITCH_IDLE_DEADBAND;
  if (elapsed <= PITCH_TURN_HOLD_MS) return PITCH_TURN_DEADBAND;
  return PITCH_IDLE_DEADBAND + (PITCH_TURN_DEADBAND - PITCH_IDLE_DEADBAND) *
      (PITCH_TURN_RELEASE_MS - elapsed) / (PITCH_TURN_RELEASE_MS - PITCH_TURN_HOLD_MS);
}

void applyServoFrame(uint32_t now) {
  if (flags & 0x08) {
    loseServoSignal();
    return;
  }
  if (flags & 0x04) {
    servoGoodFrames = 0;
    autoCenterTracking = false;
    return; // Keep the last valid command until the signal timeout.
  }
  if (now - lastServoFrame >= SIGNAL_TIMEOUT_MS) loseServoSignal();
  lastServoFrame = now;

  if (!servoSignal) {
    if (++servoGoodFrames < SBUS_ACQUIRE_FRAMES) return;
    servoSignal = true;
    if (centerOnRecovery) {
      // Use the recovered head pose as neutral instead of chasing the old target.
      centerServos(now);
      centerOnRecovery = false;
    }
  }
  const int pitchDistance = abs(int(channels[PITCH_CHANNEL - 1]) - HeadTrackingAxis::Center);
  if (pitchDistance >= YAW_HOLD_PITCH) yawHeld = true;
  else if (pitchDistance <= YAW_RESUME_PITCH) yawHeld = false;
  const int pitchBand = pitchDeadband(channels[YAW_CHANNEL - 1], now);

  for (size_t i = 0; i < AXIS_COUNT; ++i) {
    const uint8_t channel = PITCH_CHANNEL + i;
    uint16_t sensitivity = servoSettings.sensitivityForAxis(i);
    if (channel == YAW_CHANNEL) {
      if (yawHeld) {
        // Keep the current target and start from a fresh yaw sample on release.
        trackingAxes[i].holdPosition();
        continue;
      }
      constexpr int fadeSpan = YAW_HOLD_PITCH - YAW_FADE_PITCH;
      const int remaining = constrain(YAW_HOLD_PITCH - pitchDistance, 0, fadeSpan);
      sensitivity = uint32_t(sensitivity) * remaining / fadeSpan;
    }
    trackingAxes[i].sample(channels[channel - 1], sensitivity, channel == PITCH_CHANNEL ? pitchBand : 0);
  }
  serviceAutoCenter(now);
}

void serviceServos(uint32_t now) {
  if ((servoSignal && (flags & 0x04)) || now - lastServoUpdate < SERVO_UPDATE_MS) return;
  lastServoUpdate = now;
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    const uint16_t channel = servoSettings.channels[i];
    if (!channel) continue;
    // Keep sending PWM and ease to neutral when tracking data is unavailable.
    int offset = 0;
    if (servoSignal) {
      const size_t axis = channel - PITCH_CHANNEL;
      offset = int(trackingAxes[axis].targetPulseUs()) - SERVO_NEUTRAL_US;
      const uint16_t source = servoSettings.trimAux[axis];
      if (source && auxSeen && now - lastAux < MSP_TIMEOUT_MS && aux[source - 1]) {
        const int trim = int(aux[source - 1]) - SERVO_NEUTRAL_US;
        offset += constrain(trim, -SERVO_AXIS_HALF_US, SERVO_AXIS_HALF_US);
      }
      offset = constrain(offset, -SERVO_AXIS_HALF_US, SERVO_AXIS_HALF_US);
    }
    if (servoSettings.reverseMask & (1U << i)) offset = -offset;
    const float low = servoSettings.travelUs[i][0];
    const float high = servoSettings.travelUs[i][1];
    const float halfTravel = offset < 0 ? SERVO_NEUTRAL_US - low : high - SERVO_NEUTRAL_US;
    const float target = SERVO_NEUTRAL_US + offset * (halfTravel / SERVO_AXIS_HALF_US);
    float &position = servoPositionUs[i];
    position = constrain(position, low, high);
    const float error = target - position;
    if (error > -1.0f && error < 1.0f) {
      position = target;
    } else {
      position += constrain(error * SERVO_SMOOTHING, -SERVO_MAX_STEP_US, SERVO_MAX_STEP_US);
    }
    writeServoPulse(i, uint16_t(position + 0.5f));
  }
}

bool validConfig(const uint16_t *c) {
  if (c[CENTER_AUX] > AUX_COUNT || c[GAIN_AUX] > AUX_COUNT) return false;
  for (int i : {CENTER_MIN, CENTER_MAX, GAIN_MIN, GAIN_MID, GAIN_MAX}) {
    if (c[i] < 800 || c[i] > 2200) return false;
  }
  return c[CENTER_MIN] <= c[CENTER_MAX] &&
         c[GAIN_MIN] < c[GAIN_MID] && c[GAIN_MID] < c[GAIN_MAX];
}

void printConfig() {
  Serial.printf("CFG %u %u %u %u %u %u %u\n", unsigned(config[CENTER_AUX]),
                unsigned(config[CENTER_MIN]), unsigned(config[CENTER_MAX]),
                unsigned(config[GAIN_AUX]), unsigned(config[GAIN_MIN]),
                unsigned(config[GAIN_MID]), unsigned(config[GAIN_MAX]));
}

void printServoConfig(const char *response, size_t fieldCount) {
  const auto &channels = servoSettings.channels;
  char suffix[80] = {};
  if (fieldCount >= SERVO_TRAVEL_FIELDS) {
    const auto &travel = servoSettings.travelUs;
    const int used = snprintf(suffix, sizeof(suffix), " %u %u %u %u %u %u %u %u %u",
                              unsigned(servoSettings.reverseMask), unsigned(servoSettings.pitchSensitivity),
                              unsigned(servoSettings.autoCenterSeconds),
                              unsigned(travel[0][0]), unsigned(travel[0][1]), unsigned(travel[1][0]),
                              unsigned(travel[1][1]), unsigned(travel[2][0]), unsigned(travel[2][1]));
    if (fieldCount >= SERVO_TRIM_FIELDS && used >= 0 && size_t(used) < sizeof(suffix)) {
      const auto &trim = servoSettings.trimAux;
      char *rest = suffix + used;
      const size_t left = sizeof(suffix) - used;
      const auto &sensitivity = servoSettings.yawAndRollSensitivity;
      const auto &pins = servoSettings.pins;
      if (fieldCount == SERVO_SETTING_COUNT) {
        snprintf(rest, left, " %u %u %u %u %u %u %u %u", unsigned(trim[0]), unsigned(trim[1]), unsigned(trim[2]),
                 unsigned(sensitivity[0]), unsigned(sensitivity[1]),
                 unsigned(pins[0]), unsigned(pins[1]), unsigned(pins[2]));
      } else if (fieldCount == SERVO_AXIS_FIELDS) {
        snprintf(rest, left, " %u %u %u %u %u", unsigned(trim[0]), unsigned(trim[1]), unsigned(trim[2]),
                 unsigned(sensitivity[0]), unsigned(sensitivity[1]));
      } else {
        snprintf(rest, left, " %u %u %u", unsigned(trim[0]), unsigned(trim[1]), unsigned(trim[2]));
      }
    }
  } else if (fieldCount == SERVO_BASIC_FIELDS) {
    snprintf(suffix, sizeof(suffix), " %u %u", unsigned(servoSettings.reverseMask),
             unsigned(servoSettings.pitchSensitivity));
  } else if (fieldCount > SERVO_COUNT) {
    snprintf(suffix, sizeof(suffix), " %u", unsigned(servoSettings.reverseMask));
  }
  Serial.printf("SERVO %s %u %u %u%s\n", response, unsigned(channels[0]),
                unsigned(channels[1]), unsigned(channels[2]), suffix);
}

void reportServoConfig() {
  // The earlier reply formats keep their channel and reverse support.
  for (size_t fields = SERVO_COUNT; fields <= SERVO_BASIC_FIELDS; ++fields) printServoConfig("CFG", fields);
  printServoConfig("CFG", SERVO_TRAVEL_FIELDS);
  printServoConfig("CFG", SERVO_TRIM_FIELDS);
  printServoConfig("CFG", SERVO_AXIS_FIELDS);
  printServoConfig("CFG", SERVO_SETTING_COUNT);
  Serial.println("SERVO CAPS CENTER");
}

bool validServoSensitivity(uint16_t percent) {
  return percent >= SERVO_MIN_SENSITIVITY && percent <= SERVO_MAX_SENSITIVITY;
}

bool validServoPin(uint16_t pin) {
  for (const auto candidate : SERVO_PIN_CHOICES) {
    if (pin == candidate) return true;
  }
  return false;
}

bool validSerialPins(const uint16_t *pins) {
  for (size_t i = 0; i < SERIAL_PIN_COUNT; ++i) {
    bool allowed = false;
    for (const auto pin : SERIAL_PIN_CHOICES) {
      if (pins[i] == pin) allowed = true;
    }
    if (!allowed) return false;
    for (size_t previous = 0; previous < i; ++previous) {
      if (pins[previous] == pins[i]) return false;
    }
  }
  return true;
}

bool serialPinConflict(const uint16_t *pins, const ServoSettings &servos) {
  for (size_t i = 0; i < SERIAL_PIN_COUNT; ++i) {
    for (const auto servo : servos.pins) {
      if (pins[i] == servo) return true;
    }
  }
  return false;
}

bool validServoOptions(const ServoSettings &settings) {
  if (settings.reverseMask > SERVO_REVERSE_MASK) return false;
  for (size_t axis = 0; axis < AXIS_COUNT; ++axis) {
    if (!validServoSensitivity(settings.sensitivityForAxis(axis))) return false;
  }
  for (uint16_t source : settings.trimAux) {
    if (source > AUX_COUNT) return false;
  }
  const uint16_t delay = settings.autoCenterSeconds;
  if (delay > 5 && delay != 10 && delay != 20 && delay != 30 && delay != 60) return false;
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    if (!validServoPin(settings.pins[i])) return false;
    for (size_t previous = 0; previous < i; ++previous) {
      if (settings.pins[previous] == settings.pins[i]) return false;
    }
  }
  for (const auto &range : settings.travelUs) {
    if (range[0] < SERVO_MIN_PULSE_US || range[0] >= SERVO_NEUTRAL_US ||
        range[1] <= SERVO_NEUTRAL_US || range[1] > SERVO_MAX_PULSE_US) return false;
  }
  return true;
}

bool parseSettings(const char *p, uint16_t *values, size_t count, long maximum) {
  for (size_t i = 0; i < count; ++i) {
    while (*p == ' ') ++p;
    char *end;
    const long parsed = strtol(p, &end, 10);
    if (p == end || parsed < 0 || parsed > maximum || (*end != ' ' && *end != '\0')) return false;
    values[i] = uint16_t(parsed);
    p = end;
  }
  while (*p == ' ') ++p;
  return *p == '\0';
}

void releaseServoPin(uint16_t pin) {
  ledcDetach(pin);
  pinMode(pin, INPUT);
}

bool attachServoPin(uint16_t pin, uint16_t initialPulse) {
  if (!ledcAttach(pin, SERVO_FREQUENCY_HZ, SERVO_PWM_BITS)) return false;
  if (ledcWrite(pin, servoDuty(initialPulse))) return true;
  releaseServoPin(pin);
  return false;
}

size_t servoPinIndex(const ServoSettings &settings, uint16_t pin) {
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    if (settings.pins[i] == pin) return i;
  }
  return SERVO_COUNT;
}

bool prepareServoPins(const ServoSettings &next, bool (&added)[SERVO_COUNT]) {
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    const size_t old = servoPinIndex(servoSettings, next.pins[i]);
    if (old != SERVO_COUNT && servoPwmReady[old]) continue;
    if (!attachServoPin(next.pins[i], 0)) return false;
    added[i] = true;
  }
  return true;
}

void releaseAddedServoPins(const ServoSettings &next, const bool (&added)[SERVO_COUNT]) {
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    if (added[i]) releaseServoPin(next.pins[i]);
  }
}

void saveServoConfig(const char *args) {
  uint16_t values[SERVO_SETTING_COUNT];
  size_t fields = 0;
  for (const size_t count : {SERVO_SETTING_COUNT, SERVO_AXIS_FIELDS, SERVO_TRIM_FIELDS, SERVO_TRAVEL_FIELDS,
                             SERVO_BASIC_FIELDS, SERVO_COUNT + 1, SERVO_COUNT}) {
    if (parseSettings(args, values, count, SERVO_MAX_PULSE_US)) {
      fields = count;
      break;
    }
  }
  if (fields == 0) {
    Serial.println("SERVO ERR RANGE");
    return;
  }
  ServoSettings next = servoSettings;
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    next.channels[i] = values[i];
    if (!validServoChannel(next.channels[i])) {
      Serial.println("SERVO ERR RANGE");
      return;
    }
  }
  if (fields > SERVO_COUNT) next.reverseMask = values[SERVO_COUNT];
  if (fields >= SERVO_AXIS_FIELDS) {
    next.pitchSensitivity = values[SERVO_COUNT + 1];
    memcpy(next.yawAndRollSensitivity, values + SERVO_TRIM_FIELDS, sizeof(next.yawAndRollSensitivity));
  } else if (fields >= SERVO_BASIC_FIELDS && values[SERVO_COUNT + 1] != next.pitchSensitivity) {
    // An older monitor can still change all three axes with its shared control.
    next.setSharedSensitivity(values[SERVO_COUNT + 1]);
  }
  if (fields >= SERVO_TRAVEL_FIELDS) {
    next.autoCenterSeconds = values[SERVO_BASIC_FIELDS];
    memcpy(next.travelUs, values + SERVO_BASIC_FIELDS + 1, sizeof(next.travelUs));
    if (fields >= SERVO_TRIM_FIELDS) {
      memcpy(next.trimAux, values + SERVO_TRAVEL_FIELDS, sizeof(next.trimAux));
    }
  }
  if (fields == SERVO_SETTING_COUNT) memcpy(next.pins, values + SERVO_AXIS_FIELDS, sizeof(next.pins));
  if (!validServoOptions(next)) {
    Serial.println("SERVO ERR RANGE");
    return;
  }
  if (serialPinConflict(serialPins, next)) {
    Serial.println("SERVO ERR CONFLICT");
    return;
  }
  const bool pinsChanged = memcmp(next.pins, servoSettings.pins, sizeof(next.pins)) != 0;
  bool added[SERVO_COUNT] = {};
  if (pinsChanged) {
    // Stage new pins at zero duty so a failed command leaves the old outputs running.
    if (!prepareServoPins(next, added)) {
      releaseAddedServoPins(next, added);
      Serial.println("SERVO ERR PWM");
      return;
    }
  } else {
    for (size_t i = 0; i < SERVO_COUNT; ++i) {
      if (next.channels[i] && !servoPwmReady[i]) {
        Serial.println("SERVO ERR PWM");
        return;
      }
    }
  }

  if (memcmp(&next, &servoSettings, sizeof(next)) != 0) {
    if (!storageReady || prefs.putBytes(SERVO_CONFIG_KEY, &next, sizeof(next)) != sizeof(next)) {
      releaseAddedServoPins(next, added);
      Serial.println("SERVO ERR SAVE");
      return;
    }
    for (size_t i = 0; i < SERVO_COUNT; ++i) {
      const bool moved = next.pins[i] != servoSettings.pins[i];
      if (moved || next.channels[i] != servoSettings.channels[i]) writeServoPulse(i, 0);
      if (moved) {
        servoPulseUs[i] = 0;
        servoPositionUs[i] = SERVO_NEUTRAL_US;
      }
      if (pinsChanged && servoPwmReady[i] && servoPinIndex(next, servoSettings.pins[i]) == SERVO_COUNT)
        releaseServoPin(servoSettings.pins[i]);
    }
    if (pinsChanged) {
      for (auto &ready : servoPwmReady) ready = true;
    }
    if (next.autoCenterSeconds != servoSettings.autoCenterSeconds) autoCenterTracking = false;
    servoSettings = next;
  }
  printServoConfig("SAVED", fields);
}

void printSerialPins(const char *response) {
  Serial.printf("IO %s %u %u %u\n", response, unsigned(serialPins[MSP_RX]), unsigned(serialPins[MSP_TX]),
                unsigned(serialPins[SBUS_RX]));
}

bool startSerialPorts(const uint16_t *pins, bool mspChanged, bool sbusChanged) {
  // Detach both affected UARTs first so a pin can move between the interfaces.
  if (mspChanged) Serial0.end();
  if (sbusChanged) sbus.end();

  bool ready = true;
  if (mspChanged) {
    msp.reset();
    auxSeen = false;
    centerArmed = false;
    gainPercent = 100;
    memset(aux, 0, sizeof(aux));
    lastRequest = millis() - MSP_INTERVAL_MS;
    Serial0.begin(115200, SERIAL_8N1, pins[MSP_RX], pins[MSP_TX]);
    ready = bool(Serial0);
  }
  if (sbusChanged) {
    used = 0;
    received = false;
    sbusReportPending = false;
    sbusProbe = {};
    loseServoSignal();
    sbus.begin(100000, SERIAL_8E2, pins[SBUS_RX], -1, SBUS_INVERTED);
    // Keep a disconnected SBUS input at the physical UART idle level.
    const auto gpio = static_cast<gpio_num_t>(pins[SBUS_RX]);
    const auto pull = SBUS_INVERTED ? GPIO_PULLDOWN_ONLY : GPIO_PULLUP_ONLY;
    ready = (bool(sbus) && gpio_set_pull_mode(gpio, pull) == 0) && ready;
  }
  return ready;
}

void saveSerialPins(const char *args) {
  uint16_t next[SERIAL_PIN_COUNT];
  if (!parseSettings(args, next, SERIAL_PIN_COUNT, 21) || !validSerialPins(next)) {
    Serial.println("IO ERR RANGE");
    return;
  }
  if (serialPinConflict(next, servoSettings)) {
    Serial.println("IO ERR CONFLICT");
    return;
  }
  const bool mspChanged = next[MSP_RX] != serialPins[MSP_RX] || next[MSP_TX] != serialPins[MSP_TX];
  const bool sbusChanged = next[SBUS_RX] != serialPins[SBUS_RX];
  if (mspChanged || sbusChanged) {
    if (!storageReady) {
      Serial.println("IO ERR SAVE");
      return;
    }
    if (!startSerialPorts(next, mspChanged, sbusChanged)) {
      startSerialPorts(serialPins, mspChanged, sbusChanged);
      Serial.println("IO ERR UART");
      return;
    }
    if (prefs.putBytes(SERIAL_PIN_KEY, next, sizeof(next)) != sizeof(next)) {
      startSerialPorts(serialPins, mspChanged, sbusChanged);
      Serial.println("IO ERR SAVE");
      return;
    }
    memcpy(serialPins, next, sizeof(next));
  }
  printSerialPins("SAVED");
}

void serviceConfigReport() {
  if (Serial.availableForWrite() < USB_CONFIG_SPACE) return;
  printConfig();
  reportServoConfig();
  printSerialPins("CFG");
  configReportPending = false;
  lastConfigReport = millis();
}

void handleUsbLine(char *line) {
  if (strcmp(line, "GET") == 0) {
    configReportPending = true;
    serviceConfigReport();
    return;
  }
  if (strncmp(line, "SETIO ", 6) == 0) {
    saveSerialPins(line + 6);
    return;
  }
  if (strcmp(line, "GETSBUS") == 0) {
    if (!sbusProbe.active) {
      sbusProbe = {};
      sbusProbe.startedAt = millis();
      sbusProbe.active = true;
    }
    return;
  }
  if (strcmp(line, "GETPWM") == 0) {
    reportServoPwm();
    return;
  }
  if (strcmp(line, "CENTERSERVO") == 0) {
    Serial.println(centerServos(millis()) ? "SERVO CENTER OK" : "SERVO CENTER NO_SBUS");
    return;
  }
  if (strncmp(line, "SETSERVO ", 9) == 0) {
    saveServoConfig(line + 9);
    return;
  }
  if (strncmp(line, "SET ", 4) != 0) {
    Serial.println("ERR COMMAND");
    return;
  }
  uint16_t next[SETTING_COUNT];
  if (!parseSettings(line + 4, next, SETTING_COUNT, 2200) || !validConfig(next)) {
    Serial.println("ERR RANGE");
    return;
  }
  if (memcmp(next, config, sizeof(config)) != 0) {
    if (!storageReady || prefs.putBytes("aux-v1", next, sizeof(next)) != sizeof(next)) {
      Serial.println("ERR SAVE");
      return;
    }
    memcpy(config, next, sizeof(config));
    centerArmed = false;
    gainPercent = 100;
  }
  Serial.println("OK SAVED");
  printConfig();
}

void serviceUsb() {
  for (int limit = 128; limit > 0 && Serial.available() &&
       Serial.availableForWrite() >= USB_COMMAND_SPACE; --limit) {
    const int byte = Serial.read();
    if (byte == '\r') continue;
    if (byte == '\n') {
      if (usbOverflow) Serial.println("ERR COMMAND");
      else if (usbUsed != 0) {
        usbLine[usbUsed] = '\0';
        handleUsbLine(usbLine);
      }
      usbUsed = 0;
      usbOverflow = false;
    } else if (byte < 32 || byte > 126 || usbUsed == sizeof(usbLine) - 1) {
      usbOverflow = true;
    } else if (!usbOverflow) {
      usbLine[usbUsed++] = char(byte);
    }
  }
}

void serviceMsp(uint32_t now) {
  if (auxSeen && now - lastAux >= MSP_TIMEOUT_MS) {
    auxSeen = false;
    centerArmed = false;
    memset(aux, 0, sizeof(aux));
    msp.reset();
  }

  while (Serial0.available() > 0) {
    const int byte = Serial0.read();
    if (byte < 0 || !msp.push(uint8_t(byte))) continue;
    if (msp.channel(0) == 0) continue;
    for (int i = 0; i < AUX_COUNT; ++i) {
      const uint16_t value = msp.channel(i + 4);
      aux[i] = value >= 800 && value <= 2200 ? value : 0;
    }
    auxSeen = true;
    lastAux = now;
    const int centerSwitch = config[CENTER_AUX] ? aux[config[CENTER_AUX] - 1] : 0;
    const int knob = config[GAIN_AUX] ? aux[config[GAIN_AUX] - 1] : 0;
    if (knob) {
      const int low = config[GAIN_MIN], mid = config[GAIN_MID], high = config[GAIN_MAX];
      const int value = constrain(knob, low, high);
      gainPercent = value < mid ? 100 - (mid - value) * 50 / (mid - low)
                                : 100 + (value - mid) * 100 / (high - mid);
    }
    const int low = config[CENTER_MIN], high = config[CENTER_MAX];
    if (!centerSwitch) {
      centerArmed = false;
    } else if (centerSwitch < low - 10 || centerSwitch > high + 10) {
      centerArmed = true;
    } else if (centerArmed && centerSwitch >= low && centerSwitch <= high) {
      centerArmed = false;
      centerServos(now);
    }
  }
  if (now - lastRequest >= MSP_INTERVAL_MS) {
    lastRequest = now;
    Serial0.write(MspAux::Request, sizeof(MspAux::Request));
  }
}

int processedAxis(int axis) {
  const int delta = int(channels[PITCH_CHANNEL - 1 + axis]) - center[axis];
  return constrain(delta * gainPercent / 100, -1024, 1024);
}

bool validFooter(uint8_t byte) {
  return byte == 0x00 || byte == 0x04 || byte == 0x14 ||
         byte == 0x24 || byte == 0x34;
}

bool readSbusByte(uint8_t byte) {
  if (sbusProbe.active) ++sbusProbe.bytes;
  if (used == 0 && byte != 0x0F) return false;
  frame[used++] = byte;
  if (used != sizeof(frame)) return false;

  if (!validFooter(frame[24]) || (frame[23] & 0xF0) != 0) {
    // Try the next possible header without throwing away bytes after it.
    size_t next = 1;
    while (next < used && frame[next] != 0x0F) ++next;
    used -= next;
    memmove(frame, frame + next, used);
    return false;
  }

  if (sbusProbe.active) ++sbusProbe.frames;
  // The first 22 bytes after the header contain 16 packed 11-bit channels.
  uint32_t bits = 0;
  unsigned count = 0;
  unsigned channel = 0;
  for (size_t i = 1; i <= 22; ++i) {
    bits |= uint32_t(frame[i]) << count;
    count += 8;
    if (count >= 11) {
      channels[channel++] = bits & 0x07FF;
      bits >>= 11;
      count -= 11;
    }
  }

  flags = frame[23];
  lastFrame = millis();
  received = true;
  used = 0;
  applyServoFrame(lastFrame);
  return true;
}

bool readSettings(const char *key, void *values, size_t size) {
  return storageReady && prefs.getBytesLength(key) == size && prefs.getBytes(key, values, size) == size;
}

bool readLegacyServoSettings(const char *key, size_t fields, ServoSettings &settings) {
  ServoSettings legacy;
  if (!readSettings(key, &legacy, fields * sizeof(uint16_t))) return false;
  legacy.setSharedSensitivity(legacy.pitchSensitivity);
  if (!validServoOptions(legacy)) return false;
  settings = legacy;
  return true;
}

void restoreServoSettings() {
  ServoSettings storedServos;
  uint16_t legacy[SERVO_BASIC_FIELDS];
  if ((readSettings(SERVO_CONFIG_KEY, &storedServos, sizeof(storedServos)) && validServoOptions(storedServos)) ||
      readLegacyServoSettings(SERVO_TRIM_CONFIG_KEY, SERVO_TRIM_FIELDS, storedServos) ||
      readLegacyServoSettings(SERVO_TRAVEL_CONFIG_KEY, SERVO_TRAVEL_FIELDS, storedServos)) {
    servoSettings = storedServos;
  } else if (readSettings(SERVO_SENSITIVITY_CONFIG_KEY, legacy, sizeof(legacy)) &&
             legacy[SERVO_COUNT] <= SERVO_REVERSE_MASK && validServoSensitivity(legacy[SERVO_COUNT + 1])) {
    memcpy(servoSettings.channels, legacy, sizeof(servoSettings.channels));
    servoSettings.reverseMask = legacy[SERVO_COUNT];
    servoSettings.setSharedSensitivity(legacy[SERVO_COUNT + 1]);
  } else if (readSettings(SERVO_REVERSE_CONFIG_KEY, legacy, (SERVO_COUNT + 1) * sizeof(uint16_t)) &&
             legacy[SERVO_COUNT] <= SERVO_REVERSE_MASK) {
    memcpy(servoSettings.channels, legacy, sizeof(servoSettings.channels));
    servoSettings.reverseMask = legacy[SERVO_COUNT];
  } else if (readSettings(SERVO_LEGACY_CONFIG_KEY, legacy, sizeof(servoSettings.channels))) {
    memcpy(servoSettings.channels, legacy, sizeof(servoSettings.channels));
  }
  for (auto &channel : servoSettings.channels) {
    if (!validServoChannel(channel)) channel = 0;
  }
}

void setup() {
  Serial.setTxBufferSize(1024);
  Serial.setTxTimeoutMs(20);
  Serial.begin(115200);
#if ARDUINO_USB_MODE && defined(CONFIG_IDF_TARGET_ESP32C3)
  // HWCDC begin can clear a pending OUT interrupt while its packet is still in
  // the RX FIFO. Discard that boot-session packet so the host can send commands.
  uint8_t pendingUsb[64];
  portMUX_TYPE usbRxLock = portMUX_INITIALIZER_UNLOCKED;
  portENTER_CRITICAL(&usbRxLock);
  if (!(usb_serial_jtag_ll_get_intsts_mask() & USB_SERIAL_JTAG_INTR_SERIAL_OUT_RECV_PKT)) {
    usb_serial_jtag_ll_read_rxfifo(pendingUsb, sizeof(pendingUsb));
  }
  portEXIT_CRITICAL(&usbRxLock);
#endif
  storageReady = prefs.begin("sbuscfg");
  uint16_t stored[SETTING_COUNT];
  if (readSettings("aux-v1", stored, sizeof(stored)) && validConfig(stored)) {
    memcpy(config, stored, sizeof(config));
  }

  restoreServoSettings();
  uint16_t storedPins[SERIAL_PIN_COUNT];
  if (readSettings(SERIAL_PIN_KEY, storedPins, sizeof(storedPins)) &&
      validSerialPins(storedPins) && !serialPinConflict(storedPins, servoSettings)) {
    memcpy(serialPins, storedPins, sizeof(storedPins));
  }
  if (!startSerialPorts(serialPins, true, true)) {
    memcpy(serialPins, DEFAULT_SERIAL_PINS, sizeof(DEFAULT_SERIAL_PINS));
    startSerialPorts(serialPins, true, true);
  }
  for (size_t i = 0; i < SERVO_COUNT; ++i) {
    const uint8_t pin = servoSettings.pins[i];
    pinMode(pin, OUTPUT);
    digitalWrite(pin, LOW);
    const uint16_t initialPulse = servoSettings.channels[i] ? SERVO_NEUTRAL_US : 0;
    servoPwmReady[i] = attachServoPin(pin, initialPulse);
    if (servoPwmReady[i]) {
      servoPulseUs[i] = initialPulse;
    } else {
      pinMode(pin, OUTPUT);
      digitalWrite(pin, LOW);
    }
  }
}

void serviceSbusProbe(uint32_t now) {
  if (!sbusProbe.active) return;
  sbusProbe.levels |= 1U << gpio_get_level(static_cast<gpio_num_t>(serialPins[SBUS_RX]));
  if (now - sbusProbe.startedAt < SBUS_PROBE_MS || Serial.availableForWrite() < USB_COMMAND_SPACE) return;

  const char *levels[] = {"NONE", "LOW", "HIGH", "BOTH"};
  Serial.printf("SBUS GPIO=%u INVERT=%u LEVEL=%s BYTES=%lu FRAMES=%lu\n", unsigned(serialPins[SBUS_RX]), unsigned(SBUS_INVERTED),
                levels[sbusProbe.levels], (unsigned long)sbusProbe.bytes, (unsigned long)sbusProbe.frames);
  sbusProbe.active = false;
}

bool writeUsbTelemetry(const char *line, size_t length) {
  if (Serial.availableForWrite() < int(length)) return false;
  return Serial.write(reinterpret_cast<const uint8_t *>(line), length) == length;
}

bool reportSbusFrame(uint32_t now, bool fresh) {
  char line[SBUS_REPORT_SPACE];
  int pos = 0;
  if (USE_PLOTTER) {
    for (int i = 0; i < 4; ++i) {
      const int value = fresh && !(flags & 0x0C) ? int(channels[i]) : -1;
      pos += snprintf(line + pos, sizeof(line) - pos, "CH%d:%d\t", i + 1, value);
    }
    pos += snprintf(line + pos, sizeof(line) - pos, "invalid:%d\n", int(!fresh || (flags & 0x0C)));
  } else if (!fresh) {
    pos = snprintf(line, sizeof(line), "NO SBUS MSP=%d\n", int(auxSeen));
  } else {
    for (int i = 0; i < 16; ++i) {
      pos += snprintf(line + pos, sizeof(line) - pos, "CH%d=%u ", i + 1, unsigned(channels[i]));
    }
    pos += snprintf(line + pos, sizeof(line) - pos, "CH17=%d CH18=%d LOST=%d FAILSAFE=%d",
                    int(bool(flags & 0x01)), int(bool(flags & 0x02)),
                    int(bool(flags & 0x04)), int(bool(flags & 0x08)));
    if (usableSbus(now)) {
      pos += snprintf(line + pos, sizeof(line) - pos, " PITCH=%d YAW=%d ROLL=%d GAIN=%d MSP=%d CENTER=%d",
                      processedAxis(0), processedAxis(1), processedAxis(2),
                      gainPercent, int(auxSeen), int(calibrated));
    }
    line[pos++] = '\n';
  }
  return writeUsbTelemetry(line, pos);
}

void reportAux() {
  char line[96];
  int pos = snprintf(line, sizeof(line), "AUX");
  for (const auto value : aux) {
    pos += snprintf(line + pos, sizeof(line) - pos, " %u", unsigned(value));
  }
  line[pos++] = '\n';
  writeUsbTelemetry(line, pos);
}

void loop() {
  while (sbus.available() > 0) {
    const int byte = sbus.read();
    if (byte < 0 || !readSbusByte(uint8_t(byte))) continue;
    // Ship each decoded frame when USB keeps up. With a slow host retain only the latest.
    sbusReportPending = !reportSbusFrame(lastFrame, true);
  }

  const uint32_t now = millis();
  if ((servoSignal || servoGoodFrames) && now - lastServoFrame >= SIGNAL_TIMEOUT_MS) loseServoSignal();
  serviceServos(now);
  serviceUsb();
  serviceMsp(now);
  serviceSbusProbe(millis());

  const bool fresh = received && now - lastFrame < SIGNAL_TIMEOUT_MS;
  if (fresh) {
    if (sbusReportPending && Serial.availableForWrite() >= SBUS_REPORT_SPACE)
      sbusReportPending = !reportSbusFrame(now, true);
  } else {
    sbusReportPending = false;
    if (now - lastNoSbusReport >= NO_SBUS_REPORT_INTERVAL_MS && reportSbusFrame(now, false))
      lastNoSbusReport = now;
  }

  if (USE_PLOTTER) return;
  if (now - lastAuxReport >= AUX_REPORT_INTERVAL_MS) {
    lastAuxReport = now;
    reportAux();
  }
  if (configReportPending || now - lastConfigReport >= CONFIG_REPORT_INTERVAL_MS)
    serviceConfigReport();
}
