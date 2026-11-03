using UnityEngine;
using UnityEngine.Animations.Rigging;

// 추가 생성(14일차): 바이크에 맞춘 라이더 자세 — 손잡이까지 몸으로 마중 나가고, 발은 발판 위에 얹는다.
//
// 라이더 IK(TwoBoneIK)는 팔꿈치·무릎만 굽혔다 폈다 할 뿐 몸통을 움직이지 않는다. 진단(Tools → Traction → Report Rider Fit)으로
// 재 보니 어깨에서 손잡이까지가 옆 26 cm, 위 20 cm, 앞 40 cm로 팔 길이(위팔+아래팔 0.421 m)의 124%였다. IK가 100% 걸려도
// 손목이 10 cm 모자라서, 팔을 다 편 채 손가락만 허공에서 오므렸다. 핸들이 높고 넓은 초퍼에 팔이 짧은 캐릭터를 태운 데다,
// 탑승 모캡이 스포츠 바이크용이라 상체가 앞으로 숙어 있어서다. 발도 모캡의 발끝 내린 자세 그대로라 신발이 발판 아래로 내려갔다.
//
// 사람은 이럴 때 팔만 뻗지 않는다. 엉덩이를 안장 앞으로 당겨 앉고, 필요하면 상체를 기울이고, 어깨를 내민다.
// 이 컴포넌트가 그것을 한다. 게임에서 "전신 IK"(손이 몸통을 끌어당기는 IK)가 하는 일을 필요한 만큼만 직접 푼 것이다.
// 1) 안장 위 미끄러지기(0 ~ maxSeatSlide)와 상체 기울기(−maxLeanBack ~ +maxLeanForward)를 격자로 훑어, 두 손이 다
//    targetReach 안에 들어오는 조합 중 자세 변화가 가장 작은 것을 고른다. 기울기는 비싸게, 미끄러지기는 싸게 친다 —
//    처음에는 같은 무게로 쳤더니 상체를 22° 더 숙여 머리가 핸들 뒤로 숨는 스포츠 바이크 자세가 나왔다(사용자 확인).
//    초퍼는 상체를 세우고 팔을 들어 잡는다. 매 프레임 고르되 부드럽게 따라간다.
// 2) 남는 거리는 어깨(쇄골)를 손잡이 쪽으로 최대 maxShoulderTurn만큼 돌려 메운다.
// 3) 팔과 다리는 직접 투본 IK로 다시 푼다. 상체·엉덩이가 움직이면 Animation Rigging이 이미 풀어 둔 팔다리가 소켓에서 벗어나기
//    때문이다. 굽는 방향은 정해 준다(팔꿈치 바깥·아래, 무릎 앞·바깥). 모캡의 팔꿈치 방향을 그대로 쓰면 스포츠 바이크용
//    자세라 높은 핸들에서 어중간하게 꺾였다(사용자 확인).
// 4) 발은 발판 소켓보다 pegLift만큼 올리고, 발끝을 바이크 앞쪽(footPitch만큼 위)으로 돌려 신발 바닥이 발판에 얹히게 한다.
// 손목 각도는 Animation Rigging이 소켓에 맞춘 결과를 그대로 되돌려 놓는다. 머리는 상체 기울기만큼 거의 반대로 돌려 앞을 보게 둔다.
//
// Animation Rigging 제약으로 만들지 않고 LateUpdate에서 직접 푼 이유: 몸통을 먼저 움직이고 그다음 팔다리를 풀어야 하는데,
// 리그 안에서 그 순서를 만들려면 몸통용 제약과 매 프레임 갱신되는 목표 오브젝트가 따로 필요하다. 안장 미끄러지기는 리그로
// 할 수 없는 루트 이동이기도 하다. 계산은 격자 몇백 칸의 거리 계산뿐이라 비용이 거의 없다.
//
// 라이더 IK 리그의 가중치(탑승할 때 0 → 1로 페이드)를 그대로 따른다. 걸어 다닐 때는 아무것도 하지 않는다.
// TractionRideController가 시작할 때 라이더에 없으면 붙인다(씬 파일 변경 없음).
[RequireComponent(typeof(Animator))]
public class TractionRiderReach : MonoBehaviour
{
    [Header("손잡이까지")]
    [Tooltip("팔 길이 대비 이 비율까지 닿게 한다. 1이면 팔이 완전히 펴진다. 높은 핸들은 팔을 거의 펴서 잡는다.")]
    [SerializeField, Range(0.8f, 1f)] private float targetReach = 0.98f;
    [Tooltip("모캡 자세보다 더 앞으로 숙일 수 있는 최대 각도(도).")]
    [SerializeField] private float maxLeanForward = 12f;
    [Tooltip("모캡 자세보다 더 세울 수 있는 최대 각도(도). 손잡이가 높으면 세워야 어깨가 올라간다.")]
    [SerializeField] private float maxLeanBack = 15f;
    [Tooltip("안장 위에서 앞으로 당겨 앉을 수 있는 최대 거리(m).")]
    [SerializeField] private float maxSeatSlide = 0.16f;
    [Tooltip("상체 기울기의 비용(미끄러지기 대비). 클수록 숙이기보다 당겨 앉기를 먼저 쓴다.")]
    [SerializeField] private float leanCost = 1f;
    [SerializeField] private float slideCost = 0.2f;
    [Tooltip("어깨(쇄골)를 손잡이 쪽으로 돌릴 수 있는 최대 각도(도).")]
    [SerializeField] private float maxShoulderTurn = 15f;
    [Tooltip("상체 기울기만큼 머리를 반대로 돌리는 비율. 1이면 시선이 모캡 그대로, 0이면 상체와 같이 숙인다.")]
    [SerializeField, Range(0f, 1f)] private float headCounter = 0.9f;

