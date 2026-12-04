using System.Collections.Generic;
using UnityEngine;

// 추가 생성(21일차): 바이크 몸이 무언가에 닿을 때 나는 소리 — 착지 쿵, 벽 긁힘(반복), 출렁다리 판자 덜컥·삐걱.
//
// 왜 이렇게 짰는가:
//   - 바퀴는 WheelCollider(레이캐스트)라서 땅에 닿아도 OnCollisionEnter가 오지 않는다. 그래서 물리 스텝마다 바퀴 접지
//     (isGrounded·GetGroundHit)를 보고 "두 바퀴가 다 떠 있다가 닿는 순간"(착지)과 "밟은 것이 출렁다리 판자인 동안"을 직접 가린다.
//   - 착지·판자 소리는 한 번씩 나는 소리라 TractionImpactAudio(소리원 풀·음 수 제한·듣는 쪽 크기 어림)를 그대로 쓴다.
//   - 벽 긁힘은 닿아 있는 동안 계속 나야 하므로 바이크에 붙인 반복(loop) AudioSource 하나의 크기만 올리고 내린다.
//     닿을 때마다 새로 틀면 이음매가 끊겨 "탁탁" 끊어 들린다. 긁는지는 TractionBarrierScrape.IsScraping(이번 스텝에 울타리와 닿았는지)을 읽는다.
//   - 크기는 물리값으로 정한다: 착지는 땅으로 박히는 속도(노면 법선 방향), 긁힘·판자는 바이크 속도, 삐걱은 밟은 판자가 출렁이는 속도.
//   - TractionImpactAudio.Prepare()가 직접 타는 판에서만 붙인다 — 자동 시험은 조용히 돈다.
[RequireComponent(typeof(Rigidbody))]
public class TractionBikeContactAudio : MonoBehaviour
{
    // 착지: 두 바퀴가 다 뜬 채로 이 시간보다 오래 있었던 뒤 닿아야 착지로 본다(요철·연석에서 잠깐 뜨는 것은 빼려고).
    private const float MinAirTime = 0.2f;
    // 착지 세기 0~1: 땅으로 박히는 속도가 1.5 m/s 아래면 소리 없음, 8 m/s에서 최대(협곡 점프 착지가 대략 이 정도).
    private const float LandSoftSpeed = 1.5f;
    private const float LandHardSpeed = 8f;

    // 벽 긁힘 반복 소리: 닿으면 0.04초 만에 커지고, 떨어지면 0.15초에 걸쳐 작아진다(스텝마다 닿았다 떨어졌다 해도 끊겨 들리지 않게).
    private const float ScrapeAttack = 0.04f;
    private const float ScrapeRelease = 0.15f;
    private const float ScrapeVolume = 0.9f;
    private const float ScrapeMinDistance = 10f;

    // 출렁다리: 덜컥 소리(1.2초 안에 여러 번 덜컥이는 소리)를 이 간격마다 겹쳐 틀어 "덜컥덜컥"이 이어지게 한다.
    //   판자 하나 넘을 때마다 틀면(0.5 m 판자 · 100 km/h = 1초에 50번) 12음이 금방 차고 소리가 뭉개진다.
    private const float KnockInterval = 0.45f;
    // 삐걱은 밟은 판자가 위아래로 이 속도(m/s)보다 빠르게 출렁일 때만, 0.7~1.3초에 한 번.
    private const float CreakPlankSpeed = 0.4f;
    private const float CreakMinGap = 0.7f;
    private const float CreakMaxGap = 1.3f;
    // 바퀴 밑 콜라이더가 판자인지 기억해 두는 표. 다시 서기 때마다 다리를 새로 지으므로 너무 커지면 비운다.
    private const int PlankCacheLimit = 512;

    private TractionBikeController bike;
    private TractionBarrierScrape scrape;
    private Rigidbody body;
    private AudioSource scrapeSource;

    private float airTime;
    // 지난 물리 스텝 직전의 속도 — 착지를 알아챈 스텝에는 이미 서스펜션이 속도를 줄이기 시작했으므로 공중에서의 속도를 쓴다.
    private Vector3 preVelocity;
    private float nextKnock;
    private float nextCreak;
    private readonly Dictionary<Collider, bool> plankCache = new Dictionary<Collider, bool>();

    private void Awake()
    {
        bike = GetComponent<TractionBikeController>();
        body = GetComponent<Rigidbody>();
        AudioClip loop = Resources.Load<AudioClip>("Sfx/Scrape/ScrapeLoop");
        if (loop != null) scrapeSource = CreateScrapeSource(loop);
    }

    // 물리 스텝 직전. 바퀴 접지는 직전 물리 스텝의 결과다.
    private void FixedUpdate()
    {
        if (bike == null) return;

        if (!bike.IsGrounded)
        {
            airTime += Time.fixedDeltaTime;
        }
        else
        {
            if (airTime >= MinAirTime) PlayLanding();
            airTime = 0f;
            PlayBridge();
        }
        preVelocity = body.linearVelocity;
    }

