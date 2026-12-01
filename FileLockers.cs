using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShopManager
{
    /// <summary>
    /// من يمسك ملفاً الآن؟ عبر Restart Manager في ويندوز (الأداة نفسها التي يستعملها المثبّت ليقول "أغلق البرنامج X").
    /// للتشخيص فقط: أي فشل يعيد قائمة فارغة.
    /// </summary>
    public static class FileLockers
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint pSessionHandle);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications, RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[] rgsServiceNames);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);

        public static List<string> Who(string path)
        {
            var res = new List<string>();
            uint h;
            try
            {
                if (RmStartSession(out h, 0, Guid.NewGuid().ToString()) != 0) return res;
            }
            catch { return res; }
            try
            {
                if (RmRegisterResources(h, 1, new[] { path }, 0, null, 0, null) != 0) return res;
                uint needed, count = 0, reasons = 0;
                int rc = RmGetList(h, out needed, ref count, null, ref reasons);
                if (rc != 234 /* ERROR_MORE_DATA */ || needed == 0) return res;
                var info = new RM_PROCESS_INFO[needed];
                count = needed;
                if (RmGetList(h, out needed, ref count, info, ref reasons) != 0) return res;
                int self = Process.GetCurrentProcess().Id;
                for (int i = 0; i < count; i++)
                {
                    int pid = info[i].Process.dwProcessId;
                    string name = info[i].strAppName;
                    try { name = Process.GetProcessById(pid).ProcessName + (string.IsNullOrEmpty(name) ? "" : " (" + name + ")"); } catch { }
                    res.Add((pid == self ? "برنامج المحل نفسه" : name) + " [PID " + pid + "]");
                }
            }
            catch { }
            finally { try { RmEndSession(h); } catch { } }
            return res;
        }
    }
}
