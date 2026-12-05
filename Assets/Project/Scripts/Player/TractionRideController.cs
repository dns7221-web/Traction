using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.InputSystem;

// Owns the on-foot / riding state, and everything that has to flip when it changes.
//
// The reason this is one component rather than a flag each script checks for itself: both
// SimpleCharacterMovement and TractionBikeController poll Keyboard.current directly, so with both
// live, walking also steers whatever bike is parked nearby. Splitting that decision across the two
// scripts is how you end up with input going to both at once, or to neither. Exactly one object
// hands out ownership, and it is this one.
public class TractionRideController : MonoBehaviour
{
    [Header("On foot")]
    [SerializeField] private SimpleCharacterMovement movement;
    [SerializeField] private CharacterController characterController;
    [SerializeField] private Animator riderAnimator;

    [Header("Riding pose")]
    // Built by Tools > Traction > 라이더 설정 > Build Rider IK, which also fills this in. Pins the hands to the
    // bars and the feet to the pegs on top of whatever the riding clip is playing.
    [SerializeField] private Rig riderRig;
    // Faded rather than switched. Snapping the weight to 1 on mount teleports the limbs to the
    // sockets in a single frame, which reads as a glitch rather than as reaching for the bars.
    [SerializeField] private float rigBlendSpeed = 4f;
    // Built by Tools > Traction > Capture Pose As Clip, which also fills this in. Left empty the
    // rider keeps its walking controller while seated, which just holds the idle standing pose.
    [SerializeField] private RuntimeAnimatorController ridingAnimatorController;

    [Header("Camera")]
    [SerializeField] private MouseLookPivot cameraPivot;
    // Optional. The handover works without these; they only change how the camera is framed.
    [SerializeField] private CinemachineCamera cinemachineCamera;
    [SerializeField] private CinemachineThirdPersonFollow thirdPersonFollow;

    [SerializeField] private Vector3 onFootPivotOffset = new Vector3(0f, 1.5f, 0f);
    [SerializeField] private Vector3 ridingPivotOffset = new Vector3(0f, 1.4f, 0f);
    [SerializeField] private float onFootCameraDistance = 4f;
    // Pulled back and widened for riding. Both matter at 100 km/h: the near distance leaves no
    // room to read the corner ahead, and sense of speed comes mostly from field of view.
    [SerializeField] private float ridingCameraDistance = 7f;
    [SerializeField] private float onFootFieldOfView = 50f;
    [SerializeField] private float ridingFieldOfView = 65f;
    [SerializeField] private float cameraBlendSpeed = 3f;

    [Header("Mounting")]
    [SerializeField] private float mountRange = 3.5f;
    [SerializeField] private bool hideRiderWhileRiding = true;
    // Where the rider is put down on dismount, in the bike's local space — beside it, on the left.
    [SerializeField] private Vector3 dismountOffset = new Vector3(-1.2f, 0f, 0f);
    [SerializeField] private bool showPrompt = true;

    private static readonly int SpeedHash = Animator.StringToHash(TractionLocomotionParams.Speed);
    private static readonly int SteerHash = Animator.StringToHash(TractionLocomotionParams.Steer);
    // Smooths the rider's lean so it trails the steering slightly instead of snapping with it.
    private const float SteerDampTime = 0.15f;

    private TractionBikeController[] bikes;
    private TractionBikeController currentBike;
    private TractionBikeController nearbyBike;
    private Transform originalParent;
    private Renderer[] riderRenderers;
    private GUIStyle promptStyle;
    // Captured at startup rather than at mount time, so a dismount always restores the locomotion
    // controller even if something else swapped it in between.
    private RuntimeAnimatorController onFootAnimatorController;

    public bool IsRiding => currentBike != null;

    // 추가 생성: 게임 시작 시 레이스 디렉터가 스타트 라인의 바이크에 바로 태울 때 쓴다.
    // F키 탑승과 같은 Mount()를 거치므로 카메라·애니메이터·입력 전환이 똑같이 일어난다.
    public void MountBike(TractionBikeController bike)
    {
        if (bike == null || IsRiding) return;
        Mount(bike);
    }

