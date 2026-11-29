using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;
using Interlocked = System.Threading.Interlocked;

[assembly: System.Reflection.AssemblyTitle("SBUS Monitor")]
[assembly: System.Reflection.AssemblyDescription("SBUS and servo settings for ESP32-C3")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace SbusMonitor
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorForm());
        }
    }

    internal sealed partial class MonitorForm : Form
    {
        private static readonly string[] ChannelLabels = { "CH14 Pitch", "CH15 Yaw", "CH16 Roll" };
        private static readonly string[] AuxChoices = new[] { "Выкл." }.Concat(Enumerable.Range(1, 14).Select(i => "AUX" + i)).ToArray();

        private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
        private readonly Dictionary<Control, KeyValuePair<string, string>> translatedText = new Dictionary<Control, KeyValuePair<string, string>>();
        private readonly Dictionary<Control, KeyValuePair<string, string>> accessibleNames = new Dictionary<Control, KeyValuePair<string, string>>();
        private readonly List<Action> colorBindings = new List<Action>();
        private bool isEnglish;
        private int selectedSettings;
        private StatusTone statusTone;

        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer timer = new Timer { Interval = 25 };
        private readonly ComboBox ports;
        private readonly Button refresh, connect, auxSave, servoSave, servoCenter;
        private readonly Label status, flags, output, liveAux, auxStatus, servoStatus, sampleRate;
        private readonly AccentDot statusDot;
        private readonly ChannelMeter[] bars = new ChannelMeter[3];
        private readonly Label[] numbers = new Label[3];
        private readonly Control[] auxFields = new Control[7];
        // The three reverse checkboxes are separate edits but share one field on the wire.
        private const int PitchSensitivityControl = 6;
        private const int YawSensitivityControl = 17;
        private const int FirstPinControl = 19;
        private readonly Control[] servoFields = new Control[Protocol.PinFields + 2];
        private readonly Label[] sensitivityLabels = new Label[3];
        private readonly bool[] auxDirty = new bool[7];
        private readonly bool[] servoDirty = new bool[Protocol.PinFields + 2];
        private readonly PoseView view = new PoseView();

        private SerialPort serial;
        private int readScheduled;
        private string partialLine = "";
        private int[] auxValues = new int[14];
        private bool applyingSettings, auxLoaded, servoLoaded, centerSupported;
        private int servoCount, validSamples;
        private long lastFrame, lastQuery, rateSince, auxWaitSince, servoWaitSince;
        private long? auxSaveAt, servoSaveAt, centerAt;

        public MonitorForm()
        {
            Text = "SBUS Monitor - ESP32-C3";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Font;
            Theme.Light = UiPreferences.Read("LightTheme");
            isEnglish = UiPreferences.Read("English");
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            var screen = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(984, screen.Width - 36), Math.Min(736, screen.Height - 65));
            MinimumSize = new Size(Math.Min(770, Width), Math.Min(580, Height));

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(960, 736) };
            Controls.Add(scroll);
            var content = Place(scroll, new Panel(), 0, 0, 960, 736);
            scroll.ClientSizeChanged += (s, e) =>
                content.Left = Math.Max(0, (scroll.ClientSize.Width - content.Width) / 2) + scroll.AutoScrollPosition.X;
            content.Left = Math.Max(0, (scroll.ClientSize.Width - content.Width) / 2);

            LabelAt(content, 24, 9, 253, "SBUS Monitor", 40, false, 24);
            LabelAt(content, 25, 49, 253, "ESP32-C3  /  USB 115200 бод", 22, true, english: "ESP32-C3  /  USB 115200 baud");
            var lightTheme = Place(content, new ThemeSwitch { Checked = Theme.Light }, 285, 33, 143, 35);
            SetText(lightTheme, "Светлая тема", "Light theme");
            LabelAt(content, 438, 15, 102, "Язык", 20, true, english: "Language");
            var language = DropDown(content, 438, 36, 100, "Русский", "English");
            SetAccessibleName(language, "Язык интерфейса", "Interface language");
            language.SelectedIndex = isEnglish ? 1 : 0;

            LabelAt(content, 550, 15, 105, "Порт ESP32", 20, true, english: "ESP32 port");
            ports = DropDown(content, 550, 36, 99);
            SetAccessibleName(ports, "Порт ESP32", "ESP32 port");
            refresh = ButtonAt(content, 662, 32, 106, "Обновить", (s, e) => FindPorts(), english: "Refresh");
            connect = ButtonAt(content, 780, 32, 156, "Подключить", (s, e) => ToggleConnection(), true, english: "Connect");

            var connection = Place(content, new Card(), 24, 77, 912, 34);
            statusDot = Place(connection, new AccentDot(), 14, 12, 10, 10);
            status = LabelAt(connection, 33, 1, 864, "Выберите COM-порт и нажмите «Подключить».", 31, true, english: "Select a COM port and click Connect.");

            var signal = Place(content, new Card(), 24, 125, 322, 197);
            LabelAt(signal, 14, 9, 155, "Каналы SBUS", 24, false, 12, english: "SBUS channels");
            sampleRate = LabelAt(signal, 165, 9, 142, "SBUS —", 24, true, english: "SBUS —");
            sampleRate.TextAlign = ContentAlignment.MiddleRight;
            for (int i = 0; i < ChannelLabels.Length; i++)
            {
                int y = 43 + 30 * i;
                LabelAt(signal, 14, y, 93, ChannelLabels[i], 23);
                bars[i] = Place(signal, new ChannelMeter(), 109, y + 7, 144, 9);
                numbers[i] = LabelAt(signal, 255, y, 52, "—", 23);
                numbers[i].TextAlign = ContentAlignment.MiddleRight;
            }
            Divider(signal, 14, 136, 294, 1);
            flags = LabelAt(signal, 14, 145, 294, "", 26, true);

            var orientation = Place(content, new Card(), 358, 125, 578, 197);
            LabelAt(orientation, 14, 9, 550, "Ориентация очков", 24, false, 12, english: "Goggles orientation");
            Place(orientation, view, 12, 32, 554, 132);
            output = LabelAt(orientation, 14, 165, 550, "", 26, true);

            var servoPage = Place(content, new Panel(), 24, 384, 912, 329);
            var auxPage = Place(content, new Panel(), 24, 384, 912, 329);
            var ioPage = Place(content, new Panel(), 24, 384, 912, 329);
            var settingsPages = new[] { servoPage, auxPage, ioPage };
            var settingsTabs = new[]
            {
                ButtonAt(content, 24, 336, 172, "Сервоприводы", null, english: "Servo outputs"),
                ButtonAt(content, 204, 336, 174, "Настройки AUX", null, english: "AUX settings"),
                ButtonAt(content, 386, 336, 156, "GPIO и UART", null, english: "GPIO and UART")
            };
            for (int i = 0; i < settingsTabs.Length; i++)
            {
                int index = i;
                settingsTabs[i].Click += (s, e) => SelectSettings(settingsPages, settingsTabs, index);
            }
            Divider(content, 558, 353, 378, 1);

            string[] servoChoices = new[] { "Выкл." }.Concat(ChannelLabels).ToArray();
            string[] pinChoices = Protocol.ServoPins.Select(pin => "GPIO" + pin).ToArray();
            for (int i = 0; i < 3; i++)
            {
                var card = Place(servoPage, new Card(), i * 308, 0, 296, 170);
                LabelAt(card, 14, 8, 160, "Серво " + (i + 1), 27, false, 14, english: "Servo " + (i + 1));
                var pinPicker = DropDown(card, 180, 8, 101, pinChoices);
                pinPicker.SelectedIndex = Array.IndexOf(Protocol.ServoPins, Protocol.DefaultServoPins[i]);
                servoFields[FirstPinControl + i] = pinPicker;
                SetAccessibleName(pinPicker, "Вывод GPIO серво " + (i + 1), "Servo " + (i + 1) + " GPIO pin");

                string accessibleName = "Серво " + (i + 1) + " — ";
                string accessibleEnglish = "Servo " + (i + 1) + " — ";
                LabelAt(card, 14, 43, 88, "Канал", 28, true, english: "Channel");
                servoFields[i] = DropDown(card, 104, 42, 177, servoChoices);
                SetAccessibleName(servoFields[i], accessibleName + "канал", accessibleEnglish + "channel");

                var reverse = Place(card, new CheckBox { Text = "Реверс", FlatStyle = FlatStyle.Flat }, 14, 77, 267, 24);
                BindColors(() =>
                {
                    reverse.FlatAppearance.BorderColor = Theme.Muted;
                    reverse.FlatAppearance.CheckedBackColor = Theme.Selected;
                    reverse.FlatAppearance.MouseOverBackColor = Theme.Field;
                });
                SetText(reverse, "Реверс", "Reverse");
                SetAccessibleName(reverse, accessibleName + "реверс", accessibleEnglish + "reverse");
                servoFields[i + 3] = reverse;

                Divider(card, 14, 105, 267, 1);
                LabelAt(card, 14, 110, 267, "Границы ШИМ, мкс", 21, true, english: "PWM limits, µs");
                LabelAt(card, 14, 130, 42, "Мин.", 27, true, english: "Min.");
                LabelAt(card, 147, 130, 52, "Макс.", 27, true, english: "Max.");
                servoFields[8 + i * 2] = Number(card, 59, 132, 77, 500, 1499, 1000, 10);
                servoFields[9 + i * 2] = Number(card, 202, 132, 79, 1501, 2500, 2000, 10);
                SetAccessibleName(servoFields[8 + i * 2], accessibleName + "минимум ШИМ", accessibleEnglish + "minimum PWM");
                SetAccessibleName(servoFields[9 + i * 2], accessibleName + "максимум ШИМ", accessibleEnglish + "maximum PWM");
            }

            var shared = Place(servoPage, new Card(), 0, 182, 912, 84);
            string[] axes = { "Pitch", "Yaw", "Roll" };
            LabelAt(shared, 14, 9, 399, "Чувствительность, %", 25, false, 11, english: "Sensitivity, %");
            for (int i = 0; i < axes.Length; i++)
            {
                int x = 14 + 135 * i;
                int field = SensitivityControl(i);
                sensitivityLabels[i] = LabelAt(shared, x, 42, 48, axes[i], 27, true);
                servoFields[field] = Number(shared, x + 49, 43, 68, 5, 200, 20, 1, 1);
                SetAccessibleName(servoFields[field], "Чувствительность " + axes[i] + ", %", axes[i] + " sensitivity, %");
            }
            Divider(shared, 430, 13, 1, 58);
            LabelAt(shared, 448, 9, 448, "Подстройка центра через AUX", 25, false, 11, english: "Center trim via AUX");
            for (int i = 0; i < axes.Length; i++)
            {
                int x = 448 + 151 * i;
                LabelAt(shared, x, 42, 52, axes[i], 26, true);
                servoFields[14 + i] = DropDown(shared, x + 53, 42, 90, AuxChoices);
                SetAccessibleName(servoFields[14 + i], "Подстройка центра " + axes[i], axes[i] + " center trim");
            }

            LabelAt(servoPage, 0, 284, 111, "Автоцентр", 35, true, english: "Auto-center");
            var delayChoices = Protocol.AutoCenterDelays.Select(delay => delay == 0 ? "Выкл." : delay + " с").ToArray();
            servoFields[7] = DropDown(servoPage, 113, 286, 78, delayChoices);
            SetAccessibleName(servoFields[7], "Задержка автоцентрирования", "Auto-center delay");
            servoStatus = LabelAt(servoPage, 206, 281, 343, "Подключитесь, чтобы загрузить настройки серв.", 40, true, english: "Connect to load servo settings.");
            servoCenter = ButtonAt(servoPage, 558, 284, 166, "Центрировать", (s, e) => CenterServos(), english: "Center servos");
            servoSave = ButtonAt(servoPage, 736, 284, 176, "Сохранить", (s, e) => SaveServos(), true, english: "Save servos");

            var centerAux = Place(auxPage, new Card(), 0, 0, 450, 169);
            var gainAux = Place(auxPage, new Card(), 462, 0, 450, 169);
            LabelAt(centerAux, 14, 8, 413, "Команда центрирования", 28, false, 14, english: "Centering command");
            LabelAt(gainAux, 14, 8, 413, "Регулировка усиления", 28, false, 14, english: "Gain control");
            LabelAt(centerAux, 14, 47, 88, "Источник", 29, true, english: "Source");
            LabelAt(gainAux, 14, 47, 88, "Источник", 29, true, english: "Source");
            auxFields[0] = DropDown(centerAux, 102, 47, 124, AuxChoices);
            auxFields[3] = DropDown(gainAux, 102, 47, 124, AuxChoices);
            SetAccessibleName(auxFields[0], "Источник команды центрирования", "Centering command source");
            SetAccessibleName(auxFields[3], "Источник усиления", "Gain source");
            LabelAt(centerAux, 14, 90, 410, "Диапазон сигнала, мкс", 24, true, english: "Signal range, µs");
            LabelAt(gainAux, 14, 90, 410, "Точки кривой усиления, мкс", 24, true, english: "Gain curve points, µs");
            int[] auxDefaults = { 1, 1700, 2200, 2, 1000, 1500, 2000 };
            string[] positionCaptions = { "От", "До", "×0,50", "×1,00", "×2,00" };
            string[] positionEnglish = { "From", "To", "×0.50", "×1.00", "×2.00" };
            int[] positionIndexes = { 1, 2, 4, 5, 6 };
            for (int i = 0; i < positionIndexes.Length; i++)
            {
                int index = positionIndexes[i];
                var card = i < 2 ? centerAux : gainAux;
                int x = 14 + 143 * (i < 2 ? i : i - 2);
                LabelAt(card, x, 121, 50, positionCaptions[i], 27, true, english: positionEnglish[i]);
                auxFields[index] = Number(card, x + 52, 122, 79, 800, 2200, auxDefaults[index]);
                SetAccessibleName(auxFields[index], (i < 2 ? "Диапазон центрирования " : "Точка усиления ") + positionCaptions[i],
                    (i < 2 ? "Centering range " : "Gain point ") + positionEnglish[i]);
            }
            Assign(auxFields[0], auxDefaults[0]);
            Assign(auxFields[3], auxDefaults[3]);
            var live = Place(auxPage, new Card(), 0, 182, 912, 50);
            liveAux = LabelAt(live, 14, 1, 884, "Сигнал AUX —", 48, english: "Live AUX —");
            auxStatus = LabelAt(auxPage, 0, 247, 716, "Подключитесь, чтобы загрузить настройки AUX.", 40, true, english: "Connect to load AUX settings.");
            auxSave = ButtonAt(auxPage, 736, 251, 176, "Сохранить AUX", (s, e) => SaveAux(), true, english: "Save AUX");
            CreateIoPage(ioPage);
            BindColors(() => StyleSettingsTabs(settingsTabs));
            SelectSettings(settingsPages, settingsTabs, 0);

            ObserveEdits(auxFields, AuxEdited);
            ObserveEdits(servoFields, ServoEdited);
            timer.Tick += (s, e) => Poll();
            ClearChannels();
            UpdateControls();
            FindPorts();
            ChangeLanguage(isEnglish);
            lightTheme.CheckedChanged += (s, e) =>
            {
                ChangeTheme(lightTheme.Checked);
                UiPreferences.Write("LightTheme", lightTheme.Checked);
            };
            language.SelectedIndexChanged += (s, e) =>
            {
                bool english = language.SelectedIndex == 1;
                ChangeLanguage(english);
                UiPreferences.Write("English", english);
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
        }

        private void SelectSettings(Panel[] pages, Button[] tabs, int selected)
        {
            selectedSettings = selected;
            for (int i = 0; i < pages.Length; i++)
                pages[i].Visible = i == selected;
            StyleSettingsTabs(tabs);
        }

        private void StyleSettingsTabs(Button[] tabs)
        {
            for (int i = 0; i < tabs.Length; i++)
            {
                bool selected = i == selectedSettings;
                tabs[i].BackColor = selected ? Theme.Selected : Theme.Surface;
                tabs[i].ForeColor = selected ? Theme.Accent : Theme.Text;
                tabs[i].FlatAppearance.BorderColor = selected ? Theme.Accent : Theme.Border;
            }
        }

        private enum StatusTone { Neutral, Active, Warning, Error }

        private void SetText(Control control, string russian, string english, params object[] arguments)
        {
            if (arguments.Length != 0)
            {
                russian = string.Format(RussianCulture, russian, arguments);
                english = string.Format(EnglishCulture, english, arguments);
            }
            var text = new KeyValuePair<string, string>(russian, english);
            translatedText[control] = text;
            control.Text = isEnglish ? text.Value : text.Key;
        }

        private void SetAccessibleName(Control control, string russian, string english)
        {
            accessibleNames[control] = new KeyValuePair<string, string>(russian, english);
            control.AccessibleName = isEnglish ? english : russian;
        }

        private void ChangeLanguage(bool english)
        {
            isEnglish = english;
            foreach (var entry in translatedText)
                entry.Key.Text = english ? entry.Value.Value : entry.Value.Key;
            foreach (var entry in accessibleNames)
                entry.Key.AccessibleName = english ? entry.Value.Value : entry.Value.Key;

            // Update display strings while preserving the choices and unsaved edits.
            applyingSettings = true;
            try
            {
                string off = english ? "Off" : "Выкл.";
                ChangeItem((ComboBox)auxFields[0], 0, off);
                ChangeItem((ComboBox)auxFields[3], 0, off);
                for (int i = 0; i < 3; i++)
                {
                    ChangeItem((ComboBox)servoFields[i], 0, off);
                    ChangeItem((ComboBox)servoFields[14 + i], 0, off);
                }
                var delays = (ComboBox)servoFields[7];
                ChangeItem(delays, 0, off);
                for (int i = 1; i < Protocol.AutoCenterDelays.Length; i++)
                    ChangeItem(delays, i, Protocol.AutoCenterDelays[i] + (english ? " s" : " с"));
            }
            finally
            {
                applyingSettings = false;
            }

            view.English = english;
            view.Invalidate();
        }

        private static void ChangeItem(ComboBox picker, int index, string text)
        {
            if (Equals(picker.Items[index], text))
                return;
            int selected = picker.SelectedIndex;
            picker.Items[index] = text;
            if (picker.SelectedIndex != selected)
                picker.SelectedIndex = selected;
        }

        private void BindColors(Action style)
        {
            style();
            colorBindings.Add(style);
        }

        private void ChangeTheme(bool light)
        {
            Theme.Light = light;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            foreach (Action apply in colorBindings)
                apply();
            PaintStatus();
            if (IsHandleCreated)
                Theme.ApplyTitleBar(Handle);
            Invalidate(true);
        }

        private void PaintStatus()
        {
            Color color = Theme.Muted;
            switch (statusTone)
            {
                case StatusTone.Active: color = Theme.Accent; break;
                case StatusTone.Warning: color = Theme.Warning; break;
                case StatusTone.Error: color = Theme.Error; break;
            }
            status.ForeColor = color;
            statusDot.ForeColor = color;
        }

        private T Place<T>(Control parent, T control, int x, int y, int width, int height) where T : Control
        {
            control.SetBounds(x, y, width, height);
            parent.Controls.Add(control);
            if (control is Card)
                BindColors(() => control.BackColor = Theme.Surface);
            else if (control is ThemedComboBox || control is ThemedNumber)
                BindColors(() =>
                {
                    control.BackColor = Theme.Field;
                    control.ForeColor = Theme.Text;
                });
            else if (control is PoseView)
                BindColors(() => control.BackColor = Theme.Background);
            return control;
        }

        private Label LabelAt(Control parent, int x, int y, int width, string text, int height = 24, bool muted = false, int headingSize = 0, string english = null)
        {
            var label = new Label
            {
                Text = text, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
                AutoEllipsis = true
            };
            if (headingSize > 0)
                label.Font = new Font("Segoe UI Semibold", headingSize);
            BindColors(() => label.ForeColor = muted ? Theme.Muted : Theme.Text);
            if (english != null)
                SetText(label, text, english);
            return Place(parent, label, x, y, width, height);
        }

        private void Divider(Control parent, int x, int y, int width, int height)
        {
            var divider = Place(parent, new Panel { TabStop = false }, x, y, width, height);
            BindColors(() => divider.BackColor = Theme.Border);
        }

        private Button ButtonAt(Control parent, int x, int y, int width, string text, EventHandler click, bool primary = false, string english = null)
        {
            var button = new Button
            {
                Text = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false
            };
            Action applyStyle = () =>
            {
                button.BackColor = primary ? (button.Enabled ? Theme.Accent : Theme.Field) : Theme.Surface;
                button.ForeColor = primary && button.Enabled ? Theme.AccentInk : Theme.Text;
                button.FlatAppearance.BorderColor = primary && button.Enabled ? Theme.Accent : Theme.Border;
                button.FlatAppearance.MouseOverBackColor = primary ? Theme.AccentHover : Theme.Field;
                button.FlatAppearance.MouseDownBackColor = primary ? Theme.AccentPressed : Theme.Selected;
            };
            BindColors(applyStyle);
            if (primary)
                button.EnabledChanged += (s, e) => applyStyle();

            if (click != null)
                button.Click += click;
            if (english != null)
                SetText(button, text, english);
            return Place(parent, button, x, y, width, 35);
        }

        private ComboBox DropDown(Control parent, int x, int y, int width, params string[] choices)
        {
            var box = Place(parent, new ThemedComboBox(), x, y, width, 28);
            box.Items.AddRange(choices);
            if (choices.Length > 0)
                box.SelectedIndex = 0;
            return box;
        }

        private NumericUpDown Number(Control parent, int x, int y, int width, int min, int max, int value, int step = 1, int decimals = 0)
        {
            return Place(parent, new ThemedNumber
            {
                Minimum = min, Maximum = max, Value = value, Increment = step, DecimalPlaces = decimals
            }, x, y, width, 29);
        }


        private static void ObserveEdits(Control[] fields, Action<int> change)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                int index = i;
                EventHandler edited = (s, e) => change(index);
                var picker = fields[i] as ComboBox;
                var number = fields[i] as NumericUpDown;
                if (picker != null)
                    picker.SelectedIndexChanged += edited;
                else if (number != null)
                    number.ValueChanged += edited;
                else
                    ((CheckBox)fields[i]).CheckedChanged += edited;
            }
        }

        private static void Assign(Control field, decimal value)
        {
            var picker = field as ComboBox;
            var number = field as NumericUpDown;
            if (picker != null)
                picker.SelectedIndex = (int)value;
            else if (number != null)
                number.Value = value;
            else
                ((CheckBox)field).Checked = value != 0;
        }

        private static decimal Read(Control field)
        {
            var picker = field as ComboBox;
            var number = field as NumericUpDown;
            if (picker != null)
                return picker.SelectedIndex;
            if (number != null)
                return number.Value;
            return ((CheckBox)field).Checked ? 1 : 0;
        }

        private void AuxEdited(int index)
        {
            if (index == 0 || index == 3)
                ShowLiveAux();
            if (applyingSettings)
                return;
            auxDirty[index] = true;
            if (auxLoaded)
                SetText(auxStatus, "Есть несохранённые изменения AUX.", "There are unsaved AUX settings.");
            else if (serial == null)
                SetText(auxStatus, "Черновик. Подключите ESP32 для сохранения.", "Draft changes. Connect to ESP32 to save.");
        }

        private void ServoEdited(int index)
        {
            if (applyingSettings)
                return;
            servoDirty[index] = true;
            if (servoLoaded)
                SetText(servoStatus, "Есть несохранённые настройки сервоприводов.", "There are unsaved servo settings.");
            else if (serial == null)
                SetText(servoStatus, "Черновик. Подключите ESP32 для сохранения.", "Draft changes. Connect to ESP32 to save.");
        }

        private void UpdateControls()
        {
            foreach (Control field in auxFields)
                field.Enabled = !auxSaveAt.HasValue;
            auxSave.Enabled = !auxSaveAt.HasValue && auxLoaded;

            bool edit = !servoSaveAt.HasValue && !centerAt.HasValue;
            int available = ServoControlCount(servoCount);
            for (int i = 0; i < servoFields.Length; i++)
                servoFields[i].Enabled = edit && (i < 3 || i < available);
            bool sharedOnly = servoCount >= 5 && servoCount < Protocol.AxisSensitivityFields;
            for (int axis = 1; axis < sensitivityLabels.Length; axis++)
            {
                sensitivityLabels[axis].Visible = !sharedOnly;
                servoFields[SensitivityControl(axis)].Visible = !sharedOnly;
            }
            if (sharedOnly)
            {
                SetText(sensitivityLabels[0], "Все", "All");
                SetAccessibleName(servoFields[PitchSensitivityControl], "Общая чувствительность, %", "Shared sensitivity, %");
            }
            else
            {
                SetText(sensitivityLabels[0], "Pitch", "Pitch");
                SetAccessibleName(servoFields[PitchSensitivityControl], "Чувствительность Pitch, %", "Pitch sensitivity, %");
            }
            servoSave.Enabled = edit && servoLoaded && !ioSaveAt.HasValue;
            UpdateIoControls();
            servoCenter.Enabled = edit && centerSupported;
        }

        private static int SensitivityControl(int axis)
        {
            return axis == 0 ? PitchSensitivityControl : YawSensitivityControl + axis - 1;
        }

        private static int ServoControlCount(int count)
        {
            return count >= 4 ? count + 2 : count;
        }

        private void ShowLiveAux()
        {
            int center = (int)Read(auxFields[0]);
            int gain = (int)Read(auxFields[3]);
            SetText(liveAux, "Сигнал AUX    Центр: " + AuxText(center, "мкс") + "     Усиление: " + AuxText(gain, "мкс"),
                "Live AUX    Center: " + AuxText(center, "µs") + "     Gain: " + AuxText(gain, "µs"));
        }

        private string AuxText(int index, string unit)
        {
            if (index <= 0)
                return "--";
            int value = auxValues[index - 1];
            return "AUX" + index + ": " + (value == 0 ? "--" : value + " " + unit);
        }

        private void SaveAux()
        {
            int[] values = auxFields.Select(field => (int)Read(field)).ToArray();
            if (values[1] > values[2] || values[4] >= values[5] || values[5] >= values[6])
            {
                SetText(auxStatus, "Проверьте границы центрирования и порядок точек усиления.", "Check the centering range and the order of the gain points.");
                return;
            }
            if (TrySend(Protocol.Command("SET", values), auxStatus, "Не удалось отправить настройки AUX. Проверьте подключение.", "Could not send AUX settings. Check the connection."))
            {
                auxSaveAt = clock.ElapsedMilliseconds;
                SetText(auxStatus, "Сохраняю настройки AUX…", "Saving AUX settings…");
                UpdateControls();
            }
        }

        private int[] ReadServoSettings()
        {
            var values = new int[servoCount];
            for (int i = 0; i < 3; i++)
                values[i] = Protocol.ServoChannels[(int)Read(servoFields[i])];
            if (values.Length >= 4)
            {
                for (int i = 0; i < 3; i++)
                    values[3] |= (int)Read(servoFields[3 + i]) << i;
            }
            if (values.Length >= 5)
                values[4] = ReadSensitivity(PitchSensitivityControl);
            if (values.Length >= Protocol.TravelFields)
            {
                values[5] = Protocol.AutoCenterDelays[(int)Read(servoFields[7])];
                for (int i = 6; i < Math.Min(values.Length, Protocol.TrimFields); i++)
                    values[i] = (int)Read(servoFields[i + 2]);
            }
            if (values.Length >= Protocol.AxisSensitivityFields)
            {
                values[15] = ReadSensitivity(YawSensitivityControl);
                values[16] = ReadSensitivity(YawSensitivityControl + 1);
            }
            if (values.Length == Protocol.PinFields)
            {
                for (int i = 0; i < Protocol.DefaultServoPins.Length; i++)
                    values[Protocol.AxisSensitivityFields + i] = Protocol.ServoPins[(int)Read(servoFields[FirstPinControl + i])];
            }
            return values;
        }

        private int ReadSensitivity(int control)
        {
            return (int)Math.Round(Read(servoFields[control]) * Protocol.SensitivityScale);
        }

        private void SaveServos()
        {
            int[] values = ReadServoSettings();
            if (values.Length == Protocol.PinFields)
            {
                int[] pins = values.Skip(Protocol.AxisSensitivityFields).ToArray();
                if (!Protocol.ValidServoPins(pins))
                {
                    SetText(servoStatus, "У каждого серво должен быть свой GPIO.", "Assign a different GPIO to each servo.");
                    return;
                }
                var conflict = pins.Intersect(activeIoPins).ToArray();
                if (conflict.Length != 0)
                {
                    SetText(servoStatus, "GPIO{0} занят UART или SBUS.", "GPIO{0} is used by UART or SBUS.", conflict[0]);
                    return;
                }
            }

            if (TrySend(Protocol.Command("SETSERVO", values), servoStatus, "Не удалось отправить настройки серв. Проверьте подключение.", "Could not send servo settings. Check the connection."))
            {
                servoSaveAt = clock.ElapsedMilliseconds;
                SetText(servoStatus, "Сохраняю настройки серв…", "Saving servo settings…");
                UpdateControls();
            }
        }

        private void CenterServos()
        {
            if (TrySend("CENTERSERVO", servoStatus, "Не удалось отправить команду. Проверьте подключение.", "Could not send the centering command. Check the connection."))
            {
                centerAt = clock.ElapsedMilliseconds;
                SetText(servoStatus, "Ожидаю подтверждения центрирования от ESP32…", "Waiting for ESP32 to confirm centering…");
                UpdateControls();
            }
        }

        private bool TrySend(string command, Label report, string russian, string english)
        {
            try
            {
                Protocol.Send(serial, command);
                return true;
            }
            catch (Exception ex)
            {
                if (!PortFailure(ex))
                    throw;
                if (report != null)
                    SetText(report, russian, english);
                return false;
            }
        }

        private void ProcessAux(string line)
        {
            if (line.StartsWith("AUX ", StringComparison.Ordinal))
            {
                int[] live = Protocol.Values(line, "AUX ", 14);
                if (live != null && live.All(value => value <= 9999))
                {
                    auxValues = live;
                    ShowLiveAux();
                }
                return;
            }
            if (line == "OK SAVED")
            {
                if (!auxSaveAt.HasValue)
                    return;
                auxSaveAt = null;
                Array.Clear(auxDirty, 0, auxDirty.Length);
                SetText(auxStatus, "Сохранено на ESP32.", "Saved to ESP32.");
                UpdateControls();
                return;
            }
            if (line == "ERR RANGE" || line == "ERR SAVE" || line == "ERR COMMAND")
            {
                if (!auxSaveAt.HasValue)
                    return;
                auxSaveAt = null;
                SetText(auxStatus, "ESP32 отклонила команду: {0}.", "ESP32 rejected the command: {0}.", line.Substring(4));
                UpdateControls();
                return;
            }

            if (auxSaveAt.HasValue)
                return;
            int[] config = Protocol.Values(line, "CFG ", 7);
            if (!Protocol.ValidAuxConfig(config))
                return;
            Apply(auxFields, auxDirty, config.Select(value => (decimal)value).ToArray());
            if (!auxLoaded)
            {
                if (auxDirty.Contains(true))
                    SetText(auxStatus, "Остались несохранённые настройки AUX.", "Unsaved AUX changes were kept.");
                else
                    SetText(auxStatus, "Настройки AUX загружены с ESP32.", "AUX settings loaded from ESP32.");
            }
            auxLoaded = true;
            UpdateControls();
        }

        private void ProcessServo(string line)
        {
            if (line == "SERVO CAPS CENTER")
            {
                centerSupported = true;
                UpdateControls();
                return;
            }
            if (line == "SERVO CENTER OK" || line == "SERVO CENTER NO_SBUS")
            {
                if (!centerAt.HasValue)
                    return;
                centerAt = null;
                if (line == "SERVO CENTER OK")
                    SetText(servoStatus, "Текущее положение головы принято за центр.", "Current head position set as center.");
                else
                    SetText(servoStatus, "Для центрирования нужен сигнал SBUS.", "Centering requires a valid SBUS signal.");
                UpdateControls();
                return;
            }

            switch (line)
            {
                case "SERVO ERR RANGE":
                    ServoError("ESP32 отклонила настройки серв. Проверьте значения.", "ESP32 rejected the servo settings. Check the values.");
                    return;
                case "SERVO ERR SAVE":
                    ServoError("ESP32 не смогла сохранить настройки серв.", "ESP32 could not store the servo settings.");
                    return;
                case "SERVO ERR CONFLICT":
                    ServoError("Один из GPIO занят UART или SBUS.", "A GPIO is assigned to UART or SBUS.");
                    return;
                case "SERVO ERR PWM":
                    ServoError("ESP32 не смогла включить ШИМ на выбранном выходе.", "ESP32 could not initialize PWM on the selected output.");
                    return;
            }

            bool saved = line.StartsWith("SERVO SAVED ", StringComparison.Ordinal);
            if (!saved && servoSaveAt.HasValue)
                return;
            int[] config = Protocol.Values(line, saved ? "SERVO SAVED " : "SERVO CFG ", 3, 4, 5, Protocol.TravelFields, Protocol.TrimFields, Protocol.AxisSensitivityFields, Protocol.PinFields);
            if (!Protocol.ValidServoConfig(config) || config.Length < servoCount)
                return;
            bool upgraded = config.Length > servoCount;
            servoCount = config.Length;
            if (saved && servoSaveAt.HasValue)
            {
                servoSaveAt = null;
                Array.Clear(servoDirty, 0, ServoControlCount(config.Length));
                SetText(servoStatus, "Настройки сервоприводов сохранены на ESP32.", "Servo settings saved to ESP32.");
            }
            else if (!servoLoaded || upgraded)
            {
                if (servoDirty.Contains(true))
                    SetText(servoStatus, "Остались несохранённые настройки сервоприводов.", "Unsaved servo changes were kept.");
                else if (servoCount < 5)
                    SetText(servoStatus, "Для чувствительности обновите прошивку ESP32.", "Update the ESP32 firmware to adjust sensitivity.");
                else if (servoCount < Protocol.AxisSensitivityFields)
                    SetText(servoStatus, "Обновите прошивку ESP32 для раздельной чувствительности и выбора GPIO.",
                        "Update ESP32 firmware for per-axis sensitivity and GPIO selection.");
                else if (servoCount < Protocol.PinFields)
                    SetText(servoStatus, "Обновите прошивку ESP32 для выбора GPIO.", "Update the ESP32 firmware for GPIO selection.");
                else
                    SetText(servoStatus, "Настройки сервоприводов загружены с ESP32.", "Servo settings loaded from ESP32.");
            }

            var values = new decimal[] { 0, 0, 0, 0, 0, 0, 20, 0, 1000, 2000, 1000, 2000, 1000, 2000, 0, 0, 0, 20, 20, 0, 0, 0 };
            int reverseMask = config.Length >= 4 ? config[3] : 0;
            for (int i = 0; i < 3; i++)
            {
                values[i] = Array.IndexOf(Protocol.ServoChannels, config[i]);
                values[i + 3] = (reverseMask >> i) & 1;
            }
            if (config.Length >= 5)
            {
                decimal pitch = (decimal)config[4] / Protocol.SensitivityScale;
                values[PitchSensitivityControl] = pitch;
                values[YawSensitivityControl] = config.Length >= Protocol.AxisSensitivityFields ? (decimal)config[15] / Protocol.SensitivityScale : pitch;
                values[YawSensitivityControl + 1] = config.Length >= Protocol.AxisSensitivityFields ? (decimal)config[16] / Protocol.SensitivityScale : pitch;
            }
            if (config.Length >= Protocol.TravelFields)
            {
                values[7] = Array.IndexOf(Protocol.AutoCenterDelays, config[5]);
                for (int i = 6; i < Math.Min(config.Length, Protocol.TrimFields); i++)
                    values[i + 2] = config[i];
            }
            for (int i = 0; i < Protocol.DefaultServoPins.Length; i++)
            {
                int pin = config.Length == Protocol.PinFields ? config[Protocol.AxisSensitivityFields + i] : Protocol.DefaultServoPins[i];
                values[FirstPinControl + i] = Array.IndexOf(Protocol.ServoPins, pin);
            }
            activeServoPins = config.Length == Protocol.PinFields ? config.Skip(Protocol.AxisSensitivityFields).ToArray() : Protocol.DefaultServoPins;
            Apply(servoFields, servoDirty, values);
            servoLoaded = true;
            UpdateControls();
        }

        private void Apply(Control[] fields, bool[] dirty, decimal[] values)
        {
            applyingSettings = true;
            try
            {
                for (int i = 0; i < fields.Length; i++)
                    if (!dirty[i])
                        Assign(fields[i], values[i]);
            }
            finally
            {
                applyingSettings = false;
            }
        }

        private void ServoError(string russian, string english)
        {
            if (!servoSaveAt.HasValue)
                return;
            servoSaveAt = null;
            SetText(servoStatus, russian, english);
            UpdateControls();
        }

        private void FindPorts()
        {
            string previous = ports.Text;
            ports.Items.Clear();
            foreach (string name in SerialPort.GetPortNames().OrderBy(PortNumber))
                ports.Items.Add(name);

            if (ports.Items.Contains(previous))
                ports.SelectedItem = previous;
            else if (ports.Items.Contains("COM6"))
                ports.SelectedItem = "COM6";
            else if (ports.Items.Count > 0)
                ports.SelectedIndex = 0;
            connect.Enabled = ports.SelectedIndex >= 0;
        }

        private static int PortNumber(string name)
        {
            int number;
            return name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name.Substring(3), out number) ? number : int.MaxValue;
        }

        private void ToggleConnection()
        {
            if (serial != null)
            {
                Disconnect();
                ShowStatus("Отключено.", "Disconnected.", StatusTone.Neutral);
                return;
            }

            string name = ports.Text;
            try
            {
                serial = Protocol.Open(name);
            }
            catch (Exception ex)
            {
                if (!PortFailure(ex))
                    throw;
                if (!SerialPort.GetPortNames().Contains(name))
                    ShowStatus("{0} не найден. Переподключите ESP32 и нажмите «Обновить».",
                        "{0} not found. Reconnect the ESP32 and click Refresh.", StatusTone.Error, name);
                else if (ex is UnauthorizedAccessException)
                    ShowStatus("{0} недоступен. Закройте другие программы, использующие этот порт.",
                        "{0} is unavailable. Close other programs using the port.", StatusTone.Error, name);
                else
                    ShowStatus("Не удалось открыть {0}: {1}", "Could not open {0}: {1}", StatusTone.Error, name, ex.Message);
                return;
            }

            lastFrame = rateSince = auxWaitSince = servoWaitSince = clock.ElapsedMilliseconds;
            lastQuery = lastFrame - 1000;
            BeginIoLoad(lastFrame);
            ports.Enabled = refresh.Enabled = false;
            SetText(connect, "Отключить", "Disconnect");
            ShowStatus("{0} подключён. Жду ответ ESP32…", "{0} open. Waiting for ESP32…", StatusTone.Neutral, name);
            SetText(auxStatus, "Загружаю настройки AUX с ESP32…", "Reading AUX settings from ESP32…");
            SetText(servoStatus, "Загружаю настройки сервоприводов с ESP32…", "Reading servo settings from ESP32…");
            serial.DataReceived += OnSerialDataReceived;
            timer.Start();
        }

        private void OnSerialDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            // Coalesce notifications while the UI catches up. Poll runs on the UI thread.
            if (Interlocked.Exchange(ref readScheduled, 1) != 0)
                return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref readScheduled, 0);
                    if (ReferenceEquals(serial, sender))
                        Poll();
                }));
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref readScheduled, 0);
            }
        }

        private void Disconnect()
        {
            timer.Stop();
            var closing = serial;
            serial = null;
            if (closing != null)
            {
                closing.DataReceived -= OnSerialDataReceived;
                try { closing.Dispose(); }
                catch (Exception ex) { if (!PortFailure(ex)) throw; }
            }

            partialLine = "";
            auxLoaded = servoLoaded = centerSupported = false;
            auxSaveAt = servoSaveAt = centerAt = null;
            servoCount = validSamples = 0;
            ResetIo();
            Array.Clear(auxValues, 0, auxValues.Length);
            SetText(liveAux, "Сигнал AUX —", "Live AUX —");
            SetText(sampleRate, "SBUS —", "SBUS —");
            if (auxDirty.Contains(true))
                SetText(auxStatus, "Черновик. Подключите ESP32 для сохранения.", "Draft changes. Connect to ESP32 to save.");
            else
                SetText(auxStatus, "Подключитесь, чтобы загрузить настройки AUX.", "Connect to load AUX settings.");
            if (servoDirty.Contains(true))
                SetText(servoStatus, "Черновик. Подключите ESP32 для сохранения.", "Draft changes. Connect to ESP32 to save.");
            else
                SetText(servoStatus, "Подключитесь, чтобы загрузить настройки сервоприводов.", "Connect to load servo settings.");
            ports.Enabled = refresh.Enabled = true;
            SetText(connect, "Подключить", "Connect");
            ClearChannels();
            UpdateControls();
        }

        private static bool PortFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException ||
                ex is ArgumentException || ex is TimeoutException;
        }

        private void Poll()
        {
            if (serial == null)
                return;
            long now = clock.ElapsedMilliseconds;
            string chunk;
            try
            {
                chunk = serial.ReadExisting();
            }
            catch (Exception ex)
            {
                if (!PortFailure(ex))
                    throw;
                Disconnect();
                ShowStatus("COM-порт отключён. Подключите ESP32 и нажмите «Обновить».",
                    "COM port disconnected. Plug in the ESP32 and click Refresh.", StatusTone.Error);
                return;
            }
            if ((!auxLoaded || (!servoLoaded && now - servoWaitSince <= 4000) || ioWaitSince.HasValue) && now - lastQuery >= 1000)
            {
                lastQuery = now;
                TrySend("GET", null, null, null);
            }

            SbusFrame latest = null;
            if (chunk.Length != 0)
            {
                string[] lines = (partialLine + chunk).Split('\n');
                partialLine = lines[lines.Length - 1];
                if (partialLine.Length > 1024)
                    partialLine = "";
                for (int i = 0; i < lines.Length - 1; i++)
                {
                    string line = lines[i].Trim();
                    if (line.StartsWith("IO ", StringComparison.Ordinal))
                    {
                        ProcessIo(line);
                        continue;
                    }
                    if (line.StartsWith("SERVO ", StringComparison.Ordinal))
                    {
                        ProcessServo(line);
                        continue;
                    }
                    if (line.StartsWith("AUX ", StringComparison.Ordinal) || line.StartsWith("CFG ", StringComparison.Ordinal) ||
                        line.StartsWith("OK ", StringComparison.Ordinal) || line.StartsWith("ERR ", StringComparison.Ordinal))
                    {
                        ProcessAux(line);
                        continue;
                    }
                    SbusFrame frame = Protocol.ParseFrame(line);
                    if (frame == null)
                        continue;
                    latest = frame;
                    if (frame.Channels != null && !frame.Lost && !frame.Failsafe)
                        validSamples++;
                }
            }

            if (latest != null)
            {
                lastFrame = now;
                ShowFrame(latest, now);
            }
            else if (now - lastFrame > 2000)
            {
                ClearChannels();
                ShowStatus("ESP32 не передаёт данные по USB. Проверьте COM-порт и нажмите RESET на плате.",
                    "No USB data from ESP32. Check the COM port and press RESET on the board.", StatusTone.Error);
            }
            view.Advance(now);

            if (now - rateSince >= 1000)
            {
                SetText(sampleRate, "SBUS {0:F1} Гц", "SBUS {0:F1} Hz", validSamples * 1000.0 / (now - rateSince));
                validSamples = 0;
                rateSince = now;
            }
            CheckTimeouts(now);
            CheckIoTimeout(now);
        }

        private void CheckTimeouts(long now)
        {
            bool update = false;
            if (now - auxSaveAt > 2000)
            {
                auxSaveAt = null;
                auxLoaded = false;
                auxWaitSince = now;
                SetText(auxStatus, "Ответа на сохранение нет. Повторно читаю настройки AUX…", "Save confirmation timed out. Reading AUX settings again…");
                update = true;
            }
            if (now - servoSaveAt > 2000)
            {
                servoSaveAt = null;
                servoLoaded = false;
                servoWaitSince = now;
                SetText(servoStatus, "Ответа на сохранение нет. Повторно читаю настройки серв…", "Save confirmation timed out. Reading servo settings again…");
                update = true;
            }
            if (now - centerAt > 2000)
            {
                centerAt = null;
                SetText(servoStatus, "ESP32 не подтвердила центрирование. Попробуйте ещё раз.", "ESP32 did not confirm centering. Try again.");
                update = true;
            }
            if (update)
                UpdateControls();
            if (!auxLoaded && now - auxWaitSince > 4000)
            {
                if (now - lastFrame < 2000)
                    SetText(auxStatus, "Данные поступают, но настройки AUX недоступны. Нажмите RESET на ESP32.",
                        "Live data is available, but AUX settings are missing. Press RESET on the ESP32.");
                else
                    SetText(auxStatus, "Нет ответа. Проверьте {0} и нажмите RESET на ESP32.",
                        "No reply. Check {0} and press RESET on the ESP32.", ports.Text);
            }
            if (!servoLoaded && now - servoWaitSince > 4000)
            {
                if (auxLoaded)
                    SetText(servoStatus, "Настройки серв недоступны. Проверьте прошивку ESP32.",
                        "Servo settings are unavailable. Check the ESP32 firmware.");
                else
                    SetText(servoStatus, "ESP32 не прислала настройки серв.", "ESP32 did not send servo settings.");
            }
        }

        private void ShowFrame(SbusFrame frame, long now)
        {
            if (frame.Channels == null)
            {
                ClearChannels();
                SetText(output, "Выход P/Y/R —    Усиление —    MSP " + MspLabel(frame.Msp), "Output P/Y/R —    Gain —    MSP " + frame.Msp);
                ShowStatus("ESP32 подключена. Нет сигнала SBUS. Проверьте приёмник и GPIO{0}.",
                    "ESP32 connected. No SBUS signal. Check the receiver and GPIO{0}.", StatusTone.Warning, activeIoPins[2]);
                return;
            }

            var raw = new int[3];
            for (int i = 0; i < 3; i++)
            {
                int value = frame.Channels[i + 13];
                bars[i].Value = value;
                numbers[i].Text = value.ToString(CultureInfo.InvariantCulture);
                raw[i] = Math.Max(-1024, Math.Min(1024, value - 992));
            }
            flags.Text = string.Format("LOST: {0}     FAILSAFE: {1}", frame.Lost ? 1 : 0, frame.Failsafe ? 1 : 0);
            if (frame.Axes == null)
                SetText(output, "Выход P/Y/R —    Усиление —    MSP --", "Output P/Y/R —    Gain —    MSP --");
            else
                SetText(output, "Выход P/Y/R {0} / {1} / {2}    Усиление {3}%    MSP {4}    Центр {5}",
                    "Output P/Y/R {0} / {1} / {2}    Gain {3}%    MSP {6}    Center {7}",
                    frame.Axes[0], frame.Axes[1], frame.Axes[2], frame.Gain,
                    MspLabel(frame.Msp), frame.Centered ? "задан" : "по умолчанию",
                    frame.Msp, frame.Centered ? "set" : "default");

            if (frame.Lost || frame.Failsafe)
                view.SetPoses(null, null, now);
            else
                view.SetPoses(raw, frame.Axes, now);

            if (frame.Failsafe)
                ShowStatus("SBUS в режиме FAILSAFE", "SBUS failsafe active", StatusTone.Error);
            else if (frame.Lost)
                ShowStatus("SBUS сообщил о потере кадра", "SBUS reported a lost frame", StatusTone.Warning);
            else
                ShowStatus("Сигнал SBUS поступает · {0}", "SBUS signal active · {0}", StatusTone.Active, ports.Text);
        }

        private void ClearChannels()
        {
            for (int i = 0; i < 3; i++)
            {
                bars[i].Value = 0;
                numbers[i].Text = "--";
            }
            flags.Text = "LOST: --     FAILSAFE: --";
            SetText(output, "Выход P/Y/R —    Усиление —    MSP --", "Output P/Y/R —    Gain —    MSP --");
            view.SetPoses(null, null, clock.ElapsedMilliseconds);
        }

        private static string MspLabel(string value)
        {
            return value == "NO AUX" ? "нет AUX" : value;
        }

        private void ShowStatus(string russian, string english, StatusTone tone, params object[] arguments)
        {
            SetText(status, russian, english, arguments);
            if (statusTone != tone)
            {
                statusTone = tone;
                PaintStatus();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (serial != null)
                    Disconnect();
                timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
