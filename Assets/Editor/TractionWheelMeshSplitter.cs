using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// Cuts the wheels out of a bike model that was exported as one merged mesh.
//
// This Sketchfab bike arrives as six meshes, but they are not parts: five of them sit at exactly
// 65,532 vertices, just under the 16-bit index limit, and each spans nearly the whole length of the
// bike. The exporter split by vertex count, not by component. So there is no wheel object to spin.
//
// The wheels are found by connectivity, then placed by position. Testing triangles one at a time
// against a cylinder around the axle cannot work here: the fork legs and swingarm pass through the
// same space the tyre occupies, so no cylinder holds one without the other. Widen it and the
// suspension turns with the wheel; narrow it and the outer tyres stay behind on the chassis.
// Grouping triangles into connected islands first fixes that, because a tyre is not welded to the
// fork that carries it. Each island is then judged as a whole by where its centre of mass sits,
// so a fork leg reaching into the wheel still has its bulk outside and lands on the chassis.
//
// Re-runnable: the source geometry is always read back from the imported asset rather than from
// whatever the scene currently shows, so running again works from the original mesh instead of
// eating away at an already-cut one.
public static class TractionWheelMeshSplitter
{
    private const string OutputFolder = "Assets/Project/Object/Generated";

    // Both tolerances describe where an ISLAND'S CENTRE may sit, not where its triangles may reach,
    // which is why they can be loose without dragging the suspension along. A tyre ring and a hub
    // both have their centre of mass on the axle; a fork leg has its centre well up the leg.
    private const float RadialTolerance = 0.5f;
    // Generous, because this bike splits each wheel into two tyre discs either side of a hub, and
    // each disc's centre sits well off the wheel's own plane.
    private const float HalfWidthFromRadius = 0.9f;
    // Used only by the per-triangle fallback, and much tighter. The island test can afford to be
    // generous because it judges whole parts; the triangle test cannot, because the fork legs and
    // brake parts run right through the wheel and each of their triangles looks local to it.
    private const float LooseHalfWidthFromRadius = 0.35f;

