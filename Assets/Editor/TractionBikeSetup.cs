using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Builds the physics rig around an imported bike mesh. Doing this by hand is error-prone in one
// specific way that is easy to miss and hard to debug: WheelCollider's radius, suspension distance
// and force values are all multiplied by the Transform's lossy scale. The Sketchfab bike sits at
// scale 2.5 to be the right size, so a WheelCollider parented under it would silently run at 2.5x
// every number typed into it.
//
// The fix is structural rather than arithmetic — the physics root stays at scale 1 and the scaled
// mesh hangs off it as a purely visual child:
//
//   Bike            (scale 1, Rigidbody + controller + balance)
//   ├── Wheels      (scale 1, WheelCollider x2 — real metres)
//   └── Visual      (scale 2.5, the imported model, no colliders)
public static class TractionBikeSetup
{
    private const string RootName = "Bike";
    private const string WheelRootName = "Wheels";
    // internal so the wheel editor can find the same child without hard-coding the name twice.
    internal const string VisualRootName = "Visual";
    private const string SeatAnchorName = "SKT_Seat";

    // Dry mass of a mid-size motorcycle, plus a rider. WheelCollider's suspension defaults assume a
    // car; feeding it a car-like mass on two wheels gives a bike that wallows.
    private const float BikeMass = 220f;

    // Proportions used to place the wheels when there is nothing in the mesh to read them from.
    // Deliberately conservative — these are a starting point to drag from in the Scene view, not an
    // answer. TractionBikeController draws both wheels as gizmos for exactly that reason.
    private const float WheelRadiusFromHeight = 0.32f;
    private const float AxleInsetFromLength = 0.36f;

