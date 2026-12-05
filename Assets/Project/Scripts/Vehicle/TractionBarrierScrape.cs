using System;
using UnityEngine;
using UnityEngine.Rendering;

// 추가 생성(14일차): 아케이드식 울타리 처리 — 스치면 넘어지지 않고 불꽃을 튀기며 속도만 잃고, 세게 박으면 사고로 넘긴다.
//
// 직접 주행 기록(Logs/RideTrace_20261103_214358.csv)에서 본 문제: 차체가 울타리에 닿는 순간 0.1~0.2초 만에 린이 30°에서
// 60~90°로 코너 안쪽으로 넘어가고 두 바퀴가 떴다. 벽이 차체를 옆으로 밀면, 땅에 붙은 타이어가 그 옆미끄러짐을 붙잡으면서
// 접지선을 축으로 바이크를 굴린다(차가 연석에 걸려 뒤집히는 것과 같은 원리). 밸런스 보조는 바퀴가 떠 있으면 손을 놓으므로
// 그대로 누운 채 벽을 따라 미끄러지다 멈췄다 — 사람에게는 "벽에 붙어서 안 떨어진다"로 보였다.
//
// 레이싱 게임 업계의 아케이드 방식(Burnout·Need for Speed 류)을 따른다: 스치는 접촉은 물리 엔진이 계산한 반응을 게임이 원하는
// 반응으로 덮어쓰고, 벽에 수직으로 세게 들어간 접촉만 사고로 처리한다. 이 컴포넌트가 하는 일은 넷이다.
// 1) 넘어짐 막기: 벽에 닿아 있는 동안과 떨어진 직후 잠깐, 지난 물리 스텝의 롤 회전 변화 중 "목표 린에서 멀어지는 쪽"만 지운다.
//    일어나는 쪽(밸런스 보조가 세우는 회전)은 그대로 둔다.
// 2) 떼어 내기: 벽 쪽으로 파고드는 속도를 지우고 벽에서 멀어지는 속도를 조금 준다 — 벽에 기대 붙어 있지 않게 한다.
// 3) 감속: 벽을 따라가는 속도를 "기본 감속 + 벽이 미는 힘 × 마찰 계수"만큼 깎는다. 벽에 기대 코너를 도는 꼼수가 브레이크보다
//    빠르지 않게 하려는 것이다(Gran Turismo의 벽 충돌 페널티와 같은 목적).
// 4) 불꽃: 닿은 자리에서 진행 반대 방향으로 튄다. 처음 닿는 순간에는 한 번에 많이 튄다.
// 벽에 수직으로 들어간 속도가 crashNormalSpeed를 넘으면 위 처리를 하지 않고 HardImpact를 알린다 — 사고 연출과 리스폰은
// TractionCrashSequence가 맡는다.
//
// 울타리 물리 재질의 마찰을 올리는 대신 직접 감속하는 이유: 물리 마찰은 접촉점(지면 위 차체 옆면)에 걸려서 바이크를 벽 쪽으로
// 돌리고 굴리는 토크를 함께 만든다. 울타리 재질 마찰을 0.05로 낮춰 둔 것(TrackBarrierSlip)도 그 걸림을 피하려던 것이다.
// 감속을 무게중심에 직접 걸면 같은 속도 손실을 토크 없이 줄 수 있다.
//
// 레이스 디렉터(TractionRaceDirector)가 시작할 때 바이크에 없으면 붙인다. 값을 고정해 두려면 씬의 바이크에 직접 붙이면 그것을 쓴다.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(TractionBikeController))]
public class TractionBarrierScrape : MonoBehaviour
{
    [Header("사고 판정")]
    [Tooltip("벽에 수직으로 들어간 속도(m/s)가 이보다 크면 스치기가 아니라 사고다. 첫 직접 주행 기록의 접촉 12번이 1~5, 9.4, " +
             "14.6~24 m/s로 나뉘어서 빈 구간의 가운데로 잡았다. 12 m/s ≈ 벽에 수직으로 43 km/h.")]
    [SerializeField] private float crashNormalSpeed = 12f;

    [Header("넘어짐 막기")]
    [Tooltip("벽에서 떨어진 뒤에도 이만큼(초) 롤 회전을 지킨다. 벽에서 떨어지는 순간에도 타이어가 남은 옆미끄러짐을 붙잡으며 굴린다.")]
    [SerializeField] private float rollGuardSeconds = 0.3f;

