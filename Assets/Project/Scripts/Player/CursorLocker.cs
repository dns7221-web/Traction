using UnityEngine;
using UnityEngine.InputSystem;

// Hides and locks the cursor to the center of the screen (standard for mouse-look games).
// Press Escape to release it back for UI/editor use.
//
// 수정(20일차): 소리 설정 창(TractionSoundSettings)이 있으면 Esc는 그 창이 받는다 — 열 때 커서를 풀고 닫을 때 잠근다.
// 여기서도 Esc로 풀면 창을 닫는 Esc에 커서가 다시 풀린다(두 Update의 순서는 정해져 있지 않다). 창이 열린 동안은 클릭해도 잠그지 않는다(슬라이더를 끌어야 함).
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

        if (!TractionSoundSettings.Active && kb != null && kb.escapeKey.wasPressedThisFrame)
        {
            SetLocked(false);
        }
        else if (!TractionSoundSettings.IsOpen && mouse != null && mouse.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked)
        {
            SetLocked(true);
        }
    }

    // 수정(20일차): 소리 설정 창도 쓰도록 public으로.
    public static void SetLocked(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }
}
