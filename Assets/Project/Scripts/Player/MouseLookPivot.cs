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

    private float yaw;
    private float pitch;

    private void Start()
    {
        yaw = transform.eulerAngles.y;
    }

    private void LateUpdate()
    {
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            float sensitivity = Mathf.Clamp(lookSensitivity, MinSensitivity, MaxSensitivity);
            Vector2 delta = mouse.delta.ReadValue();
            yaw += delta.x * sensitivity;
            pitch -= delta.y * sensitivity;
            pitch = Mathf.Clamp(pitch, lookUpLimit, lookDownLimit);
        }

        if (followTarget != null)
        {
            transform.position = followTarget.position + cameraPivotOffset;
        }
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }
}
