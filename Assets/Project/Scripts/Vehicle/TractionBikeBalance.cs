using UnityEngine;

// Keeps the bike upright. A two-wheeler is an inverted pendulum: left alone it falls, and the
// further it falls the faster it falls. Unity's WheelCollider models tyre forces but nothing
// gyroscopic, so none of the self-stabilising effects a real bike gets from wheel spin and fork
// trail exist here — the upright force has to be computed and applied explicitly.
//
// This is a PD controller on lean angle, not a spring that pins the bike vertical. The difference
// matters: the target angle is the lean the current corner actually requires, so the bike leans
// into turns on its own and stands up again on exit, rather than cornering bolt upright.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(TractionBikeController))]
public class TractionBikeBalance : MonoBehaviour
{
    [Header("Response")]
    // Tuned as a second-order response rather than as raw kP/kD numbers. Two reasons: the pair that
    // matters is "how fast does it converge" and "does it overshoot", which raw gains hide; and the
    // correct magnitude of a raw gain depends on the ForceMode and the units the error is measured
    // in. Deriving the gains from these two removes both traps.
    //
    //   angular acceleration = w^2 * error - 2*z*w * rate      (error and rate in radians)
    //
    // Getting this wrong is not subtle. The first version of this file used raw gains of 45 and 12
    // against an error in DEGREES fed to ForceMode.Acceleration, which asked for 45 rad/s^2 of
    // angular acceleration per degree of lean error — roughly seventy times too much. The bike
    // snapped past vertical, oscillated harder each time, and threw itself flat.
    [SerializeField] private float responseFrequency = 7f;
    // Above 1 the response cannot overshoot, which for a balance assist is worth more than the
    // slightly slower recovery it costs.
    [SerializeField] private float dampingRatio = 1.1f;
    // Ceiling on what the assist may ask for. For scale, gravity topples a bike leaned 30 degrees
    // at well under 10 rad/s^2, so this leaves plenty of authority without letting a large error
    // produce a correction that looks like the bike was slapped.
    [SerializeField] private float maxAngularAcceleration = 40f;

    // Deliberately no integral term. Integral exists to erase steady-state error, but here a
    // constant lean offset is a legitimate state (a long constant-radius corner), so an integral
    // would slowly fight the very lean the corner needs and then overshoot when the bike stands up.
    // This is the classic windup case, and the fix is to not have the term.

    [Header("Limits")]
    // Past this the bike has genuinely fallen and the assist stops, because a save from here would
    // be the controller teleporting the bike upright rather than anything physical. Kept well above
    // maxCorneringLean so a hard corner never trips it.
    [SerializeField] private float giveUpLean = 70f;
    // Below this speed the bike can't be balanced by steering the way a real rider does, so the
    // assist takes over fully. This is the "rider puts a foot down" region.
    [SerializeField] private float lowSpeedThreshold = 2f;

