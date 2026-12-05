using UnityEngine;
using UnityEngine.InputSystem;

// Placeholder on-foot movement, just for walking the map to judge scale (mountain height, map size)
// before vehicle physics exists. Not the final player controller.
[RequireComponent(typeof(CharacterController))]
public class SimpleCharacterMovement : MonoBehaviour
{
    // These are OUTPUTS of TractionLocomotionBuilder, not settings. Moving faster than the clip was
    // made for is what makes the feet slide, so the walk speed, the run playback rate and the blend
    // tree thresholds all have to come out of one calculation — and they do, in the builder. It
    // overwrites both fields every time it runs, so editing them here alone does nothing lasting.
    //
    // Two things feed that calculation and neither is visible from this file. The clips carry an
    // authored speed (walk ≈ 1.4 m/s, run ≈ 4.5 m/s at character scale 1), and the character's
    // transform scale multiplies how much ground those clips actually cover — a 1.24x character walks
    // 1.24x faster for free. Rescale the character and the builder has to be re-run.
    //
    // The run pace is the one deliberate departure: it is pinned to TractionLocomotionBuilder's
    // TargetRunSpeed rather than to the clip, because crossing a 2km map at the clip's own pace is
    // too slow to judge scale with. The rule above still holds — the builder speeds the run clip's
    // playback by exactly the ratio, so it still covers as much ground per second as the controller.
    [SerializeField] private float walkSpeed = 1.4f;
    [SerializeField] private float runSpeed = 6.5f;
    [SerializeField] private float rotationSpeed = 10f;
    [SerializeField] private float gravity = -20f;
    // Which pace the character starts in. Ctrl toggles between the two — it is a mode, not a
    // held modifier, so crossing the map doesn't mean holding a key the whole way.
    [SerializeField] private bool startRunning;

    // Single float driving the 1D blend tree built by Tools > Traction > 라이더 설정 > Build Locomotion Animator.
    private static readonly int SpeedHash = Animator.StringToHash(TractionLocomotionParams.Speed);
    // Smooths the blend so tapping a key doesn't snap between clips. Short enough to stay responsive.
    private const float SpeedDampTime = 0.1f;

    private CharacterController controller;
    private Animator animator;
    private Transform cameraTransform;
    private float verticalVelocity;
    private bool isRunning;

    private void Awake()
    {
        isRunning = startRunning;
        controller = GetComponent<CharacterController>();
        animator = GetComponentInChildren<Animator>();
        if (Camera.main != null)
        {
            cameraTransform = Camera.main.transform;
        }
        SnapToGround();
    }

    // Inspector setup this depends on: CharacterController.center.y must be Height/2 + SkinWidth
    // (1.8/2 + 0.03 = 0.93), NOT Height/2. PhysX holds the capsule SkinWidth clear of whatever it
    // rests on, so a capsule whose bottom sits at the transform origin leaves the feet SkinWidth in
    // the air. Raising the centre by that same amount puts the origin — and the model's feet — back
    // on the ground. Getting the sign backwards doubles the gap instead of closing it.
    //
    // Raycasts straight down from high above the spawn point and teleports onto whatever
    // terrain/ground it hits, so manual placement in the editor doesn't need to be pixel-perfect.
    // Lands exactly on the hit point, with no clearance added: with the centre set as above the
    // capsule already starts clear of the ground, and any clearance added here would survive
    // forever in Edit Mode, where nothing applies gravity to work it off.
    private void SnapToGround()
    {
        // The controller goes off BEFORE the raycast, not after. Its capsule sits directly between
        // the ray origin high overhead and the ground, so a ray cast while it is still enabled hits
        // the character's own capsule first and reports a "ground" point at the top of its own head.
        // Teleporting there launches the character its own height into the air, and it then falls
        // back down — which is exactly the pop seen on entering Play mode.
        bool wasEnabled = controller.enabled;
        controller.enabled = false;

        Vector3 rayOrigin = transform.position + Vector3.up * 1000f;
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 5000f))
        {
            transform.position = hit.point;
        }

        controller.enabled = wasEnabled;
    }

    // Right-click the component header in the Inspector (or the "..." menu) and pick this
    // to snap onto the ground immediately in Edit Mode, without needing to press Play.
    [ContextMenu("Snap To Ground Now")]
    private void SnapToGroundFromEditor()
    {
        if (controller == null)
        {
            controller = GetComponent<CharacterController>();
        }
#if UNITY_EDITOR
        // Writing to the transform from a ContextMenu is invisible to the editor on its own: the
        // scene never goes dirty, so the snapped position is lost on save, and Ctrl+Z won't undo it.
        UnityEditor.Undo.RecordObject(transform, "Snap To Ground");
#endif
        SnapToGround();
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null) return;

        // Either Ctrl flips the pace. wasPressedThisFrame (not isPressed) so holding it doesn't
        // flap the mode every frame.
        if (kb.leftCtrlKey.wasPressedThisFrame || kb.rightCtrlKey.wasPressedThisFrame)
        {
            isRunning = !isRunning;
        }

        Vector2 input = Vector2.zero;
        if (kb.wKey.isPressed) input.y += 1f;
        if (kb.sKey.isPressed) input.y -= 1f;
        if (kb.aKey.isPressed) input.x -= 1f;
        if (kb.dKey.isPressed) input.x += 1f;
        input = Vector2.ClampMagnitude(input, 1f);

        // Camera-relative: W should walk away from the camera regardless of where the mouse
        // has orbited it to, so input is remapped onto the camera's flattened basis vectors.
        Vector3 moveDir = new Vector3(input.x, 0f, input.y);
        if (cameraTransform != null)
        {
            Vector3 forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(cameraTransform.right, Vector3.up).normalized;
            moveDir = forward * input.y + right * input.x;
        }
        float speed = isRunning ? runSpeed : walkSpeed;

        if (moveDir.sqrMagnitude > 0.001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveDir, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotationSpeed * Time.deltaTime);
        }

        if (controller.isGrounded && verticalVelocity < 0f)
        {
            verticalVelocity = -2f;
        }
        verticalVelocity += gravity * Time.deltaTime;

        Vector3 motion = moveDir * speed + Vector3.up * verticalVelocity;
        controller.Move(motion * Time.deltaTime);

        UpdateAnimationSpeed();
    }

    // Feeds the blend tree the speed the character ACTUALLY moved at, not the speed we asked for.
    // Walking into a wall then leaves the legs still instead of running on the spot.
    private void UpdateAnimationSpeed()
    {
        if (animator == null) return;

        Vector3 planarVelocity = controller.velocity;
        planarVelocity.y = 0f;
        animator.SetFloat(SpeedHash, planarVelocity.magnitude, SpeedDampTime, Time.deltaTime);
    }
}
