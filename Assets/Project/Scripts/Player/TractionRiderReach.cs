using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations.Rigging;

// 추가 생성(14일차): 바이크에 맞춘 라이더 자세 — 손잡이까지 몸으로 마중 나가고, 발은 발판 위에 얹는다.
//
// 라이더 IK(TwoBoneIK)는 팔꿈치·무릎만 굽혔다 폈다 할 뿐 몸통을 움직이지 않는다. 진단(Tools → Traction → 측정·기록 → Report Rider Fit)으로
// 재 보니 어깨에서 손잡이까지가 옆 26 cm, 위 20 cm, 앞 40 cm로 팔 길이(위팔+아래팔 0.421 m)의 124%였다. IK가 100% 걸려도
// 손목이 10 cm 모자라서, 팔을 다 편 채 손가락만 허공에서 오므렸다. 핸들이 높고 넓은 초퍼에 팔이 짧은 캐릭터를 태운 데다,
// 탑승 모캡이 스포츠 바이크용이라 상체가 앞으로 숙어 있어서다. 발도 모캡의 발끝 내린 자세 그대로라 신발이 발판 아래로 내려갔다.
//
// 사람은 이럴 때 팔만 뻗지 않는다. 엉덩이를 안장 앞으로 당겨 앉고, 필요하면 상체를 기울이고, 어깨를 내민다.
// 이 컴포넌트가 그것을 한다. 게임에서 "전신 IK"(손이 몸통을 끌어당기는 IK)가 하는 일을 필요한 만큼만 직접 푼 것이다.
// 0) (15일차 추가) 엉덩이를 안장 윗면에 앉힌다. 바이크 메시로 잰 윗면(TractionSeatSurface) 위에 라이더 엉덩이 아랫면이
//    닿는 높이를 매 프레임 구한다. 탈 때 엉덩이 본을 안장 앵커에 맞추는 것만으로는 본이 윗면보다 10 cm 아래에 있었다 —
//    엉덩이 살까지 치면 몸이 안장 속으로 20 cm 들어갔다(사용자 확인, 진단 수치). 당겨 앉을 때도 그 자리의 윗면을 따라가므로,
//    앞으로 갈수록 탱크가 올라오면 엉덩이도 올라가야 한다. maxSeatClimb보다 더 올라가야 하는 곳(탱크 시작)부터는 당기지 않는다.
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
// 5) (15일차 추가) 손잡이를 감싸 쥔다. 그립 소켓은 봉이 바이크 좌우축과 나란하다고 보고 손목 각도를 정했는데, 이 초퍼의 핸들은
//    라이더 쪽으로 휘어 들어와서 봉이 손을 대각선으로 가로질렀다. 게다가 봉 중심을 손가락 뿌리 뼈에 두어 손바닥 두께만큼 봉이
//    손 속으로 들어갔다(사용자 확인 — 손이 봉을 관통). 그래서 바이크 메시에서 실제 봉의 축·중심·반지름을 재고(주성분 분석),
//    손바닥 가로 방향(검지→소지)을 봉과 나란히 돌린 다음, 봉 중심이 손가락 뿌리에서 손바닥 쪽으로 (손바닥 두께 + 봉 반지름)인
//    자리에 오도록 손목을 놓는다. 손가락은 TractionRiderHandGrip이 그 둘레로 오므린다.
// 6) (15일차 추가) 신발 바닥을 발판 위에 얹는다. 발목만 소켓에 맞추면 바닥이 발판보다 떠 있었다(사용자 확인). 부츠 메시를 구워
//    바닥면을 발 본 기준으로 재 두고, 바이크 메시에서 발판 원통(소켓 근처에서 가장 바깥으로 튀어나온 덩어리)을 찾아, 매 프레임
//    바닥의 가장 낮은 점(굽 있는 부츠면 굽 끝)이 발판 윗면에 오도록 발을 평행 이동한다. 각도는 footPitch 그대로 — 사용자 요청
//    (초록 선처럼 평행하게 내려 얹기). 발판을 못 찾으면 바닥 바로 아래 표면까지 위아래로만 옮긴다.
//
// Animation Rigging 제약으로 만들지 않고 LateUpdate에서 직접 푼 이유: 몸통을 먼저 움직이고 그다음 팔다리를 풀어야 하는데,
// 리그 안에서 그 순서를 만들려면 몸통용 제약과 매 프레임 갱신되는 목표 오브젝트가 따로 필요하다. 안장 미끄러지기는 리그로
// 할 수 없는 루트 이동이기도 하다. 계산은 격자 몇백 칸의 거리 계산뿐이라 비용이 거의 없다.
//
// 라이더 IK 리그의 가중치(탑승할 때 0 → 1로 페이드)를 그대로 따른다. 걸어 다닐 때는 아무것도 하지 않는다.
// 단, 0)의 안장 높이는 리그 가중치와 상관없이 탄 순간부터 건다 — 리그가 페이드되는 동안 몸이 안장 속에 있다가 떠오르면 안 된다.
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

    // 추가 생성(15일차): 안장 윗면에 앉히기.
    [Header("안장에 앉기")]
    [Tooltip("엉덩이 아랫면을 바이크 메시로 잰 안장 윗면에 맞춘다. 끄면 탈 때 안장 앵커에 맞춘 높이 그대로.")]
    [SerializeField] private bool sitOnSeatSurface = true;
    [Tooltip("엉덩이가 안장 쿠션에 눌려 들어가는 깊이(m). 0이면 살이 면에 딱 닿는다.")]
    [SerializeField] private float seatSink = 0.01f;
    [Tooltip("당겨 앉으면서 엉덩이가 이만큼 넘게 올라가야 하는 곳(탱크가 시작되는 곳)부터는 더 당기지 않는다(m).")]
    [SerializeField] private float maxSeatClimb = 0.03f;
    [Tooltip("엉덩이 아랫면으로 볼 범위: 엉덩이 본에서 좌우(m). 이보다 바깥은 안장 옆으로 내려오는 허벅지 바깥쪽이다.")]
    [SerializeField] private float contactHalfWidth = 0.12f;
    [Tooltip("엉덩이 아랫면으로 볼 범위: 엉덩이 본에서 뒤 / 앞(m). 앞쪽은 허벅지 안쪽 뿌리까지 넣는다.")]
    [SerializeField] private float contactBack = 0.15f;
    [SerializeField] private float contactAhead = 0.15f;
    // 추가 생성(15일차): 처음에는 깊이 제한이 없었다. 탄 순간에는 리그가 아직 0이라 다리가 모캡 자세로 엉덩이 밑에 늘어져 있어서,
    // 89 cm 아래의 정강이·발이 "엉덩이 아랫면"으로 잡혔고 라이더를 1 m 띄웠다(진단 수치). 엉덩이 살은 본 아래 10 cm 안팎이다.
    [Tooltip("엉덩이 아랫면으로 볼 범위: 엉덩이 본 아래로 이 깊이까지(m). 더 아래는 늘어진 다리다.")]
    [SerializeField] private float contactMaxDepth = 0.2f;

    [Header("발판")]
    [Tooltip("발목을 발판 소켓보다 더 올리는 높이(m). 소켓은 발판 위 6 cm(발목 높이)지만, 발을 앞으로 뻗으면 신발 바닥이 더 내려간다.")]
    [SerializeField] private float pegLift = 0.04f;
    [Tooltip("발끝을 바이크 앞쪽에서 위로 드는 각도(도). 포워드 컨트롤에서는 발바닥이 거의 수평이고 발끝이 살짝 들린다.")]
    [SerializeField] private float footPitch = 10f;
    // 추가 생성(15일차): 신발 바닥 얹기(머리 주석 6).
    [Tooltip("부츠 바닥을 메시로 재서 발판 표면 위에 얹는다(각도는 그대로, 높이만). 끄면 발목을 소켓 + pegLift에 둔다.")]
    [SerializeField] private bool restSoleOnPeg = true;
    [Tooltip("신발 바닥이 발판 속으로 들어가 있을 때 올려 줄 수 있는 최대 높이(m). 이보다 위의 부품은 발 위를 덮은 것으로 보고 무시한다.")]
    [SerializeField] private float maxSoleRaise = 0.06f;

    // 추가 생성(15일차): 손잡이 감싸 쥐기(머리 주석 5).
    [Header("손잡이 쥐기")]
    [Tooltip("손잡이 봉을 바이크 메시에서 재서 손바닥이 봉을 감싸게 손목을 놓는다. 끄면 그립 소켓 그대로.")]
    [SerializeField] private bool wrapGrip = true;
    [Tooltip("손가락 뿌리 뼈에서 손바닥 겉면까지(m). 봉 중심은 뼈에서 손바닥 쪽으로 이 두께 + 봉 반지름만큼 떨어진다.")]
    [SerializeField] private float palmThickness = 0.018f;
    [Tooltip("봉이 손가락 뿌리(중지 첫마디)에서 손목 쪽으로 들어오는 거리(m). 쥔 손은 봉이 손바닥 위쪽 주름에 걸린다.")]
    [SerializeField] private float gripTowardWrist = 0.012f;
    [Tooltip("봉 둘레로 손을 더 돌리는 각도(도). 0이면 그립 소켓이 정한 손바닥 방향에서 가장 적게 돌린 자세다.")]
    [SerializeField] private float gripRoll = 0f;

    [Tooltip("자세 변화를 따라가는 시간(초). 짧으면 핸들을 꺾을 때 상체가 덜컥거린다.")]
    [SerializeField] private float settleTime = 0.2f;

    // 팔 또는 다리 하나. Side는 바이크 중심선 기준 −1(왼쪽) / +1(오른쪽).
    // 수정(15일차): 구조체 → 클래스. 탈 때 잰 봉·바닥 자료를 팔다리마다 들고 있어야 해서, 값 복사가 되는 구조체로는 측정 결과가
    // 필드에 남지 않는다.
    private class Limb
    {
        public Transform Shoulder, Upper, Lower, End, Toe, Target;
        public float Side;
        public bool Valid => Upper != null && Lower != null && End != null && Target != null;

        // 추가 생성(15일차): 손이면 손가락 뿌리 본(손바닥 방향을 읽는다)과 잰 봉(바이크 로컬).
        public Transform Index, Middle, Pinky, Thumb;
        public bool HasBar;
        public Vector3 BarCenter, BarAxis, BarSeed;
        public float BarRadius;
        public int BarPoints;

        // 추가 생성(15일차): 발이면 신발 바닥 점(발 본 회전 기준 오프셋, 월드 길이)과 발판 둘레 표면 점(바이크 로컬 x·z 칸 → 높이들).
        public Vector3[] Sole;
        public Dictionary<Vector2Int, List<float>> PegCells;
        public int PegPoints;
        public bool SoleSupported;
        public float SoleShift;
        // 추가 생성(15일차): 찾은 발판 원통의 바깥 끝 윗면(바이크 로컬)과, 신발 바닥 가장 낮은 점을 거기에 얹느라 옮긴 앞뒤 거리.
        public bool HasPeg;
        public Vector3 PegTop;
        public float SoleShiftForward;
    }
    private const float PegCell = 0.015f;   // 발판 표면 점을 나누는 칸(m). 신발 바닥 점 하나 아래를 찾을 때 이 칸 하나만 본다.

    private Rig rig;
    private TractionRideController rideController;
    private Transform root;          // 안장에 붙는 라이더 루트(미끄러지기를 거는 대상)
    private Transform hips;          // 추가 생성(15일차): 안장 높이를 맞추는 기준 본
    private Transform[] spine;       // 아래에서 위로: Spine, Chest, UpperChest(있으면)
    private Transform head;
    private Limb leftArm, rightArm, leftLeg, rightLeg;

    private Transform mountedOn;     // 마지막으로 본 루트의 부모(안장). 바뀌면 다시 탄 것이다.
    private Vector3 baseLocalPosition;
    private float lean, leanVelocity;
    private float slide, slideVelocity;

    // 추가 생성(15일차): 안장 윗면 지도와 엉덩이 아랫면. 탈 때(바이크가 바뀔 때) 한 번 잰다.
    private TractionBikeController bikeController;
    private bool gripMeasured;                 // 손잡이 봉은 리그가 손을 소켓까지 가져간 뒤(가중치 1) 한 번 잰다
    private TractionSeatSurface seatSurface;
    private bool seatMeasured;                 // 이번 탑승에서 재 봤는지(실패해도 매 프레임 다시 재지 않게)
    private Vector2[] contactXZ;               // 엉덩이 본 기준(바이크 축) 아랫면 점의 좌우·앞뒤 위치
    private float[] contactY;                  // 그 점의 높이(엉덩이 본 기준, 음수 = 본 아래)
    private string contactMeshes = "";
    // 지난 프레임에 루트에 건 이동(바이크 축). 이번 프레임 엉덩이 위치에서 이것을 빼면 "아무것도 안 건" 자리가 나온다.
    private float appliedSlide, appliedLift;

    // 진단용: 지금 고른 기울기·미끄러짐. Report Rider Fit이 읽는다.
    public float Lean => lean;
    public float SeatSlide => slide;
    public Vector3 BaseLocalPosition => baseLocalPosition;
    public Vector3 RootLocalPosition => root != null ? root.localPosition : Vector3.zero;
    // 추가 생성(15일차): 안장 윗면에 맞추느라 올린 높이(m, 음수면 내림)와 엉덩이 아랫면 측정 결과.
    public float SeatLift => appliedLift;
    public int ContactPointCount => contactY != null ? contactY.Length : 0;
    public float ContactDepth
    {
        get
        {
            if (contactY == null || contactY.Length == 0) return 0f;
            float lowest = 0f;
            foreach (float y in contactY) lowest = Mathf.Min(lowest, y);
            return -lowest;
        }
    }
    public string ContactMeshes => contactMeshes;
    // 추가 생성(15일차): 진단의 권장 배율 계산이 발목 목표 높이를 같은 값으로 잡도록 내놓는다.
    public float PegLift => pegLift;

    // 추가 생성(15일차): 프레임 기록(진단용, 최근 600프레임). 머리카락 Cloth가 0.1초마다 "파라락" 같은 동작을 되풀이했다(사용자 확인).
    // 천은 머리(고정점)의 월드 움직임에 반응하므로, 머리가 주기적으로 덜컥이는지, 그게 바이크째인지 라이더 자세(당겨 앉기·엉덩이 높이·
    // 기울기)인지를 프레임 단위로 봐야 한다. Report Rider Fit이 Logs/RiderFrames.csv로 쓴다.
    public struct FrameSample
    {
        public float Time, DeltaTime, Slide, Lift, Lean;
        public Vector3 HeadWorld, BikeWorld, HeadOnBike;
    }
    private readonly FrameSample[] frames = new FrameSample[600];
    private int frameCount, frameNext;

    // 오래된 것부터 차례로 into에 복사하고 개수를 돌려준다.
    public int CopyRecentFrames(FrameSample[] into)
    {
        int n = Mathf.Min(frameCount, Mathf.Min(into.Length, frames.Length));
        int start = (frameNext - n + frames.Length) % frames.Length;
        for (int i = 0; i < n; i++) into[i] = frames[(start + i) % frames.Length];
        return n;
    }

    private void RecordFrame(Transform bike)
    {
        if (head == null) return;
        frames[frameNext] = new FrameSample
        {
            Time = Time.time,
            DeltaTime = Time.deltaTime,
            Slide = appliedSlide,
            Lift = appliedLift,
            Lean = lean,
            HeadWorld = head.position,
            BikeWorld = bike.position,
            HeadOnBike = bike.InverseTransformPoint(head.position),
        };
        frameNext = (frameNext + 1) % frames.Length;
        frameCount = Mathf.Min(frameCount + 1, frames.Length);
    }

    private void Awake()
    {
        Animator animator = GetComponent<Animator>();
        rig = GetComponentInChildren<Rig>();
        rideController = GetComponentInParent<TractionRideController>();
        root = rideController != null ? rideController.transform : transform;

        hips = animator.GetBoneTransform(HumanBodyBones.Hips);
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
        // 추가 생성(15일차): 손바닥 방향을 읽을 손가락 뿌리 본. 없으면 봉 감싸기만 건너뛴다(GripPose 앞에서 검사).
        leftArm.Index = animator.GetBoneTransform(HumanBodyBones.LeftIndexProximal);
        leftArm.Middle = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
        leftArm.Pinky = animator.GetBoneTransform(HumanBodyBones.LeftLittleProximal);
        leftArm.Thumb = animator.GetBoneTransform(HumanBodyBones.LeftThumbProximal);
        rightArm.Index = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
        rightArm.Middle = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
        rightArm.Pinky = animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);
        rightArm.Thumb = animator.GetBoneTransform(HumanBodyBones.RightThumbProximal);
        if (spine.Length == 0 || hips == null || !leftArm.Valid || !rightArm.Valid)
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
            // 추가 생성(15일차): 루트에 건 이동도 새 자리에서는 0부터. 안장 지도는 바이크가 바뀌었을 수 있으니 다시 잰다.
            appliedSlide = appliedLift = 0f;
            seatMeasured = false;
            seatSurface = null;
            contactXZ = null;
            contactY = null;
            gripMeasured = false;
            foreach (Limb limb in new[] { leftArm, rightArm }) limb.HasBar = false;
            foreach (Limb limb in new[] { leftLeg, rightLeg })
            {
                limb.Sole = null;
                limb.PegCells = null;
            }
        }
        // 수정(15일차): 리그 가중치가 0이어도 탄 상태면 안장 높이는 건다(머리 주석 0). 가중치 검사는 아래 자세 보정 앞으로 옮겼다.
        if (!riding) return;

        Transform bike = leftArm.Target.parent;
        Vector3 sideAxis = bike.right, up = bike.up, forward = bike.forward;

        // 추가 생성(15일차): 안장 윗면 지도와 엉덩이 아랫면을 탈 때 한 번 잰다. 이번 프레임 자세는 애니메이터가 방금 만든
        // 탑승 자세이고, 아직 아무것도 옮기지 않았다.
        if (!seatMeasured)
        {
            seatMeasured = true;
            bikeController = bike.GetComponentInParent<TractionBikeController>();
            if (sitOnSeatSurface) MeasureSeat(bike);
            if (restSoleOnPeg) MeasureSoles(bike);   // 추가 생성(15일차): 신발 바닥과 발판 둘레(머리 주석 6)
        }
        bool sitting = sitOnSeatSurface && seatSurface != null && contactY != null && contactY.Length > 0;

        // 추가 생성(15일차): 지난 프레임에 루트에 건 이동을 뺀 엉덩이 자리(바이크 로컬). 애니메이션은 루트를 건드리지 않으므로
        // 루트를 옮긴 만큼 엉덩이도 옮겨져 있다. 이것을 기준으로 "당겨 앉기 s일 때 안장 윗면에 앉으려면 몇 cm 올려야 하나"를 잰다.
        Vector3 hipsBase = bike.InverseTransformPoint(hips.position) - new Vector3(0f, appliedLift, appliedSlide);

        // 추가 생성(15일차): 손이 갈 자리(손목 위치·각도). 봉은 리그가 손을 소켓까지 다 가져간 뒤에 잰다 — 그때의 중지 뿌리가
        // 소켓 피터가 "봉"이라고 본 자리라서 봉을 찾을 출발점이 된다. 봉을 못 쟀으면 예전처럼 소켓과 리그가 맞춘 손목 각도를 쓴다.
        // 각도는 상체를 기울이기 전에 읽는다 — 기울이면 팔 전체가 같이 돌아 리그가 맞춘 손목 각도가 흐트러진다.
        if (wrapGrip && !gripMeasured && weight >= 0.99f)
        {
            gripMeasured = true;
            MeasureBar(leftArm, bike);
            MeasureBar(rightArm, bike);
        }
        Vector3 targetL = leftArm.Target.position, targetR = rightArm.Target.position;
        Quaternion handL = leftArm.End.rotation, handR = rightArm.End.rotation;
        bool gripL = wrapGrip && leftArm.HasBar && GripPose(leftArm, bike, out targetL, out handL);
        bool gripR = wrapGrip && rightArm.HasBar && GripPose(rightArm, bike, out targetR, out handR);

        if (weight > 0.001f)
        {
            Vector3 pivot = spine[0].position;
            float armL = LimbLength(leftArm), armR = LimbLength(rightArm);

            // 1) 미끄러짐·기울기 조합마다 두 손의 닿는 비율을 잰다. 기준 자세는 이번 프레임에 애니메이터와 라이더 IK가 만든 것이다 —
            //    척추는 애니메이터가 매 프레임 다시 쓰므로 기울기 0에서 출발하고, 라이더 루트는 애니메이션이 안 건드리므로 지난 프레임의
            //    미끄러짐(appliedSlide)과 안장 높이(appliedLift)가 이미 들어가 있다. 어깨는 척추 아래쪽을 축으로 통째로 돈다고 근사한다
            //    (실제로는 마디마다 나눠 돌린다).
            // 수정(15일차): 미끄러짐마다 안장 윗면에 앉는 높이도 같이 바뀌므로 어깨를 앞뒤뿐 아니라 위아래로도 옮겨 본다.
            //    당겨 앉기 0일 때보다 maxSeatClimb 넘게 올라가야 하면 거기서 멈춘다 — 그 앞은 탱크다.
            float lift0 = sitting ? SeatLiftAt(hipsBase, 0f) : 0f;
            float bestCost = float.MaxValue, bestLean = lean, bestSlide = slide;
            for (float s = 0f; s <= maxSeatSlide + 1e-4f; s += 0.01f)
            {
                float l = sitting ? SeatLiftAt(hipsBase, s) : 0f;
                if (sitting && s > 0f && l - lift0 > maxSeatClimb) break;
                Vector3 shift = forward * (s - appliedSlide) + up * (l - appliedLift);
                for (float a = -maxLeanBack; a <= maxLeanForward + 1e-4f; a += 1f)
                {
                    Quaternion turn = Quaternion.AngleAxis(a, sideAxis);
                    // 수정(15일차): 소켓 대신 봉을 쥐는 손목 자리(targetL/R)까지 잰다.
                    float over = Mathf.Max(
                        Overreach(leftArm.Upper.position, targetL, armL, pivot, turn, shift),
                        Overreach(rightArm.Upper.position, targetR, armR, pivot, turn, shift));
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
        }

        // 안장 위 미끄러지기: 라이더 루트를 안장 기준 앞으로. 다리는 아래 4)에서 같은 프레임에 다시 발판에 맞춘다.
        // 수정(15일차): 0)의 안장 높이도 같이 건다. 높이는 고른 미끄러짐 자리의 윗면에서 다시 구한다 — 따로 부드럽게 따라가게
        // 두면 미끄러짐과 높이가 어긋나 그 사이에 몸이 안장 속으로 들어간다.
        float slideNow = slide * weight;
        float liftNow = sitting ? SeatLiftAt(hipsBase, slideNow) : 0f;
        root.position = root.parent.TransformPoint(baseLocalPosition) + forward * slideNow + up * liftNow;
        appliedSlide = slideNow;
        appliedLift = liftNow;

        if (weight <= 0.001f) return;

        // 상체 기울기: 척추 마디마다 나눠 돌린다. 부모부터 돌리므로 위로 갈수록 누적돼 맨 위에서 전체 각도가 된다.
        float applied = lean * weight;
        foreach (Transform bone in spine)
        {
            bone.rotation = Quaternion.AngleAxis(applied / spine.Length, sideAxis) * bone.rotation;
        }
        if (head != null) head.rotation = Quaternion.AngleAxis(-applied * headCounter, sideAxis) * head.rotation;

        // 2)·3) 어깨를 내밀고 팔을 다시 푼다. 팔꿈치는 바깥·아래로.
        // 수정(15일차): 목표 손목 자리·각도를 넘긴다(5 — 봉을 감싸 쥐는 자리, 못 쟀으면 소켓과 리그 각도).
        ReachArm(leftArm, LimbLength(leftArm), weight, up, sideAxis, targetL, handL, gripL);
        ReachArm(rightArm, LimbLength(rightArm), weight, up, sideAxis, targetR, handR, gripR);

        // 4) 다리: 발목을 발판 위 pegLift로, 무릎은 앞·바깥으로. 발끝은 앞쪽에서 footPitch만큼 위로.
        // 수정(15일차): 그다음 신발 바닥이 발판에 닿게 위아래로 옮긴다(6).
        PlaceLeg(leftLeg, weight, up, sideAxis, forward, bike);
        PlaceLeg(rightLeg, weight, up, sideAxis, forward, bike);
        RecordFrame(bike);   // 추가 생성(15일차): 진단용 프레임 기록(이번 프레임의 최종 자세)
    }

    // 추가 생성(15일차): 손잡이 봉을 잰다(바이크 로컬). 출발점은 지금 중지 뿌리 — 리그가 손을 소켓에 놓았을 때 소켓 피터가 봉이라고 본 자리다.
    // 둘레 6 cm의 바이크 표면 점을 모아 주성분(가장 길게 퍼진 방향)을 봉의 축으로 잡고, 그 축에서 3 cm 안·앞뒤 6 cm 안의 점만 남겨
    // 두 번 더 맞춘다 — 처음 공에는 브레이크 레버·스위치 박스가 섞이는데, 봉 둘레만 남기면 빠진다. 반지름은 남은 점이 축에서 떨어진 평균이다.
    // 봉이 바이크 좌우축과 나란하다고 가정하지 않는 것이 요점이다(머리 주석 5).
    private void MeasureBar(Limb arm, Transform bike)
    {
        arm.HasBar = false;
        if (bikeController == null || arm.Middle == null || arm.Index == null || arm.Pinky == null) return;

        Vector3 seed = bike.InverseTransformPoint(arm.Middle.position);
        arm.BarSeed = seed;
        List<Vector3> cloud = TractionSeatSurface.SamplePoints(bikeController, root, new Bounds(seed, Vector3.one * 0.16f), 0.004f);
        List<Vector3> points = cloud.FindAll(p => (p - seed).sqrMagnitude < 0.06f * 0.06f);
        Vector3 center = seed, axis = Vector3.right;
        for (int iteration = 0; iteration < 3; iteration++)
        {
            if (points.Count < 20) return;
            Principal(points, out center, out axis);
            Vector3 c = center, a = axis;
            points = cloud.FindAll(p =>
            {
                Vector3 d = p - c;
                float along = Vector3.Dot(d, a);
                return Mathf.Abs(along) < 0.06f && (d - a * along).sqrMagnitude < 0.03f * 0.03f;
            });
        }
        if (points.Count < 20) return;

        float radius = 0f;
        foreach (Vector3 p in points)
        {
            Vector3 d = p - center;
            radius += (d - axis * Vector3.Dot(d, axis)).magnitude;
        }
        arm.BarRadius = radius / points.Count;
        arm.BarCenter = center;
        arm.BarAxis = axis;
        arm.BarPoints = points.Count;
        arm.HasBar = true;
    }

    // 추가 생성(15일차): 점들의 평균과 가장 길게 퍼진 방향(공분산 행렬의 첫째 고유벡터, 거듭제곱법).
    // 3×3 하나라 유니티에 따로 기능이 없어 직접 푼다. 시작 방향은 바이크 좌우 — 핸들바는 대체로 좌우로 뻗으므로 금방 수렴한다.
    private static void Principal(List<Vector3> points, out Vector3 mean, out Vector3 axis)
    {
        mean = Vector3.zero;
        foreach (Vector3 p in points) mean += p;
        mean /= points.Count;

        float xx = 0f, xy = 0f, xz = 0f, yy = 0f, yz = 0f, zz = 0f;
        foreach (Vector3 p in points)
        {
            Vector3 d = p - mean;
            xx += d.x * d.x; xy += d.x * d.y; xz += d.x * d.z;
            yy += d.y * d.y; yz += d.y * d.z; zz += d.z * d.z;
        }
        axis = Vector3.right;
        for (int i = 0; i < 40; i++)
        {
            Vector3 next = new Vector3(xx * axis.x + xy * axis.y + xz * axis.z,
                                       xy * axis.x + yy * axis.y + yz * axis.z,
                                       xz * axis.x + yz * axis.y + zz * axis.z);
            if (next.sqrMagnitude < 1e-14f) break;
            axis = next.normalized;
        }
    }

    // 추가 생성(15일차): 봉을 감싸 쥐는 손목 자리와 각도(월드).
    // 1) 지금 손(리그가 소켓에 맞춘 손)에서 봉이 와야 할 점: 중지 뿌리에서 손목 쪽으로 gripTowardWrist, 손바닥 쪽으로
    //    (palmThickness + 봉 반지름). 손바닥 쪽은 손바닥 면의 법선 중 엄지가 있는 쪽이다(TractionRiderHandGrip이 오므리는 쪽과 같다).
    // 2) 손바닥 가로(검지→소지)를 봉 축과 나란히 돌린다. 지금과 가까운 부호로(손이 뒤집히지 않게), 가장 적게 도는 회전으로 —
    //    그립 소켓이 정한 손바닥 방향(봉을 위에서 덮는 손)을 될 수 있는 대로 지킨다. 처음에는 손가락 방향을 "앞·아래"로 정해 뒀는데,
    //    잰 봉이 좌우축과 72~82° 틀어진(거의 앞뒤로 누운) 봉이라 앞쪽 성분이 봉 방향으로 빠지고 남은 방향이 위를 향했다.
    //    봉 둘레 각도는 gripRoll로 더 돌릴 수 있다.
    // 3) 돌린 손에서 1)의 점이 봉 축 위에 오도록 손목을 옮긴다. 봉을 따라 어디를 잡을지는 지금 자리를 축에 내린 곳 — 소켓이 정한
    //    잡는 위치(바 끝에서 안쪽으로)를 그대로 쓴다.
    private bool GripPose(Limb arm, Transform bike, out Vector3 wrist, out Quaternion rotation)
    {
        wrist = arm.Target.position;
        rotation = arm.End.rotation;
        if (!TryGripPoint(arm, out Vector3 gripNow, out Vector3 across)) return false;

        Vector3 barAxis = bike.TransformDirection(arm.BarAxis).normalized;
        Vector3 barCenter = bike.TransformPoint(arm.BarCenter);
        Vector3 acrossWanted = Vector3.Dot(across, barAxis) >= 0f ? barAxis : -barAxis;
        Quaternion turn = Quaternion.AngleAxis(gripRoll, acrossWanted) * Quaternion.FromToRotation(across, acrossWanted);

        rotation = turn * arm.End.rotation;
        Vector3 onBar = barCenter + barAxis * Vector3.Dot(gripNow - barCenter, barAxis);
        wrist = onBar - turn * (gripNow - arm.End.position);
        return true;
    }

    // 추가 생성(15일차): 지금 손에서 봉 중심이 와야 할 점과 손바닥 가로 방향(GripPose 1). 진단도 같은 점으로 잰다.
    private bool TryGripPoint(Limb arm, out Vector3 grip, out Vector3 across)
    {
        grip = Vector3.zero;
        across = arm.Pinky.position - arm.Index.position;
        Vector3 along = arm.Middle.position - arm.End.position;
        if (across.sqrMagnitude < 1e-8f || along.sqrMagnitude < 1e-8f) return false;
        across.Normalize();
        along.Normalize();

        Vector3 palm = Vector3.Cross(across, along).normalized;
        Vector3 palmHint = arm.Thumb != null ? arm.Thumb.position - arm.Middle.position : -arm.End.up;
        if (Vector3.Dot(palm, palmHint) < 0f) palm = -palm;
        grip = arm.Middle.position - along * gripTowardWrist + palm * (palmThickness + arm.BarRadius);
        return true;
    }

    // 추가 생성(15일차): 신발 바닥과 발판 둘레 표면을 잰다(머리 주석 6).
    //
    // 바닥: 발 본에 물린 스킨 메시(부츠, 다리)를 구워, 발 본 둘레 35 cm 안에서 이쪽 발에 더 가까운 정점을 발 본 기준으로 옮긴다.
    // 발의 "아래"는 정강이(발목→무릎)의 반대쪽에서 발끝 방향 성분을 뺀 방향이다. 발끝 방향 × 발 폭 방향 2 cm 칸마다 가장 아래인
    // 정점만 남기면 그게 신발 바닥면이다(굽이 있으면 굽 끝과 앞꿈치가 다 들어간다 — 발판에 먼저 닿는 쪽이 정한다).
    // 발판: 발판 소켓 둘레(좌우 ±15 cm, 아래 30 cm ~ 위 15 cm, 앞뒤 ±25 cm)의 바이크 표면 점을 x·z 1.5 cm 칸으로 나눠 둔다.
    private void MeasureSoles(Transform bike)
    {
        Limb[] legs = { leftLeg, rightLeg };
        Vector3[] toe = new Vector3[2], down = new Vector3[2], side = new Vector3[2];
        Dictionary<Vector2Int, Vector3>[] lowest = { new Dictionary<Vector2Int, Vector3>(), new Dictionary<Vector2Int, Vector3>() };
        for (int i = 0; i < 2; i++)
        {
            Limb leg = legs[i];
            if (!leg.Valid || leg.Toe == null) continue;
            Quaternion inverse = Quaternion.Inverse(leg.End.rotation);
            toe[i] = (inverse * (leg.Toe.position - leg.End.position)).normalized;
            Vector3 shin = inverse * (leg.Lower.position - leg.End.position);
            down[i] = -(shin - toe[i] * Vector3.Dot(shin, toe[i])).normalized;
            side[i] = Vector3.Cross(toe[i], down[i]);
        }

        Mesh baked = new Mesh();
        foreach (SkinnedMeshRenderer skin in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (skin.sharedMesh == null) continue;
            if (System.Array.IndexOf(skin.bones, leftLeg.End) < 0 && System.Array.IndexOf(skin.bones, rightLeg.End) < 0) continue;
            skin.BakeMesh(baked, false);   // useScale: false → 렌더러 위치·회전 기준의 월드 크기(MeasureSeat과 같다)
            Matrix4x4 toWorld = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
            foreach (Vector3 v in baked.vertices)
            {
                Vector3 w = toWorld.MultiplyPoint3x4(v);
                float toLeft = (w - leftLeg.End.position).sqrMagnitude, toRight = (w - rightLeg.End.position).sqrMagnitude;
                int i = toLeft <= toRight ? 0 : 1;
                if (down[i] == Vector3.zero || Mathf.Min(toLeft, toRight) > 0.35f * 0.35f) continue;

                Vector3 offset = Quaternion.Inverse(legs[i].End.rotation) * (w - legs[i].End.position);
                float depth = Vector3.Dot(offset, down[i]);
                if (depth <= 0f) continue;   // 발목보다 위(부츠 목)는 바닥이 아니다
                Vector2Int key = new Vector2Int(Mathf.FloorToInt(Vector3.Dot(offset, toe[i]) / 0.02f),
                                                Mathf.FloorToInt(Vector3.Dot(offset, side[i]) / 0.02f));
                if (!lowest[i].TryGetValue(key, out Vector3 best) || depth > Vector3.Dot(best, down[i])) lowest[i][key] = offset;
            }
        }
        Destroy(baked);

        for (int i = 0; i < 2; i++)
        {
            Limb leg = legs[i];
            if (lowest[i].Count == 0) continue;
            leg.Sole = new List<Vector3>(lowest[i].Values).ToArray();

            Vector3 peg = bike.InverseTransformPoint(leg.Target.position);
            Bounds box = new Bounds(peg + new Vector3(0f, -0.075f, 0f), new Vector3(0.30f, 0.45f, 0.50f));
            List<Vector3> surface = TractionSeatSurface.SamplePoints(bikeController, root, box, 0.006f);
            leg.PegCells = new Dictionary<Vector2Int, List<float>>();
            foreach (Vector3 p in surface)
            {
                Vector2Int key = new Vector2Int(Mathf.FloorToInt(p.x / PegCell), Mathf.FloorToInt(p.z / PegCell));
                if (!leg.PegCells.TryGetValue(key, out List<float> heights)) leg.PegCells[key] = heights = new List<float>();
                heights.Add(p.y);
            }
            leg.PegPoints = surface.Count;
            leg.HasPeg = TryFindPeg(surface, peg, out leg.PegTop);
        }
    }

    // 추가 생성(15일차): 발판 원통을 찾는다(바이크 로컬). 소켓 앞뒤 12 cm, 소켓 아래 20 cm 안에서 소켓과 같은 쪽으로 가장 바깥에
    // 튀어나온 점을 잡고, 그 둘레(바깥쪽 3 cm, 앞뒤·위아래 5 cm)의 점을 발판 끝으로 본다. 윗면 = 그 점들의 최고 높이, 앞뒤 = 평균.
    // 신발 바닥 바로 아래만 보던 방식으로는 굽 아래의 연결봉을 발판으로 잡았다(사진 확인 — 굽이 발판보다 4 cm 위·앞에 떠 있었다).
    // 포워드 컨트롤의 발판은 옆으로 튀어나온 짧은 막대라 그 근처에서 가장 바깥에 있다는 것이 소켓 피터와 같은 판단이다.
    private static bool TryFindPeg(List<Vector3> surface, Vector3 socket, out Vector3 top)
    {
        top = socket;
        float sign = Mathf.Sign(socket.x);
        Vector3 outer = socket;
        float outerX = float.NegativeInfinity;
        foreach (Vector3 p in surface)
        {
            if (Mathf.Sign(p.x) != sign || Mathf.Abs(p.z - socket.z) > 0.12f) continue;
            if (p.y > socket.y || p.y < socket.y - 0.2f) continue;
            if (Mathf.Abs(p.x) > outerX)
            {
                outerX = Mathf.Abs(p.x);
                outer = p;
            }
        }
        if (float.IsNegativeInfinity(outerX)) return false;

        float maxY = float.NegativeInfinity, sumX = 0f, sumZ = 0f;
        int count = 0;
        foreach (Vector3 p in surface)
        {
            if (Mathf.Sign(p.x) != sign || Mathf.Abs(p.x) < outerX - 0.03f) continue;
            if (Mathf.Abs(p.z - outer.z) > 0.05f || Mathf.Abs(p.y - outer.y) > 0.05f) continue;
            maxY = Mathf.Max(maxY, p.y);
            sumX += p.x;
            sumZ += p.z;
            count++;
        }
        if (count < 5) return false;
        top = new Vector3(sumX / count, maxY, sumZ / count);
        return true;
    }

    // 추가 생성(15일차): 신발 바닥을 발판에 닿게 하려면 발을 바이크 위쪽으로 얼마나 옮겨야 하나(음수면 내림).
    // 바닥 점마다 바로 아래(같은 x·z 칸)에서 "점 높이 + maxSoleRaise"보다 낮은 표면 중 가장 높은 것을 찾고, 그 차이 중 가장 큰 것을 쓴다 —
    // 바닥이 처음 닿는 곳에서 멈춰야 어느 점도 발판 속으로 들어가지 않는다. 아래에 아무 표면도 없으면 false(그대로 둔다).
    private bool TrySoleShift(Limb leg, Transform bike, out float shift)
    {
        shift = float.NegativeInfinity;
        foreach (Vector3 offset in leg.Sole)
        {
            Vector3 p = bike.InverseTransformPoint(leg.End.position + leg.End.rotation * offset);
            Vector2Int key = new Vector2Int(Mathf.FloorToInt(p.x / PegCell), Mathf.FloorToInt(p.z / PegCell));
            if (!leg.PegCells.TryGetValue(key, out List<float> heights)) continue;
            float top = float.NegativeInfinity;
            foreach (float y in heights)
            {
                if (y <= p.y + maxSoleRaise && y > top) top = y;
            }
            if (!float.IsNegativeInfinity(top)) shift = Mathf.Max(shift, top - p.y);
        }
        return !float.IsNegativeInfinity(shift);
    }

    // 추가 생성(15일차): 지금 발 자세에서 신발 바닥의 가장 낮은 점(바이크 로컬). 굽 있는 부츠면 굽 끝이다.
    private static Vector3 LowestSolePoint(Limb leg, Transform bike)
    {
        Vector3 lowest = new Vector3(0f, float.PositiveInfinity, 0f);
        foreach (Vector3 offset in leg.Sole)
        {
            Vector3 p = bike.InverseTransformPoint(leg.End.position + leg.End.rotation * offset);
            if (p.y < lowest.y) lowest = p;
        }
        return lowest;
    }

    // 추가 생성(15일차): 진단용 요약. Report Rider Fit이 붙인다.
    public string ContactSummary()
    {
        string Bar(Limb arm, string name)
        {
            if (!arm.HasBar) return $"{name} 손잡이 봉: 못 잼(점 부족 또는 아직 리그 가중치 1 전)";
            float tilt = Vector3.Angle(arm.BarAxis, Vector3.right);
            tilt = Mathf.Min(tilt, 180f - tilt);
            // 지금(풀이가 끝난) 손에서 봉이 와야 할 점이 실제 봉 축에서 얼마나 떨어졌나, 손바닥 가로가 봉과 몇 도 어긋났나.
            // 둘 다 0에 가까우면 봉이 손바닥 안에 들어와 있다. 팔이 안 닿으면 앞의 값이 커진다.
            string fit = "";
            Transform bike = leftArm.Target.parent;
            if (TryGripPoint(arm, out Vector3 grip, out Vector3 across))
            {
                Vector3 axis = bike.TransformDirection(arm.BarAxis).normalized, center = bike.TransformPoint(arm.BarCenter);
                Vector3 d = grip - center;
                float off = (d - axis * Vector3.Dot(d, axis)).magnitude;
                float twist = Vector3.Angle(across, axis);
                fit = $", 손바닥 쥐는 점↔봉 축 {off * 100f:0.0} cm, 손바닥 가로↔봉 {Mathf.Min(twist, 180f - twist):0}°";
            }
            return $"{name} 손잡이 봉: 표면 점 {arm.BarPoints}개, 반지름 {arm.BarRadius * 100f:0.0} cm, 바이크 좌우축과 {tilt:0}° 틀어짐, " +
                   $"축 (x {arm.BarAxis.x:0.00}, y {arm.BarAxis.y:0.00}, z {arm.BarAxis.z:0.00}), 출발점에서 봉 중심까지 {(arm.BarCenter - arm.BarSeed).magnitude * 100f:0.0} cm{fit}";
        }
        string Foot(Limb leg, string name)
        {
            if (leg.Sole == null) return $"{name} 신발 바닥: 못 잼";
            Vector3 socket = leftArm.Target.parent.InverseTransformPoint(leg.Target.position);
            string peg = leg.HasPeg
                ? $"발판 끝 윗면 = 소켓에서 오른쪽 {(leg.PegTop.x - socket.x) * 100f:0.0}, 위 {(leg.PegTop.y - socket.y) * 100f:0.0}, 앞 {(leg.PegTop.z - socket.z) * 100f:0.0} cm, "
                : "발판 원통 못 찾음, ";
            return $"{name} 신발 바닥 점 {leg.Sole.Length}개, 발판 둘레 표면 점 {leg.PegPoints}개, {peg}" +
                   (leg.SoleSupported ? $"바닥을 얹느라 발을 위로 {leg.SoleShift * 100f:+0.0;-0.0}, 앞으로 {leg.SoleShiftForward * 100f:+0.0;-0.0} cm 옮김"
                                      : "바닥 아래에 표면 없음 — 소켓 높이 그대로");
        }
        return $"{Bar(leftArm, "왼")}\n{Bar(rightArm, "오른")}\n{Foot(leftLeg, "왼")}\n{Foot(rightLeg, "오른")}";
    }

    // 추가 생성(15일차): 엉덩이 본이 hipsBase에서 앞으로 s만큼 갔을 때, 엉덩이 아랫면이 안장 윗면(− seatSink)에 닿으려면
    // 본을 몇 m 올려야 하나(음수면 내려야 함). 아랫면 점마다 "그 점 바로 아래 윗면 − 점의 본 기준 높이"가 본이 있어야 할
    // 높이이고, 그중 가장 높은 것이 답이다 — 하나라도 윗면 아래로 들어가면 안 되므로. 점 아래에 차체가 없으면(안장 옆) 건너뛴다.
    // 아무 점 아래에도 차체가 없으면 0(그대로 둔다).
    private float SeatLiftAt(Vector3 hipsBase, float s)
    {
        float need = float.NegativeInfinity;
        for (int i = 0; i < contactY.Length; i++)
        {
            // 수정(16일차): TryGetTop(칸 하나) → TrySampleTop(네 칸 보간). 칸 경계에서 높이가 계단처럼 뛰어 엉덩이·머리가 한 프레임에
            // 2 mm씩 들썩였고 머리카락 Cloth가 "움찔"했다(TractionSeatSurface.TrySampleTop 주석).
            if (!seatSurface.TrySampleTop(hipsBase.x + contactXZ[i].x, hipsBase.z + s + contactXZ[i].y, out float top)) continue;
            need = Mathf.Max(need, top - seatSink - contactY[i]);
        }
        return float.IsNegativeInfinity(need) ? 0f : need - hipsBase.y;
    }

    // 추가 생성(15일차): 바이크 윗면 지도와 라이더 엉덩이 아랫면을 잰다.
    //
    // 엉덩이 아랫면은 스킨 메시를 지금 자세로 구워(BakeMesh) 엉덩이 본 둘레(좌우 contactHalfWidth, 뒤 contactBack ~ 앞
    // contactAhead, 본보다 아래)의 정점을 모은다. 앞뒤·좌우 2 cm 칸마다 가장 낮은 점만 남겨 매 프레임 계산을 줄인다.
    // 본 기준(바이크 축) 상대 위치로 저장하므로, 그 뒤 루트를 옮겨도 그대로 쓸 수 있다.
    // 메시는 허벅지 본에 물린 것만 쓴다(몸·속옷). 머리카락·장식은 엉덩이 둘레까지 내려와도 앉는 면이 아니고, 치마는 따로
    // 밀어내는 컴포넌트(TractionSkirtDriver)가 있어서 이름에 Skirt가 든 메시는 뺀다.
    // 탈 때 한 번만 하므로(수십 ms 이하) 매 프레임 비용은 없다.
    private void MeasureSeat(Transform bike)
    {
        seatSurface = TractionSeatSurface.Build(bikeController, root);   // 수정(15일차): 바이크는 탈 때 한 번 찾아 필드에 둔다
        if (seatSurface == null)
        {
            Debug.LogWarning("[Traction] 안장 윗면을 재지 못했다(읽을 수 있는 바이크 메시 없음). 안장 높이 맞추기를 끈다.");
            return;
        }

        Animator animator = GetComponent<Animator>();
        Transform thighL = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        Transform thighR = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        Vector3 hipsBike = bike.InverseTransformPoint(hips.position);
        const float cell = 0.02f;
        Dictionary<Vector2Int, float> lowest = new Dictionary<Vector2Int, float>();
        List<string> used = new List<string>();

        Mesh baked = new Mesh();
        foreach (SkinnedMeshRenderer skin in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (skin.sharedMesh == null || skin.name.Contains("Skirt")) continue;
            if (System.Array.IndexOf(skin.bones, thighL) < 0 && System.Array.IndexOf(skin.bones, thighR) < 0) continue;
            used.Add(skin.name);

            // useScale: false — 결과가 렌더러의 위치·회전 기준, 월드 크기로 나온다. 그래서 스케일 없는 TRS로 월드에 올린다.
            skin.BakeMesh(baked, false);
            Matrix4x4 toBike = bike.worldToLocalMatrix * Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
            foreach (Vector3 v in baked.vertices)
            {
                Vector3 p = toBike.MultiplyPoint3x4(v) - hipsBike;
                if (p.y > 0f || Mathf.Abs(p.x) > contactHalfWidth || p.z < -contactBack || p.z > contactAhead) continue;
                if (p.y < -contactMaxDepth) continue;   // 수정(15일차): 늘어진 다리는 아랫면이 아니다(contactMaxDepth 주석)
                Vector2Int key = new Vector2Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
                if (!lowest.TryGetValue(key, out float y) || p.y < y) lowest[key] = p.y;
            }
        }
        Destroy(baked);

        contactXZ = new Vector2[lowest.Count];
        contactY = new float[lowest.Count];
        int i = 0;
        foreach (KeyValuePair<Vector2Int, float> pair in lowest)
        {
            contactXZ[i] = new Vector2((pair.Key.x + 0.5f) * cell, (pair.Key.y + 0.5f) * cell);
            contactY[i] = pair.Value;
            i++;
        }
        contactMeshes = string.Join(", ", used);
        if (contactY.Length == 0)
        {
            Debug.LogWarning("[Traction] 엉덩이 아랫면 정점을 찾지 못했다(허벅지 본에 물린 스킨 메시 없음). 안장 높이 맞추기를 끈다.");
        }
    }

    private static float LimbLength(Limb limb) =>
        Vector3.Distance(limb.Upper.position, limb.Lower.position) + Vector3.Distance(limb.Lower.position, limb.End.position);

    // 위팔 뿌리를 (미끄러짐 + 기울기)만큼 옮겼을 때 손잡이까지가 targetReach를 얼마나 넘는지(넘지 않으면 0).
    private float Overreach(Vector3 shoulder, Vector3 target, float armLength, Vector3 pivot, Quaternion turn, Vector3 shift)
    {
        Vector3 moved = pivot + shift + turn * (shoulder - pivot);
        return Mathf.Max(0f, Vector3.Distance(moved, target) / armLength - targetReach);
    }

    // 수정(15일차): 손목 자리(target)와 각도(handRotation)를 밖에서 받는다. 봉을 쥐는 자리(GripPose)이거나, 못 쟀으면 소켓과
    // 리그가 맞춘 각도다. 각도는 상체를 기울이기 전에 읽은 값이라 기울기에 끌려 돌아가지 않는다.
    private void ReachArm(Limb arm, float armLength, float weight, Vector3 up, Vector3 sideAxis,
        Vector3 target, Quaternion handRotation, bool gripping)
    {
        // Animation Rigging이 소켓에 맞춘 손목 각도. 팔을 다시 풀면 부모가 돌아가 손목도 같이 돌아가므로 끝나고 되돌린다.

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
        // 수정(15일차): 리그 각도는 이미 가중치가 섞여 있으므로 그대로, 봉을 쥐는 각도는 여기서 가중치만큼 섞는다.
        arm.End.rotation = gripping ? Quaternion.Slerp(arm.End.rotation, handRotation, weight) : handRotation;
    }

    // 수정(15일차): 신발 바닥을 발판에 얹는 두 번째 풀이를 넣었다(머리 주석 6). 처음 풀이는 측정용으로 끝까지(가중치 1) 풀고,
    // 본을 되돌린 뒤 옮긴 목표로 한 번만 가중치를 섞어 푼다 — 두 번 섞으면 탑승 직후 페이드 동안 발 각도가 겹쳐 돌아간다.
    private void PlaceLeg(Limb leg, float weight, Vector3 up, Vector3 sideAxis, Vector3 forward, Transform bike)
    {
        if (!leg.Valid) return;

        // 무릎은 앞쪽과 약간 위·바깥으로. 다리를 앞으로 뻗은 크루저 자세의 무릎 방향이다.
        Vector3 kneePole = forward + up * 0.3f + sideAxis * (leg.Side * 0.4f);
        Vector3 ankle = leg.Target.position + up * pegLift;

        leg.SoleSupported = false;
        if (restSoleOnPeg && leg.Sole != null && leg.PegCells != null)
        {
            Quaternion upper0 = leg.Upper.rotation, lower0 = leg.Lower.rotation, foot0 = leg.End.rotation;
            SolveTwoBone(leg, ankle, kneePole, 1f);
            PitchFoot(leg, 1f, sideAxis, forward);
            // 수정(15일차): 발판 원통을 찾았으면 신발 바닥의 가장 낮은 점(굽 끝)을 그 윗면에 얹는다 — 위아래와 앞뒤를 같이 옮긴다
            // (앞뒤는 ±8 cm까지). 크루저에서 굽을 발판에 걸치는 자세다. 못 찾았으면 바닥 바로 아래 표면까지 위아래로만 옮긴다.
            if (leg.HasPeg)
            {
                Vector3 lowest = LowestSolePoint(leg, bike);
                float rise = leg.PegTop.y - lowest.y;
                float ahead = Mathf.Clamp(leg.PegTop.z - lowest.z, -0.08f, 0.08f);
                leg.SoleSupported = true;
                leg.SoleShift = rise;
                leg.SoleShiftForward = ahead;
                ankle += up * rise + forward * ahead;
            }
            else if (TrySoleShift(leg, bike, out float shift))
            {
                leg.SoleSupported = true;
                leg.SoleShift = shift;
                leg.SoleShiftForward = 0f;
                ankle += up * shift;
            }
            leg.Upper.rotation = upper0;
            leg.Lower.rotation = lower0;
            leg.End.rotation = foot0;
        }
        SolveTwoBone(leg, ankle, kneePole, weight);
        PitchFoot(leg, weight, sideAxis, forward);
    }

    // 추가 생성(15일차): 원래 PlaceLeg 안에 있던 발끝 돌리기를 떼어 냈다(측정용 풀이와 실제 풀이에서 같이 쓴다).
    private void PitchFoot(Limb leg, float weight, Vector3 sideAxis, Vector3 forward)
    {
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
