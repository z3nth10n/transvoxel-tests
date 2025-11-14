using System.Collections.Generic;
using Unity.Jobs;
using UnityEngine;

public struct UniformityTaskGpuData
{
    /// <summary>Holds the chunk update.</summary>
    public ChunkUpdate ChunkUpdate;
    /// <summary>Holds the uniform state job.</summary>
    public UniformityJob UniformStateJob;
    /// <summary>Holds the handle.</summary>
    public JobHandle Handle;
}

public class UniformityTaskGpu : ITask
{
    /// <summary>Holds the world state.</summary>
    private readonly WorldState _worldState;
    /// <summary>Holds the chunk uniform state tasks.</summary>
    private readonly List<UniformityTaskGpuData> _chunkUniformStateTasks;

    //private StepProgress.RunHandle _run;
    //private int _chunkUpdatesAtStart;
    //private int _totalCreateCandidates;
    //private int _scheduledChunks;
    //private int _skippedMissingDensity;
    //private int _uniformChunks;

    /// <summary>Performs the uniformity task operation.</summary>
    /// <param name="worldState">The world state.</param>
    public UniformityTaskGpu(WorldState worldState)
    {
        _worldState = worldState;
        _chunkUniformStateTasks = new List<UniformityTaskGpuData>();
    }

    /// <summary>Performs the end operation.</summary>
    public void End()
    {
        var forcedCompletions = 0;

        foreach (var task in _chunkUniformStateTasks)
        {
            task.Handle.Complete();
            forcedCompletions++;
        }

        //if (forcedCompletions > 0)
        //    StepProgress.Increment(_run, forcedCompletions);

        //StepProgress.Complete(_run);

        //Debug.Log(
        //    "UniformityTaskGpu Summary: " +
        //    $"chunkUpdates={_chunkUpdatesAtStart}, " +
        //    $"createCandidates={_totalCreateCandidates}, " +
        //    $"scheduled={_scheduledChunks}, " +
        //    $"skippedNoDensity={_skippedMissingDensity}, " +
        //    $"uniformDiscarded={_uniformChunks}");
        //Debug.Log(
        //    $"UniformityTaskGpu: {_uniformChunks} of {_scheduledChunks} scheduled chunks discarded after uniformity check.");

        //ProfilingTask.SaveEndpoint(TaskType.UniformityGpu, _scheduledChunks);
    }

    /// <summary>Performs the execute operation.</summary>
    public void Execute()
    {
        var completedThisFrame = 0; // ✅ aggregate steps

        for (var i = _chunkUniformStateTasks.Count - 1; i >= 0; i--)
        {
            var task = _chunkUniformStateTasks[i];

            if (task.Handle.IsCompleted)
            {
                _chunkUniformStateTasks.RemoveAt(i);
                FinishTask(task);

                completedThisFrame++; // ✅ count step; don't call Increment here
            }
        }

        //// ✅ Update progress once per frame to feed a meaningful dt to EMA
        //if (completedThisFrame > 0)
        //    StepProgress.Increment(_run, completedThisFrame);

        //// If this pass is fully done, close the run (guarantees 100%)
        //if (_chunkUniformStateTasks.Count == 0)
        //    StepProgress.Complete(_run);
    }

    /// <summary>Performs the is done operation.</summary>
    /// <returns>The result of the is done operation.</returns>
    public bool IsDone()
    {
        return _chunkUniformStateTasks.Count <= 0;
    }

    /// <summary>Performs the finish task operation.</summary>
    /// <param name="task">The task.</param>
    private void FinishTask(in UniformityTaskGpuData task)
    {
        task.Handle.Complete();
        var uniformState = _worldState.ChunkData.ChunkUniformState;
        var index = task.UniformStateJob.Index;
        if (uniformState[index])
        {
            var densityDataStorage = _worldState.DensityData;
            _worldState.Pools.DensityDataPool.Add(
                densityDataStorage.GetDataUnchecked(task.ChunkUpdate.ChunkPosition));
            densityDataStorage.RemoveData(task.ChunkUpdate.ChunkPosition);
            ChunkDensityDeps.Clear(task.ChunkUpdate.ChunkPosition);
            ChunkDensityGpuDeps.Clear(task.ChunkUpdate.ChunkPosition);
            //_uniformChunks++;
            //Debug.Log(
            //    $"UniformityTaskGpu: chunk {task.ChunkUpdate.ChunkPosition} uniform; density recycled.");
        }
        //else
        //{
        //    Debug.Log(
        //        $"UniformityTaskGpu: chunk {task.ChunkUpdate.ChunkPosition} not uniform; kept for mesh.");
        //}
    }

    /// <summary>Performs the start operation.</summary>
    public void Start()
    {
        var chunkUpdates = _worldState.ChunkData.ChunkUpdates;
        var chunkUpdatesNum = chunkUpdates.Length;
        var chunkUniformState = _worldState.ChunkData.ChunkUniformState;
        chunkUniformState.ResizeUninitialized(chunkUpdatesNum);

        //_chunkUpdatesAtStart = chunkUpdatesNum;

        //_totalCreateCandidates = 0;
        //_scheduledChunks = 0;
        //_skippedMissingDensity = 0;
        //_uniformChunks = 0;

        for (var i = 0; i < chunkUpdatesNum; i++)
        {
            chunkUniformState[i] = false;
        }

        //_run = StepProgress.CreateRun(nameof(UniformityTaskGpu), chunkUpdatesNum, $"{nameof(UniformityTaskGpu)} Pass");

        for (var i = 0; i < chunkUpdatesNum; i++)
        {
            var chunkUpdate = chunkUpdates[i];
            if (chunkUpdate.UpdateType == ChunkUpdateType.Create)
            {
                //_totalCreateCandidates++;

                var chunkPosition = chunkUpdate.ChunkPosition;
                if (!ChunkDensityGpuDeps.IsReady(chunkPosition))
                {
                    //_skippedMissingDensity++;
                    // this is because it didn't passed the filter from DensityShaderConfig
                    //Debug.LogWarning(
                    //    $"UniformityTaskGpu: chunk {chunkPosition} skipped (density not ready yet, index {i}).");
                    continue;
                }

                var task = new UniformityTaskGpuData
                {
                    ChunkUpdate = chunkUpdates[i]
                };

                var dependsOn = ChunkDensityDeps.GetTailOrDefault(chunkPosition);
                task.UniformStateJob = UniformityJobFactory.Create(_worldState, chunkPosition, i);
                task.Handle = task.UniformStateJob.Schedule(dependsOn);

                _chunkUniformStateTasks.Add(task);
                //_scheduledChunks++;
                // Debug.Log(
                //     $"UniformityTaskGpu: scheduling chunk {chunkPosition} for uniformity check (index {i}).");
            }
        }

        //StepProgress.SetTotal(_run, _scheduledChunks);

        //if (_scheduledChunks == 0)
        //    StepProgress.Complete(_run);
    }
}
