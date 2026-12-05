using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

// 추가 생성(20일차): 다운힐에서 뒤를 쫓아오는 산사태.
//
// 두 겹으로 나눈다.
//   1) 앞선(front): 길을 따라 잰 거리 하나. 바이크가 앞선에 잡히면 휩쓸린 것이다. 속도는 정해진 규칙으로만 바뀌어 공평하고 시험하기 쉽다.
//   2) 바위: 진짜 Rigidbody. 앞선 바로 뒤를 따라 굴러오게 가속도만 주고, 구르고 튀고 물체를 쓸어 가고 끊긴 길에서 떨어지는 것은
//      물리에 맡긴다. 떨어지거나 뒤처진 바위는 앞선 뒤의 바닥이 있는 곳에 다시 떨어뜨린다.
//
// 바위는 바이크와 부딪히지 않는다 — 잡히고 안 잡히고를 튕김 운에 맡기지 않는다. 출렁다리 판자·무너지는 판과도 부딪히지 않는다(몇 톤짜리가
// 올라타면 줄이 버티지 못하고, 그 구간의 붕괴는 다리가 따로 맡는다).
public class TractionRockslide : MonoBehaviour
{
    private const int BridgePieceLayer = 11;

    [Header("쫓아오는 속도")]
    [SerializeField] private float startGap = 40f;
    [Tooltip("바이크가 움직이기 시작하고 이만큼(초) 뒤에 무너지기 시작한다.")]
    [SerializeField] private float delay = 1f;
    [SerializeField] private float baseSpeed = 24f;
    [Tooltip("이보다 멀어지면 바이크보다 빨리 따라붙는다(고무줄). 잘 달려도 뒤에 늘 보이게.")]
    [SerializeField] private float farGap = 19f;
    // 추가 생성(20일차): 고무줄 추격. 예전에는 farGap보다 멀면 바이크와 같은 속도라 한 번 벌어진 거리가 줄지 않았고, 다리·급한 S자의 0.75배까지
    // 겹쳐 잘 타면 80 m까지 벌어져 영상에 바위가 안 보였다(사용자 확인). 벌어진 만큼(초당 catchUpGain배) 더 빨리, 최대 catchUpMax m/s.
    [Tooltip("farGap보다 1 m 멀 때마다 바이크보다 이만큼(m/s) 더 빨리 온다.")]
    [SerializeField] private float catchUpGain = 0.5f;
    [SerializeField] private float catchUpMax = 10f;
    [Tooltip("이보다 가까우면 바이크보다 조금 느려진다. 한 번 삐끗해도 달리면 벗어날 수 있게.")]
    [SerializeField] private float nearGap = 7f;
    [Tooltip("가까워도 이보다 느려지지는 않는다. 멈추면 잡힌다.")]
    [SerializeField] private float minSpeed = 16f;
    [Tooltip("출렁다리·무너지는 길에서는 이만큼만 빨리 온다(다리 붕괴가 따로 쫓아온다).")]
    [SerializeField, Range(0f, 1f)] private float bridgeScale = 0.75f;
    [Tooltip("다시 선 뒤 이만큼(초) 동안, 또는 바이크가 기본 속도의 90%에 닿을 때까지는 바이크보다 빨리 오지 않는다.")]
    [SerializeField] private float restartGrace = 5f;

    [Tooltip("마지막에 협곡으로 쏟아지는 속도.")]
    [SerializeField] private float pourSpeed = 15f;

    [Header("바위")]
    [SerializeField] private int rockCount = 16;
    [SerializeField] private Vector2 radius = new Vector2(0.5f, 1.4f);
    [SerializeField] private float density = 450f;
    [SerializeField] private float depth = 16f;
    [SerializeField] private float spread = 6f;

    private sealed class Rock
    {
        public Rigidbody Body;
        public float Radius, Lag, Side, NextTry;
        public int Node;
        public bool Parked, Fallen;
    }

