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
//   - 몸을 뚫지 않게: 머리 구, 가슴·엉덩이 구 쌍(몸통), 양 어깨 구(sphereColliders — ClothSphereColliderPair)
// 이 파일이 하는 일은 설정뿐이다. Cloth를 손으로 설정하면 정점마다 "얼마나 움직여도 되는가"(Max Distance)를 붓으로 칠해야 하는데,
// 그건 재현이 안 되고 캐릭터를 바꾸면 처음부터 다시 해야 한다. 그래서 정점이 머리 중심에서 얼마나 먼지로 정한다 — 두피 근처는 0
// (스킨 그대로, 머리에 붙어 있음), 멀어질수록 크게(끝으로 갈수록 많이 흔들림).
//
// 충돌체는 트리거로, 'Ignore Raycast' 레이어에 둔다. 탄 라이더는 바이크 Rigidbody 아래에 붙으므로 그냥 충돌체를 달면 바이크 몸체의
// 일부가 되어 벽·땅과 부딪히고 관성 텐서도 바뀐다. 트리거는 질량 계산과 물리 충돌에서 빠지고, Cloth는 모양만 읽으므로 그대로 쓴다.
// 이 프로젝트의 레이캐스트는 모두 기본 마스크라 Ignore Raycast 레이어를 맞히지 않는다.
//
// 실행: Play가 아닐 때 Tools → Traction → 라이더 설정 → Setup Rider Hair Cloth. 씬의 캐릭터에 컴포넌트가 붙으므로 저장(Ctrl+S)은 사용자가 한다.
// 다시 실행하면 같은 것을 새로 만들지 않고 값만 다시 맞춘다.
public static class TractionRiderClothSetup
{
    // 머리카락 스킨 메시 이름. hairAcce(머리 장식)는 머리 본 하나에만 물린 단단한 장식이라 뺀다.
    // 수정(16일차): hairFront(앞머리)를 Cloth 대상에서 뺐다. 사용자 확인 — 바이크가 통통 튈 때 앞머리·윗머리가 같이 들썩이고,
    // 앞머리가 내려앉으면 가운데가 갈라져 그 사이로 머리(두피)가 보였다. 앞머리는 움직이는 것보다 빈틈이 안 보이는 게 중요하다.
    private static readonly string[] HairMeshes = { "hairBack" };
    // 추가 생성(16일차): 머리에 그대로 붙여 둘 머리카락 메시. 예전에 붙인 Cloth가 남아 있으면 지운다 — Cloth가 없으면 보통 스킨 메시처럼
    // 머리 본을 그대로 따라가고, 모든 정점을 0으로 묶은 Cloth와 모양은 같지만 시뮬레이션 비용이 없다.
    private static readonly string[] RigidHairMeshes = { "hairFront" };
    private const string ColliderPrefix = "ClothCollider_";

    [MenuItem("Tools/Traction/라이더 설정/Setup Rider Hair Cloth", false, 79)]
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
        // 수정(15일차, 세 번째): 몸통 캡슐 → 가슴 구·엉덩이 구를 잇는 쌍(ClothSphereColliderPair, Cloth 내장 — 두 구 사이를 원뿔로 잇는다).
        // 머리카락을 풀어 주면(아래 SetConstraints) 드리프트로 몸을 눕힐 때 등·어깨에 닿는데, 척추 아래 본에 고정된 막대 캡슐은 앉은
        // 자세에서 윗등과 어긋났다. 두 구가 각자 가슴·엉덩이 본에 붙으면 척추가 굽어도 등을 따라간다. 구는 본 위치(몸 한가운데)에 두고
        // 반지름을 어깨 폭의 0.3으로 — 등 겉면 안쪽에 머물러 머리카락의 원래 자리를 밀어내지 않게. 어깨에도 작은 구를 단다.
        Transform chest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
        if (chest == null) chest = animator.GetBoneTransform(HumanBodyBones.Chest);
        if (chest == null) chest = spine;
        Transform oldTorso = spine.Find(ColliderPrefix + "Torso");
        if (oldTorso != null) Undo.DestroyObjectImmediate(oldTorso.gameObject);
        SphereCollider chestSphere = EnsureSphere(chest, "Chest", chest.position, shoulder * 0.3f);
        SphereCollider hipSphere = EnsureSphere(hips, "Hips", hips.position, shoulder * 0.3f);
        SphereCollider shoulderL = EnsureSphere(armL, "Shoulder", armL.position, shoulder * 0.15f);
        SphereCollider shoulderR = EnsureSphere(armR, "Shoulder", armR.position, shoulder * 0.15f);

