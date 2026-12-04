using UnityEngine;

// 추가 생성(21일차): 달리는 동안 계속 나는 소리 — 바람, 아스팔트 타이어 끼익, 흙길 자갈 쓸림.
//
// 왜 이렇게 짰는가:
//   - 셋 다 반복(loop) AudioSource 하나씩을 켜 두고 크기·높낮이만 물리값으로 움직인다. 한 번씩 트는 소리로는 "계속 미끄러지는 중"을
//     이음매 없이 낼 수 없다.
//   - 타이어 소리의 크기는 TractionSlipEffects.SlipIntensity(마찰 곡선의 한계 extremumSlip을 넘은 정도 0~1)를 그대로 쓴다.
//     화면의 스키드 자국·연기와 같은 기준이라 "자국이 생기는 순간 소리도 난다"가 맞는다. 노면 비율(TractionSurfaceGrip의
//     Asphalt 가중치)로 아스팔트 끼익과 흙길 쓸림을 나눈다. 흙길은 미끄러지지 않아도 굴러가는 자갈 소리를 조금 낸다(노면이 바뀐 걸 귀로 알게).
//   - 바람은 녹음 파일 대신 잡음 반복 + 유니티 내장 AudioLowPassFilter로 만든다. 속도가 오를수록 필터 기준 주파수가 올라가
//     "우웅"에서 "쏴아"로 밝아지고 커진다. 녹음한 바람은 한 속도의 소리라 속도를 따라 음색이 바뀌지 않는다.
//     두 바퀴가 다 뜨면 더 크고 낮게 + 7 Hz 펄럭임(헬멧에 부딪히는 바람)을 섞어 체공이 귀로 들리게 한다.
//   - 돌풍은 Mathf.PerlinNoise(부드럽게 이어지는 내장 잡음)로 크기를 천천히 흔든다.
//   - TractionImpactAudio.Prepare()가 직접 타는 판에서만 붙인다 — 자동 시험은 조용히 돈다.
[RequireComponent(typeof(Rigidbody))]
public class TractionBikeRideAudio : MonoBehaviour
{
    // 소리 녹음기(TractionAudioRecorder)가 읽는 지금 크기(0~1).
    public static float WindLevel { get; private set; }
    public static float SkidLevel { get; private set; }
    public static float DirtLevel { get; private set; }

    // 바람: 20 km/h 아래는 없음, 160 km/h에서 최대. 필터 기준 주파수 250 Hz(느림) ~ 1800 Hz(160 km/h).
    private const float WindStartKmh = 20f;
    private const float WindFullKmh = 160f;
    private const float WindVolume = 0.7f;
    private const float WindCutoffLow = 250f;
    private const float WindCutoffHigh = 1800f;
    private const float WindResonanceQ = 1.2f;
    // 떠 있을 때: 크기 1.3배, 기준 주파수 0.7배(더 낮고 묵직하게), 7 Hz 펄럭임 ±25%.
    private const float AirGain = 1.3f;
    private const float AirCutoff = 0.7f;
    private const float BuffetHz = 7f;
    private const float BuffetDepth = 0.25f;
    // 돌풍: 0.6 Hz로 크기를 0.55~1 사이에서 흔든다.
    private const float GustHz = 0.6f;
    private const float GustDepth = 0.45f;

    // 타이어: 3 m/s 아래는 미끄러져도 소리 없음(서서 바퀴만 도는 순간 등). 커질 때 0.05초, 작아질 때 0.12초.
    private const float TireMinSpeed = 3f;
    private const float TireAttack = 0.05f;
    private const float TireRelease = 0.12f;
    private const float SkidVolume = 0.8f;
    private const float DirtVolume = 0.9f;
    // 흙길을 미끄러지지 않고 굴러갈 때의 자갈 소리 몫(속도 30 m/s에서 이만큼).
    private const float DirtRollShare = 0.25f;

    private TractionBikeController bike;
    private TractionSurfaceGrip surfaceGrip;
    private Rigidbody body;
    private AudioSource wind;
    private AudioLowPassFilter windFilter;
    private AudioSource skid;
    private AudioSource dirt;
    private float gustSeed;

    private void Awake()
    {
        bike = GetComponent<TractionBikeController>();
        surfaceGrip = GetComponent<TractionSurfaceGrip>();
        body = GetComponent<Rigidbody>();
        gustSeed = Random.Range(0f, 100f);

        // 바람은 타는 사람 귀에 들리는 소리라 2D(spatialBlend 0)로, 타이어는 바퀴 쪽에서 나는 3D 소리로.
        wind = CreateLoop("WindLoop", "Sfx/Ride/WindNoise", 0f);
        if (wind != null)
        {
            windFilter = wind.gameObject.AddComponent<AudioLowPassFilter>();
            windFilter.lowpassResonanceQ = WindResonanceQ;
            windFilter.cutoffFrequency = WindCutoffLow;
        }
        skid = CreateLoop("TireSkidLoop", "Sfx/Ride/TireSkid", 1f);
        dirt = CreateLoop("DirtSlideLoop", "Sfx/Ride/DirtSlide", 1f);
    }

    private void OnDestroy()
    {
        WindLevel = SkidLevel = DirtLevel = 0f;
    }

    // 렌더 프레임마다: 물리 결과(속도·접지·미끄럼)를 읽어 소리만 바꾼다. 힘을 주지 않으므로 FixedUpdate일 필요가 없다.
    private void Update()
    {
        if (bike == null) return;
        // 소리 설정 창으로 멈춘 동안(timeScale 0)에는 다 끈다 — AudioSource는 timeScale과 상관없이 계속 울린다.
        bool running = Time.timeScale > 0f;
        float speed = body.linearVelocity.magnitude;

        UpdateWind(running, speed);
        UpdateTires(running, speed);
    }

