using UnityEngine;

// 추가 생성: 바이크 엔진음 / 주행음.
//
// 핵심은 "가상 변속기"다. 속도에 피치를 그냥 비례시키면 정지에서 최고속까지 한 번에 올라가는
// 사이렌 소리가 난다 — 엔진처럼 안 들리는 이유는 실제 엔진이 기어를 바꿀 때마다 rpm이 뚝
// 떨어졌다가 다시 올라가는 톱니 모양이기 때문이다. 그래서 최고속을 gearCount 등분해서 각 구간
// 안에서 rpm이 0.2 → 1.0으로 오르고 다음 구간 진입에서 다시 0.2로 떨어지게 만든다.
//
// 드라이브트레인을 실제로 모델링하지 않은 이유: TractionBikeController에는 아직 기어박스가 없고
// 모터 토크가 단일 값이다. 물리에 없는 변속을 소리에만 얹는 것이므로 "가상"이라고 부른다.
// 나중에 진짜 기어박스가 생기면 이 계산을 그쪽 rpm으로 갈아끼우면 된다.
//
// AudioSource를 이 스크립트가 만들지 않고 Inspector에서 받는 이유: 3D 감쇠 곡선, 우선순위,
// 믹서 그룹처럼 소리를 실제로 다듬는 설정이 전부 AudioSource에 있고, 그건 코드보다 인스펙터에서
// 귀로 맞추는 편이 빠르다.
[RequireComponent(typeof(TractionBikeController))]
public class TractionBikeAudio : MonoBehaviour
{
    [Header("소스")]
    [Tooltip("엔진 루프를 재생할 AudioSource. 클립은 심리스 루프여야 한다 — 이음매가 있으면 매 초 딸깍거린다.")]
    [SerializeField] private AudioSource engineSource;
    [Tooltip("바람/노면 소리. 없으면 비워둬도 된다.")]
    [SerializeField] private AudioSource windSource;

    [Header("가상 변속기")]
    [Tooltip("최고속을 몇 단으로 나눌지. 많을수록 변속이 잦아 경쾌하고, 적을수록 한 단을 길게 끈다.")]
    [SerializeField, Range(1, 8)] private int gearCount = 6;
    [Tooltip("각 기어의 시작 rpm(0~1). 0에 가까울수록 변속 때 소리가 크게 떨어진다.")]
    [SerializeField, Range(0f, 0.8f)] private float gearStartRpm = 0.25f;
    [Tooltip("rpm이 목표를 따라가는 속도(1/s). 변속 순간의 급락을 부드럽게 잇는다. 너무 높으면 변속이 뚝뚝 끊기고, 너무 낮으면 변속감이 사라진다.")]
    [SerializeField] private float rpmSmoothing = 8f;

    [Header("엔진 소리")]
    [SerializeField] private float minPitch = 0.7f;
    [SerializeField] private float maxPitch = 2.1f;
    [SerializeField, Range(0f, 1f)] private float idleVolume = 0.25f;
    [SerializeField, Range(0f, 1f)] private float maxVolume = 0.9f;
    [Tooltip("탑승/하차 시 엔진음이 페이드되는 속도(1/s). 즉시 끄면 소리가 뚝 잘려서 어색하다.")]
    [SerializeField] private float engineFadeSpeed = 3f;

    [Header("바람 / 노면")]
    [Tooltip("이 속도(m/s)부터 바람 소리가 들리기 시작한다. 저속에서까지 나면 주차장에서 폭풍이 부는 소리가 된다.")]
    [SerializeField] private float windStartSpeed = 8f;
    [SerializeField, Range(0f, 1f)] private float windMaxVolume = 0.5f;

    private TractionBikeController controller;
    private float rpm;
    private float engineLevel;   // 0 = 꺼짐, 1 = 완전히 켜짐. 페이드용.
    private bool warned;

