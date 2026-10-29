using UnityEngine;

// 추가 생성: 바퀴가 밟고 있는 노면에 따라 타이어 그립과 구름저항을 바꾼다.
// 컨셉 문구 "접지력을 잃고, 되찾고, 쓴다"에서 '잃는다'를 실제 물리로 만드는 컴포넌트다.
//
// 노면이 바뀔 때 일어나는 일 세 가지를 각각 물리 식으로 넣었다.
// 1) 마찰계수 μ: WheelCollider 마찰 곡선의 stiffness가 곧 μ 배율이다. 유니티 내장 타이어 모델을
//    그대로 쓰고 배율만 바꾼다. 그래서 슬립 곡선의 모양(얼마나 미끄러져야 최대 그립이 나오는가)은
//    그대로 두고 높이만 낮아진다.
// 2) 린 한계: 정상 선회에서 버틸 수 있는 린은 tan(lean) = μ로 정해진다. 컨트롤러의
//    SurfaceGripScale로 넘기면 조향 한계와 밸런스 목표 린이 같이 줄어든다. 두 바퀴 중 그립이
//    낮은 쪽을 쓴다. 먼저 미끄러지는 바퀴가 한계를 정하기 때문이다.
// 3) 구름저항: 자갈은 미끄러울 뿐 아니라 바퀴가 파고들어 속도를 먹는다. F = Crr × N
//    (N = 그 바퀴가 받는 하중). WheelCollider에는 구름저항 모델이 없어서 힘으로 직접 건다.
//
// 재질 판정은 TractionSurface.Evaluate로 한다. 지형 페인터가 재질을 칠할 때 쓴 것과 같은
// 함수라서, 화면에 보이는 자갈과 물리가 느끼는 자갈이 항상 같은 자리에 있다.
[RequireComponent(typeof(TractionBikeController))]
[DisallowMultipleComponent]
public class TractionSurfaceGrip : MonoBehaviour
{
    // 재질 하나의 물리값.
    [System.Serializable]
    public struct SurfaceProfile
    {
        [Tooltip("마찰 배율 μ. 아스팔트 1.0 기준. 린 한계는 atan(μ × tan 45°)로 따라 내려간다.")]
        [Range(0.1f, 1.5f)] public float grip;

        [Tooltip("구름저항 계수 Crr. 바퀴 하중 × 이 값만큼 구르는 방향 반대로 힘이 걸린다.")]
        [Range(0f, 0.6f)] public float rollingResistance;

        public SurfaceProfile(float grip, float rollingResistance)
        {
            this.grip = grip;
            this.rollingResistance = rollingResistance;
        }
    }

    [Header("참조 (비워두면 자동으로 찾는다)")]
    [SerializeField] private TractionRaceDirector raceDirector;
    [SerializeField] private TractionTrackPath track;

    [Header("재질별 물리값")]
    // 아스팔트의 구름저항은 0으로 둔다. 기존 튜닝(공기저항·엔진브레이크·최고속)이 전부 아스팔트
    // 위에서 맞춰져 있어서, 여기서 저항을 더하면 평지 최고속이 바뀌어 버린다.
    [SerializeField] private SurfaceProfile asphalt = new SurfaceProfile(1f, 0f);
    [SerializeField] private SurfaceProfile dirt = new SurfaceProfile(0.75f, 0.06f);
    [SerializeField] private SurfaceProfile gravel = new SurfaceProfile(0.45f, 0.3f);
    [SerializeField] private SurfaceProfile offroad = new SurfaceProfile(0.6f, 0.1f);

    private TractionBikeController controller;
    private Rigidbody body;
    private WheelCollider frontWheel;
    private WheelCollider rearWheel;

    // 처음 상태의 마찰 곡선. 배율은 항상 이 원본에 곱한다. 현재 값에 곱하면 매 스텝 누적되어
    // 그립이 0으로 수렴한다.
    private WheelFrictionCurve frontForwardBase;
    private WheelFrictionCurve frontSidewaysBase;
    private WheelFrictionCurve rearForwardBase;
    private WheelFrictionCurve rearSidewaysBase;

    // F3 오버레이가 읽는 값. 공중에 뜬 바퀴는 마지막으로 접지했을 때의 값을 유지한다.
    public TractionSurfaceWeights FrontSurface { get; private set; }
    public TractionSurfaceWeights RearSurface { get; private set; }
    public float FrontGrip { get; private set; } = 1f;
    public float RearGrip { get; private set; } = 1f;
    // 두 바퀴 중 낮은 그립. 린 한계를 정하는 값이다.
    public float LimitingGrip => Mathf.Min(FrontGrip, RearGrip);

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();
        body = GetComponent<Rigidbody>();
        frontWheel = controller.FrontWheel;
        rearWheel = controller.RearWheel;

        if (raceDirector == null) raceDirector = FindFirstObjectByType<TractionRaceDirector>();
        if (track == null) track = FindFirstObjectByType<TractionTrackPath>();

