using UnityEngine;
using UnityEngine.InputSystem;

// Two-wheeled vehicle built on WheelCollider. WheelCollider is designed around four-wheel cars —
// it models suspension, tyre slip and drive torque per wheel, but it assumes something else keeps
// the chassis upright. With only two wheels nothing does, so balance is a separate problem handled
// by TractionBikeBalance; this component only deals with drive, brake and steering.
//
// Wheel positions are Inspector fields rather than derived from the mesh: this bike model is a
// single merged mesh (Sketchfab split it into 65k-vertex chunks, not parts), so there are no wheel
// transforms to read hardpoints from. OnDrawGizmosSelected draws them so they can still be placed
// by eye against the visible bike.
[RequireComponent(typeof(Rigidbody))]
public class TractionBikeController : MonoBehaviour
{
    // 추가 생성(12일차): 바퀴 전용 레이어와 울타리 레이어의 이름. 에디터 메뉴(TractionPhysicsLayers)가 레이어를 만들 때와
    // 아래 Awake의 런타임 보정이 같은 이름을 읽는다. 한쪽만 바꾸면 보정이 조용히 꺼지므로 여기 한 곳에 둔다.
    public const string WheelLayerName = "BikeWheel";
    public const string BarrierLayerName = "TrackBarrier";

    [Header("Wheels")]
    [SerializeField] private WheelCollider frontWheel;
    [SerializeField] private WheelCollider rearWheel;

    [Header("Rider")]
    // Where the rider is placed when mounted. A named socket rather than a hard-coded offset,
    // because every bike model puts its seat somewhere different.
    [SerializeField] private Transform seatAnchor;

    [Header("Drive")]
    // Torque at the rear wheel. A real 600cc bike puts roughly 60 Nm at the crank, multiplied by
    // gearing to well over 1000 Nm at the wheel in first gear. No gearbox here yet, so this is a
    // single flat figure chosen to accelerate convincingly rather than to match any real engine.
    [SerializeField] private float motorTorque = 900f;
    [SerializeField] private float brakeTorque = 2000f;
    // Speed cap, in m/s. 30 m/s = 108 km/h, which crosses the 2km map in about 70 seconds — the
    // figure the map was sized against on day 1.
    [SerializeField] private float maxSpeed = 30f;

    // 추가 생성(21일차): 트랙션 컨트롤 — 뒷바퀴로 보내는 토크를 "지금 그 바퀴가 미끄러지지 않고 낼 수 있는 최대 힘 × 반지름"으로 자른다.
    //   왜: 900 N·m ÷ 반지름 0.27 m ≈ 3,300 N인데 뒷바퀴 그립은 μ 2.0 × 하중(약 1,100~1,400 N) ≈ 2,200~2,800 N이라, 풀 스로틀이면
    //   가속 내내 앞뒤 미끄럼이 마찰 곡선 꼭대기(extremumSlip)를 넘어 헛돌았다(타이어 끼익·스키드 자국이 가속마다 생김, 사용자 녹음으로 확인).
    //   꼭대기를 넘으면 힘이 asymptoteValue(0.5배)까지 떨어져 가속도 손해다. 실제 바이크의 트랙션 컨트롤처럼 꼭대기 바로 아래에 붙여 쓴다.
    //   최대 힘 = 바퀴 하중(WheelHit.force) × 마찰 stiffness × extremumValue. stiffness는 노면 그립(TractionSurfaceGrip)이 흙길에서 낮추므로
    //   지금 값을 그대로 읽으면 노면마다 맞는 상한이 된다.
    [Header("Traction Control")]
    [SerializeField] private bool tractionControl = true;
    // 꼭대기의 몇 배까지 쓸지. 1에 붙이면 하중이 순간 줄 때(요철) 넘어가므로 조금 남긴다.
    [SerializeField, Range(0.5f, 1f)] private float tractionMargin = 0.9f;

    [Header("Parking")]
    // A WheelCollider with neither motor nor brake torque free-wheels. The terrain here is
    // generated from noise and so is never truly flat, which means a bike left alone rolls off down
    // whatever gradient it happens to be parked on, picks up speed and eventually falls over — with
    // no input touched. Holding a brake while stationary and off-throttle is what every vehicle sim
    // does about this.
    [SerializeField] private float parkingBrakeTorque = 1500f;
    [SerializeField] private float parkingSpeedThreshold = 0.8f;
    // Coasting at speed should slow down, not glide forever. Stands in for engine braking and
    // rolling resistance until there is a drivetrain to model them properly.
    [SerializeField] private float engineBrakeTorque = 120f;

