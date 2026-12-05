using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

// 추가 생성(17일차): 트랙 노면을 덮는 보이지 않는 매끈한 콜라이더(MeshCollider)를 만든다.
//
// 증상: 평지를 직진해도 차체가 아주 조금씩 "톡톡" 튄다. 16일차 기록에서 차체 위아래 가속도가 물리 스텝(0.02초)마다 부호를 바꾸며 ±수 m/s²를 오갔다.
//
// 원인: 노면이 지형(Terrain) 높이맵이다. 높이맵은 칸 0.98 m(2049² / 2000 m)이고, 높이는 정수 0~32766에 지형 전체 높이 600 m(국경 산맥 때문)를
// 담아서 한 단계가 약 18 mm다(지형 에셋 원본에서 최댓값 범위 확인). 매끈한 목표 높이를 써 넣어도 칸마다 반올림되니 직선 노면의 경사가 1 m마다 약 1%씩 들쭉날쭉하다.
// 시속 108 km(30 m/s)면 바퀴가 1초에 약 30번, 매번 0.3 m/s 안팎의 위아래 속도 변화를 받는다.
// WheelCollider에는 타이어 변형이 없어서(접지점이 노면을 그대로 따라감) 이 속도 변화가 댐퍼(약 2,400 N·s/m)를 거쳐 그대로 힘이 된다 —
// 계산상 차체 가속도 약 5 m/s² rms로, 기록에서 잰 크기와 맞는다. 언덕이나 노면 높이 계산식이 잘못된 게 아니라 "저장 정밀도" 문제다.
//
// 고치는 방법으로 고른 것: 레이싱 게임에서 흔히 하는 대로 "달리는 면"과 "보이는 땅"을 나눈다. 노면 목표 높이(float, 중심선 0.8 m 간격)로
// 리본 메시를 만들어 지형보다 Lift만큼 위에 깐다. 바퀴는 더 높은 면을 먼저 맞히므로 노면 위에서는 이 메시만 밟고, 길 밖으로 나가면
// 다시 지형을 밟는다. 렌더러가 없어서 화면은 그대로다(지형이 아스팔트를 그린다).
// 다른 후보와 비교: 지형 높이를 600 m에서 줄이면 정밀도는 좋아지지만 국경 산맥이 잘린다. 댐퍼를 낮추면 잔진동은 줄지만 착지·요철에서
// 출렁임이 커진다 — 원인(노면)이 아니라 결과(전달)를 건드리는 것이라 고르지 않았다.
//
// 쓴 유니티 내장 기능: Mesh(정점·삼각형으로 리본 생성), MeshCollider(비볼록 정적 콜라이더 — 바퀴 레이캐스트가 맞힘),
// Terrain.SampleHeight(만든 뒤 지형과의 틈 검사). 바퀴 물리(WheelCollider)는 그대로다.
//
// 실행: Tools → Traction → 트랙·지형 → Build Road Surface(지형은 건드리지 않고 노면 메시만 다시 깜). Build Track을 돌려도 마지막에 같이 만든다.
public static class TractionTrackRoad
{
    internal const string ObjectName = "TrackRoadSurface";
    private const string MeshPath = "Assets/Project/Meshes/TrackRoadSurface.asset";

    // 노면 메시를 목표 높이보다 이만큼(m) 위에 깐다. 지형 높이는 정수 반올림으로 목표에서 최대 약 ±9 mm(한 단계 18 mm의 절반) 벗어나므로, 그보다 높아야
    // 바퀴가 어디서나 메시를 먼저 맞힌다. 2 cm 뜨는 건 화면에서 보이지 않는다.
    public const float Lift = 0.02f;
    // 노면 메시 바깥 끝(갓길 끝) 밖으로 이만큼(m) 비스듬히 내려가는 가장자리. 메시 끝에서 지형으로 2 cm 뚝 떨어지면
    // 길 밖으로 나갈 때 "턱"이 생기므로, 지형보다 아래로 파고드는 경사로 이어 준다.
    private const float SkirtWidth = 0.6f;
    private const float SkirtDrop = 0.06f;