    private readonly List<Rock> rocks = new List<Rock>();
    private List<Vector3> path;
    private float[] distance;
    private Vector3[] tangent;
    private TractionBikeController bike;
    private Rigidbody body;
    private ParticleSystem dust;
    private Material rockMaterial, dustMaterial;
    private Texture2D dustTexture;
    private Camera mirror;
    private GUIStyle style;
    private int slowFrom, slowTo, cornerFrom = -1, cornerTo = -1;
    private bool active, rolling, stopped, showView, pouring;
    private float grace;
    private float lipAt;
    private float front, speed, waited;
    // 추가 생성(20일차): 산사태 굉음(앞머리를 따라다니는 3D 반복 소리).
    private AudioSource rumble;

    // 바이크가 지금 있는 길 번호. 다운힐이 매 스텝 넣는다.
    public int BikeNode { get; set; }
    public float Gap { get; private set; }

    // 추가 생성(20일차): 산사태가 얼마나 가까운지 0~1(ThreatFar 밖 0, ThreatNear 안 1, 1.5/초로 부드럽게). 굉음 크기와
    // 음악 줄이기(TractionDownhillRun)가 같이 쓴다 — 하나의 값으로 "가까워질수록 굉음이 음악을 덮는" 연출을 맞춘다.
    public float Threat { get; private set; }
    // 수정(20일차): 70·12 m → 30·6 m. 녹음 분석에서 산사태가 거의 내내 10~15 m에 붙어 있어(영상 긴장감용 따라붙기) 70·12 m 기준으로는
    //   12초부터 끝까지 굉음 최대·음악 최소로 다시 평평했다. 실제로 머무는 범위 안에서 크기가 갈리게 한다.
    private const float ThreatFar = 30f;
    private const float ThreatNear = 6f;
    public float SmallestGap { get; private set; }
    public bool Caught { get; private set; }

    // 낙석(TractionRockfall)이 같은 길을 쓴다.
    public float BikeDistance { get; private set; }
    public ParticleSystem Dust => dust;
    public float DistanceAt(int node) => distance[Mathf.Clamp(node, 0, distance.Length - 1)];

    public Vector3 PointAt(float at, out Vector3 forward)
    {
        int node = System.Array.BinarySearch(distance, at);
        if (node < 0) node = ~node - 1;
        node = Mathf.Clamp(node, 0, path.Count - 2);
        forward = tangent[node];
        float length = distance[node + 1] - distance[node];
        return Vector3.Lerp(path[node], path[node + 1], length > 1e-4f ? (at - distance[node]) / length : 0f);
    }

    public void Setup(List<Vector3> centerline, TractionBikeController target, int bridgeFrom, int bridgeTo, bool view)
    {
        path = centerline;
        bike = target;
        body = bike.GetComponent<Rigidbody>();
        slowFrom = bridgeFrom;
        slowTo = bridgeTo;
        showView = view;

        distance = new float[path.Count];
        tangent = new Vector3[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            if (i > 0) distance[i] = distance[i - 1] + Vector3.Distance(path[i], path[i - 1]);
            Vector3 t = path[Mathf.Min(path.Count - 1, i + 1)] - path[Mathf.Max(0, i - 1)];
            t.y = 0f;
            tangent[i] = t.sqrMagnitude > 1e-4f ? t.normalized : (i > 0 ? tangent[i - 1] : Vector3.right);
        }
        BuildRocks();
        if (!showView) return;
        BuildDust();
        BuildMirror();
        // 추가 생성(20일차): 소리는 직접 탈 때(showView)만 — 자동 시험은 조용히.
        BuildRumble();
        TractionImpactAudio.Prepare();
    }

