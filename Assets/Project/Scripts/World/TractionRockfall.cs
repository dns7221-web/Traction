using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;

// 추가 생성(20일차): 다운힐에서 앞에 떨어지는 바위.
//
// 정해 둔 자리마다 하나씩, 바이크가 그 자리에 닿기 leadSeconds 전에 바닥에 닿도록 떨어뜨린다. 떨어지는 시간은 높이에서 나오고(√(2h/g)),
// 좌우 자리는 떨어뜨리는 순간 누르고 있던 키로 가게 될 선이다 — 가만히 있으면 맞고 옮기면 피한다. 떨어질 자리에는 미리 그림자를 깐다.
//
// 맞아도 끝나지 않는다. 느려지고, 그만큼 뒤의 산사태가 따라붙는다. 맞은 순간은 접촉에 맡기지 않고 정면 비탄성 충돌 식(m₁v ÷ (m₁+m₂))으로 앞으로
// 가는 속도만 나눠 갖는다. 접촉에 맡겼더니 앞바퀴만 세게 눌린 채 기수가 15~23° 돌아가 길 밖으로 나갔다(손 놓음 3번 중 2번 추락). 기수를
// 되돌리는 회전을 따로 주는 것은 9번 모두 실패해서 뺐다.
//
// 수정(20일차): 피하기만 하는 장애물이 아니라 긴장이 쌓이게 순서를 둔다(사용자 요청).
//   조짐   — 떨어지기 약 2초 전, 길 한쪽 비탈에서 자갈이 흘러내리고 먼지가 피고 화면이 살짝 떨린다.
//   가로지름 — 구간의 첫 자리에서는 큰 바위가 앞쪽 길을 쿵쿵 튀며 가로질러 간다. 노리지 않으니 벌칙은 없다.
//   아슬아슬 — 노린 바위가 2.6 m 안으로 비껴가면 0.35초 동안 느려진다.
//   산사태 연동 — 뒤의 산사태가 가까울수록 자갈과 가로지르는 바위가 늘어난다.
// 자갈·큰 바위는 모두 실제 Rigidbody이고 바이크와는 부딪히지 않는다.
public class TractionRockfall : MonoBehaviour
{
    [SerializeField] private float radius = 0.8f;
    [SerializeField] private float mass = 120f;
    [Tooltip("바위 중심에서 이 안(옆, m)으로 지나가면 맞은 것이다.")]
    [SerializeField] private float hitSide = 1.0f;
    [SerializeField] private float height = 14f;
    [Tooltip("바이크보다 이만큼(초) 먼저 떨어진다.")]
    [SerializeField] private float leadSeconds = 0.5f;
    [Tooltip("옆에서 날아오는 거리(m).")]
    [SerializeField] private float fromSide = 4f;
    [SerializeField] private float maxSide = 4.5f;
    [SerializeField] private float shake = 0.7f;

    [Header("연출")]
    [Tooltip("노린 바위가 떨어지기 이만큼(초) 전에 조짐이 시작된다.")]
    [SerializeField] private float omenSeconds = 2.2f;
    [SerializeField] private int pebbleCount = 28;
    [Tooltip("바위 중심에서 이 안(옆, m)으로 맞지 않고 지나가면 아슬아슬.")]
    [SerializeField] private float nearMissSide = 2.6f;
    [SerializeField, Range(0.1f, 1f)] private float slowScale = 0.4f;
    [SerializeField] private float slowSeconds = 0.35f;
    [Tooltip("다시 선 자리에서 이 거리(m) 안의 자리는 이번에는 건너뛴다.")]
    [SerializeField] private float restartClear = 40f;

    private sealed class Spot
    {
        public float At, Side, ReleasedAt;
        public Vector3 Target, Right;
        public Rigidbody Body;
        public RockTouch Touch;
        public Transform Mark;
        public SpriteRenderer MarkView;
        public bool Struck, Omen, Crossed, Missed, Leads, Skipped;
        public float Slope; // 비탈 쪽(+1 오른쪽, −1 왼쪽)
        public int State; // 0 대기, 1 떨어지는 중, 2 떨어짐
    }

