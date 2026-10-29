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
    private TractionSurfaceGrip surfaceGrip; // 추가 생성: 없으면 노면 줄을 그리지 않는다.
    private Rigidbody body;
    private GUIStyle style;

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();
        balance = GetComponent<TractionBikeBalance>();
        surfaceGrip = GetComponent<TractionSurfaceGrip>(); // 추가 생성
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

        // 추가 생성: 드리프트 게이지 줄이 늘어난 만큼 높이를 20px 더 준다 — 안 늘리면 아래 휠
        // 정보(load/slip)가 박스 밖으로 잘려 보인다.
        // 수정: 노면 줄 2개가 늘어난 만큼 높이를 40px 더 준다(340 → 380).
        GUILayout.BeginArea(new Rect(12f, 12f, 340f, 380f), GUI.skin.box);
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

        // 추가 생성: Q 드리프트 게이지. 숫자만 있으면 몇 %인지 즉시 안 읽혀서 막대도 같이 그린다.
        string driftState = controller.DriftAssistActive ? "<color=#66ff99>HELD</color>" : "     ";
        GUILayout.Label($"drift (Shift)  {driftState}  {DriftBar(controller.DriftCharge)} {controller.DriftCharge * 100f,4:F0}%", style);

        // 추가 생성: 바퀴별 노면과 그립, 그리고 그 그립이 허용하는 린 한계.
        // 영상에서 "자갈에 들어가서 미끄러졌다"를 숫자로 증명하는 줄이다. 그립이 떨어진 바퀴는
        // 주황색으로 칠해 한눈에 들어오게 한다.
        if (surfaceGrip != null)
        {
            GUILayout.Label($"surface    F {SurfaceText(surfaceGrip.FrontSurface, surfaceGrip.FrontGrip)}" +
                            $"   R {SurfaceText(surfaceGrip.RearSurface, surfaceGrip.RearGrip)}", style);
            GUILayout.Label($"lean max   {controller.MaxCorneringLean,6:F1} deg  (tan = μ {surfaceGrip.LimitingGrip:F2})", style);
        }

        GUILayout.Space(6f);
        DrawWheel("front", frontWheel);
        DrawWheel("rear ", rearWheel);
        GUILayout.EndArea();
    }

    // 텍스트만으로 그리는 막대. 채워진 칸 수가 곧 충전율이라 숫자를 안 읽어도 한눈에 들어온다.
    private static string DriftBar(float charge01)
    {
        const int Slots = 10;
        int filled = Mathf.RoundToInt(Mathf.Clamp01(charge01) * Slots);
        return "[" + new string('#', filled) + new string('-', Slots - filled) + "]";
    }

    // 추가 생성: "Gravel 45%" 형식. 그립이 아스팔트보다 10% 이상 낮으면 주황색.
    private static string SurfaceText(TractionSurfaceWeights surface, float grip)
    {
        string text = $"{surface.DominantName} {grip * 100f:F0}%";
        return grip < 0.9f ? $"<color=#ffaa44>{text}</color>" : text;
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