    // 지금 선 자리 뒤에서 다시 시작한다. restart = 떨어져서 다시 선 것(처음 출발은 false).
    public void Begin(int node, bool restart = false)
    {
        // 수정(20일차): 다시 선 뒤 멈춘 데서 속도를 올리는 동안(특히 흙길에서는 가속이 느림) 산사태가 3 m까지 붙었다(사용자 확인).
        grace = restart ? restartGrace : 0f;
        BikeNode = node;
        front = Mathf.Max(0f, distance[node] - startGap);
        BikeDistance = distance[node];
        Gap = SmallestGap = distance[node] - front;
        speed = waited = 0f;
        rolling = stopped = pouring = Caught = false;
        active = true;
        foreach (Rock rock in rocks) Park(rock, Random.value * 0.4f);
        if (dust != null) dust.Clear();
    }

    public void Finish() => stopped = true;

    // 추가 생성(20일차): 브레이크를 잡아야 하는 급한 S자. 산사태도 다리에서처럼 덜 빨리 온다 — 안 그러면 85 km/h로 달리면 S자에서 늘 잡혔다(3/3).
    public void SlowAt(int from, int to)
    {
        cornerFrom = from;
        cornerTo = to;
    }

    // 마지막 장면: 협곡 앞까지 쫓아온 산사태가 그대로 협곡으로 쏟아진다.
    public void Pour(Vector3 lip)
    {
        stopped = rolling = pouring = true;
        int node = 0;
        for (int i = 1; i < path.Count; i++)
        {
            if ((path[i] - lip).sqrMagnitude < (path[node] - lip).sqrMagnitude) node = i;
        }
        lipAt = distance[node];
        Poured = 0;
        foreach (Rock rock in rocks) Park(rock, Random.value * 1.6f);
    }

    // 협곡으로 떨어진 바위 수.
    public int Poured { get; private set; }

    private void OnDestroy()
    {
        if (rockMaterial != null) Destroy(rockMaterial);
        if (dustMaterial != null) Destroy(dustMaterial);
        if (dustTexture != null) Destroy(dustTexture);
    }

    // ---------- 만들기

