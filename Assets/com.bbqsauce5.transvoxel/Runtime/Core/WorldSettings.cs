using UnityEngine;

[System.Serializable]
public class WorldSettings
{
    public ChunkActor ChunkActor;
    public Transform Target;
    public int WorldSize;
    public int ChunkSize;

    [Header("Computer Shaders")]
    [Tooltip("Plains density compute shader.")]
    public DensityShaderConfig PlainsDensityCfg;

    [Tooltip("Overworld density compute shader.")]
    public DensityShaderConfig OverworldDensityCfg;
}
