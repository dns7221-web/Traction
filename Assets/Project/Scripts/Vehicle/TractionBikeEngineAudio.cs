using UnityEngine;

// 엔진 사운드를 3층으로 나눴다 — 회전음 하나에 피치만 입히면 속도는 들리는데 부하가 안 들린다.
//
//   1) 공회전/저부하 루프와 고부하 루프를 스로틀로 크로스페이드한다. 둘 다 피치는 속도로
//      같이 올라가서, "지금 얼마나 빠른가"와 "지금 얼마나 밟았나"가 서로 다른 축으로 들린다.
//   2) 변속 플레이버 — TractionBikeController 주석대로 이 바이크엔 기어박스가 없다("No gearbox
//      here yet"). 그렇다고 속도가 오를 때 소리가 매끈하기만 하면 밋밋해서, 일정 속도 간격을
//      넘길 때마다 원샷을 하나 얹어 단이 끊기는 느낌만 흉내낸다. 실제 기어비 계산은 없다.
//   3) 부스트 훅 — TractionBikeController.OnDriftBoostFired 이벤트를 구독한다. DriftCharge를
//      매 프레임 폴링하지 않는 이유는 필드 옆 주석에 적어뒀다 — Update 실행 순서가 보장되지
//      않아 이미 리셋된 값을 읽을 수 있다.
[RequireComponent(typeof(TractionBikeController))]
public class TractionBikeEngineAudio : MonoBehaviour
{
    [Header("Engine Loop")]
    // AudioClip은 각 AudioSource 자체에 미리 넣어둔다(Loop 체크). 이 스크립트는 볼륨/피치만 만진다.
    [SerializeField] private AudioSource idleSource;
    [SerializeField] private AudioSource revSource;
    [SerializeField] private float minPitch = 0.75f;
    [SerializeField] private float maxPitch = 1.7f;
    [SerializeField] private float idleVolume = 0.5f;
    [SerializeField] private float revVolume = 0.85f;
    // 피치 곡선의 기준 속도(m/s). TractionBikeController의 maxSpeed(기본 30)와 맞춰두면 최고속에서
    // 피치가 정확히 maxPitch에 닿는다 — 물리 쪽 값이 바뀌면 여기도 같이 맞춰야 한다.
    [SerializeField] private float referenceTopSpeed = 30f;
    // 시동 꺼짐(하차) -> 무음으로 갈 때의 페이드 속도. 즉시 끊으면 하차와 동시에 뚝 끊긴 게 들린다.
    [SerializeField] private float silenceFadeSpeed = 3f;

    [Header("Shift Flavor (기어박스 없음 — 청각적 눈속임)")]
    [SerializeField] private AudioSource oneShotSource;
    [SerializeField] private AudioClip shiftClip;
    [SerializeField] private float shiftSpeedInterval = 8f;
    [SerializeField] private float shiftVolume = 0.6f;

    [Header("Boost Whoosh")]
    [SerializeField] private AudioClip boostClip;
    [SerializeField] private float boostMinVolume = 0.4f;
    [SerializeField] private float boostMaxVolume = 1f;

    private TractionBikeController controller;
    private float lastSpeedForShift;

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();

        // Inspector에서 Loop 체크를 빠뜨려도 사운드가 뚝뚝 끊기지 않게 코드에서도 강제한다.
        if (idleSource != null) idleSource.loop = true;
        if (revSource != null) revSource.loop = true;
    }

    private void OnEnable()
    {
        controller.OnDriftBoostFired += HandleDriftBoostFired;
    }

    private void OnDisable()
    {
        controller.OnDriftBoostFired -= HandleDriftBoostFired;
    }

    private void Update()
    {
        bool riding = controller.InputEnabled;
        float speed = Mathf.Abs(controller.ForwardSpeed);

        if (!riding)
        {
            // 세워둔 바이크마다 엔진 소리가 나면 안 된다 — 시동이 꺼졌다고 보고 서서히 무음으로.
            FadeToSilence();
            lastSpeedForShift = speed;
            return;
        }

        float speedFraction = Mathf.Clamp01(speed / referenceTopSpeed);
        float pitch = Mathf.Lerp(minPitch, maxPitch, speedFraction);

        // 스로틀을 안 밟아도(관성으로 굴러가는 중) 속도가 있으면 회전음이 유지돼야 하므로,
        // 부하 블렌드는 스로틀과 속도 중 큰 쪽을 따른다. 둘 다 0에 가까우면 공회전만 남는다.
        float throttleMagnitude = Mathf.Abs(controller.Throttle);
        float revBlend = Mathf.Clamp01(Mathf.Max(throttleMagnitude, speedFraction * 0.6f));

        ApplyLoop(idleSource, pitch, idleVolume * (1f - revBlend));
        ApplyLoop(revSource, pitch, revVolume * revBlend);

        CheckShiftFlavor(speed);
        lastSpeedForShift = speed;
    }

    private static void ApplyLoop(AudioSource source, float pitch, float volume)
    {
        if (source == null) return;
        source.pitch = pitch;
        source.volume = volume;
        if (!source.isPlaying) source.Play();
    }

    private void FadeToSilence()
    {
        if (idleSource != null) idleSource.volume = Mathf.MoveTowards(idleSource.volume, 0f, silenceFadeSpeed * Time.deltaTime);
        if (revSource != null) revSource.volume = Mathf.MoveTowards(revSource.volume, 0f, silenceFadeSpeed * Time.deltaTime);
    }

    // speed / shiftSpeedInterval의 정수부가 바뀌는 순간마다 한 번 — 오르든 내리든 그 경계를
    // 지날 때마다 울린다. 실제 기어비는 없으므로 순수하게 청각적인 단절감만 준다.
    private void CheckShiftFlavor(float speed)
    {
        if (oneShotSource == null || shiftClip == null) return;

        int currentStep = Mathf.FloorToInt(speed / shiftSpeedInterval);
        int lastStep = Mathf.FloorToInt(lastSpeedForShift / shiftSpeedInterval);
        if (currentStep != lastStep && speed > 1f)
        {
            oneShotSource.pitch = Random.Range(0.95f, 1.05f);
            oneShotSource.PlayOneShot(shiftClip, shiftVolume);
        }
    }

    // charge(0~1)가 클수록 더 크고 살짝 더 높게 — 살짝 스친 부스트와 완충 부스트가 같은 소리면
    // 게이지를 채울 이유가 청각적으로는 사라진다.
    private void HandleDriftBoostFired(float charge)
    {
        if (oneShotSource == null || boostClip == null) return;

        oneShotSource.pitch = Mathf.Lerp(0.9f, 1.25f, charge);
        oneShotSource.PlayOneShot(boostClip, Mathf.Lerp(boostMinVolume, boostMaxVolume, charge));
    }
}
