using UnityEngine;
using UnityEngine.InputSystem;

// Hides and locks the cursor to the center of the screen (standard for mouse-look games).
// Press Escape to release it back for UI/editor use.
public class CursorLocker : MonoBehaviour
{
    private void Start()
    {
        SetLocked(true);
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (kb != null && kb.escapeKey.wasPressedThisFrame)
        {
            SetLocked(false);
        }
        else if (mouse != null && mouse.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked)
        {
            SetLocked(true);
        }
    }

    private static void SetLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }
}
