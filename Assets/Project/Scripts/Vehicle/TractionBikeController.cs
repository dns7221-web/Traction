using System;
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

    [Header("Drift Assist (Left Shift)")]
    // 추가 생성: 명조(Wuthering Waves) 바이크의 드리프트-부스트를 참고한 라이더 기술.
    // 기본 상태는 지금 물리 그대로(가혹함)를 유지하고, 누르고 도는 동안에만 린 한계를 풀어준다.
    // R은 이미 "넘어진 바이크 세우기"에 쓰이고 있어서 겹치면 코너 중 R을 눌렀을 때 속도가
    // 통째로 0이 되는 사고가 나기 때문에 별도 키로 뺐다. 처음엔 Q로 넣었는데, A(왼쪽 조향)와
    // 같은 손 반대쪽 끝이라 왼쪽 코너에서 동시에 누르기 불편했다 — Shift는 A/D를 짚은 손 그대로
    // 새끼손가락이 얹혀 있는 자리라 왼쪽 코너링 중에도 자세가 안 바뀐다.
    [SerializeField] private float driftLeanBonus = 16f;
    // 게이지는 실제로 돌고 있을 때만 찬다 — 제자리에서 Q만 누르고 있어도 부스트가 쌓이면
    // "기술"이 아니라 그냥 버튼이 되어버린다.
    [SerializeField] private float driftChargeRate = 0.6f;
    [SerializeField] private float driftMinSpeedToCharge = 3f;
    // 이만큼도 못 채웠으면 뗐을 때 아무 일도 없다 — 실수로 톡 건드린 것까지 부스트로 치면
    // 게이지가 있다는 게 무의미해진다.
    [SerializeField] private float driftMinChargeToBoost = 0.15f;
    // 완충 상태에서 뗐을 때 더해지는 순간 속도(m/s). ForceMode.VelocityChange라 질량과 무관하다.
    [SerializeField] private float driftBoostImpulse = 14f;

    [Header("Chassis")]
    // Measured from the midpoint of the two axles rather than from the Rigidbody's automatic centre
    // of mass. The automatic value is the average of the colliders, which for a bike sits far too
    // high and makes the chassis pitch and roll like a broom balanced on end. Deriving it from the
    // axles also makes it independent of when colliders happen to register during startup.
    [SerializeField] private Vector3 centerOfMassOffset = new Vector3(0f, -0.1f, 0f);

    private Rigidbody body;
    private float steerInput;
    private float currentSteerAngle;
    private float currentThrottle;
    private bool driftHeld;
    private float driftCharge;

    // 추가 생성: 엔진 사운드가 부스트가 "터진 순간"을 읽어야 하는데, 매 프레임 DriftCharge를
    // 폴링하면 이 컴포넌트의 Update와 오디오 스크립트의 Update 중 어느 쪽이 먼저 도는지에 따라
    // 값이 이미 0으로 리셋된 뒤일 수도 있다(Unity는 스크립트 간 Update 순서를 보장하지 않는다).
    // 이벤트로 그 순간 자체를 넘기면 순서 경쟁이 애초에 없다.
    public event Action<float> OnDriftBoostFired;

    // Whether this bike is the thing the player is currently driving. Off by default: a parked bike
    // that still reads the keyboard would be steered and throttled while the player is walking
    // around on foot, because both controllers poll Keyboard.current directly. Exactly one thing
    // owns the input at a time, and TractionRideController is what decides which.
    public bool InputEnabled { get; set; }

    public Transform SeatAnchor => seatAnchor != null ? seatAnchor : transform;
    // Owned here rather than duplicated in TractionBikeBalance. The steering limit and the balance
    // target are two consequences of the same number, and letting each keep its own copy is how
    // they end up disagreeing — the steering allows a corner the balance refuses to lean into.
    //
    // 추가 생성: Shift를 누르고 있는 동안 driftLeanBonus를 더한다. 여기 한 곳에서만 더하면 조향
    // 한계(SteerLimitAtCurrentSpeed)와 밸런스의 목표 린(TractionBikeBalance.ComputeTargetLean)
    // 양쪽에 자동으로 같이 반영된다 — 어느 한쪽만 완화하면 "조향은 도는데 몸은 안 눕는다" 또는
    // 그 반대의 불일치가 난다.
    public float MaxCorneringLean => maxCorneringLean + (driftHeld ? driftLeanBonus : 0f);
    // Surfaced for the debug overlay. Both of these decide how far the bike is asked to lean, so
    // when a small steering input demands a huge lean, these are the two numbers to read first.
    public float SteerLimit => SteerLimitAtCurrentSpeed();
    // 추가 생성: F3 오버레이가 게이지를 그리기 위해 읽는다.
    public float DriftCharge => driftCharge;
    public bool DriftAssistActive => driftHeld;

    // Read by TractionBikeBalance to work out how far the bike should be leaning for the corner it
    // is currently taking, and by the debug overlay.
    public float CurrentSteerAngle => currentSteerAngle;
    // 추가 생성: 엔진 사운드가 회전음/공회전 블렌드를 결정하는 데 쓴다. FixedUpdate에서 읽던
    // 키보드 값을 여기 한 곳에만 저장해두는 이유는 다른 필드들과 같다 — 오디오 스크립트가
    // Keyboard.current를 따로 또 읽으면 두 스크립트가 각자 입력을 해석하다 어긋난다.
    public float Throttle => currentThrottle;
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
        if (frontWheel != null && rearWheel != null)
        {
            Vector3 axleMidpoint = (frontWheel.transform.localPosition + rearWheel.transform.localPosition) * 0.5f;
            body.centerOfMass = axleMidpoint + centerOfMassOffset;
        }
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
        Keyboard kb = Keyboard.current;
        if (kb == null || !InputEnabled)
        {
            steerInput = 0f;
            return;
        }

        steerInput = 0f;
        if (kb.aKey.isPressed) steerInput -= 1f;
        if (kb.dKey.isPressed) steerInput += 1f;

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
        if (driftCharge >= driftMinChargeToBoost)
        {
            // VelocityChange는 질량과 무관하게 정확히 이 값만큼 속도를 더한다 — Force와 달리
            // 매 프레임 걸리는 게 아니라 한 번만 적용되므로 FixedUpdate가 아니어도 안전하다.
            body.AddForce(transform.forward * driftBoostImpulse * driftCharge, ForceMode.VelocityChange);
            OnDriftBoostFired?.Invoke(driftCharge);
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
        if (kb != null && InputEnabled)
        {
            if (kb.wKey.isPressed) throttle += 1f;
            if (kb.sKey.isPressed) throttle -= 1f;
            if (kb.spaceKey.isPressed) brake = 1f;
        }

        currentThrottle = throttle;
        ApplySteering();
        ApplyDrive(throttle, brake);
    }

    private void ApplySteering()
    {
        // Lerp rather than snap: an instant steering angle change at speed spikes the front tyre's
        // slip angle for one physics step, which reads as the bike suddenly snapping sideways.
        float targetAngle = steerInput * SteerLimitAtCurrentSpeed();
        currentSteerAngle = Mathf.Lerp(currentSteerAngle, targetAngle, steerSmoothing * Time.fixedDeltaTime);
        frontWheel.steerAngle = currentSteerAngle;
    }

    // The largest steering angle whose required lean still fits inside MaxCorneringLean, from
    // tan(lean) = v^2 * tan(steer) / (g * wheelbase) solved for steer.
    //
    // 추가 생성: 필드(maxCorneringLean)가 아니라 프로퍼티(MaxCorneringLean)를 읽는다. 필드를 직접
    // 읽으면 Q 드리프트 보너스가 밸런스의 목표 린에는 반영되면서 여기 조향 한계에는 안 걸려서,
    // "몸은 더 눕는데 핸들은 그만큼 안 꺾이는" 불일치가 난다.
    private float SteerLimitAtCurrentSpeed()
    {
        float speed = Mathf.Abs(ForwardSpeed);
        // Below walking pace the formula divides by almost nothing and the limit is meaningless;
        // manoeuvring in a car park is not lean-limited anyway.
        if (speed < 1f) return maxSteerAngle;

        float tanSteer = Physics.gravity.magnitude * Wheelbase
                         * Mathf.Tan(MaxCorneringLean * Mathf.Deg2Rad) / (speed * speed);
        return Mathf.Min(maxSteerAngle, Mathf.Atan(tanSteer) * Mathf.Rad2Deg);
    }

    private void ApplyDrive(float throttle, float brake)
    {
        float speed = ForwardSpeed;
        bool overSpeed = Mathf.Abs(speed) >= maxSpeed;
        rearWheel.motorTorque = overSpeed ? 0f : throttle * motorTorque;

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
            rearWheel.brakeTorque = engineBrakeTorque;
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
        // Tools > Traction > Flip Bike Forward.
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
