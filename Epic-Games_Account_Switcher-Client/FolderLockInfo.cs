using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Epic_Games_Account_Switcher_Client
{
    internal static class FolderLockInfo
    {
        private const int CchRmSessionKey = 32;
        private const int ErrorMoreData = 234;
        private const int MaxFilesToRegister = 4000;

        [StructLayout(LayoutKind.Sequential)]
        private struct RmUniqueProcess
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, System.Text.StringBuilder strSessionKey);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint pSessionHandle);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications, RmUniqueProcess[] rgApplications, uint nServices, string[] rgsServiceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RmProcessInfo[] rgAffectedApps, ref uint lpdwRebootReasons);

        public static IReadOnlyList<string> FindHolders(string folder)
        {
            var result = new List<string>();
            string[] files;
            try
            {
                if (!Directory.Exists(folder)) return result;
                files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Take(MaxFilesToRegister).ToArray();
            }
            catch { return result; }
            if (files.Length == 0) return result;

            uint handle;
            var key = new System.Text.StringBuilder(CchRmSessionKey + 1);
            try { if (RmStartSession(out handle, 0, key) != 0) return result; }
            catch { return result; }
            try
            {
                if (RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null) != 0) return result;
                uint needed, count = 0, reasons = 0;
                int rc = RmGetList(handle, out needed, ref count, null, ref reasons);
                if (rc != ErrorMoreData || needed == 0) return result;
                var infos = new RmProcessInfo[needed];
                count = needed;
                if (RmGetList(handle, out needed, ref count, infos, ref reasons) != 0) return result;
                for (int i = 0; i < count; i++)
                {
                    var name = string.IsNullOrWhiteSpace(infos[i].strAppName) ? "process" : infos[i].strAppName.Trim();
                    if (!string.IsNullOrWhiteSpace(infos[i].strServiceShortName)) name += " [service " + infos[i].strServiceShortName.Trim() + "]";
                    result.Add(name + " (" + infos[i].Process.dwProcessId + ")");
                }
            }
            catch { }
            finally { try { RmEndSession(handle); } catch { } }
            return result.Distinct().ToList();
        }
    }
}