    // 무엇에 닿았는지 바위마다 적어 둔다.
    private sealed class RockTouch : MonoBehaviour
    {
        public bool Ground;

        private void OnCollisionEnter(Collision collision) => Ground = true;
    }

    private readonly List<Spot> spots = new List<Spot>();
    private TractionRockslide track;
    private float keyOffset;
    private TractionBikeController bike;
    private Rigidbody body;
    private Material rockMaterial;
    private Texture2D markTexture;
    private Sprite markSprite;
    private CinemachineImpulseSource impulse;
    private ParticleSystem dust;

    public int Dropped { get; private set; }
    public int Hits { get; private set; }
    public int NearMisses { get; private set; }

    private sealed class Debris
    {
        public Rigidbody Body;
        public float Until;
    }

    private readonly List<Debris> pebbles = new List<Debris>(), boulders = new List<Debris>();
    private int nextPebble, nextBoulder;
    private float slowUntil;
    private bool view;

    // 뒤의 산사태가 가까울수록 1에 가깝다.
    private float Intensity => Mathf.Clamp01((40f - track.Gap) / 30f);

    public void Setup(TractionRockslide slide, TractionBikeController target, List<int> nodes, float offset, bool view)
    {
        keyOffset = offset;
        track = slide;
        bike = target;
        body = bike.GetComponent<Rigidbody>();

        Collider[] bikeColliders = bike.GetComponentsInChildren<Collider>();
        rockMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        rockMaterial.SetColor("_BaseColor", new Color(0.42f, 0.35f, 0.29f));
        rockMaterial.SetFloat("_Smoothness", 0.05f);
        markTexture = TractionSlipEffects.CreateSoftCircle(64);
        markSprite = Sprite.Create(markTexture, new Rect(0f, 0f, 64f, 64f), Vector2.one * 0.5f, 64f);
        GameObject source = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Mesh round = source.GetComponent<MeshFilter>().sharedMesh;
        Destroy(source);

        for (int i = 0; i < nodes.Count; i++)
        {
            GameObject go = new GameObject("FallingRock");
            go.transform.SetParent(transform, false);
            go.layer = TractionDebrisImpact.DebrisLayer;
            go.transform.localScale = Vector3.one * (radius * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = TractionRockslide.Lumpy(round, 40f + i * 11.7f);
            go.AddComponent<MeshRenderer>().sharedMaterial = rockMaterial;
            SphereCollider collider = go.AddComponent<SphereCollider>();
            collider.radius = 0.5f;
            foreach (Collider own in bikeColliders) Physics.IgnoreCollision(collider, own);
            Rigidbody rock = go.AddComponent<Rigidbody>();
            rock.mass = mass;
            rock.interpolation = RigidbodyInterpolation.Interpolate;
            rock.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rock.maxDepenetrationVelocity = 4f;
            go.AddComponent<TractionImpactSound>().Set(TractionImpactAudio.Kind.RockHeavy, 0.95f); // 추가 생성(20일차): 땅에 떨어질 때 충돌음

            GameObject mark = new GameObject("RockfallMark");
            mark.transform.SetParent(transform, false);
            SpriteRenderer markView = mark.AddComponent<SpriteRenderer>();
            markView.sprite = markSprite;
            float at = track.DistanceAt(nodes[i]);
            bool leads = i == 0 || at - spots[i - 1].At > 60f; // 구간의 첫 자리
            spots.Add(new Spot { At = at, Body = rock, Touch = go.AddComponent<RockTouch>(), Mark = mark.transform, MarkView = markView,
                                 Leads = leads, Slope = i % 2 == 0 ? 1f : -1f });
        }

        PhysicsMaterial bouncy = new PhysicsMaterial("RockBounce") { bounciness = 0.35f, bounceCombine = PhysicsMaterialCombine.Maximum };
        for (int i = 0; i < pebbleCount; i++) pebbles.Add(MakeDebris(round, Random.Range(0.1f, 0.28f), 900f, bikeColliders, null, 70f + i));
        for (int i = 0; i < 3; i++) boulders.Add(MakeDebris(round, 1.1f, 160f, bikeColliders, bouncy, 120f + i * 9f));

        this.view = view;
        if (!view) return;
        dust = track.Dust;
        // 카메라 흔들림. 가상 카메라에 듣는 쪽(Listener)이 없으면 Play 동안만 붙인다.
        foreach (CinemachineCamera camera in FindObjectsByType<CinemachineCamera>(FindObjectsSortMode.None))
        {
            if (camera.GetComponent<CinemachineImpulseListener>() == null) camera.gameObject.AddComponent<CinemachineImpulseListener>();
        }
        impulse = gameObject.AddComponent<CinemachineImpulseSource>();
    }

    private Debris MakeDebris(Mesh round, float size, float density, Collider[] bikeColliders, PhysicsMaterial material, float seed)
    {
        GameObject go = new GameObject(size > 0.5f ? "CrossingRock" : "Pebble");
        go.transform.SetParent(transform, false);
        go.layer = TractionDebrisImpact.DebrisLayer;
        go.transform.localScale = Vector3.one * (size * 2f);
        go.AddComponent<MeshFilter>().sharedMesh = TractionRockslide.Lumpy(round, seed);
        go.AddComponent<MeshRenderer>().sharedMaterial = rockMaterial;
        SphereCollider collider = go.AddComponent<SphereCollider>();
        collider.radius = 0.5f;
        collider.sharedMaterial = material;
        foreach (Collider own in bikeColliders) Physics.IgnoreCollision(collider, own);
        Rigidbody piece = go.AddComponent<Rigidbody>();
        piece.mass = 4.19f * size * size * size * density;
        piece.interpolation = RigidbodyInterpolation.Interpolate;
        piece.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        piece.maxDepenetrationVelocity = 4f;
        // 추가 생성(20일차): 충돌음. 길을 가로지르는 큰 바위(1.1 m)는 무겁고 낮게, 자갈은 크기가 작을수록 높게.
        bool large = size > 0.5f;
        go.AddComponent<TractionImpactSound>().Set(large ? TractionImpactAudio.Kind.RockHeavy : TractionImpactAudio.Kind.RockLight,
                                                   large ? 0.8f : Mathf.Lerp(1.3f, 1.05f, Mathf.InverseLerp(0.1f, 0.28f, size)));
        Debris debris = new Debris { Body = piece };
        Stow(debris);
        return debris;
    }

    private static void Stow(Debris debris)
    {
        if (!debris.Body.isKinematic)
        {
            debris.Body.linearVelocity = Vector3.zero;
            debris.Body.angularVelocity = Vector3.zero;
        }
        debris.Body.isKinematic = true;
        debris.Body.position = new Vector3(Mathf.Abs(debris.Body.GetInstanceID() % 997), -540f, 40f);
        debris.Until = 0f;
    }

    private void Throw(Debris debris, Vector3 position, Vector3 velocity, float life)
    {
        debris.Body.isKinematic = false;
        debris.Body.position = position;
        debris.Body.rotation = Random.rotation;
        debris.Body.linearVelocity = velocity;
        debris.Body.angularVelocity = Random.insideUnitSphere * 6f;
        debris.Until = Time.fixedTime + life;
    }

    // 다시 설 때. 앞에 남은 자리만 다시 건다.
    public void Begin()
    {
        Dropped = Hits = NearMisses = 0;
        foreach (Debris debris in pebbles) Stow(debris);
        foreach (Debris debris in boulders) Stow(debris);
        if (slowUntil > 0f)
        {
            Time.timeScale = 1f;
            slowUntil = 0f;
        }
        foreach (Spot spot in spots)
        {
            spot.State = 0;
            spot.Omen = spot.Crossed = spot.Missed = false;
            spot.MarkView.enabled = false;
            Park(spot);
            // 수정(20일차): 멈춘 채 다시 서면 속도가 8 m/s로 잡혀 바로 앞(약 12 m) 바위가 곧장 떨어졌다. 맞아서 더 느려지면 산사태가 3 m까지 붙었다(사용자 확인).
            // 다시 선 자리 바로 앞의 자리는 이번에는 떨어뜨리지 않는다.
            float ahead = spot.At - track.BikeDistance;
            spot.Skipped = ahead > -5f && ahead < restartClear;
        }
    }

    private void OnDestroy()
    {
        if (slowUntil > 0f) Time.timeScale = 1f;
        if (rockMaterial != null) Destroy(rockMaterial);
        if (markSprite != null) Destroy(markSprite);
        if (markTexture != null) Destroy(markTexture);
    }

    // 앞쪽의 위험한 자리(좌우). 시험용 조종이 피할 때 쓴다.
    public bool TryThreat(out float side)
    {
        side = 0f;
        float nearest = 60f;
        foreach (Spot spot in spots)
        {
            float ahead = spot.At - track.BikeDistance;
            if (spot.State == 0 || ahead < -1f || ahead > nearest) continue;
            nearest = ahead;
            side = spot.State == 1 ? spot.Side : spot.Side + Vector3.Dot(spot.Body.position - spot.Target, spot.Right);
        }
        return nearest < 60f;
    }

    private void FixedUpdate()
    {
        if (track == null) return;
        float fall = Mathf.Sqrt(2f * (height - radius) / Physics.gravity.magnitude);
        foreach (Debris debris in pebbles) if (debris.Until > 0f && Time.fixedTime > debris.Until) Stow(debris);
        foreach (Debris debris in boulders) if (debris.Until > 0f && Time.fixedTime > debris.Until) Stow(debris);
        float pace = Mathf.Max(8f, bike.ForwardSpeed);
        foreach (Spot spot in spots)
        {
            if (spot.State == 0)
            {
                if (spot.Skipped) continue;
                float ahead = spot.At - track.BikeDistance;
                if (!spot.Omen && ahead > 5f && ahead < pace * (fall + leadSeconds + omenSeconds)) Omen(spot);
                if (spot.Leads && !spot.Crossed && ahead > 25f && ahead < pace * (fall + leadSeconds)) Cross(spot, pace);
                if (ahead > 5f && ahead < pace * (fall + leadSeconds)) Release(spot, fall);
                continue;
            }
            if (!spot.Struck) Strike(spot);
            if (spot.State == 1 && spot.Touch.Ground) Land(spot);
            if (spot.State == 1)
            {
                // 떨어질수록 진하고 작아지는 그림자.
                float u = Mathf.Clamp01((Time.fixedTime - spot.ReleasedAt) / fall);
                spot.MarkView.color = new Color(0.25f, 0.02f, 0.01f, Mathf.Lerp(0.25f, 0.9f, u));
                spot.Mark.localScale = Vector3.one * Mathf.Lerp(radius * 5f, radius * 2.6f, u);
            }
        }
    }

    // 조짐: 비탈 쪽 길 가에서 자갈이 흘러내린다. 산사태가 가까우면 더 많이.
    private void Omen(Spot spot)
    {
        spot.Omen = true;
        int count = 5 + Mathf.RoundToInt(9f * Intensity);
        for (int i = 0; i < count; i++)
        {
            Vector3 point = track.PointAt(spot.At + Random.Range(-14f, 6f), out Vector3 forward);
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 from = point + right * (spot.Slope * Random.Range(8.5f, 11f)) + Vector3.up * Random.Range(3f, 8f);
            Throw(pebbles[nextPebble], from, -right * (spot.Slope * Random.Range(1.5f, 4.5f)) + Vector3.down * Random.Range(0f, 2f), 5f);
            nextPebble = (nextPebble + 1) % pebbles.Count;
        }
        if (impulse != null) TractionReplay.Impulse(impulse, Vector3.down * (shake * 0.25f));  // 수정(21일차): 다시 보기에서도 같은 순간 흔들리게 기록
        if (dust == null) return;
        Vector3 edge = track.PointAt(spot.At - 4f, out Vector3 along) + Vector3.Cross(Vector3.up, along) * (spot.Slope * 8.5f);
        for (int i = 0; i < 8; i++)
        {
            ParticleSystem.EmitParams emit = new ParticleSystem.EmitParams
            {
                position = edge + Random.insideUnitSphere * 3f + Vector3.up * 2f,
                velocity = Vector3.up * Random.Range(0.3f, 1.5f),
                startSize = Random.Range(2f, 4f),
                startColor = new Color(0.55f, 0.47f, 0.38f, 0.35f),
            };
            TractionReplay.Emit(dust, emit, 1);  // 수정(21일차): 다시 보기가 같은 자리에 다시 뿜게 TractionReplay.Emit으로(기록 중이면 적어 둔다)
        }
    }

    // 가로지름: 노린 자리보다 15 m 앞(바이크 쪽)에서 큰 바위가 비탈 쪽에서 반대쪽으로 튀며 건너간다. 바이크가 닿을 때쯤엔 이미 지나가 있다.
    private void Cross(Spot spot, float pace)
    {
        spot.Crossed = true;
        int count = Intensity > 0.5f ? 2 : 1;
        for (int i = 0; i < count; i++)
        {
            Vector3 point = track.PointAt(spot.At - 15f + i * 9f, out Vector3 forward);
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 from = point + right * (spot.Slope * 11f) + Vector3.up * 3f;
            Throw(boulders[nextBoulder], from, -right * (spot.Slope * 12f) + forward * (pace * 0.15f) + Vector3.up * 2f, 6f);
            nextBoulder = (nextBoulder + 1) % boulders.Count;
        }
    }

    private void Update()
    {
        // 아슬아슬 느린 화면에서 돌아오기(실제 시간으로).
        if (slowUntil <= 0f || Time.unscaledTime < slowUntil) return;
        Time.timeScale = Mathf.MoveTowards(Time.timeScale, 1f, Time.unscaledDeltaTime * 2.5f);
        if (Time.timeScale < 0.999f) return;
        Time.timeScale = 1f;
        slowUntil = 0f;
    }

    private void Release(Spot spot, float fall)
    {
        Vector3 center = track.PointAt(spot.At, out Vector3 forward);
        spot.Right = Vector3.Cross(Vector3.up, forward);
        float side = Vector3.Dot(body.position - track.PointAt(track.BikeDistance, out _), spot.Right);
        // 떨어질 때(약 2초 뒤)는 조향 보조가 바이크를 "누른 키 × 2 m" 선으로 거의 데려다 놓는다. 지금 자리를 겨누면 가운데로 돌아오는 중에
        // 다 빗나갔다(겨눈 곳 4.5 m, 지나간 곳 −0.3 m).
        // 수정(20일차): 조향 보조 없이 직접 탈 때(keyOffset 0)는 키가 선을 옮기지 않으므로 지금 자리를 겨눈다 — 그대로 가면 맞고, 그림자를 보고 비키면 피한다.
        side = keyOffset > 0f ? side * 0.25f + bike.SteerInput * keyOffset * 0.75f : side;
        spot.Side = Mathf.Clamp(side, -maxSide, maxSide);
        Vector3 over = center + spot.Right * spot.Side + Vector3.up * 6f;
        int mask = ~(1 << TractionDebrisImpact.DebrisLayer);
        if (!Physics.Raycast(over, Vector3.down, out RaycastHit hit, 10f, mask, QueryTriggerInteraction.Ignore)) return;

        spot.Target = hit.point;
        spot.State = 1;
        spot.ReleasedAt = Time.fixedTime;
        spot.Touch.Ground = spot.Struck = false;
        // 바깥쪽에서 안쪽으로 날아와 겨눈 자리에 떨어진다.
        float from = spot.Side >= 0f ? 1f : -1f;
        spot.Body.isKinematic = false;
        spot.Body.linearDamping = 0f;
        spot.Body.angularDamping = 0.05f;
        spot.Body.position = hit.point + Vector3.up * height + spot.Right * (from * fromSide);
        spot.Body.rotation = Random.rotation;
        spot.Body.linearVelocity = spot.Right * (-from * fromSide / fall);
        spot.Body.angularVelocity = Random.insideUnitSphere * 4f;

        spot.Mark.SetPositionAndRotation(hit.point + hit.normal * 0.06f, Quaternion.LookRotation(-hit.normal, forward));
        spot.MarkView.enabled = true;
        Dropped++;
    }

    private void Strike(Spot spot)
    {
        Vector3 forward = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up).normalized;
        Vector3 apart = spot.Body.position - body.position;
        float ahead = Vector3.Dot(apart, forward), aside = Vector3.Dot(apart, Vector3.Cross(Vector3.up, forward));
        if (ahead < -0.5f || ahead > 1.6f || Mathf.Abs(aside) > hitSide || Mathf.Abs(apart.y) > 1.6f)
        {
            if (!spot.Missed && ahead < 0.3f && ahead > -1.5f && Mathf.Abs(aside) < nearMissSide && Mathf.Abs(apart.y) < 2.5f) NearMiss(spot);
            return;
        }

        spot.Struck = true;
        Hits++;
        float before = Mathf.Max(0f, Vector3.Dot(body.linearVelocity, forward));
        float shared = before * body.mass / (body.mass + mass);
        body.linearVelocity += forward * (shared - before);
        // 바위는 같은 속도를 나눠 받고, 닿은 반대쪽으로 비켜 튄다.
        spot.Body.linearDamping = 0.2f;
        spot.Body.angularDamping = 0.05f;
        spot.Body.linearVelocity = forward * (shared * 1.25f) + Vector3.Cross(Vector3.up, forward) * (aside >= 0f ? 4f : -4f) + Vector3.up * 3f;
        if (impulse != null) TractionReplay.Impulse(impulse, Vector3.down * (shake * 1.5f));
    }

