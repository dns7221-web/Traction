using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// 추가 생성(12일차): 뒷바퀴 옆면 밖으로 튀어나온 스프로킷(체인 톱니)과, 그것과 맞물린 본체 쪽 체인을 타이어 옆면 안쪽으로 밀어 넣는다.
//
// 이 모델(SuperMotors_9_)의 뒷바퀴 메시에는 왼쪽 옆면에 스프로킷 고리 1개, 톱니 64개, 볼트 18개가 같이 들어 있다.
// 광폭 타이어 옆면보다 2~3 cm 바깥으로 나와 있어서 뒤에서 보면 타이어 옆에 흰 세로줄처럼 보였다. 피벗·축·방향은
// 정상이었으므로 코드가 아니라 메시 모양의 문제다.
// 수정: 본체 메시(_012)에도 같은 선상에 체인 고리, 축을 감싸는 고리, 볼트가 있다. 바퀴 스프로킷만 옮기면 체인과의 맞물림이
// 어긋나고 체인만 바깥에 남는다. 그래서 본체 쪽 조각도 바퀴와 같은 거리만큼 옮긴다.
//
// 원본 FBX는 건드리지 않는다. 메시를 복사해 해당 조각의 정점만 축 방향으로 옮긴 뒤 별도 에셋으로 저장하고, 씬의 MeshFilter가
// 그 복사본을 쓰게 한다(프리팹 인스턴스 오버라이드). 앞바퀴에는 걸지 않는다 — 앞바퀴의 브레이크 디스크도 타이어 밖에 있지만
// 포크 옆에 붙어 있는 게 정상이고, 같은 기준으로 고르면 디스크까지 안으로 들어간다.
//
// 조각 고르는 기준(전부 뒷바퀴 메시의 로컬 공간에서 잰다):
// - 바퀴: 메시를 연결 요소로 나누고, 가장 큰 요소(타이어)의 축 방향 폭을 기준면으로 삼는다. 중심면 한쪽에만 있으면서
//   기준면 밖으로 나간 요소가 대상이다(허브·림처럼 양쪽에 걸친 요소는 빠진다). 같은 쪽 대상은 같은 거리만큼 옮긴다 —
//   요소마다 따로 옮기면 고리와 톱니의 맞물림이 어긋난다.
// - 본체 등 나머지 부품: 모든 정점이 뒷바퀴 축에서 반지름의 2배 안에 있고(바퀴 둘레 조각), 기준면 밖으로 나갔고, 옮긴 뒤에도
//   반대쪽 타이어 옆면을 넘지 않는 요소가 대상이다. 옮기는 거리는 바퀴 스프로킷과 같다 — 고리·체인·볼트가 한 덩어리로
//   정렬을 유지해야 맞물림이 어긋나지 않는다. 본체 몸통처럼 바퀴 둘레를 벗어나 이어진 큰 요소는 건드리지 않는다.
//   수정: 처음에는 "한쪽에만 있고, 축에서 반지름 1.1배 안까지 들어오는 요소"로 골랐다. 그랬더니 축을 두른 큰 고리(중심면
//   양쪽에 조금씩 걸침, 1.1 cm 튀어나옴)와 체인 앞쪽 볼트 4개(축에서 30~34 cm, 0.6~2.1 cm)가 빠져서 살짝 튀어나온 채 남았다.
//
// 실행: Tools → Traction → Inset Rear Sprocket → 씬 저장. Use Model Parts As Wheels는 원본 메시로 되돌리므로 끝에서 이 보정을
// 다시 부른다.
public static class TractionWheelSprocketInset
{
    private const string MeshFolder = "Assets/Project/Meshes";
    // 옮긴 뒤 가장 바깥 조각을 타이어 옆면보다 이만큼(반지름 대비) 더 안쪽에 둔다.
    // 수정: 0.01 → 0.1(약 2.9 cm). 1%는 겹쳐 깜빡이는 것(z-fighting)만 막는 값이라, 바퀴 톱니 고리가 옆면에서 3 mm밖에
    // 안 들어가 옆에서 보면 옆면에 붙어 튀어나온 것처럼 보였다. 옆에서 봤을 때 확실히 안으로 들어가 보이는 깊이로 늘렸다.
    private const float MarginOfRadius = 0.1f;
    // 본체 조각을 "뒷바퀴 둘레 조각"으로 볼 범위(반지름 대비). 요소의 모든 정점이 축에서 이 거리 안에 있어야 한다.
    // 수정: 1.1(가장 가까운 점 기준) → 2.0(가장 먼 점 기준). 엔진까지 이어지는 체인이 1.8배, 본체 몸통은 5배라 그 사이로 잡았다.
    private const float NearWheelOfRadius = 2f;

