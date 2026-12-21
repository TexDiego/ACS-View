using System.Diagnostics;

namespace ACS_View.Infrastructure.Services;

internal static class MemoryDiagnostics
{
    [Conditional("DEBUG")]
    public static void Capture(string stage)
    {
        var heap = GC.GetGCMemoryInfo();
        var platform = "";
#if WINDOWS
        using var process = Process.GetCurrentProcess();
        platform = $" workingSet={process.WorkingSet64} private={process.PrivateMemorySize64}";
#endif
        Debug.WriteLine($"[memory] {stage} managedEstimate={GC.GetTotalMemory(false)} " +
            $"heapAtLastGc={heap.HeapSizeBytes} fragmentedAtLastGc={heap.FragmentedBytes} " +
            $"allocatedSinceStart={GC.GetTotalAllocatedBytes()} collections=" +
            $"{GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}{platform}");
    }
}
