using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// 트랙 폴리라인 하나에서 플레이 구역 지형을 통째로 굽는 도구.
//
// 순서가 곧 이 도구의 존재 이유다. 구릉 → 트랙 카빙 → 국경 산맥 → 스플랫을 손으로 돌리면
// 한 단계만 빠져도 결과가 조용히 틀리는데(예: 산맥을 먼저 만들면 카빙이 그 위에 덮어쓴다),
// 셋을 한 메뉴에 묶으면 순서를 틀릴 방법이 없다.
//
// 지형 높이와 스플랫을 둘 다 같은 곡선에서 계산하는 이유는 2일차에 스플랫을 손으로 칠하지 않고
// 경사에서 계산한 것과 같다 — 규칙이 소스여야 지형을 다시 뽑아도 동기화된다.
public static class TractionTrackBuilder
{
    // --- 구릉 ---
    // 플레이 구역의 최고 높이(m). 0~이 값 사이를 오르내린다.
    // 항상 0 이상으로 두는 건 기존 씬의 스폰 위치(y≈0)가 지형에 파묻히지 않게 하기 위해서다.
    public const float HillAmplitude = 35f;
    // 맵 전체(2km)를 가로지르는 큰 굴곡 개수. 4 = 파장 약 500m → 최대 경사 약 12도.
    // 이보다 높이면 오르막이 바이크가 못 오르는 벽이 되고, 낮추면 평지와 구분이 안 된다.
    private const float HillFrequency = 4f;
    private const int HillOctaves = 3;
    private const float HillLacunarity = 2.1f;
    private const float HillPersistence = 0.35f;

    // --- 노면 ---
    // 중심선 높이 이동평균 창(m). 노면의 잔 요철만 지우고 크레스트는 남기는 크기다.
    // 이걸 안 하면 노이즈가 그대로 노면에 남아 바이크가 직선에서 계속 튄다.
    private const float CenterlineSmoothing = 30f;

