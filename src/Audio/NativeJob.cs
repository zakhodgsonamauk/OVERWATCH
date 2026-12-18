using System;
using System.Runtime.InteropServices;

namespace Overwatch.Audio
{
    /// <summary>Windows Job Object that kills every process in it when its handle closes (including when the owning
    /// process crashes). Used so the voice helper can never outlive the game.</summary>
    internal sealed class NativeJob : IDisposable
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private IntPtr _handle;

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimit
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimit
        {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Null when the job cannot be made (non-Windows, or refused); the caller carries on without it.</summary>
        internal static NativeJob TryCreate()
        {
            try
            {
                IntPtr handle = CreateJobObject(IntPtr.Zero, null);
                if (handle == IntPtr.Zero) return null;
                var info = new ExtendedLimit();
                info.Basic.LimitFlags = KillOnJobClose;
                int size = Marshal.SizeOf(typeof(ExtendedLimit));
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, buffer, false);
                    if (!SetInformationJobObject(handle, ExtendedLimitInformation, buffer, (uint)size))
                    {
                        CloseHandle(handle);
                        return null;
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
                return new NativeJob { _handle = handle };
            }
            catch { return null; }
        }

        internal bool Assign(IntPtr processHandle)
        {
            try { return _handle != IntPtr.Zero && AssignProcessToJobObject(_handle, processHandle); }
            catch { return false; }
        }

        public void Dispose()
        {
            IntPtr handle = _handle;
            _handle = IntPtr.Zero;
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }
    }
}