    // 추가 생성(17일차): 공중 자세 보조. 아래 FixedUpdate의 "공중에서는 손을 뗀다" 주석이 말한 "별도 기능"이 이것이다.
    //
    // 왜 필요한가: 완주 테스트 상세 기록을 보면 테이블탑에서만 이륙 순간 롤 속도가 초당 16~23°였다(두 번째 크레스트는 0~4°).
    // 공중에서는 밸런스가 손을 떼니 그 속도가 그대로 남아 1.1초 동안 계속 기울었고, 5.8 km 코스에서는 린 21~27°,
    // 능선 코스 첫 테이블탑(60 m)에서는 40~45°로 누운 채 착지했다. 어느 랩이 넘어지느냐는 착지 순서(뒷바퀴가 먼저 닿아
    // 요가 튀었나)에 달린 운이었고, 원인은 모든 랩에 똑같이 있었다.
    // 실제 바이크는 공중에서 바퀴의 자이로(회전하는 바퀴의 각운동량)와 라이더의 몸·핸들 입력이 롤을 붙잡는다.
    // WheelCollider에는 둘 다 없다(파일 머리 주석). 그래서 같은 PD 꼴로, 목표만 "수평(린 0)"으로 둔 보조를 공중에만 건다.
    //
    // 자이로 토크(−ω×H)를 직접 계산해 넣는 방법도 따져 봤지만 고르지 않았다. 세기가 관성 텐서에 달려 있는데, 이 바이크의
    // 관성은 박스 콜라이더 하나에서 자동 계산돼 롤 관성이 실제 바이크+라이더의 몇 분의 일이고, 롤을 없애지 않고 요로
    // 옮겨 놓아서 착지 때 차체가 틀어진다(12일차의 착지 스핀이 그것이었다).
    [Header("Air")]
    // 지상(7 rad/s)보다 느리게 둔다. 공중에서 차체가 탁 서면 보조가 손으로 세운 것처럼 보인다 — 1초 체공 안에 수평으로
    // 가라앉는 정도면 충분하다. 이륙 롤 초당 20°면 최대 3° 더 기울었다가 착지 때 0.4° 아래로 돌아온다(임계 감쇠 계산).
    [SerializeField] private float airResponseFrequency = 4f;
    // 1이면 넘치지 않고 가장 빨리 돌아온다. 공중에서 좌우로 흔들리며 착지하면 착지 린이 운에 달리므로 넘침이 없어야 한다.
    [SerializeField] private float airDampingRatio = 1f;
    // 공중 보조가 낼 수 있는 롤 각가속도 상한(rad/s²). 이륙 롤 초당 45°(능선 코스 60 m 테이블탑의 최악)를 0.2초 안에
    // 멈추는 데 4 rad/s²면 되므로, 지상 상한(40)보다 한참 낮춰 "보조가 때린 것처럼" 보이지 않게 한다.
    [SerializeField] private float maxAirAngularAcceleration = 10f;
    // 추가 생성(17일차, 두 번째 수정): 공중 피치 보조의 목표 상한(도). 롤만 잡은 첫 수정 뒤 완주 테스트에서, 첫 테이블탑을 넘는
    // 순간 앞이 초당 77°씩 숙어 들어 −70~−80°로 고꾸라지며 착지했다(6랩 중 5랩, 4랩 넘어짐). 램프(12°) 끝에서 앞바퀴가 먼저
    // 떠나고 뒷바퀴는 아직 램프에 밀려 올라가는 동안 생긴 회전이 공중에서 그대로 남은 것이다. 브레이크를 안 잡은 랩에서도
    // 똑같이 나서 자동 주행의 속도 조절 탓만은 아니었다. 실제로는 라이더가 공중에서 스로틀·브레이크와 몸으로 앞을 맞춘다.
    // 피치 목표는 "지금 날아가는 방향"(속도 벡터의 기울기)이다 — 앞이 포물선을 따라 내려가 착지 경사와 비슷하게 닿는다.
    // 상한은 거의 수직으로 떨어질 때 목표가 따라 수직이 되지 않게 막는다(착지 경사는 5~12°라 20°면 충분하다).
    [SerializeField] private float maxAirPitchTarget = 20f;

    // 추가 생성(19일차): 노면 기준 자세(뱅크·벽 타기).
    //
    // 지금까지는 "위쪽 = 월드 위"였다. 평지에서는 맞지만 기울어진 면에서는 틀린다. 수직 벽을 도는 바이크는 핸들을 곧게 두고도 누워 있어야
    // 하는데, 조향 0이면 목표 린 0이라 밸런스가 바이크를 세우려다 벽에서 떼어 낸다. 린 70°를 넘으면 넘어진 것으로 보는 것도 같은 문제다.
    //
    // 정상 선회의 자세는 "겉보기 중력"(실제 가속도 − 중력)의 방향이다. 노면 법선에서 잰 린 β는
    //   tan β = (a_옆 − g_옆) / (g_법선 + a_법선)
    //     a_옆   : 조향이 만드는 노면 안의 옆 가속도(v²·tan(조향)/휠베이스)
    //     g_옆   : 중력의 노면 안 옆 성분
    //     g_법선 : 중력이 노면을 누르는 성분
    //     a_법선 : 오목한 면을 따라 돌 때 생기는 법선 방향 가속도(v²·노면 곡률)
    // 이고 월드 기준 린은 뱅크각 + β다. 평지(뱅크 0, 곡률 0)에서는 tan β = v²/(g·r)로 예전 식과 같다. 반경 r인 수직 벽에서는
    // β = −atan(g·r/v²), 월드 기준 atan(v²/(g·r))로 실제 벽 타기와 같다.
    //
    // 옆으로 기운 정도가 bankStart보다 작으면 예전 코드를 그대로 탄다(SurfaceWeight = 0). 트랙은 폭 방향으로 평평하므로 지금까지의
    // 주행과 측정값이 바뀌지 않게 하려는 것이다.
    [Header("Surface frame")]
    [Tooltip("노면이 옆으로 이 각도(도)보다 덜 기울었으면 예전처럼 월드 위쪽을 기준으로 한다.")]
    [SerializeField] private float bankStart = 8f;
    [Tooltip("이 각도(도)부터 완전히 노면 기준으로 한다. 사이는 부드럽게 섞는다.")]
    [SerializeField] private float bankFull = 16f;
    [Tooltip("노면 법선을 부드럽게 따라가는 시간(초). 면이 꺾인 메시에서 법선이 계단처럼 바뀌는 것을 눌러 준다.")]
    [SerializeField] private float surfaceFilterTime = 0.08f;
    [Tooltip("오목한 면의 법선 가속도를 부드럽게 따라가는 시간(초). 서스펜션이 출렁이는 피치를 곡률로 읽지 않게 한다.")]
    [SerializeField] private float curvatureFilterTime = 0.15f;
    [Tooltip("바퀴가 뜬 뒤 이 시간(초) 동안은 마지막 노면 기준을 유지한다. 벽에서 잠깐 튄 것을 넘어짐으로 보지 않게 한다.")]
    [SerializeField] private float surfaceHoldTime = 0.25f;
    [Tooltip("유지 시간이 지난 뒤 월드 기준으로 돌아가는 빠르기(1/초).")]
    [SerializeField] private float surfaceReleaseRate = 4f;

