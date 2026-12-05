using UnityEditor;
using UnityEngine;

// 추가 생성: 트랙 양옆에 울타리(가드레일)를 생성한다.
//
// 왜 중심선에서 생성하는가: 손으로 콜라이더를 늘어놓으면 트랙 레이아웃을 바꾸는 순간 전부 다시
// 배치해야 한다. 카빙·페인팅·랩 판정이 전부 TractionTrackPath의 같은 곡선을 읽는 것과 같은 이유로,
// 울타리도 거기서 파생시킨다. 그래야 컨트롤 포인트를 옮기고 Build Track만 다시 눌러도 울타리가
// 따라온다.
//
// 왜 하나의 메시로 합치는가: 4 km 트랙에 8 m 간격으로 개별 오브젝트를 두면 양쪽 합쳐 1000개가
// 넘는다. 드로우콜도 문제지만, 그보다 씬 하이어라키가 못 쓰게 된다. 한 메시 + 한 MeshCollider면
// 정적 지오메트리 하나로 끝난다.
public static class TractionTrackBarrier
{
    // 중심선에서 울타리까지의 거리(m). 노면 절반폭(6) + 갓길(2.5) 뒤로 여유를 둔다.
    // 벽이 갓길에 딱 붙으면 살짝 벗어나는 것만으로 즉시 벽이라, 실수가 곧바로 사고가 된다.
    //
    // 수정: 고정값 11 m 대신 TractionTrackPath.RunoffEdge(노면 + 갓길 + 자갈 런오프)에서 가져온다.
    // 울타리가 런오프 바깥 끝에 서야 "자갈에서 그립을 잃고 감속한 뒤 벽에 닿는다"는 순서가 성립한다.
    // 고정값으로 두면 런오프 폭을 바꿀 때마다 여기와 어긋난다. 이 값은 런오프 끝에서 벽까지의 여유다.
    private const float OffsetBeyondRunoff = 0.5f;
    // 수정: 1.2 → 2.5 m. 드리프트로 깊게 눕힌 채 벽에 붙으면 바이크가 벽에 튕기다 그대로 넘어가 트랙 밖으로
    // 나갔다(10일차). 눕힌 바이크의 휠 콜라이더 레이가 벽면을 땅으로 읽어 서스펜션이 차체를 밀어 올리는 것으로
    // 보는데, 1.2 m는 바이크+라이더 키(약 1.7 m)보다 낮아서 조금만 뜨면 넘어간다. 라이더 머리 위까지 올린다.
    private const float BarrierHeight = 2.5f;
    // 윗변을 바깥으로 기울이는 각도. 수직 벽은 바퀴가 걸려서 바이크를 넘기고, 눕힌 벽은 스치면서
    // 미끄러진다. 두 바퀴짜리 차량에서는 이 차이가 "계속 달릴 수 있다"와 "넘어진다"를 가른다.
    private const float TopLeanDegrees = 10f;
    // 메시 정점 간격(m). 중심선 샘플(0.8 m)을 그대로 쓰면 정점이 1만 개를 넘는데, 울타리는
    // 곡률이 완만해서 이 정도면 각져 보이지 않는다.
    private const float PostSpacing = 4f;

    private const string MeshPath = "Assets/Project/Meshes/TrackBarrier.asset";
    private const string MaterialPath = "Assets/Project/Materials/TrackBarrier.mat";
    // 수정: 확장자를 .physicsMaterial → .asset으로 바꿨다. .physicsMaterial은 유니티가 자체 임포터로
    // 읽는 "파일 형식"이라 CreateAsset으로 만들면 에러가 난다(이후 버전에서는 예외로 바뀐다고 경고).
    // 코드로 생성하는 에셋은 .asset으로 저장하는 게 유니티가 안내하는 방식이다 — 메시도 같은 이유로 .asset이다.
    private const string PhysicsMaterialPath = "Assets/Project/Materials/TrackBarrierSlip.asset";
    // 수정(12일차): private → internal. 레이어 설정 메뉴(TractionPhysicsLayers)가 씬에서 울타리를 이 이름으로 찾는다.
    internal const string ObjectName = "TrackBarrier";

    [MenuItem("Tools/Traction/트랙·지형/Build Barriers", false, 57)]
    public static void BuildBarriers()
    {
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다.");
            return;
        }