    private void UpdateWind(bool running, float speed)
    {
        if (wind == null) return;
        float kmh = speed * 3.6f;
        float speed01 = Mathf.Clamp01((kmh - WindStartKmh) / (WindFullKmh - WindStartKmh));
        bool airborne = !bike.IsGrounded;

        float gust = 1f - GustDepth + GustDepth * Mathf.PerlinNoise(Time.time * GustHz, gustSeed);
        float volume = Mathf.Pow(speed01, 1.5f) * WindVolume * gust;
        float cutoff = WindCutoffLow + (WindCutoffHigh - WindCutoffLow) * Mathf.Pow(Mathf.Clamp01(kmh / WindFullKmh), 1.3f);
        if (airborne)
        {
            volume *= AirGain * (1f + BuffetDepth * Mathf.Sin(2f * Mathf.PI * BuffetHz * Time.time));
            cutoff *= AirCutoff;
        }
        if (!running) volume = 0f;

        wind.volume = volume;
        wind.pitch = 0.9f + 0.25f * speed01;
        windFilter.cutoffFrequency = cutoff;
        SetPlaying(wind, volume);
        WindLevel = volume;
    }

    private void UpdateTires(bool running, float speed)
    {
        float skidTarget = 0f;
        float dirtTarget = 0f;
        if (running && speed >= TireMinSpeed)
        {
            float roll = DirtRollShare * Mathf.Clamp01(speed / 30f);
            Wheel(bike.FrontWheel, surfaceGrip != null ? surfaceGrip.FrontSurface : default, roll, ref skidTarget, ref dirtTarget);
            Wheel(bike.RearWheel, surfaceGrip != null ? surfaceGrip.RearSurface : default, roll, ref skidTarget, ref dirtTarget);
        }

        if (skid != null)
        {
            skid.volume = Fade(skid.volume, skidTarget * SkidVolume);
            skid.pitch = 0.9f + 0.2f * skidTarget;
            SetPlaying(skid, skid.volume);
            SkidLevel = skid.volume;
        }
        if (dirt != null)
        {
            dirt.volume = Fade(dirt.volume, dirtTarget * DirtVolume);
            dirt.pitch = 0.85f + 0.3f * Mathf.Clamp01(speed / 30f);
            SetPlaying(dirt, dirt.volume);
            DirtLevel = dirt.volume;
        }
    }

    // 바퀴 하나: 미끄러짐을 노면 비율로 나눠 아스팔트 끼익·흙길 쓸림 목표 크기에 더한다(두 바퀴 중 큰 쪽).
    private static void Wheel(WheelCollider wheel, TractionSurfaceWeights surface, float roll, ref float skidTarget, ref float dirtTarget)
    {
        if (wheel == null || !wheel.GetGroundHit(out WheelHit hit)) return;
        float slip = TractionSlipEffects.SlipIntensity(wheel, hit);
        // 노면 그립 컴포넌트가 없으면(default) Asphalt가 0으로 오므로 아스팔트로 본다.
        float asphalt = surface.Asphalt + surface.Dirt + surface.Gravel + surface.Offroad > 0f ? surface.Asphalt : 1f;
        float loose = Mathf.Clamp01(1f - asphalt);
        skidTarget = Mathf.Max(skidTarget, slip * (1f - loose));
        dirtTarget = Mathf.Max(dirtTarget, loose * Mathf.Clamp01(roll + (1f - DirtRollShare) * slip));
    }

    // 커질 때는 빠르게, 작아질 때는 조금 천천히(한계 근처에서 미끄러짐이 들락날락해도 소리가 끊겨 들리지 않게). 실제 시간 기준.
    private static float Fade(float current, float target)
    {
        float time = target > current ? TireAttack : TireRelease;
        return Mathf.MoveTowards(current, target, Time.unscaledDeltaTime / time);
    }

    // 크기가 0이면 멈추고(소리 자리 아끼기), 다시 커지면 반복 소리 안의 아무 곳에서 시작한다(매번 같은 첫머리가 들리지 않게).
    private static void SetPlaying(AudioSource source, float volume)
    {
        if (volume > 0.001f && !source.isPlaying)
        {
            source.Play();
            source.time = Random.Range(0f, source.clip.length * 0.9f);
        }
        else if (volume <= 0.001f && source.isPlaying)
        {
            source.Stop();
        }
    }

    // 반복 소리원 하나. 바이크에 붙어 같이 움직이고 효과음 믹서 그룹으로 보낸다(소리 설정 창의 효과음 슬라이더가 먹게).
    private AudioSource CreateLoop(string objectName, string resource, float spatialBlend)
    {
        AudioClip clip = Resources.Load<AudioClip>(resource);
        if (clip == null) return null;
        GameObject go = new GameObject(objectName);
        go.transform.SetParent(transform, false);
        AudioSource source = go.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.playOnAwake = false;
        source.volume = 0f;
        source.spatialBlend = spatialBlend;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = 10f;
        source.maxDistance = 200f;
        // 충돌음과 같이 도플러는 끈다(빠르게 따라가는 카메라 때문에 높낮이가 출렁인다).
        source.dopplerLevel = 0f;
        source.priority = 64;
        TractionSoundSettings.Route(source, TractionSoundSettings.Channel.Sfx);
        return source;
    }
}
