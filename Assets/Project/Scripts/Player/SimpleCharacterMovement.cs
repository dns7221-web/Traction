using UnityEngine;
using UnityEngine.InputSystem;

// Placeholder on-foot movement, just for walking the map to judge scale (mountain height, map size)
// before vehicle physics exists. Not the final player controller.
[RequireComponent(typeof(CharacterController))]
public class SimpleCharacterMovement : MonoBehaviour
{
    // Defaults match the speeds the animation clips were authored for (see TractionLocomotionBuilder):
    // walk.anim ≈ 1.4 m/s, running.anim ≈ 4.5 m/s. Moving faster than the clip was made for is what
    // makes the feet slide, so these two and the blend tree thresholds have to move together.
    [SerializeField] private float walkSpeed = 1.4f;
    [SerializeField] private float runSpeed = 4.5f;
    [SerializeField] private float rotationSpeed = 10f;
    [SerializeField] private float gravity = -20f;
    // Which pace the character starts in. Ctrl toggles between the two — it is a mode, not a
    // held modifier, so crossing the map doesn't mean holding a key the whole way.
    [SerializeField] private bool startRunning;

    // Single float driving the 1D blend tree built by Tools > Traction > Build Locomotion Animator.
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

    // Raycasts straight down from high above the spawn point and teleports onto whatever
    // terrain/ground it hits, so manual placement in the editor doesn't need to be pixel-perfect.
    private void SnapToGround()
    {
        Vector3 rayOrigin = transform.position + Vector3.up * 1000f;
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 5000f))
        {
            controller.enabled = false;
            transform.position = hit.point + Vector3.up * 0.1f;
            controller.enabled = true;
        }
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
