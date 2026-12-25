using System.Runtime;
using Windows.Win32;

namespace Notch.App.Interop;

/// <summary>Gives back memory we only needed at startup, once the app is idle.</summary>
/// <remarks>
/// We measured this (Release, x64, Intel Arc): the working set is ~155 MB after startup, with ~55 MB of it private.
/// Most of that is pages touched once while starting: the GPU driver's shader compiler, JIT, XAML parsing. After a trim
/// the process idles at ~5 MB and settles around ~35 MB after a few morphs, so it really doesn't need those pages. The
/// OS would trim them under memory pressure anyway, we just do it up front.
/// </remarks>
internal static class MemoryTrim
{
    public static void TrimNow()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        // (SIZE_T)-1 for both limits = take as many pages as possible out of the working set.
        PInvoke.SetProcessWorkingSetSize(PInvoke.GetCurrentProcess(), nuint.MaxValue, nuint.MaxValue);
    }
}