    private void BuildRocks()
    {
        rockMaterial = RockMaterial(new Color(0.36f, 0.31f, 0.27f)); // 수정(21일차): 단색 → 바위 그림(낙석보다 어둡게)
        Collider[] bikeColliders = bike.GetComponentsInChildren<Collider>();

        GameObject source = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Mesh round = source.GetComponent<MeshFilter>().sharedMesh;
        Destroy(source);
        Mesh[] shapes = new Mesh[3];
        for (int k = 0; k < shapes.Length; k++) shapes[k] = Lumpy(round, k * 17.3f);

        for (int i = 0; i < rockCount; i++)
        {
            // 작은 것이 많고 큰 것이 적게.
            float r = Mathf.Lerp(radius.x, radius.y, Mathf.Pow(i / (float)Mathf.Max(1, rockCount - 1), 1.6f));
            GameObject go = new GameObject("Rock");
            go.transform.SetParent(transform, false);
            go.layer = TractionDebrisImpact.DebrisLayer;
            go.transform.localScale = Vector3.one * (r * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = shapes[i % shapes.Length];
            go.AddComponent<MeshRenderer>().sharedMaterial = rockMaterial;
            SphereCollider collider = go.AddComponent<SphereCollider>();
            collider.radius = 0.5f;
            collider.excludeLayers = 1 << BridgePieceLayer;
            foreach (Collider own in bikeColliders) Physics.IgnoreCollision(collider, own);

            Rigidbody rock = go.AddComponent<Rigidbody>();
            rock.mass = 4.19f * r * r * r * density;
            rock.interpolation = RigidbodyInterpolation.Interpolate;
            rock.maxDepenetrationVelocity = 4f;
            rocks.Add(new Rock { Body = rock, Radius = r, Lag = Random.Range(0f, depth), Side = Random.Range(-spread, spread) });
            // 추가 생성(20일차): 튈 때 충돌음. 큰 바위는 무거운 소리를 낮게, 작은 것은 가벼운 소리를 높게.
            float size = Mathf.InverseLerp(radius.x, radius.y, r);
            // 수정(20일차): 뒤에서 구르는 산사태 바위는 0.5배, 3 m/s 넘게 부딪힐 때만, 바위마다 0.4초에 한 번 — 녹음 분석에서
            //   1초에 5~10번씩 끝없이 깔려 눈앞의 낙석 소리가 묻혔다. 굴러오는 소리는 굉음이 맡는다.
            go.AddComponent<TractionImpactSound>().Set(size > 0.4f ? TractionImpactAudio.Kind.RockHeavy : TractionImpactAudio.Kind.RockLight,
                                                       Mathf.Lerp(1.15f, 0.8f, size), 0.5f, 3f, 0.4f);
        }
    }

    // 추가 생성(21일차): 바위 그림 재질 — 산사태·낙석이 같이 쓴다. 그림(Rock, 사용자가 고른 rock_c_00002: 겹겹이 들뜬 층과 비늘 결)은
    //   예전 낙석 단색(RockBakedColor) 평균에 맞춰 구웠고, 다른 색이 필요하면(산사태 바위는 더 어둡다) 그림에 곱할 색을 선형 비율로 구한다.
    //   UV는 Lumpy가 바위 지름 1에 그림 한 장으로 넣으므로 배율 1. 그림을 못 찾으면 예전 단색.
    public static readonly Color RockBakedColor = new Color(0.42f, 0.35f, 0.29f);

    public static Material RockMaterial(Color look)
    {
        Material material = TractionTexture.Make("Rock", look, Vector2.one, 0.05f);
        TractionTexture.Tint(material, look, RockBakedColor);
        return material;
    }

    // 기본 Sphere를 펄린 잡음으로 울퉁불퉁하게 만든 바위 메시(새 메시).
    // 수정(21일차): 그림을 입히며 UV를 다시 편다. 기본 Sphere의 UV는 지구본처럼 감겨 위아래 끝(극)에서 그림이 한 점으로 모이고
    //   울퉁불퉁하게 늘인 곳은 그림도 늘어난다. 그래서 삼각형마다 면이 가장 많이 향한 축(±x·±y·±z)을 골라 나머지 두 축 좌표를
    //   UV로 넣는다(상자에 여섯 방향에서 그림을 비추는 것과 같다). 한 정점을 축이 다른 삼각형이 같이 쓰면 그 축 수만큼 정점을
    //   나누고, 법선은 나누기 전(이어진 메시)에 계산해 둔 것을 그대로 써서 음영은 예전처럼 매끈하다. 축이 바뀌는 경계에서 무늬가
    //   끊기지만 거친 바위 결이라 극에 모이는 것보다 덜 보인다. UV 1 = 메시 1(바위 지름) — 크기가 달라도 그림 한 장이 바위를 감싼다.
    //   seed로 축마다 무늬를 밀어, 같은 그림이 바위마다 같은 자리에 오지 않게 한다.
    public static Mesh Lumpy(Mesh round, float seed)
    {
        Mesh mesh = Instantiate(round);
        Vector3[] vertices = mesh.vertices;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 v = vertices[i] * 3.2f + Vector3.one * (seed + 10f);
            float bump = Mathf.PerlinNoise(v.x, v.y) + Mathf.PerlinNoise(v.y + 5f, v.z) + Mathf.PerlinNoise(v.z + 9f, v.x);
            vertices[i] *= 0.72f + 0.28f * bump;
        }
        mesh.vertices = vertices;
        mesh.RecalculateNormals();
        Vector3[] normals = mesh.normals;
        int[] triangles = mesh.triangles;

        var split = new Dictionary<int, int>();   // (원래 정점 × 6 + 축) → 새 정점
        var newVertices = new List<Vector3>(vertices.Length * 2);
        var newNormals = new List<Vector3>(vertices.Length * 2);
        var newUVs = new List<Vector2>(vertices.Length * 2);
        int[] newTriangles = new int[triangles.Length];
        for (int t = 0; t < triangles.Length; t += 3)
        {
            Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
            Vector3 face = Vector3.Cross(b - a, c - a);
            Vector3 size = new Vector3(Mathf.Abs(face.x), Mathf.Abs(face.y), Mathf.Abs(face.z));
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            float sign = face[axis] >= 0f ? 1f : -1f;
            int side = axis * 2 + (sign > 0f ? 0 : 1);
            Vector2 shift = new Vector2(seed * 0.37f + side * 0.29f, seed * 0.61f + side * 0.53f);
            for (int k = 0; k < 3; k++)
            {
                int old = triangles[t + k];
                int key = old * 6 + side;
                if (!split.TryGetValue(key, out int index))
                {
                    Vector3 p = vertices[old];
                    // 바깥에서 그 면을 볼 때 오른쪽이 u가 되게(왼손 좌표: 오른쪽 = Cross(위, 보는 방향)) — 반대쪽 면에서 그림이 거울처럼 뒤집히지 않는다.
                    Vector2 uv = axis == 0 ? new Vector2(sign * p.z, p.y) : axis == 1 ? new Vector2(sign * p.x, p.z) : new Vector2(-sign * p.x, p.y);
                    index = newVertices.Count;
                    newVertices.Add(p);
                    newNormals.Add(normals[old]);
                    newUVs.Add(uv + shift);
                    split[key] = index;
                }
                newTriangles[t + k] = index;
            }
        }
        mesh.Clear();
        mesh.SetVertices(newVertices);
        mesh.SetNormals(newNormals);
        mesh.SetUVs(0, newUVs);
        mesh.SetTriangles(newTriangles, 0);
        mesh.RecalculateTangents();   // 노멀 맵용
        mesh.RecalculateBounds();
        return mesh;
    }

