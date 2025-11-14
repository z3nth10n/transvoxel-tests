using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Unity.Jobs;
using Unity.Mathematics;

public enum ScheduleResult { Deferred, Scheduled }

/// <summary>
/// Per-chunk dependency tail for the Density resource.
/// Any job that READS or WRITES the density buffer for a given chunk
/// must schedule with dependsOn = GetTail(chunk), and must SetTail(chunk, handle) afterwards.
/// This makes a single linear pipeline per chunk: Density -> Uniformity -> Mesher -> ...
/// If a task tries to schedule before the writer exists, it should defer (TryGetTail == false).
/// </summary>
public static class ChunkDensityDeps
{
    /// <summary>Performs the new operation.</summary>
    /// <param name="4096">The 4096.</param>
    /// <returns>The result of the new operation.</returns>
    private static readonly Dictionary<int3, JobHandle> _tail = new(4096);

    /// <summary>True if we already have a tail for this chunk (i.e., some job has been scheduled before).</summary>
    public static bool TryGetTail(int3 chunk, out JobHandle tail) => _tail.TryGetValue(chunk, out tail);

    /// <summary>Returns current tail or default if none.</summary>
    public static JobHandle GetTailOrDefault(int3 chunk)
        => _tail.TryGetValue(chunk, out var h) ? h : default;

    /// <summary>Sets the new tail after scheduling a job for this chunk.</summary>
    public static void SetTail(int3 chunk, JobHandle newTail) => _tail[chunk] = newTail;

    /// <summary>Combine the given handle with the tail (useful for multi-dep situations).</summary>
    public static JobHandle CombineWithTail(int3 chunk, JobHandle other)
        => JobHandle.CombineDependencies(GetTailOrDefault(chunk), other);

    /// <summary>Clear when a chunk is unloaded (avoid unbounded growth).</summary>
    public static void Clear(int3 chunk) => _tail.Remove(chunk);

    /// <summary>Optional: clear all tails (eg. world reset).</summary>
    public static void ClearAll() => _tail.Clear();

    //public static ScheduleResult TrySchedule(in ChunkUpdate chunkUpdate,
    //    in WorldSettings worldSettings,
    //    in GeneratorSettings generatorSettings,
    //    [NotNull] Func<JobHandle> jobScheduleCallback,
    //    out JobHandle handle)
    ////where TJob : struct, IJobFor
    //{
    //    if (jobScheduleCallback == null) 
    //        throw new ArgumentNullException(nameof(jobScheduleCallback));

    //    //var size = worldSettings.ChunkSize + 3;
    //    //var length = size * size * size;
    //    //var batch = size * size;

    //    // 1) requires an existing prior writer (density). If it is missing, defer.
    //    if (!TryGetTail(chunkUpdate.ChunkPosition, out var dependsOn))
    //    {
    //        handle = default;
    //        return ScheduleResult.Deferred;
    //    }

    //    // 2) schedule (writes the same buffer)
    //    //var job = new UniformityJob { DensityData = na /* etc... */ };
    //    handle = jobScheduleCallback(); // job.Schedule(length, batch, dependsOn);

    //    // 3) update the tail (also a writer, because it modifies the buffer)
    //    SetTail(chunkUpdate.ChunkPosition, handle);

    //    return ScheduleResult.Scheduled;
    //}
}
