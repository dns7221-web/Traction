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
    private const string VisualRootName = "Visual";
    private const string SeatAnchorName = "SKT_Seat";

    // Dry mass of a mid-size motorcycle, plus a rider. WheelCollider's suspension defaults assume a
    // car; feeding it a car-like mass on two wheels gives a bike that wallows.
    private const float BikeMass = 220f;

    // Proportions used to place the wheels when there is nothing in the mesh to read them from.
    // Deliberately conservative — these are a starting point to drag from in the Scene view, not an
    // answer. TractionBikeController draws both wheels as gizmos for exactly that reason.
    private const float WheelRadiusFromHeight = 0.32f;
    private const float AxleInsetFromLength = 0.36f;

    [MenuItem("Tools/Traction/Build Bike Physics Rig")]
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
    [MenuItem("Tools/Traction/Add Seat Anchor")]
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
    [MenuItem("Tools/Traction/Flip Bike Forward")]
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
        wheel.wheelDampingRate = 1f;
        // Unsprung mass: the wheel, tyre and brake assembly, not the bike. Leaving this at the
        // default 20kg on a 220kg bike makes the suspension behave as if the wheels weigh as much
        // as the engine, and the wheels stop tracking bumps.
        wheel.mass = 15f;

        JointSpring spring = wheel.suspensionSpring;
        // Sized so the spring holds roughly half the bike's weight at the target compression point.
        // Guessing this number is what produces a bike that either sits on its bump stops or floats.
        spring.spring = bodyMass * 90f;
        spring.damper = bodyMass * 9f;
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
    private static Bounds MeasureBoundsInSpace(Transform space, Transform target)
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