        // 2) 머리카락 메시마다 Cloth.
        int done = 0;
        string notes = "";
        foreach (SkinnedMeshRenderer skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            // 추가 생성(16일차): 고정할 메시는 남은 Cloth를 지우고 넘어간다(위 RigidHairMeshes 주석).
            if (System.Array.IndexOf(RigidHairMeshes, skin.name) >= 0)
            {
                Cloth leftover = skin.GetComponent<Cloth>();
                if (leftover != null)
                {
                    Undo.DestroyObjectImmediate(leftover);
                    notes += $"\n  {skin.name}: Cloth 제거 — 머리에 고정";
                }
                continue;
            }
            if (System.Array.IndexOf(HairMeshes, skin.name) < 0) continue;

            Cloth cloth = skin.GetComponent<Cloth>();
            if (cloth == null) cloth = Undo.AddComponent<Cloth>(skin.gameObject);
            Undo.RecordObject(cloth, "Setup Rider Hair Cloth");

            // 수정(15일차): 처음 값(굽힘 0.5, 감쇠 0.2, 공기 저항 0.5, 관성 1)은 사용자 녹화에서 너무 번잡했다 — 시속 100 km의 공기 저항이
            // 머리카락을 허용 거리 끝까지 밀어붙여 거기서 파닥거렸다. 한 덩어리로 뒤로 흐르며 천천히 흔들리게 바꿨다.
            // 수정(15일차, 두 번째): 노면 계단을 고친 뒤 사용자 평 — 평지에서는 잘게 떨기만 하고("퍼퍼퍼"), 큰 덜컹임에서만 펄럭인다.
            // 원하는 건 깃발처럼 크고 느리게 물결치는 것("펄럭펄럭"). 잔진동은 덜 받게(관성 0.2), 물결은 잘 생기고 오래 가게(굽힘 0.5,
            // 감쇠 0.25), 달리면 더 뒤로 흐르게(공기 저항 0.3) 했다. 물결을 일으키는 돌풍은 TractionClothWind가 속도에 맞춰 넣는다.
            // 수정(15일차, 세 번째): 사용자 평 — 드리프트로 몸을 좌우로 눕혀도 머리카락이 처음 모양 그대로 같이 기울기만 한다.
            // 끝을 25 cm 안에 묶어 두고(SetConstraints) 굽힘 강성으로 원래 모양을 지키게 해서, 중력 쪽으로 늘어질 수가 없었다.
            // 굽힘을 0.3으로 낮춰 중력에 따라 늘어지게 하고, 폭은 거의 풀었다(아래). 길이는 테더가 지킨다.
            // 수정(15일차, 네 번째): 묶음을 풀어도 서 있을 때 V자 모양 그대로였다(진단 사진). 뒷머리 메시가 머리·등을 감싸는 둥근
            // 껍데기라, 늘어나지 않기(신축 1.0)를 지키면 휠 수가 없다 — 둥근 그릇을 늘리지 않고 접을 수 없는 것과 같다. 신축을 0.6으로
            // 풀어 껍데기가 휘게 하고(길이는 테더가 잡는다), 굽힘은 0.1로.
            // 수정(15일차, 다섯 번째): 사용자 확인 — 신축 0.6으로 풀었더니 머리를 덮은 부분까지 통째로 움직여 얼굴 쪽으로 쏟아졌다.
            // 원하는 건 머리 아래로 늘어진 긴 가닥만 움직이는 것. 고정 기준을 머리 본 높이로 바꾸고(SetConstraints), 가닥은 리본처럼
            // 늘어나지 않고도 휘므로 신축을 0.9로 되돌렸다.
            cloth.useGravity = true;
            cloth.stretchingStiffness = 0.9f;     // 가닥이 늘어나 보이지 않게
            cloth.bendingStiffness = 0.2f;        // 중력·몸 기울기에 따라 늘어지고, 물결이 가닥을 따라 흘러가게
            cloth.damping = 0.2f;                 // 물결이 바로 죽지 않게
            cloth.worldVelocityScale = 0.3f;      // 공기 저항 — 달리면 뒤로 흐르는 정도
            // 수정(16일차): 0.3 → 0.1. 명조 느낌(TractionClothWind 머리 주석) — 흐름은 맞바람이 만들고, 차체 잔진동이 가닥을
            // 위아래로 까딱이게 하는 몫("통통" 후보)은 줄인다. 드리프트 전환 같은 큰 움직임은 맞바람 방향이 바뀌며 여전히 보인다.
            cloth.worldAccelerationScale = 0.1f;
            cloth.friction = 0.5f;
            cloth.useTethers = true;              // 끝이 고정점에서 너무 멀리 늘어나지 않게(풀어 준 대신 길이는 이것이 지킨다)
            cloth.capsuleColliders = new CapsuleCollider[0];
            cloth.sphereColliders = new[]
            {
                new ClothSphereColliderPair(headSphere),
                new ClothSphereColliderPair(chestSphere, hipSphere),   // 두 구 사이를 원뿔로 이은 몸통
                new ClothSphereColliderPair(shoulderL),
                new ClothSphereColliderPair(shoulderR),
            };

            // 수정(16일차): 머리 반지름(두피 층 구분용)은 더 쓰지 않는다 — SetConstraints 주석.
            notes += $"\n  {skin.name}: {SetConstraints(cloth, skin, headCenter, head.position.y)}";
            EditorUtility.SetDirty(cloth);
            done++;
        }

