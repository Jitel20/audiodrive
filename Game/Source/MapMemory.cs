using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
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

        // The worker has its own process and receives the parent's choice in
        // its request. A zero limit means an unrestricted worker, not the UI.
        static long? workerLimit;
        internal static bool IsWorker => workerLimit.HasValue;
        internal static void ConfigureWorker(long limit) {
            if(limit<0) throw new ArgumentOutOfRangeException(nameof(limit));
            workerLimit=limit;
            Enabled=limit!=0;
        }

        // Cache registration must never keep a closed map alive. Changing the
        // policy in a paused drive trims existing buffers without reopening maps.
        static readonly ConditionalWeakTable<object,Action> caches=new();
        static volatile bool enabled=true;
        internal static bool Enabled {
            get => enabled;
            set {
                if(enabled==value) return;
                enabled=value;
                if(!value) return;
                foreach(var cache in caches) lock(cache.Key) cache.Value();
            }
        }
        internal static void Track(object sync,Action trim) {
            if(!IsWorker) caches.Add(sync,trim);
        }
        internal static void CollectBeforeLoad() {
            if(Enabled && GC.GetTotalMemory(false)>128*MiB)
                GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
        }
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
        // Keep the OS job cap and the physical/commit headroom unchanged. Native
        // overhead does not grow linearly with a country's road graph. Reserving
        // a quarter of a large job for it can force full GCs with GiBs unused.
        internal static long ManagedHeapLimit(long limit) =>
            limit-Math.Min(limit/4,Math.Max(1024*MiB,limit/16));
        internal static long PrivateBytes() {
            using var self=Process.GetCurrentProcess();
            return self.PrivateMemorySize64;
        }
        internal static long Ceiling() {
            var info=Status();
            return Budget((long)info.Physical,(long)info.Available,(long)info.FreePageFile,PrivateBytes());
        }
        internal static ulong AvailableMiB() {
            // The largest representable byte budget also selects the high-memory
            // paths for parallel indexing and compression. CPU caps still apply.
            if(!Enabled) return (ulong)long.MaxValue/MiB;
            var info=Status();
            long free=(long)Math.Min(info.Available,info.FreePageFile);
            if(workerLimit is >0) free=Math.Min(free,workerLimit.Value-PrivateBytes());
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
            if(limit<0) throw new ArgumentOutOfRangeException(nameof(limit));
            var job=CreateJobObject(IntPtr.Zero,IntPtr.Zero);
            // Keep cleanup on parent exit even when no memory cap is requested.
            var limits=new JobLimits {Flags=killOnClose,ProcessMemory=(nuint)limit};
            if(limit>0) limits.Flags|=limitProcessMemory;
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