    // 추가 생성(20일차): 산사태 굉음 — ComfyUI Stable Audio Open으로 만든 16초 소리를 끝과 처음을 겹쳐 이음매 없는 반복으로 만든 것.
    //   3D 소리를 산사태 앞머리 자리에 두면 거리 감쇠(Logarithmic: minDistance 밖에서는 거리에 반비례)가 "가까워질수록 커지는" 긴장감을
    //   따로 계산 없이 만들어 준다. 듣는 쪽은 카메라라서 산사태가 80 m 뒤면 약 0.15배, 15 m 뒤면 거의 최대.
    private void BuildRumble()
    {
        AudioClip clip = Resources.Load<AudioClip>("Sfx/RockslideRumble");
        if (clip == null) return;
        GameObject go = new GameObject("RockslideRumble");
        go.transform.SetParent(transform, false);
        rumble = go.AddComponent<AudioSource>();
        rumble.clip = clip;
        rumble.loop = true;
        rumble.volume = 0f;
        // 수정(20일차): 잘 안 들렸다(사용자). 30 m 안은 최대 크기(전에는 12 m)로, 20%는 거리와 상관없이 깔리게(2D 섞기) —
        //   산사태는 보통 20~80 m 뒤라 12 m 기준이면 0.15~0.6배였다.
        // 수정(20일차, 같은 날 두 번째): 크기는 이제 Threat가 직접 정하므로 3D는 반만 — 방향(뒤에서 온다)만 남긴다.
        rumble.spatialBlend = 0.5f;
        rumble.rolloffMode = AudioRolloffMode.Logarithmic;
        rumble.minDistance = 30f;
        rumble.maxDistance = 400f;
        rumble.dopplerLevel = 0f;
        rumble.spread = 120f; // 넓게 퍼져 들리게(한 점에서 나는 소리가 아니라 비탈 전체가 무너지는 소리)
        rumble.priority = 16;
        TractionSoundSettings.Route(rumble, TractionSoundSettings.Channel.Sfx);
        rumble.Play();
    }