    [MenuItem("Tools/Traction/트랙·지형/Build Road Surface", false, 55)]
    public static void BuildFromScene()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Build Road Surface", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }

        Terrain terrain = Terrain.activeTerrain;
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (terrain == null || track == null)
        {
            Debug.LogError("[Traction] 지형(Terrain)이나 트랙(TractionTrackPath)을 찾지 못했다.");
            return;
        }

        List<Vector3> centerline = track.SampleCenterline();
        if (centerline == null || centerline.Count < 8)
        {
            Debug.LogError("[Traction] 중심선 샘플이 부족하다 — 컨트롤 포인트를 먼저 채울 것.");
            return;
        }

        // 지형에서 높이를 읽어 오면 16비트 반올림까지 같이 읽어 와서 소용이 없다. Build Track과 같은 계산으로 목표 높이를 다시 낸다.
        float[] heights = TractionTrackBuilder.ComputeCenterlineHeights(terrain, track, centerline);
        Build(track, terrain, centerline, heights);
    }

    [MenuItem("Tools/Traction/트랙·지형/Clear Road Surface", false, 56)]
    public static void Clear()
    {
        GameObject go = GameObject.Find(ObjectName);
        if (go != null) Undo.DestroyObjectImmediate(go);
    }

    // 노면 메시를 만들고 씬 오브젝트(TrackRoadSurface)에 MeshCollider로 붙인다. Build Track도 이 함수를 부른다.
    // centerlineHeights는 중심선 샘플마다 노면 목표 높이(월드 Y) — 지형 카빙에 쓴 것과 같은 배열이어야 메시가 지형과 겹친다.
    internal static void Build(TractionTrackPath track, Terrain terrain, List<Vector3> centerline, float[] centerlineHeights)
    {
        int count = Mathf.Min(centerline.Count, centerlineHeights.Length);
        bool closed = track.ClosedLoop;
        // 폐루프인데 마지막 점이 첫 점과 겹치면 하나를 뺀다. 겹친 채로 이으면 길이 0인 조각이 생겨 방향 계산이 틀어진다.
        if (closed && count > 2 && FlatDistance(centerline[count - 1], centerline[0]) < 0.05f) count--;
        if (count < 4)
        {
            Debug.LogError("[Traction] 노면 메시를 만들 만큼 중심선이 길지 않다.");
            return;
        }

        // 노면 판정상 아스팔트 + 갓길까지가 지형 카빙에서 "완전히 평평한" 폭이다(TractionTrackBuilder.CarveTrack의 flatEdge).
        // 그 밖은 원래 지형으로 휘어 올라가거나 내려가므로 평평한 리본으로 덮으면 안 된다.
        float halfWidth = track.RoadHalfWidth + track.ShoulderWidth;
        Mesh mesh = BuildMesh(centerline, centerlineHeights, count, closed, halfWidth);
        Mesh asset = SaveMesh(mesh);

        GameObject go = GameObject.Find(ObjectName);
        if (go == null)
        {
            go = new GameObject(ObjectName);
            Undo.RegisterCreatedObjectUndo(go, "Build Road Surface");
        }
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.transform.localScale = Vector3.one;
        // 지형과 같은 레이어 — 바퀴·차체·라이더가 지형과 똑같이 부딪혀야 한다. 울타리 레이어에 두면 바퀴가 무시한다(TractionPhysicsLayers).
        go.layer = terrain.gameObject.layer;

        MeshCollider collider = go.GetComponent<MeshCollider>();
        if (collider == null) collider = go.AddComponent<MeshCollider>();
        // 같은 에셋의 내용만 바뀌었을 때는 한 번 비웠다가 다시 넣어야 충돌 형상을 새로 굽는다.
        collider.sharedMesh = null;
        collider.sharedMesh = asset;
        collider.convex = false;
        // 차체가 넘어져 미끄러질 때의 마찰은 지형과 같게 둔다(바퀴는 물리 재질을 쓰지 않는다).
        TerrainCollider terrainCollider = terrain.GetComponent<TerrainCollider>();
        collider.sharedMaterial = terrainCollider != null ? terrainCollider.sharedMaterial : null;

        if (go.GetComponent<TractionRoadSurface>() == null) go.AddComponent<TractionRoadSurface>();

        EditorUtility.SetDirty(go);
        EditorSceneManager.MarkSceneDirty(go.scene);
        Report(terrain, centerline, centerlineHeights, count, closed, halfWidth, asset);
    }

    // 중심선 샘플마다 가로로 정점 5개(바깥 가장자리 − 갓길 끝 − 중심 − 갓길 끝 − 바깥 가장자리)를 놓고 이웃 줄과 사각형으로 잇는다.
    // 노면은 가로로 평평하므로(CarveTrack이 폭 안을 한 높이로 편다) 가로 방향 정점은 최소한만 둔다.
    private static Mesh BuildMesh(List<Vector3> centerline, float[] heights, int count, bool closed, float halfWidth)
    {
        float[] offsets = { -(halfWidth + SkirtWidth), -halfWidth, 0f, halfWidth, halfWidth + SkirtWidth };
        float[] drops = { SkirtDrop, 0f, 0f, 0f, SkirtDrop };
        int columns = offsets.Length;

        List<Vector3> vertices = new List<Vector3>(count * columns);
        for (int i = 0; i < count; i++)
        {
            Vector3 right = RightAt(centerline, i, count, closed);
            Vector3 center = new Vector3(centerline[i].x, heights[i] + Lift, centerline[i].z);
            for (int j = 0; j < columns; j++)
            {
                vertices.Add(center + right * offsets[j] + Vector3.down * drops[j]);
            }
        }

        // 폐루프면 마지막 줄을 첫 줄과 이어 이음매를 닫는다.
        int rows = closed ? count : count - 1;
        List<int> triangles = new List<int>(rows * (columns - 1) * 6);
        for (int i = 0; i < rows; i++)
        {
            int next = (i + 1) % count;
            for (int j = 0; j < columns - 1; j++)
            {
                int a = i * columns + j;       // 이번 줄 왼쪽
                int b = a + 1;                 // 이번 줄 오른쪽
                int c = next * columns + j;    // 다음 줄 왼쪽
                int d = c + 1;                 // 다음 줄 오른쪽
                // 위에서 내려다볼 때 시계 방향 = 유니티의 앞면. 앞면이 위를 봐야 바퀴의 아래 방향 레이캐스트가 맞힌다.
                triangles.Add(a); triangles.Add(c); triangles.Add(d);
                triangles.Add(a); triangles.Add(d); triangles.Add(b);
            }
        }

        Mesh mesh = new Mesh { name = "TrackRoadSurface" };
        mesh.indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();

        // 안전장치: 진행 방향 계산이 뒤집혀 면이 아래를 보면 레이캐스트가 뒷면이라 바퀴가 메시를 통과한다. 그럴 때는 감기 순서를 뒤집는다.
        if (AverageNormalY(mesh) < 0f)
        {
            triangles.Reverse();
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    // 샘플 i에서 진행 방향의 오른쪽(수평). 앞뒤 샘플의 차로 방향을 잡아 코너에서 가로선이 안쪽·바깥쪽으로 고르게 벌어지게 한다.
    private static Vector3 RightAt(List<Vector3> centerline, int i, int count, bool closed)
    {
        int prev = closed ? (i - 1 + count) % count : Mathf.Max(0, i - 1);
        int next = closed ? (i + 1) % count : Mathf.Min(count - 1, i + 1);
        Vector3 tangent = centerline[next] - centerline[prev];
        tangent.y = 0f;
        if (tangent.sqrMagnitude < 1e-8f) tangent = Vector3.forward;
        return Vector3.Cross(Vector3.up, tangent.normalized).normalized;
    }

    private static float AverageNormalY(Mesh mesh)
    {
        Vector3[] normals = mesh.normals;
        if (normals.Length == 0) return 1f;
        double sum = 0;
        foreach (Vector3 n in normals) sum += n.y;
        return (float)(sum / normals.Length);
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    // 만든 메시를 검사해 콘솔에 남긴다.
    // 1) 틈: 노면 메시 − 지형. 0보다 작은 곳(지형이 위로 나온 곳)에서는 바퀴가 지형을 밟아 잔진동이 남는다.
    // 2) 꺾임: 중심선 0.8 m 간격 높이의 2차 차분 rms. 지형은 16비트 반올림 때문에 크고, 메시는 목표 높이 그대로라 작아야 한다.
    //    (의도한 요철·점프대는 둘 다에 들어 있다 — 그래서 rms와 함께 중앙값도 찍는다. 중앙값이 "평범한 직선"의 값이다.)
    private static void Report(Terrain terrain, List<Vector3> centerline, float[] heights, int count, bool closed, float halfWidth, Mesh mesh)
    {
        float baseY = terrain.transform.position.y;
        float[] terrainY = new float[count];
        float minGap = float.PositiveInfinity, maxGap = float.NegativeInfinity;
        int poking = 0, checkedPoints = 0;
        bool[] pokingAt = new bool[count]; // 추가 생성(17일차): 샘플마다 닿은 점이 있었나(아래에서 꺾임 근처인지 가른다)

        for (int i = 0; i < count; i++)
        {
            Vector3 right = RightAt(centerline, i, count, closed);
            Vector3 center = centerline[i];
            float meshY = heights[i] + Lift;
            // 중심과 양쪽 갓길 끝 조금 안쪽(가장자리 경사가 시작되기 전)을 본다.
            for (int k = -1; k <= 1; k++)
            {
                Vector3 p = center + right * (k * halfWidth * 0.95f);
                float groundY = terrain.SampleHeight(p) + baseY;
                if (k == 0) terrainY[i] = groundY;
                float gap = meshY - groundY;
                minGap = Mathf.Min(minGap, gap);
                maxGap = Mathf.Max(maxGap, gap);
                if (gap < 0.003f)
                {
                    poking++;
                    pokingAt[i] = true;
                }
                checkedPoints++;
            }
        }

        List<float> terrainD2 = new List<float>(count);
        List<float> meshD2 = new List<float>(count);
        for (int i = 1; i + 1 < count; i++)
        {
            terrainD2.Add(Mathf.Abs(terrainY[i + 1] - 2f * terrainY[i] + terrainY[i - 1]));
            meshD2.Add(Mathf.Abs(heights[i + 1] - 2f * heights[i] + heights[i - 1]));
        }

        // 추가 생성(17일차): 지형이 메시에 닿은 점을 "설계한 꺾임(점프대·요철·골) 근처"와 "평범한 노면"으로 나눠 센다.
        // 첫 실행(Showcase, 45/5658점)을 지형 원본 데이터로 따져 보니 평범한 노면에서는 메시가 지형보다 11~29 mm 위로 한 점도 안 닿았고,
        // 닿은 점은 전부 점프대·요철 구간이었다. 1 m 칸 지형은 날카로운 모서리를 깎아 버려서(볼록한 곳은 낮게, 오목한 곳은 높게) 생기는 차이라
        // Build Track을 다시 돌려도 그대로다. 그래서 그곳은 경고하지 않고, 평범한 노면에서 닿을 때만 경고한다(그때는 지형과 메시의 계산이 어긋난 것).
        int pokingPlain = 0, pokingSharp = 0;
        for (int i = 0; i < count; i++)
        {
            if (!pokingAt[i]) continue;
            if (IsSharpBend(heights, i, count)) pokingSharp++;
            else pokingPlain++;
        }

        string message = $"[Traction] 노면 메시 생성 — 샘플 {count}개, 정점 {mesh.vertexCount}개, 폭 ±{halfWidth:0.0} m(+가장자리 {SkirtWidth} m), 지형 위 {Lift * 100f:0} cm.\n" +
                         $"  메시 − 지형 틈: 최소 {minGap * 1000f:0.0} mm, 최대 {maxGap * 1000f:0.0} mm (지형이 메시 3 mm 안까지 올라온 점 {poking}/{checkedPoints}: " +
                         $"점프대·요철 근처 {pokingSharp}곳, 평범한 노면 {pokingPlain}곳)\n" +
                         $"  꺾임(0.8 m 간격 2차 차분): 지형 rms {Rms(terrainD2) * 1000f:0.00} mm·중앙값 {Median(terrainD2) * 1000f:0.00} mm → " +
                         $"메시 rms {Rms(meshD2) * 1000f:0.00} mm·중앙값 {Median(meshD2) * 1000f:0.00} mm (rms에는 의도한 점프대·요철이 들어 있다)";
        // 수정(17일차): 평범한 노면에서 닿았을 때만 경고한다(위 주석).
        if (pokingPlain > 0)
        {
            Debug.LogWarning(message + "\n  평범한 노면에서 지형이 메시에 닿았다 — 지형과 메시를 다른 트랙 상태로 만든 것일 수 있다. Build Track을 다시 돌려 둘을 같이 새로 만들 것.");
        }
        else
        {
            Debug.Log(message);
        }
    }

    // 추가 생성(17일차): 샘플 i 앞뒤 3개(약 ±2.4 m) 안에서 노면 목표 높이가 0.8 m 간격 2차 차분으로 SharpBend 넘게 꺾이면 true.
    // 8 mm는 곡률 반지름 약 80 m — 이보다 완만하면 1 m 칸 지형의 오차가 2 mm 아래라 2 cm 띄운 메시에 닿을 수 없다.
    // 언덕(반지름 수백 m)은 여기에 안 걸리고, 점프대 입구·끝, 요철, 골 바닥이 걸린다.
    private const float SharpBend = 0.008f;

    private static bool IsSharpBend(float[] heights, int i, int count)
    {
        for (int k = Mathf.Max(1, i - 3); k <= Mathf.Min(count - 2, i + 3); k++)
        {
            if (Mathf.Abs(heights[k + 1] - 2f * heights[k] + heights[k - 1]) > SharpBend) return true;
        }
        return false;
    }

    private static float Rms(List<float> values)
    {
        if (values.Count == 0) return 0f;
        double sum = 0;
        foreach (float v in values) sum += v * v;
        return (float)System.Math.Sqrt(sum / values.Count);
    }

    private static float Median(List<float> values)
    {
        if (values.Count == 0) return 0f;
        List<float> sorted = new List<float>(values);
        sorted.Sort();
        return sorted[sorted.Count / 2];
    }

    // 에셋을 지우고 다시 만들면 씬의 MeshCollider 참조가 끊기므로, 이미 있으면 내용만 갈아 끼운다(TractionTrackBarrier.SaveMesh와 같은 이유).
    private static Mesh SaveMesh(Mesh mesh)
    {
        if (!AssetDatabase.IsValidFolder("Assets/Project/Meshes"))
        {
            AssetDatabase.CreateFolder("Assets/Project", "Meshes");
        }

        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(mesh, MeshPath);
            AssetDatabase.SaveAssets();
            return mesh;
        }

        existing.Clear();
        existing.indexFormat = mesh.indexFormat;
        existing.SetVertices(mesh.vertices);
        existing.SetNormals(mesh.normals);
        existing.SetTriangles(mesh.triangles, 0);
        existing.RecalculateBounds();
        EditorUtility.SetDirty(existing);
        AssetDatabase.SaveAssets();
        return existing;
    }
}