    // 벽 긁힘 반복 소리의 크기·높낮이를 매 프레임 맞춘다.
    private void Update()
    {
        if (scrapeSource == null) return;
        // 울타리 처리(TractionBarrierScrape)는 레이스 디렉터가 나중에 붙일 수 있어서 없으면 다시 찾는다.
        if (scrape == null) scrape = GetComponent<TractionBarrierScrape>();

        float speed = body.linearVelocity.magnitude;
        float speed01 = Mathf.InverseLerp(2f, 30f, speed);
        // 소리 설정 창으로 멈춘 동안(timeScale 0)에는 IsScraping이 멈춘 그대로 참으로 남으므로 끈다. 사고 연출 중(Suppressed)도 끈다.
        bool scraping = Time.timeScale > 0f && scrape != null && scrape.IsScraping && !scrape.Suppressed && speed > 1f;
        float target = scraping ? ScrapeVolume * Mathf.Lerp(0.35f, 1f, speed01) : 0f;
        float fadeTime = target > scrapeSource.volume ? ScrapeAttack : ScrapeRelease;
        // 멈춘 동안에도 꺼지도록 실제 시간으로 움직인다.
        scrapeSource.volume = Mathf.MoveTowards(scrapeSource.volume, target, Time.unscaledDeltaTime / fadeTime);
        scrapeSource.pitch = Mathf.Lerp(0.85f, 1.15f, speed01);

        if (target > 0f && !scrapeSource.isPlaying)
        {
            // 매번 같은 곳부터 시작하면 짧게 긁을 때마다 똑같이 들린다 — 반복 소리 안의 아무 곳에서 시작한다.
            scrapeSource.Play();
            scrapeSource.time = Random.Range(0f, scrapeSource.clip.length * 0.9f);
        }
        else if (scrapeSource.volume <= 0f && scrapeSource.isPlaying)
        {
            scrapeSource.Stop();
        }
    }

    // 착지 쿵: 땅으로 박히는 속도(노면 법선 쪽)로 크기를 정한다. 세게 박을수록 조금 낮게.
    private void PlayLanding()
    {
        Vector3 normal = Vector3.up;
        Vector3 point = transform.position;
        if (TryGroundHit(out WheelHit hit))
        {
            normal = hit.normal;
            point = hit.point;
        }
        float into = -Vector3.Dot(preVelocity, normal);
        if (into < LandSoftSpeed) return;

        float strength = Mathf.InverseLerp(LandSoftSpeed, LandHardSpeed, into);
        float pitch = Mathf.Lerp(1.05f, 0.9f, strength) * Random.Range(0.97f, 1.03f);
        TractionImpactAudio.Play(TractionImpactAudio.Kind.Land, point, strength, pitch);
    }

    // 출렁다리: 바퀴가 판자 위면 덜컥(바이크 속도로 크기), 밟은 판자가 출렁이면 가끔 삐걱(판자 속도로 크기).
    private void PlayBridge()
    {
        if (!TryGroundHit(out WheelHit hit) || !IsPlank(hit.collider)) return;

        float speed = body.linearVelocity.magnitude;
        if (speed > 2f && Time.fixedTime >= nextKnock)
        {
            float strength = Mathf.InverseLerp(2f, 30f, speed);
            TractionImpactAudio.Play(TractionImpactAudio.Kind.BridgeKnock, hit.point, strength, Random.Range(0.92f, 1.08f));
            nextKnock = Time.fixedTime + KnockInterval * Random.Range(0.8f, 1.2f);
        }

        Rigidbody plank = hit.collider.attachedRigidbody;
        float plankSpeed = plank != null ? Mathf.Abs(plank.linearVelocity.y) : 0f;
        if (plankSpeed > CreakPlankSpeed && Time.fixedTime >= nextCreak)
        {
            float strength = Mathf.InverseLerp(CreakPlankSpeed, 3f, plankSpeed);
            TractionImpactAudio.Play(TractionImpactAudio.Kind.BridgeCreak, plank.position, strength, Random.Range(0.9f, 1.1f));
            nextCreak = Time.fixedTime + Random.Range(CreakMinGap, CreakMaxGap);
        }
    }

    // 닿은 바퀴의 접지 정보(뒷바퀴 먼저 — 착지는 보통 뒷바퀴부터).
    private bool TryGroundHit(out WheelHit hit)
    {
        hit = default;
        if (bike.RearWheel != null && bike.RearWheel.GetGroundHit(out hit)) return true;
        return bike.FrontWheel != null && bike.FrontWheel.GetGroundHit(out hit);
    }

    // 출렁다리 판자인지: 움직이는 강체이고 이름이 TractionBridgeTest.PlankName. 콜라이더마다 한 번만 가리고 기억한다.
    private bool IsPlank(Collider collider)
    {
        if (collider == null) return false;
        if (!plankCache.TryGetValue(collider, out bool plank))
        {
            if (plankCache.Count >= PlankCacheLimit) plankCache.Clear();
            plank = collider.attachedRigidbody != null && collider.gameObject.name == TractionBridgeTest.PlankName;
            plankCache[collider] = plank;
        }
        return plank;
    }

    // 벽 긁힘 반복 소리원. 바이크에 붙어 같이 움직이고, 효과음 믹서 그룹으로 보낸다(소리 설정 창의 효과음 슬라이더가 먹게).
    private AudioSource CreateScrapeSource(AudioClip clip)
    {
        GameObject go = new GameObject("ScrapeLoop");
        go.transform.SetParent(transform, false);
        AudioSource source = go.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.playOnAwake = false;
        source.volume = 0f;
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = ScrapeMinDistance;
        source.maxDistance = 200f;
        // 충돌음과 같이 도플러는 끈다(빠르게 따라가는 카메라 때문에 높낮이가 출렁인다).
        source.dopplerLevel = 0f;
        source.priority = 64;
        TractionSoundSettings.Route(source, TractionSoundSettings.Channel.Sfx);
        return source;
    }
}
