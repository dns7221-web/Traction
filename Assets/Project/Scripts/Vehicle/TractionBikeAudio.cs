using UnityEngine;

// 추가 생성: 바이크 엔진음 / 주행음.
//
// 핵심은 "가상 변속기"다. 속도에 피치를 그냥 비례시키면 정지에서 최고속까지 한 번에 올라가는
// 사이렌 소리가 난다 — 엔진처럼 안 들리는 이유는 실제 엔진이 기어를 바꿀 때마다 rpm이 뚝
// 떨어졌다가 다시 올라가는 톱니 모양이기 때문이다.
//
// 수정(11일차): 처음엔 최고속을 gearCount 등분해 구간마다 rpm이 0.25 → 1.0으로 오르게 했는데,
// 그러면 고단에서도 매번 사이렌처럼 끝까지 오르고, 구간 경계에서 속도가 조금만 출렁여도 rpm이
// 1.0 ↔ 0.25를 오갔다. 지금은 실제 변속기처럼 기어마다 기어비(그 기어로 레드존에 닿는 속도)가 있고
// rpm = 속도 / 그 속도다. 고단일수록 기어비 간격이 좁아져 변속 낙차가 작아지고, 올림/내림 rpm을
// 따로 둬서(히스테리시스) 경계에서 기어가 떨지 않는다.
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
    // 수정(11일차): gearStartRpm(구간마다 rpm을 다시 시작하는 값) 대신 기어비와 변속 rpm을 둔다.
    [Tooltip("1단으로 레드존(rpm 1)에 닿는 속도. 최고속에 대한 비율. 나머지 기어는 여기서 최고속까지 등비로 나뉜다.")]
    [SerializeField, Range(0.1f, 0.9f)] private float firstGearTopSpeed = 0.3f;
    [Tooltip("이 rpm을 넘으면 한 단 올린다.")]
    [SerializeField, Range(0.5f, 1f)] private float upshiftRpm = 0.92f;
    [Tooltip("이 rpm 아래로 떨어지면 한 단 내린다. 올림 rpm과 떨어져 있어야 경계 속도에서 기어가 떨지 않는다.")]
    [SerializeField, Range(0.2f, 0.8f)] private float downshiftRpm = 0.55f;
    [Tooltip("공회전 rpm. 엔진은 이 아래로 내려가지 않는다(클러치를 끊은 상태).")]
    [SerializeField, Range(0f, 0.5f)] private float idleRpm = 0.2f;
    [Tooltip("1단 출발 때 클러치가 미끄러지는 동안의 rpm(스로틀 끝까지). 정지에서 스로틀을 당기면 바퀴보다 엔진이 먼저 돈다.")]
    [SerializeField, Range(0.2f, 0.9f)] private float launchRpm = 0.55f;
    [Tooltip("rpm이 목표를 따라가는 속도(1/s). 변속 순간의 급락을 부드럽게 잇는다. 너무 높으면 변속이 뚝뚝 끊기고, 너무 낮으면 변속감이 사라진다.")]
    [SerializeField] private float rpmSmoothing = 8f;
    // 추가 생성: 스로틀(부하)이 소리에 반영되는 속도(1/s). 키보드 스로틀은 0/1이라 그대로 쓰면 W를 누르는 순간
    // 음량이 계단처럼 튄다. 실제 엔진도 부하가 걸려 소리가 커지기까지 0.1~0.2초가 걸린다.
    private const float LoadResponse = 10f;
    // 추가 생성(17일차): 뒷바퀴 헛돌기가 rpm에 반영되는 방식. 아래 UpdateEngine의 "수정(17일차)" 주석 참고.
    // 오를 때는 느리게(약 0.7초에 63%), 내릴 때는 빠르게(약 0.17초에 63%) 따라간다. 상한은 최고속 비율 단위다.
    private const float WheelSpinRise = 1.5f;
    private const float WheelSpinFall = 6f;
    private const float WheelSpinMax = 0.3f;

    [Header("음량")]
    // 추가 생성(17일차): 사용자 요청 — 오토바이 소리 전체를 줄인다. AudioSource 인스펙터의 Volume은 이 스크립트가 매 프레임
    // 덮어써서 소용이 없고, 씬에 저장된 maxVolume·idleVolume을 바꾸려면 씬을 고쳐야 한다. 새 필드는 씬에 값이 없어서
    // 아래 기본값이 그대로 들어가므로 씬을 건드리지 않고 바로 적용된다. 0.5는 약 -6 dB.
    [Tooltip("엔진·바람 소리 전체에 곱하는 음량. 0.5면 원래 크기의 절반(약 -6 dB).")]
    [SerializeField, Range(0f, 1f)] private float overallVolume = 0.5f;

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
    private float load;          // 0 = 스로틀 뗌, 1 = 끝까지. LoadResponse로 다듬은 값.
    private float wheelSpin;     // 뒷바퀴가 차체보다 빨리 도는 만큼(최고속 비율). WheelSpinRise/Fall로 다듬은 값.
    private int gear;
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
        // 추가 생성(20일차): 소리 설정 창의 '오토바이' 슬라이더를 따르게 믹서 그룹으로 보낸다.
        TractionSoundSettings.Route(engineSource, TractionSoundSettings.Channel.Bike);
        TractionSoundSettings.Route(windSource, TractionSoundSettings.Channel.Bike);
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
        // 수정(11일차): 스로틀의 절댓값을 쓰면 S(뒷바퀴 역토크 = 감속)를 눌러도 엔진이 가속할 때처럼 커졌다.
        // 앞으로 가는 중의 음수 스로틀은 부하가 아니다. 후진 중일 때만 음수 스로틀을 부하로 센다.
        float input = controller.ThrottleInput;
        float throttle = controller.ForwardSpeed < -0.5f ? Mathf.Clamp01(-input) : Mathf.Clamp01(input);

        UpdateEngine(speed, throttle);
        UpdateWind(speed);
    }

    // 속도 → 가상 기어 → rpm → 피치/볼륨.
    private void UpdateEngine(float speed, float throttle)
    {
        float maxSpeed = Mathf.Max(1f, controller.MaxSpeed);
        float speed01 = speed / maxSpeed;

        // 기어 선택은 차체 속도로 한다. 바퀴 헛돌기나 점프 중 공회전에 변속까지 따라가면 공중에서 기어가 올라간다.
        // 고단 낙차가 커서 내림 rpm이 다음 단의 올림 직후 rpm보다 높아지면 올림·내림이 번갈아 일어나므로 그 아래로 묶는다.
        float step = gearCount > 1 ? Mathf.Pow(1f / firstGearTopSpeed, 1f / (gearCount - 1)) : 1f;
        float downRpm = Mathf.Min(downshiftRpm, upshiftRpm / step - 0.05f);
        gear = Mathf.Clamp(gear, 0, gearCount - 1);
        while (gear < gearCount - 1 && speed01 / GearTopSpeed(gear) > upshiftRpm) gear++;
        while (gear > 0 && speed01 / GearTopSpeed(gear) < downRpm) gear--;
        CurrentGear = gear;

        // 추가 생성: 뒷바퀴가 차체보다 빨리 돌면(헛돌기, 점프 중 스로틀) 엔진은 바퀴를 따라 돈다.
        // 차체 속도만 보면 공중에서 스로틀을 당겨도 소리가 그대로라 "떠 있다"가 귀로 안 들린다.
        float wheelSpeed01 = 0f;
        WheelCollider rear = controller.RearWheel;
        if (rear != null) wheelSpeed01 = Mathf.Abs(rear.rpm) * rear.radius * (2f * Mathf.PI / 60f) / maxSpeed;

        // 수정(17일차): 엔진음이 "애애애앵 애애애앵" 하고 뚝뚝 끊기던 원인. 전에는 rpm = max(차체 속도, 바퀴 속도)였는데,
        // 차체가 노면에서 톡톡 튀어 뒷바퀴가 0.1초만 떠도 모터 토크(900 N·m)가 가벼운 바퀴를 순식간에 돌려 바퀴 표면 속도가
        // 최고속을 넘었다 — rpm이 레드존으로 튀었다가 착지하면 다시 떨어지기를 반복했다. 클립(5.6초 심리스 루프, 106.8 Hz 고정)은
        // 이음매·피치 모두 정상이라 소리 쪽 문제가 아니었다.
        // 이제 바퀴가 차체보다 빨리 도는 초과분만 떼어 오를 때는 느리게, 내릴 때는 빠르게 따라가게 하고 상한을 둔다. 짧게
        // 뜨는 건 묻히고, 점프처럼 오래 떠서 스로틀을 감으면 여전히 회전이 오르는 소리가 난다.
        float spinTarget = Mathf.Min(Mathf.Max(0f, wheelSpeed01 - speed01), WheelSpinMax);
        float spinRate = spinTarget > wheelSpin ? WheelSpinRise : WheelSpinFall;
        wheelSpin = Mathf.Lerp(wheelSpin, spinTarget, 1f - Mathf.Exp(-spinRate * Time.deltaTime));
        float targetRpm = (speed01 + wheelSpin) / GearTopSpeed(gear);

        // 추가 생성: 스로틀은 피치가 아니라 부하(음량)로 들려준다. 전에는 스로틀을 떼면 rpm을 18% 깎았는데,
        // 기어가 물린 엔진의 rpm은 바퀴에 묶여 있어서 실제로는 떨어지지 않는다 — 클러치가 미끄러지는 소리처럼 들렸다.
        load = Mathf.Lerp(load, throttle, 1f - Mathf.Exp(-LoadResponse * Time.deltaTime));

        // 1단 출발: 클러치가 미끄러지는 동안은 바퀴보다 엔진이 먼저 돈다. 정지에서 스로틀만 당겨도 rpm이 오른다.
        if (gear == 0) targetRpm = Mathf.Max(targetRpm, Mathf.Lerp(idleRpm, launchRpm, load));
        targetRpm = Mathf.Clamp(targetRpm, idleRpm, 1f);

        // MoveTowards가 아니라 Lerp: 변속 순간의 큰 낙차는 빠르게, 작은 변화는 천천히 따라가는
        // 쪽이 실제 엔진 반응에 가깝다.
        rpm = Mathf.Lerp(rpm, targetRpm, 1f - Mathf.Exp(-rpmSmoothing * Time.deltaTime));

        // 타고 있지 않으면 엔진은 꺼져 있다. 세워둔 바이크가 계속 엔진음을 내면 맵 전체가 시끄럽다.
        float target = controller.InputEnabled ? 1f : 0f;
        engineLevel = Mathf.MoveTowards(engineLevel, target, engineFadeSpeed * Time.deltaTime);

        engineSource.pitch = Mathf.Lerp(minPitch, maxPitch, rpm);
        // 수정(11일차): 음량은 부하가 정한다. 스로틀을 감으면 rpm과 상관없이 커지고(공회전 블립 포함), 떼면 rpm에
        // 비례한 크기의 60%로 줄어든다 — 고속 타력 주행도 조용해지진 않지만 "밀고 있다"와 "구르고 있다"가 갈린다.
        float loudness = Mathf.Lerp(rpm * 0.6f, 1f, load);
        // 수정(16일차): 서 있으면 조용히. 사용자 요청 — 바이크가 움직이지 않을 때 나는 소리(공회전음, idleVolume)를 없앤다.
        // 움직이는 정도는 속도(SilentBelowSpeed에서 0, 그 위로 갈수록 1)와 스로틀 부하(load) 중 큰 쪽이다. 그래서 정지에서 W를 누르면
        // 출발하기 전부터 부하로 소리가 살아나고, 멈춰서 스로틀을 떼면 load가 LoadResponse 속도로 줄어 뚝 끊기지 않고 잦아든다.
        float moving = Mathf.Max(load, Mathf.Clamp01(speed / SilentBelowSpeed));
        engineSource.volume = Mathf.Lerp(idleVolume, maxVolume, loudness) * engineLevel * moving * overallVolume;
    }

    // 추가 생성(16일차): 이 속도(m/s, 걷는 빠르기 정도)에서 엔진음이 다 살아난다. 그 아래로 내려갈수록 줄어 정지하면 0.
    private const float SilentBelowSpeed = 2f;

    // 추가 생성: g단으로 rpm 1(레드존)에 닿는 속도(최고속 비율). 1단 firstGearTopSpeed에서 마지막 단 1까지 등비로
    // 늘어서, 고단일수록 단 사이 간격(= 변속 때 rpm 낙차)이 비율로는 같고 속도로는 넓어진다.
    private float GearTopSpeed(int g)
    {
        if (gearCount <= 1) return 1f;
        return firstGearTopSpeed * Mathf.Pow(1f / firstGearTopSpeed, g / (float)(gearCount - 1));
    }

    private void UpdateWind(float speed)
    {
        if (windSource == null || windSource.clip == null) return;

        float range = Mathf.Max(1f, controller.MaxSpeed - windStartSpeed);
        float t = Mathf.Clamp01((speed - windStartSpeed) / range);
        // 바람 소리는 속도에 선형이 아니라 제곱에 가깝게 커진다(항력과 같은 이유).
        windSource.volume = t * t * windMaxVolume * engineLevel * overallVolume;
    }
}
