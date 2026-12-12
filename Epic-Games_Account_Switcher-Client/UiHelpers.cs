using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_Client
{
    [MarkupExtensionReturnType(typeof(string))]
    public class TExtension : MarkupExtension
    {
        public TExtension() { }
        public TExtension(string text) { Text = text; }

        [ConstructorArgument("text")]
        public string Text { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text ?? "");
    }

    internal static class UserErrors
    {
        public static string DescribeFileError(Exception ex)
        {
            if (ex is AccountService.BackupPasswordInvalidException) return L.T("The password is not correct for this backup. Passwords are case-sensitive.");
            if (ex is FileNotFoundException) return L.T("The backup file could not be found. It may have been moved or deleted.");
            if (ex is InvalidDataException) return L.T("This file is not a valid Epic Switcher backup, or it is damaged.");
            if (ex is UnauthorizedAccessException) return L.T("Windows denied access to the file or folder. Choose a folder you can write to, such as Documents or Downloads.");
            if (ex is IOException) return L.T("The file could not be read or written. Make sure it isn't open in another program and that the drive has free space.");
            return L.T("Something unexpected went wrong.");
        }
    }

    internal static class ClipboardHelper
    {
        private static DispatcherTimer _clearTimer;

        public static bool CopySensitive(string text, int clearAfterSeconds = 30)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, text);
                data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(BitConverter.GetBytes(1)));
                data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
                data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
                Clipboard.SetDataObject(data, false);
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("Could not copy to the clipboard: " + ex.Message);
                return false;
            }

            if (_clearTimer != null) _clearTimer.Stop();
            _clearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(5, clearAfterSeconds)) };
            _clearTimer.Tick += (s, e) =>
            {
                ((DispatcherTimer)s).Stop();
                try { if (Clipboard.ContainsText() && Clipboard.GetText() == text) Clipboard.Clear(); } catch { }
            };
            _clearTimer.Start();
            return true;
        }

        public static bool CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (Exception ex) { Globals.WriteToLog("Could not copy to the clipboard: " + ex.Message); return false; }
        }
    }
}