    [MenuItem("Tools/Traction/바이크 설정/Build Bike Physics Rig", false, 41)]
    public static void BuildBikeRig()
    {
        GameObject source = Selection.activeGameObject;
        if (source == null)
        {
            Debug.LogError("[Traction] 씬에서 바이크 모델을 선택하고 실행할 것.");
            return;
        }

        if (source.GetComponentInChildren<Renderer>() == null)
        {
            Debug.LogError($"[Traction] '{source.name}'에 Renderer가 없다. 바이크 메시를 선택했는지 확인할 것.");
            return;
        }

        // The physics root must be axis-aligned and upright. This model carries a -90 X rotation to
        // fix glTF's up axis, and inheriting that onto the root points the whole rig's up vector
        // sideways: WheelCollider casts its suspension along the root's -up, so the wheels then
        // probe horizontally, never find ground, and the bike falls through the world.
        //
        // Only the yaw is taken, and only to line the root's forward up with the bike's long axis,
        // so that "forward" in the controller means forward on the bike.
        Bounds worldBounds = MeasureWorldBounds(source.transform);
        bool lengthAlongX = worldBounds.size.x > worldBounds.size.z;
        Quaternion rootRotation = lengthAlongX ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.identity;

        GameObject root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Build Bike Physics Rig");
        root.transform.SetPositionAndRotation(source.transform.position, rootRotation);

        // Reparenting preserves the world transform, so the model keeps its authored 2.5 scale and
        // -90 X rotation and looks identical — the correction now lives on the visual child instead
        // of contaminating the physics root.
        GameObject visual = new GameObject(VisualRootName);
        Undo.RegisterCreatedObjectUndo(visual, "Build Bike Physics Rig");
        visual.transform.SetParent(root.transform, false);
        Undo.SetTransformParent(source.transform, visual.transform, "Build Bike Physics Rig");

        // Measured only after reparenting: the wheels are placed in the root's space, so the bounds
        // have to be in the root's space too. Measuring against the source's own axes was the second
        // half of the same bug — the model's local Z is its height, not its length.
        Bounds local = MeasureBoundsInSpace(root.transform, source.transform);
        float length = local.size.z;
        float height = local.size.y;
        if (length < 0.01f || height < 0.01f)
        {
            Debug.LogError("[Traction] 바운드 계산 실패. 모델 스케일을 확인할 것.");
            return;
        }

        Rigidbody body = Undo.AddComponent<Rigidbody>(root);
        body.mass = BikeMass;
        // Interpolation matters more here than on most Rigidbodies: the camera follows the bike, so
        // physics-step jitter lands directly on the view rather than on a distant object.
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        GameObject wheelRoot = new GameObject(WheelRootName);
        Undo.RegisterCreatedObjectUndo(wheelRoot, "Build Bike Physics Rig");
        wheelRoot.transform.SetParent(root.transform, false);

        float radius = height * WheelRadiusFromHeight;
        float axleInset = length * AxleInsetFromLength;
        // Axles sit one radius above the ground, and the mesh's lowest point is the ground line.
        // Offsets are taken from the bounds centre rather than from zero, because the model's pivot
        // is not necessarily in the middle of the bike.
        float axleY = local.min.y + radius;

        WheelCollider front = CreateWheel(wheelRoot.transform, "WheelFront",
            new Vector3(local.center.x, axleY, local.center.z + axleInset), radius, body.mass);
        WheelCollider rear = CreateWheel(wheelRoot.transform, "WheelRear",
            new Vector3(local.center.x, axleY, local.center.z - axleInset), radius, body.mass);

        // Without a chassis collider the bike passes straight through the terrain the moment it
        // tips far enough that neither wheel is loaded. The box is inset so it never steals a
        // contact from the wheels' own suspension casts.
        BoxCollider chassis = Undo.AddComponent<BoxCollider>(root);
        chassis.center = new Vector3(local.center.x, local.center.y + radius * 0.5f, local.center.z);
        chassis.size = new Vector3(local.size.x * 0.6f, local.size.y * 0.5f, local.size.z * 0.7f);

        // Named socket for the rider, the way a vehicle rig normally exposes its attach points.
        // Roughly over the centre of the wheelbase and at the top of the chassis box; positioned by
        // eye from there, since no two bike models put the seat in the same place.
        GameObject seat = new GameObject(SeatAnchorName);
        Undo.RegisterCreatedObjectUndo(seat, "Build Bike Physics Rig");
        seat.transform.SetParent(root.transform, false);
        seat.transform.localPosition = new Vector3(local.center.x, local.max.y * 0.72f, local.center.z);

        TractionBikeController controller = Undo.AddComponent<TractionBikeController>(root);
        SerializedObject so = new SerializedObject(controller);
        so.FindProperty("frontWheel").objectReferenceValue = front;
        so.FindProperty("rearWheel").objectReferenceValue = rear;
        so.FindProperty("seatAnchor").objectReferenceValue = seat.transform;
        so.ApplyModifiedProperties();

        Undo.AddComponent<TractionBikeBalance>(root);
        // 추가 생성: 노면 그립. 휠과 트랙은 스스로 찾으므로 따로 연결할 필드가 없다.
        Undo.AddComponent<TractionSurfaceGrip>(root);
        // 추가 생성: 슬립 이펙트(스키드마크·연기·흙먼지). 휠과 노면은 다른 컴포넌트에서 가져간다.
        Undo.AddComponent<TractionSlipEffects>(root);

        TractionBikeDebugOverlay overlay = Undo.AddComponent<TractionBikeDebugOverlay>(root);
        SerializedObject overlaySerialized = new SerializedObject(overlay);
        overlaySerialized.FindProperty("frontWheel").objectReferenceValue = front;
        overlaySerialized.FindProperty("rearWheel").objectReferenceValue = rear;
        overlaySerialized.ApplyModifiedProperties();

        Selection.activeGameObject = root;
        Debug.Log($"[Traction] 바이크 물리 리그 생성. 차체 길이 {length:F2}m, 높이 {height:F2}m " +
                  $"-> 휠 반지름 {radius:F2}m, 휠베이스 {axleInset * 2f:F2}m. " +
                  "휠 위치는 추정치다 — Scene 뷰의 기즈모를 보며 맞출 것.");
    }