    // 추가 생성(20일차): 굉음을 앞머리 자리로 옮기고, 굴러가는 동안만 낸다. 빨리 쫓아올수록 조금 더 크고 높게.
    private void UpdateRumble()
    {
        bool sounding = rolling && (!stopped || pouring);
        // 협곡으로 쏟아지는 마지막 장면은 거리와 상관없이 0.7(음악도 그만큼 물러난다).
        float threat = !sounding ? 0f : pouring ? 0.7f : Mathf.InverseLerp(ThreatFar, ThreatNear, Gap);
        Threat = Mathf.MoveTowards(Threat, threat, Time.fixedDeltaTime * 1.5f);
        if (rumble == null) return;
        int node = System.Array.BinarySearch(distance, Mathf.Max(0f, front));
        if (node < 0) node = ~node;
        node = Mathf.Clamp(node, 0, path.Count - 1);
        rumble.transform.position = path[node] + Vector3.up * 2f;
        // 수정(20일차): 크기를 3D 거리 감쇠에 맡기지 않고 Threat로 직접 — 사용자 화면 녹화 분석에서 산사태가 56 m일 때와 15 m일 때
        //   전체 크기가 같았다(거리 감쇠로는 +4 dB뿐이라 음악·엔진에 묻힘). 멀면 0.15배로 깔리고 12 m 안이면 최대,
        //   제곱이라 가까워질수록 급하게 커진다(30·6 m 기준: 20 m 0.3 · 15 m 0.48 · 10 m 0.74 · 6 m 1 — 약 16 dB 폭).
        float want = sounding ? Mathf.Lerp(0.15f, 1f, Threat * Threat) * Mathf.Lerp(0.8f, 1f, Mathf.InverseLerp(0f, baseSpeed, speed)) : 0f;
        // 커질 때는 1초, 잦아들 때는 3초에 걸쳐(다시 서면 Begin이 rolling을 끄므로 서서히 사라진다).
        rumble.volume = Mathf.MoveTowards(rumble.volume, want, Time.fixedDeltaTime * (want > rumble.volume ? 1f : 0.33f));
        rumble.pitch = Mathf.Lerp(0.9f, 1.05f, Mathf.InverseLerp(0f, baseSpeed * 1.5f, speed));
    }