    [Header("발판")]
    [Tooltip("발목을 발판 소켓보다 더 올리는 높이(m). 소켓은 발판 위 6 cm(발목 높이)지만, 발을 앞으로 뻗으면 신발 바닥이 더 내려간다.")]
    [SerializeField] private float pegLift = 0.04f;
    [Tooltip("발끝을 바이크 앞쪽에서 위로 드는 각도(도). 포워드 컨트롤에서는 발바닥이 거의 수평이고 발끝이 살짝 들린다.")]
    [SerializeField] private float footPitch = 10f;

    [Tooltip("자세 변화를 따라가는 시간(초). 짧으면 핸들을 꺾을 때 상체가 덜컥거린다.")]
    [SerializeField] private float settleTime = 0.2f;

    // 팔 또는 다리 하나. Side는 바이크 중심선 기준 −1(왼쪽) / +1(오른쪽).
    private struct Limb
    {
        public Transform Shoulder, Upper, Lower, End, Toe, Target;
        public float Side;
        public bool Valid => Upper != null && Lower != null && End != null && Target != null;
    }

    private Rig rig;
    private TractionRideController rideController;
    private Transform root;          // 안장에 붙는 라이더 루트(미끄러지기를 거는 대상)
    private Transform[] spine;       // 아래에서 위로: Spine, Chest, UpperChest(있으면)
    private Transform head;
    private Limb leftArm, rightArm, leftLeg, rightLeg;

    private Transform mountedOn;     // 마지막으로 본 루트의 부모(안장). 바뀌면 다시 탄 것이다.
    private Vector3 baseLocalPosition;
    private float lean, leanVelocity;
    private float slide, slideVelocity;

    // 진단용: 지금 고른 기울기·미끄러짐. Report Rider Fit이 읽는다.
    public float Lean => lean;
    public float SeatSlide => slide;
    public Vector3 BaseLocalPosition => baseLocalPosition;
    public Vector3 RootLocalPosition => root != null ? root.localPosition : Vector3.zero;

