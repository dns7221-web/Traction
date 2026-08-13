using UnityEngine;
using UnityEngine.InputSystem;

// Placeholder on-foot movement, just for walking the map to judge scale (mountain height, map size)
// before vehicle physics exists. Not the final player controller.
[RequireComponent(typeof(CharacterController))]
public class SimpleCharacterMovement : MonoBehaviour
{
    [SerializeField] private float walkSpeed = 4f;
    [SerializeField] private float sprintSpeed = 8f;
    [SerializeField] private float rotationSpeed = 10f;
    [SerializeField] private float gravity = -20f;

    // Matches the bool parameter names already baked into SapphiArtchan's Animator Controller
    // (see the removed SapphiArtChan_AnimManager for reference) — idle is the hub state, and
    // each of these is a one-way "idle -> X" transition flag.
    private const string ParamToIdle = "param_toidle";
    private const string ParamIdleToWalk = "param_idletowalk";
    private const string ParamIdleToRun = "param_idletorunning";

    private enum LocomotionState { Idle, Walk, Run }

    private CharacterController controller;
    private Animator animator;
    private Transform cameraTransform;
    private float verticalVelocity;
    private LocomotionState currentState = LocomotionState.Idle;

    private void Awake()
    {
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
        float speed = kb.leftShiftKey.isPressed ? sprintSpeed : walkSpeed;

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

        UpdateAnimationState(moveDir.sqrMagnitude > 0.001f, kb.leftShiftKey.isPressed);
    }

    private void UpdateAnimationState(bool isMoving, bool isSprinting)
    {
        if (animator == null) return;

        LocomotionState nextState = !isMoving
            ? LocomotionState.Idle
            : (isSprinting ? LocomotionState.Run : LocomotionState.Walk);

        if (nextState == currentState) return;
        currentState = nextState;

        animator.SetBool(ParamToIdle, false);
        animator.SetBool(ParamIdleToWalk, false);
        animator.SetBool(ParamIdleToRun, false);

        switch (currentState)
        {
            case LocomotionState.Idle:
                animator.SetBool(ParamToIdle, true);
                break;
            case LocomotionState.Walk:
                animator.SetBool(ParamIdleToWalk, true);
                break;
            case LocomotionState.Run:
                animator.SetBool(ParamIdleToRun, true);
                break;
        }
    }
}