    private void NearMiss(Spot spot)
    {
        spot.Missed = true;
        NearMisses++;
        if (!view) return;
        Time.timeScale = slowScale;
        slowUntil = Time.unscaledTime + slowSeconds;
        if (impulse != null) TractionReplay.Impulse(impulse, Vector3.down * (shake * 0.5f));
    }

    private void Land(Spot spot)
    {
        spot.State = 2;
        spot.MarkView.enabled = false;
        // 떨어진 자리에 거의 멈춘다. 옆으로 굴러가면 피한 쪽에서 맞을 수 있다.
        spot.Body.linearDamping = 2.5f;
        spot.Body.angularDamping = 4f;
        Vector3 velocity = spot.Body.linearVelocity;
        spot.Body.linearVelocity = new Vector3(velocity.x * 0.2f, velocity.y, velocity.z * 0.2f);

        float ahead = Vector3.Distance(spot.Target, body.position);
        if (impulse != null) TractionReplay.Impulse(impulse, Vector3.down * (shake * Mathf.Clamp01(25f / Mathf.Max(5f, ahead))));
        if (dust == null) return;
        for (int i = 0; i < 14; i++)
        {
            Vector2 around = Random.insideUnitCircle;
            ParticleSystem.EmitParams emit = new ParticleSystem.EmitParams
            {
                position = spot.Target + new Vector3(around.x, 0.3f, around.y),
                velocity = new Vector3(around.x * 5f, Random.Range(1f, 4f), around.y * 5f),
                startSize = Random.Range(1.5f, 3.5f),
                startColor = new Color(0.55f, 0.47f, 0.38f, 0.45f),
            };
            TractionReplay.Emit(dust, emit, 1);  // 수정(21일차): 다시 보기가 같은 자리에 다시 뿜게 TractionReplay.Emit으로(기록 중이면 적어 둔다)
        }
    }

    private void Park(Spot spot)
    {
        if (!spot.Body.isKinematic)
        {
            spot.Body.linearVelocity = Vector3.zero;
            spot.Body.angularVelocity = Vector3.zero;
        }
        spot.Body.isKinematic = true;
        spot.Body.position = new Vector3(spots.IndexOf(spot) * 4f, -520f, 20f);
    }
}