    private Vector3 surfaceNormal = Vector3.up;
    private float normalCurveAcceleration;
    private float lastSurfaceTime = float.NegativeInfinity;

    // 노면 기준을 얼마나 쓰는지(0 = 예전 그대로, 1 = 완전히 노면 기준). 선회(TractionBikeCornering)와 조향 한계(컨트롤러)도 같은 값을 읽는다.
    public float SurfaceWeight { get; private set; }
    // 뱅크각(도, 왼쪽으로 기운 법선이 +). 린과 같은 부호라 (린 − 뱅크각)이 노면에서 잰 린이다.
    public float BankAngle { get; private set; }
    // 선회 토크의 축. 평지에서는 월드 위.
    public Vector3 SurfaceUp { get; private set; } = Vector3.up;
    // 노면을 누르는 겉보기 가속도(g_법선 + a_법선, m/s²). 평지에서는 g.
    public float NormalAcceleration { get; private set; } = 9.81f;
    // 중력의 노면 안 옆 성분(m/s², 왼쪽 +). 평지에서는 0.
    public float SideGravity { get; private set; }
    // 노면에서 잰 린(도). 평지에서는 LeanAngle과 같다.
    public float SurfaceLean => Mathf.DeltaAngle(BankAngle, LeanAngle);

    private Rigidbody body;
    private TractionBikeController controller;