    // 추가 생성: 공기저항 계수. 가속도로 직접 표현하므로 질량과 무관하다 (a = c * v^2).
    //
    // maxSpeed는 모터 토크만 자르기 때문에 내리막에서는 중력이 계속 밀어 상한을 넘긴다.
    // 23번 녹화에서 137 km/h까지 올라갔는데, 이건 상한 대비 +27%다. 그 결과 하중이 v^2로
    // 커져서 컴프레션 구간에서 서스펜션이 travel 0%까지 바닥을 쳤고, 조향 한계도 0.66도까지
    // 좁아졌다.
    //
    // 속도를 강제로 자르지 않고 공기저항을 넣는 이유: 실제로 내리막 종단속도를 정하는 게
    // 이것이고, 평지 최고속에는 거의 영향이 없으면서 내리막만 자연스럽게 잡힌다. 0.0008이면
    // 33 m/s에서 감속 0.9 m/s^2로 9%대 경사의 중력 성분과 균형을 이룬다 (= 그 경사의 종단속도).
    // 0으로 두면 공기저항 없는 이전 거동으로 돌아간다.
    [SerializeField] private float dragCoefficient = 0.0008f;

    [Header("Steering")]
    // Bikes steer through far smaller handlebar angles than cars steer their wheels. This is the
    // limit at a standstill; at speed the real limit is far tighter and comes from the lean below.
    [SerializeField] private float maxSteerAngle = 22f;
    // The lean a corner may demand. Steering is then limited to whatever angle keeps the required
    // lean inside it, which is the whole point: a bike's cornering limit IS its lean limit, and
    // steering harder than that does not turn tighter — it falls over.
    //
    //   tan(lean) = v^2 * tan(steer) / (g * wheelbase)
    //
    // Inverted for steer, this collapses fast. At 98 km/h with a 2m wheelbase the usable steering
    // angle is under 2 degrees. An earlier version scaled the limit by an invented 1/(1+v/12) curve
    // instead, which still allowed ~7 degrees there — a demand for 81 degrees of lean, clamped to
    // 45, which the bike slammed into and fell straight over. Real riders do steer this little.
    [SerializeField] private float maxCorneringLean = 45f;
    [SerializeField] private float steerSmoothing = 8f;
    // 추가 생성(20일차): 키보드 조향 입력을 서서히 올린다(옛 Input Manager의 sensitivity·gravity와 같은 일 — 새 Input System에는 없다).
    // 키는 0 아니면 1이라 누르는 순간 그 속도의 최대 린(약 43°)으로 꺾였다. 조향 보조를 끈 뒤 점프 진입로·출렁다리 앞에서 크게 휘청이다
    // 기운 채 들어가 떨어진 기록 2건. 톡 치면 조금, 누르고 있으면 끝까지 눕는다.
    [Tooltip("키를 누르고 있을 때 조향 입력이 0에서 1까지 오르는 빠르기(1/초).")]
    [SerializeField] private float keySteerRise = 2.5f;
    [Tooltip("키를 떼거나 반대 키를 누를 때 0으로 돌아오는 빠르기(1/초).")]
    [SerializeField] private float keySteerReturn = 6f;

    [Header("Drift Assist (Left Shift)")]
    // 추가 생성: 명조(Wuthering Waves) 바이크의 드리프트-부스트를 참고한 라이더 기술.
    // 기본 상태는 지금 물리 그대로(가혹함)를 유지하고, 누르고 도는 동안에만 린 한계를 풀어준다.
    // R은 이미 "넘어진 바이크 세우기"에 쓰이고 있어서 겹치면 코너 중 R을 눌렀을 때 속도가
    // 통째로 0이 되는 사고가 나기 때문에 별도 키로 뺐다. 처음엔 Q로 넣었는데, A(왼쪽 조향)와
    // 같은 손 반대쪽 끝이라 왼쪽 코너에서 동시에 누르기 불편했다 — Shift는 A/D를 짚은 손 그대로
    // 새끼손가락이 얹혀 있는 자리라 왼쪽 코너링 중에도 자세가 안 바뀐다.
    [SerializeField] private float driftLeanBonus = 16f;
    // 추가 생성: 드리프트 중 린의 절대 상한(도). 보너스를 그대로 더하면 45 + 16 = 61도까지 눕는데, 그만큼 누우면
    // 차체가 노면에 거의 붙고, 벽 근처에서는 바이크가 벽에 튕기다 넘어가 트랙 밖으로 나갔다(10일차).
    // 보너스와 따로 두는 이유: 보너스는 "드리프트가 얼마나 더 눕게 해주나"이고 이쪽은 "어떤 경우에도 여기까지"라서,
    // 나중에 기본 한계(maxCorneringLean)를 바꿔도 드리프트 최대 린이 따라 올라가지 않는다.
    [SerializeField] private float maxDriftLean = 52f;
    // 게이지는 실제로 돌고 있을 때만 찬다 — 제자리에서 Q만 누르고 있어도 부스트가 쌓이면
    // "기술"이 아니라 그냥 버튼이 되어버린다.
    [SerializeField] private float driftChargeRate = 0.6f;
    [SerializeField] private float driftMinSpeedToCharge = 3f;
    // 이만큼도 못 채웠으면 뗐을 때 아무 일도 없다 — 실수로 톡 건드린 것까지 부스트로 치면
    // 게이지가 있다는 게 무의미해진다.
    [SerializeField] private float driftMinChargeToBoost = 0.15f;
    // 완충 상태에서 뗐을 때 더해지는 순간 속도(m/s). ForceMode.VelocityChange라 질량과 무관하다.
    [SerializeField] private float driftBoostImpulse = 14f;
    // 추가 생성: 부스트가 밀어올릴 수 있는 속도 상한(m/s). maxSpeed는 "엔진으로 낼 수 있는 순항
    // 속도"고 이쪽은 "기술로 잠깐 넘길 수 있는 속도"라서 별도 숫자다. 이게 없으면 코너마다
    // 부스트가 누적돼 속도가 무한정 올라간다 — 영상 50초의 31.8 m/s(상한 30)가 그 시작이었다.
    [SerializeField] private float driftBoostSpeedCeiling = 40f;

