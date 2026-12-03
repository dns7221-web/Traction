using UnityEngine;

// 추가 생성(20일차): 강체에 붙여 부딪힐 때 충돌음을 낸다(소리는 TractionImpactAudio가 튼다).
//
// 왜 이렇게 짰는가:
//   - 소리 크기는 충돌 세기로 정한다. Collision.impulse(그 충돌로 받은 충격량, N·s)를 자기 질량으로 나누면 그 충돌로 바뀐 속도(m/s)가 된다.
//     질량으로 나누는 이유: 큰 바위는 충격량이 원래 커서, 충격량 그대로 쓰면 큰 바위는 살짝 굴러도 늘 최대 크기가 된다.
//   - 땅에 계속 굴러가는 접촉은 OnCollisionEnter가 다시 불리지 않으므로 튈 때(새로 닿을 때)만 소리가 난다.
//   - 한 강체가 짧은 사이에 여러 번 닿으면(튀면서 두세 점이 연달아 닿음) cooldown 동안 한 번만 낸다.
public class TractionImpactSound : MonoBehaviour
{
    // 이보다 작은 속도 변화는 소리를 내지 않는다(쌓인 바위끼리 살짝 비비는 것까지 울리면 시끄럽다).
    private const float MinSpeed = 1.5f;
    // 이 속도 변화부터 최대 크기.
    private const float FullSpeed = 10f;
    private const float Cooldown = 0.15f;

    private TractionImpactAudio.Kind kind;
    private float pitch = 1f;
    // 추가 생성(20일차): 강체마다 다르게 — 크기 배율, 소리를 내는 최소 속도 변화, 다시 낼 때까지 기다리는 시간.
    private float volumeScale = 1f;
    private float minSpeed = MinSpeed;
    private float cooldown = Cooldown;
    private float nextTime;
    private Rigidbody body;

    // 바위를 만드는 쪽이 종류와 높낮이(큰 바위는 낮게)를 정해 준다.
    // 수정(20일차): 크기 배율·최소 속도 변화·기다림을 고를 수 있게(산사태 바위는 작게·드물게).
    public void Set(TractionImpactAudio.Kind soundKind, float soundPitch, float scale = 1f, float soundMinSpeed = MinSpeed, float soundCooldown = Cooldown)
    {
        kind = soundKind;
        pitch = soundPitch;
        volumeScale = scale;
        minSpeed = soundMinSpeed;
        cooldown = soundCooldown;
    }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (body == null || Time.time < nextTime || collision.contactCount == 0) return;
        float speedChange = collision.impulse.magnitude / body.mass;
        if (speedChange < minSpeed) return;
        nextTime = Time.time + cooldown;
        float strength = Mathf.InverseLerp(minSpeed, FullSpeed, speedChange);
        TractionImpactAudio.Play(kind, collision.GetContact(0).point, strength, pitch * Random.Range(0.93f, 1.07f), volumeScale);
    }
}
