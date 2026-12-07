using Microsoft.Win32;
using System;

namespace Game_Clipping
{
    // "Start with Windows": a value in the current user's Run key, no admin rights needed.
    // It launches the exe with --tray, so it starts hidden in the notification area.
    public static class StartupHelper
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "GameClipping";

        public static bool IsEnabled
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --tray");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
