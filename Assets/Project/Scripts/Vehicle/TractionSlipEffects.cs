using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
// UnityEngine.Rendering 전체를 using하면 URP 코어의 Rendering.ObjectPool과 Pool.ObjectPool이 겹쳐
// 이름이 모호해진다. 필요한 타입 하나만 별칭으로 가져온다.
using ShadowCastingMode = UnityEngine.Rendering.ShadowCastingMode;

// 추가 생성: 타이어가 미끄러지는 순간을 화면에 남긴다. 노면에는 스키드마크, 공중에는 연기와 흙먼지.
//
// 왜 필요한가: 노면 그립(TractionSurfaceGrip)이 물리적으로 맞게 동작해도, 영상에서는 그게 F3의
// 숫자로만 보인다. 보는 사람이 짧은 영상에서 "여기서 그립을 잃었다"를 읽으려면 바퀴 밑에 흔적이
// 남아야 한다.
//
// 언제 "미끄러졌다"고 보는가: WheelCollider 마찰 곡선의 extremumSlip은 최대 그립이 나오는 슬립이다.
// 그 지점을 넘으면 슬립이 늘수록 오히려 그립이 줄어든다. 타이어가 노면을 붙잡지 못하고 끌려가는
// 구간이다. 자국과 연기를 그 구간에서만 내므로, 화면에 남은 흔적이 곧 "마찰 한계를 넘었다"는 뜻이
// 된다. 임의의 임계값 대신 타이어 모델 자체의 값을 기준으로 삼은 이유다.
//
// 흙·자갈은 미끄러지지 않아도 굴러가기만 하면 먼지가 인다. 그래서 먼지는 슬립과 별개로 노면 재질과
// 속도에 비례해서도 낸다. 런오프에 들어간 순간이 화면에서 바로 구분된다.
[RequireComponent(typeof(TractionBikeController))]
[DisallowMultipleComponent]
public class TractionSlipEffects : MonoBehaviour
{
    [Header("재질 (비워두면 실행 시 자동 생성)")]
    [Tooltip("스키드마크 재질. 비워두면 Sprites/Default로 만든다.")]
    [SerializeField] private Material skidMaterial;
    [Tooltip("연기·먼지 재질. 비워두면 Sprites/Default + 부드러운 원 텍스처로 만든다.")]
    [SerializeField] private Material particleMaterial;

    [Header("스키드마크")]
    [Tooltip("자국 폭(m). 바이크 타이어가 노면에 닿는 폭.")]
    [SerializeField] private float skidWidth = 0.14f;
    [Tooltip("자국이 남아 있는 시간(초). 오래된 쪽부터 서서히 사라진다.")]
    [SerializeField] private float skidLifetime = 12f;
    [Tooltip("이만큼 넘게 미끄러져야 자국을 새로 시작한다. 한계 근처에서 자국이 깜빡이며 끊기는 걸 막는 여유값.")]
    [SerializeField, Range(0f, 0.5f)] private float skidStartIntensity = 0.1f;
    [SerializeField] private Color asphaltSkidColor = new Color(0.08f, 0.08f, 0.08f, 0.85f);
    [SerializeField] private Color looseSkidColor = new Color(0.22f, 0.16f, 0.1f, 0.75f);

    [Header("연기 / 흙먼지")]
    [Tooltip("완전히 미끄러질 때 바퀴 하나가 초당 내는 입자 수.")]
    [SerializeField] private float maxSlipParticleRate = 60f;
    [Tooltip("흙·자갈 위를 그냥 굴러가기만 해도 이는 먼지. 30 m/s 기준 초당 입자 수.")]
    [SerializeField] private float looseRollingDustRate = 25f;
    [SerializeField] private Color tyreSmokeColor = new Color(0.92f, 0.92f, 0.92f, 0.45f);
    [SerializeField] private Color dustColor = new Color(0.62f, 0.5f, 0.36f, 0.6f);

