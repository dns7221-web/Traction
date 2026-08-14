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

    private Rigidbody body;
    private TractionBikeController controller;

    // Exposed for the debug overlay: seeing target vs actual lean side by side is what makes the
    // controller's behaviour legible while tuning.
    public float LeanAngle { get; private set; }
    public float TargetLeanAngle { get; private set; }
    public float AppliedAcceleration { get; private set; }
    public bool HasGivenUp { get; private set; }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        controller = GetComponent<TractionBikeController>();
    }

    private void FixedUpdate()
    {
        LeanAngle = MeasureLeanAngle();
        TargetLeanAngle = ComputeTargetLean();
        HasGivenUp = Mathf.Abs(LeanAngle) > giveUpLean;

        // With both wheels off the ground there is nothing to react against, and a correction
        // applied in mid-air just spins the whole bike about its own axis — it reads as the bike
        // flailing rather than balancing. Attitude control in the air is a separate feature with
        // its own rules, not something this controller should do by accident.
        if (HasGivenUp || !controller.IsGrounded)
        {
            AppliedAcceleration = 0f;
            return;
        }

        float errorRad = (TargetLeanAngle - LeanAngle) * Mathf.Deg2Rad;
        // Roll rate about the bike's own forward axis. Rigidbody.angularVelocity is already in
        // radians per second, so this needs no conversion — mixing degrees for the error and
        // radians for the rate here is the other easy way to get the damping term wrong.
        float rollRate = Vector3.Dot(body.angularVelocity, transform.forward);

        float accel = responseFrequency * responseFrequency * errorRad
                      - 2f * dampingRatio * responseFrequency * rollRate;
        accel = Mathf.Clamp(accel, -maxAngularAcceleration, maxAngularAcceleration);

        AppliedAcceleration = accel;
        // ForceMode.Acceleration ignores the Rigidbody's inertia tensor, which is what lets the two
        // response numbers above stay meaningful if the bike's mass is retuned later.
        body.AddTorque(transform.forward * accel, ForceMode.Acceleration);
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

    // The lean a steady corner requires, from the balance of gravity and centripetal acceleration:
    //   tan(lean) = v^2 / (g * r),  with turn radius r = wheelbase / tan(steerAngle)
    // This is why a bike leans at all — it is the angle at which the combined force through the
    // tyres points along the bike's own up axis, so nothing tips it either way.
    private float ComputeTargetLean()
    {
        float speed = Mathf.Abs(controller.ForwardSpeed);
        float steer = controller.CurrentSteerAngle;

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