        if (frontWheel != null)
        {
            frontForwardBase = frontWheel.forwardFriction;
            frontSidewaysBase = frontWheel.sidewaysFriction;
        }
        if (rearWheel != null)
        {
            rearForwardBase = rearWheel.forwardFriction;
            rearSidewaysBase = rearWheel.sidewaysFriction;
        }
    }

    // 컴포넌트를 끄면 원래 마찰과 린 한계로 되돌린다. 켜고 끄면서 "그립 변화가 있을 때와 없을 때"를
    // 비교 촬영할 수도 있다.
    private void OnDisable()
    {
        if (frontWheel != null) SetStiffness(frontWheel, frontForwardBase, frontSidewaysBase, 1f);
        if (rearWheel != null) SetStiffness(rearWheel, rearForwardBase, rearSidewaysBase, 1f);
        if (controller != null) controller.SurfaceGripScale = 1f;
        FrontGrip = 1f;
        RearGrip = 1f;
    }

    private void FixedUpdate()
    {
        // 트랙이나 레이스 디렉터가 없는 씬(SampleScene 등)에는 노면이라는 개념이 없다.
        // 아무것도 바꾸지 않고 예전 동작 그대로 둔다.
        if (raceDirector == null || track == null) return;

        if (UpdateWheel(frontWheel, frontForwardBase, frontSidewaysBase, out TractionSurfaceWeights frontSurface, out float frontGrip))
        {
            FrontSurface = frontSurface;
            FrontGrip = frontGrip;
        }
        if (UpdateWheel(rearWheel, rearForwardBase, rearSidewaysBase, out TractionSurfaceWeights rearSurface, out float rearGrip))
        {
            RearSurface = rearSurface;
            RearGrip = rearGrip;
        }

        // 공중에서는 위에서 갱신이 안 되므로 마지막 접지 값이 그대로 넘어간다. 점프 중에 한계가
        // 튀면 착지 순간 밸런스 목표 린이 갑자기 바뀌어 흔들린다.
        controller.SurfaceGripScale = LimitingGrip;
    }

    // 바퀴 하나의 노면을 판정해 마찰을 바꾸고 구름저항을 건다. 공중에 떠 있으면 false.
    private bool UpdateWheel(WheelCollider wheel, WheelFrictionCurve forwardBase, WheelFrictionCurve sidewaysBase,
                             out TractionSurfaceWeights surface, out float grip)
    {
        surface = default;
        grip = 1f;
        if (wheel == null || !wheel.GetGroundHit(out WheelHit hit)) return false;

        if (hit.collider is TerrainCollider)
        {
            float distance = raceDirector.DistanceFromCenterAt(hit.point);
            surface = TractionSurface.Evaluate(track, distance);
        }
        else
        {
            // 지형이 아닌 콜라이더(울타리, 나중에 넣을 다리·점프대 메시)는 사람이 만든 단단한 면이라
            // 아스팔트로 본다. 거리로 판정하면 트랙 위에 놓인 점프대가 자갈로 잡힐 수 있다.
            surface = new TractionSurfaceWeights { Asphalt = 1f };
        }

        // 경계에서는 재질 비율대로 섞는다. 페인터가 칠한 블렌드와 같은 비율이라 화면과 맞는다.
        grip = Blend(surface, asphalt.grip, dirt.grip, gravel.grip, offroad.grip);
        float rollingResistance = Blend(surface, asphalt.rollingResistance, dirt.rollingResistance,
                                        gravel.rollingResistance, offroad.rollingResistance);

        SetStiffness(wheel, forwardBase, sidewaysBase, grip);
        ApplyRollingResistance(hit, rollingResistance);
        return true;
    }

    private static float Blend(TractionSurfaceWeights w, float asphaltValue, float dirtValue,
                               float gravelValue, float offroadValue)
    {
        return w.Asphalt * asphaltValue + w.Dirt * dirtValue + w.Gravel * gravelValue + w.Offroad * offroadValue;
    }

    // 원본 마찰 곡선의 stiffness에 그립 배율을 곱해 넣는다. WheelFrictionCurve는 구조체라서
    // 복사본을 고친 뒤 통째로 다시 넣어야 반영된다.
    private static void SetStiffness(WheelCollider wheel, WheelFrictionCurve forwardBase,
                                     WheelFrictionCurve sidewaysBase, float grip)
    {
        // 거의 안 바뀌었으면 다시 넣지 않는다. 아스팔트 위를 달리는 대부분의 시간에는 할 일이 없다.
        if (Mathf.Abs(wheel.sidewaysFriction.stiffness - sidewaysBase.stiffness * grip) < 0.001f) return;

        WheelFrictionCurve forward = forwardBase;
        forward.stiffness = forwardBase.stiffness * grip;
        wheel.forwardFriction = forward;

        WheelFrictionCurve sideways = sidewaysBase;
        sideways.stiffness = sidewaysBase.stiffness * grip;
        wheel.sidewaysFriction = sideways;
    }

    // 구름저항 F = Crr × N을 바퀴가 구르는 방향의 반대로 건다.
    //
    // 접지점이 아니라 무게중심에 거는 이유: 접지점에 걸면 실제처럼 앞으로 고꾸라지는 피치 토크가
    // 같이 생기는데, 밸런스 어시스트는 그 토크를 버티도록 튜닝되어 있지 않아서 자갈에 들어가는
    // 순간 넘어진다. 감속이라는 결과만 남기려고 무게중심에 건다.
    private void ApplyRollingResistance(WheelHit hit, float rollingResistance)
    {
        if (rollingResistance <= 0f || body == null) return;

        float rollingSpeed = Vector3.Dot(body.GetPointVelocity(hit.point), hit.forwardDir);
        // 정지 직전에 저항이 속도를 반대 방향으로 뒤집지 않도록 1 m/s 아래에서는 선형으로 줄인다.
        float fade = Mathf.Clamp01(Mathf.Abs(rollingSpeed));
        if (fade <= 0f) return;

        Vector3 force = -Mathf.Sign(rollingSpeed) * rollingResistance * hit.force * fade * hit.forwardDir;
        body.AddForce(force, ForceMode.Force);
    }
}
