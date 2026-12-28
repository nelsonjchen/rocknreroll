using System;
using System.Runtime.InteropServices;

namespace KatamariReroll.Host;

// Opt-in diagnostics only. This clock excludes time waiting or descheduled;
// its readings do not alter thread priority, QoS, focus or power policy.
internal static class ThreadCpuClock
{
    static bool available=OperatingSystem.IsMacOS();
    internal static ulong Nanoseconds()
    {
        if(!available) return 0;
        try
        {
            ulong value=clock_gettime_nsec_np(16);
            if(value==0) available=false;
            return value;
        }
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { available=false; return 0; }
    }
    internal static bool Valid(ulong begin,ulong end) => available && begin>0 && end>=begin;
    internal static double Milliseconds(ulong begin,ulong end) => Valid(begin,end)?(end-begin)/1e6:0;
    // CLOCK_THREAD_CPUTIME_ID = 16 in the macOS SDK's _time.h.
    [DllImport("libSystem.B.dylib", ExactSpelling=true)]
    static extern ulong clock_gettime_nsec_np(int clockId);
}
