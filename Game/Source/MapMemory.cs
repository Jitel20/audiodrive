using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AudioDrive {
    sealed class MapMemoryException : Exception {
        internal MapMemoryException(Exception inner=null) : base(GameLanguage.Text(
            "Для выбранных карт недостаточно памяти. Закройте другие программы или включите меньше регионов. Готовые карты можно использовать повторно.",
            "There isn't enough memory for the selected maps. Close other programs or enable fewer regions. Maps already prepared can be reused."),inner) {}
    }

    // All budgets count private committed bytes, not address space reserved by
    // the CLR or file-backed views. Never raise a limit if the page file grows.
    internal static class MapMemory {
        internal const long MiB=1024*1024;
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryInfo {
            internal uint Size,Load;
            internal ulong Physical,Available,PageFile,FreePageFile,Virtual,FreeVirtual,Extended;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);
        static MemoryInfo Status() {
            var info=new MemoryInfo {Size=(uint)Marshal.SizeOf<MemoryInfo>()};
            if(!GlobalMemoryStatusEx(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return info;
        }
        internal static long Budget(long physical,long available,long freeCommit,long game) {
            long reserve=Math.Max(512*MiB,physical/10);
            long extra=Math.Max(0,Math.Min(available,freeCommit)-reserve);
            return Math.Min(physical/8*3,game+extra);
        }
        internal static long PrivateBytes() {
            using var self=Process.GetCurrentProcess();
            return self.PrivateMemorySize64;
        }
        internal static long Ceiling() {
            var info=Status();
            return Budget((long)info.Physical,(long)info.Available,(long)info.FreePageFile,PrivateBytes());
        }
        internal static long WorkerLimit;
        internal static ulong AvailableMiB() {
            var info=Status();
            long free=(long)Math.Min(info.Available,info.FreePageFile);
            if(WorkerLimit>0) free=Math.Min(free,WorkerLimit-PrivateBytes());
            return (ulong)Math.Max(0,free)>>20;
        }

        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, Windows x64.
        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits {
            internal long ProcessTime,JobTime;
            internal uint Flags;
            internal nuint MinWorkingSet,MaxWorkingSet;
            internal uint MaxProcesses;
            internal nuint Affinity;
            internal uint Priority,Scheduling;
            internal ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
            internal nuint ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
        }
        [DllImport("kernel32.dll",EntryPoint="CreateJobObjectW",SetLastError=true)]
        static extern SafeFileHandle CreateJobObject(IntPtr attributes,IntPtr name);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref JobLimits limits,int length);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
        internal static SafeFileHandle CreateJob(long limit) {
            const uint limitProcessMemory=0x100,killOnClose=0x2000;
            var job=CreateJobObject(IntPtr.Zero,IntPtr.Zero);
            var limits=new JobLimits {Flags=limitProcessMemory|killOnClose,ProcessMemory=(nuint)limit};
            if(job.IsInvalid || !SetInformationJobObject(job,9,ref limits,Marshal.SizeOf<JobLimits>())) {
                var error=new Win32Exception(Marshal.GetLastWin32Error());
                job.Dispose();
                throw error;
            }
            return job;
        }
        internal static void Attach(SafeFileHandle job,Process process) {
            if(!AssignProcessToJobObject(job,process.SafeHandle)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