    [Header("Chassis")]
    // Measured from the midpoint of the two axles rather than from the Rigidbody's automatic centre
    // of mass. The automatic value is the average of the colliders, which for a bike sits far too
    // high and makes the chassis pitch and roll like a broom balanced on end. Deriving it from the
    // axles also makes it independent of when colliders happen to register during startup.
    [SerializeField] private Vector3 centerOfMassOffset = new Vector3(0f, -0.1f, 0f);

    private Rigidbody body;
    private float steerInput;
    private float currentSteerAngle;
    private TractionBikeBalance balance; // 추가 생성(19일차)
    private bool driftHeld;
    private float driftCharge;
    // 추가 생성: 사운드(TractionBikeAudio)가 읽는다. FixedUpdate 지역 변수로만 두면 밖에서 볼 수 없다.
    private float throttleInput;
    // 추가 생성(14일차): 직접 주행 기록기(TractionRideRecorder)가 읽는다. 스로틀과 같은 이유로 지역 변수에서 꺼냈다.
    private float brakeInput;

    // Whether this bike is the thing the player is currently driving. Off by default: a parked bike
    // that still reads the keyboard would be steered and throttled while the player is walking
    // around on foot, because both controllers poll Keyboard.current directly. Exactly one thing
    // owns the input at a time, and TractionRideController is what decides which.
    public bool InputEnabled { get; set; }
    // 추가 생성(14일차): 사고 연출(TractionCrashSequence) 동안 잠깐 입력을 막는다. InputEnabled와 따로 두는 이유: 그쪽은 "누가
    // 이 바이크를 타고 있나"(TractionRideController가 정함)이고, 이쪽은 "타고는 있지만 지금은 조작이 안 먹는다"라서 주인이 다르다.
    // 같은 값을 둘이 껐다 켜면, 사고 중에 내렸다가 연출이 끝날 때 다시 켜져 걷는 동안 바이크가 움직이는 식으로 엉킨다.
    public bool InputSuspended { get; set; }

    public Transform SeatAnchor => seatAnchor != null ? seatAnchor : transform;
    // Owned here rather than duplicated in TractionBikeBalance. The steering limit and the balance
    // target are two consequences of the same number, and letting each keep its own copy is how
    // they end up disagreeing — the steering allows a corner the balance refuses to lean into.
    //
    // 추가 생성: Shift를 누르고 있는 동안 driftLeanBonus를 더한다. 여기 한 곳에서만 더하면 조향
    // 한계(SteerLimitAtCurrentSpeed)와 밸런스의 목표 린(TractionBikeBalance.ComputeTargetLean)
    // 양쪽에 자동으로 같이 반영된다 — 어느 한쪽만 완화하면 "조향은 도는데 몸은 안 눕는다" 또는
    // 그 반대의 불일치가 난다.
    //
    // 수정: 노면 그립 배율(SurfaceGripScale)을 반영한다. 타이어가 버틸 수 있는 정상 선회의 린은
    // tan(lean) = μ로 정해진다. 기본값 45도는 tan 1.0, 즉 아스팔트 μ 1.0과 맞아떨어지므로
    // 그립 배율을 tan에 곱하면 그 노면의 린 한계가 나온다(자갈 0.45 → 24도).
    // 여기 한 곳에서 걸어야 조향 한계와 밸런스 목표 린이 같이 줄어든다 — 드리프트 보너스와 같은 이유.
    public float MaxCorneringLean
    {
        get
        {
            float lean = maxCorneringLean + (driftHeld ? driftLeanBonus : 0f);
            // 추가 생성: 드리프트 중에는 maxDriftLean을 넘지 못한다. 조향 한계와 밸런스 목표 린이 둘 다 이 값을 읽으므로
            // 여기 한 곳에서 자르면 "핸들은 더 꺾이는데 몸은 안 눕는" 불일치 없이 같이 묶인다.
            if (driftHeld) lean = Mathf.Min(lean, maxDriftLean);
            if (SurfaceGripScale >= 1f) return lean;
            return Mathf.Atan(SurfaceGripScale * Mathf.Tan(lean * Mathf.Deg2Rad)) * Mathf.Rad2Deg;
        }
    }

