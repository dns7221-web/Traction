using UnityEditor;
using UnityEngine;

// Paints the terrain from its own shape instead of by hand: grass on the flat play area, dirt on
// gentle rises, gravel as scree at the mountain base, rock on the cliffs. Because it derives
// everything from height and slope, re-running TractionTerrainGenerator and then this keeps the two
// in sync — hand-painted splatmaps would have to be redone every time the heightmap changes.
//
// 추가 생성: 여기에 트랙이 붙었다. 노면과 갓길은 경사가 아니라 중심선까지의 거리에서 나온다.
// 높이·경사는 "지형이 어떻게 생겼나"를 말해주지만 트랙은 지형이 아니라 설계이기 때문에,
// 같은 폴리라인을 지형 카빙과 스플랫이 함께 읽는 구조를 유지한다.
public static class TractionTerrainPainter
{
    private const string LayerFolder = "Assets/Project/Terrain";
    // Order matters: these indices are what the weight calculation writes into.
    private static readonly string[] LayerNames = { "Grass", "Dirt", "Gravel", "Rock", "Asphalt" };
    private const int Grass = 0;
    private const int Dirt = 1;
    private const int Gravel = 2;
    private const int Rock = 3;
    private const int Asphalt = 4; // 추가 생성

    // Slope thresholds in degrees. Rock starts below the 43.5 degree average of the border mountains
    // so the blocking ring reads as cliff all the way down, not just at the peaks.
    private const float DirtSlopeStart = 8f;
    private const float DirtSlopeFull = 22f;
    private const float RockSlopeStart = 26f;
    private const float RockSlopeFull = 42f;

    // 추가 생성: 높이 임계값을 상수로 적지 않고 구릉 높이의 배수로 잡는다.
    // 이전에는 "플레이 구역은 평평하다"는 전제 위에 0.02/0.07 같은 절대값이 박혀 있었는데,
    // 트랙 빌더가 구릉(최고 35m)을 넣는 순간 그 전제가 깨져서 플레이 구역 전체가 자갈로 덮인다.
    // 배수로 두면 구릉 진폭을 바꿔도 따라온다.
    private const float GravelHeightStartScale = 1.25f;
    private const float GravelHeightFullScale = 2.2f;
    private const float RockHeightStartScale = 2.6f;
    private const float RockHeightFullScale = 5.5f;

    // Breaks up the boundaries so transitions follow terrain rather than perfect contour lines.
    private const float JitterFrequency = 26f;
    private const float SlopeJitter = 5f;

    // 추가 생성: 노면/갓길 경계를 부드럽게 만드는 페더 폭(m).
    // 알파맵 픽셀이 약 2m라 이보다 좁게 잡으면 계단이 그대로 보인다.
    // 수정: 페더 폭은 TractionSurface로 옮겼다. 바이크 그립(TractionSurfaceGrip)이 같은 값을 읽어야
    // 화면의 재질 경계와 물리의 재질 경계가 일치한다.

    [MenuItem("Tools/Traction/트랙·지형/Paint Terrain By Slope", false, 73)]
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

        // 추가 생성: 구릉 높이를 기준으로 자갈/바위가 시작하는 높이를 잡는다.
        // 수정: 언덕 피처 높이만큼 기준을 올린다. 안 올리면 언덕 꼭대기가 산기슭처럼 자갈로 칠해진다.
        TractionTrackPath hillTrack = Object.FindFirstObjectByType<TractionTrackPath>();
        float playZoneTop = TractionTrackBuilder.HillAmplitude + (hillTrack != null ? hillTrack.MaxHillHeight : 0f);
        float hillTop = maxHeight > 0f ? playZoneTop / maxHeight : 0.05f;
        float gravelHeightStart = hillTop * GravelHeightStartScale;
        float gravelHeightFull = hillTop * GravelHeightFullScale;
        float rockHeightStart = hillTop * RockHeightStartScale;
        float rockHeightFull = hillTop * RockHeightFullScale;

        // 추가 생성: 트랙이 있으면 알파맵 해상도로 거리장을 만든다.
        // 높이는 필요 없으므로 centerlineHeights에 null을 넘긴다 — 여기서 쓰는 건 거리뿐이다.
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        TractionTrackField field = null;
        if (track != null)
        {
            field = track.BuildField(terrain, res, track.SampleCenterline(), null);
        }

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

                // 추가 생성: 노면과 갓길이 먼저 자기 몫을 가져가고, 남은 몫만 경사 규칙이 나눠 갖는다.
                // 순서를 뒤집으면 언덕을 깎아 만든 노면이 "경사가 있다"는 이유로 흙이 되어버린다.
                //
                // 수정: 재질 경계 계산을 TractionSurface.Evaluate로 옮겼다. 바이크 그립이 같은 함수를
                // 읽으므로 여기서 칠한 재질과 물리가 느끼는 재질이 항상 같은 자리다.
                // 갓길은 자갈 → 다져진 흙(Dirt)으로 바뀌었고, 자갈(Gravel)은 그 바깥 런오프로 옮겨갔다.
                // 갓길은 노면 바깥 띠. 코스를 벗어나는 순간 그립이 바뀌는 지점이 여기다.
                TractionSurfaceWeights surface = new TractionSurfaceWeights { Offroad = 1f };
                if (field != null)
                {
                    surface = TractionSurface.Evaluate(track, field.Distance[field.Index(x, y)]);
                }

                // 트랙 재질이 가져가고 남은 몫(원래 지형)만 아래 경사 규칙이 나눠 갖는다.
                float budget = Mathf.Clamp01(surface.Offroad);

                // Rock wins wherever it applies, so compute it first and give the softer layers
                // whatever weight is left. Otherwise cliffs come out muddy.
                float rock = Mathf.Max(
                    Smooth(slope, RockSlopeStart, RockSlopeFull),
                    Smooth(height, rockHeightStart, rockHeightFull) * 0.9f) * budget;
                float remaining = budget - rock;

                float gravel = Smooth(height, gravelHeightStart, gravelHeightFull) * remaining * 0.55f;
                remaining -= gravel;

                float dirt = Smooth(slope, DirtSlopeStart, DirtSlopeFull) * remaining;
                float grass = remaining - dirt;

                weights[y, x, Grass] = grass;
                // 수정: 갓길 흙과 런오프 자갈을 각 레이어에 더한다.
                weights[y, x, Dirt] = dirt + surface.Dirt;
                weights[y, x, Gravel] = gravel + surface.Gravel;
                weights[y, x, Rock] = rock;
                weights[y, x, Asphalt] = surface.Asphalt;

                Normalize(weights, y, x, layers.Length);
            }
        }

        data.SetAlphamaps(0, 0, weights);
        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();

        string trackNote = field != null ? "트랙 포함" : "트랙 없음(TractionTrackPath 미발견)";
        Debug.Log($"[Traction] 터레인 페인팅 완료: {res}x{res} 알파맵, 레이어 {layers.Length}개, {trackNote}.");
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
                Debug.LogError($"[Traction] 레이어가 없다: {path}. 먼저 Tools > Traction > 트랙·지형 > Build Terrain Layers를 실행할 것.");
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