    // 자국을 노면보다 살짝 띄운다. 딱 붙이면 지형과 깊이값이 겹쳐 자국이 깜빡인다(z-fighting).
    private const float SkidLift = 0.02f;
    // 한 프레임에 접지점이 이만큼 넘게 움직였으면 리스폰 같은 순간이동으로 본다. 그대로 이어 그리면
    // 맵을 가로지르는 직선 자국이 생긴다.
    private const float TeleportDistance = 5f;
    // 이보다 느리면 슬립 값이 의미 없이 튄다(정지 직전 WheelCollider 슬립은 분모가 0에 가깝다).
    private const float MinEffectSpeed = 2f;
    // 흙먼지 양을 이 속도 기준으로 정규화한다.
    private const float DustReferenceSpeed = 30f;

    // 바퀴 하나의 이펙트 상태.
    private class WheelFx
    {
        public WheelCollider Wheel;
        public TrailRenderer ActiveTrail;  // 지금 그리고 있는 자국. 미끄러지지 않을 때는 null.
        public Vector3 LastContact;
        public float EmitAccumulator;      // 프레임당 입자 수가 소수라서 누적했다가 정수만큼 뿜는다.
    }

    private TractionBikeController controller;
    private TractionSurfaceGrip surfaceGrip;
    private Rigidbody body;
    private WheelFx front;
    private WheelFx rear;

    // 자국과 입자는 바이크가 아니라 월드에 남아야 하므로 바이크 밖의 루트 오브젝트 아래에 둔다.
    private Transform effectsRoot;
    private ParticleSystem particles;

    // 스키드마크는 미끄러질 때마다 새 TrailRenderer가 필요하다. 하나를 껐다 켜며 재사용하면 끊긴 두
    // 지점이 직선으로 이어지기 때문이다. 매번 생성/파괴하면 GC가 쌓이므로 유니티 내장 ObjectPool로 돌린다.
    private ObjectPool<TrailRenderer> trailPool;
    // 그리기를 멈춘 자국. 수명이 다 지나 완전히 사라지면 풀로 돌려보낸다. 수명이 전부 같으므로
    // 먼저 멈춘 자국이 먼저 사라진다 — 큐 앞만 보면 된다.
    private readonly Queue<(TrailRenderer trail, float releaseAt)> fadingTrails = new Queue<(TrailRenderer, float)>();

    // 이 컴포넌트가 직접 만든 리소스. 인스펙터에서 받은 재질은 남의 것이라 파괴하면 안 된다.
    private Material ownedSkidMaterial;
    private Material ownedParticleMaterial;
    private Texture2D ownedParticleTexture;

    private void Awake()
    {
        controller = GetComponent<TractionBikeController>();
        surfaceGrip = GetComponent<TractionSurfaceGrip>();
        body = GetComponent<Rigidbody>();
        front = new WheelFx { Wheel = controller.FrontWheel };
        rear = new WheelFx { Wheel = controller.RearWheel };

        if (skidMaterial == null)
        {
            ownedSkidMaterial = CreateDefaultMaterial("SkidMark (auto)", null);
            skidMaterial = ownedSkidMaterial;
        }
        if (particleMaterial == null)
        {
            ownedParticleTexture = CreateSoftCircle(64);
            ownedParticleMaterial = CreateDefaultMaterial("SlipParticle (auto)", ownedParticleTexture);
            particleMaterial = ownedParticleMaterial;
        }

        effectsRoot = new GameObject($"SlipEffects ({name})").transform;
        particles = CreateParticles();
        trailPool = new ObjectPool<TrailRenderer>(
            CreateTrail,
            trail => trail.gameObject.SetActive(true),
            trail =>
            {
                trail.emitting = false;
                trail.Clear();
                trail.gameObject.SetActive(false);
            },
            // 수정: 이미 파괴된 트레일이면 건너뛴다. 유니티의 == null은 파괴된 오브젝트도 null로 본다.
            trail =>
            {
                if (trail != null) Destroy(trail.gameObject);
            },
            collectionCheck: false,
            defaultCapacity: 8,
            maxSize: 32);
    }

    // 컴포넌트를 끄면 그리던 자국을 끊는다. 이미 남은 자국은 그대로 둔다.
    private void OnDisable()
    {
        if (front != null) EndSkid(front);
        if (rear != null) EndSkid(rear);
    }