    // 디버그/오버레이용. 소리가 이상할 때 rpm 곡선이 문제인지 피치 매핑이 문제인지 나뉜다.
    public float EngineRpm01 => rpm;
    public int CurrentGear { get; private set; }

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();
        // 추가 생성: 볼륨을 Awake에서 0으로 눌러둔다. AudioSource의 Play On Awake는 유니티가
        // Awake 시점에 볼륨 그대로(보통 1) 재생을 시작하는데, 스크립트가 볼륨을 잡는 건 Start라
        // 그 사이에 원본 클립이 최대 음량으로 터진다 — 타지도 않았는데 엔진음이 한 번 울리는
        // 증상이 이것이었다. Play On Awake를 꺼도 되지만, 꺼는 걸 잊어도 안전하도록 여기서 막는다.
        if (engineSource != null) engineSource.volume = 0f;
        if (windSource != null) windSource.volume = 0f;
        // 3D로 두지 않으면 카메라가 어디에 있든 같은 크기로 들려서 거리감이 사라진다.
        if (engineSource != null) engineSource.spatialBlend = 1f;
        if (windSource != null) windSource.spatialBlend = 1f;
    }

    private void Start()
    {
        // 루프 재생은 계속 돌려두고 볼륨으로만 여닫는다. Play/Stop을 반복하면 클립이 매번
        // 처음부터 시작해서 시동을 다시 거는 것처럼 들린다.
        PrepareLoop(engineSource);
        PrepareLoop(windSource);
    }

    private static void PrepareLoop(AudioSource source)
    {
        if (source == null || source.clip == null) return;

        source.loop = true;
        source.volume = 0f;
        if (!source.isPlaying) source.Play();
    }

    private void Update()
    {
        if (engineSource == null || engineSource.clip == null)
        {
            if (!warned)
            {
                Debug.LogWarning("[Traction] TractionBikeAudio에 엔진 루프 클립이 없다 — 소리 없이 동작한다.", this);
                warned = true;
            }
            return;
        }

        float speed = Mathf.Abs(controller.ForwardSpeed);
        float throttle = Mathf.Clamp01(Mathf.Abs(controller.ThrottleInput));

        UpdateEngine(speed, throttle);
        UpdateWind(speed);
    }

    // 속도 → 가상 기어 → rpm → 피치/볼륨.
    private void UpdateEngine(float speed, float throttle)
    {
        float speed01 = Mathf.Clamp01(speed / Mathf.Max(1f, controller.MaxSpeed));
        float perGear = 1f / gearCount;
        CurrentGear = Mathf.Min(gearCount - 1, Mathf.FloorToInt(speed01 / perGear));

        // 현재 기어 안에서 얼마나 왔는지(0~1). 이 값이 그대로 그 기어의 rpm 상승 곡선이 된다.
        float withinGear = Mathf.Clamp01((speed01 - CurrentGear * perGear) / perGear);
        float targetRpm = Mathf.Lerp(gearStartRpm, 1f, withinGear);

        // 스로틀을 놓으면 rpm이 조금 내려간다. 같은 속도라도 가속 중과 타력 주행 중의 소리가
        // 달라야 "지금 밀고 있다"가 귀로 구분된다.
        targetRpm *= Mathf.Lerp(0.82f, 1f, throttle);

        // MoveTowards가 아니라 Lerp: 변속 순간의 큰 낙차는 빠르게, 작은 변화는 천천히 따라가는
        // 쪽이 실제 엔진 반응에 가깝다.
        rpm = Mathf.Lerp(rpm, targetRpm, 1f - Mathf.Exp(-rpmSmoothing * Time.deltaTime));

        // 타고 있지 않으면 엔진은 꺼져 있다. 세워둔 바이크가 계속 엔진음을 내면 맵 전체가 시끄럽다.
        float target = controller.InputEnabled ? 1f : 0f;
        engineLevel = Mathf.MoveTowards(engineLevel, target, engineFadeSpeed * Time.deltaTime);

        engineSource.pitch = Mathf.Lerp(minPitch, maxPitch, rpm);
        // 볼륨은 rpm과 스로틀 중 큰 쪽을 따른다. 정지 상태에서 스로틀만 당겨도(공회전) 소리가
        // 커져야 하고, 스로틀을 놓고 고속으로 굴러갈 때도 조용해지면 안 된다.
        float loudness = Mathf.Max(rpm * 0.8f, throttle);
        engineSource.volume = Mathf.Lerp(idleVolume, maxVolume, loudness) * engineLevel;
    }

    private void UpdateWind(float speed)
    {
        if (windSource == null || windSource.clip == null) return;

        float range = Mathf.Max(1f, controller.MaxSpeed - windStartSpeed);
        float t = Mathf.Clamp01((speed - windStartSpeed) / range);
        // 바람 소리는 속도에 선형이 아니라 제곱에 가깝게 커진다(항력과 같은 이유).
        windSource.volume = t * t * windMaxVolume * engineLevel;
    }
}