    private void Awake()
    {
        if (movement == null) movement = GetComponent<SimpleCharacterMovement>();
        if (characterController == null) characterController = GetComponent<CharacterController>();
        if (riderAnimator == null) riderAnimator = GetComponentInChildren<Animator>();

        originalParent = transform.parent;
        riderRenderers = GetComponentsInChildren<Renderer>(true);
        bikes = FindObjectsByType<TractionBikeController>(FindObjectsSortMode.None);
        if (riderAnimator != null) onFootAnimatorController = riderAnimator.runtimeAnimatorController;

        // 추가 생성(14일차): 손잡이가 팔이 닿는 거리 밖일 때 상체로 마중 나가는 자세 보정(TractionRiderReach).
        // 씬 파일에 넣지 않고 여기서 붙인다 — 씬에는 커밋하지 않은 사용자 변경이 섞여 있어서, 씬을 고치면 그 변경을 골라 내야 한다.
        // 이미 붙어 있으면(값을 고정하려고 씬에 직접 붙였으면) 그것을 쓴다.
        if (riderAnimator != null && riderAnimator.GetComponent<TractionRiderReach>() == null)
        {
            riderAnimator.gameObject.AddComponent<TractionRiderReach>();
        }
    }

    private void Start()
    {
        // Establish the on-foot state explicitly instead of trusting whatever the Inspector happens
        // to have serialized. Every parked bike starts without input; the player starts walking.
        SetOnFoot();
    }

    private void Update()
    {
        nearbyBike = IsRiding ? null : FindBikeInRange();

        Keyboard kb = Keyboard.current;
        if (kb != null && kb.fKey.wasPressedThisFrame)
        {
            if (IsRiding)
            {
                Dismount();
            }
            else if (nearbyBike != null)
            {
                Mount(nearbyBike);
            }
        }

        UpdateRidingPose();
        UpdateRiderRig();
        UpdateCameraFraming();
    }

    // The rig has to be off while walking. Its targets are sockets bolted to the bike, so a live
    // rig on foot aims the rider's hands at wherever the bike happens to be parked — across the
    // map if need be.
    private void UpdateRiderRig()
    {
        if (riderRig == null) return;

        float target = IsRiding ? 1f : 0f;
        riderRig.weight = Mathf.MoveTowards(riderRig.weight, target, rigBlendSpeed * Time.deltaTime);
    }

    // Feeds the riding blend tree how hard the bike is currently cornering, as a fraction of what
    // it is allowed to do at this speed. Normalised against the live limit rather than against the
    // standstill maximum, because that limit collapses with speed — at 100 km/h full lock is under
    // two degrees, and a blend keyed to raw degrees would sit at centre through every corner.
    private void UpdateRidingPose()
    {
        if (!IsRiding || riderAnimator == null || ridingAnimatorController == null) return;

        float limit = Mathf.Max(0.01f, currentBike.SteerLimit);
        float steer = Mathf.Clamp(currentBike.CurrentSteerAngle / limit, -1f, 1f);
        riderAnimator.SetFloat(SteerHash, steer, SteerDampTime, Time.deltaTime);
    }

    private void Mount(TractionBikeController bike)
    {
        currentBike = bike;

        // Physics off before reparenting. A CharacterController left enabled under a moving
        // Rigidbody fights the parent transform every frame and jitters the rider.
        if (characterController != null) characterController.enabled = false;
        if (movement != null) movement.enabled = false;

        // Parented rather than snapped to each frame, so the rider inherits the bike's Rigidbody
        // interpolation for free and never lags a frame behind it. worldPositionStays: true so the
        // rider's world scale is preserved whatever the seat's parent chain does — the bike's visual
        // child sits at 2.5, and a seat that ever ends up under it would otherwise resize the rider.
        transform.SetParent(bike.SeatAnchor, true);
        transform.localPosition = Vector3.zero;
        transform.localRotation = Quaternion.identity;

        if (riderAnimator != null)
        {
            // The blend tree keeps whatever Speed it was left with, so without this the legs carry
            // on walking while seated.
            riderAnimator.SetFloat(SpeedHash, 0f);
            if (ridingAnimatorController != null)
            {
                riderAnimator.runtimeAnimatorController = ridingAnimatorController;
            }
            // Root motion off, explicitly. The riding capture carries its own root movement, and the
            // rider is parented to the seat — so with this on the rider drifts out of the saddle
            // while the bike carries on without them. It happens to be off already because the
            // locomotion builder turned it off once, but that is luck, not a guarantee: swapping the
            // controller is exactly the moment a stale value would take effect, and the symptom
            // (rider sliding off) reads as a bad seat or a bad socket rather than as a flag.
            riderAnimator.applyRootMotion = false;
            SeatHipsOnAnchor(bike.SeatAnchor);
        }
        SetRiderVisible(!hideRiderWhileRiding);

        bike.InputEnabled = true;
        // alignYaw: the camera swings round behind the bike as it turns. Steering is only readable
        // from behind — seen from the front, left and right swap and the controls feel inverted.
        if (cameraPivot != null) cameraPivot.Follow(bike.transform, ridingPivotOffset, true);
    }

