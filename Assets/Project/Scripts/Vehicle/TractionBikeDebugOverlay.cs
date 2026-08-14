using UnityEngine;
using UnityEngine.InputSystem;

// Physics state readout. This bike's mesh is one merged object with no separate wheel transforms,
// so none of the usual visual tells — wheels spinning, suspension compressing, the tyre scrubbing
// under slip — can be shown on the model itself. The numbers are shown instead.
//
// That turns out to be the more useful view while tuning anyway: slip ratio and suspension travel
// are what the gains are actually being tuned against, and reading them off a moving wheel is
// guesswork.
[RequireComponent(typeof(TractionBikeController))]
public class TractionBikeDebugOverlay : MonoBehaviour
{
    [SerializeField] private WheelCollider frontWheel;
    [SerializeField] private WheelCollider rearWheel;
    [SerializeField] private bool visible = true;

    private TractionBikeController controller;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private GUIStyle style;

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();
        balance = GetComponent<TractionBikeBalance>();
        body = GetComponent<Rigidbody>();
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null && kb.f3Key.wasPressedThisFrame)
        {
            visible = !visible;
        }
    }

    private void OnGUI()
    {
        if (!visible) return;

        style ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            normal = { textColor = Color.white },
            richText = true,
        };

        GUILayout.BeginArea(new Rect(12f, 12f, 340f, 320f), GUI.skin.box);
        GUILayout.Label("<b>Bike physics</b>  <size=11>(F3 to hide)</size>", style);

        float speed = controller.ForwardSpeed;
        GUILayout.Label($"speed      {speed,6:F1} m/s  ({speed * 3.6f,5:F0} km/h)", style);
        GUILayout.Label($"steer      {controller.CurrentSteerAngle,6:F2} deg  (limit {controller.SteerLimit,4:F2})", style);
        GUILayout.Label($"wheelbase  {controller.Wheelbase,6:F2} m", style);

        if (balance != null)
        {
            GUILayout.Label($"lean       {balance.LeanAngle,6:F1} deg  -> target {balance.TargetLeanAngle,5:F1}", style);
            string correction = balance.HasGivenUp
                ? "<color=#ff6666>fallen (R to reset)</color>"
                : $"{balance.AppliedAcceleration,6:F1} rad/s2";
            GUILayout.Label($"assist     {correction}", style);
        }

        GUILayout.Space(6f);
        DrawWheel("front", frontWheel);
        DrawWheel("rear ", rearWheel);
        GUILayout.EndArea();
    }

    private void DrawWheel(string label, WheelCollider wheel)
    {
        if (wheel == null) return;

        if (!wheel.GetGroundHit(out WheelHit hit))
        {
            GUILayout.Label($"{label}  <color=#ff6666>airborne</color>", style);
            return;
        }

        // Suspension travel as a fraction: 1 fully extended, 0 fully compressed. Derived from where
        // the contact point sits relative to the wheel's own origin, because WheelCollider exposes
        // no direct compression value.
        float travel = (-wheel.transform.InverseTransformPoint(hit.point).y - wheel.radius)
                       / wheel.suspensionDistance;
        travel = Mathf.Clamp01(travel);

        GUILayout.Label($"{label}  load {hit.force,7:F0} N   travel {travel,4:P0}", style);
        GUILayout.Label($"       slip fwd {hit.forwardSlip,6:F2}  side {hit.sidewaysSlip,6:F2}", style);
    }
}