    // 수정: 풀을 Dispose하지 않는다. 플레이를 끄면 씬의 오브젝트가 정해지지 않은 순서로 파괴되는데,
    // effectsRoot(바이크 밖의 별도 루트)가 바이크보다 먼저 파괴되면 풀 안의 트레일도 이미 사라진 상태다.
    // 그때 Dispose가 트레일마다 Destroy를 부르면서 파괴된 오브젝트에 접근해 MissingReferenceException이 났다.
    // 트레일은 전부 effectsRoot의 자식이므로 루트 하나만 파괴하면 풀에 있던 것과 그리던 것이 같이 정리된다.
    private void OnDestroy()
    {
        if (effectsRoot != null) Destroy(effectsRoot.gameObject);
        if (ownedSkidMaterial != null) Destroy(ownedSkidMaterial);
        if (ownedParticleMaterial != null) Destroy(ownedParticleMaterial);
        if (ownedParticleTexture != null) Destroy(ownedParticleTexture);
    }

    // 물리 결과가 확정된 뒤 화면용 처리만 한다. 이펙트는 힘을 주지 않으므로 FixedUpdate일 필요가 없고,
    // 렌더 프레임마다 돌아야 자국이 끊김 없이 그려진다.
    private void LateUpdate()
    {
        UpdateWheel(front, surfaceGrip != null ? surfaceGrip.FrontSurface : AsphaltOnly());
        UpdateWheel(rear, surfaceGrip != null ? surfaceGrip.RearSurface : AsphaltOnly());
        ReleaseFadedTrails();
    }

    // 노면 그립 컴포넌트가 없을 때는 전부 아스팔트로 본다(흰 연기, 검은 자국).
    private static TractionSurfaceWeights AsphaltOnly()
    {
        return new TractionSurfaceWeights { Asphalt = 1f };
    }

    private void UpdateWheel(WheelFx fx, TractionSurfaceWeights surface)
    {
        if (fx.Wheel == null) return;

        // 공중에 뜨면 자국이 끊긴다. 점프 구간에서 자국이 끊겼다 착지 지점부터 다시 시작하는 게
        // 화면에서 그대로 보인다.
        if (!fx.Wheel.GetGroundHit(out WheelHit hit))
        {
            EndSkid(fx);
            fx.EmitAccumulator = 0f;
            return;
        }

        float speed = body != null ? body.linearVelocity.magnitude : 0f;
        float slip = speed >= MinEffectSpeed ? SlipIntensity(fx.Wheel, hit) : 0f;
        // 흙·자갈·지형의 비율. 1이면 완전히 무른 노면.
        float loose = Mathf.Clamp01(1f - surface.Asphalt);
        Vector3 contact = hit.point + hit.normal * SkidLift;

        if (fx.ActiveTrail != null && (contact - fx.LastContact).sqrMagnitude > TeleportDistance * TeleportDistance)
        {
            EndSkid(fx);
        }

        // 시작은 skidStartIntensity를 넘어야, 끝은 한계 안쪽으로 완전히 돌아와야(0) 한다.
        // 시작과 끝 기준을 다르게 둬서 한계 근처에서 자국이 짧게 끊겼다 이어지는 걸 막는다.
        if (fx.ActiveTrail == null && slip > skidStartIntensity)
        {
            BeginSkid(fx, contact, hit.normal, loose);
        }
        else if (fx.ActiveTrail != null && slip <= 0f)
        {
            EndSkid(fx);
        }

        if (fx.ActiveTrail != null)
        {
            // 위치만 따라간다. 방향은 시작할 때의 노면 방향으로 고정한다 — TransformZ 정렬은 트레일 전체가
            // 현재 회전을 따르므로, 매 프레임 바꾸면 이미 그린 자국까지 같이 기울어진다.
            fx.ActiveTrail.transform.position = contact;
        }
        fx.LastContact = contact;

        // 입자 = 미끄러짐에 비례하는 연기/먼지 + 무른 노면을 굴러가며 이는 먼지.
        float rate = slip * maxSlipParticleRate
                     + loose * looseRollingDustRate * Mathf.Clamp01(speed / DustReferenceSpeed);
        fx.EmitAccumulator += rate * Time.deltaTime;
        int count = (int)fx.EmitAccumulator;
        if (count > 0)
        {
            fx.EmitAccumulator -= count;
            Emit(contact, hit.normal, count, loose);
        }
    }