    [MenuItem("Tools/Traction/옛 도구/Split Wheels From Mesh", false, 60)]
    public static void SplitWheels()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null)
        {
            Debug.LogError("[Traction] 바이크 리그(TractionBikeController가 붙은 오브젝트)를 선택하고 실행할 것.");
            return;
        }

        Transform root = bike.transform;
        Transform visual = root.Find("Visual");
        if (visual == null)
        {
            Debug.LogError("[Traction] 'Visual' 자식을 찾을 수 없다. Build Bike Physics Rig로 만든 리그인지 확인할 것.");
            return;
        }

        WheelCollider front = FindWheel(root, "WheelFront");
        WheelCollider rear = FindWheel(root, "WheelRear");
        if (front == null || rear == null)
        {
            Debug.LogError("[Traction] WheelFront / WheelRear를 찾을 수 없다.");
            return;
        }

        Directory.CreateDirectory(OutputFolder);

        WheelRegion frontRegion = WheelRegion.From(front, root);
        WheelRegion rearRegion = WheelRegion.From(rear, root);

        List<CombinedMesh> frontParts = new List<CombinedMesh>();
        List<CombinedMesh> rearParts = new List<CombinedMesh>();
        Material sharedMaterial = null;
        int strippedMeshes = 0;

        foreach (MeshFilter filter in visual.GetComponentsInChildren<MeshFilter>())
        {
            Mesh source = ResolveOriginalMesh(filter);
            if (source == null) continue;

            if (!source.isReadable)
            {
                Debug.LogError($"[Traction] '{source.name}'가 읽기 불가다. " +
                               "모델 임포트 설정에서 Read/Write를 켜고 다시 실행할 것.");
                return;
            }

            Renderer renderer = filter.GetComponent<Renderer>();
            if (sharedMaterial == null && renderer != null) sharedMaterial = renderer.sharedMaterial;

            // Both spaces are needed: the chassis mesh keeps its own local vertices so the existing
            // parent chain still positions it, while the wheel mesh is rebaked into the bike root's
            // space because it is about to be driven by the wheel collider's world pose.
            Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;

            MeshSplit split = SplitMesh(source, toRoot, frontRegion, rearRegion);
            if (split.FrontTriangles.Count == 0 && split.RearTriangles.Count == 0)
            {
                Undo.RecordObject(filter, "Split Wheels From Mesh");
                filter.sharedMesh = source;
                continue;
            }

            Mesh chassis = BuildMesh(source, split.BodyTriangles, Matrix4x4.identity, Vector3.zero,
                                     $"{source.name}_Chassis");
            SaveMesh(chassis, $"{OutputFolder}/{chassis.name}.asset");
            Undo.RecordObject(filter, "Split Wheels From Mesh");
            filter.sharedMesh = chassis;
            strippedMeshes++;

            if (split.FrontTriangles.Count > 0)
            {
                frontParts.Add(new CombinedMesh(source, split.FrontTriangles, toRoot, frontRegion.Center));
            }
            if (split.RearTriangles.Count > 0)
            {
                rearParts.Add(new CombinedMesh(source, split.RearTriangles, toRoot, rearRegion.Center));
            }
        }

        int frontTris = CreateWheelVisual(root, front, frontParts, sharedMaterial, "WheelFrontVisual");
        int rearTris = CreateWheelVisual(root, rear, rearParts, sharedMaterial, "WheelRearVisual");

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"[Traction] 바퀴 분리 완료. 앞 {frontTris} / 뒤 {rearTris} 삼각형, " +
                  $"차체 메시 {strippedMeshes}개 재생성. " +
                  "포크가 같이 돌면 RadialTolerance를, 타이어가 안 돌면 HalfWidthFromRadius를 조정할 것.");
    }

    private static WheelCollider FindWheel(Transform root, string name)
    {
        foreach (WheelCollider wheel in root.GetComponentsInChildren<WheelCollider>())
        {
            if (wheel.name == name) return wheel;
        }
        return null;
    }

    // The imported mesh, not the one currently assigned, which may already be a cut-down version
    // from a previous run.
    private static Mesh ResolveOriginalMesh(MeshFilter filter)
    {
        MeshFilter source = PrefabUtility.GetCorrespondingObjectFromSource(filter);
        if (source != null && source.sharedMesh != null) return source.sharedMesh;
        return filter.sharedMesh;
    }

    private static MeshSplit SplitMesh(Mesh source, Matrix4x4 toRoot, WheelRegion front, WheelRegion rear)
    {
        if (source.subMeshCount > 1)
        {
            Debug.LogWarning($"[Traction] '{source.name}'에 서브메시가 {source.subMeshCount}개다. 첫 번째만 처리한다.");
        }

        Vector3[] vertices = source.vertices;
        int[] indices = source.triangles;
        MeshSplit split = new MeshSplit();

        int[] islands = FindIslands(vertices, indices, out int islandCount);

        Vector3[] islandSum = new Vector3[islandCount];
        Vector3[] islandMin = new Vector3[islandCount];
        Vector3[] islandMax = new Vector3[islandCount];
        int[] islandTris = new int[islandCount];
        for (int i = 0; i < islandCount; i++)
        {
            islandMin[i] = Vector3.positiveInfinity;
            islandMax[i] = Vector3.negativeInfinity;
        }

        for (int i = 0; i < indices.Length; i += 3)
        {
            int island = islands[i / 3];
            Vector3 centroid = toRoot.MultiplyPoint3x4(
                (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3f);
            islandSum[island] += centroid;
            islandMin[island] = Vector3.Min(islandMin[island], centroid);
            islandMax[island] = Vector3.Max(islandMax[island], centroid);
            islandTris[island]++;
        }

        // -1 means "too big to judge as a unit, fall back to per-triangle".
        //
        // Connectivity alone is not enough either, because it fails the opposite way: on this model
        // the tyres are welded to the frame, so the whole bike comes back as one island whose centre
        // is nowhere near an axle, and every tyre triangle lands on the chassis. That is what left
        // the rims turning inside stationary tyres.
        //
        // So the island test is only trusted for islands small enough to actually BE a wheel part.
        // Anything spanning more than a wheel's width falls back to the cylinder test on its own
        // triangles, which is imprecise but recovers the tyre from a welded mesh.
        float unitLimit = front.WheelRadius * 2.2f;
        int[] verdict = new int[islandCount];
        for (int island = 0; island < islandCount; island++)
        {
            if (islandTris[island] == 0) continue;

            Vector3 size = islandMax[island] - islandMin[island];
            if (Mathf.Max(size.x, Mathf.Max(size.y, size.z)) > unitLimit)
            {
                verdict[island] = -1;
                continue;
            }

            Vector3 centre = islandSum[island] / islandTris[island];
            verdict[island] = front.Contains(centre) ? 1 : rear.Contains(centre) ? 2 : 0;
        }

        for (int i = 0; i < indices.Length; i += 3)
        {
            int result = verdict[islands[i / 3]];
            if (result < 0)
            {
                Vector3 centroid = toRoot.MultiplyPoint3x4(
                    (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3f);
                result = front.ContainsLoose(centroid) ? 1 : rear.ContainsLoose(centroid) ? 2 : 0;
            }

            switch (result)
            {
                case 1: split.FrontTriangles.Add(i); break;
                case 2: split.RearTriangles.Add(i); break;
                default: split.BodyTriangles.Add(i); break;
            }
        }

        return split;
    }

    // Union-find over triangles that share a vertex POSITION. Welding by position rather than by
    // index matters: exporters duplicate vertices wherever a UV seam or a hard edge runs, so one
    // physical shell arrives as several index-wise disconnected pieces.
    private static int[] FindIslands(Vector3[] vertices, int[] indices, out int islandCount)
    {
        Dictionary<Vector3Int, int> welded = new Dictionary<Vector3Int, int>(vertices.Length);
        int[] vertexGroup = new int[vertices.Length];
        for (int v = 0; v < vertices.Length; v++)
        {
            // Quantised to 0.1mm. Exact float equality would miss duplicated seam vertices, which
            // differ in the last bit or two.
            Vector3Int key = new Vector3Int(
                Mathf.RoundToInt(vertices[v].x * 10000f),
                Mathf.RoundToInt(vertices[v].y * 10000f),
                Mathf.RoundToInt(vertices[v].z * 10000f));
            if (!welded.TryGetValue(key, out int group))
            {
                group = welded.Count;
                welded[key] = group;
            }
            vertexGroup[v] = group;
        }

        int[] parent = new int[welded.Count];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;

        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = vertexGroup[indices[i]];
            Union(parent, a, vertexGroup[indices[i + 1]]);
            Union(parent, a, vertexGroup[indices[i + 2]]);
        }

        Dictionary<int, int> compact = new Dictionary<int, int>();
        int[] triangleIsland = new int[indices.Length / 3];
        for (int t = 0; t < triangleIsland.Length; t++)
        {
            int rootGroup = Find(parent, vertexGroup[indices[t * 3]]);
            if (!compact.TryGetValue(rootGroup, out int id))
            {
                id = compact.Count;
                compact[rootGroup] = id;
            }
            triangleIsland[t] = id;
        }

        islandCount = compact.Count;
        return triangleIsland;
    }

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }
        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int rootA = Find(parent, a);
        int rootB = Find(parent, b);
        if (rootA != rootB) parent[rootB] = rootA;
    }

    private static Mesh BuildMesh(Mesh source, List<int> triangleStarts, Matrix4x4 transform,
                                  Vector3 offset, string name)
    {
        Vector3[] srcVertices = source.vertices;
        Vector3[] srcNormals = source.normals;
        Vector4[] srcTangents = source.tangents;
        Vector2[] srcUv = source.uv;
        Vector2[] srcUv2 = source.uv2;

        bool bake = transform != Matrix4x4.identity || offset != Vector3.zero;

        Dictionary<int, int> remap = new Dictionary<int, int>();
        List<Vector3> vertices = new List<Vector3>();
        List<Vector3> normals = new List<Vector3>();
        List<Vector4> tangents = new List<Vector4>();
        List<Vector2> uv = new List<Vector2>();
        List<Vector2> uv2 = new List<Vector2>();
        List<int> triangles = new List<int>(triangleStarts.Count * 3);

        int[] allIndices = source.triangles;
        foreach (int start in triangleStarts)
        {
            for (int k = 0; k < 3; k++)
            {
                int original = allIndices[start + k];
                if (!remap.TryGetValue(original, out int mapped))
                {
                    mapped = vertices.Count;
                    remap[original] = mapped;

                    Vector3 position = srcVertices[original];
                    if (bake) position = transform.MultiplyPoint3x4(position) - offset;
                    vertices.Add(position);

                    if (srcNormals.Length > 0)
                    {
                        Vector3 normal = srcNormals[original];
                        if (bake) normal = transform.MultiplyVector(normal).normalized;
                        normals.Add(normal);
                    }
                    if (srcTangents.Length > 0)
                    {
                        Vector4 tangent = srcTangents[original];
                        if (bake)
                        {
                            Vector3 rotated = transform.MultiplyVector(
                                new Vector3(tangent.x, tangent.y, tangent.z)).normalized;
                            tangent = new Vector4(rotated.x, rotated.y, rotated.z, tangent.w);
                        }
                        tangents.Add(tangent);
                    }
                    if (srcUv.Length > 0) uv.Add(srcUv[original]);
                    if (srcUv2.Length > 0) uv2.Add(srcUv2[original]);
                }
                triangles.Add(mapped);
            }
        }

        Mesh mesh = new Mesh { name = name };
        // These chunks already sit at the 16-bit ceiling, and a merged wheel pulls from several.
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        if (normals.Count == vertices.Count) mesh.SetNormals(normals);
        if (tangents.Count == vertices.Count) mesh.SetTangents(tangents);
        if (uv.Count == vertices.Count) mesh.SetUVs(0, uv);
        if (uv2.Count == vertices.Count) mesh.SetUVs(1, uv2);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static int CreateWheelVisual(Transform root, WheelCollider wheel, List<CombinedMesh> parts,
                                         Material material, string name)
    {
        Transform existing = root.Find(name);
        if (existing != null) Undo.DestroyObjectImmediate(existing.gameObject);

        if (parts.Count == 0) return 0;

        List<CombineInstance> combines = new List<CombineInstance>();
        int triangleCount = 0;
        foreach (CombinedMesh part in parts)
        {
            Mesh piece = BuildMesh(part.Source, part.Triangles, part.ToRoot, part.Center, $"{name}_part");
            combines.Add(new CombineInstance { mesh = piece, transform = Matrix4x4.identity });
            triangleCount += part.Triangles.Count;
        }

        Mesh merged = new Mesh { name = name };
        merged.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        merged.CombineMeshes(combines.ToArray(), true, false);
        merged.RecalculateBounds();
        SaveMesh(merged, $"{OutputFolder}/{name}.asset");

        GameObject go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Split Wheels From Mesh");
        // Parented to the bike root, not to the wheel collider: TractionWheelVisual writes a world
        // pose every frame, and a parent that also moves would apply the suspension travel twice.
        go.transform.SetParent(root, false);
        // Placed at the axle immediately. The mesh is baked centred on the axle, so a wheel left at
        // the parent's origin sits on the ground mid-bike, and the runtime component only moves it
        // in LateUpdate, which never runs while the scene is merely being edited.
        go.transform.SetPositionAndRotation(wheel.transform.TransformPoint(wheel.center),
                                            wheel.transform.rotation);
        go.AddComponent<MeshFilter>().sharedMesh = merged;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;

        TractionWheelVisual visual = go.AddComponent<TractionWheelVisual>();
        SerializedObject so = new SerializedObject(visual);
        so.FindProperty("wheel").objectReferenceValue = wheel;
        so.ApplyModifiedProperties();

        return triangleCount;
    }

    private static void SaveMesh(Mesh mesh, string path)
    {
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            // Overwritten in place so MeshFilter references survive a re-run.
            EditorUtility.CopySerialized(mesh, existing);
            EditorUtility.SetDirty(existing);
        }
        else
        {
            AssetDatabase.CreateAsset(mesh, path);
        }
    }

    // A cylinder around one wheel's axle, in the bike root's space.
    private readonly struct WheelRegion
    {
        public readonly Vector3 Center;
        public readonly float WheelRadius;
        private readonly float radiusSqr;
        private readonly float halfWidth;

        private WheelRegion(Vector3 center, float wheelRadius, float radius, float halfWidth)
        {
            Center = center;
            WheelRadius = wheelRadius;
            radiusSqr = radius * radius;
            this.halfWidth = halfWidth;
        }

        public static WheelRegion From(WheelCollider wheel, Transform root)
        {
            Vector3 center = root.InverseTransformPoint(wheel.transform.TransformPoint(wheel.center));
            return new WheelRegion(center, wheel.radius, wheel.radius * RadialTolerance,
                                   wheel.radius * HalfWidthFromRadius);
        }

        // For island centres, which sit on the axle for anything that is genuinely part of a wheel.
        public bool Contains(Vector3 point)
        {
            Vector3 d = point - Center;
            // The axle runs along the bike's local X; the wheel spins about it.
            if (Mathf.Abs(d.x) > halfWidth) return false;
            return d.y * d.y + d.z * d.z <= radiusSqr;
        }

        // For individual triangles of a welded island, where the tread reaches the full radius and
        // the tight island threshold would shave the tyre off.
        public bool ContainsLoose(Vector3 point)
        {
            Vector3 d = point - Center;
            if (Mathf.Abs(d.x) > WheelRadius * LooseHalfWidthFromRadius) return false;
            float limit = WheelRadius * 1.02f;
            return d.y * d.y + d.z * d.z <= limit * limit;
        }
    }

    private readonly struct CombinedMesh
    {
        public readonly Mesh Source;
        public readonly List<int> Triangles;
        public readonly Matrix4x4 ToRoot;
        public readonly Vector3 Center;

        public CombinedMesh(Mesh source, List<int> triangles, Matrix4x4 toRoot, Vector3 center)
        {
            Source = source;
            Triangles = triangles;
            ToRoot = toRoot;
            Center = center;
        }
    }

    // Triangle start indices into Mesh.triangles, bucketed by what they turned out to be part of.
    private class MeshSplit
    {
        public readonly List<int> BodyTriangles = new List<int>();
        public readonly List<int> FrontTriangles = new List<int>();
        public readonly List<int> RearTriangles = new List<int>();
    }
}
