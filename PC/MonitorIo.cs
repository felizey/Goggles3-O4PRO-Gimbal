using System;
using System.Linq;
using System.Windows.Forms;

namespace SbusMonitor
{
    internal sealed partial class MonitorForm
    {
        private readonly ComboBox[] ioPickers = new ComboBox[Protocol.DefaultIoPins.Length];
        private readonly bool[] ioDirty = new bool[Protocol.DefaultIoPins.Length];
        private int[] activeIoPins = Protocol.DefaultIoPins;
        private int[] activeServoPins = Protocol.DefaultServoPins;
        private Label ioStatus;
        private Button ioSave;
        private bool ioLoaded;
        private long? ioWaitSince, ioSaveAt;

        private void CreateIoPage(Panel page)
        {
            var mspCard = Place(page, new Card(), 0, 0, 450, 168);
            var sbusCard = Place(page, new Card(), 462, 0, 450, 168);
            LabelAt(mspCard, 14, 8, 422, "UART контроллера (MSP)", 28, false, 14, english: "Flight controller UART (MSP)");
            LabelAt(sbusCard, 14, 8, 422, "Вход SBUS", 28, false, 14, english: "SBUS input");
            LabelAt(mspCard, 14, 40, 422, "UART0 · 115200 бод", 24, true, english: "UART0 · 115200 baud");
            LabelAt(sbusCard, 14, 40, 422, "UART1 · 100000 бод · инвертированный вход", 24, true,
                english: "UART1 · 100000 baud · inverted input");

            string[] options = Protocol.IoPins.Select(pin => "GPIO" + pin).ToArray();
            string[] captions = { "RX ESP32", "TX ESP32", "SBUS RX" };
            for (int i = 0; i < ioPickers.Length; i++)
            {
                var card = i < 2 ? mspCard : sbusCard;
                int x = i == 1 ? 232 : 14;
                LabelAt(card, x, 78, 93, captions[i], 32, true);
                ioPickers[i] = DropDown(card, x + 94, 78, 106, options);
                ioPickers[i].SelectedIndex = Array.IndexOf(Protocol.IoPins, Protocol.DefaultIoPins[i]);
                SetAccessibleName(ioPickers[i], "Вывод " + captions[i], captions[i] + " pin");
            }
            LabelAt(mspCard, 14, 124, 422, "К контроллеру: RX ESP32 → TX, TX ESP32 → RX.", 29, true,
                english: "To flight controller: ESP32 RX → TX, ESP32 TX → RX.");
            LabelAt(sbusCard, 14, 124, 422, "На этот вывод подаётся сигнал SBUS приёмника.", 29, true,
                english: "Connect the receiver’s SBUS signal to this pin.");

            ioStatus = LabelAt(page, 0, 183, 700, "Подключитесь, чтобы загрузить распиновку ESP32.", 43, true,
                english: "Connect to load ESP32 pin assignments.");
            ioSave = ButtonAt(page, 736, 189, 176, "Сохранить GPIO", (s, e) => SaveIo(), true, english: "Save GPIO");
            ObserveEdits(ioPickers, IoEdited);
        }

        private void IoEdited(int index)
        {
            if (applyingSettings)
                return;
            ioDirty[index] = true;
            SetText(ioStatus, "Есть несохранённые назначения GPIO.", "There are unsaved GPIO assignments.");
        }

        private void BeginIoLoad(long now)
        {
            ioWaitSince = now;
            SetText(ioStatus, "Загружаю распиновку ESP32…", "Reading ESP32 pin assignments…");
        }

        private void ResetIo()
        {
            ioLoaded = false;
            ioWaitSince = ioSaveAt = null;
            activeIoPins = Protocol.DefaultIoPins;
            activeServoPins = Protocol.DefaultServoPins;
            if (ioDirty.Contains(true))
                SetText(ioStatus, "Черновик GPIO. Подключите ESP32 для сохранения.", "GPIO draft. Connect to ESP32 to save.");
            else
                SetText(ioStatus, "Подключитесь, чтобы загрузить распиновку ESP32.", "Connect to load ESP32 pin assignments.");
        }

