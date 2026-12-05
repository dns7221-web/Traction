using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;

// 추가 생성(13일차): 뒷바퀴 둘레의 체인·고리·볼트를 본체 메시에서 떼어 내, 뒷바퀴를 따라 움직이는 오브젝트로 만든다.
//
// 왜 필요한가: 휠 콜라이더는 모델의 바퀴 자리에 놓여 있고(TractionBikeSetup.ApplyWheelPart·TryFitWheel), 서스펜션은 그
// 자리에서 아래로만 늘어난다. 서스펜션은 행정 중간에서 쉬도록 맞춰져 있어서, 출발선에 서 있기만 해도 뒷바퀴 메시가 본체 기준
// 6.1 cm 아래(Y −0.128 → −0.189)에 있다. 체인과 바퀴를 두른 고리는 본체 메시(_012)에 들어 있어 제자리에 남으므로, 플레이 중에는
// 체인 고리가 스프로킷보다 6 cm 위에 떠서 타이어 어깨에 걸렸다. 편집 모드에서는 바퀴가 모델 자리에 있어 보이지 않았다.
//
// 왜 차체를 낮추지 않았나: 휠 콜라이더를 6.1 cm 올리면 서 있는 자세는 모델과 같아지지만, 무게중심·바닥 높이가 바뀌어 그동안
// 맞춘 물리와 완주 테스트 기준이 흔들린다. 또 크게 눌리면 바퀴가 모델 자리보다 최대 8.4 cm 위로 올라가 펜더를 뚫는다. 지금은
// 완전히 눌려도 모델 자리까지라 그 문제가 없다. 그래서 물리는 두고, 보이는 부품이 바퀴를 따라가게 한다.
//
// 고르는 기준(바이크 루트 공간, m):
// - 씨앗: 측면(위아래·앞뒤)에서 본 범위가 뒷바퀴 축을 감싸고, 모든 정점이 축에서 바퀴 반지름의 2배 안에 있는 요소.
//   이 모델에서는 바퀴를 두른 고리(정점 164), 축 고리(64), 체인(112)이다. 본체 프레임도 축을 감싸지만 축에서 1.3 m까지
//   이어져 빠진다.
// - 볼트 등: 체인과 같은 쪽(스프로킷 쪽)에만 있고, 측면 범위가 씨앗들의 측면 범위 안에 완전히 들어오는 작은 요소.
//   고리에 박힌 볼트가 여기 들어온다. 엔진 덮개의 볼트는 체인 앞끝보다 앞에 있어 빠진다.
// 회전 중심: 체인 앞끝이 감고 있는 앞 스프로킷의 중심. 체인 앞끝에서 SprocketBand 안의 정점으로 위아래 폭을 재서, 그 절반을
// 스프로킷 반지름으로 본다(이 모델은 약 7.5 cm, 중심은 축 앞 약 41 cm).
//
// 실행: Tools → Traction → 바이크 설정 → Build Rear Wheel Follower → 씬 저장. 다시 돌려도 된다 — 예전 따라가기 오브젝트를 지우고, 체인 라인
// 보정(TractionRearChainLine)을 원본 메시에서 다시 건 뒤 나눈다.
public static class TractionRearWheelFollowerBuilder
{
    private const string FollowerName = "RearWheelFollower";
    // 나눈 본체 메시와 따라가는 메시의 이름 꼬리표.
    private const string BodySuffix = "_Body";
    private const string FollowSuffix = "_RearFollow";
    // 씨앗으로 볼 범위(바퀴 반지름 대비). TractionRearChainLine의 NearWheelOfRadius와 같은 값 — 체인이 1.7배, 프레임은 4.6배다.
    private const float NearWheelOfRadius = 2f;
    // 앞 스프로킷을 재는 구간(체인 앞끝에서 뒤로, m). 앞 스프로킷 지름(약 15 cm)만큼만 본다.
    private const float SprocketBand = 0.15f;