    [Header("떼어 내기·감속")]
    [Tooltip("벽에 닿아 있는 동안 벽에서 멀어지는 최소 속도(m/s). 0이면 벽면을 따라 붙어서 미끄러진다.")]
    [SerializeField] private float separationSpeed = 1.5f;
    [Tooltip("벽에 닿아 있는 동안 벽을 따라가는 속도에 거는 기본 감속(m/s²). 살짝 스쳐도 손해가 있어야 한다.")]
    [SerializeField] private float scrapeDeceleration = 4f;
    [Tooltip("벽이 미는 힘(가속도)에 곱해 감속에 더하는 계수. 벽에 기대 코너를 돌수록 벽이 세게 밀어서 그만큼 더 느려진다 — " +
             "벽을 마찰 계수 0.5인 면처럼 다룬다.")]
    [SerializeField, Range(0f, 1.5f)] private float scrapeFriction = 0.5f;

    [Header("불꽃")]
    [Tooltip("벽을 긁는 동안 초당 불꽃 수(30 m/s 기준). 속도에 비례한다.")]
    [SerializeField] private float sparksPerSecond = 220f;
    [Tooltip("처음 닿는 순간 한 번에 튀는 불꽃 수(수직 속도 5 m/s 기준). 세게 닿을수록 많다.")]
    [SerializeField] private int impactSparks = 40;
    [SerializeField] private Color sparkHot = new Color(1f, 0.92f, 0.55f);
    [SerializeField] private Color sparkCool = new Color(1f, 0.35f, 0.05f);

    // 사고를 알린다(벽에 수직으로 들어간 속도, m/s). TractionCrashSequence가 듣는다.
    public event Action<float> HardImpact;

    // 사고 연출 중에는 이 처리를 멈춘다 — 사고는 물리 그대로 넘어지고 굴러야 연출이 된다. TractionCrashSequence가 켜고 끈다.
    public bool Suppressed { get; set; }
    // 지금 벽을 긁고 있는지(이번 물리 스텝에 닿았는지). 사운드·기록이 읽을 수 있게 둔다.
    public bool IsScraping => Time.fixedTime - lastTouchTime <= Time.fixedDeltaTime * 1.5f;

    private Rigidbody body;
    private TractionBikeBalance balance;
    private int barrierLayer = -1;

    // 지난 FixedUpdate(물리 스텝 직전)의 속도·각속도. 스텝 동안 벽이 바꾼 양을 재는 기준이다.
    private Vector3 preVelocity;
    private Vector3 preAngular;
    private bool hasPre;
    private float lastTouchTime = float.NegativeInfinity;
    // 한 스텝에 울타리 조각 여러 개와 닿으면 콜백이 여러 번 온다. 떼어 내기·감속은 스텝당 한 번만 건다.
    private float lastAppliedStep = float.NegativeInfinity;
    // 한 번의 접촉(떨어졌다 다시 닿기 전까지)에 사고를 한 번만 알린다.
    private bool impactReported;