        private void UpdateIoControls()
        {
            bool canEdit = ioLoaded && !ioSaveAt.HasValue && !servoSaveAt.HasValue;
            foreach (var picker in ioPickers)
                picker.Enabled = canEdit;
            ioSave.Enabled = canEdit && servoLoaded;
        }

        private void SaveIo()
        {
            int[] pins = ioPickers.Select(picker => Protocol.IoPins[picker.SelectedIndex]).ToArray();
            if (!Protocol.ValidIoPins(pins))
            {
                SetText(ioStatus, "Назначьте разные GPIO для RX, TX и SBUS.", "Assign different GPIO pins to RX, TX and SBUS.");
                return;
            }
            var conflict = pins.Intersect(activeServoPins).ToArray();
            if (conflict.Length != 0)
            {
                SetText(ioStatus, "GPIO{0} назначен сервоприводу.", "GPIO{0} is assigned to a servo output.", conflict[0]);
                return;
            }

            if (TrySend(Protocol.Command("SETIO", pins), ioStatus,
                "Не удалось отправить распиновку. Проверьте подключение.", "Could not send pin assignments. Check the connection."))
            {
                ioSaveAt = clock.ElapsedMilliseconds;
                SetText(ioStatus, "Сохраняю распиновку…", "Saving pin assignments…");
                UpdateControls();
            }
        }

        private void ProcessIo(string line)
        {
            bool saved = line.StartsWith("IO SAVED ", StringComparison.Ordinal);
            int[] pins = Protocol.Values(line, saved ? "IO SAVED " : "IO CFG ", ioPickers.Length);
            if (Protocol.ValidIoPins(pins))
            {
                if (!saved && ioSaveAt.HasValue)
                    return;
                if (saved)
                {
                    ioSaveAt = null;
                    Array.Clear(ioDirty, 0, ioDirty.Length);
                    SetText(ioStatus, "Распиновка сохранена на ESP32.", "Pin assignments saved to ESP32.");
                }
                else if (!ioLoaded)
                {
                    if (ioDirty.Contains(true))
                        SetText(ioStatus, "Черновик GPIO сохранён в окне.", "Unsaved GPIO assignments were kept.");
                    else
                        SetText(ioStatus, "Распиновка загружена с ESP32.", "Pin assignments loaded from ESP32.");
                }
                ioLoaded = true;
                ioWaitSince = null;
                activeIoPins = pins;
                Apply(ioPickers, ioDirty, pins.Select(pin => (decimal)Array.IndexOf(Protocol.IoPins, pin)).ToArray());
                UpdateControls();
                return;
            }
            if (!ioSaveAt.HasValue)
                return;
            switch (line)
            {
                case "IO ERR RANGE":
                    SetText(ioStatus, "ESP32 отклонила назначения GPIO.", "ESP32 rejected the GPIO assignments.");
                    break;
                case "IO ERR CONFLICT":
                    SetText(ioStatus, "Один из GPIO занят выходом сервопривода.", "A GPIO is assigned to a servo output.");
                    break;
                case "IO ERR UART":
                    SetText(ioStatus, "ESP32 не смогла запустить UART на выбранных выводах.", "ESP32 could not start UART on the selected pins.");
                    break;
                case "IO ERR SAVE":
                    SetText(ioStatus, "ESP32 не смогла сохранить распиновку.", "ESP32 could not store the pin assignments.");
                    break;
                default: return;
            }
            ioSaveAt = null;
            UpdateControls();
        }

        private void CheckIoTimeout(long now)
        {
            if (now - ioSaveAt > 2000)
            {
                ioSaveAt = null;
                TrySend("GET", null, null, null);
                SetText(ioStatus, "Нет подтверждения. Считываю распиновку повторно…", "Save confirmation timed out. Reading pin assignments again…");
                ioLoaded = false;
                ioWaitSince = now;
                UpdateControls();
            }
            if (now - ioWaitSince > 4000)
            {
                ioWaitSince = null;
                SetText(ioStatus, "Настройка GPIO недоступна. Проверьте прошивку ESP32.",
                    "GPIO configuration unavailable. Check the ESP32 firmware.");
            }
        }
    }
}