        var centerline = track.SampleCenterline();
        if (centerline == null || centerline.Count < 8)
        {
            Debug.LogError("[Traction] 중심선 샘플이 부족하다 — 컨트롤 포인트를 먼저 채울 것.");
            return;
        }

        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Traction] 활성 Terrain이 없다.");
            return;
        }

        // 중심선을 PostSpacing 간격으로 솎아낸다. 폐루프면 마지막 점이 첫 점으로 이어지므로
        // 끝에서 따로 닫아줄 필요가 없다.
        int step = Mathf.Max(1, Mathf.RoundToInt(PostSpacing / Mathf.Max(0.1f, track.SampleSpacing)));
        int count = centerline.Count / step;
        if (count < 4)
        {
            Debug.LogError("[Traction] 울타리를 만들 만큼 트랙이 길지 않다.");
            return;
        }

        // 추가 생성: 중심선에서 울타리까지의 거리. 런오프 바깥 끝 + 여유.
        float offset = track.RunoffEdge + OffsetBeyondRunoff;
        Mesh mesh = BuildMesh(centerline, step, count, terrain, track.ClosedLoop, offset);
        SaveMesh(mesh);

        GameObject go = GameObject.Find(ObjectName);
        if (go == null)
        {
            go = new GameObject(ObjectName);
            Undo.RegisterCreatedObjectUndo(go, "Build Barriers");
        }
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic);

        MeshFilter filter = go.GetComponent<MeshFilter>();
        if (filter == null) filter = go.AddComponent<MeshFilter>();
        filter.sharedMesh = mesh;

        MeshRenderer renderer = go.GetComponent<MeshRenderer>();
        if (renderer == null) renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = LoadOrCreateMaterial();

        MeshCollider collider = go.GetComponent<MeshCollider>();
        if (collider == null) collider = go.AddComponent<MeshCollider>();
        collider.sharedMesh = mesh;
        // 볼록(convex)으로 만들면 트랙 전체를 감싸는 하나의 덩어리가 되어 트랙 안쪽이 통째로 막힌다.
        // 정적 콜라이더는 비볼록이어도 되므로 그대로 둔다.
        collider.convex = false;
        collider.sharedMaterial = LoadOrCreatePhysicsMaterial();

        // 추가 생성(12일차): 울타리 전용 레이어에 둔다. 바퀴가 울타리를 땅으로 읽지 않게 하는 설정이다(TractionPhysicsLayers 주석).
        // 다시 만들 때마다 여기서 걸어야 Apply Barrier Layers를 또 누르지 않아도 된다.
        if (TractionPhysicsLayers.EnsureLayers(out _, out int barrierLayer)) go.layer = barrierLayer;

        EditorUtility.SetDirty(go);
        Debug.Log($"[Traction] 울타리 생성 완료 — 구간 {count}개, 정점 {mesh.vertexCount}개, " +
                  $"중심선에서 {offset} m, 높이 {BarrierHeight} m.");
    }

    [MenuItem("Tools/Traction/트랙·지형/Clear Barriers", false, 58)]
    public static void ClearBarriers()
    {
        GameObject go = GameObject.Find(ObjectName);
        if (go == null)
        {
            Debug.Log("[Traction] 지울 울타리가 없다.");
            return;
        }
        Undo.DestroyObjectImmediate(go);
        Debug.Log("[Traction] 울타리 제거됨.");
    }

    // 좌우 두 줄의 벽을 하나의 메시로 만든다.
    // 각 구간은 아래 두 점 + 위 두 점으로 이루어진 사각형이고, 앞뒤 양면을 다 그린다 —
    // 한쪽 면만 그리면 코너 안쪽에서 벽이 통째로 사라져 보인다.
    private static Mesh BuildMesh(System.Collections.Generic.List<Vector3> centerline, int step, int count,
                                  Terrain terrain, bool closedLoop, float offset)
    {
        int sampleCount = centerline.Count;
        var vertices = new System.Collections.Generic.List<Vector3>(count * 8);
        var normals = new System.Collections.Generic.List<Vector3>(count * 8);
        var uvs = new System.Collections.Generic.List<Vector2>(count * 8);
        var triangles = new System.Collections.Generic.List<int>(count * 24);

        float lean = Mathf.Tan(TopLeanDegrees * Mathf.Deg2Rad) * BarrierHeight;
        float distance = 0f;

        // side = +1 왼쪽, -1 오른쪽.
        for (int side = 1; side >= -1; side -= 2)
        {
            int baseIndex = vertices.Count;
            distance = 0f;

            for (int s = 0; s < count; s++)
            {
                int i = (s * step) % sampleCount;
                Vector3 here = centerline[i];
                Vector3 next = centerline[(i + step) % sampleCount];
                Vector3 previous = centerline[((i - step) % sampleCount + sampleCount) % sampleCount];

                Vector3 tangent = next - previous;
                tangent.y = 0f;
                if (tangent.sqrMagnitude < 0.0001f) tangent = Vector3.forward;
                tangent.Normalize();

                // 진행 방향 기준 왼쪽. Cross(up, forward)가 왼쪽을 준다.
                Vector3 outward = Vector3.Cross(Vector3.up, tangent) * side;

                // 수정: 고정 상수 대신 트랙에서 받은 offset을 쓴다.
                Vector3 bottom = here + outward * offset;
                // 지형 높이를 직접 읽어 벽 밑동을 땅에 붙인다. 중심선의 Y는 컨트롤 포인트에서 온
                // 값이라 카빙된 실제 노면과 어긋날 수 있고, 그 차이가 벽 밑에 뜬 틈으로 보인다.
                bottom.y = terrain.SampleHeight(bottom) + terrain.transform.position.y;
                Vector3 top = bottom + Vector3.up * BarrierHeight + outward * lean;

                vertices.Add(bottom);
                vertices.Add(top);
                // 노멀은 트랙 안쪽(-outward)을 향한다 — 주행 중 보이는 면이 그쪽이다.
                normals.Add(-outward);
                normals.Add(-outward);
                uvs.Add(new Vector2(distance * 0.1f, 0f));
                uvs.Add(new Vector2(distance * 0.1f, 1f));

                distance += Vector3.Distance(here, next);
            }

            int spans = closedLoop ? count : count - 1;
            for (int s = 0; s < spans; s++)
            {
                int a = baseIndex + (s % count) * 2;
                int b = baseIndex + ((s + 1) % count) * 2;
                // 안쪽 면
                triangles.Add(a); triangles.Add(a + 1); triangles.Add(b + 1);
                triangles.Add(a); triangles.Add(b + 1); triangles.Add(b);
                // 바깥쪽 면(뒤집은 순서). 양면이라야 코너 안쪽에서 벽이 사라지지 않는다.
                triangles.Add(a); triangles.Add(b); triangles.Add(b + 1);
                triangles.Add(a); triangles.Add(b + 1); triangles.Add(a + 1);
            }
        }

        Mesh mesh = new Mesh
        {
            name = "TrackBarrier",
            // 정점이 6만 5천 개를 넘을 수 있으므로 32비트 인덱스를 쓴다.
            indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
        };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void SaveMesh(Mesh mesh)
    {
        EnsureFolder("Assets/Project/Meshes");
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
        if (existing != null)
        {
            // 에셋을 지우고 다시 만들면 이미 참조 중인 MeshFilter/MeshCollider의 연결이 끊긴다.
            // 내용만 갈아끼우면 참조가 살아 있다.
            existing.Clear();
            existing.indexFormat = mesh.indexFormat;
            existing.SetVertices(mesh.vertices);
            existing.SetNormals(mesh.normals);
            existing.SetUVs(0, new System.Collections.Generic.List<Vector2>(mesh.uv));
            existing.SetTriangles(mesh.triangles, 0);
            existing.RecalculateBounds();
            EditorUtility.SetDirty(existing);
        }
        else
        {
            AssetDatabase.CreateAsset(mesh, MeshPath);
        }
        AssetDatabase.SaveAssets();
    }

    private static Material LoadOrCreateMaterial()
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (material != null) return material;

        EnsureFolder("Assets/Project/Materials");
        // URP 프로젝트지만 셰이더 이름을 못 찾는 경우를 대비해 내장 셰이더로 떨어진다.
        Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        material = new Material(shader) { name = "TrackBarrier" };
        material.SetColor("_BaseColor", new Color(0.85f, 0.85f, 0.88f));
        material.color = new Color(0.85f, 0.85f, 0.88f);
        AssetDatabase.CreateAsset(material, MaterialPath);
        AssetDatabase.SaveAssets();
        return material;
    }

    private static PhysicsMaterial LoadOrCreatePhysicsMaterial()
    {
        PhysicsMaterial material = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(PhysicsMaterialPath);
        if (material != null) return material;

        EnsureFolder("Assets/Project/Materials");
        material = new PhysicsMaterial("TrackBarrierSlip")
        {
            // 벽이 미끄러워야 바이크가 걸려 넘어지지 않고 벽을 따라 흐른다.
            dynamicFriction = 0.05f,
            staticFriction = 0.05f,
            bounciness = 0f,
            // Minimum: 양쪽 물체 중 낮은 값을 쓴다. 타이어 마찰이 아무리 높아도 이 벽에서는
            // 낮은 쪽이 이기게 만들려는 것이다.
            frictionCombine = PhysicsMaterialCombine.Minimum,
            bounceCombine = PhysicsMaterialCombine.Minimum
        };
        AssetDatabase.CreateAsset(material, PhysicsMaterialPath);
        AssetDatabase.SaveAssets();
        return material;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = System.IO.Path.GetFileName(path);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }
}