    // Adds the rider socket to a rig that was built before the socket existed. Rebuilding the whole
    // rig would work too, but it throws away the wheel positions, the facing and every tuned value
    // on the controller — a destructive fix for a missing empty GameObject.
    [MenuItem("Tools/Traction/바이크 설정/Add Seat Anchor", false, 45)]
    public static void AddSeatAnchor()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null)
        {
            Debug.LogError("[Traction] 바이크 리그(TractionBikeController가 붙은 오브젝트)를 선택하고 실행할 것.");
            return;
        }

        Transform root = bike.transform;
        Transform seat = root.Find(SeatAnchorName);
        if (seat == null)
        {
            GameObject created = new GameObject(SeatAnchorName);
            Undo.RegisterCreatedObjectUndo(created, "Add Seat Anchor");
            created.transform.SetParent(root, false);
            seat = created.transform;

            Transform visual = root.Find(VisualRootName);
            if (visual != null && visual.GetComponentInChildren<Renderer>() != null)
            {
                Bounds local = MeasureBoundsInSpace(root, visual);
                seat.localPosition = new Vector3(local.center.x, local.max.y * 0.72f, local.center.z);
            }
        }

        SerializedObject so = new SerializedObject(bike);
        so.FindProperty("seatAnchor").objectReferenceValue = seat;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(bike);

        Selection.activeGameObject = seat.gameObject;
        Debug.Log($"[Traction] '{root.name}'에 {SeatAnchorName} 추가/연결. " +
                  $"위치 {seat.localPosition} 는 추정치다 — 안장에 맞게 옮길 것.");
    }

    // Turns the physics rig around without moving the model. The build step can work out which axis
    // the bike is long along, but not which end of it is the nose — the mesh is merged, so there is
    // no "front wheel" object to ask. Guessing wrong puts the steering wheel at the tail, and a
    // vehicle steered from the back turns the opposite way to the input.
    //
    // Rotating the root takes the wheels and the seat with it, and the counter-rotation on the
    // visual child leaves the bike sitting exactly where it looked before.
    [MenuItem("Tools/Traction/바이크 설정/Flip Bike Forward", false, 42)]
    public static void FlipBikeForward()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null)
        {
            Debug.LogError("[Traction] 바이크 리그(TractionBikeController가 붙은 오브젝트)를 선택하고 실행할 것.");
            return;
        }

        Transform root = bike.transform;
        Transform visual = root.Find(VisualRootName);

        Undo.RecordObject(root, "Flip Bike Forward");
        root.rotation *= Quaternion.Euler(0f, 180f, 0f);

        if (visual != null)
        {
            Undo.RecordObject(visual, "Flip Bike Forward");
            visual.localRotation *= Quaternion.Euler(0f, 180f, 0f);
        }

        Debug.Log($"[Traction] '{root.name}'의 진행 방향을 뒤집었다. " +
                  "Scene 뷰의 녹색 화살표가 차체 앞쪽을 가리키는지 확인할 것.");
    }

    // A wheel found in the model, with its box already expressed in the rig root's axes.
    internal readonly struct WheelPart
    {
        public readonly Transform Part;
        public readonly Bounds Bounds;

        public WheelPart(Transform part, Bounds bounds)
        {
            Part = part;
            Bounds = bounds;
        }

        // A tyre's box is centred on its axle and two radii tall, so the radius needs no fitting —
        // it is read. Averaged across the two side-view extents because tread makes the box a hair
        // taller than it is long, and taking the larger alone stands the collider proud of the wheel.
        public float Radius => (Bounds.size.y + Bounds.size.z) * 0.25f;
    }

    // Picks the two wheel-shaped renderers under the bike.
    //
    // Three tests together, because no one of them is enough. A tyre is round seen from the side
    // (its height and its length agree), thin across the bike, and big — roughly a third of the
    // bike's whole height. A brake disc passes the first two and fails the third; a fairing panel
    // passes the last two and fails the first; a fuel tank passes none.
    //
    // Only works on a model that ships its parts separately, which is worth testing for rather than
    // assuming either way. The bike this project started on was a Sketchfab export chunked by vertex
    // count rather than by part: every chunk spanned the whole bike and none of them was wheel
    // shaped, which is why TractionWheelMeshSplitter had to exist at all.
    internal static bool TryFindWheelParts(Transform root, out WheelPart front, out WheelPart rear)
    {
        front = default;
        rear = default;

        if (!TryMeasureModelBounds(root, out Bounds whole)) return false;

        float bikeHeight = whole.size.y;
        if (bikeHeight < 0.01f) return false;

        List<WheelPart> candidates = new List<WheelPart>();
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
        {
            // Collision proxies ship alongside the visible parts in this pack, and a box-shaped
            // stand-in for a wheel scores as round.
            if (renderer.name.Contains("crash_collider")) continue;

            Bounds bounds = MeasurePartBoundsInRoot(root, renderer);
            Vector3 size = bounds.size;
            float diameter = Mathf.Max(size.y, size.z);
            if (diameter < bikeHeight * 0.3f) continue;
            if (Mathf.Min(size.y, size.z) < diameter * 0.8f) continue;
            if (size.x > diameter * 0.6f) continue;

            candidates.Add(new WheelPart(renderer.transform, bounds));
        }

        if (candidates.Count < 2) return false;

        // The two furthest apart along the bike. Anything else that survives the shape test — a
        // sprocket, a disc big enough to qualify — sits between the axles rather than beyond them.
        candidates.Sort((l, r) => l.Bounds.center.z.CompareTo(r.Bounds.center.z));
        rear = candidates[0];
        front = candidates[candidates.Count - 1];
        return true;
    }

    // Drives the model's own wheel parts from the WheelColliders, and undoes the mesh splitting if
    // it was run.
    //
    // TractionWheelMeshSplitter exists for models that arrive as one merged mesh: it cuts the tyres
    // out and leaves standalone wheel meshes behind. This pack ships its parts separately, so there
    // is nothing to cut — running the splitter on it only guts the parts that should have been left
    // alone and produces wheel meshes the scene then references from nowhere. That is recoverable
    // because the scene objects are still prefab instances, and the prefab still points at the
    // meshes as imported.
    [MenuItem("Tools/Traction/바이크 설정/Use Model Parts As Wheels", false, 43)]
    public static void UseModelPartsAsWheels()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null)
        {
            Debug.LogError("[Traction] 바이크 리그(TractionBikeController가 붙은 오브젝트)를 선택하고 실행할 것.");
            return;
        }

        Transform root = bike.transform;
        int restored = RestoreOriginalMeshes(root);

        if (!TryFindWheelParts(root, out WheelPart front, out WheelPart rear))
        {
            Debug.LogError("[Traction] 바퀴 모양의 부품을 찾지 못했다. 이 모델은 부품이 나뉘어 있지 않다 — " +
                           "Split Wheels From Mesh 쪽을 쓸 것.");
            return;
        }

        WheelCollider frontWheel = FindWheel(root, "WheelFront");
        WheelCollider rearWheel = FindWheel(root, "WheelRear");
        if (frontWheel == null || rearWheel == null)
        {
            Debug.LogError("[Traction] WheelFront / WheelRear를 찾을 수 없다.");
            return;
        }

        // Fitted here rather than left to the Inspector's Fit Wheels button. The two steps have to
        // happen in this order — a collider fitted against a gutted mesh reads the hole, not the
        // tyre — and an ordering that only shows up as a slightly wrong radius is the kind that gets
        // run backwards once and then chased for an hour.
        //
        // Through the same entry point the button uses, so the two cannot drift into disagreeing
        // about what the answer is.
        TractionBikeWheelEditor.FitToPart(frontWheel, root, front);
        TractionBikeWheelEditor.FitToPart(rearWheel, root, rear);

        BindWheelVisual(front, frontWheel, root);
        BindWheelVisual(rear, rearWheel, root);
        int removed = RemoveSplitterVisuals(root, front.Part, rear.Part);

        Debug.Log($"[Traction] 앞 '{front.Part.name}', 뒤 '{rear.Part.name}'를 휠 콜라이더에 물렸다. " +
                  $"반지름 {front.Radius:F3} / {rear.Radius:F3} m, " +
                  $"휠베이스 {front.Bounds.center.z - rear.Bounds.center.z:F3} m. " +
                  $"원본 메시 복구 {restored}개, 스플리터 산출물 제거 {removed}개.");

        // 추가 생성(12일차): 위에서 원본 메시로 되돌렸으므로 뒷바퀴 스프로킷 보정을 다시 건다(TractionWheelSprocketInset 주석).
        // 수정(13일차): 보정이 안쪽으로 넣기에서 체인 라인 바깥으로 빼기로 바뀌어 TractionRearChainLine을 부른다(그 파일 주석).
        // 수정(13일차): 체인 라인 보정 뒤 체인·고리가 뒷바퀴를 따라가게 나누는 것까지 한 번에 한다(TractionRearWheelFollowerBuilder 주석).
        // 체인 라인 보정은 다시 안쪽(뒤에서 타이어 폭 안에 숨기기)으로 바뀌었다(TractionRearChainLine 머리 주석).
        TractionRearWheelFollowerBuilder.Build(bike);
    }

    // The mesh as imported, taken from the prefab the scene object still instantiates. A split run
    // only overrides the instance's MeshFilter, so the unmodified mesh is always one hop away.
    private static int RestoreOriginalMeshes(Transform root)
    {
        int restored = 0;
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
        {
            MeshFilter source = PrefabUtility.GetCorrespondingObjectFromSource(filter);
            if (source == null || source.sharedMesh == null) continue;
            if (source.sharedMesh == filter.sharedMesh) continue;

            Undo.RecordObject(filter, "Use Model Parts As Wheels");
            filter.sharedMesh = source.sharedMesh;
            EditorUtility.SetDirty(filter);
            restored++;
        }
        return restored;
    }

    // 추가 생성: 서스펜션 스프링·댐퍼(차체 질량 1kg당).
    //
    // 예전 값(90 / 9)은 정지 상태에서 이미 트래블이 약 14%만 남아 1.5g만 넘어도 바닥을 쳤다.
    // TractionPhysicsProbe 측정 15회가 전부 최소 트래블 0%였고, 그 충격 때문에 하중이 3~6g로 튀고
    // 요철 105 km/h에서 넘어졌다.
    // 목표: 2.5g까지 바닥을 치지 않는다. 바퀴 하나의 정적 하중 W = m·g/2, 트래블 D, 중간 지점(0.5)이
    // 기준이면 바닥까지 남은 힘은 k·D/2이므로 k ≥ 5W/D ≈ 150·m. 여유를 둬 170으로 잡았다
    // (정지 시 트래블 약 33% 남음). 댐퍼는 임계감쇠 2√(k·m/2)의 약 60%.
    // 트래블 길이는 바꾸지 않았다 — 바꾸면 바퀴 위치가 내려가 차체 외형과 어긋난다.
    public const float SpringPerKg = 170f;
    public const float DamperPerKg = 11f;

    // 추가 생성: 이미 씬에 있는 바이크의 스프링·댐퍼만 위 상수로 다시 맞춘다.
    // 바이크 셋업을 처음부터 다시 돌리면 리그·좌석까지 새로 만들어지므로 따로 둔다.
    [MenuItem("Tools/Traction/바이크 설정/Retune Suspension", false, 56)]
    public static void RetuneSuspension()
    {
        foreach (TractionBikeController bike in Object.FindObjectsByType<TractionBikeController>(FindObjectsSortMode.None))
        {
            Rigidbody body = bike.GetComponent<Rigidbody>();
            if (body == null) continue;

            foreach (WheelCollider wheel in new[] { bike.FrontWheel, bike.RearWheel })
            {
                if (wheel == null) continue;
                Undo.RecordObject(wheel, "Retune Suspension");
                JointSpring spring = wheel.suspensionSpring;
                spring.spring = body.mass * SpringPerKg;
                spring.damper = body.mass * DamperPerKg;
                wheel.suspensionSpring = spring;
                EditorUtility.SetDirty(wheel);
            }
            Debug.Log($"[Traction] '{bike.name}' 서스펜션 재조정 — 스프링 {body.mass * SpringPerKg:0} N/m, 댐퍼 {body.mass * DamperPerKg:0} N·s/m.");
        }
    }

    // Moves a WheelCollider onto the wheel the part describes. Suspension travel goes with it: it is
    // expressed as a fraction of the wheel, so a collider resized without it keeps a travel meant
    // for whatever size it used to be.
    internal static void ApplyWheelPart(WheelCollider wheel, Transform root, WheelPart part)
    {
        Undo.RecordObject(wheel.transform, "Fit Wheel From Part");
        Undo.RecordObject(wheel, "Fit Wheel From Part");
        wheel.transform.position = root.TransformPoint(part.Bounds.center);
        wheel.radius = part.Radius;
        wheel.suspensionDistance = part.Radius * 0.5f;
    }

    private static void BindWheelVisual(WheelPart part, WheelCollider wheel, Transform root)
    {
        TractionWheelVisual visual = part.Part.GetComponent<TractionWheelVisual>();
        if (visual == null) visual = Undo.AddComponent<TractionWheelVisual>(part.Part.gameObject);

        SerializedObject so = new SerializedObject(visual);
        so.FindProperty("wheel").objectReferenceValue = wheel;
        so.ApplyModifiedProperties();

        // The part is driven by a world pose every frame, so where it sits now does not matter —
        // but where its PIVOT sits does. TractionWheelVisual puts the pivot on the axle, so a mesh
        // authored around anything else rides offset from the collider by that same amount, and no
        // amount of collider tuning fixes it. Cheap to check, invisible until it is wrong.
        Vector3 pivotInRoot = root.InverseTransformPoint(part.Part.position);
        float offset = Vector3.Distance(pivotInRoot, part.Bounds.center);
        if (offset > part.Radius * 0.1f)
        {
            Debug.LogWarning($"[Traction] '{part.Part.name}'의 피벗이 바퀴 중심에서 {offset:F3} m 떨어져 있다. " +
                             "회전축이 어긋나 보이면 빈 오브젝트를 축 위치에 두고 그 밑으로 넣을 것.");
        }
    }

    // The standalone wheel objects a split run leaves behind. Once the model's own parts are doing
    // the job these are duplicates at best, and here they are worse than that — the scene no longer
    // references the meshes they were given, so they draw nothing while still occupying the axles.
    private static int RemoveSplitterVisuals(Transform root, Transform frontPart, Transform rearPart)
    {
        int removed = 0;
        foreach (TractionWheelVisual visual in root.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            if (visual.transform == frontPart || visual.transform == rearPart) continue;
            Undo.DestroyObjectImmediate(visual.gameObject);
            removed++;
        }
        return removed;
    }

    private static WheelCollider FindWheel(Transform root, string name)
    {
        foreach (WheelCollider wheel in root.GetComponentsInChildren<WheelCollider>())
        {
            if (wheel.name == name) return wheel;
        }
        return null;
    }

    private static WheelCollider CreateWheel(Transform parent, string name, Vector3 localPosition,
        float radius, float bodyMass)
    {
        GameObject go = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(go, "Build Bike Physics Rig");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;

        WheelCollider wheel = go.AddComponent<WheelCollider>();
        wheel.radius = radius;
        wheel.suspensionDistance = radius * 0.5f;
        // 수정: 1 → 0.25(유니티 기본값). wheelDampingRate는 바퀴 회전에 비례하는 브레이크 토크(τ = c·ω)라서
        // 1이면 바이크 전체에 감속 약 0.12·v m/s²(108 km/h에서 0.37g)가 항상 걸렸다. 10일차 언덕 측정에서
        // 중립으로 굴러도 에너지가 21~32%만 남았고, 이 감쇠를 넣은 시뮬레이션만 실측(상승 6.6~7.7m)과 맞았다.
        // 타력 주행 감속은 engineBrakeTorque가 따로 맡는다.
        wheel.wheelDampingRate = 0.25f;
        // Unsprung mass: the wheel, tyre and brake assembly, not the bike. Leaving this at the
        // default 20kg on a 220kg bike makes the suspension behave as if the wheels weigh as much
        // as the engine, and the wheels stop tracking bumps.
        wheel.mass = 15f;

        JointSpring spring = wheel.suspensionSpring;
        // Sized so the spring holds roughly half the bike's weight at the target compression point.
        // Guessing this number is what produces a bike that either sits on its bump stops or floats.
        // 수정: 90 → SpringPerKg, 9 → DamperPerKg. 값을 정한 근거는 상수 쪽 주석에 있다.
        spring.spring = bodyMass * SpringPerKg;
        spring.damper = bodyMass * DamperPerKg;
        // Rest at mid-travel, so the suspension can both compress over bumps and extend into dips.
        spring.targetPosition = 0.5f;
        wheel.suspensionSpring = spring;

        WheelFrictionCurve sideways = wheel.sidewaysFriction;
        // The number that becomes the surface-dependent grip hook later: asphalt, dirt and gravel
        // are this same curve with different stiffness values.
        sideways.stiffness = 2f;
        wheel.sidewaysFriction = sideways;

        WheelFrictionCurve forward = wheel.forwardFriction;
        forward.stiffness = 2f;
        wheel.forwardFriction = forward;

        // 추가 생성(12일차): 바퀴 전용 레이어에 두고 울타리를 제외한다. 이유는 TractionPhysicsLayers 주석.
        if (TractionPhysicsLayers.EnsureLayers(out int wheelLayer, out int barrierLayer))
        {
            TractionPhysicsLayers.ApplyToWheel(wheel, wheelLayer, barrierLayer);
        }

        return wheel;
    }

    // World-space AABB across every renderer under target.
    private static Bounds MeasureWorldBounds(Transform target)
    {
        Renderer[] renderers = target.GetComponentsInChildren<Renderer>();
        Bounds world = renderers[0].bounds;
        foreach (Renderer r in renderers)
        {
            world.Encapsulate(r.bounds);
        }
        return world;
    }

    // The same box, re-expressed in `space`'s local axes. Renderer.bounds is always world-aligned,
    // so a rotated model's reported extents belong to the world's axes, not the model's — feeding
    // those straight into a differently-oriented parent mixes up which extent is length and which
    // is height.
    // The whole model's box in the rig root's axes, built from the same tight per-part boxes the
    // wheel test uses so that a threshold expressed as a fraction of it means what it says.
    //
    // Its min.y is the bike's ground line, which is NOT the rig's origin — this model hangs well
    // below its own pivot. Anything that places a part relative to the ground has to ask for it
    // rather than assume zero.
    internal static bool TryMeasureModelBounds(Transform root, out Bounds bounds)
    {
        bounds = new Bounds();
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return false;

        bounds = MeasurePartBoundsInRoot(root, renderers[0]);
        foreach (Renderer renderer in renderers)
        {
            bounds.Encapsulate(MeasurePartBoundsInRoot(root, renderer));
        }
        return true;
    }

    // One part's box in the rig root's axes, taken from the mesh's own local box.
    //
    // Not from Renderer.bounds, which is a WORLD axis-aligned box: re-expressing that in the root's
    // axes boxes a box, and every degree the bike sits away from the world axes inflates the result
    // twice over — once going out, once coming back. On a wheel that reads as a radius several
    // centimetres too large, and the error changes with how the bike happens to be parked, which
    // makes it look like a tuning problem rather than a measurement one. Going through the mesh's
    // local box instead leaves one conversion, and that one is exact whenever the part sits square
    // to the rig, which every part of an imported model does.
    internal static Bounds MeasurePartBoundsInRoot(Transform root, Renderer renderer)
    {
        MeshFilter filter = renderer.GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
        {
            return MeasureBoundsInSpace(root, renderer.transform);
        }

        return TransformBounds(filter.sharedMesh.bounds,
                               root.worldToLocalMatrix * renderer.transform.localToWorldMatrix);
    }

    private static Bounds TransformBounds(Bounds source, Matrix4x4 transform)
    {
        Vector3 min = Vector3.positiveInfinity;
        Vector3 max = Vector3.negativeInfinity;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = source.min + Vector3.Scale(source.size,
                new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1));
            Vector3 moved = transform.MultiplyPoint3x4(corner);
            min = Vector3.Min(min, moved);
            max = Vector3.Max(max, moved);
        }

        Bounds result = new Bounds();
        result.SetMinMax(min, max);
        return result;
    }

    internal static Bounds MeasureBoundsInSpace(Transform space, Transform target)
    {
        Bounds world = MeasureWorldBounds(target);

        Vector3 min = Vector3.positiveInfinity;
        Vector3 max = Vector3.negativeInfinity;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = world.min + Vector3.Scale(world.size,
                new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1));
            Vector3 local = space.InverseTransformPoint(corner);
            min = Vector3.Min(min, local);
            max = Vector3.Max(max, local);
        }

        Bounds result = new Bounds();
        result.SetMinMax(min, max);
        return result;
    }
}
