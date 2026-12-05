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

    [MenuItem("Tools/Traction/라이더 설정/Build Rider IK (Humanoid)", false, 55)]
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

        // Sockets hang off the bike, so they travel and lean with it and the hands stay planted
        // through a corner.
        //
        // 추가 생성: 예전에는 시트 기준 하드코딩 오프셋(±0.25, 0.15, 0.55)으로 놓고 "눈으로 끌어다
        // 맞춰라"라고 적어뒀다. 그 값은 4일차 리스케일(휠베이스 1.78m) 이전 수치였고 애초에
        // 눈대중이었다. 이제 TractionRiderSocketFitter가 모델 형상에서 읽는다.
        //
        // 이미 있는 소켓은 건드리지 않는다 — 핸들로 맞춰둔 위치가 빌더 재실행에 덮이면 안 된다.
        TractionRiderSocketFitter.EnsureSockets(bike,
            out Transform gripL, out Transform gripR, out Transform pegL, out Transform pegR);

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
            // 추가 생성: 손만 회전 가중치를 준다.
            //
            // 처음에는 넷 다 0이었다 — 소켓 각도를 맞추면 모캡의 손목·발목 각도가 뭉개지고 그쪽이
            // 접점보다 눈에 띈다고 봤는데, 실제로 보니 반대였다. 모캡이 팩 자체의 바이크 핸들
            // 각도를 들고 오기 때문에, 손이 봉에 닿아도 쥔 각도가 아니라 다른 바이크의 각도로
            // 얹혀 있는 모양이 된다.
            //
            // 발은 0으로 남긴다. 발판은 평평해서 각도가 덜 드러나고, 모캡의 발목 각도가 자세를
            // 만드는 몫이 손목보다 크다.
            //
            // 1이 아니라 0.85인 건 소켓 각도가 계산값이기 때문이다. 조금 남겨두면 모캡이 그 오차를
            // 흡수한다. 손이 뒤집혀 보이면 이 값을 0으로 내리는 게 첫 번째 대응이다.
            bool isHand = limb.Constraint.StartsWith("IK_Hand");
            data.targetRotationWeight = isHand ? 0.85f : 0f;
            data.hintWeight = 0f;
            constraint.data = data;
            wired++;
        }

        builder.layers.Clear();
        builder.layers.Add(new RigLayer(rig));
        EditorUtility.SetDirty(builder);

        // 추가 생성: 손가락 감기. IK가 손을 봉에 데려다 놓아도 손가락은 편 채로 남는데, 원인이
        // IK가 아니라 리타겟이라 IK로는 못 고친다 — 모캡에 손가락 커브가 없어서 바인드 포즈가
        // 그대로 남는다. 리그 가중치를 따라가므로 손이 봉으로 가는 동안 같이 쥐어진다.
        TractionRiderHandGrip grip = animatorObject.GetComponent<TractionRiderHandGrip>();
        if (grip == null) grip = Undo.AddComponent<TractionRiderHandGrip>(animatorObject);

        SerializedObject gripSerialized = new SerializedObject(grip);
        gripSerialized.FindProperty("sourceRig").objectReferenceValue = rig;
        gripSerialized.ApplyModifiedProperties();
        EditorUtility.SetDirty(grip);

        // 추가 생성: 치마. 손가락과 원인이 같아서(리타겟이 매핑 안 된 본을 안 건드린다) 여기서
        // 같이 붙인다. 다만 탑승 전용이 아니다 — 허벅지 위치만 보고 돌기 때문에 도보에서도
        // 그대로 듣고, 리그 가중치와도 무관하다.
        bool skirtAdded = animatorObject.GetComponent<TractionSkirtDriver>() == null;
        if (skirtAdded)
        {
            Undo.AddComponent<TractionSkirtDriver>(animatorObject);
        }

        SerializedObject so = new SerializedObject(rider);
        SerializedProperty property = so.FindProperty("riderRig");
        if (property != null)
        {
            property.objectReferenceValue = rig;
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(rider);
        }

        // 추가 생성: 선택을 바이크 루트에 둔다. 소켓 미세조정은 이제 소켓 오브젝트를 직접 고르는
        // 게 아니라 바이크의 Inspector와 Scene 뷰 핸들에서 하기 때문이다.
        Selection.activeGameObject = bike.gameObject;
        // 추가 생성: 무엇을 붙였는지까지 찍는다. 이 툴이 이제 IK 말고도 두 컴포넌트를 다는데,
        // 그것들은 Play를 눌러야 Awake가 돌아서 자기 로그를 낸다 — 여기서 안 알려주면
        // "툴을 돌렸는데 아무 말도 없다"로 보인다.
        Debug.Log($"[Traction] 라이더 IK 생성: 제약 {wired}개, 손목 회전 가중치 0.85. " +
                  $"'{animatorObject.name}'에 손가락 구동({(grip != null ? "OK" : "실패")})과 " +
                  $"치마 구동({(skirtAdded ? "새로 붙임" : "이미 있음")})도 달았다 — " +
                  "이 둘의 진단 로그는 Play를 눌러야 나온다.\n" +
                  "소켓 위치와 리치 비율은 Bike의 Inspector에서 확인하고, 미세조정은 Scene 뷰 핸들로 할 것.");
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