    // 추가 생성: 노면 그립 배율. TractionSurfaceGrip이 매 물리 스텝 덮어쓴다. 기본값 1은 "제한 없음"이라
    // 그립 컴포넌트가 없는 바이크는 예전과 똑같이 동작한다.
    public float SurfaceGripScale { get; set; } = 1f;
    // 추가 생성: 자동 측정(TractionPhysicsProbe)용 외부 입력. 켜져 있으면 키보드 대신 이 값으로 달린다.
    // 사람이 몰면 진입 속도가 매번 달라 측정끼리 비교가 안 되므로, 같은 조건을 반복하려고 둔다.
    public bool AutopilotActive { get; set; }
    public float AutopilotThrottle { get; set; }
    public float AutopilotSteer { get; set; }
    // 추가 생성: 자동 측정용 "기어 중립으로 굴러가기". 켜면 스로틀을 뗐을 때 엔진 브레이크를 걸지 않는다.
    // 언덕 측정은 v² = v0² − 2gh(탄력만으로 오르기)와 비교하는데, 엔진 브레이크(뒷바퀴 120 N·m, 약 0.2g 감속)가
    // 걸려 있으면 브레이크를 밟으며 오른 셈이라 에너지 비교가 성립하지 않는다 — 10일차 측정에서 에너지가 13%만 남았다.
    // 구름저항(노면 Crr, TractionSurfaceGrip)과 공기저항은 실제 손실이므로 그대로 둔다.
    public bool AutopilotNeutral { get; set; }
    // 추가 생성: 자동 완주 테스트(TractionLapTest)용 제동(0~1)과 드리프트. 측정 프로브는 직선만 달려서 스로틀만으로
    // 충분했지만, 한 바퀴를 돌려면 코너 앞에서 앞뒤 브레이크로 감속해야 한다 — 역방향 스로틀은 뒷바퀴 하나만 잡아서
    // 헤어핀 앞 제동 거리가 모자란다. 드리프트는 사람이 Shift로 눕던 상황(울타리를 넘던 주행)을 재현하려고 둔다.
    public float AutopilotBrake { get; set; }
    public bool AutopilotDrift { get; set; }
    // 추가 생성: 드리프트 중 실제로 허용되는 린(보너스와 상한 중 작은 쪽). 완주 테스트가 드리프트 바퀴의 코너 속도를 계획할 때 읽는다.
    public float DriftLeanLimit => Mathf.Min(maxCorneringLean + driftLeanBonus, maxDriftLean);
    // 추가 생성: 그립 컴포넌트가 휠을 따로 연결받지 않고 컨트롤러에서 가져가도록 노출한다.
    public WheelCollider FrontWheel => frontWheel;
    public WheelCollider RearWheel => rearWheel;
    // Surfaced for the debug overlay. Both of these decide how far the bike is asked to lean, so
    // when a small steering input demands a huge lean, these are the two numbers to read first.
    // 추가 생성(19일차): 조향 보조. 구간을 아는 쪽(TractionGapTest 등)이 −1~1의 조향과 섞는 비율을 넣는다. 힘은 더하지 않고 핸들만 돕는다.
    public float AssistSteer { get; set; }
    public float AssistWeight { get; set; }
    public float SteerLimitFor(float direction) => SteerLimitAtCurrentSpeed(direction);

    public float SteerLimit => SteerLimitAtCurrentSpeed(steerInput); // 수정(19일차): 기운 면에서는 좌우 한계가 다르다.
    // 추가 생성: F3 오버레이가 게이지를 그리기 위해 읽는다.
    public float DriftCharge => driftCharge;
    public bool DriftAssistActive => driftHeld;
    // 추가 생성: 엔진음이 스로틀 개도와 속도 상한을 읽는다. 사운드 쪽에서 maxSpeed를 따로 들고
    // 있으면 물리 쪽 상한을 바꿨을 때 조용히 어긋난다 — 숫자의 주인은 한 곳이어야 한다.
    public float ThrottleInput => throttleInput;
    public float MaxSpeed => maxSpeed;
    // 추가 생성(14일차): 이번에 실제로 들어간 조향(−1 왼쪽 ~ +1 오른쪽)과 제동(0~1). 자동 주행 중이면 자동 주행 값이다.
    // 직접 주행 기록이 "벽에 붙은 동안 사람이 어느 쪽으로 꺾고 있었나"를 남기려고 둔다 — AutopilotSteer는 사람이 탈 때 0이다.
    public float SteerInput => steerInput;
    public float BrakeInput => brakeInput;