    private void BuildDust()
    {
        dustTexture = TractionSlipEffects.CreateSoftCircle(64);
        dustMaterial = TractionSlipEffects.CreateDefaultMaterial("RockslideDust (auto)", dustTexture);
        GameObject go = new GameObject("Dust");
        go.transform.SetParent(transform, false);
        dust = go.AddComponent<ParticleSystem>();
        dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = dust.main;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 160;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.4f, 2.4f);
        ParticleSystem.EmissionModule emission = dust.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = dust.shape;
        shape.enabled = false;
        ParticleSystem.ColorOverLifetimeModule color = dust.colorOverLifetime;
        color.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        color.color = fade;
        ParticleSystem.SizeOverLifetimeModule size = dust.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 1.6f));
        ParticleSystemRenderer view = go.GetComponent<ParticleSystemRenderer>();
        view.sharedMaterial = dustMaterial;
        view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        dust.Play();
    }

    // 쫓아오는 것은 뒤에 있어 화면에 안 보인다. 왼쪽 아래에 작은 뒷거울을 둔다(왼쪽 위는 바이크 디버그 패널 자리).
    private void BuildMirror()
    {
        Camera main = Camera.main;
        GameObject go = new GameObject("RockslideMirror");
        go.transform.SetParent(transform, false);
        mirror = go.AddComponent<Camera>();
        mirror.rect = new Rect(0.02f, 0.05f, 0.24f, 0.2f);
        mirror.depth = main != null ? main.depth + 1f : 10f;
        mirror.fieldOfView = 55f;
        mirror.farClipPlane = 220f;
        UniversalAdditionalCameraData data = mirror.GetUniversalAdditionalCameraData();
        data.renderShadows = false;
        data.renderPostProcessing = false;
    }

    // ---------- 매 스텝

    private void FixedUpdate()
    {
        if (!active) return;
        float at = distance[BikeNode] + Vector3.Dot(body.position - path[BikeNode], tangent[BikeNode]);
        BikeDistance = at;
        float going = bike.ForwardSpeed;
        if (!rolling && going > 2f && (waited += Time.fixedDeltaTime) > delay) rolling = true;

        float want = 0f;
        if (rolling && !stopped && !Caught)
        {
            want = baseSpeed;
            if (Gap > farGap) want = Mathf.Max(want, going + Mathf.Min(catchUpMax, catchUpGain * (Gap - farGap)));
            else if (Gap < nearGap) want = Mathf.Min(want, Mathf.Max(minSpeed, going * 0.95f));
            // 다리·급한 S자에서 덜 빨리 오는 건 가까울 때만 — 멀 때도 늦추면 거기서 벌어진 거리가 그대로 남았다.
            bool slowZone = BikeNode >= slowFrom && BikeNode <= slowTo || BikeNode >= cornerFrom && BikeNode <= cornerTo;
            if (slowZone && Gap <= farGap) want *= bridgeScale;
            if (grace > 0f)
            {
                grace = going >= baseSpeed * 0.9f ? 0f : grace - Time.fixedDeltaTime;
                want = Mathf.Min(want, Mathf.Max(0f, going));
            }
        }
        speed = pouring ? pourSpeed : Mathf.MoveTowards(speed, want, 14f * Time.fixedDeltaTime);
        if (!pouring) front += speed * Time.fixedDeltaTime;
        Gap = at - front;
        if (rolling && !stopped)
        {
            SmallestGap = Mathf.Min(SmallestGap, Gap);
            if (Gap <= 0f) Caught = true;
        }
        UpdateRumble(); // 추가 생성(20일차)
        if (!rolling) return;
        foreach (Rock rock in rocks) Roll(rock);
    }

    private void Roll(Rock rock)
    {
        float target = pouring ? lipAt - 8f - rock.Lag * 1.4f : front - 1.5f - rock.Lag;
        if (rock.Parked)
        {
            if (target > 1f && Time.fixedTime > rock.NextTry && (!stopped || pouring)) Drop(rock, target);
            return;
        }

        Vector3 position = rock.Body.position;
        while (rock.Node < path.Count - 1 && (path[rock.Node + 1] - position).sqrMagnitude < (path[rock.Node] - position).sqrMagnitude) rock.Node++;
        while (rock.Node > 0 && (path[rock.Node - 1] - position).sqrMagnitude < (path[rock.Node] - position).sqrMagnitude) rock.Node--;
        Vector3 forward = tangent[rock.Node], right = Vector3.Cross(Vector3.up, forward), local = position - path[rock.Node];
        float along = distance[rock.Node] + Vector3.Dot(local, forward);
        if (pouring && !rock.Fallen && along > lipAt && local.y < -5f)
        {
            // 협곡 바닥에 잠깐 쌓였다가 다시 위에서 쏟아진다.
            rock.Fallen = true;
            rock.NextTry = Time.fixedTime + 2f;
            Poured++;
        }
        bool lost = pouring ? rock.Fallen && Time.fixedTime > rock.NextTry || local.y < -40f : local.y < -14f || Mathf.Abs(along - target) > 35f;
        if (lost)
        {
            Park(rock, 0.1f + Random.value * 0.5f);
            return;
        }

        Vector3 velocity = rock.Body.linearVelocity;
        if (local.y < -1.5f) return; // 길 밖으로 떨어지는 중에는 중력에만 맡긴다.
        if (pouring && along > lipAt) return;
        float wanted = pouring ? speed : speed + Mathf.Clamp((target - along) * 1.5f, -8f, 8f);
        float push = Mathf.Clamp((wanted - Vector3.Dot(velocity, forward)) * 4f, -30f, 30f);
        float aside = Mathf.Clamp((rock.Side - Vector3.Dot(local, right)) * 2f - Vector3.Dot(velocity, right) * 1.5f, -14f, 14f);
        rock.Body.AddForce(forward * push + right * aside, ForceMode.Acceleration);

        if (dust != null && Random.value < 0.06f)
        {
            ParticleSystem.EmitParams emit = new ParticleSystem.EmitParams
            {
                position = position + Random.insideUnitSphere * rock.Radius,
                velocity = velocity * 0.35f + Vector3.up * Random.Range(0.5f, 2.5f),
                startSize = Random.Range(2.5f, 5.5f),
                startColor = new Color(0.50f, 0.43f, 0.35f, 0.38f),
            };
            TractionReplay.Emit(dust, emit, 1);  // 수정(21일차): 다시 보기가 같은 자리에 다시 뿜게 TractionReplay.Emit으로(기록 중이면 적어 둔다)
        }
    }

    // 앞선 뒤, 바닥이 있는 자리 위에서 떨어뜨린다.
    private void Drop(Rock rock, float at)
    {
        int node = System.Array.BinarySearch(distance, at);
        if (node < 0) node = ~node;
        node = Mathf.Clamp(node, 0, path.Count - 1);
        Vector3 right = Vector3.Cross(Vector3.up, tangent[node]);
        Vector3 over = path[node] + right * rock.Side + Vector3.up * 6f;
        int mask = ~(1 << TractionDebrisImpact.DebrisLayer | 1 << BridgePieceLayer);
        if (!Physics.Raycast(over, Vector3.down, out RaycastHit hit, 10f, mask, QueryTriggerInteraction.Ignore))
        {
            rock.NextTry = Time.fixedTime + 0.2f;
            return;
        }
        rock.Parked = false;
        rock.Node = node;
        rock.Body.isKinematic = false;
        rock.Body.position = hit.point + Vector3.up * (rock.Radius + Random.Range(0.6f, 2.5f));
        rock.Body.rotation = Random.rotation;
        rock.Body.linearVelocity = tangent[node] * speed;
        rock.Body.angularVelocity = right * (speed / rock.Radius);
    }

    private void Park(Rock rock, float wait)
    {
        rock.Parked = true;
        rock.Fallen = false;
        rock.NextTry = Time.fixedTime + wait;
        if (!rock.Body.isKinematic)
        {
            rock.Body.linearVelocity = Vector3.zero;
            rock.Body.angularVelocity = Vector3.zero;
        }
        rock.Body.isKinematic = true;
        rock.Body.position = new Vector3(rocks.IndexOf(rock) * 4f, -500f, 0f);
    }

    private void LateUpdate()
    {
        if (mirror == null) return;
        Vector3 forward = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up);
        if (forward.sqrMagnitude < 0.01f) return;
        forward.Normalize();
        mirror.transform.SetPositionAndRotation(bike.transform.position + Vector3.up * 2.2f - forward * 1.5f,
                                                Quaternion.LookRotation(-forward + Vector3.down * 0.08f));
    }

    private void OnGUI()
    {
        if (!active || !showView || stopped) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, richText = true };
        string color = Gap < 12f ? "#ff5555" : Gap < 25f ? "#ffb347" : "#ffffff";
        string text = Caught ? "<color=#ff5555>산사태에 휩쓸렸다</color>"
                    : rolling ? $"<color={color}>산사태까지 {Mathf.Max(0f, Gap):0} m</color>" : "출발하면 산이 무너진다";
        GUI.Label(new Rect(Screen.width * 0.02f, Screen.height * 0.75f - 36f, Screen.width * 0.24f, 34f), text, style);
    }
}
