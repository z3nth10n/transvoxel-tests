using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

public struct DensityTaskDataGpu
{
    public int3 ChunkPosition;

    // CPU-side density buffer (size = (ChunkSize+3)^3)
    public NativeArray<float> DensityData;

    // GPU work state
    public int Size;
    public int Count;
    public float Step;
    public float3 Origin;

    public ComputeBuffer DensityBuffer;
    public UnityEngine.Rendering.AsyncGPUReadbackRequest Readback;
    public bool IsInFlight;

    public void Dispose()
    {
        if (DensityBuffer != null)
        {
            DensityBuffer.Dispose();
            DensityBuffer = null;
        }

        IsInFlight = false;
    }
}

public class DensityTaskGpu : ITask
{
    private readonly WorldSettings _worldSettings;
    private readonly WorldState _worldState;
    private readonly GeneratorSettings _generatorSettings;
    private readonly List<DensityTaskDataGpu> _densityTasks;

    // StepProgress handle
    //private StepProgress.RunHandle _run;
    //private int _scheduledChunks;

    private readonly DensityShaderConfig _config;

    private const string KernelName = "CSMain";
    private ComputeShader _cachedShader;
    private int _kernelIndex = -1;
    private int3 _kernelThreadGroupSize = new int3(8, 8, 8);

    //private int notPassedFilter;

    public DensityTaskGpu(
        WorldSettings settings,
        WorldState worldState,
        GeneratorSettings generatorSettings)
        : this(settings, worldState, generatorSettings, settings.PlainsDensityCfg)
    {
    }

    public DensityTaskGpu(
        WorldSettings settings, 
        WorldState worldState, 
        GeneratorSettings generatorSettings,
        DensityShaderConfig config)
    {
        _worldSettings = settings;
        _worldState = worldState;
        _generatorSettings = generatorSettings;
        _densityTasks = new List<DensityTaskDataGpu>();

        _config = config;
    }

    /// <summary>
    /// Ensures pending GPU readbacks finish and densities are copied into DensityTaskDataGpu.
    /// </summary>
    public void End()
    {
        var forcedCompletions = 0;

        foreach (var task in _densityTasks)
        {
            if (!task.IsInFlight)
                continue;

            // Wait for GPU to finish
            task.Readback.WaitForCompletion();

            // Copy densities to CPU buffer if no error
            if (!task.Readback.hasError)
            {
                var src = task.Readback.GetData<float>();
                NativeArray<float>.Copy(src, task.DensityData);
            }

            // Release GPU resources
            task.Dispose();

            forcedCompletions++;
        }

        //if (forcedCompletions > 0)
        //    StepProgress.Increment(_run, forcedCompletions);

        //StepProgress.Complete(_run);

        //ProfilingTask.SaveEndpoint(TaskType.DensityGpu, _scheduledChunks);
    }

    /// <summary>
    /// Polls GPU readbacks and finalizes tasks whose density data is ready.
    /// </summary>
    public void Execute()
    {
        var completedThisFrame = 0;

        for (var i = _densityTasks.Count - 1; i >= 0; i--)
        {
            var task = _densityTasks[i];

            if (!task.IsInFlight)
                continue;

            // Still waiting for GPU
            if (!task.Readback.done)
                continue;

            // Remove first to keep the list consistent
            _densityTasks.RemoveAt(i);

            if (!task.Readback.hasError)
            {
                // Copy GPU data to CPU NativeArray
                var src = task.Readback.GetData<float>();
                NativeArray<float>.Copy(src, task.DensityData);

                //DensityTaskDebug.LogDensityStats(task.ChunkPosition, task.DensityData, task.Size);
            }
            else
            {
                Debug.LogError($"DensityTaskGpu GPU readback error at chunk {task.ChunkPosition}.");
            }

            // Release GPU resources
            task.Dispose();

            // Store in world state
            FinishTask(task);
            completedThisFrame++;
        }

        //if (completedThisFrame > 0)
        //    StepProgress.Increment(_run, completedThisFrame);

        //if (_densityTasks.Count == 0)
        //    StepProgress.Complete(_run);

        //Debug.Log($"UpdateTask: Not passed filter = {notPassedFilter}");
        //Debug.Log($"UpdateTask: Isosurface count = {DensityTaskDebug.isosurfaceCount}");
    }

    public bool IsDone() => _densityTasks.Count <= 0;

