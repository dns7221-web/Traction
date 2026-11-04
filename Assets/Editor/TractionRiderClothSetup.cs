using UnityEditor;
using UnityEngine;

// 추가 생성(15일차): 라이더 머리카락에 유니티 내장 Cloth 물리를 건다.
//
// 이 캐릭터의 머리카락 본(Backhair_01~05_L/R, Hair_Front_*, Hair_Side_*)은 휴머노이드 매핑 밖이라 애니메이션이 아무것도 쓰지
// 않는다 — 바인드 자세 그대로 굳어 있었다. 사용자 요청: 달릴 때 머리카락·옷에 물리 법칙이 걸리게, 단 유니티 내장 기능으로 되는 건
// 직접 짜지 말 것. 그래서 물리는 전부 Cloth 컴포넌트(PhysX 천 시뮬레이션)가 한다.
//   - 중력: useGravity
//   - 관성(가속·제동·코너에서 흔들림): worldAccelerationScale
//   - 공기 저항(빨리 달릴수록 뒤로 날림): worldVelocityScale — 유니티 문서가 "SkinnedMeshRenderer의 공기 마찰"이라고 부르는 값
//   - 몸을 뚫지 않게: 머리 구, 몸통 캡슐 충돌체(sphereColliders, capsuleColliders)
// 이 파일이 하는 일은 설정뿐이다. Cloth를 손으로 설정하면 정점마다 "얼마나 움직여도 되는가"(Max Distance)를 붓으로 칠해야 하는데,
// 그건 재현이 안 되고 캐릭터를 바꾸면 처음부터 다시 해야 한다. 그래서 정점이 머리 중심에서 얼마나 먼지로 정한다 — 두피 근처는 0
// (스킨 그대로, 머리에 붙어 있음), 멀어질수록 크게(끝으로 갈수록 많이 흔들림).
//
// 충돌체는 트리거로, 'Ignore Raycast' 레이어에 둔다. 탄 라이더는 바이크 Rigidbody 아래에 붙으므로 그냥 충돌체를 달면 바이크 몸체의
// 일부가 되어 벽·땅과 부딪히고 관성 텐서도 바뀐다. 트리거는 질량 계산과 물리 충돌에서 빠지고, Cloth는 모양만 읽으므로 그대로 쓴다.
// 이 프로젝트의 레이캐스트는 모두 기본 마스크라 Ignore Raycast 레이어를 맞히지 않는다.
//
// 실행: Play가 아닐 때 Tools → Traction → Setup Rider Hair Cloth. 씬의 캐릭터에 컴포넌트가 붙으므로 저장(Ctrl+S)은 사용자가 한다.
// 다시 실행하면 같은 것을 새로 만들지 않고 값만 다시 맞춘다.
public static class TractionRiderClothSetup
{
    // 머리카락 스킨 메시 이름. hairAcce(머리 장식)는 머리 본 하나에만 물린 단단한 장식이라 뺀다.
    private static readonly string[] HairMeshes = { "hairBack", "hairFront" };
    private const string ColliderPrefix = "ClothCollider_";