    // 마찰 한계(extremumSlip)를 넘어선 정도를 0~1로 돌려준다. 0이면 그립 안쪽, 1이면 마찰 곡선이
    // 바닥(asymptoteSlip)까지 내려간 완전한 미끄러짐. 옆미끄러짐(코너)과 앞뒤 미끄러짐(휠스핀·락) 중
    // 큰 쪽을 쓴다. 노면 그립이 바꾸는 건 stiffness뿐이라 extremumSlip은 재질과 상관없이 같다.
    // 수정(21일차): public으로 — 타이어 소리(TractionBikeRideAudio)가 자국·연기와 같은 기준으로 미끄러짐을 읽는다.
    public static float SlipIntensity(WheelCollider wheel, WheelHit hit)
    {
        WheelFrictionCurve sideways = wheel.sidewaysFriction;
        WheelFrictionCurve forward = wheel.forwardFriction;
        float sidewaysOver = Mathf.InverseLerp(sideways.extremumSlip, sideways.asymptoteSlip, Mathf.Abs(hit.sidewaysSlip));
        float forwardOver = Mathf.InverseLerp(forward.extremumSlip, forward.asymptoteSlip, Mathf.Abs(hit.forwardSlip));
        return Mathf.Max(sidewaysOver, forwardOver);
    }

    private void BeginSkid(WheelFx fx, Vector3 contact, Vector3 normal, float loose)
    {
        TrailRenderer trail = trailPool.Get();
        // TransformZ 정렬: 트레일 면이 Transform의 Z축을 바라본다. Z를 노면 법선에 맞추면 자국이 땅에 눕는다.
        trail.transform.SetPositionAndRotation(contact, Quaternion.LookRotation(normal));
        // 풀에서 꺼낸 트레일이 예전 점을 들고 있으면 거기서부터 선이 이어지므로 위치를 옮긴 뒤 비운다.
        trail.Clear();
        trail.colorGradient = FadeGradient(Color.Lerp(asphaltSkidColor, looseSkidColor, loose));
        trail.emitting = true;
        fx.ActiveTrail = trail;
    }

    // 그리기만 멈춘다. 이미 그린 자국은 수명 동안 남아 있다가 사라진다.
    private void EndSkid(WheelFx fx)
    {
        if (fx.ActiveTrail == null) return;

        fx.ActiveTrail.emitting = false;
        fadingTrails.Enqueue((fx.ActiveTrail, Time.time + skidLifetime));
        fx.ActiveTrail = null;
    }

    private void ReleaseFadedTrails()
    {
        while (fadingTrails.Count > 0 && fadingTrails.Peek().releaseAt <= Time.time)
        {
            trailPool.Release(fadingTrails.Dequeue().trail);
        }
    }

