# SbusMonitor

[English](README.md) | [Русский](README.ru.md)

SbusMonitor uses an ESP32-C3 to drive a camera mount or gimbal from SBUS head tracking. The firmware reads pitch, yaw and roll, controls up to three servos, and streams data to a Windows app. The app displays the input channels and two cubes that show the raw and processed orientation.

| Download | Purpose |
| --- | --- |
| [SbusMonitor.exe](release/SbusMonitor.exe) | Windows monitor. Double-click it to start. |
| [SbusMonitor-ESP32C3-4MB.bin](release/SbusMonitor-ESP32C3-4MB.bin) | Full flash image for an ESP32-C3 with 4 MB of flash. Write it at **0x0**. |
| [SHA256SUMS.txt](release/SHA256SUMS.txt) | SHA-256 checksums for both files. |

The firmware accepts standard inverted SBUS at 100,000 baud and forwards each received frame while the USB host can keep up. With a 100 Hz SBUS source, the monitor was tested at the same frame rate. The servo outputs use standard 50 Hz PWM. [SBUS protocol](https://github.com/bolderflight/sbus#description)

## What you need

- An ESP32-C3 with 4 MB of flash and access to the chip’s **native USB Serial/JTAG**. Use the connector or pins wired to native USB. If your board has a USB-to-UART bridge, check its schematic for the native USB connection. [USB on ESP32-C3](https://docs.espressif.com/projects/arduino-esp32/en/latest/tutorials/cdc_dfu_flash.html)
- An SBUS source with an **SBUS OUT** signal. Set up the transmitter or controller to send head movement on **CH14 Pitch**, **CH15 Yaw** and **CH16 Roll**.
- One to three servos that accept 50 Hz PWM, plus a separate power supply for the servos.
- A Windows PC with .NET Framework 4.x and a USB data cable.
- A flight controller with MSP support if you want AUX controls for centering, gain or center trim.

## Wiring

Disconnect power from the board, controller and servos before wiring. The numbers below are **GPIO numbers**. Check how they are labeled on your board.

### SBUS, USB and MSP

![ESP32-C3 wiring for the SBUS source, native USB and the flight controller UART](docs/images/en/signal-wiring.svg)

| ESP32-C3 connection | Connect to | Purpose |
| --- | --- | --- |
| Native USB | Computer USB | Board power, flashing and the Windows monitor |
| **GPIO4** | **SBUS OUT** on the source | SBUS input on UART1, 100,000 baud, 8E2 |
| **GPIO20 · RX** | Flight controller **TX** | Receive MSP responses on UART0 |
| **GPIO21 · TX** | Flight controller **RX** | Send MSP requests at 115,200 baud, 8N1 |
| **GND** | SBUS source GND and flight controller GND | Common reference for digital signals |

For MSP, cross the transmit and receive lines. Connect ESP32 RX to controller TX and ESP32 TX to controller RX. Enable **MSP** at **115200** on the selected controller UART. The controller must respond to **MSP_RC** so that the monitor can use its AUX data. [UART wiring](https://docs.espressif.com/projects/esptool/en/latest/esp32c3/esptool/serial-connection.html)

ESP32 GPIO uses **3.3 V logic**. If the source drives a signal line at 5 V, use suitable level shifting before the ESP32 input. Locate **SBUS OUT** in the source schematic. If a header is simply marked SBUS, check the device documentation for the signal direction. [Espressif hardware design guidelines](https://docs.espressif.com/projects/esp-hardware-design-guidelines/en/latest/esp32c3/schematic-checklist.html)

### Servos and power

![Three servos driven by GPIO5, GPIO6 and GPIO7, with an external supply and a common ground](docs/images/en/servo-wiring.svg)

| Servo | Default signal from the ESP32 | Power |
| --- | --- | --- |
| Servo 1 | **GPIO5** | V+ and GND from the external supply |
| Servo 2 | **GPIO6** | V+ and GND from the external supply |
| Servo 3 | **GPIO7** | V+ and GND from the external supply |

Connect the **external supply GND** to **ESP32 GND**. Connect the supply’s positive output to the servo V+ leads. Choose the voltage specified for your servos and a supply rated for their combined current. TowerPro lists 4.8 V as the operating voltage for the original SG90 Digital. [SG90 Digital specifications](https://towerpro.com.tw/product/sg90-7/)

For the first test, leave the linkage or gimbal free to move. Start with **1000–2000 µs** and gradually adjust the limits to the available mechanical travel. The neutral pulse is **1500 µs**. When SBUS is lost, the firmware gradually returns enabled servos to neutral.

## Flashing the ESP32

### Flash the prebuilt image

1. Connect the ESP32-C3 to the PC over native USB and find its COM port. Close any monitor window using that port.
2. Install [esptool 5](https://docs.espressif.com/projects/esptool/en/latest/esp32c3/installation.html). For a fresh installation, use the [full flash image](release/SbusMonitor-ESP32C3-4MB.bin). Open a Windows command prompt in the repository root and replace COM6 with your board’s port.

```cmd
py -m pip install "esptool>=5,<6"
py -m esptool --chip esp32c3 --port COM6 write-flash 0x0 release\SbusMonitor-ESP32C3-4MB.bin
```

3. Wait for verification to finish, then restart the ESP32. If esptool cannot enter download mode, hold **BOOT**, briefly press **RESET**, release **BOOT**, and check the COM port again. [ESP32-C3 download mode](https://docs.espressif.com/projects/arduino-esp32/en/latest/tutorials/cdc_dfu_flash.html)

**Updating a configured board.** The full image covers the NVS region and clears the saved configuration. To keep your settings on this firmware, build and upload the sketch with Arduino IDE or Arduino CLI with full flash erase disabled. [Flashing a merged image](https://docs.espressif.com/projects/esptool/en/latest/esp32c3/esptool/basic-commands.html#merge-binaries-for-flashing-merge-bin)

## Setting up SbusMonitor

The screenshots use an example configuration. Select the COM port and GPIO assignments that match your wiring.

### 1. Connect and check SBUS

Open [SbusMonitor.exe](release/SbusMonitor.exe), select the board’s COM port, and click **Connect**. If you plugged in the board after launching the app, click **Refresh**.

![Connection controls, COM port, SBUS channels and both orientation cubes](docs/images/en/monitor-connection.png)

Move your head along one axis at a time and check that the corresponding channel changes. **SBUS … Hz** is the number of valid frames the app receives per second. **Raw SBUS** shows the input movement. **After settings** shows orientation with the configured center and gain applied.

### 2. Assign servos and set their travel

Open **Servo outputs**.

![Three servo columns, separate pitch, yaw and roll sensitivity controls, center trim and action buttons](docs/images/en/monitor-servos.png)

1. In each servo column, choose the GPIO for the signal lead and select **CH14 Pitch**, **CH15 Yaw** or **CH16 Roll**. Select **Off** for an unused output.
2. Check the direction of travel. Set **Reverse** if that axis moves the camera in the opposite direction.
3. Enter the **Min.** and **Max.** PWM pulse widths in microseconds. Start with **1000–2000 µs**.
4. Set sensitivity from **5% to 200%** separately for each axis. The setting applies to any servo assigned to that axis. Increase it for more camera travel from the same head movement.
5. Set **Auto-center** to **1 s** or longer if you want automatic centering after the channels stay nearly still. To center manually, hold a neutral head position and click **Center servos** while SBUS is active.
6. Click **Save servos**. If you assigned an AUX control for center trim, turn the knob to check the selected axis.

The servo outputs support **GPIO0, 1, 3, 5, 6, 7 and 10**. Assign a different GPIO to each servo and account for the UART and SBUS pin assignments.

### 3. Change UART and SBUS pins

Open **GPIO and UART**. Select **RX ESP32** and **TX ESP32** for MSP in the left panel, then choose **SBUS RX** in the right panel. Click **Save GPIO** to apply the new assignments. Check your wiring before testing the signal.

![GPIO and UART tab with separate pin selectors for RX, TX and SBUS RX](docs/images/en/monitor-gpio-uart.png)

The communication pins can use **GPIO0, 1, 3, 4, 5, 6, 7, 10, 20 and 21**. Assign a different pin to each of the three signals. If a pin is already assigned to a servo or another signal, move that assignment first.

### 4. Set up AUX from the flight controller

Open **AUX settings** and select **AUX1–AUX14** as the source for centering and, optionally, gain. **Live AUX** shows the current value of each selected channel in microseconds.

![AUX settings with a centering range, source selectors and three gain points](docs/images/en/monitor-aux.png)

- **Centering command** triggers when the AUX value enters the configured range. For example, **1700–2200 µs** can represent the high position of a three-position switch if the reported value falls in that range.
- **Gain control** changes the motion scale of the right-hand cube. Enter the knob positions for **×0.50**, **×1.00** and **×2.00** in ascending order.
- **Center trim via AUX** is on the **Servo outputs** tab. Assign a separate AUX channel to pitch, yaw or roll as needed. An AUX value near **1500 µs** applies zero offset.

Click **Save AUX** to apply this tab’s settings. You can change the theme and language from the top bar. The app remembers those choices on the PC.

## Building from source

| Path | Contents |
| --- | --- |
| [firmware/SbusMonitor](firmware/SbusMonitor) | Arduino sketch, head-tracking code and MSP parser |
| [PC](PC) | C# Windows Forms sources and build script |
| [docs/images](docs/images) | Wiring diagrams and screenshots for both languages |
| [release](release) | Ready-to-use files and checksums |

### ESP32-C3

Open [SbusMonitor.ino](firmware/SbusMonitor/SbusMonitor.ino) in Arduino IDE. Install the **esp32 by Espressif Systems** board package. The build was tested with version **4.0.0**. Select **ESP32C3 Dev Module**, **USB CDC On Boot → Enabled**, **Flash Size → 4MB**, and the **Default 4MB with spiffs** partition scheme. Select the native USB COM port for uploads. [Arduino ESP32 board settings](https://docs.espressif.com/projects/arduino-esp32/en/latest/guides/tools_menu.html)

With the board package installed, these Arduino CLI commands build and upload the same configuration from the repository root.

```cmd
arduino-cli compile --fqbn esp32:esp32:esp32c3:CDCOnBoot=cdc --build-path build\esp32 firmware\SbusMonitor
arduino-cli upload --port COM6 --fqbn esp32:esp32:esp32c3:CDCOnBoot=cdc --input-dir build\esp32 --verify firmware\SbusMonitor
```

Arduino creates **SbusMonitor.ino.merged.bin** in the build directory. The prebuilt image in this package combines the bootloader, partition table, initial OTA data and application at the offsets in the build’s `flash_args` file.

### Windows app

Run the following command from the repository root in Windows Command Prompt. The build uses the .NET Framework compiler.

```cmd
PC\Build.cmd release\SbusMonitor.exe
```

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No COM port appears | The USB data cable, native USB connection and the device entry in Windows Device Manager. |
| The COM port is busy | Close Arduino Serial Monitor and other apps using the same port. |
| ESP32 is connected but there is no SBUS | Source power, SBUS output configuration, common ground and the selected pin on **GPIO and UART**. |
| SBUS works but AUX is missing | Crossed RX and TX, common ground, and MSP at 115200 on the controller UART. |
| A servo jitters or buzzes at its end stop | Common ground, voltage drop on the external supply, and the servo PWM limits. |