    [MenuItem("Tools/Traction/Inset Rear Sprocket")]
    public static void ApplyToSelection()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null) bike = Object.FindFirstObjectByType<TractionBikeController>();
        if (bike == null)
        {
            Debug.LogError("[Traction] 씬에 바이크(TractionBikeController)가 없다.");
            return;
        }
        Apply(bike);
    }

    // 뒷바퀴와 그 옆 본체 조각을 보정한 복사본으로 바꾼다. 바꿨거나 바꿀 것이 없으면 true.
    internal static bool Apply(TractionBikeController bike)
    {
        WheelCollider wheel = bike.RearWheel;
        MeshFilter wheelFilter = FindVisualFilter(bike, wheel);
        if (wheel == null || wheelFilter == null)
        {
            Debug.LogError("[Traction] 뒷바퀴 휠 콜라이더나 그것을 따라가는 모델 부품(TractionWheelVisual)을 찾지 못했다 — " +
                           "Use Model Parts As Wheels를 먼저 실행할 것.");
            return false;
        }

        Mesh wheelSource = OriginalMesh(wheelFilter);
        if (!IsUsable(wheelSource)) return false;

        // 메시 로컬 공간의 바퀴 축. 휠 콜라이더의 오른쪽(차축 방향)을 부품 로컬로 옮긴다.
        // InverseTransformDirection은 스케일을 무시하고 회전만 되돌려서 방향 벡터에 맞다.
        Vector3 axle = wheelFilter.transform.InverseTransformDirection(wheel.transform.right).normalized;
        Vector3 center = wheelSource.bounds.center;
        Vector3[] wheelVertices = wheelSource.vertices;
        List<List<int>> wheelComponents = FindComponents(wheelVertices, wheelSource.triangles);
        Measure(wheelVertices, wheelComponents, Matrix4x4.identity, center, axle,
                out float[] axialMin, out float[] axialMax, out _, out float radius);

        // 가장 큰 요소가 타이어다(이 모델은 정점 1944개, 나머지는 400개 이하).
        int tire = 0;
        for (int c = 1; c < wheelComponents.Count; c++)
        {
            if (wheelComponents[c].Count > wheelComponents[tire].Count) tire = c;
        }

        // 안전 검사: 타이어로 잡은 요소가 중심면 양쪽에 걸쳐 있어야 한다. 위치 묶기가 실패해 타이어가 반쪽씩 갈라져 잡히면
        // 한쪽 반이 "한쪽에만 있는 조각"으로 분류돼 같이 옮겨진다 — 그 경우 아무것도 바꾸지 않고 멈춘다.
        if (axialMin[tire] >= 0f || axialMax[tire] <= 0f)
        {
            Debug.LogError($"[Traction] '{wheelSource.name}'에서 타이어를 하나의 조각으로 찾지 못했다(가장 큰 조각이 한쪽에만 있다). 바꾸지 않았다.");
            return false;
        }

        float margin = radius * MarginOfRadius;
        float[] faces = { axialMax[tire], axialMin[tire] };   // [0] = +축 쪽 옆면, [1] = −축 쪽 옆면
        float[] shifts = new float[2];
        List<string> report = new List<string>();

        // 1) 바퀴 메시. 양쪽(+축 / −축)을 따로 본다. side = +1이면 +축 쪽으로 튀어나온 조각을 −축 방향으로 옮긴다.
        int wheelMoved = 0;
        for (int s = 0; s < 2; s++)
        {
            int side = s == 0 ? 1 : -1;
            List<int> targets = new List<int>();
            float farthest = 0f;
            for (int c = 0; c < wheelComponents.Count; c++)
            {
                if (!IsOutside(axialMin[c], axialMax[c], faces[s], side)) continue;
                targets.Add(c);
                farthest = Mathf.Max(farthest, (Outer(axialMin[c], axialMax[c], side) - faces[s]) * side);
            }
            if (targets.Count == 0) continue;

            shifts[s] = farthest + margin;
            wheelMoved += Shift(wheelVertices, wheelComponents, targets, -side * shifts[s] * axle);
        }

        if (wheelMoved == 0)
        {
            Debug.Log($"[Traction] 뒷바퀴 '{wheelSource.name}'에 타이어 밖으로 튀어나온 조각이 없다. 바꾸지 않았다.");
            return true;
        }
        AssignCopy(wheelFilter, wheelSource, wheelVertices);
        report.Add($"뒷바퀴 '{wheelSource.name}' 조각 {wheelMoved}개");

        // 2) 본체 등 나머지 부품. 바퀴를 옮긴 쪽만, 바퀴와 같은 거리만큼 옮긴다.
        HashSet<MeshFilter> wheelParts = new HashSet<MeshFilter>();
        foreach (TractionWheelVisual visual in bike.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            MeshFilter f = visual.GetComponent<MeshFilter>();
            if (f != null) wheelParts.Add(f);
        }

        // 추가 생성: 옮기지 않았거나 옮겨도 옆면 밖에 남는 조각 목록(바퀴 메시 단위의 폭, 설명). 로그로 결과를 바로 확인하려는 것이다.
        // 수정: 처음에는 가장 큰 값 하나만 남겼더니, 좌우로 관통하는 막대(폭 47 cm)가 "남은 튀어나옴 10.7 cm"로 찍혀서
        // 정작 무엇이 남았는지 알 수 없었다. 이제 사유별로 나눠 큰 순서로 몇 개를 보여 준다.
        List<(float width, string note)> leftovers = new List<(float width, string note)>();

        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>(true))
        {
            if (wheelParts.Contains(filter)) continue;
            Mesh source = OriginalMesh(filter);
            if (source == null || !source.isReadable) continue;

            // 이 부품의 정점을 뒷바퀴 메시의 로컬 공간으로 옮겨서 같은 기준(축·옆면·반지름)으로 잰다.
            // 편집 모드에서는 바퀴 부품이 모델에 들어 있던 자리 그대로라 본체와의 상대 위치가 원래 모델과 같다.
            Matrix4x4 toWheel = wheelFilter.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3[] vertices = source.vertices;
            List<List<int>> components = FindComponents(vertices, source.triangles);
            Measure(vertices, components, toWheel, center, axle,
                    out float[] partMin, out float[] partMax, out float[] partRadialMax, out _);

            int moved = 0;
            for (int s = 0; s < 2; s++)
            {
                if (shifts[s] <= 0f) continue;
                int side = s == 0 ? 1 : -1;
                List<int> targets = new List<int>();
                for (int c = 0; c < components.Count; c++)
                {
                    float outer = Outer(partMin[c], partMax[c], side);
                    if (outer * side <= faces[s] * side) continue;
                    float protrusion = (outer - faces[s]) * side;
                    string label = $"'{source.name}' 정점 {components[c].Count}개";

                    // 수정: 바퀴 둘레 조각인지는 가장 먼 점으로 본다. 본체 몸통처럼 바퀴를 벗어나 이어진 요소는 빠진다.
                    // 추가 생성: 빠진 몸통이 바퀴 옆(반지름 2배 안)에서 옆면 밖으로 나간 폭은 따로 재서 목록에 남긴다.
                    if (partRadialMax[c] > radius * NearWheelOfRadius)
                    {
                        float nearWidth = NearProtrusion(vertices, components[c], toWheel, center, axle, faces[s], side, radius * NearWheelOfRadius);
                        if (nearWidth > 0f) leftovers.Add((nearWidth, $"{label}(바퀴 둘레 밖까지 이어진 몸통이라 그대로)"));
                        continue;
                    }

                    // 수정: 한쪽에만 있을 것을 요구하지 않는다. 대신 옮긴 뒤 반대쪽 끝이 반대쪽 타이어 옆면을 넘지 않아야 한다 —
                    // 넘으면 이쪽을 넣는 대신 반대쪽으로 튀어나오게 되므로 그대로 두고 목록에 남긴다.
                    float inner = side > 0 ? partMin[c] : partMax[c];
                    if ((inner - side * shifts[s]) * side < faces[1 - s] * side)
                    {
                        bool bothSides = inner * side < faces[1 - s] * side;
                        leftovers.Add((protrusion, bothSides ? $"{label}(좌우 양쪽으로 타이어보다 넓은 막대라 그대로)"
                                                             : $"{label}(옮기면 반대쪽으로 넘어서 그대로)"));
                        continue;
                    }

                    targets.Add(c);
                    // 바퀴보다 더 튀어나온 요소는 같은 거리만큼 옮겨도 일부가 남는다. 그 폭도 목록에 남긴다.
                    float left = protrusion - shifts[s];
                    if (left > 0f) leftovers.Add((left, $"{label}(옮겼지만 바퀴보다 더 나와 있어 일부 남음)"));
                }
                if (targets.Count == 0) continue;

                // 바퀴 공간에서 정한 이동을 이 부품의 로컬 공간 벡터로 바꾼다(부품마다 회전·스케일이 다를 수 있다).
                Vector3 delta = toWheel.inverse.MultiplyVector(-side * shifts[s] * axle);
                moved += Shift(vertices, components, targets, delta);
            }
            if (moved == 0) continue;

            AssignCopy(filter, source, vertices);
            report.Add($"'{source.name}' 조각 {moved}개");
        }

        // 이동 거리를 m로 보여 준다. 메시 단위에 부품 스케일이 곱해진 값이라 TransformVector로 바꾼다.
        float shiftMetres = wheelFilter.transform.TransformVector(axle * Mathf.Max(shifts[0], shifts[1])).magnitude;
        // 추가 생성: 남은 조각 목록을 큰 순서로 5개까지. 비어 있으면 바퀴 옆에서 타이어 옆면 밖으로 나간 조각이 없다는 뜻이다.
        leftovers.Sort((a, b) => b.width.CompareTo(a.width));
        List<string> lines = new List<string>();
        for (int i = 0; i < leftovers.Count && i < 5; i++)
        {
            float cm = wheelFilter.transform.TransformVector(axle * leftovers[i].width).magnitude * 100f;
            lines.Add($"  {cm:0.0} cm — {leftovers[i].note}");
        }
        string remainingNote = lines.Count > 0 ? "옆면 밖에 남은 조각:\n" + string.Join("\n", lines) : "옆면 밖에 남은 조각 없음";
        Debug.Log($"[Traction] 스프로킷·체인 안쪽 이동 {shiftMetres * 100f:0.0} cm — {string.Join(", ", report)}. 씬을 저장할 것.\n{remainingNote}");
        return true;
    }

    // 추가 생성: 몸통처럼 큰 요소 중 바퀴 옆(축에서 limit 안)에 있는 정점만 보고, 옆면 밖으로 나간 폭을 잰다(바퀴 메시 단위).
    private static float NearProtrusion(Vector3[] vertices, List<int> component, Matrix4x4 toWheel, Vector3 center, Vector3 axle,
                                        float face, int side, float limit)
    {
        float width = 0f;
        foreach (int v in component)
        {
            Vector3 offset = toWheel.MultiplyPoint3x4(vertices[v]) - center;
            float along = Vector3.Dot(offset, axle);
            float across = Mathf.Sqrt(Mathf.Max(0f, offset.sqrMagnitude - along * along));
            if (across > limit) continue;
            width = Mathf.Max(width, (along - face) * side);
        }
        return width;
    }

    // 중심면 한쪽에만 있으면서 그쪽 옆면(face) 밖으로 나간 요소인가.
    private static bool IsOutside(float min, float max, float face, int side)
    {
        bool oneSide = side > 0 ? min > 0f : max < 0f;
        return oneSide && Outer(min, max, side) * side > face * side;
    }

    private static float Outer(float min, float max, int side) => side > 0 ? max : min;

    // 요소별 축 방향 범위와 축에서의 최대 거리, 전체에서 축까지 가장 먼 거리(바퀴라면 반지름)를 잰다.
    // toWheel은 정점을 바퀴 로컬 공간으로 옮기는 행렬이다(바퀴 자신이면 단위 행렬).
    // 수정: 요소별 "축에서 가장 가까운 거리" 대신 "가장 먼 거리"를 낸다. 바퀴 둘레 조각인지를 가장 먼 점으로 판단하도록 바꿨다.
    private static void Measure(Vector3[] vertices, List<List<int>> components, Matrix4x4 toWheel, Vector3 center, Vector3 axle,
                                out float[] axialMin, out float[] axialMax, out float[] radialMax, out float radius)
    {
        int count = components.Count;
        axialMin = new float[count];
        axialMax = new float[count];
        radialMax = new float[count];
        radius = 0f;
        for (int c = 0; c < count; c++)
        {
            axialMin[c] = float.MaxValue;
            axialMax[c] = float.MinValue;
            radialMax[c] = 0f;
            foreach (int v in components[c])
            {
                Vector3 offset = toWheel.MultiplyPoint3x4(vertices[v]) - center;
                float along = Vector3.Dot(offset, axle);
                float across = Mathf.Sqrt(Mathf.Max(0f, offset.sqrMagnitude - along * along));
                axialMin[c] = Mathf.Min(axialMin[c], along);
                axialMax[c] = Mathf.Max(axialMax[c], along);
                radialMax[c] = Mathf.Max(radialMax[c], across);
                radius = Mathf.Max(radius, across);
            }
        }
    }

    // 고른 요소의 정점을 delta만큼 옮기고 옮긴 요소 수를 돌려준다.
    private static int Shift(Vector3[] vertices, List<List<int>> components, List<int> targets, Vector3 delta)
    {
        foreach (int c in targets)
        {
            foreach (int v in components[c]) vertices[v] += delta;
        }
        return targets.Count;
    }

    // 이미 보정된 복사본이 끼워져 있으면 원본에서 다시 시작한다. 복사본을 또 옮기면 두 번 들어간다.
    private static Mesh OriginalMesh(MeshFilter filter)
    {
        MeshFilter prefabFilter = PrefabUtility.GetCorrespondingObjectFromSource(filter);
        if (prefabFilter != null && prefabFilter.sharedMesh != null) return prefabFilter.sharedMesh;
        return filter.sharedMesh;
    }

    private static bool IsUsable(Mesh mesh)
    {
        if (mesh != null && mesh.isReadable) return true;
        Debug.LogError($"[Traction] '{(mesh != null ? mesh.name : "?")}'를 읽을 수 없다. 모델 임포트 설정에서 Read/Write를 켤 것.");
        return false;
    }

    // 옮긴 정점으로 원본 복사본을 만들어 저장하고 MeshFilter에 끼운다.
    private static void AssignCopy(MeshFilter filter, Mesh source, Vector3[] vertices)
    {
        Mesh copy = Object.Instantiate(source);
        copy.name = source.name + "_SprocketInset";
        copy.vertices = vertices;
        copy.RecalculateBounds();
        Mesh asset = SaveMesh(copy, $"{MeshFolder}/{copy.name}.asset");

        Undo.RecordObject(filter, "Inset Rear Sprocket");
        filter.sharedMesh = asset;
        EditorUtility.SetDirty(filter);
        PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
    }

    // 바퀴 휠 콜라이더를 따라가는 모델 부품(TractionWheelVisual)의 MeshFilter. wheel 필드가 private이라 SerializedObject로 읽는다.
    private static MeshFilter FindVisualFilter(TractionBikeController bike, WheelCollider wheel)
    {
        if (wheel == null) return null;
        foreach (TractionWheelVisual visual in bike.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            SerializedObject so = new SerializedObject(visual);
            if (so.FindProperty("wheel").objectReferenceValue == wheel) return visual.GetComponent<MeshFilter>();
        }
        return null;
    }

    // 삼각형으로 이어진 정점끼리 묶어 연결 요소를 만든다(유니온-파인드).
    // 위치가 같은 정점도 하나로 묶는다. UV 이음매나 노멀이 갈라지는 곳은 같은 점이 정점 두 개로 나뉘어 있어서,
    // 삼각형만 보면 고리 하나가 여러 조각으로 쪼개진다.
    private static List<List<int>> FindComponents(Vector3[] vertices, int[] triangles)
    {
        int[] parent = new int[vertices.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;

        int Find(int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }
            return a;
        }
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        for (int t = 0; t < triangles.Length; t += 3)
        {
            Union(triangles[t], triangles[t + 1]);
            Union(triangles[t], triangles[t + 2]);
        }

        Dictionary<Vector3, int> samePosition = new Dictionary<Vector3, int>();
        for (int v = 0; v < vertices.Length; v++)
        {
            if (samePosition.TryGetValue(vertices[v], out int other)) Union(v, other);
            else samePosition[vertices[v]] = v;
        }

        Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
        for (int v = 0; v < vertices.Length; v++)
        {
            int root = Find(v);
            if (!groups.TryGetValue(root, out List<int> list)) groups[root] = list = new List<int>();
            list.Add(v);
        }
        return new List<List<int>>(groups.Values);
    }

    // 같은 경로에 이미 있으면 내용만 덮어쓴다. 지우고 다시 만들면 그 에셋을 가리키던 MeshFilter 참조가 끊긴다
    // (TractionWheelMeshSplitter.SaveMesh와 같은 이유).
    private static Mesh SaveMesh(Mesh mesh, string path)
    {
        if (!AssetDatabase.IsValidFolder(MeshFolder)) AssetDatabase.CreateFolder("Assets/Project", "Meshes");

        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(mesh, existing);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            return existing;
        }

        AssetDatabase.CreateAsset(mesh, path);
        AssetDatabase.SaveAssets();
        return mesh;
    }
}
