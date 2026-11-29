using System;
using System.Globalization;
using System.IO.Ports;
using System.Linq;

namespace SbusMonitor
{
    internal sealed class SbusFrame
    {
        public int[] Channels;
        public bool Lost;
        public bool Failsafe;
        public int[] Axes;
        public int Gain;
        public string Msp = "--";
        public bool Centered;
    }

    internal static class Protocol
    {
        public const int SensitivityScale = 5;
        public const int TravelFields = 12;
        public const int TrimFields = 15;
        public const int AxisSensitivityFields = 17;
        public const int PinFields = 20;
        public static readonly int[] ServoChannels = { 0, 14, 15, 16 };
        public static readonly int[] ServoPins = { 0, 1, 3, 5, 6, 7, 10 };
        public static readonly int[] DefaultServoPins = { 5, 6, 7 };
        public static readonly int[] IoPins = { 0, 1, 3, 4, 5, 6, 7, 10, 20, 21 };
        public static readonly int[] DefaultIoPins = { 20, 21, 4 };
        public static readonly int[] AutoCenterDelays = { 0, 1, 2, 3, 4, 5, 10, 20, 30, 60 };

        public static SerialPort Open(string name)
        {
            var port = new SerialPort(name, 115200) { DtrEnable = true, WriteTimeout = 200 };
            try
            {
                port.Open();
                return port;
            }
            catch
            {
                port.Dispose();
                throw;
            }
        }

        public static void Send(SerialPort port, string command)
        {
            port.Write("\n" + command + "\n");
        }

        public static string Command(string name, int[] settings)
        {
            return name + " " + string.Join(" ", settings.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }

        public static int[] Values(string line, string prefix, params int[] lengths)
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            string[] fields = line.Substring(prefix.Length).Split(' ');
            if (!lengths.Contains(fields.Length))
                return null;

            var values = new int[fields.Length];
            for (int i = 0; i < values.Length; i++)
                if (!int.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                    return null;
            return values;
        }

        public static bool ValidAuxConfig(int[] values)
        {
            return values != null && values[0] <= 14 && values[3] <= 14 &&
                new[] { values[1], values[2], values[4], values[5], values[6] }.All(value => value >= 800 && value <= 2200);
        }

        public static bool ValidServoConfig(int[] values)
        {
            if (values == null || values.Take(3).Any(value => !ServoChannels.Contains(value)))
                return false;
            if (values.Length >= 4 && values[3] > 7)
                return false;
            if (values.Length >= 5 && !ValidSensitivity(values[4]))
                return false;
            if (values.Length >= TravelFields)
            {
                if (!AutoCenterDelays.Contains(values[5]))
                    return false;
                for (int i = 6; i < TravelFields; i += 2)
                    if (values[i] < 500 || values[i] > 1499 || values[i + 1] < 1501 || values[i + 1] > 2500)
                        return false;
            }
            if (values.Length >= TrimFields && values.Skip(TravelFields).Take(TrimFields - TravelFields).Any(value => value > 14))
                return false;
            if (values.Length >= AxisSensitivityFields && (!ValidSensitivity(values[15]) || !ValidSensitivity(values[16])))
                return false;
            return values.Length < PinFields || ValidServoPins(values.Skip(AxisSensitivityFields).ToArray());
        }

        private static bool ValidSensitivity(int value)
        {
            return value >= 25 && value <= 1000;
        }

        public static bool ValidServoPins(int[] pins)
        {
            return pins.Length == DefaultServoPins.Length && pins.Distinct().Count() == pins.Length && pins.All(ServoPins.Contains);
        }

        public static bool ValidIoPins(int[] pins)
        {
            return pins != null && pins.Length == DefaultIoPins.Length &&
                pins.Distinct().Count() == pins.Length && pins.All(IoPins.Contains);
        }

        public static SbusFrame ParseFrame(string line)
        {
            if (line == "NO SBUS" || line == "NO SBUS MSP=1" || line == "NO SBUS MSP=0")
                return new SbusFrame { Msp = line == "NO SBUS MSP=1" ? "OK" : line == "NO SBUS MSP=0" ? "NO AUX" : "--" };
            if (!line.StartsWith("CH1=", StringComparison.Ordinal))
                return null;

            string[] fields = line.Split(' ');
            if (fields.Length != 20 && fields.Length != 26)
                return null;

            var frame = new SbusFrame { Channels = new int[18] };
            for (int i = 0; i < frame.Channels.Length; i++)
                if (!IntegerField(fields[i], "CH" + (i + 1) + "=", 0, i < 16 ? 2047 : 1, out frame.Channels[i]))
                    return null;

            int lost, failsafe;
            if (!IntegerField(fields[18], "LOST=", 0, 1, out lost) ||
                !IntegerField(fields[19], "FAILSAFE=", 0, 1, out failsafe))
                return null;
            frame.Lost = lost == 1;
            frame.Failsafe = failsafe == 1;
            if (fields.Length == 20)
                return frame;

            int msp, centered;
            frame.Axes = new int[3];
            if (!IntegerField(fields[20], "PITCH=", -9999, 9999, out frame.Axes[0]) ||
                !IntegerField(fields[21], "YAW=", -9999, 9999, out frame.Axes[1]) ||
                !IntegerField(fields[22], "ROLL=", -9999, 9999, out frame.Axes[2]) ||
                !IntegerField(fields[23], "GAIN=", 0, 999, out frame.Gain) ||
                !IntegerField(fields[24], "MSP=", 0, 1, out msp) ||
                !IntegerField(fields[25], "CENTER=", 0, 1, out centered))
                return null;

            frame.Msp = msp == 1 ? "OK" : "NO AUX";
            frame.Centered = centered == 1;
            return frame;
        }

        private static bool IntegerField(string field, string prefix, int min, int max, out int value)
        {
            value = 0;
            return field.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(field.Substring(prefix.Length), min < 0 ? NumberStyles.AllowLeadingSign : NumberStyles.None,
                    CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }
    }
}
