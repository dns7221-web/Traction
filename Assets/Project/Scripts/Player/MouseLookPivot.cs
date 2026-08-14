using UnityEngine;
using UnityEngine.InputSystem;

// Attach to an empty GameObject (not parented to the character, so its rotation stays
// independent of the character body turning to face movement direction). Point Cinemachine's
// Tracking Target / Look At here instead of at the character directly, so the mouse can orbit
// the camera freely regardless of which way the character is walking.
public class MouseLookPivot : MonoBehaviour
{
    // Sane bounds for degrees-per-pixel. Anything above this spins the view uncontrollably;
    // clamped in code so a stale serialized value can't reintroduce that.
    private const float MinSensitivity = 0.01f;
    private const float MaxSensitivity = 1f;

    [SerializeField] private Transform followTarget;
    [SerializeField] private Vector3 cameraPivotOffset = new Vector3(0f, 1.5f, 0f);
    // Degrees turned per pixel of mouse movement. Mouse delta is already a per-frame value,
    // so this must NOT be scaled by deltaTime or the speed swings with framerate.
    [SerializeField, Range(MinSensitivity, MaxSensitivity)] private float lookSensitivity = 0.12f;
    // Negative pitch looks up. -60 lets the player look well above the horizon at the mountains.
    [SerializeField, Range(-89f, 0f)] private float lookUpLimit = -60f;
    [SerializeField, Range(0f, 89f)] private float lookDownLimit = 50f;

    [Header("Vehicle mode")]
    // On foot, free-orbiting is correct: the view should not swing around every time the character
    // turns to face a new walking direction. On a vehicle it is wrong. The bike turns and the camera
    // does not, so within one corner you are looking at the bike from the side or the front — and
    // steering read against a reversed view looks like the controls are inverted, which is exactly
    // how it gets reported.
    [SerializeField] private bool alignYawToTarget;
    // Degrees per second the mouse-look offset decays back to straight-behind once the mouse stops.
    [SerializeField] private float yawRecenterSpeed = 120f;
    [SerializeField] private float yawFollowSharpness = 6f;

    private float yaw;
    private float pitch;
    // Mouse-driven offset from the vehicle's heading, used only in vehicle mode: it lets the player
    // glance around while riding and then hands the view back.
    private float yawOffset;

    private void Start()
    {
        yaw = transform.eulerAngles.y;
    }

    // Retargeting the pivot is how the camera moves between the character and the bike. The pivot
    // owns "where the camera looks from", so switching it here keeps the mouse look, the pitch
    // limits and the Cinemachine wiring untouched — only the thing being orbited changes.
    public void Follow(Transform target, Vector3 offset, bool alignYaw = false)
    {
        followTarget = target;
        cameraPivotOffset = offset;
        alignYawToTarget = alignYaw;
        yawOffset = 0f;
    }

    private void LateUpdate()
    {
        Vector2 delta = Vector2.zero;
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            float sensitivity = Mathf.Clamp(lookSensitivity, MinSensitivity, MaxSensitivity);
            delta = mouse.delta.ReadValue() * sensitivity;
            pitch -= delta.y;
            pitch = Mathf.Clamp(pitch, lookUpLimit, lookDownLimit);
        }

        if (alignYawToTarget && followTarget != null)
        {
            yawOffset += delta.x;
            if (Mathf.Abs(delta.x) < 0.001f)
            {
                yawOffset = Mathf.MoveTowards(yawOffset, 0f, yawRecenterSpeed * Time.deltaTime);
            }

            // Heading taken from the flattened forward vector rather than eulerAngles.y, because a
            // bike leaned over hard has a euler yaw that jumps around; the projected forward stays
            // stable through the lean.
            Vector3 flatForward = Vector3.ProjectOnPlane(followTarget.forward, Vector3.up);
            if (flatForward.sqrMagnitude > 0.0001f)
            {
                float headingYaw = Quaternion.LookRotation(flatForward, Vector3.up).eulerAngles.y;
                // Eased rather than locked, so the view trails the bike through a corner instead of
                // snapping with it.
                yaw = Mathf.LerpAngle(yaw, headingYaw + yawOffset, yawFollowSharpness * Time.deltaTime);
            }
        }
        else
        {
            yaw += delta.x;
        }

        if (followTarget != null)
        {
            transform.position = followTarget.position + cameraPivotOffset;
        }
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }
}
