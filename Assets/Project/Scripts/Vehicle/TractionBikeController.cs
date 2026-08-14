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

    [Header("Chassis")]
    // Measured from the midpoint of the two axles rather than from the Rigidbody's automatic centre
    // of mass. The automatic value is the average of the colliders, which for a bike sits far too
    // high and makes the chassis pitch and roll like a broom balanced on end. Deriving it from the
    // axles also makes it independent of when colliders happen to register during startup.
    [SerializeField] private Vector3 centerOfMassOffset = new Vector3(0f, -0.1f, 0f);

    private Rigidbody body;
    private float steerInput;
    private float currentSteerAngle;

    // Whether this bike is the thing the player is currently driving. Off by default: a parked bike
    // that still reads the keyboard would be steered and throttled while the player is walking
    // around on foot, because both controllers poll Keyboard.current directly. Exactly one thing
    // owns the input at a time, and TractionRideController is what decides which.
    public bool InputEnabled { get; set; }

    public Transform SeatAnchor => seatAnchor != null ? seatAnchor : transform;
    // Owned here rather than duplicated in TractionBikeBalance. The steering limit and the balance
    // target are two consequences of the same number, and letting each keep its own copy is how
    // they end up disagreeing — the steering allows a corner the balance refuses to lean into.
    public float MaxCorneringLean => maxCorneringLean;
    // Surfaced for the debug overlay. Both of these decide how far the bike is asked to lean, so
    // when a small steering input demands a huge lean, these are the two numbers to read first.
    public float SteerLimit => SteerLimitAtCurrentSpeed();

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

    // The largest steering angle whose required lean still fits inside maxCorneringLean, from
    // tan(lean) = v^2 * tan(steer) / (g * wheelbase) solved for steer.
    private float SteerLimitAtCurrentSpeed()
    {
        float speed = Mathf.Abs(ForwardSpeed);
        // Below walking pace the formula divides by almost nothing and the limit is meaningless;
        // manoeuvring in a car park is not lean-limited anyway.
        if (speed < 1f) return maxSteerAngle;

        float tanSteer = Physics.gravity.magnitude * Wheelbase
                         * Mathf.Tan(maxCorneringLean * Mathf.Deg2Rad) / (speed * speed);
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