    // Drops the rider onto the saddle instead of onto their own feet.
    //
    // The rider's origin is at their feet. Parenting that origin to the seat anchor therefore stands
    // them ON the saddle — the whole body ends up a leg-length too high, which is the "rides along
    // in a T-pose above the seat" symptom. The riding capture is authored with its root near the
    // ground and the hips raised to saddle height, so origin-on-anchor double-counts that height.
    //
    // The offset is measured, not written down. How high a clip puts the hips differs per clip, and
    // it scales with the character, so any constant here would be wrong the next time either
    // changes. Update(0) evaluates the freshly-assigned controller's first frame right now, so the
    // hips can be read where they actually landed and the whole rider shifted by the difference.
    //
    // Safe to do before the IK rig fades in: the rig starts at weight 0, so nothing is pulling the
    // limbs while this measurement is taken.
    private void SeatHipsOnAnchor(Transform anchor)
    {
        if (anchor == null || !riderAnimator.isHuman) return;

        riderAnimator.Update(0f);
        Transform hips = riderAnimator.GetBoneTransform(HumanBodyBones.Hips);
        if (hips == null) return;

        transform.position += anchor.position - hips.position;
    }

    private void Dismount()
    {
        TractionBikeController bike = currentBike;
        currentBike = null;
        bike.InputEnabled = false;

        transform.SetParent(originalParent, true);
        SetRiderVisible(true);
        if (riderAnimator != null && onFootAnimatorController != null)
        {
            riderAnimator.runtimeAnimatorController = onFootAnimatorController;
        }

        Vector3 target = bike.transform.TransformPoint(dismountOffset);
        transform.position = SnapToGround(target, bike);
        // Face the same way the bike does, flattened — inheriting the bike's lean would leave the
        // rider standing at an angle.
        transform.rotation = Quaternion.Euler(0f, bike.transform.eulerAngles.y, 0f);

        if (characterController != null) characterController.enabled = true;
        if (movement != null) movement.enabled = true;
        if (cameraPivot != null) cameraPivot.Follow(transform, onFootPivotOffset);
    }

    private void SetOnFoot()
    {
        foreach (TractionBikeController bike in bikes)
        {
            if (bike != null) bike.InputEnabled = false;
        }

        currentBike = null;
        SetRiderVisible(true);
        if (characterController != null) characterController.enabled = true;
        if (movement != null) movement.enabled = true;
        if (cameraPivot != null) cameraPivot.Follow(transform, onFootPivotOffset);
    }

    private TractionBikeController FindBikeInRange()
    {
        TractionBikeController best = null;
        float bestDistance = mountRange;
        foreach (TractionBikeController bike in bikes)
        {
            if (bike == null) continue;
            float distance = Vector3.Distance(transform.position, bike.transform.position);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = bike;
            }
        }
        return best;
    }

    // Same self-hit trap as everywhere else in this project: cast from overhead and discard anything
    // belonging to the bike, or the rider gets placed on top of the bike's own chassis collider.
    private Vector3 SnapToGround(Vector3 position, TractionBikeController bike)
    {
        Rigidbody bikeBody = bike.GetComponent<Rigidbody>();
        RaycastHit[] hits = Physics.RaycastAll(position + Vector3.up * 100f, Vector3.down, 500f);
        float groundY = float.NegativeInfinity;
        foreach (RaycastHit hit in hits)
        {
            if (bikeBody != null && hit.collider.attachedRigidbody == bikeBody) continue;
            groundY = Mathf.Max(groundY, hit.point.y);
        }

        if (float.IsNegativeInfinity(groundY)) return position;
        return new Vector3(position.x, groundY, position.z);
    }

    private void SetRiderVisible(bool visible)
    {
        foreach (Renderer r in riderRenderers)
        {
            if (r != null) r.enabled = visible;
        }
    }

    private void UpdateCameraFraming()
    {
        float blend = cameraBlendSpeed * Time.deltaTime;

        if (thirdPersonFollow != null)
        {
            float target = IsRiding ? ridingCameraDistance : onFootCameraDistance;
            thirdPersonFollow.CameraDistance = Mathf.Lerp(thirdPersonFollow.CameraDistance, target, blend);
        }

        if (cinemachineCamera != null)
        {
            float target = IsRiding ? ridingFieldOfView : onFootFieldOfView;
            LensSettings lens = cinemachineCamera.Lens;
            lens.FieldOfView = Mathf.Lerp(lens.FieldOfView, target, blend);
            cinemachineCamera.Lens = lens;
        }
    }

    private void OnGUI()
    {
        if (!showPrompt) return;
        if (!IsRiding && nearbyBike == null) return;

        promptStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = Color.white },
        };

        string text = IsRiding ? "F  —  내리기" : "F  —  타기";
        GUI.Label(new Rect(0f, Screen.height * 0.78f, Screen.width, 30f), text, promptStyle);
    }
}