    [MenuItem("Tools/Traction/트랙·지형/Build Track", false, 54)]
    public static void BuildTrack()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Traction] 씬에 활성 Terrain이 없다.");
            return;
        }

        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다. 먼저 Tools > Traction > 트랙·지형 > Create Default Circuit을 실행할 것.");
            return;
        }

        List<Vector3> centerline = track.SampleCenterline();
        if (centerline.Count < 3)
        {
            Debug.LogError($"[Traction] 중심선 샘플이 {centerline.Count}개뿐이다. 컨트롤 포인트가 3개 이상이어야 한다.");
            return;
        }

        TerrainData data = terrain.terrainData;
        Undo.RegisterCompleteObjectUndo(data, "Build Track");

        int res = data.heightmapResolution;
        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;

        // 1) 구릉. 기존 높이를 읽지 않고 새로 덮어쓴다 — 산맥은 아래에서 Max()로 다시 얹히므로 잃는 게 없다.
        float[,] heights = BuildHills(res, size.y);

        // 추가 생성: 1-1) 언덕 피처. 노면보다 먼저 지형에 얹어야 아래 2)에서 노면이 언덕을 "따라" 오른다.
        // 노면만 25m 올리면 블렌드 폭(14m) 안에서 원래 지형으로 떨어지느라 양옆이 60도 넘는 둑이 된다.
        float[] cumulative = MeasureCumulative(centerline);
        AddHillFeatures(heights, res, origin, size, centerline, cumulative, track);

        // 2) 노면 높이. 구릉을 따라가되 이동평균으로 잔 요철을 지우고, 컨트롤 포인트의 Y를 오프셋으로 더한다.
        // 수정: 이동평균 뒤에 피처 높이(크레스트·골·점프·요철)를 더한다. 평균 전에 더하면 30m 창이 짧은 형상을 지운다.
        float[] centerlineHeights = BuildCenterlineHeights(centerline, heights, res, origin, size, track.SampleSpacing, cumulative, track);

        // 3) 카빙. 거리장을 한 번 만들어 높이에 쓰고, 페인터가 나중에 같은 규칙으로 다시 만든다.
        TractionTrackField field = track.BuildField(terrain, res, centerline, centerlineHeights);
        CarveTrack(heights, field, res, origin.y, size.y, track);

        data.SetHeights(0, 0, heights);

        // 4) 국경 산맥. Max() 합성이라 방금 판 트랙을 덮지 않는다.
        TractionTerrainGenerator.GenerateBorderMountains();

        // 5) 스플랫. 페인터가 씬에서 같은 TractionTrackPath를 찾아 아스팔트/갓길을 얹는다.
        TractionTerrainPainter.PaintTerrain();

        // 추가 생성: 6) 울타리. 밑동을 지형 높이에 붙이므로 지형이 바뀌면 반드시 다시 만들어야 한다.
        // 따로 누르게 두면 언덕을 올린 뒤 울타리가 땅속에 묻히거나 공중에 뜬다.
        TractionTrackBarrier.BuildBarriers();

        // 추가 생성(17일차): 7) 노면 메시. 지형 높이맵은 16비트 정수로 저장돼(지형 높이 600 m) 노면이 1 m 칸마다 미세하게 꺾인다.
        // 바퀴가 그 꺾임을 밟지 않도록 같은 목표 높이로 매끈한 콜라이더를 지형 바로 위에 깐다. 이유는 TractionTrackRoad 주석.
        // 지형이 바뀌면 함께 다시 만들어야 하므로 울타리처럼 여기서 같이 만든다.
        TractionTrackRoad.Build(track, terrain, centerline, centerlineHeights);

        ReportTrack(track, centerline, centerlineHeights, origin, size);
    }

    // 추가 생성(17일차): 지형에 쓰지 않고 노면 목표 높이(중심선 샘플마다 월드 Y)만 다시 계산한다.
    // Build Road Surface 메뉴가 지형을 통째로 다시 만들지 않고 노면 메시만 새로 깔 때 쓴다. BuildTrack의 1)~2) 단계와 같은 순서·같은
    // 함수라서 같은 트랙이면 같은 값이 나온다(구릉은 Mathf.PerlinNoise라 실행마다 같다).
    internal static float[] ComputeCenterlineHeights(Terrain terrain, TractionTrackPath track, List<Vector3> centerline)
    {
        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;

        float[,] heights = BuildHills(res, size.y);
        float[] cumulative = MeasureCumulative(centerline);
        AddHillFeatures(heights, res, origin, size, centerline, cumulative, track);
        return BuildCenterlineHeights(centerline, heights, res, origin, size, track.SampleSpacing, cumulative, track);
    }

    // 추가 생성: 중심선 샘플마다 스타트 라인부터의 누적 거리(m). TractionRaceDirector와 같은 방식으로 재야
    // 피처의 "시작 거리"가 측정 도구에서 같은 지점을 가리킨다.
    private static float[] MeasureCumulative(List<Vector3> centerline)
    {
        float[] cumulative = new float[centerline.Count];
        for (int i = 1; i < centerline.Count; i++)
        {
            cumulative[i] = cumulative[i - 1] + Vector3.Distance(centerline[i - 1], centerline[i]);
        }
        return cumulative;
    }

    // 추가 생성: 언덕 피처마다 가우시안 둔덕을 지형에 더한다. 중심은 피처 구간 한가운데의 중심선 위치,
    // 폭(σ)은 구간 길이의 1/6 — 구간 양 끝(±3σ)에서 높이가 1% 아래로 떨어져 자연스럽게 평지로 이어진다.
    // 최대 경사는 0.61·H/σ라서 25m / 480m 구간이면 약 11도, 바이크가 탄력으로 오를 수 있는 범위다.
    private static void AddHillFeatures(float[,] heights, int resolution, Vector3 origin, Vector3 size,
                                        List<Vector3> centerline, float[] cumulative, TractionTrackPath track)
    {
        if (size.y <= 0f) return;

        foreach (TractionTrackFeature f in track.Features)
        {
            if (f.kind != TractionFeatureKind.Hill || f.length <= 0f) continue;

            float mid = f.startDistance + f.length * 0.5f;
            int centerIndex = System.Array.BinarySearch(cumulative, mid);
            if (centerIndex < 0) centerIndex = Mathf.Min(~centerIndex, cumulative.Length - 1);
            Vector3 center = centerline[centerIndex];

            float sigma = f.length / 6f;
            float reach = sigma * 3f;
            float height01 = f.height / size.y;
            float stepX = size.x / (resolution - 1);
            float stepZ = size.z / (resolution - 1);

            int xMin = Mathf.Max(0, Mathf.FloorToInt((center.x - reach - origin.x) / stepX));
            int xMax = Mathf.Min(resolution - 1, Mathf.CeilToInt((center.x + reach - origin.x) / stepX));
            int zMin = Mathf.Max(0, Mathf.FloorToInt((center.z - reach - origin.z) / stepZ));
            int zMax = Mathf.Min(resolution - 1, Mathf.CeilToInt((center.z + reach - origin.z) / stepZ));

            for (int z = zMin; z <= zMax; z++)
            {
                float dz = origin.z + z * stepZ - center.z;
                for (int x = xMin; x <= xMax; x++)
                {
                    float dx = origin.x + x * stepX - center.x;
                    float sqr = dx * dx + dz * dz;
                    heights[z, x] += height01 * Mathf.Exp(-sqr / (2f * sigma * sigma));
                }
            }
        }
    }

    // 추가 생성: 기본 물리 시연 배치. 위치는 현재 트랙(3475m)의 직선 구간을 분석해서 골랐다.
    // 각 피처가 한 가지 현상만 보여주도록 서로 다른 직선에 하나씩 놓는다.
    private static readonly TractionTrackFeature[] DemoFeatures =
    {
        // 스타트 직선(0~256m). r=80m → 101 km/h 이상이면 이륙 — 전개로 달릴 때만 뜬다.
        new TractionTrackFeature(TractionFeatureKind.Crest, 120f, 63f, 2.5f),
        // 점프 직선(690~989m). 앞에 90m 가속 구간을 남겼다.
        new TractionTrackFeature(TractionFeatureKind.Tabletop, 780f, 60f, 2.5f),
        // 헤어핀 탈출 직선(1445~1858m). 헤어핀에서 빠져나와 속도를 올릴 115m를 둔다.
        new TractionTrackFeature(TractionFeatureKind.Whoops, 1560f, 160f, 0.35f),
        // 마지막 직선(2686~3231m). 오르막 감속 → 정상 → 내리막 가속.
        new TractionTrackFeature(TractionFeatureKind.Hill, 2690f, 480f, 25f),
        // 언덕을 내려온 직후의 골. 내리막에서 붙은 속도가 하중으로 바뀌는 컴프레션.
        new TractionTrackFeature(TractionFeatureKind.Dip, 3175f, 55f, 2f),
    };

    // 추가 생성: 컨트롤 포인트 Y를 0으로 비우고 기본 피처 배치를 채운다. 그다음 Build Track을 누르면 된다.
    // 예전 크레스트/컴프레션은 컨트롤 포인트 Y에 들어 있었는데, 피처와 겹치면 두 형상이 더해져
    // 예측값이 틀어진다. 그래서 비운다.
    [MenuItem("Tools/Traction/트랙·지형/Apply Demo Features", false, 41)]
    public static void ApplyDemoFeatures()
    {
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다.");
            return;
        }

        Undo.RegisterCompleteObjectUndo(track, "Apply Demo Features");
        track.ClearControlPointHeights();
        track.SetFeatures(DemoFeatures);
        EditorUtility.SetDirty(track);
        Debug.Log($"[Traction] 물리 시연 피처 {DemoFeatures.Length}개 적용 — 이어서 Tools > Traction > 트랙·지형 > Build Track을 실행할 것.");
    }

    // 저주파 fbm 하나로만 만든다. 옥타브를 더 쌓으면 노면 밖 지형이 자갈밭처럼 잘게 일어나고,
    // 그건 애니 톤 지형에서 제일 먼저 깨져 보이는 부분이다.
    private static float[,] BuildHills(int resolution, float terrainHeight)
    {
        float[,] heights = new float[resolution, resolution];
        float amplitude01 = terrainHeight > 0f ? HillAmplitude / terrainHeight : 0f;

        for (int z = 0; z < resolution; z++)
        {
            float v = z / (float)(resolution - 1);
            for (int x = 0; x < resolution; x++)
            {
                float u = x / (float)(resolution - 1);
                float noise = FractalNoise(u * HillFrequency, v * HillFrequency, HillOctaves, HillLacunarity, HillPersistence);
                heights[z, x] = noise * amplitude01;
            }
        }

        return heights;
    }

    // 중심선 각 샘플의 노면 목표 높이(월드 Y)를 만든다.
    // 수정: 피처 높이를 더하려고 누적 거리(cumulative)와 트랙을 받는다.
    private static float[] BuildCenterlineHeights(List<Vector3> centerline, float[,] hills, int resolution, Vector3 origin, Vector3 size, float spacing,
                                                  float[] cumulative, TractionTrackPath track)
    {
        int count = centerline.Count;
        float[] raw = new float[count];

        // 지형에 아직 쓰지 않은 배열에서 직접 읽는다. terrain.SampleHeight()는 이미 적용된 높이만 알기 때문이다.
        for (int i = 0; i < count; i++)
        {
            raw[i] = origin.y + SampleHeightArray(hills, resolution, origin, size, centerline[i]) * size.y;
        }

        // 순환 이동평균. 폐루프에서 창이 끝을 넘어가면 반대쪽 끝으로 이어져야 이음매에 단차가 안 생긴다.
        int half = Mathf.Max(1, Mathf.RoundToInt(CenterlineSmoothing / Mathf.Max(0.01f, spacing) * 0.5f));
        float[] smoothed = new float[count];
        for (int i = 0; i < count; i++)
        {
            float sum = 0f;
            int samples = 0;
            for (int k = -half; k <= half; k++)
            {
                int index = ((i + k) % count + count) % count;
                sum += raw[index];
                samples++;
            }
            // 컨트롤 포인트의 Y는 스무딩 대상이 아니다 — 의도적으로 넣은 크레스트를 평균이 깎으면 안 된다.
            // 수정: 피처 높이도 평균 바깥에서 더한다. 같은 이유로 — 8m 요철이 30m 창에 들어가면 사라진다.
            smoothed[i] = sum / samples + centerline[i].y + track.FeatureHeightAt(cumulative[i]);
        }

        return smoothed;
    }

    // 트랙 폭 안은 목표 높이로 평탄화하고, 블렌드 구간에서 원래 지형으로 되돌린다.
    // Max()가 아니라 Lerp인 이유: 언덕을 지나면 깎고 골짜기를 지나면 메워야 노면이 이어진다.
    private static void CarveTrack(float[,] heights, TractionTrackField field, int resolution, float originY, float terrainHeight, TractionTrackPath track)
    {
        if (terrainHeight <= 0f) return;

        float flatEdge = track.RoadHalfWidth + track.ShoulderWidth;
        float blendEdge = flatEdge + track.BlendWidth;

        for (int z = 0; z < resolution; z++)
        {
            for (int x = 0; x < resolution; x++)
            {
                int index = field.Index(x, z);
                float distance = field.Distance[index];
                if (float.IsPositiveInfinity(distance)) continue;

                float target01 = Mathf.Clamp01((field.Height[index] - originY) / terrainHeight);
                // 0 = 완전히 노면 높이, 1 = 원래 지형. SmoothStep이라 경계에서 각이 지지 않는다.
                float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(flatEdge, blendEdge, distance));
                heights[z, x] = Mathf.Lerp(target01, heights[z, x], blend);
            }
        }
    }

    // 하이트맵 배열에서 월드 좌표의 높이를 이중선형 보간으로 읽는다.
    private static float SampleHeightArray(float[,] heights, int resolution, Vector3 origin, Vector3 size, Vector3 worldPosition)
    {
        float u = Mathf.Clamp01((worldPosition.x - origin.x) / size.x) * (resolution - 1);
        float v = Mathf.Clamp01((worldPosition.z - origin.z) / size.z) * (resolution - 1);

        int x0 = Mathf.FloorToInt(u);
        int z0 = Mathf.FloorToInt(v);
        int x1 = Mathf.Min(x0 + 1, resolution - 1);
        int z1 = Mathf.Min(z0 + 1, resolution - 1);
        float fx = u - x0;
        float fz = v - z0;

        float bottom = Mathf.Lerp(heights[z0, x0], heights[z0, x1], fx);
        float top = Mathf.Lerp(heights[z1, x0], heights[z1, x1], fx);
        return Mathf.Lerp(bottom, top, fz);
    }

    // 도구가 판정하게 만드는 부분. 트랙이 "보기에 괜찮은지"가 아니라 README 구간표의 숫자를
    // 실제로 만족하는지, 그리고 산맥에 먹히지 않는지를 콘솔에 찍는다.
    private static void ReportTrack(TractionTrackPath track, List<Vector3> centerline, float[] centerlineHeights, Vector3 origin, Vector3 size)
    {
        float length = track.MeasureLength(centerline);

        float minRadius = float.PositiveInfinity;
        int minIndex = 0;
        for (int i = 0; i < centerline.Count; i++)
        {
            float radius = track.RadiusAt(centerline, i);
            if (radius < minRadius)
            {
                minRadius = radius;
                minIndex = i;
            }
        }

        float minHeight = float.MaxValue;
        float maxHeight = float.MinValue;
        for (int i = 0; i < centerlineHeights.Length; i++)
        {
            minHeight = Mathf.Min(minHeight, centerlineHeights[i]);
            maxHeight = Mathf.Max(maxHeight, centerlineHeights[i]);
        }

        Debug.Log($"[Traction] 트랙 생성 완료 — 길이 {length:0} m, 최소 코너 반경 {minRadius:0.0} m " +
                  $"(위치 {centerline[minIndex].x:0}, {centerline[minIndex].z:0}), 노면 고저차 {minHeight:0.0}~{maxHeight:0.0} m. " +
                  $"시작점 높이 {centerlineHeights[0]:0.0} m — 스폰 위치를 이 높이에 맞출 것.");

        // 추가 생성: 피처마다 물리 예측값. TractionPhysicsProbe가 같은 값을 측정 결과 옆에 다시 찍는다.
        foreach (TractionTrackFeature f in track.Features)
        {
            Debug.Log($"[Traction] 피처 {f.kind} {f.startDistance:0}~{f.EndDistance:0} m — {TractionTrackProfile.Describe(f)}");
        }

        // 산맥은 중심에서 MountainStartRatio 지점부터 Max()로 얹히므로, 트랙이 거기까지 나가면 그냥 묻힌다.
        // 화면에서는 "왜 트랙이 끊겼지"로 보이고 원인은 안 보이는 종류의 문제라 미리 잡는다.
        Vector3 center = origin + size * 0.5f;
        float halfX = size.x * 0.5f;
        float halfZ = size.z * 0.5f;
        float margin = track.InfluenceRadius;
        float worst = 0f;

        foreach (Vector3 point in centerline)
        {
            float nx = (Mathf.Abs(point.x - center.x) + margin) / halfX;
            float nz = (Mathf.Abs(point.z - center.z) + margin) / halfZ;
            worst = Mathf.Max(worst, Mathf.Max(nx, nz));
        }

        if (worst > TractionTerrainGenerator.MountainStartRatio)
        {
            Debug.LogWarning($"[Traction] 트랙이 플레이 구역을 벗어난다 — 최대 {worst:0.00} (한계 {TractionTerrainGenerator.MountainStartRatio:0.00}). " +
                             $"해당 구간은 국경 산맥에 묻힌다. 컨트롤 포인트를 중심 쪽으로 당길 것.");
        }
    }

    [MenuItem("Tools/Traction/트랙·지형/Create Default Circuit", false, 40)]
    public static void CreateDefaultCircuit()
    {
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {
            GameObject go = new GameObject("TrackPath");
            Undo.RegisterCreatedObjectUndo(go, "Create Default Circuit");
            track = Undo.AddComponent<TractionTrackPath>(go);
        }
        else
        {
            Undo.RegisterCompleteObjectUndo(track, "Create Default Circuit");
        }

        track.SetControlPoints(DefaultCircuit);
        EditorUtility.SetDirty(track);
        Selection.activeGameObject = track.gameObject;

        List<Vector3> centerline = track.SampleCenterline();
        Debug.Log($"[Traction] 기본 서킷 생성 — 컨트롤 포인트 {DefaultCircuit.Length}개, 길이 약 {track.MeasureLength(centerline):0} m. " +
                  "Scene 뷰에서 점을 끌어 코너 반경을 맞춘 뒤 Build Track을 실행할 것.");
    }

    // 티어드롭 형태의 폐루프. 동쪽 끝이 뾰족한 점이고 거기에 헤어핀이 온다.
    // 헤어핀은 180도를 돌기 때문에 루프의 "변" 중간에 두면 코스가 자기 자신과 겹친다 —
    // 꼭짓점에 두면 겹치지 않으면서 총 회전이 360도로 맞는다.
    //
    // Y는 절대 높이가 아니라 구릉 위로 얹을 오프셋이다. 두 곳에만 값을 줬고 그게 크레스트가 된다.
    // 좌표는 시작값일 뿐이다. 반경을 눈으로 맞추지 않는다 — Inspector가 구간별 실제 반경을 읽어준다.
    private static readonly Vector3[] DefaultCircuit =
    {
        // 메인 스트레이트 (~350m). 최고속과 고속 조향 붕괴가 드러나는 구간.
        new Vector3(-245f, 0f, -228f),
        new Vector3(-155f, 0f, -298f),
        new Vector3(-15f, 0f, -320f),
        new Vector3(125f, 0f, -323f),

        // 헤어핀. 최소 반경 37.0m로 검산됨(python 시뮬레이터로 이분탐색, RadiusAt과 동일 공식) —
        // 처음 눈대중으로 놓았던 좌표는 반경이 14.4m로 나왔었다. 박스를 그냥 벌리면(centroid 스케일)
        // 반대편 직선-헤어핀 접합부가 더 조여지는 현상이 있었는데, 원인은 좌표가 아니라
        // TractionTrackPath.Evaluate의 균일 Catmull-Rom 자체였다 — 원심(centripetal) 매개변수화로
        // 바꾼 뒤에야 이 다섯 점이 수렴했다. 브레이킹 없이는 못 도는 구간이라는 의도는 그대로 유지된다.
        new Vector3(206.17f, 0f, -342.03f),
        new Vector3(290.74f, 0f, -342.03f),
        new Vector3(375.32f, 0f, -306.42f),
        new Vector3(384.22f, 0f, -217.40f),
        new Vector3(308.55f, 0f, -175.11f),

        // 복귀 대각선 + 연속 S자. 린 반전 속도, PD의 D항이 시험받는 곳.
        new Vector3(225f, 0f, -168f),
        new Vector3(135f, 0f, -98f),
        new Vector3(45f, 6f, -68f),     // 작은 크레스트 — 접지 하중이 빠지는 첫 지점
        new Vector3(-35f, 0f, -8f),
        new Vector3(-115f, 0f, 52f),

        // 롱 스윕 (R≈120~150). 정상 상태 린 — 3일차에 적분항을 뺀 판단을 검증하는 구간.
        new Vector3(-185f, 0f, 152f),
        new Vector3(-225f, 0f, 252f),
        new Vector3(-275f, 0f, 322f),

        // 북서 반환점 + 서쪽 직선. 점프대급 크레스트가 여기 있다.
        new Vector3(-335f, 0f, 272f),
        new Vector3(-345f, 0f, 172f),
        new Vector3(-325f, 10f, 52f),   // 크레스트 + 점프대 — 공중 자세 복원을 시험한다
        new Vector3(-295f, 0f, -78f),
        new Vector3(-270f, 0f, -168f),
    };

    // TractionTerrainGenerator와 같은 fbm. 저기 있는 건 private이고 산맥용 파라미터에 묶여 있어서,
    // 구릉은 자기 파라미터로 따로 돈다.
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
}