    // 최신 지점은 진하게, 오래된 지점은 투명하게. 트레일은 시간이 지난 점을 지우므로 자국이
    // 뒤쪽부터 서서히 사라진다.
    private static Gradient FadeGradient(Color color)
    {
        Gradient gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
            new[] { new GradientAlphaKey(color.a, 0f), new GradientAlphaKey(color.a, 0.7f), new GradientAlphaKey(0f, 1f) });
        return gradient;
    }

    private void Emit(Vector3 position, Vector3 normal, int count, float loose)
    {
        Color color = Color.Lerp(tyreSmokeColor, dustColor, loose);
        // 바퀴가 튀겨낸 입자는 바이크 속도의 일부만 이어받는다. 전부 이어받으면 연기가 바이크를 따라다닌다.
        Vector3 carried = body != null ? body.linearVelocity * 0.2f : Vector3.zero;

        ParticleSystem.EmitParams emit = new ParticleSystem.EmitParams();
        for (int i = 0; i < count; i++)
        {
            emit.position = position + Random.insideUnitSphere * 0.15f;
            emit.velocity = carried + normal * Random.Range(0.5f, 1.5f) + Random.insideUnitSphere * 0.6f;
            emit.startColor = color;
            TractionReplay.Emit(particles, emit, 1);  // 수정(21일차): 다시 보기가 같은 자리에 다시 뿜게 TractionReplay.Emit으로(기록 중이면 적어 둔다)
        }
    }

    private TrailRenderer CreateTrail()
    {
        GameObject go = new GameObject("SkidMark");
        go.transform.SetParent(effectsRoot, false);

        TrailRenderer trail = go.AddComponent<TrailRenderer>();
        trail.emitting = false;
        trail.alignment = LineAlignment.TransformZ;
        trail.time = skidLifetime;
        // 0.25m마다 점을 찍는다. 더 촘촘하면 12초 자국 하나가 정점 수천 개가 된다.
        trail.minVertexDistance = 0.25f;
        trail.widthMultiplier = skidWidth;
        trail.numCapVertices = 0;
        trail.autodestruct = false;
        trail.shadowCastingMode = ShadowCastingMode.Off;
        trail.receiveShadows = false;
        trail.sharedMaterial = skidMaterial;
        return trail;
    }

    // 직접 Emit()으로만 뿜는 파티클 시스템 하나를 두 바퀴가 같이 쓴다. 위치·색은 Emit할 때 정한다.
    private ParticleSystem CreateParticles()
    {
        GameObject go = new GameObject("SlipParticles");
        go.transform.SetParent(effectsRoot, false);

        ParticleSystem system = go.AddComponent<ParticleSystem>();
        // AddComponent 직후에는 기본 설정으로 재생 중이다. 멈춘 상태에서 설정을 바꾼다.
        system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = system.main;
        // 월드 공간: 뿜은 입자가 바이크를 따라 움직이지 않고 그 자리에 남는다.
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.playOnAwake = false;
        main.maxParticles = 800;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.6f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.4f, 0.9f);
        main.startSpeed = 0f;

        // 자동 방출은 끈다. 양은 슬립에 비례해 코드에서 정한다.
        ParticleSystem.EmissionModule emission = system.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = system.shape;
        shape.enabled = false;

        // 퍼지면서 옅어진다.
        ParticleSystem.ColorOverLifetimeModule colorOverLifetime = system.colorOverLifetime;
        colorOverLifetime.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        colorOverLifetime.color = fade;

        ParticleSystem.SizeOverLifetimeModule sizeOverLifetime = system.sizeOverLifetime;
        sizeOverLifetime.enabled = true;
        sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.8f));

        ParticleSystemRenderer particleRenderer = go.GetComponent<ParticleSystemRenderer>();
        particleRenderer.renderMode = ParticleSystemRenderMode.Billboard;
        particleRenderer.sharedMaterial = particleMaterial;
        particleRenderer.shadowCastingMode = ShadowCastingMode.Off;
        particleRenderer.receiveShadows = false;

        system.Play();
        return system;
    }

    // Sprites/Default를 쓴 이유: 정점 색 × 텍스처 알파 블렌딩만 하는 내장 셰이더라 별도 설정 없이
    // URP에서도 트레일·파티클에 그대로 그려진다. URP 파티클 셰이더는 투명 모드를 키워드와 블렌드
    // 값으로 코드에서 맞춰야 해서, 하나라도 틀리면 검은 사각형으로 나온다.
    // 빌드에서는 셰이더가 빠질 수 있으므로, 빌드 전에는 인스펙터에 재질 에셋을 넣어두는 게 안전하다.
    public static Material CreateDefaultMaterial(string materialName, Texture texture)
    {
        Shader shader = Shader.Find("Sprites/Default");
        Material material = new Material(shader) { name = materialName };
        if (texture != null) material.mainTexture = texture;
        return material;
    }

    // 가장자리가 부드럽게 사라지는 원. 텍스처 없이 그리면 입자가 딱딱한 사각형으로 보인다.
    // 에셋 하나를 따로 두는 대신 실행 시 만든다 — 64x64라 비용이 거의 없다.
    public static Texture2D CreateSoftCircle(int size)
    {
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "SoftCircle (auto)",
            wrapMode = TextureWrapMode.Clamp,
        };

        Color32[] pixels = new Color32[size * size];
        float radius = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - radius;
                float dy = y - radius;
                float edge = 1f - Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy) / radius);
                float alpha = edge * edge * (3f - 2f * edge); // smoothstep: 중심은 진하고 가장자리는 부드럽게
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }
}
