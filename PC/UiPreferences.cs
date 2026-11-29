using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace SbusMonitor
{
    internal static class UiPreferences
    {
        private const string Path = @"Software\SbusMonitor";

        public static bool Read(string name)
        {
            try
            {
                using (var settings = Registry.CurrentUser.OpenSubKey(Path))
                    return settings != null && Equals(settings.GetValue(name), 1);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }

        public static void Write(string name, bool value)
        {
            try
            {
                using (var settings = Registry.CurrentUser.CreateSubKey(Path))
                    if (settings != null)
                        settings.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }
    }
}