    // Read by TractionBikeBalance to work out how far the bike should be leaning for the corner it
    // is currently taking, and by the debug overlay.
    public float CurrentSteerAngle => currentSteerAngle;
    public float ForwardSpeed => body != null ? Vector3.Dot(body.linearVelocity, transform.forward) : 0f;
    // One wheel down is enough to have something to push against; the balance assist checks this
    // before applying any correction.
    public bool IsGrounded => (frontWheel != null && frontWheel.isGrounded)
                              || (rearWheel != null && rearWheel.isGrounded);
    public float Wheelbase => frontWheel != null && rearWheel != null
        ? Vector3.Distance(frontWheel.transform.localPosition, rearWheel.transform.localPosition)
        : 1.4f;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        balance = GetComponent<TractionBikeBalance>(); // 추가 생성(19일차): 기운 면의 조향 한계를 구할 때 읽는다. 없으면 예전 식만 쓴다.
        if (frontWheel != null && rearWheel != null)
        {
            Vector3 axleMidpoint = (frontWheel.transform.localPosition + rearWheel.transform.localPosition) * 0.5f;
            body.centerOfMass = axleMidpoint + centerOfMassOffset;
        }

        IgnoreBarrierForWheels(); // 추가 생성
    }

    // 추가 생성(12일차): 바퀴가 울타리를 땅으로 읽지 않게 한다. 이유는 TractionPhysicsLayers(에디터) 주석에 있다.
    // 레이어와 충돌 매트릭스는 에디터 메뉴가 프로젝트에 저장하지만, 매트릭스 저장이 빠졌거나 프로젝트 설정만 안 따라온
    // 경우에도 Play에서는 확실히 걸리도록 여기서 한 번 더 건다. 레이어가 아직 없으면(메뉴를 안 눌렀으면) 아무것도 하지 않는다.
    private void IgnoreBarrierForWheels()
    {
        int barrierLayer = LayerMask.NameToLayer(BarrierLayerName);
        if (barrierLayer < 0) return;

        // 콜라이더별 제외 레이어. 바퀴 자기 자신에게만 걸리므로 차체(루트의 BoxCollider)는 계속 울타리에 막힌다.
        if (frontWheel != null) frontWheel.excludeLayers = frontWheel.excludeLayers | (1 << barrierLayer);
        if (rearWheel != null) rearWheel.excludeLayers = rearWheel.excludeLayers | (1 << barrierLayer);

        // 레이어 충돌 매트릭스. 바퀴가 차체와 같은 레이어에 있으면 이걸 끄는 순간 차체도 울타리를 통과하므로,
        // 바퀴 레이어가 따로 있을 때만 끈다.
        int wheelLayer = LayerMask.NameToLayer(WheelLayerName);
        if (wheelLayer >= 0 && wheelLayer != gameObject.layer) Physics.IgnoreLayerCollision(wheelLayer, barrierLayer, true);
    }

    private void Start()
    {
        // Placed by hand in the editor, the bike is rarely at exactly terrain height. Starting even
        // slightly buried makes PhysX resolve the overlap by shoving the chassis out, which launches
        // the bike across the map before any of the driving code has run. Start() rather than
        // Awake() so the terrain collider is certain to be registered.
        SnapToGround();
    }

    private void Update()
    {
        // 추가 생성: 자동 측정 중에는 키보드 대신 측정 도구의 조향을 쓴다.
        if (AutopilotActive)
        {
            steerInput = Mathf.Clamp(AutopilotSteer, -1f, 1f);
            // 추가 생성: 드리프트도 자동 주행 값을 따른다. 게이지·부스트(UpdateDriftAssist)는 건너뛴다 —
            // 테스트가 보려는 건 린 상한과 울타리이고, 부스트가 끼면 같은 주행을 반복해도 속도가 달라진다.
            driftHeld = AutopilotDrift;
            return;
        }

        Keyboard kb = Keyboard.current;
        if (kb == null || !InputEnabled || InputSuspended)
        {
            steerInput = 0f;
            // 추가 생성(14일차): 사고 연출 중에는 드리프트 게이지도 비운다. 누른 채 사고가 나면 리스폰 직후 부스트가 터진다.
            if (InputSuspended)
            {
                driftHeld = false;
                driftCharge = 0f;
            }
            return;
        }

        float keyTarget = 0f;
        if (kb.aKey.isPressed) keyTarget -= 1f;
        if (kb.dKey.isPressed) keyTarget += 1f;
        // 떼거나 반대로 누를 때는 0까지 빨리, 0에서 키 쪽으로는 천천히.
        bool easing = keyTarget * steerInput < 0f || Mathf.Abs(keyTarget) < Mathf.Abs(steerInput);
        steerInput = Mathf.MoveTowards(steerInput, keyTarget, (easing ? keySteerReturn : keySteerRise) * Time.deltaTime);

        if (kb.rKey.wasPressedThisFrame)
        {
            ResetUpright();
        }

        UpdateDriftAssist(kb);
    }

    // 추가 생성: Shift를 누르고 도는 동안 게이지가 차고, 떼는 순간 그만큼 부스트가 터진다.
    // 실제로 조향 중일 때만 채우는 이유는 위 필드 주석과 같다 — "기술"이라는 틀을 유지하려면
    // 아무 때나 눌러서 되는 버튼이면 안 된다.
    private void UpdateDriftAssist(Keyboard kb)
    {
        bool wasHeld = driftHeld;
        driftHeld = kb.leftShiftKey.isPressed;

        bool activelyTurning = Mathf.Abs(steerInput) > 0.1f;
        bool fastEnough = Mathf.Abs(ForwardSpeed) > driftMinSpeedToCharge;
        if (driftHeld && activelyTurning && fastEnough && IsGrounded)
        {
            driftCharge = Mathf.Clamp01(driftCharge + driftChargeRate * Time.deltaTime);
        }

        if (wasHeld && !driftHeld)
        {
            ReleaseDriftBoost();
        }
    }

    private void ReleaseDriftBoost()
    {
        // 수정(14일차): 바퀴가 땅에 닿아 있을 때만 터뜨린다. 충전은 접지 중에만 되지만 발사는 조건이 없어서, 벽에 부딪혀
        // 옆으로 누운 채(린 70~128°, 두 바퀴 공중) 미끄러지다 Shift를 떼면 부스트가 터졌다 — 직접 주행 기록에서 5번,
        // 한 번에 23~51 km/h씩 누운 바이크를 벽을 따라 다시 밀어 붙였다. 쌓인 게이지는 아래에서 그대로 비운다.
        if (driftCharge >= driftMinChargeToBoost && IsGrounded)
        {
            // 추가 생성: 부스트 방향을 수평면에 투영한다. transform.forward는 차체가 향한 방향이라
            // 노즈가 들려 있으면 Y 성분이 섞이는데, 14 m/s 임펄스는 10도만 들려도 2.4 m/s가 위로
            // 꽂힌다 — 언덕이나 크레스트에서 Shift를 떼면 바이크가 그대로 발사되던 원인이다.
            // 지형 경사면이 아니라 월드 수평을 기준으로 삼는 이유: 내리막에서 살짝 지면 쪽으로
            // 눌리는 건 안전한 방향이고, 오르막에서 위로 뜨는 것만 확실히 막으면 된다.
            Vector3 boostDirection = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (boostDirection.sqrMagnitude > 0.0001f)
            {
                boostDirection.Normalize();

                // 추가 생성: 남은 여유분만큼만 더한다. VelocityChange는 ApplyDrive의 maxSpeed 차단을
                // 거치지 않아서(그쪽은 motorTorque만 자른다) 상한을 여기서 직접 걸어야 한다.
                float headroom = Mathf.Max(0f, driftBoostSpeedCeiling - ForwardSpeed);
                float impulse = Mathf.Min(driftBoostImpulse * driftCharge, headroom);
                if (impulse > 0f)
                {
                    // VelocityChange는 질량과 무관하게 정확히 이 값만큼 속도를 더한다 — Force와 달리
                    // 매 프레임 걸리는 게 아니라 한 번만 적용되므로 FixedUpdate가 아니어도 안전하다.
                    body.AddForce(boostDirection * impulse, ForceMode.VelocityChange);
                }
            }
        }
        driftCharge = 0f;
    }

    private void FixedUpdate()
    {
        if (frontWheel == null || rearWheel == null) return;

        Keyboard kb = Keyboard.current;
        float throttle = 0f;
        float brake = 0f;
        // A bike nobody is riding still runs its physics — suspension, balance assist and the
        // parking brake all keep working. It just receives no input, so it sits where it was left.
        if (kb != null && InputEnabled && !InputSuspended) // 수정(14일차): 사고 연출 중에는 입력을 받지 않는다
        {
            if (kb.wKey.isPressed) throttle += 1f;
            if (kb.sKey.isPressed) throttle -= 1f;
            if (kb.spaceKey.isPressed) brake = 1f;
        }

        // 추가 생성: 자동 측정 중에는 측정 도구의 스로틀을 쓴다.
        if (AutopilotActive)
        {
            throttle = Mathf.Clamp(AutopilotThrottle, -1f, 1f);
            brake = Mathf.Clamp01(AutopilotBrake); // 추가 생성: 자동 주행 제동(측정 프로브는 0으로 둔다)
        }

        throttleInput = throttle;
        brakeInput = brake; // 추가 생성(14일차)

        ApplyAerodynamicDrag();

        ApplySteering();
        ApplyDrive(throttle, brake);
    }

    // 속도의 제곱에 비례해 진행 방향 반대로 작용한다. 전방 축이 아니라 실제 속도 벡터를 쓰는
    // 이유: 공중에서 아래로 떨어지는 성분에도 저항이 걸려야 하고, 옆으로 미끄러지는 성분도
    // 마찬가지다. 전방 축만 쓰면 옆미끄러짐이 공짜가 된다.
    private void ApplyAerodynamicDrag()
    {
        if (dragCoefficient <= 0f) return;

        Vector3 velocity = body.linearVelocity;
        float speed = velocity.magnitude;
        if (speed < 0.1f) return;

        // ForceMode.Acceleration이라 질량을 바꿔도 이 계수의 의미가 유지된다.
        body.AddForce(-velocity / speed * (dragCoefficient * speed * speed), ForceMode.Acceleration);
    }

    private void ApplySteering()
    {
        // Lerp rather than snap: an instant steering angle change at speed spikes the front tyre's
        // slip angle for one physics step, which reads as the bike suddenly snapping sideways.
        // 수정(19일차): 연출 구간(벽 타기)의 조향 보조. 무게가 0이면 예전과 같다.
        float input = Mathf.Lerp(steerInput, AssistSteer, AssistWeight);
        float targetAngle = input * SteerLimitAtCurrentSpeed(input);
        currentSteerAngle = Mathf.Lerp(currentSteerAngle, targetAngle, steerSmoothing * Time.fixedDeltaTime);
        frontWheel.steerAngle = currentSteerAngle;
    }

    // The largest steering angle whose required lean still fits inside MaxCorneringLean, from
    // tan(lean) = v^2 * tan(steer) / (g * wheelbase) solved for steer.
    //
    // 추가 생성: 필드(maxCorneringLean)가 아니라 프로퍼티(MaxCorneringLean)를 읽는다. 필드를 직접
    // 읽으면 Q 드리프트 보너스가 밸런스의 목표 린에는 반영되면서 여기 조향 한계에는 안 걸려서,
    // "몸은 더 눕는데 핸들은 그만큼 안 꺾이는" 불일치가 난다.
    //
    // 수정(19일차): 옆으로 기운 면에서는 중력의 옆 성분 때문에 위쪽으로 트는 한계와 아래쪽으로 트는 한계가 다르다. 노면에서 잰 린이
    // 한계 안이어야 한다는 조건 |a_옆 − g_옆| ≤ 겉보기 하중 × tan(한계)를 조향 방향에 대해 푼다. 평지에서는 예전 식이다.
    private float SteerLimitAtCurrentSpeed(float direction)
    {
        float speed = Mathf.Abs(ForwardSpeed);
        // Below walking pace the formula divides by almost nothing and the limit is meaningless;
        // manoeuvring in a car park is not lean-limited anyway.
        if (speed < 1f) return maxSteerAngle;

        float tanSteer = Physics.gravity.magnitude * Wheelbase
                         * Mathf.Tan(MaxCorneringLean * Mathf.Deg2Rad) / (speed * speed);
        if (balance != null && balance.SurfaceWeight > 0f)
        {
            float grip = balance.NormalAcceleration * Mathf.Tan(MaxCorneringLean * Mathf.Deg2Rad);
            // 왼쪽(−)으로 틀 때는 왼쪽으로 당기는 중력만큼 여유가 늘고, 오른쪽으로 틀 때는 그만큼 준다.
            float available = direction < 0f ? grip + balance.SideGravity : grip - balance.SideGravity;
            tanSteer = Mathf.Max(0f, available) * Wheelbase / (speed * speed);
        }
        return Mathf.Min(maxSteerAngle, Mathf.Atan(tanSteer) * Mathf.Rad2Deg);
    }

    // 추가 생성(21일차): 트랙션 컨트롤이 이번 스텝에 토크를 잘랐는지(소리 녹음기·화면 표시가 읽는다).
    public bool TractionLimiting { get; private set; }
    // 마지막으로 땅에 닿아 있을 때 잰 토크 상한. 뒷바퀴가 뜬 동안은 이 값을 그대로 쓴다(뜬 순간 상한이 0이 되면 착지 때 바퀴가 느려 끌린다).
    private float tractionTorqueCap = float.PositiveInfinity;

    // 추가 생성(21일차): 뒷바퀴가 미끄러지지 않고 낼 수 있는 최대 토크 × 여유(tractionMargin).
    //   유니티 WheelCollider의 앞뒤 마찰 힘 = 마찰 곡선 값 × stiffness × 바퀴 하중이고, 곡선 값의 꼭대기가 extremumValue다.
    //   토크가 꼭대기 힘 × 반지름보다 작으면 미끄럼이 꼭대기(extremumSlip) 안쪽에서 멈춰 힘이 그대로 땅에 전해진다.
    //   미끄럼을 재서 줄이는 방식(되먹임)은 한 박자 늦게 반응해 넘었다 돌아오기를 반복하므로, 하중으로 미리 자르는 쪽을 골랐다.
    private float TractionTorqueLimit()
    {
        if (rearWheel.GetGroundHit(out WheelHit hit))
        {
            WheelFrictionCurve forward = rearWheel.forwardFriction;
            float peakForce = hit.force * forward.stiffness * forward.extremumValue;
            tractionTorqueCap = peakForce * rearWheel.radius * tractionMargin;
        }
        return tractionTorqueCap;
    }

    private void ApplyDrive(float throttle, float brake)
    {
        float speed = ForwardSpeed;
        bool overSpeed = Mathf.Abs(speed) >= maxSpeed;
        // 수정(21일차): 트랙션 컨트롤 상한을 건다(앞으로 미는 토크만 — 후진·엔진 브레이크는 그대로).
        float torque = overSpeed ? 0f : throttle * motorTorque;
        TractionLimiting = false;
        if (tractionControl && torque > 0f)
        {
            float limit = TractionTorqueLimit();
            if (torque > limit)
            {
                torque = limit;
                TractionLimiting = true;
            }
        }
        rearWheel.motorTorque = torque;

        if (brake > 0f)
        {
            // Braking goes to both wheels, weighted forward. On a bike the front wheel does most of
            // the stopping because weight transfers onto it under deceleration — but all of it on
            // the front would tip the bike over its own front axle.
            frontWheel.brakeTorque = brake * brakeTorque * 0.7f;
            rearWheel.brakeTorque = brake * brakeTorque * 0.3f;
            return;
        }

        bool offThrottle = Mathf.Abs(throttle) < 0.01f;
        if (offThrottle && Mathf.Abs(speed) < parkingSpeedThreshold)
        {
            frontWheel.brakeTorque = parkingBrakeTorque;
            rearWheel.brakeTorque = parkingBrakeTorque;
        }
        else if (offThrottle)
        {
            frontWheel.brakeTorque = 0f;
            // 수정: 자동 측정이 중립을 요청하면 엔진 브레이크를 걸지 않는다(AutopilotNeutral 주석 참고).
            rearWheel.brakeTorque = AutopilotActive && AutopilotNeutral ? 0f : engineBrakeTorque;
        }
        else
        {
            frontWheel.brakeTorque = 0f;
            rearWheel.brakeTorque = 0f;
        }
    }

    // A fallen bike stays fallen — the balance assist deliberately gives up past a lean it could
    // not physically recover from. Without a way to stand it back up, every tuning pass would mean
    // leaving Play mode, so this is a tool rather than a gameplay feature.
    [ContextMenu("Reset Upright")]
    public void ResetUpright()
    {
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        // Keep the heading, drop the roll and pitch.
        body.rotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
        SnapToGround();
    }

    // Drops the bike onto whatever is underneath so the wheels rest just above the surface, letting
    // the suspension settle from there.
    private void SnapToGround()
    {
        if (frontWheel == null || rearWheel == null) return;

        Vector3 origin = transform.position + Vector3.up * 100f;
        // RaycastAll and filter rather than a plain Raycast: a plain one hits the bike's own chassis
        // collider on the way down and reports the top of the bike as the ground. That is the same
        // mistake SimpleCharacterMovement.SnapToGround made, where it launched the character its own
        // height into the air on entering Play mode.
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 500f);
        float groundY = float.NegativeInfinity;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.attachedRigidbody == body) continue;
            groundY = Mathf.Max(groundY, hit.point.y);
        }

        if (float.IsNegativeInfinity(groundY)) return;

        // Lowest point the wheels reach, in the bike's own space, with the suspension unloaded.
        float lowestWheel = Mathf.Min(frontWheel.transform.localPosition.y - frontWheel.radius,
                                      rearWheel.transform.localPosition.y - rearWheel.radius);
        Vector3 position = transform.position;
        position.y = groundY - lowestWheel + 0.05f;
        body.position = position;
        transform.position = position;
    }

    // Wheel hardpoints have to be placed by hand because the mesh carries none. Drawing them means
    // that placement happens against the visible bike in the Scene view instead of by typing numbers.
    private void OnDrawGizmosSelected()
    {
        DrawWheelGizmo(frontWheel, Color.cyan);
        DrawWheelGizmo(rearWheel, Color.yellow);

        // Which end the physics calls the front. Nothing in a merged mesh says which way the model
        // faces, so the setup tool can only pick the long axis, not its direction — and getting it
        // backwards puts the steered wheel at the tail, where steering inverts exactly the way
        // rear-wheel steering does. Check this arrow points at the bike's nose; if it doesn't, run
        // Tools > Traction > 바이크 설정 > Flip Bike Forward.
        Gizmos.color = Color.green;
        Vector3 from = transform.position + Vector3.up * 0.5f;
        Vector3 to = from + transform.forward * 1.5f;
        Gizmos.DrawLine(from, to);
        Gizmos.DrawWireSphere(to, 0.12f);

        if (Application.isPlaying && body != null)
        {
            Gizmos.color = Color.magenta;
            Gizmos.DrawWireSphere(transform.TransformPoint(body.centerOfMass), 0.08f);
        }
    }

    private static void DrawWheelGizmo(WheelCollider wheel, Color color)
    {
        if (wheel == null) return;

        Gizmos.color = color;
        Vector3 center = wheel.transform.TransformPoint(wheel.center);
        Gizmos.DrawWireSphere(center, wheel.radius);
        // Suspension travel, drawn as the segment the wheel can move along.
        Gizmos.DrawLine(center + wheel.transform.up * wheel.suspensionDistance * 0.5f,
                        center - wheel.transform.up * wheel.suspensionDistance * 0.5f);
    }
}