    [MenuItem("Tools/Traction/Setup Rider Hair Cloth")]
    public static void SetupHairCloth()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Setup Rider Hair Cloth", "Play를 끈 뒤 실행할 것. Play 중에 붙인 컴포넌트는 Play를 끄면 사라진다.", "확인");
            return;
        }
        TractionRideController rider = Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        Animator animator = rider != null ? rider.GetComponentInChildren<Animator>() : null;
        if (animator == null || !animator.isHuman)
        {
            Debug.LogError("[Traction] 씬에 휴머노이드 캐릭터(TractionRideController)가 없다.");
            return;
        }

        Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
        Transform neck = animator.GetBoneTransform(HumanBodyBones.Neck);
        Transform spine = animator.GetBoneTransform(HumanBodyBones.Spine);
        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Transform armL = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform armR = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        Transform headEnd = FindChild(head, "Head_End");
        if (head == null || neck == null || spine == null || hips == null || armL == null || armR == null || headEnd == null)
        {
            Debug.LogError("[Traction] 머리·목·척추·엉덩이·위팔 본이나 Head_End를 찾지 못했다.");
            return;
        }

        // 1) 충돌체. 크기는 본 사이 거리에서 잰다(캐릭터를 키우거나 바꿔도 맞게).
        //    머리: 머리 본(두개저)과 Head_End(정수리)의 가운데, 반지름은 그 거리의 절반.
        //    몸통: 척추 → 목 캡슐, 반지름은 어깨 폭(양 위팔 뿌리 사이)의 1/3 — 앞뒤로 납작한 몸통이라 폭의 절반보다 작게.
        //    엉덩이: 엉덩이 본에서 조금 뒤, 반지름은 어깨 폭의 1/2 — 앉았을 때 긴 뒷머리 끝이 엉덩이·안장 속으로 들어가지 않게.
        Vector3 headCenter = (head.position + headEnd.position) * 0.5f;
        float headRadius = Vector3.Distance(head.position, headEnd.position) * 0.5f;
        float shoulder = Vector3.Distance(armL.position, armR.position);
        SphereCollider headSphere = EnsureSphere(head, "Head", headCenter, headRadius);
        // 수정(15일차): 몸통 반지름을 어깨 폭의 1/3 → 0.22로 줄이고 엉덩이 구는 없앴다. 사용자 녹화에서 뒷머리가 날개처럼 양옆으로
        // 펴졌다 쏠렸다를 반복했는데, 충돌체가 머리카락의 원래 자리(스킨 위치)까지 파고들어 끝을 계속 옆으로 밀어낸 탓이다.
        // 움직일 수 있는 거리를 줄였으니(아래 SetConstraints) 엉덩이까지 막을 필요도 없다.
        CapsuleCollider torso = EnsureCapsule(spine, "Torso", spine.position, neck.position, shoulder * 0.22f);
        Transform oldHips = hips.Find(ColliderPrefix + "Hips");
        if (oldHips != null) Undo.DestroyObjectImmediate(oldHips.gameObject);

        // 2) 머리카락 메시마다 Cloth.
        int done = 0;
        string notes = "";
        foreach (SkinnedMeshRenderer skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (System.Array.IndexOf(HairMeshes, skin.name) < 0) continue;

            Cloth cloth = skin.GetComponent<Cloth>();
            if (cloth == null) cloth = Undo.AddComponent<Cloth>(skin.gameObject);
            Undo.RecordObject(cloth, "Setup Rider Hair Cloth");

            // 수정(15일차): 처음 값(굽힘 0.5, 감쇠 0.2, 공기 저항 0.5, 관성 1)은 사용자 녹화에서 너무 번잡했다 — 시속 100 km의 공기 저항이
            // 머리카락을 허용 거리 끝까지 밀어붙여 거기서 파닥거렸다. 한 덩어리로 뒤로 흐르며 천천히 흔들리게 바꿨다.
            // 수정(15일차, 두 번째): 노면 계단을 고친 뒤 사용자 평 — 평지에서는 잘게 떨기만 하고("퍼퍼퍼"), 큰 덜컹임에서만 펄럭인다.
            // 원하는 건 깃발처럼 크고 느리게 물결치는 것("펄럭펄럭"). 잔진동은 덜 받게(관성 0.2), 물결은 잘 생기고 오래 가게(굽힘 0.5,
            // 감쇠 0.25), 달리면 더 뒤로 흐르게(공기 저항 0.3) 했다. 물결을 일으키는 돌풍은 TractionClothWind가 속도에 맞춰 넣는다.
            cloth.useGravity = true;
            cloth.stretchingStiffness = 1f;       // 늘어나지 않게
            cloth.bendingStiffness = 0.5f;        // 물결이 가닥을 따라 흘러가게
            cloth.damping = 0.25f;                // 물결이 바로 죽지 않게
            cloth.worldVelocityScale = 0.3f;      // 공기 저항 — 달리면 뒤로 흐르는 정도
            cloth.worldAccelerationScale = 0.2f;  // 노면 잔진동이 그대로 떨림이 되지 않게(가속·제동·코너의 관성은 남는다)
            cloth.friction = 0.5f;
            cloth.useTethers = true;              // 끝이 고정점에서 너무 멀리 늘어나지 않게
            cloth.capsuleColliders = new[] { torso };
            cloth.sphereColliders = new[] { new ClothSphereColliderPair(headSphere) };

            notes += $"\n  {skin.name}: {SetConstraints(cloth, skin, headCenter, headRadius)}";
            EditorUtility.SetDirty(cloth);
            done++;
        }

        // 추가 생성(15일차): 속도에 맞춰 돌풍을 넣는 컴포넌트(TractionClothWind). Cloth에는 WindZone이 안 걸려서 따로 둔다.
        if (animator.GetComponent<TractionClothWind>() == null) Undo.AddComponent<TractionClothWind>(animator.gameObject);

        Debug.Log($"[Traction] 머리카락 Cloth 설정 {done}개 — 충돌체: 머리 구(반지름 {headRadius * 100f:0} cm), " +
                  $"몸통 캡슐(반지름 {shoulder * 0.22f * 100f:0} cm){notes}\n" +
                  "씬은 저장하지 않았다(Ctrl+S). Inspector의 Cloth에서 값을 바로 만질 수 있다.");
    }

    // 정점마다 움직여도 되는 거리(Max Distance). 머리 중심에서 두피(머리 반지름 × 1.15)까지는 0, 그 바깥은 두피에서 떨어진 거리의
    // 60%(끝으로 갈수록 많이 흔들림, 최대 25 cm).
    // cloth.vertices가 어느 좌표계인지는 문서에 분명하지 않아서, 후보 해석 중 머리에 가장 가까운 쪽을 쓴다 — 머리카락 정점은
    // 머리에서 수십 cm 안에 있어야 맞는 해석이다.
    // 수정(15일차): 처음에는 렌더러 로컬(스케일 포함·제외) 둘만 봤는데 둘 다 머리에서 평균 1.7~1.9 m가 나왔다(정점이 발밑 원점
    // 근처 = 다른 본 기준 좌표). 렌더러의 루트 본 기준 해석을 후보에 더했다.
    private static string SetConstraints(Cloth cloth, SkinnedMeshRenderer skin, Vector3 headCenter, float headRadius)
    {
        Vector3[] vertices = cloth.vertices;
        if (vertices == null || vertices.Length == 0) return "정점 없음 — 건너뜀";

        Transform rootBone = skin.rootBone != null ? skin.rootBone : skin.transform;
        // 메시 공간(바인드 때 좌표) → 머리 본에 단단히 붙었다고 보고 지금 월드로: 머리 본의 localToWorld × 그 본의 바인드 포즈.
        // 두피 근처 정점(고정할 정점)은 머리 본에 물려 있어서 이 해석이 정확하다.
        Matrix4x4 viaHead = skin.transform.localToWorldMatrix;
        Matrix4x4[] bindposes = skin.sharedMesh != null ? skin.sharedMesh.bindposes : new Matrix4x4[0];
        for (int b = 0; b < skin.bones.Length && b < bindposes.Length; b++)
        {
            if (skin.bones[b] != null && skin.bones[b].name.StartsWith("Head")) viaHead = skin.bones[b].localToWorldMatrix * bindposes[b];
        }
        (string Name, Matrix4x4 Matrix)[] candidates =
        {
            ("렌더러 로컬", skin.transform.localToWorldMatrix),
            ("렌더러 로컬, 스케일 제외", Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one)),
            ($"루트 본({rootBone.name}) 로컬", rootBone.localToWorldMatrix),
            ($"루트 본({rootBone.name}) 로컬, 스케일 제외", Matrix4x4.TRS(rootBone.position, rootBone.rotation, Vector3.one)),
            ("메시 공간 → 머리 본 바인드", viaHead),
        };
        int best = 0;
        float bestMean = float.MaxValue;
        for (int c = 0; c < candidates.Length; c++)
        {
            float mean = 0f;
            foreach (Vector3 v in vertices) mean += Vector3.Distance(candidates[c].Matrix.MultiplyPoint3x4(v), headCenter);
            mean /= vertices.Length;
            if (mean < bestMean)
            {
                bestMean = mean;
                best = c;
            }
        }
        Matrix4x4 toWorld = candidates[best].Matrix;
        if (bestMean > 0.6f) return $"정점 좌표계를 못 맞춤(가장 가까운 해석도 머리까지 평균 {bestMean * 100f:0} cm) — 건너뜀";

        float scalp = headRadius * 1.15f;
        ClothSkinningCoefficient[] coefficients = cloth.coefficients;
        int fixedCount = 0;
        float longest = 0f;
        for (int i = 0; i < vertices.Length && i < coefficients.Length; i++)
        {
            float d = Vector3.Distance(toWorld.MultiplyPoint3x4(vertices[i]), headCenter);
            // 수정(15일차): 두피에서 떨어진 거리의 80%(최대 35 cm) → 50%(최대 15 cm). 크게 움직일수록 번잡해 보였다(사용자 녹화).
            // 수정(15일차, 두 번째): 덜컹임 원인(노면 계단)을 고친 뒤에는 오히려 너무 작게 떨었다 — 펄럭일 폭을 60%(최대 25 cm)로.
            float max = Mathf.Clamp((d - scalp) * 0.6f, 0f, 0.25f);
            coefficients[i].maxDistance = max;
            coefficients[i].collisionSphereDistance = 0f;
            if (max <= 0f) fixedCount++;
            longest = Mathf.Max(longest, max);
        }
        cloth.coefficients = coefficients;
        return $"정점 {vertices.Length}개, 머리에 고정 {fixedCount}개, 가장 많이 움직이는 끝 {longest * 100f:0} cm " +
               $"(좌표 해석: {candidates[best].Name}, 머리까지 평균 {bestMean * 100f:0} cm)";
    }

    // 본 아래 자식으로 구 충돌체를 만든다(있으면 다시 맞춘다). 반지름은 월드 크기로 받아 자식의 스케일로 나눈다.
    private static SphereCollider EnsureSphere(Transform bone, string name, Vector3 center, float radius)
    {
        Transform child = EnsureChild(bone, name);
        child.position = center;
        child.rotation = bone.rotation;
        SphereCollider sphere = child.GetComponent<SphereCollider>();
        if (sphere == null) sphere = Undo.AddComponent<SphereCollider>(child.gameObject);
        Undo.RecordObject(sphere, "Setup Rider Hair Cloth");
        sphere.center = Vector3.zero;
        sphere.radius = radius / Mathf.Max(1e-4f, child.lossyScale.x);
        sphere.isTrigger = true;
        return sphere;
    }

    // a에서 b까지 이어지는 캡슐(반지름 radius, 월드 크기). 자식의 위쪽(Y)을 a→b로 돌리고 높이는 길이 + 양 끝 반구.
    private static CapsuleCollider EnsureCapsule(Transform bone, string name, Vector3 a, Vector3 b, float radius)
    {
        Transform child = EnsureChild(bone, name);
        child.position = (a + b) * 0.5f;
        child.rotation = Quaternion.FromToRotation(Vector3.up, b - a);
        CapsuleCollider capsule = child.GetComponent<CapsuleCollider>();
        if (capsule == null) capsule = Undo.AddComponent<CapsuleCollider>(child.gameObject);
        Undo.RecordObject(capsule, "Setup Rider Hair Cloth");
        float scale = Mathf.Max(1e-4f, child.lossyScale.x);
        capsule.center = Vector3.zero;
        capsule.direction = 1;
        capsule.radius = radius / scale;
        capsule.height = (Vector3.Distance(a, b) + radius * 2f) / scale;
        capsule.isTrigger = true;
        return capsule;
    }

    private static Transform EnsureChild(Transform bone, string name)
    {
        Transform child = bone.Find(ColliderPrefix + name);
        if (child == null)
        {
            GameObject go = new GameObject(ColliderPrefix + name);
            Undo.RegisterCreatedObjectUndo(go, "Setup Rider Hair Cloth");
            child = go.transform;
            Undo.SetTransformParent(child, bone, "Setup Rider Hair Cloth");
            child.localScale = Vector3.one;
        }
        Undo.RecordObject(child, "Setup Rider Hair Cloth");
        child.gameObject.layer = 2;   // Ignore Raycast — 기본 레이캐스트가 맞히지 않는다(파일 머리 주석)
        return child;
    }

    private static Transform FindChild(Transform root, string name)
    {
        if (root == null) return null;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name) return t;
        }
        return null;
    }
}