    // 본체 부품 하나에서 잰 것.
    private class BodyPart
    {
        public MeshFilter filter;
        public Mesh source;
        public Vector3[] rootVertices;
        public List<List<int>> components;
        public Bounds[] bounds;
        public float[] radialMax;
        public readonly List<int> selected = new List<int>();
    }

    [MenuItem("Tools/Traction/바이크 설정/Build Rear Wheel Follower", false, 57)]
    public static void BuildFromMenu()
    {
        GameObject picked = Selection.activeGameObject;
        TractionBikeController bike = picked != null ? picked.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null) bike = Object.FindFirstObjectByType<TractionBikeController>();
        if (bike == null)
        {
            Debug.LogError("[Traction] 씬에 바이크(TractionBikeController)가 없다.");
            return;
        }
        Build(bike);
    }

    // 체인 라인 보정 → 뒷바퀴 둘레 조각 고르기 → 본체와 따라가는 메시로 나누기 → 따라가기 오브젝트 만들기. 성공하면 true.
    internal static bool Build(TractionBikeController bike)
    {
        WheelCollider wheel = bike.RearWheel;
        MeshFilter wheelFilter = TractionRearChainLine.FindVisualFilter(bike, wheel);
        if (wheel == null || wheelFilter == null)
        {
            Debug.LogError("[Traction] 뒷바퀴 휠 콜라이더나 그것을 따라가는 모델 부품(TractionWheelVisual)을 찾지 못했다 — " +
                           "Use Model Parts As Wheels를 먼저 실행할 것.");
            return false;
        }
        Transform root = bike.transform;

        // 1) 예전 따라가기 오브젝트를 지우고, 나눴던 본체 메시를 원본으로 되돌린다. 그래야 체인 라인 보정이 원본에서 다시 시작하고,
        //    따라가는 조각이 두 번 옮겨지거나 두 벌 그려지지 않는다.
        foreach (TractionRearWheelFollower old in bike.GetComponentsInChildren<TractionRearWheelFollower>(true))
        {
            Undo.DestroyObjectImmediate(old.gameObject);
        }
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh != null && filter.sharedMesh.name.EndsWith(BodySuffix)) TractionRearChainLine.RestoreOriginal(filter, true);
        }

        // 2) 체인 라인 보정. 본체 메시가 원본 기준 _ChainLine 복사본으로 바뀐다.
        if (!TractionRearChainLine.Apply(bike)) return false;

        // 3) 모델 자세의 뒷바퀴 축(루트 공간). 편집 모드에서는 바퀴 부품이 모델에 들어 있던 자리 그대로다.
        // 바퀴 부품의 피벗을 쓴다 — 피벗이 축 위에 있고(12일차 FBX 확인), 플레이 중 TractionWheelVisual이 GetWorldPose 위치에
        // 놓는 것도 이 피벗이라, 따라가기 스크립트가 비교하는 점과 같다.
        Vector3 axle = root.InverseTransformPoint(wheelFilter.transform.position);
        float limit = wheel.radius * NearWheelOfRadius;

        // 4) 본체 부품마다 연결 요소를 나누고 루트 공간에서 잰다.
        HashSet<MeshFilter> wheelParts = new HashSet<MeshFilter>();
        foreach (TractionWheelVisual visual in bike.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            MeshFilter f = visual.GetComponent<MeshFilter>();
            if (f != null) wheelParts.Add(f);
        }
        List<BodyPart> parts = new List<BodyPart>();
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>(true))
        {
            if (wheelParts.Contains(filter) || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            parts.Add(Measure(filter, root, axle));
        }

        // 씨앗: 측면 범위가 축을 감싸고 바퀴 둘레 안에 있는 요소. 가장 앞으로 뻗은 씨앗이 체인이다.
        BodyPart chainPart = null;
        int chain = -1;
        bool anySeed = false;
        Rect profile = default;
        foreach (BodyPart part in parts)
        {
            for (int c = 0; c < part.components.Count; c++)
            {
                Bounds b = part.bounds[c];
                if (part.radialMax[c] > limit) continue;
                if (axle.y < b.min.y || axle.y > b.max.y || axle.z < b.min.z || axle.z > b.max.z) continue;

                part.selected.Add(c);
                Rect side = SideRect(b);
                profile = anySeed ? Union(profile, side) : side;
                anySeed = true;
                if (chainPart == null || b.max.z > chainPart.bounds[chain].max.z)
                {
                    chainPart = part;
                    chain = c;
                }
            }
        }
        if (!anySeed)
        {
            Debug.LogError("[Traction] 뒷바퀴 축을 감싸는 본체 조각(체인·고리)을 찾지 못했다. 바꾸지 않았다.");
            return false;
        }

        // 볼트 등: 체인과 같은 쪽에만 있고 측면 범위가 씨앗들 안에 완전히 들어오는 요소.
        float chainSide = Mathf.Sign(chainPart.bounds[chain].center.x - axle.x);
        int extras = 0;
        foreach (BodyPart part in parts)
        {
            for (int c = 0; c < part.components.Count; c++)
            {
                if (part.selected.Contains(c) || part.radialMax[c] > limit) continue;
                Bounds b = part.bounds[c];
                bool sameSide = chainSide < 0 ? b.max.x < axle.x : b.min.x > axle.x;
                if (!sameSide || !Contains(profile, SideRect(b))) continue;
                part.selected.Add(c);
                extras++;
            }
        }

        // 5) 회전 중심 = 앞 스프로킷 중심. 체인 앞끝에서 SprocketBand 안의 정점으로 위아래 폭을 잰다.
        Vector3 pivot = FrontSprocket(chainPart, chain);

        // 6) 따라가기 오브젝트. 바퀴 부품이 든 모델(프리팹 인스턴스)과 같은 부모 밑에 두어 바이크와 함께 움직이게 한다.
        GameObject modelRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(wheelFilter.gameObject);
        Transform parent = modelRoot != null && modelRoot.transform.parent != null ? modelRoot.transform.parent : root;
        GameObject follower = new GameObject(FollowerName);
        Undo.RegisterCreatedObjectUndo(follower, "Build Rear Wheel Follower");
        follower.transform.SetParent(parent, false);
        follower.transform.SetPositionAndRotation(root.TransformPoint(pivot), root.rotation);
        follower.layer = wheelFilter.gameObject.layer;

        List<string> report = new List<string>();
        foreach (BodyPart part in parts)
        {
            if (part.selected.Count == 0) continue;
            bool[] keep = new bool[part.rootVertices.Length];
            int vertexCount = 0;
            foreach (int c in part.selected)
            {
                foreach (int v in part.components[c]) keep[v] = true;
                vertexCount += part.components[c].Count;
            }
            bool[] rest = new bool[keep.Length];
            for (int v = 0; v < keep.Length; v++) rest[v] = !keep[v];

            Mesh original = TractionRearChainLine.OriginalMesh(part.filter);
            string baseName = original != null ? original.name : part.source.name;

            // 따라가는 메시는 따라가기 오브젝트 공간으로 굽는다 — 본체 부품의 회전·축마다 다른 스케일이 섞이지 않게,
            // 회전 중심이 원점이고 루트와 같은 방향인 깨끗한 공간에서 돌리려는 것이다.
            Matrix4x4 toFollower = follower.transform.worldToLocalMatrix * part.filter.transform.localToWorldMatrix;
            Mesh followMesh = TractionRearChainLine.SaveMesh(Extract(part.source, keep, toFollower, baseName + FollowSuffix),
                                                             $"{TractionRearChainLine.MeshFolder}/{baseName}{FollowSuffix}.asset");
            Mesh bodyMesh = TractionRearChainLine.SaveMesh(Extract(part.source, rest, Matrix4x4.identity, baseName + BodySuffix),
                                                           $"{TractionRearChainLine.MeshFolder}/{baseName}{BodySuffix}.asset");

            Undo.RecordObject(part.filter, "Build Rear Wheel Follower");
            part.filter.sharedMesh = bodyMesh;
            EditorUtility.SetDirty(part.filter);
            PrefabUtility.RecordPrefabInstancePropertyModifications(part.filter);

            // 부품마다 자식 하나. 재질 칸(서브메시)은 원래 부품과 같은 순서라 렌더러 설정을 그대로 복사한다.
            GameObject piece = new GameObject(part.filter.name);
            Undo.RegisterCreatedObjectUndo(piece, "Build Rear Wheel Follower");
            piece.transform.SetParent(follower.transform, false);
            piece.layer = part.filter.gameObject.layer;
            piece.AddComponent<MeshFilter>().sharedMesh = followMesh;
            MeshRenderer renderer = piece.AddComponent<MeshRenderer>();
            MeshRenderer sourceRenderer = part.filter.GetComponent<MeshRenderer>();
            if (sourceRenderer != null && ComponentUtility.CopyComponent(sourceRenderer)) ComponentUtility.PasteComponentValues(renderer);

            report.Add($"'{baseName}' 조각 {part.selected.Count}개(정점 {vertexCount})");
        }

        // 7) 따라가기 스크립트. 모델 축 자리를 부모 공간으로 넘긴다.
        TractionRearWheelFollower follow = follower.AddComponent<TractionRearWheelFollower>();
        follow.Configure(wheel, parent.InverseTransformPoint(root.TransformPoint(axle)));
        EditorUtility.SetDirty(follow);
        EditorSceneManager.MarkSceneDirty(bike.gameObject.scene);

        Vector3 arm = axle - pivot;
        Debug.Log($"[Traction] 뒷바퀴 따라가기 — {string.Join(", ", report)} (볼트 등 {extras}개 포함). " +
                  $"회전 중심(앞 스프로킷): 축 앞 {-arm.z * 100f:0.0} cm, 위 {-arm.y * 100f:0.0} cm, 팔 {new Vector2(arm.y, arm.z).magnitude * 100f:0.0} cm. 씬을 저장할 것.");
        return true;
    }

    // 본체 부품 하나를 연결 요소로 나누고, 요소마다 루트 공간 범위와 뒷바퀴 축에서의 최대 거리(측면 기준)를 잰다.
    private static BodyPart Measure(MeshFilter filter, Transform root, Vector3 axle)
    {
        BodyPart part = new BodyPart { filter = filter, source = filter.sharedMesh };
        Vector3[] local = part.source.vertices;
        Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
        part.rootVertices = new Vector3[local.Length];
        for (int v = 0; v < local.Length; v++) part.rootVertices[v] = toRoot.MultiplyPoint3x4(local[v]);

        part.components = TractionRearChainLine.FindComponents(local, part.source.triangles);
        part.bounds = new Bounds[part.components.Count];
        part.radialMax = new float[part.components.Count];
        for (int c = 0; c < part.components.Count; c++)
        {
            List<int> comp = part.components[c];
            Bounds b = new Bounds(part.rootVertices[comp[0]], Vector3.zero);
            float r = 0f;
            foreach (int v in comp)
            {
                Vector3 p = part.rootVertices[v];
                b.Encapsulate(p);
                r = Mathf.Max(r, new Vector2(p.y - axle.y, p.z - axle.z).magnitude);
            }
            part.bounds[c] = b;
            part.radialMax[c] = r;
        }
        return part;
    }

    // 체인 앞끝이 감은 앞 스프로킷의 중심(루트 공간). 앞끝에서 SprocketBand 안의 정점으로 위아래 폭을 재서, 그 절반을
    // 반지름으로 보고 앞끝에서 반지름만큼 뒤를 중심으로 잡는다. 좌우 위치는 그 정점들의 평균(체인 줄 위)이다.
    private static Vector3 FrontSprocket(BodyPart part, int chain)
    {
        float tip = part.bounds[chain].max.z;
        float yMin = float.MaxValue, yMax = float.MinValue, xSum = 0f;
        int n = 0;
        foreach (int v in part.components[chain])
        {
            Vector3 p = part.rootVertices[v];
            if (p.z < tip - SprocketBand) continue;
            yMin = Mathf.Min(yMin, p.y);
            yMax = Mathf.Max(yMax, p.y);
            xSum += p.x;
            n++;
        }
        float radius = (yMax - yMin) * 0.5f;
        return new Vector3(xSum / n, (yMin + yMax) * 0.5f, tip - radius);
    }

    // 고른 정점(keep)만 남긴 새 메시. 재질 칸(서브메시) 구성은 그대로 두고, 남는 정점만 앞으로 당겨 번호를 다시 매긴다.
    // transform으로 정점·노멀·탄젠트를 다른 공간으로 옮긴다(단위 행렬이면 그대로). 노멀은 축마다 스케일이 다를 수 있어
    // 역전치 행렬로 옮긴다.
    private static Mesh Extract(Mesh source, bool[] keep, Matrix4x4 transform, string name)
    {
        Vector3[] vertices = source.vertices;
        Vector3[] normals = source.normals;
        Vector4[] tangents = source.tangents;
        Color[] colors = source.colors;
        Matrix4x4 normalMatrix = transform.inverse.transpose;

        int[] remap = new int[vertices.Length];
        List<Vector3> outVertices = new List<Vector3>();
        List<Vector3> outNormals = new List<Vector3>();
        List<Vector4> outTangents = new List<Vector4>();
        List<Color> outColors = new List<Color>();
        for (int v = 0; v < vertices.Length; v++)
        {
            remap[v] = -1;
            if (!keep[v]) continue;
            remap[v] = outVertices.Count;
            outVertices.Add(transform.MultiplyPoint3x4(vertices[v]));
            if (normals.Length == vertices.Length) outNormals.Add(normalMatrix.MultiplyVector(normals[v]).normalized);
            if (tangents.Length == vertices.Length)
            {
                Vector3 t = transform.MultiplyVector(tangents[v]).normalized;
                outTangents.Add(new Vector4(t.x, t.y, t.z, tangents[v].w));
            }
            if (colors.Length == vertices.Length) outColors.Add(colors[v]);
        }

        Mesh mesh = new Mesh { name = name };
        mesh.indexFormat = outVertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(outVertices);
        if (outNormals.Count == outVertices.Count) mesh.SetNormals(outNormals);
        if (outTangents.Count == outVertices.Count) mesh.SetTangents(outTangents);
        if (outColors.Count == outVertices.Count) mesh.SetColors(outColors);

        // UV 채널 0~3. 채널마다 있으면 같은 순서로 옮긴다.
        List<Vector4> uv = new List<Vector4>();
        List<Vector4> outUv = new List<Vector4>();
        for (int channel = 0; channel < 4; channel++)
        {
            source.GetUVs(channel, uv);
            if (uv.Count != vertices.Length) continue;
            outUv.Clear();
            for (int v = 0; v < vertices.Length; v++)
            {
                if (keep[v]) outUv.Add(uv[v]);
            }
            mesh.SetUVs(channel, outUv);
        }

        // 연결 요소 단위로 골랐으므로 삼각형의 세 정점은 함께 남거나 함께 빠진다.
        mesh.subMeshCount = source.subMeshCount;
        List<int> triangles = new List<int>();
        for (int s = 0; s < source.subMeshCount; s++)
        {
            int[] src = source.GetTriangles(s);
            triangles.Clear();
            for (int t = 0; t < src.Length; t += 3)
            {
                if (remap[src[t]] < 0 || remap[src[t + 1]] < 0 || remap[src[t + 2]] < 0) continue;
                triangles.Add(remap[src[t]]);
                triangles.Add(remap[src[t + 1]]);
                triangles.Add(remap[src[t + 2]]);
            }
            mesh.SetTriangles(triangles, s);
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    // 측면(앞뒤 z, 위아래 y) 범위. Rect의 x = z, y = y.
    private static Rect SideRect(Bounds b) => Rect.MinMaxRect(b.min.z, b.min.y, b.max.z, b.max.y);

    private static Rect Union(Rect a, Rect b) =>
        Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin), Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));

    private static bool Contains(Rect outer, Rect inner) =>
        inner.xMin >= outer.xMin && inner.xMax <= outer.xMax && inner.yMin >= outer.yMin && inner.yMax <= outer.yMax;
}