    // Exposed for the debug overlay: seeing target vs actual lean side by side is what makes the
    // controller's behaviour legible while tuning.
    public float LeanAngle { get; private set; }
    public float TargetLeanAngle { get; private set; }
    public float AppliedAcceleration { get; private set; }
    public bool HasGivenUp { get; private set; }
    // 추가 생성(17일차): 이번 물리 스텝에 공중 자세 보조가 걸렸는지. 상세 기록과 디버그 표시가 지상 보정과 구분해 읽는다.
    public bool AirAssistActive { get; private set; }
    // 추가 생성(17일차, 두 번째): 공중 피치 보조가 건 각가속도(rad/s², + = 앞을 드는 쪽). 지상에서는 0.
    public float AppliedPitchAcceleration { get; private set; }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        controller = GetComponent<TractionBikeController>();
    }

    private void FixedUpdate()
    {
        UpdateSurfaceFrame(); // 추가 생성(19일차)
        LeanAngle = MeasureLeanAngle();
        TargetLeanAngle = ComputeTargetLean();
        // 수정(19일차): 벽에서는 90° 가까이 누워 있는 게 정상이므로 노면에서 잰 린으로 판단한다. 평지에서는 예전과 같다.
        HasGivenUp = Mathf.Abs(SurfaceWeight > 0f ? SurfaceLean : LeanAngle) > giveUpLean;

        // With both wheels off the ground there is nothing to react against, and a correction
        // applied in mid-air just spins the whole bike about its own axis — it reads as the bike
        // flailing rather than balancing. Attitude control in the air is a separate feature with
        // its own rules, not something this controller should do by accident.
        //
        // 수정(17일차): 그 "별도 기능"을 ApplyAirAttitude로 붙였다. 넘어진 뒤(HasGivenUp)는 예전처럼 아무것도 하지 않고,
        // 공중이면 코너 린 대신 수평을 목표로 하는 약한 보조로 넘긴다. 목표 린도 0으로 바꿔 둬야 상세 기록·디버그 표시가
        // 실제로 쓰는 목표를 보여 준다(공중에서도 자동 주행은 조향을 꺾고 있어서, 그대로 두면 엉뚱한 목표가 찍힌다).
        AirAssistActive = false;
        AppliedPitchAcceleration = 0f; // 추가 생성(17일차, 두 번째): 공중이 아닐 때는 0으로 남긴다.
        if (HasGivenUp)
        {
            AppliedAcceleration = 0f;
            return;
        }

        // Roll rate about the bike's own forward axis. Rigidbody.angularVelocity is already in
        // radians per second, so this needs no conversion — mixing degrees for the error and
        // radians for the rate here is the other easy way to get the damping term wrong.
        // 수정(17일차): 공중 보조도 같은 롤 속도를 쓰므로 공중 분기보다 앞으로 올렸다.
        float rollRate = Vector3.Dot(body.angularVelocity, transform.forward);

        if (!controller.IsGrounded)
        {
            TargetLeanAngle = BankAngle; // 수정(19일차): 평지에서는 0. 벽에서 잠깐 튀었을 때 월드 위로 세우지 않는다.
            ApplyAirAttitude(rollRate);
            return;
        }

        float errorRad = (TargetLeanAngle - LeanAngle) * Mathf.Deg2Rad;

        float accel = responseFrequency * responseFrequency * errorRad
                      - 2f * dampingRatio * responseFrequency * rollRate;
        accel = Mathf.Clamp(accel, -maxAngularAcceleration, maxAngularAcceleration);

        AppliedAcceleration = accel;
        // ForceMode.Acceleration ignores the Rigidbody's inertia tensor, which is what lets the two
        // response numbers above stay meaningful if the bike's mass is retuned later.
        body.AddTorque(transform.forward * accel, ForceMode.Acceleration);
    }

    // 추가 생성(17일차): 공중 자세 보조. 두 바퀴가 다 떠 있는 동안 롤만 수평(린 0)으로 되돌리고, 이륙 때 들고 온 롤 속도를 죽인다.
    // 지상 보정과 같은 2차 응답 꼴(각가속도 = ω²·오차 − 2ζω·롤 속도)이라 두 숫자의 뜻도 같다 — 다만 목표가 코너 린이 아니라
    // 수평이고, 더 느리고 약하다(필드 주석). 요는 건드리지 않는다 — 요까지 잡으면 공중에서 방향을 손으로 돌려 놓는 것처럼 보인다.
    // ForceMode.Acceleration을 쓰는 이유는 지상 보정과 같다 — 관성 텐서(박스 콜라이더에서 자동 계산)와 무관하게 숫자가 그대로 먹는다.
    // 수정(17일차, 두 번째): 피치도 같은 꼴로 잡는다. 처음에는 "앞바퀴 착지 스핀은 캐스터 보정이 막는다"며 피치를 뺐는데,
    // 막는 것은 요 스핀이지 −80°로 고꾸라지는 것이 아니었다(maxAirPitchTarget 주석).
    private void ApplyAirAttitude(float rollRate)
    {
        float errorRad = (BankAngle - LeanAngle) * Mathf.Deg2Rad; // 수정(19일차): 평지에서는 뱅크각 0이라 예전 식(−린)과 같다.
        float accel = airResponseFrequency * airResponseFrequency * errorRad
                      - 2f * airDampingRatio * airResponseFrequency * rollRate;
        accel = Mathf.Clamp(accel, -maxAirAngularAcceleration, maxAirAngularAcceleration);

        AppliedAcceleration = accel;
        AirAssistActive = true;
        body.AddTorque(transform.forward * accel, ForceMode.Acceleration);

        // 추가 생성(17일차, 두 번째): 피치. 부호를 "+ = 앞이 들림"으로 맞춘다. 유니티는 오른쪽 축(transform.right)을 양의 방향으로
        // 돌리면 앞이 내려가서(Euler x = +90이면 아래를 본다), 피치 속도와 토크 방향 둘 다 오른쪽 축의 반대로 잡는다.
        Vector3 velocity = body.linearVelocity;
        float horizontalSpeed = new Vector2(velocity.x, velocity.z).magnitude;
        float pathAngle = Mathf.Atan2(velocity.y, Mathf.Max(0.1f, horizontalSpeed)) * Mathf.Rad2Deg;
        float targetPitch = Mathf.Clamp(pathAngle, -maxAirPitchTarget, maxAirPitchTarget);
        // 거의 서 있거나 뒤로 날아가면(벽에 튕긴 직후 등) 속도의 기울기가 앞뒤 자세와 상관이 없으므로 수평을 목표로 한다.
        if (Vector3.Dot(velocity, transform.forward) < 2f) targetPitch = 0f;
        float pitch = Mathf.Asin(Mathf.Clamp(transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        float pitchRate = -Vector3.Dot(body.angularVelocity, transform.right);

        float pitchAccel = airResponseFrequency * airResponseFrequency * (targetPitch - pitch) * Mathf.Deg2Rad
                           - 2f * airDampingRatio * airResponseFrequency * pitchRate;
        pitchAccel = Mathf.Clamp(pitchAccel, -maxAirAngularAcceleration, maxAirAngularAcceleration);
        AppliedPitchAcceleration = pitchAccel;
        body.AddTorque(-transform.right * pitchAccel, ForceMode.Acceleration);
    }

    // Signed roll of the bike about its own forward axis, measured against world up.
    //
    // Sign convention, worked out rather than assumed, because guessing it wrong is invisible until
    // the bike turns the wrong way. Vector3.SignedAngle(from, to, axis) takes its sign from
    // dot(axis, cross(from, to)). Leaning right by t puts the bike's up at (sin t, cos t, 0) with
    // forward (0,0,1); cross((0,1,0), (sin t, cos t, 0)) = (0, 0, -sin t), and dotting that with
    // forward gives -sin t.
    //
    //   POSITIVE lean = leaning LEFT.
    //
    // The PD loop below is self-consistent with this either way, since the torque is applied about
    // the same forward axis the roll rate is measured along. What is not automatic is the sign of
    // the cornering target, which has to be matched to it by hand — see ComputeTargetLean.
    private float MeasureLeanAngle()
    {
        Vector3 forward = transform.forward;
        // World up projected into the bike's roll plane. Using world up directly would fold the
        // bike's pitch (nose up over a crest) into the lean reading.
        Vector3 upInRollPlane = Vector3.ProjectOnPlane(Vector3.up, forward).normalized;
        if (upInRollPlane.sqrMagnitude < 0.001f)
        {
            return 0f;
        }
        return Vector3.SignedAngle(upInRollPlane, transform.up, forward);
    }

    // 추가 생성(19일차): 바퀴가 닿은 면의 기준을 갱신한다(Surface frame 머리 주석).
    private void UpdateSurfaceFrame()
    {
        float dt = Time.fixedDeltaTime;
        Vector3 forward = transform.forward;

        Vector3 normalSum = Vector3.zero;
        if (controller.FrontWheel != null && controller.FrontWheel.GetGroundHit(out WheelHit frontHit)) normalSum += frontHit.normal;
        if (controller.RearWheel != null && controller.RearWheel.GetGroundHit(out WheelHit rearHit)) normalSum += rearHit.normal;

        bool touching = normalSum.sqrMagnitude > 0.01f;
        if (touching)
        {
            // 방금까지 떠 있었으면 옛 법선에서 따라오게 하지 않고 새 면을 바로 받아들인다.
            bool stale = Time.fixedTime - lastSurfaceTime > surfaceHoldTime;
            float blend = stale ? 1f : 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, surfaceFilterTime));
            surfaceNormal = Vector3.Slerp(surfaceNormal, normalSum.normalized, blend).normalized;
            if (stale) normalCurveAcceleration = 0f;
            lastSurfaceTime = Time.fixedTime;
        }
        else if (Time.fixedTime - lastSurfaceTime > surfaceHoldTime)
        {
            surfaceNormal = Vector3.Slerp(surfaceNormal, Vector3.up, 1f - Mathf.Exp(-dt * surfaceReleaseRate)).normalized;
        }

        // 뱅크각: 법선이 롤 평면에서 월드 위쪽으로부터 얼마나 기울었나. 오르막·내리막(앞뒤로 기운 면)은 투영에서 빠진다.
        Vector3 up = Vector3.ProjectOnPlane(Vector3.up, forward);
        Vector3 normalInRoll = Vector3.ProjectOnPlane(surfaceNormal, forward);
        float bank = 0f;
        // 거의 수직으로 서서 올라가는 자세에서는 롤 평면에 위쪽이 남지 않아 각도가 뜻을 잃는다.
        if (up.sqrMagnitude > 0.04f && normalInRoll.sqrMagnitude > 0.04f) bank = Vector3.SignedAngle(up, normalInRoll, forward);

        SurfaceWeight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(bankStart, bankFull, Mathf.Abs(bank)));
        BankAngle = bank * SurfaceWeight;

        float g = Physics.gravity.magnitude;
        if (SurfaceWeight <= 0f)
        {
            SurfaceUp = Vector3.up;
            NormalAcceleration = g;
            SideGravity = 0f;
            normalCurveAcceleration = 0f;
            return;
        }

        SurfaceUp = Vector3.Slerp(Vector3.up, surfaceNormal, SurfaceWeight).normalized;
        Vector3 right = Vector3.Cross(surfaceNormal, Vector3.ProjectOnPlane(forward, surfaceNormal).normalized);

        // 오목한 면을 따라 돌면 앞이 들리는 쪽(법선 쪽)으로 계속 돈다. 그 속도 × 전진 속도 = 법선 방향 가속도(v²/곡률반경).
        // 노면 법선을 미분하면 메시의 면이 꺾일 때마다 튀므로 차체가 실제로 도는 속도로 잰다. 볼록한 쪽은 쓰지 않는다.
        float noseUpRate = -Vector3.Dot(body.angularVelocity, right);
        float curve = touching ? Mathf.Max(0f, noseUpRate * Mathf.Max(0f, controller.ForwardSpeed)) : normalCurveAcceleration;
        normalCurveAcceleration = Mathf.Lerp(normalCurveAcceleration, curve, 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, curvatureFilterTime)));

        float gravityNormal = -Vector3.Dot(Physics.gravity, surfaceNormal);
        // 분모가 0 근처면(느린 속도로 수직 벽) 각도가 폭주한다. 0.15 g 아래로는 내리지 않는다 — 어차피 그 하중이면 타이어가 못 버틴다.
        NormalAcceleration = Mathf.Max(0.15f * g, Mathf.Lerp(g, gravityNormal + normalCurveAcceleration, SurfaceWeight));
        SideGravity = -Vector3.Dot(Physics.gravity, right) * SurfaceWeight; // 왼쪽 +
    }

    // The lean a steady corner requires, from the balance of gravity and centripetal acceleration:
    //   tan(lean) = v^2 / (g * r),  with turn radius r = wheelbase / tan(steerAngle)
    // This is why a bike leans at all — it is the angle at which the combined force through the
    // tyres points along the bike's own up axis, so nothing tips it either way.
    private float ComputeTargetLean()
    {
        float speed = Mathf.Abs(controller.ForwardSpeed);
        float steer = controller.CurrentSteerAngle;

        // 추가 생성(19일차): 옆으로 기운 면에서는 노면 기준 식을 쓴다(Surface frame 머리 주석). 걷는 속도에서는 예전처럼 똑바로 세운다.
        if (SurfaceWeight > 0f && speed >= lowSpeedThreshold)
        {
            // 조향 +가 오른쪽이라 왼쪽을 +로 잡는 옆 가속도는 부호가 반대다.
            float side = -speed * speed * Mathf.Tan(steer * Mathf.Deg2Rad) / Mathf.Max(0.1f, controller.Wheelbase);
            float beta = Mathf.Atan2(side - SideGravity, NormalAcceleration) * Mathf.Rad2Deg;
            // 린 한계는 타이어가 버티는 각도(tan = μ)이므로 노면에서 잰 린에 건다.
            return BankAngle + Mathf.Clamp(beta, -controller.MaxCorneringLean, controller.MaxCorneringLean);
        }

        if (speed < lowSpeedThreshold || Mathf.Abs(steer) < 0.1f)
        {
            // Too slow, or going straight: the only stable attitude is vertical.
            return 0f;
        }

        float radius = controller.Wheelbase / Mathf.Tan(Mathf.Abs(steer) * Mathf.Deg2Rad);
        float lean = Mathf.Atan(speed * speed / (Physics.gravity.magnitude * radius)) * Mathf.Rad2Deg;
        // The controller already limits steering so this clamp is not reached in normal riding —
        // it is here for the transient right after a speed change, before the steering angle has
        // lerped down to the new limit.
        //
        // Negated against the steering sign: a positive steerAngle turns right, turning right needs
        // leaning right, and leaning right is NEGATIVE in this file's convention. Without the minus
        // the bike leans away from every corner. At speed the steering angle is only a degree or
        // two, so the lean is what actually turns the bike — which makes a flipped sign here read
        // as the steering itself being reversed: press right, go left.
        return Mathf.Clamp(lean, 0f, controller.MaxCorneringLean) * -Mathf.Sign(steer);
    }
}
