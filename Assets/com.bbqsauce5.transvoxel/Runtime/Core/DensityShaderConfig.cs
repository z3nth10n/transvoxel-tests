using System;
using Unity.Mathematics;
using UnityEngine;

[Serializable]
public class DensityShaderConfig
{
    public ComputeShader Shader;

    // Filtro por coordenada Y en mundo
    public bool LimitByWorldY = false;
    public int MinWorldY = int.MinValue;
    public int MaxWorldY = int.MaxValue;

    // En el futuro puedes ampliar con X/Z, biomas, etc.

    public bool PassesFilter(int3 chunkPos, WorldSettings ws)
    {
        if (!LimitByWorldY)
            return true;

        // Convertimos la coordenada de chunk a Y de mundo
        // asumiendo: origenChunk = chunkPos * ChunkSize
        var worldY = chunkPos.y * ws.ChunkSize;

        return worldY >= MinWorldY && worldY < MaxWorldY;
    }
}