    private void Awake()
    {
        Animator animator = GetComponent<Animator>();
        rig = GetComponentInChildren<Rig>();
        rideController = GetComponentInParent<TractionRideController>();
        root = rideController != null ? rideController.transform : transform;

        Transform s = animator.GetBoneTransform(HumanBodyBones.Spine);
        Transform c = animator.GetBoneTransform(HumanBodyBones.Chest);
        Transform u = animator.GetBoneTransform(HumanBodyBones.UpperChest);
        spine = System.Array.FindAll(new[] { s, c, u }, b => b != null);
        head = animator.GetBoneTransform(HumanBodyBones.Head);

        leftArm = BuildLimb(animator, -1f, HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm,
                            HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, null);
        rightArm = BuildLimb(animator, 1f, HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm,
                             HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, null);
        leftLeg = BuildLimb(animator, -1f, null, HumanBodyBones.LeftUpperLeg,
                            HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
        rightLeg = BuildLimb(animator, 1f, null, HumanBodyBones.RightUpperLeg,
                             HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
        if (spine.Length == 0 || !leftArm.Valid || !rightArm.Valid)
        {
            Debug.LogWarning("[Traction] 자세 보정에 필요한 척추·팔 본이나 손잡이 IK 타깃을 찾지 못했다. 비활성화한다.");
            enabled = false;
        }
    }

    // 본은 아바타에서, 소켓은 라이더 IK 리그의 TwoBoneIK 중 팁이 이 손·발인 것의 타깃에서 가져온다.
    // 소켓을 이름으로 찾지 않는 이유: 리그가 실제로 겨냥하는 것과 같은 것을 써야 둘이 어긋나지 않는다.
    private Limb BuildLimb(Animator animator, float side, HumanBodyBones? shoulder, HumanBodyBones upper,
        HumanBodyBones lower, HumanBodyBones end, HumanBodyBones? toe)
    {
        Limb limb = new Limb
        {
            Side = side,
            Shoulder = shoulder.HasValue ? animator.GetBoneTransform(shoulder.Value) : null,
            Upper = animator.GetBoneTransform(upper),
            Lower = animator.GetBoneTransform(lower),
            End = animator.GetBoneTransform(end),
            Toe = toe.HasValue ? animator.GetBoneTransform(toe.Value) : null,
        };
        foreach (TwoBoneIKConstraint ik in GetComponentsInChildren<TwoBoneIKConstraint>(true))
        {
            if (ik.data.tip == limb.End) limb.Target = ik.data.target;
        }
        return limb;
    }

    private void LateUpdate()
    {
        float weight = rig != null ? rig.weight : 0f;
        bool riding = rideController == null || rideController.IsRiding;

        // 다시 탔으면(부모가 바뀌었으면) 안장 위 기준 자리를 새로 잡는다. 탑승 컨트롤러가 이번 프레임에 엉덩이를
        // 안장에 맞춰 둔 자리다(SeatHipsOnAnchor).
        if (root.parent != mountedOn)
        {
            mountedOn = root.parent;
            baseLocalPosition = root.localPosition;
            lean = leanVelocity = slide = slideVelocity = 0f;
        }
        if (!riding || weight <= 0.001f) return;

        Transform bike = leftArm.Target.parent;
        Vector3 sideAxis = bike.right, up = bike.up, forward = bike.forward;
        Vector3 pivot = spine[0].position;
        float armL = LimbLength(leftArm), armR = LimbLength(rightArm);

        // 1) 미끄러짐·기울기 조합마다 두 손의 닿는 비율을 잰다. 기준 자세는 이번 프레임에 애니메이터와 라이더 IK가 만든 것이다 —
        //    척추는 애니메이터가 매 프레임 다시 쓰므로 기울기 0에서 출발하고, 라이더 루트는 애니메이션이 안 건드리므로 지난 프레임의
        //    미끄러짐(slide × 가중치)이 이미 들어가 있다. 어깨는 척추 아래쪽을 축으로 통째로 돈다고 근사한다(실제로는 마디마다 나눠 돌린다).
        float current = slide * weight;
        float bestCost = float.MaxValue, bestLean = lean, bestSlide = slide;
        for (float s = 0f; s <= maxSeatSlide + 1e-4f; s += 0.01f)
        {
            Vector3 shift = forward * (s - current);
            for (float a = -maxLeanBack; a <= maxLeanForward + 1e-4f; a += 1f)
            {
                Quaternion turn = Quaternion.AngleAxis(a, sideAxis);
                float over = Mathf.Max(
                    Overreach(leftArm.Upper.position, leftArm.Target.position, armL, pivot, turn, shift),
                    Overreach(rightArm.Upper.position, rightArm.Target.position, armR, pivot, turn, shift));
                // 닿는 것이 먼저고, 그다음은 모캡 자세에서 덜 벗어난 쪽. 기울기는 비싸게, 당겨 앉기는 싸게 친다(파일 머리 주석).
                float cost = over * 100f
                             + Mathf.Abs(a) / Mathf.Max(1f, Mathf.Max(maxLeanForward, maxLeanBack)) * leanCost
                             + s / Mathf.Max(0.01f, maxSeatSlide) * slideCost;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestLean = a;
                    bestSlide = s;
                }
            }
        }
        lean = Mathf.SmoothDamp(lean, bestLean, ref leanVelocity, settleTime);
        slide = Mathf.SmoothDamp(slide, bestSlide, ref slideVelocity, settleTime);

        // 안장 위 미끄러지기: 라이더 루트를 안장 기준 앞으로. 다리는 아래 4)에서 같은 프레임에 다시 발판에 맞춘다.
        root.localPosition = baseLocalPosition + Vector3.forward * (slide * weight);

        // 상체 기울기: 척추 마디마다 나눠 돌린다. 부모부터 돌리므로 위로 갈수록 누적돼 맨 위에서 전체 각도가 된다.
        float applied = lean * weight;
        foreach (Transform bone in spine)
        {
            bone.rotation = Quaternion.AngleAxis(applied / spine.Length, sideAxis) * bone.rotation;
        }
        if (head != null) head.rotation = Quaternion.AngleAxis(-applied * headCounter, sideAxis) * head.rotation;

        // 2)·3) 어깨를 내밀고 팔을 다시 푼다. 팔꿈치는 바깥·아래로.
        ReachArm(leftArm, armL, weight, up, sideAxis);
        ReachArm(rightArm, armR, weight, up, sideAxis);

        // 4) 다리: 발목을 발판 위 pegLift로, 무릎은 앞·바깥으로. 발끝은 앞쪽에서 footPitch만큼 위로.
        PlaceLeg(leftLeg, weight, up, sideAxis, forward);
        PlaceLeg(rightLeg, weight, up, sideAxis, forward);
    }

    private static float LimbLength(Limb limb) =>
        Vector3.Distance(limb.Upper.position, limb.Lower.position) + Vector3.Distance(limb.Lower.position, limb.End.position);

    // 위팔 뿌리를 (미끄러짐 + 기울기)만큼 옮겼을 때 손잡이까지가 targetReach를 얼마나 넘는지(넘지 않으면 0).
    private float Overreach(Vector3 shoulder, Vector3 target, float armLength, Vector3 pivot, Quaternion turn, Vector3 shift)
    {
        Vector3 moved = pivot + shift + turn * (shoulder - pivot);
        return Mathf.Max(0f, Vector3.Distance(moved, target) / armLength - targetReach);
    }

    private void ReachArm(Limb arm, float armLength, float weight, Vector3 up, Vector3 sideAxis)
    {
        // Animation Rigging이 소켓에 맞춘 손목 각도. 팔을 다시 풀면 부모가 돌아가 손목도 같이 돌아가므로 끝나고 되돌린다.
        Quaternion handRotation = arm.End.rotation;
        Vector3 target = arm.Target.position;

        // 어깨(쇄골): 아직 모자라면 위팔 뿌리가 손잡이 쪽으로 가게 돌린다. 모자란 만큼에 비례하되 maxShoulderTurn까지.
        if (arm.Shoulder != null)
        {
            Vector3 toUpper = arm.Upper.position - arm.Shoulder.position;
            Vector3 toTarget = target - arm.Shoulder.position;
            float missing = Vector3.Distance(arm.Upper.position, target) - armLength * targetReach;
            if (missing > 0f && toUpper.sqrMagnitude > 1e-6f)
            {
                Vector3 axis = Vector3.Cross(toUpper, toTarget);
                if (axis.sqrMagnitude > 1e-8f)
                {
                    // 쇄골 길이를 반지름으로 한 호의 길이 = 모자란 거리 → 필요한 각도(라디안을 도로).
                    float need = Mathf.Clamp01(missing / toUpper.magnitude) * Mathf.Rad2Deg;
                    float angle = Mathf.Min(maxShoulderTurn, Vector3.Angle(toUpper, toTarget), need) * weight;
                    arm.Shoulder.rotation = Quaternion.AngleAxis(angle, axis.normalized) * arm.Shoulder.rotation;
                }
            }
        }

        // 팔꿈치는 몸 바깥쪽과 아래로. 높은 핸들을 잡은 사람의 팔꿈치는 옆으로 벌어지며 처진다.
        Vector3 elbowPole = sideAxis * (arm.Side * 0.8f) - up * 0.6f;
        SolveTwoBone(arm, target, elbowPole, weight);
        arm.End.rotation = handRotation;
    }

    private void PlaceLeg(Limb leg, float weight, Vector3 up, Vector3 sideAxis, Vector3 forward)
    {
        if (!leg.Valid) return;

        // 무릎은 앞쪽과 약간 위·바깥으로. 다리를 앞으로 뻗은 크루저 자세의 무릎 방향이다.
        Vector3 kneePole = forward + up * 0.3f + sideAxis * (leg.Side * 0.4f);
        SolveTwoBone(leg, leg.Target.position + up * pegLift, kneePole, weight);

        // 발끝을 바이크 앞쪽에서 footPitch만큼 위로 돌린다. +각도는 앞을 아래로 내리므로 음수로 돌린다.
        if (leg.Toe != null)
        {
            Vector3 toe = leg.Toe.position - leg.End.position;
            Vector3 wanted = Quaternion.AngleAxis(-footPitch, sideAxis) * forward;
            if (toe.sqrMagnitude > 1e-8f)
            {
                Quaternion turn = Quaternion.FromToRotation(toe, wanted * toe.magnitude);
                leg.End.rotation = Quaternion.Slerp(Quaternion.identity, turn, weight) * leg.End.rotation;
            }
        }
    }

    // 투본 IK: 위팔(허벅지)–아래팔(정강이)의 끝(손목·발목)을 target에 놓는다. 가운데 관절 각은 코사인 법칙으로 정하고,
    // pole 쪽으로 굽힌다. 닿지 않으면 곧게 펴서 target을 향한다. 리그 가중치가 다 오르기 전(탑승 직후)에는 그만큼만 섞는다.
    private static void SolveTwoBone(Limb limb, Vector3 target, Vector3 pole, float weight)
    {
        Quaternion upperBefore = limb.Upper.rotation, lowerBefore = limb.Lower.rotation;
        Vector3 a = limb.Upper.position, b = limb.Lower.position, c = limb.End.position;
        float upperLength = Vector3.Distance(a, b), lowerLength = Vector3.Distance(b, c);
        Vector3 toGoal = target - a;
        float d = Mathf.Clamp(toGoal.magnitude, 0.001f, (upperLength + lowerLength) * 0.999f);
        Vector3 dir = toGoal.normalized;

        // 굽는 쪽: pole에서 dir 성분을 뺀 수직 방향. pole이 dir과 거의 나란하면 지금 관절이 있는 쪽을 쓴다.
        Vector3 bend = pole - dir * Vector3.Dot(pole, dir);
        if (bend.sqrMagnitude < 1e-6f) bend = (b - a) - dir * Vector3.Dot(b - a, dir);
        Vector3 normal = Vector3.Cross(dir, bend);
        if (normal.sqrMagnitude < 1e-8f) return;
        normal.Normalize();

        float cosA = Mathf.Clamp((upperLength * upperLength + d * d - lowerLength * lowerLength) / (2f * upperLength * d), -1f, 1f);
        // cross(dir, 굽는 쪽) 둘레로 +각도만큼 돌리면 dir이 굽는 쪽으로 간다.
        Vector3 joint = a + Quaternion.AngleAxis(Mathf.Acos(cosA) * Mathf.Rad2Deg, normal) * dir * upperLength;
        limb.Upper.rotation = Quaternion.FromToRotation(b - a, joint - a) * limb.Upper.rotation;
        b = limb.Lower.position;
        c = limb.End.position;
        limb.Lower.rotation = Quaternion.FromToRotation(c - b, target - b) * limb.Lower.rotation;

        if (weight < 0.999f)
        {
            limb.Upper.rotation = Quaternion.Slerp(upperBefore, limb.Upper.rotation, weight);
            limb.Lower.rotation = Quaternion.Slerp(lowerBefore, limb.Lower.rotation, weight);
        }
    }
}
