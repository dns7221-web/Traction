using UnityEditor;
using UnityEngine;

public static class TractionTerrainGenerator
{
    // How far from the center (0 = center, 1 = edge) the flat play area extends before mountains start ramping up.
    // 추가 생성: public으로 연 이유는 TractionTrackBuilder가 "트랙이 산맥에 묻히는지"를 이 값으로 판정하기 때문이다.
    // 같은 숫자를 양쪽에 적어두면 한쪽만 고쳤을 때 경고가 조용히 틀린 값으로 나온다.
    // 수정: 0.62 → 0.70. Grand Circuit(5.8km)를 담으려고 플레이 구역을 넓혔다(중심에서 620m → 700m).
    // 산맥 링은 700~1000m로 여전히 300m 폭이라 경계를 막는 역할은 그대로다.
    public const float MountainStartRatio = 0.70f;
    // Normalized peak height of the border mountains, relative to the Terrain's "Terrain Height" setting.
    private const float MountainHeight = 0.6f;
    // Fractal noise settings (layers multiple frequencies for a natural, non-repeating silhouette).
    private const float BaseFrequency = 4f;   // how many large bumps span the whole map
    private const int Octaves = 5;            // how many noise layers get stacked
    private const float Lacunarity = 2.1f;    // frequency multiplier per octave (higher = finer detail added faster)
    private const float Persistence = 0.5f;   // amplitude multiplier per octave (higher = rougher)
    // 0 = smooth rolling fbm noise, 1 = sharp ridged peaks. Blended between the two.
    private const float RidgeSharpness = 0.65f;
    // How much the mountain start line itself wobbles, so the boundary isn't a perfect square outline.
    private const float BoundaryNoiseAmount = 0.08f;

    [MenuItem("Tools/Traction/트랙·지형/Generate Border Mountains", false, 70)]
    public static void GenerateBorderMountains()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Traction] No active Terrain found in the scene.");
            return;
        }

        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        float[,] heights = data.GetHeights(0, 0, res, res);

        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                float u = x / (float)(res - 1);
                float v = y / (float)(res - 1);
                float nx = u * 2f - 1f; // -1..1 across the terrain
                float ny = v * 2f - 1f;

                // Square falloff so the mountain ring hugs the actual (square) terrain border.
                float dist = Mathf.Max(Mathf.Abs(nx), Mathf.Abs(ny));

                // Wobble the start line itself so the flat-area/mountain boundary is irregular, not a clean square.
                float boundaryJitter = (FractalNoise(u * 3f + 50f, v * 3f + 50f, 3, 2f, 0.5f) - 0.5f) * BoundaryNoiseAmount;
                float mask = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(MountainStartRatio + boundaryJitter, 1f, dist));

                float fbm = FractalNoise(u * BaseFrequency, v * BaseFrequency, Octaves, Lacunarity, Persistence);
                float ridge = RidgeNoise(u * BaseFrequency, v * BaseFrequency, Octaves, Lacunarity, Persistence);
                float terrainNoise = Mathf.Lerp(fbm, ridge, RidgeSharpness);

                float mountainHeight = mask * MountainHeight * terrainNoise;

                // Max() so this only ever adds mountains at the border — it won't flatten
                // any sculpting already done further in toward the play area.
                heights[y, x] = Mathf.Max(heights[y, x], mountainHeight);
            }
        }

        data.SetHeights(0, 0, heights);
        Debug.Log($"[Traction] Border mountains generated (start ratio {MountainStartRatio}, peak {MountainHeight * data.size.y:0}m).");
    }

    [MenuItem("Tools/Traction/트랙·지형/Clear Terrain Heights", false, 71)]
    public static void ClearHeights()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Traction] No active Terrain found in the scene.");
            return;
        }

        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        float[,] heights = new float[res, res];
        data.SetHeights(0, 0, heights);
        Debug.Log("[Traction] Terrain flattened to zero.");
    }

    // Sum of several Perlin octaves at increasing frequency/decreasing amplitude — smooth, natural rolling shape.
    private static float FractalNoise(float x, float y, int octaves, float lacunarity, float persistence)
    {
        float total = 0f;
        float frequency = 1f;
        float amplitude = 1f;
        float maxValue = 0f;
        for (int i = 0; i < octaves; i++)
        {
            total += Mathf.PerlinNoise(x * frequency, y * frequency) * amplitude;
            maxValue += amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }
        return total / maxValue;
    }

    // Same octave stack, but each layer is folded into a ridge (inverted abs) — produces sharp mountain-ridge silhouettes.
    private static float RidgeNoise(float x, float y, int octaves, float lacunarity, float persistence)
    {
        float total = 0f;
        float frequency = 1f;
        float amplitude = 1f;
        float maxValue = 0f;
        for (int i = 0; i < octaves; i++)
        {
            float n = 1f - Mathf.Abs(Mathf.PerlinNoise(x * frequency, y * frequency) * 2f - 1f);
            n *= n;
            total += n * amplitude;
            maxValue += amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }
        return total / maxValue;
    }
}
