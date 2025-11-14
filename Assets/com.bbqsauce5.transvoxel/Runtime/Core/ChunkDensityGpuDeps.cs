using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Tracks which chunk density buffers have finished their GPU readback so CPU jobs can consume them.
/// </summary>
public static class ChunkDensityGpuDeps
{
    private static readonly HashSet<int3> _readyChunks = new(4096);
    //private static readonly HashSet<int3> _pendingChunks = new(4096); // only for debug

    /// <summary>Marks a chunk as pending so downstream stages wait for the new GPU results.</summary>
    public static void MarkPending(int3 chunkPosition)
    {
        _readyChunks.Remove(chunkPosition);
        //_pendingChunks.Add(chunkPosition);
    }

    /// <summary>Marks a chunk as ready to be consumed on the CPU.</summary>
    public static void MarkReady(int3 chunkPosition)
    {
        _readyChunks.Add(chunkPosition);
        //_pendingChunks.Remove(chunkPosition);
    }

    /// <summary>Returns true when the chunk has valid density data on the CPU.</summary>
    public static bool IsReady(int3 chunkPosition)
    {
        return _readyChunks.Contains(chunkPosition);
    }

    /// <summary>Clears the ready flag (e.g., when a chunk is unloaded or recycled).</summary>
    public static void Clear(int3 chunkPosition)
    {
        _readyChunks.Remove(chunkPosition);
        //_pendingChunks.Remove(chunkPosition);
    }

    /// <summary>Clears every entry (e.g., world reset).</summary>
    public static void ClearAll()
    {
        _readyChunks.Clear();
        //_pendingChunks.Clear();
    }

    //public static void Log()
    //{
    //    Debug.Log($"Ready chunks = {_readyChunks.Count} | Pending = {_pendingChunks.Count}");
    //}
}
