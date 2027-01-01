using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AstroHybrid.App.Services
{
    internal enum GameInstanceState
    {
        Running,
        // Told to end (Task Manager, taskkill, its own exit), but Windows has not finished: a thread is still inside
        // a driver call, for example. Its memory stays committed and it cannot be ended a second time.
        Closing,
        Exited
    }

    // A process running an executable of this installation (#567, #629). Matched by folder, not by name: another
    // installation's game is not ours, and the names change (-Fixed1080p, -Fixed4K; replacing a running variant
    // renames its image to "x.exe~RF1234.TMP"). The open handle keeps Windows from reusing the process ID.
    internal sealed class GameInstance : IDisposable
    {
        private const uint StillActive = 259;
        private IntPtr _handle;
        private readonly bool _canWait;

        public int Id { get; }
        public int ParentId { get; }
        public DateTime StartedUtc { get; }
        public string Executable { get; }

        private GameInstance(int id, IntPtr handle, bool canWait, string imagePath)
        {
            Id = id;
            _handle = handle;
            _canWait = canWait;
            Executable = DisplayName(imagePath);
            ParentId = Query(handle, out var info) ? info.InheritedFromUniqueProcessId.ToInt32() : 0;
            StartedUtc = GetProcessTimes(handle, out long created, out _, out _, out _)
                ? DateTime.FromFileTimeUtc(created) : DateTime.MinValue;
        }

        // "process 3444, started 14:05:12": enough to find it in Task Manager.
        public override string ToString() => $"{Executable}, process {Id}, started {StartedUtc.ToLocalTime():HH:mm:ss}";

        // Process.HasExited is not used: it answers true as soon as an exit code is set, while the process is
        // still closing.
        public GameInstanceState State
        {
            get
            {
                bool gone = _canWait
                    ? WaitForSingleObject(_handle, 0) == 0
                    : GetProcessTimes(_handle, out _, out long exited, out _, out _) && exited != 0;
                if (gone) return GameInstanceState.Exited;
                bool deleting = Query(_handle, out var info) && (info.Flags & IsProcessDeleting) != 0;
                return deleting || (GetExitCodeProcess(_handle, out uint code) && code != StillActive)
                    ? GameInstanceState.Closing : GameInstanceState.Running;
            }
        }

        public int ExitCode => GetExitCodeProcess(_handle, out uint code) ? unchecked((int)code) : -1;

        public bool WaitForExit(TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (State != GameInstanceState.Exited)
            {
                if (clock.Elapsed >= timeout) return false;
                Thread.Sleep(50);
            }
            return true;
        }

        // Asks Windows to end the process. Returns null, or why Windows refused.
        public string? RequestExit()
        {
            if (State != GameInstanceState.Running) return null;
            var handle = OpenProcess(ProcessTerminate, false, Id);
            if (handle == IntPtr.Zero) return new Win32Exception(Marshal.GetLastWin32Error()).Message;
            try
            {
                if (TerminateProcess(handle, 1)) return null;
                int error = Marshal.GetLastWin32Error();
                return State != GameInstanceState.Running ? null : new Win32Exception(error).Message;
            }
            finally { CloseHandle(handle); }
        }

        public void Dispose()
        {
            var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }

        // The processes that run from this folder and have not finished exiting. The caller disposes them.
        public static List<GameInstance> Find(string runHybridPath)
        {
            var found = new List<GameInstance>();
            // Device paths (\Device\HarddiskVolume3\...): the same for a folder behind a junction or a mapped letter,
            // and Windows answers them several times faster for every process on the PC.
            var gameFolder = DevicePath(runHybridPath);
            if (gameFolder == null) return found;

            var ids = new int[1024];
            int bytes;
            while (true)
            {
                if (!EnumProcesses(ids, ids.Length * sizeof(int), out bytes)) return found;
                if (bytes < ids.Length * sizeof(int)) break;
                ids = new int[ids.Length * 2];
            }
            foreach (int id in ids.Take(bytes / sizeof(int)).Where(id => id != 0))
            {
                bool canWait = true;
                var handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, false, id);
                if (handle == IntPtr.Zero)
                {
                    canWait = false;
                    handle = OpenProcess(ProcessQueryLimitedInformation, false, id);
                }
                if (handle == IntPtr.Zero) continue;
                var image = ImagePath(handle);
                var folder = image == null ? null : image.Substring(0, Math.Max(image.LastIndexOf('\\'), 0));
                if (!string.Equals(folder, gameFolder, StringComparison.OrdinalIgnoreCase) && !IsShortNameOf(folder, gameFolder))
                {
                    CloseHandle(handle);
                    continue;
                }
                var instance = new GameInstance(id, handle, canWait, image!);
                if (instance.State == GameInstanceState.Exited) instance.Dispose();
                else found.Add(instance);
            }
            return found;
        }

        // Names the programs that have a file open, "cmd (process 123)", through the Restart Manager; empty when
        // Windows does not say.
        public static string DescribeFileUsers(string path)
        {
            if (RmStartSession(out uint session, 0, new StringBuilder(64)) != 0) return "";
            try
            {
                if (RmRegisterResources(session, 1, new[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return "";
                uint count = 8, reasons = 0;
                var users = new RmProcessInfo[count];
                if (RmGetList(session, out _, ref count, users, ref reasons) != 0) return "";
                return string.Join(", ", users.Take((int)count).Select(user =>
                {
                    string name = user.AppName;
                    try { using var process = Process.GetProcessById(user.ProcessId); name = process.ProcessName; }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { }
                    return $"{name} (process {user.ProcessId})";
                }));
            }
            finally { RmEndSession(session); }
        }

        internal static string DisplayName(string imagePath)
        {
            var name = Path.GetFileName(imagePath);
            int end = name.IndexOf(".exe~", StringComparison.OrdinalIgnoreCase);
            return end < 0 ? name : name.Substring(0, end + 4);
        }

        private static string? ImagePath(IntPtr process)
        {
            const uint devicePath = 1;
            const int insufficientBuffer = 122;
            foreach (int capacity in new[] { 512, 32768 })
            {
                var path = new StringBuilder(capacity);
                int length = capacity;
                if (QueryFullProcessImageNameW(process, devicePath, path, ref length)) return path.ToString();
                if (Marshal.GetLastWin32Error() != insufficientBuffer) break;
            }
            return null;
        }

        // A game started through a short path (C:\Users\GAMING~1\...) keeps those names in its image path, while the
        // folder's own path has the long ones. Only paths with a "~" are opened, so the other processes cost nothing.
        private static bool IsShortNameOf(string? folder, string gameFolder) =>
            folder != null && folder.IndexOf('~') >= 0 &&
            string.Equals(DevicePath(@"\\?\GLOBALROOT" + folder), gameFolder, StringComparison.OrdinalIgnoreCase);

        private static string? DevicePath(string folder)
        {
            const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000, volumeNameNt = 2;
            var handle = CreateFileW(folder, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
            if (handle == new IntPtr(-1)) return null;
            try
            {
                var path = new StringBuilder(32768);
                uint length = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, volumeNameNt);
                return length == 0 || length >= path.Capacity ? null : path.ToString().TrimEnd('\\');
            }
            finally { CloseHandle(handle); }
        }

        private static bool Query(IntPtr process, out ProcessExtendedBasicInformation info)
        {
            int size = Marshal.SizeOf<ProcessExtendedBasicInformation>();
            info = new ProcessExtendedBasicInformation { Size = new UIntPtr((uint)size) };
            return NtQueryInformationProcess(process, 0, ref info, size, out _) == 0;
        }

        private const uint ProcessTerminate = 0x0001, ProcessQueryLimitedInformation = 0x1000, Synchronize = 0x100000;
        private const uint IsProcessDeleting = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessExtendedBasicInformation
        {
            public UIntPtr Size;
            public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public int ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus, SessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int length);
        [DllImport("psapi.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumProcesses([Out] int[] ids, int size, out int bytes);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr file, StringBuilder path, uint length, uint flags);
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessExtendedBasicInformation info, int size, out int returned);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint session, uint fileCount, string[] files, uint processCount, IntPtr processes, uint serviceCount, IntPtr services);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[] users, ref uint reasons);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint session);
    }

    // Why a start or the end of a session is not what it seems, in words for the player.
    internal sealed class GameInstanceException : InvalidOperationException
    {
        // The game is running and can be ended from the launcher.
        public bool CanEnd { get; }

        private GameInstanceException(string message, bool canEnd = false) : base(message) => CanEnd = canEnd;

        internal static GameInstanceException Running(GameInstance game) => new GameInstanceException(
            $"Astro Bot is already running from this folder ({game}).", canEnd: true);

        internal static GameInstanceException EndRefused(GameInstance game, string reason) => new GameInstanceException(
            $"Windows did not let AstroHybrid end Astro Bot ({game}): {reason}");

        internal static GameInstanceException NotClosed(GameInstance game, TimeSpan waited) => new GameInstanceException(
            $"Astro Bot was told to close, but Windows has not finished closing it after {waited.TotalSeconds:0} seconds ({game}).\n\n" +
            "This happens when a driver, often the graphics driver, does not let go of the game. Until it does, the game keeps " +
            "its memory and cannot start again, and ending it in Task Manager has no effect.\n\n" +
            "Wait a moment and press Play again. If it does not clear, restart Windows (Restart, not Shut down). " +
            "When reporting it, attach the logs from 'Export Support Logs' on the Installation page.");

        internal static GameInstanceException LogsInUse(string users) => new GameInstanceException(
            users.Length == 0
                ? "Astro Bot was not started: its log files in the Logs folder could not be opened for writing.\n\n" +
                  "Close any program that has them open, then press Play again."
                : $"Astro Bot was not started: another program is using its log files in the Logs folder ({users}).\n\n" +
                  "No game of this installation is running. Close that program, then press Play again.");
    }
}