    /// <summary>
    /// Stores the finished density buffer in the world state.
    /// </summary>
    private void FinishTask(DensityTaskDataGpu task)
    {
        _worldState.DensityData.StoreDataUnchecked(task.ChunkPosition, task.DensityData);
        ChunkDensityGpuDeps.MarkReady(task.ChunkPosition);
        // Debug.Log($"DensityTaskGpu: chunk {task.ChunkPosition} densities ready (size={task.Size}); Uniformity can proceed.");
    }

    /// <summary>
    /// Attempts to create and schedule the GPU work for a chunk.
    /// </summary>
    private bool TryStartTask(in ChunkUpdate update, ComputeShader cs, int kernel, int3 threadGroup)
    {
        if (update.UpdateType != ChunkUpdateType.Create)
            return false;

        if (_config != null && !_config.PassesFilter(update.ChunkPosition, _worldSettings))
        {
            //++notPassedFilter;
            return false;
        }

        // Ensure downstream consumers wait until this GPU pass completes.
        ChunkDensityGpuDeps.MarkPending(update.ChunkPosition);

        // Configure sizes
        var size = _worldSettings.ChunkSize + 3;
        var count = size * size * size;

        var task = new DensityTaskDataGpu
        {
            ChunkPosition = update.ChunkPosition,
            Size = size,
            Count = count,
            Step = GetVoxelStep(_worldSettings, update.LOD),
        };

        task.Origin = GetChunkDensityOriginWorld(update.ChunkPosition, _worldSettings, update.LOD, task.Step);

        // Allocate CPU density buffer
        task.DensityData = new NativeArray<float>(
            count,
            Allocator.Persistent,
            NativeArrayOptions.UninitializedMemory
        );

        // Allocate GPU buffer
        task.DensityBuffer = new ComputeBuffer(task.Count, sizeof(float));

        cs.SetBuffer(kernel, "_Densities", task.DensityBuffer);
        cs.SetInt("_Size", task.Size);
        cs.SetFloats("_Origin", task.Origin.x, task.Origin.y, task.Origin.z);
        cs.SetFloat("_Step", task.Step);

        // Configure noise / generator uniforms directly from GeneratorSettings
        //ConfigureNoiseUniforms(cs, kernel, _generatorSettings);
        ConfigureAllNoise(cs, kernel, _generatorSettings);

        // Thread group sizes (tune as needed)
        var gx = Mathf.CeilToInt(task.Size / (float)threadGroup.x);
        var gy = Mathf.CeilToInt(task.Size / (float)threadGroup.y);
        var gz = Mathf.CeilToInt(task.Size / (float)threadGroup.z);

        // Dispatch compute shader
        cs.Dispatch(kernel, Mathf.Max(1, gx), Mathf.Max(1, gy), Mathf.Max(1, gz));

        // Async GPU readback
        task.Readback = UnityEngine.Rendering.AsyncGPUReadback.Request(task.DensityBuffer);
        task.IsInFlight = true;

        _densityTasks.Add(task);
        return true;
    }

    /// <summary>
    /// Starts one GPU density pass for all chunk updates.
    /// </summary>
    public void Start()
    {
        var chunkUpdates = _worldState.ChunkData.ChunkUpdates;
        var updatesCount = chunkUpdates.Length;

        //_scheduledChunks = 0;
        //_run = StepProgress.CreateRun(nameof(DensityTaskGpu), updatesCount, $"{nameof(DensityTaskGpu)} Pass");

        if (updatesCount <= 0)
        {
            //StepProgress.SetTotal(_run, 0);
            //StepProgress.Complete(_run);
            return;
        }

        if (!TryPrepareShader(out var shader, out var kernel, out var threadGroup))
        {
            //StepProgress.SetTotal(_run, 0);
            //StepProgress.Complete(_run);
            return;
        }

        // Debug.Log($"DensityTaskGpu: starting pass with {updatesCount} chunk updates.");
        for (var i = updatesCount - 1; i >= 0; i--)
        {
            var chunkUpdate = chunkUpdates[i];
            if (TryStartTask(in chunkUpdate, shader, kernel, threadGroup))
            {}    
            //_scheduledChunks++;
        }

        //StepProgress.SetTotal(_run, _scheduledChunks);

        //if (_scheduledChunks == 0)
        //    StepProgress.Complete(_run);
    }