        // 추가 생성(15일차): 속도에 맞춰 돌풍을 넣는 컴포넌트(TractionClothWind). Cloth에는 WindZone이 안 걸려서 따로 둔다.
        TractionClothWind wind = animator.GetComponent<TractionClothWind>();
        if (wind == null) wind = Undo.AddComponent<TractionClothWind>(animator.gameObject);
        // 추가 생성(16일차): 바람 값도 여기서 직접 넣는다. 씬에 한 번 저장된 값은 코드 기본값을 바꿔도 따라오지 않는다 — 센 값(맞바람
        // 14·띄우기 4)이 저장된 뒤 기본값만 낮췄더니 그대로였다. Cloth 값처럼 이 도구를 다시 돌리면 같은 상태가 되게 한다.
        SerializedObject windSettings = new SerializedObject(wind);
        windSettings.FindProperty("headwindAt100").floatValue = 5f;
        windSettings.FindProperty("liftAt100").floatValue = 0f;
        windSettings.FindProperty("waveAt100").floatValue = 3f;
        windSettings.FindProperty("waveBaseHz").floatValue = 0.5f;
        windSettings.FindProperty("waveHzAt100").floatValue = 0.7f;
        windSettings.ApplyModifiedProperties();

        Debug.Log($"[Traction] 머리카락 Cloth 설정 {done}개 — 충돌체: 머리 구(반지름 {headRadius * 100f:0} cm), " +
                  $"가슴·엉덩이 구 쌍(반지름 {shoulder * 0.3f * 100f:0} cm), 어깨 구(반지름 {shoulder * 0.15f * 100f:0} cm){notes}\n" +
                  "씬은 저장하지 않았다(Ctrl+S). Inspector의 Cloth에서 값을 바로 만질 수 있다.");
    }

    // 정점마다 움직여도 되는 거리(Max Distance). 수정(15일차, 다섯 번째): 머리 본(두개저) 높이보다 위 — 머리를 덮은 부분 — 는 0
    // (머리에 붙어 있음), 그 아래로 늘어진 가닥은 내려간 만큼(최대 50 cm) 움직인다. 예전 기준(머리 중심에서 두피 반지름 바깥이면
    // 풀기)은 이 캐릭터의 부피 큰 머리카락에서 머리를 덮은 부분까지 풀어 버렸다. 높이는 설정할 때 자세(Play가 아닐 때의 T자세)로 잰다.
    // cloth.vertices가 어느 좌표계인지는 문서에 분명하지 않아서, 후보 해석 중 머리에 가장 가까운 쪽을 쓴다 — 머리카락 정점은
    // 머리에서 수십 cm 안에 있어야 맞는 해석이다.
    // 수정(15일차): 처음에는 렌더러 로컬(스케일 포함·제외) 둘만 봤는데 둘 다 머리에서 평균 1.7~1.9 m가 나왔다(정점이 발밑 원점
    // 근처 = 다른 본 기준 좌표). 렌더러의 루트 본 기준 해석을 후보에 더했다.
    // 수정(15일차, 여섯 번째): 사용자 요청 — 윗머리·앞머리는 고정이 아니라 아주 약한 물리로, 뒷머리 가닥의 움직임을 자연스럽게
    // 받쳐 주는 정도. 그래서 세 층으로 나눈다: 두피에 닿는 안쪽 층(머리 중심에서 머리 반지름 안)은 0, 머리를 덮은 바깥 머리카락과
    // 앞머리는 TopSway(1.2 cm), 머리 본 높이 아래로 늘어진 가닥은 TopSway + 내려간 거리(최대 50 cm) — 경계에서 값이 이어진다.
    // 수정(16일차): 세 층을 없애고 다섯 번째 기준으로 되돌렸다 — 머리 본 높이 위(머리를 덮은 윗머리)는 0, 아래로 늘어진 가닥만 내려간
    // 거리만큼(최대 50 cm). 사용자 확인: 바이크가 통통 튈 때 1.2 cm 흔들림이 윗머리·앞머리를 같이 들썩이게 했고, 앞머리가 내려앉으면
    // 가운데 빈틈으로 두피가 보였다. 앞머리는 아예 Cloth에서 뺐다(RigidHairMeshes). 경계(머리 본 높이)에서 값은 0에서 이어진다.
    private static string SetConstraints(Cloth cloth, SkinnedMeshRenderer skin, Vector3 headCenter, float hangStartY)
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

        ClothSkinningCoefficient[] coefficients = cloth.coefficients;
        int fixedCount = 0;   // 수정(16일차): 약한 흔들림 층(lightCount)은 없어졌다
        float longest = 0f;
        for (int i = 0; i < vertices.Length && i < coefficients.Length; i++)
        {
            // 수정(15일차): 두피에서 떨어진 거리의 80%(최대 35 cm) → 50%(최대 15 cm). 크게 움직일수록 번잡해 보였다(사용자 녹화).
            // 수정(15일차, 두 번째): 덜컹임 원인(노면 계단)을 고친 뒤에는 오히려 너무 작게 떨었다 — 펄럭일 폭을 60%(최대 25 cm)로.
            // 수정(15일차, 세 번째): 드리프트로 몸을 눕혀도 머리카락이 원래 모양 그대로였다(사용자 확인) — 거의 풀었다(최대 60 cm).
            // 수정(15일차, 다섯 번째): 기준을 "머리 중심에서 거리" → "머리 본 높이 아래로 내려간 거리"로(함수 머리 주석). 최대 50 cm.
            // 수정(15일차, 여섯 번째): 세 층(함수 위 주석). 두피 안쪽 층만 0, 나머지는 최소 TopSway.
            // 수정(16일차): 머리 본 높이 위는 0, 아래는 내려간 만큼(최대 50 cm) — 함수 위 주석.
            Vector3 world = toWorld.MultiplyPoint3x4(vertices[i]);
            float below = hangStartY - world.y;
            // 수정(16일차): 내려간 거리 × 1.2, 최대 50 → 80 cm. 명조 느낌으로 가닥이 뒤로 떠서 흐르려면 끝이 늘어진 자리에서 멀리
            // (60 cm 가닥이 뒤로 60° 눕으면 끝이 약 60 cm) 갈 수 있어야 한다. 길이는 테더가 지키므로 늘어나 보이지는 않는다.
            // 수정(16일차, 두 번째): 다시 내려간 거리 그대로, 최대 50 cm. 80 cm에서는 가닥이 수평까지 날리며 겉·안 두 겹이 벌어졌다.
            float max = Mathf.Min(Mathf.Max(0f, below), 0.5f);
            coefficients[i].maxDistance = max;
            coefficients[i].collisionSphereDistance = 0f;
            if (max <= 0f) fixedCount++;
            longest = Mathf.Max(longest, max);
        }
        cloth.coefficients = coefficients;
        return $"정점 {vertices.Length}개, 머리에 고정(머리 본 높이 위) {fixedCount}개, 늘어진 가닥 {vertices.Length - fixedCount}개, " +
               $"가장 많이 움직이는 끝 {longest * 100f:0} cm " +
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
