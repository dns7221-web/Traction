using UnityEditor;
using UnityEngine;
using UnityEngine.Animations.Rigging;

// Builds the rider's IK rig and the bike sockets it reaches for.
//
// The riding motion capture was authored against the pack's own bike, so on any other bike the
// rider's hands and feet land somewhere near the controls rather than on them. Moving the seat
// cannot fix that: one transform cannot satisfy two contact points at once, so pushing the hands
// onto the bars lifts the hips off the saddle.
//
// IK solves the right problem — the body stays where the animation puts it and only the limbs are
// re-aimed. This is the standard layering: motion capture supplies the pose, IK pins the contacts.
//
// Automated because the manual version is four constraints with five references each, all of which
// must name the correct bone in the correct slot; a single wrong assignment produces a limb that
// bends inside out and no error message.
public static class TractionRiderIKBuilder
{
    private const string RigName = "RiderRig";

    // Bone names as authored in SapphiArt-chan. Root and Mid drive the solve; Tip is what lands on
    // the target.
    private static readonly (string Constraint, string Root, string Mid, string Tip, string Socket)[] Limbs =
    {
        ("IK_Hand_L", "UpperArm_L", "Forearm_L", "Hand_L", "SKT_Grip_L"),
        ("IK_Hand_R", "UpperArm_R", "Forearm_R", "Hand_R", "SKT_Grip_R"),
        ("IK_Foot_L", "Leg_L", "Knee_L", "Foot_L", "SKT_Peg_L"),
        ("IK_Foot_R", "Leg_R", "Knee_R", "Foot_R", "SKT_Peg_R"),
    };

    [MenuItem("Tools/Traction/Build Rider IK (Humanoid)")]
    public static void BuildRiderIK()
    {
        TractionRideController rider = Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        TractionBikeController bike = Object.FindFirstObjectByType<TractionBikeController>(FindObjectsInactive.Include);
        if (rider == null || bike == null)
        {
            Debug.LogError("[Traction] 씬에 TractionRideController(캐릭터)와 TractionBikeController(바이크)가 모두 있어야 한다.");
            return;
        }

        Animator animator = rider.GetComponentInChildren<Animator>();
        if (animator == null)
        {
            Debug.LogError("[Traction] 캐릭터에 Animator가 없다.");
            return;
        }

        Transform bikeRoot = bike.transform;
        Transform seat = bike.SeatAnchor;

        // Sockets hang off the bike, so they travel and lean with it and the hands stay planted
        // through a corner. Seeded relative to the seat only as a starting point — nothing in the
        // mesh says where the grips are, so these get dragged into place by eye.
        Transform gripL = EnsureSocket(bikeRoot, "SKT_Grip_L", seat, new Vector3(-0.25f, 0.15f, 0.55f));
        Transform gripR = EnsureSocket(bikeRoot, "SKT_Grip_R", seat, new Vector3(0.25f, 0.15f, 0.55f));
        Transform pegL = EnsureSocket(bikeRoot, "SKT_Peg_L", seat, new Vector3(-0.25f, -0.45f, 0.05f));
        Transform pegR = EnsureSocket(bikeRoot, "SKT_Peg_R", seat, new Vector3(0.25f, -0.45f, 0.05f));

        Transform[] sockets = { gripL, gripR, pegL, pegR };

        // RigBuilder has to sit on the same GameObject as the Animator, and the Rig has to be a
        // descendant of it. Anywhere else and the rig is simply never evaluated — no error, no
        // warning, the constraints just do nothing.
        GameObject animatorObject = animator.gameObject;
        RigBuilder builder = animatorObject.GetComponent<RigBuilder>();
        if (builder == null) builder = Undo.AddComponent<RigBuilder>(animatorObject);

        Transform rigTransform = animator.transform.Find(RigName);
        if (rigTransform != null) Undo.DestroyObjectImmediate(rigTransform.gameObject);

        GameObject rigObject = new GameObject(RigName);
        Undo.RegisterCreatedObjectUndo(rigObject, "Build Rider IK");
        rigObject.transform.SetParent(animator.transform, false);
        Rig rig = rigObject.AddComponent<Rig>();
        // Starts off. On foot the sockets are wherever the bike is parked, and a live rig would
        // stretch the rider's arms across the map towards it.
        rig.weight = 0f;

        int wired = 0;
        for (int i = 0; i < Limbs.Length; i++)
        {
            var limb = Limbs[i];
            Transform root = FindBone(animator.transform, limb.Root);
            Transform mid = FindBone(animator.transform, limb.Mid);
            Transform tip = FindBone(animator.transform, limb.Tip);
            if (root == null || mid == null || tip == null)
            {
                Debug.LogWarning($"[Traction] {limb.Constraint}: 본을 못 찾았다 " +
                                 $"({limb.Root} / {limb.Mid} / {limb.Tip}). 건너뛴다.");
                continue;
            }

            GameObject constraintObject = new GameObject(limb.Constraint);
            Undo.RegisterCreatedObjectUndo(constraintObject, "Build Rider IK");
            constraintObject.transform.SetParent(rigObject.transform, false);

            TwoBoneIKConstraint constraint = constraintObject.AddComponent<TwoBoneIKConstraint>();
            var data = constraint.data;
            data.root = root;
            data.mid = mid;
            data.tip = tip;
            data.target = sockets[i];
            // No hint transform: without one the solver keeps the elbow and knee in the plane the
            // animation already put them, which is what we want. A hint would override the motion
            // capture's own elbow placement with a fixed direction.
            data.hint = null;
            data.targetPositionWeight = 1f;
            // Rotation left at zero. Matching the socket's rotation as well would flatten the wrist
            // and ankle angles the capture supplies, and those read more than the exact contact.
            data.targetRotationWeight = 0f;
            data.hintWeight = 0f;
            constraint.data = data;
            wired++;
        }

        builder.layers.Clear();
        builder.layers.Add(new RigLayer(rig));
        EditorUtility.SetDirty(builder);

        SerializedObject so = new SerializedObject(rider);
        SerializedProperty property = so.FindProperty("riderRig");
        if (property != null)
        {
            property.objectReferenceValue = rig;
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(rider);
        }

        Selection.activeGameObject = gripL.gameObject;
        Debug.Log($"[Traction] 라이더 IK 생성: 제약 {wired}개. " +
                  "소켓 4개(SKT_Grip_L/R, SKT_Peg_L/R)를 실제 핸들·발판 위치로 옮길 것 — " +
                  "지금 위치는 시트 기준 추정치다.");
    }

    private static Transform EnsureSocket(Transform bikeRoot, string name, Transform seat, Vector3 offsetFromSeat)
    {
        Transform existing = bikeRoot.Find(name);
        if (existing != null) return existing;

        GameObject socket = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(socket, "Build Rider IK");
        socket.transform.SetParent(bikeRoot, false);
        socket.transform.localPosition = seat != null
            ? seat.localPosition + offsetFromSeat
            : offsetFromSeat;
        return socket.transform;
    }

    private static Transform FindBone(Transform root, string name)
    {
        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == name) return child;
        }
        return null;
    }
}