    private ParticleSystem sparks;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        balance = GetComponent<TractionBikeBalance>();
        barrierLayer = LayerMask.NameToLayer(TractionBikeController.BarrierLayerName);
        if (barrierLayer < 0)
        {
            Debug.LogWarning($"[Traction] '{TractionBikeController.BarrierLayerName}' 레이어가 없어 울타리 처리를 하지 않는다 — " +
                             "Tools → Traction → 트랙·지형 → Apply Barrier Layers를 먼저 실행할 것.");
        }
        sparks = CreateSparks();
    }

    // 물리 스텝 직전. 지난 스텝 동안 벽 때문에 생긴 넘어지는 회전을 지우고, 이번 스텝의 기준값을 남긴다.
    // OnCollisionStay(지난 스텝 직후)와 이 FixedUpdate 사이에는 시뮬레이션이 없어서, 여기서 지워도 시점은 같다.
    // 벽에서 떨어진 뒤의 잠깐(rollGuardSeconds)도 같은 자리에서 처리하려고 FixedUpdate에 둔다.
    private void FixedUpdate()
    {
        bool guarding = hasPre && !Suppressed && balance != null && Time.fixedTime - lastTouchTime <= rollGuardSeconds;
        if (guarding) GuardRoll();

        if (Time.fixedTime - lastTouchTime > rollGuardSeconds) impactReported = false;

        preVelocity = body.linearVelocity;
        preAngular = body.angularVelocity;
        hasPre = true;
    }

    // 지난 스텝의 롤 회전 변화 중 목표 린에서 멀어지는 쪽만 지운다.
    // 부호: TractionBikeBalance와 같이 차체 전방축 둘레 각속도가 +면 린이 +(왼쪽)로 커진다(밸런스가 같은 축에 토크를 건다).
    // 그래서 (린 − 목표 린)과 같은 부호의 변화가 "더 넘어지는 쪽"이다. 밸런스 토크도 이 변화에 섞여 있지만 그것은 늘 목표 쪽이라 남는다.
    private void GuardRoll()
    {
        Vector3 forward = transform.forward;
        float delta = Vector3.Dot(body.angularVelocity - preAngular, forward);
        float deviation = balance.LeanAngle - balance.TargetLeanAngle;
        if (delta * deviation >= 0f)
        {
            body.angularVelocity -= forward * delta;
        }
    }

    private void OnCollisionEnter(Collision collision) => OnBarrier(collision);

    private void OnCollisionStay(Collision collision) => OnBarrier(collision);

    // 물리 스텝 직후. 울타리와의 접촉이면 사고인지 가르고, 스치기면 떼어 내기·감속·불꽃을 건다.
    private void OnBarrier(Collision collision)
    {
        if (barrierLayer < 0 || collision.collider.gameObject.layer != barrierLayer || collision.contactCount == 0) return;

        bool firstTouch = Time.fixedTime - lastTouchTime > rollGuardSeconds;
        lastTouchTime = Time.fixedTime;
        if (Suppressed || !hasPre) return;

        ContactPoint contact = collision.GetContact(0);
        // 벽에서 바이크 쪽을 향하는 수평 방향. 법선의 부호 규약(어느 쪽을 향하나)에 기대지 않으려고 무게중심 위치로 부호를 맞춘다.
        Vector3 fromWall = Vector3.ProjectOnPlane(contact.normal, Vector3.up);
        if (fromWall.sqrMagnitude < 0.0001f) return;
        fromWall.Normalize();
        if (Vector3.Dot(fromWall, body.worldCenterOfMass - contact.point) < 0f) fromWall = -fromWall;

        // 이번 스텝 직전에 벽 쪽으로 들어가던 속도. 스텝이 끝난 지금은 물리 엔진이 이미 지웠으므로 직전 값으로 잰다.
        float impactSpeed = -Vector3.Dot(preVelocity, fromWall);
        if (impactSpeed > crashNormalSpeed)
        {
            if (!impactReported)
            {
                impactReported = true;
                EmitSparks(contact.point, fromWall, impactSparks * 2);
                HardImpact?.Invoke(impactSpeed);
            }
            return;
        }

        if (Time.fixedTime == lastAppliedStep) return;
        lastAppliedStep = Time.fixedTime;

        // 2) 떼어 내기: 벽에서 멀어지는 속도가 separationSpeed보다 작으면 그만큼 채운다(벽 쪽으로 파고드는 속도는 이걸로 지워진다).
        Vector3 velocity = body.linearVelocity;
        float away = Vector3.Dot(velocity, fromWall);
        if (away < separationSpeed) velocity += fromWall * (separationSpeed - away);

        // 3) 감속: 벽을 따라가는 수평 속도만 깎는다. 벽이 이번 스텝에 준 가속도 = 충격량 / (질량 × 스텝 길이).
        Vector3 along = Vector3.ProjectOnPlane(velocity, fromWall);
        along.y = 0f;
        float alongSpeed = along.magnitude;
        if (alongSpeed > 0.01f)
        {
            float wallAccel = collision.impulse.magnitude / (body.mass * Time.fixedDeltaTime);
            float loss = Mathf.Min(alongSpeed, (scrapeDeceleration + scrapeFriction * wallAccel) * Time.fixedDeltaTime);
            velocity -= along / alongSpeed * loss;
        }
        body.linearVelocity = velocity;

        // 4) 불꽃: 처음 닿을 때 한 번에, 긁는 동안은 속도에 비례해서.
        if (firstTouch) EmitSparks(contact.point, fromWall, Mathf.RoundToInt(impactSparks * Mathf.Clamp(impactSpeed / 5f, 0.3f, 2f)));
        float perStep = sparksPerSecond * Time.fixedDeltaTime * Mathf.Clamp01(alongSpeed / 30f);
        int count = Mathf.FloorToInt(perStep) + (UnityEngine.Random.value < perStep % 1f ? 1 : 0);
        if (count > 0) EmitSparks(contact.point, fromWall, count);
    }

    // 접촉점에서 불꽃을 튀긴다. 바이크가 달리는 반대 방향으로 끌려가듯 날리고, 위·벽 반대쪽으로 조금씩 흩어진다.
    private void EmitSparks(Vector3 point, Vector3 fromWall, int count)
    {
        if (sparks == null || count <= 0) return;

        Vector3 travel = Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up);
        float speed = travel.magnitude;
        Vector3 back = speed > 0.1f ? -travel / speed : -transform.forward;
        ParticleSystem.EmitParams emit = new ParticleSystem.EmitParams();
        for (int i = 0; i < count; i++)
        {
            emit.position = point + UnityEngine.Random.insideUnitSphere * 0.05f;
            // 바이크 속도의 일부를 그대로 들고 간다(실제 불꽃은 바이크와 같이 달리다 뒤로 처진다).
            emit.velocity = body.linearVelocity * UnityEngine.Random.Range(0.3f, 0.7f)
                            + back * UnityEngine.Random.Range(1f, 4f)
                            + Vector3.up * UnityEngine.Random.Range(0.5f, 3f)
                            + fromWall * UnityEngine.Random.Range(0f, 2f);
            emit.startColor = Color.Lerp(sparkHot, sparkCool, UnityEngine.Random.value * 0.5f);
            emit.startLifetime = UnityEngine.Random.Range(0.2f, 0.45f);
            emit.startSize = UnityEngine.Random.Range(0.02f, 0.05f);
            TractionReplay.Emit(sparks, emit, 1);  // 수정(21일차): 다시 보기가 같은 자리에 다시 뿜게 TractionReplay.Emit으로(기록 중이면 적어 둔다)
        }
    }

    // 직접 Emit()으로만 뿜는 불꽃 파티클. TractionSlipEffects의 연기 파티클과 같은 방식으로 코드에서 만든다(에셋 없이).
    // 늘인 빌보드(Stretch)라 속도 방향으로 길게 그려져 선처럼 보인다. 중력을 받아 아래로 떨어진다.
    private ParticleSystem CreateSparks()
    {
        GameObject go = new GameObject("BarrierSparks");
        go.transform.SetParent(transform, false);

        ParticleSystem system = go.AddComponent<ParticleSystem>();
        // AddComponent 직후에는 기본 설정으로 재생 중이다. 멈춘 상태에서 설정을 바꾼다.
        system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = system.main;
        // 월드 공간: 튄 불꽃이 바이크를 따라 움직이지 않는다.
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.playOnAwake = false;
        main.maxParticles = 600;
        main.startSpeed = 0f;
        main.gravityModifier = 1f;

        ParticleSystem.EmissionModule emission = system.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = system.shape;
        shape.enabled = false;

        // 식으면서 어두워지고 사라진다. 시작 색은 Emit할 때 정한다.
        ParticleSystem.ColorOverLifetimeModule colorOverLifetime = system.colorOverLifetime;
        colorOverLifetime.enabled = true;
        Gradient cool = new Gradient();
        cool.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.4f, 0.2f), 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.6f), new GradientAlphaKey(0f, 1f) });
        colorOverLifetime.color = cool;

        ParticleSystemRenderer particleRenderer = go.GetComponent<ParticleSystemRenderer>();
        particleRenderer.renderMode = ParticleSystemRenderMode.Stretch;
        particleRenderer.velocityScale = 0.04f;
        particleRenderer.lengthScale = 1.5f;
        // Sprites/Default: TractionSlipEffects와 같은 이유(URP에서 설정 없이 정점 색 그대로 그려진다).
        particleRenderer.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { name = "BarrierSparks (auto)" };
        particleRenderer.shadowCastingMode = ShadowCastingMode.Off;
        particleRenderer.receiveShadows = false;

        system.Play();
        return system;
    }
}