    private bool TryPrepareShader(out ComputeShader shader, out int kernel, out int3 threadGroupSize)
    {
        shader = null;
        kernel = -1;
        threadGroupSize = default;

        var cfgShader = _config?.Shader;
        if (cfgShader == null)
        {
            Debug.LogError("DensityTaskGpu: ComputeShader is null in DensityShaderConfig.");
            return false;
        }

        if (_cachedShader != cfgShader || _kernelIndex < 0)
        {
            if (!cfgShader.HasKernel(KernelName))
            {
                Debug.LogError($"DensityTaskGpu: The shader '{cfgShader.name}' does not contain a kernel named '{KernelName}'.");
                _kernelIndex = -1;
                _cachedShader = cfgShader;
                return false;
            }

            try
            {
                _kernelIndex = cfgShader.FindKernel(KernelName);
            }
            catch (System.ArgumentException ex)
            {
                Debug.LogError($"DensityTaskGpu: Cannot find kernel '{KernelName}' in shader '{cfgShader.name}'. {ex.Message}");
                _kernelIndex = -1;
                _cachedShader = cfgShader;
                return false;
            }

            try
            {
                cfgShader.GetKernelThreadGroupSizes(_kernelIndex, out var tx, out var ty, out var tz);
                _kernelThreadGroupSize = new int3(
                    Mathf.Max(1, (int)tx),
                    Mathf.Max(1, (int)ty),
                    Mathf.Max(1, (int)tz));
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"DensityTaskGpu: Unable to query thread group sizes from '{cfgShader.name}', defaulting to 8x8x8. {ex.Message}");
                _kernelThreadGroupSize = new int3(8, 8, 8);
            }

            _cachedShader = cfgShader;
        }

        shader = _cachedShader;
        kernel = _kernelIndex;
        threadGroupSize = _kernelThreadGroupSize;
        return true;
    }

    // ---- Helpers ----

    private static float GetVoxelStep(WorldSettings ws, int lod)
    {
        // Match CPU density sampling: one voxel at LOD0 spans 1 unit, each LOD doubles it.
        _ = ws;
        return 1 << lod;
    }

    private static float3 GetChunkDensityOriginWorld(
        int3 chunkPos,
        WorldSettings ws,
        int lod,
        float step)
    {
        // CPU path samples from chunkMin - step (one-voxel border). Mirror that here.
        var chunkSize = ws.ChunkSize;
        var chunkExtents = (chunkSize >> 1) << lod; // half chunk span at this LOD

        var chunkMin = (float3)(chunkPos - chunkExtents);
        return chunkMin - new float3(step);
    }

    private static void ConfigureAllNoise(ComputeShader cs, int kernel, GeneratorSettings gs)
    {
        // Heightmap 2D
        ConfigureNoiseUniforms(cs, kernel, "_HM_", gs.HeightmapNoise);

        // Density 3D
        ConfigureNoiseUniforms(cs, kernel, "_N3D_", gs.DensityNoise);

        cs.SetFloat("_HeightmapStrength", gs.HeightmapStrength);
        cs.SetFloat("_Noise3DStrength", gs.DensityStrength);
    }

    /// <summary>
    /// Maps GeneratorSettings into ComputeShader uniforms.
    /// Adapt the field names to match your real settings/shader variables.
    /// </summary>
    private static void ConfigureNoiseUniforms(ComputeShader cs, int kernel, string prefix, FastNoiseLiteInstance i)
    {
        // Generic
        cs.SetInt(prefix + "Seed", i.seed);
        cs.SetFloat(prefix + "Frequency", i.frequency);
        cs.SetInt(prefix + "NoiseType", (int)i.noiseType);
        cs.SetInt(prefix + "RotationType3D", (int)i.rotationType3D);

        // Fractal
        cs.SetInt(prefix + "FractalType", (int)i.fractalType);
        cs.SetInt(prefix + "Octaves", i.octaves);
        cs.SetFloat(prefix + "Lacunarity", i.lacunarity);
        cs.SetFloat(prefix + "Gain", i.gain);
        cs.SetFloat(prefix + "WeightedStrength", i.weightedStrength);
        cs.SetFloat(prefix + "PingPongStrength", i.pingPongStrength);

        // Cellular
        cs.SetInt(prefix + "CellularDistanceFunction", (int)i.cellularDistanceFunction);
        cs.SetInt(prefix + "CellularReturnType", (int)i.cellularReturnType);
        cs.SetFloat(prefix + "CellularJitterModifier", i.cellularJitterModifier);

        // Domain warp
        cs.SetInt(prefix + "DomainWarpType", (int)i.domainWarpType);
        cs.SetFloat(prefix + "DomainWarpAmp", i.domainWarpAmp);
    }
}
