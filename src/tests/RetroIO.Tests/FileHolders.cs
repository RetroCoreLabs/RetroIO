//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RetroIO.Tests
{
    /// <summary>
    /// Names the processes that hold a file open, through the Windows Restart Manager, so a test that
    /// finds a file busy can say WHO holds it. Windows only; elsewhere it says it cannot tell.
    /// </summary>
    internal static class FileHolders
    {
        private const int CchRmMaxAppName = 255;
        private const int CchRmMaxSvcName = 63;

        [StructLayout(LayoutKind.Sequential)]
        private struct RmUniqueProcess
        {
            public int ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
            public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
            public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint pSessionHandle);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications, IntPtr rgApplications, uint nServices, IntPtr rgsServiceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RmProcessInfo[]? rgAffectedApps, ref uint lpdwRebootReasons);

        /// <summary>
        /// Tells whether this test process is one of the processes the Restart Manager lists as
        /// holding <paramref name="path"/> open. False when it cannot tell (not Windows).
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// True when this process holds the file.
        /// </returns>
        public static bool HeldByThisProcess(string path)
        {
            RmProcessInfo[]? infos = List(path, out uint count);
            if (infos == null)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (infos[i].Process.ProcessId == Environment.ProcessId)
                {
                    return true;
                }
            }

            return false;
        }

        // The holders of the file, or null when they cannot be listed or there are none.
        private static RmProcessInfo[]? List(string path, out uint count)
        {
            count = 0;
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            StringBuilder key = new StringBuilder(64);
            if (RmStartSession(out uint session, 0, key) != 0)
            {
                return null;
            }

            try
            {
                if (RmRegisterResources(session, 1, new string[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0)
                {
                    return null;
                }

                uint needed;
                uint reasons = 0;
                if (RmGetList(session, out needed, ref count, null, ref reasons) == 0 || needed == 0)
                {
                    count = 0;
                    return null;
                }

                RmProcessInfo[] infos = new RmProcessInfo[needed];
                count = needed;
                if (RmGetList(session, out needed, ref count, infos, ref reasons) != 0)
                {
                    count = 0;
                    return null;
                }

                return infos;
            }
            finally
            {
                RmEndSession(session);
            }
        }

        /// <summary>
        /// Describes every process holding <paramref name="path"/> open, as "name (pid N)", or says why
        /// it cannot tell.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The holders, or a reason.
        /// </returns>
        public static string Describe(string path)
        {
            if (!OperatingSystem.IsWindows())
            {
                return "holders not known (not Windows)";
            }

            StringBuilder key = new StringBuilder(64);
            if (RmStartSession(out uint session, 0, key) != 0)
            {
                return "holders not known (Restart Manager did not start)";
            }

            try
            {
                if (RmRegisterResources(session, 1, new string[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0)
                {
                    return "holders not known (file not registered)";
                }

                uint needed;
                uint count = 0;
                uint reasons = 0;
                int result = RmGetList(session, out needed, ref count, null, ref reasons);
                if (result == 0)
                {
                    return "no process holds it now";
                }

                RmProcessInfo[] infos = new RmProcessInfo[needed];
                count = needed;
                result = RmGetList(session, out needed, ref count, infos, ref reasons);
                if (result != 0)
                {
                    return "holders not known (RmGetList " + result + ")";
                }

                StringBuilder text = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0)
                    {
                        text.Append(", ");
                    }

                    text.Append(infos[i].AppName).Append(" (pid ").Append(infos[i].Process.ProcessId).Append(')');
                }

                return "held by " + text.ToString() + "; this test process is pid " + Environment.ProcessId;
            }
            finally
            {
                RmEndSession(session);
            }
        }
    }
}
