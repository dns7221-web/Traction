using UnityEditor;
using UnityEngine;

// Paints the terrain from its own shape instead of by hand: grass on the flat play area, dirt on
// gentle rises, gravel as scree at the mountain base, rock on the cliffs. Because it derives
// everything from height and slope, re-running TractionTerrainGenerator and then this keeps the two
// in sync — hand-painted splatmaps would have to be redone every time the heightmap changes.
public static class TractionTerrainPainter
{
    private const string LayerFolder = "Assets/Project/Terrain";
    // Order matters: these indices are what the weight calculation writes into.
    private static readonly string[] LayerNames = { "Grass", "Dirt", "Gravel", "Rock" };
    private const int Grass = 0;
    private const int Dirt = 1;
    private const int Gravel = 2;
    private const int Rock = 3;

    // Slope thresholds in degrees. Rock starts below the 43.5 degree average of the border mountains
    // so the blocking ring reads as cliff all the way down, not just at the peaks.
    private const float DirtSlopeStart = 8f;
    private const float DirtSlopeFull = 22f;
    private const float RockSlopeStart = 26f;
    private const float RockSlopeFull = 42f;

    // Normalized height (0-1 of the terrain's max height). The play area is flat, so anything with
    // real elevation is already mountain.
    private const float GravelHeightStart = 0.02f;
    private const float GravelHeightFull = 0.07f;
    private const float RockHeightStart = 0.10f;
    private const float RockHeightFull = 0.28f;

    // Breaks up the boundaries so transitions follow terrain rather than perfect contour lines.
    private const float JitterFrequency = 26f;
    private const float SlopeJitter = 5f;

    [MenuItem("Tools/Traction/Paint Terrain By Slope")]
    public static void PaintTerrain()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Traction] No active Terrain found in the scene.");
            return;
        }

        TerrainLayer[] layers = LoadLayers();
        if (layers == null)
        {
            return;
        }

        TerrainData data = terrain.terrainData;
        Undo.RegisterCompleteObjectUndo(data, "Paint Terrain By Slope");
        data.terrainLayers = layers;

        int res = data.alphamapResolution;
        float[,,] weights = new float[res, res, layers.Length];
        float maxHeight = data.size.y;

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                // Alphamap is indexed [z, x], and GetSteepness takes normalized (x, z).
                float u = x / (float)(res - 1);
                float v = y / (float)(res - 1);

                float slope = data.GetSteepness(u, v);
                float height = maxHeight > 0f ? data.GetInterpolatedHeight(u, v) / maxHeight : 0f;
                float jitter = (Mathf.PerlinNoise(u * JitterFrequency, v * JitterFrequency) - 0.5f) * 2f * SlopeJitter;
                slope += jitter;

                // Rock wins wherever it applies, so compute it first and give the softer layers
                // whatever weight is left. Otherwise cliffs come out muddy.
                float rock = Mathf.Max(
                    Smooth(slope, RockSlopeStart, RockSlopeFull),
                    Smooth(height, RockHeightStart, RockHeightFull) * 0.9f);
                float remaining = 1f - rock;

                float gravel = Smooth(height, GravelHeightStart, GravelHeightFull) * remaining * 0.55f;
                remaining -= gravel;

                float dirt = Smooth(slope, DirtSlopeStart, DirtSlopeFull) * remaining;
                float grass = remaining - dirt;

                weights[y, x, Grass] = grass;
                weights[y, x, Dirt] = dirt;
                weights[y, x, Gravel] = gravel;
                weights[y, x, Rock] = rock;

                Normalize(weights, y, x, layers.Length);
            }
        }

        data.SetAlphamaps(0, 0, weights);
        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();
        Debug.Log($"[Traction] 터레인 페인팅 완료: {res}x{res} 알파맵, 레이어 {layers.Length}개.");
    }

    private static TerrainLayer[] LoadLayers()
    {
        TerrainLayer[] layers = new TerrainLayer[LayerNames.Length];
        for (int i = 0; i < LayerNames.Length; i++)
        {
            string path = $"{LayerFolder}/TL_{LayerNames[i]}.terrainlayer";
            layers[i] = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            if (layers[i] == null)
            {
                Debug.LogError($"[Traction] 레이어가 없다: {path}. 먼저 Tools > Traction > Build Terrain Layers를 실행할 것.");
                return null;
            }
        }
        return layers;
    }

    private static float Smooth(float value, float start, float full)
    {
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, full, value));
    }

    // Terrain requires the per-pixel weights to sum to 1; anything else darkens or blows out the blend.
    private static void Normalize(float[,,] weights, int y, int x, int layerCount)
    {
        float sum = 0f;
        for (int i = 0; i < layerCount; i++)
        {
            weights[y, x, i] = Mathf.Max(0f, weights[y, x, i]);
            sum += weights[y, x, i];
        }

        if (sum <= 0.0001f)
        {
            weights[y, x, Grass] = 1f;
            return;
        }

        for (int i = 0; i < layerCount; i++)
        {
            weights[y, x, i] /= sum;
        }
    }
}
