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

    [MenuItem("Tools/Traction/Build Track")]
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
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다. 먼저 Tools > Traction > Create Default Circuit을 실행할 것.");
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

        // 2) 노면 높이. 구릉을 따라가되 이동평균으로 잔 요철을 지우고, 컨트롤 포인트의 Y를 오프셋으로 더한다.
        float[] centerlineHeights = BuildCenterlineHeights(centerline, heights, res, origin, size, track.SampleSpacing);

        // 3) 카빙. 거리장을 한 번 만들어 높이에 쓰고, 페인터가 나중에 같은 규칙으로 다시 만든다.
        TractionTrackField field = track.BuildField(terrain, res, centerline, centerlineHeights);
        CarveTrack(heights, field, res, origin.y, size.y, track);

        data.SetHeights(0, 0, heights);

        // 4) 국경 산맥. Max() 합성이라 방금 판 트랙을 덮지 않는다.
        TractionTerrainGenerator.GenerateBorderMountains();

        // 5) 스플랫. 페인터가 씬에서 같은 TractionTrackPath를 찾아 아스팔트/갓길을 얹는다.
        TractionTerrainPainter.PaintTerrain();

        ReportTrack(track, centerline, centerlineHeights, origin, size);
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
    private static float[] BuildCenterlineHeights(List<Vector3> centerline, float[,] hills, int resolution, Vector3 origin, Vector3 size, float spacing)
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
            smoothed[i] = sum / samples + centerline[i].y;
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

    [MenuItem("Tools/Traction/Create Default Circuit")]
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
