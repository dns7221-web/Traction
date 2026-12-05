using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 산사태 다운힐 1단계 시험 — 물체 돌파(드럼통·상자·통나무)와 시소 다리.
//
// 지금까지는 세계에서 오토바이만 물리로 움직였다. 길 위의 물체가 무게대로 밀리고 무너지면 같은 물리라도 눈에 보인다. 헤어핀 앞
// 200 m 직선(498~698 m)에 차례로 놓는다. TractionSurfaceZone·TractionWallTest처럼 메뉴로 켰을 때만 Play 안에 생기고 씬은 바꾸지 않는다.
//
// 자동 시험(Auto)은 속도와 좌우 위치를 바꿔 10번 지나가며, 넘어졌는지와 속도 손실, 운동량(오토바이가 잃은 것 대 물체가 얻은 것)을
// Logs/ObstacleTest.txt에 남긴다.
public class TractionObstacleTest : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    [Header("놓는 자리(중심선 m)")]
    [SerializeField] private float startDistance = 505f;
    [SerializeField] private float barrelsAt = 540f;
    [SerializeField] private float cratesAt = 568f;
    [SerializeField] private float logsAt = 598f;
    [SerializeField] private float seesawAt = 640f;
    [SerializeField] private float endDistance = 664f;

    [Header("무게(kg)")]
    [SerializeField] private float barrelMass = 18f;
    [SerializeField] private float crateMass = 8f;
    [SerializeField] private float logMass = 11f;
    [SerializeField] private float plankMass = 60f;

    [Header("시소 다리(m)")]
    [SerializeField] private float plankLength = 16f;
    [SerializeField] private float plankWidth = 2.8f;
    [SerializeField] private float plankThickness = 0.06f;
    [SerializeField] private float pivotHeight = 1.1f;

    [Header("연습")]
    [SerializeField] private Key placeKey = Key.F7;

    private sealed class Pile
    {
        public string Name;
        public float Distance;
        public readonly List<Rigidbody> Bodies = new List<Rigidbody>();
        public bool Entered, Reported;
        public float EntrySpeed, MinSpeed, EntryTime, PeakMomentum;
    }

    private Mode mode = Mode.Manual;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private TractionDebrisImpact impact;
    private Rigidbody body;

    private readonly List<Pile> piles = new List<Pile>();
    private Transform root;
    private Rigidbody plank;
    private Vector3 plankForward;
    private float plankMin, plankMax;
    private string message = "";
    private float messageUntil;
    private GUIStyle style;
    private bool placeRequested;
    private bool running;
    private Material barrelMaterial, crateMaterial, logMaterial, plankMaterial, standMaterial;

#if UNITY_EDITOR
    private const string SessionKey = "Traction.ObstacleTest";

    public static void RequestRun(Mode requested)
    {
        UnityEditor.SessionState.SetInt(SessionKey, (int)requested);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootFromMenu()
    {
        int value = UnityEditor.SessionState.GetInt(SessionKey, 0);
        if (value == 0) return;
        UnityEditor.SessionState.SetInt(SessionKey, 0);

        foreach (TractionPhysicsProbe probe in FindObjectsByType<TractionPhysicsProbe>(FindObjectsSortMode.None))
        {
            probe.enabled = false;
        }
        new GameObject("TractionObstacleTest (auto)").AddComponent<TractionObstacleTest>().mode = (Mode)value;
    }
#endif

    // 추가 생성(19일차): 다운힐(TractionDownhillRun)이 이 장면을 길에 끼워 넣을 때 쓴다. 놓을 자리와 방향만 받고, 다시 세우기는 그쪽이 맡는다.
    private bool embedded;
    private Vector3 embedOrigin, embedForward;

    public void Embed(Vector3 origin, Vector3 forward)
    {
        embedded = true;
        embedOrigin = origin;
        embedForward = forward;
        barrelsAt = 45f;
        // 통나무에 들린 앞바퀴가 시소 전에 내려앉을 거리를 둔다(시소 앞끝까지 29 → 44 m).
        cratesAt = 66f;
        logsAt = 88f;
        seesawAt = 140f;
        // 공중 길에서는 옆으로 밀리면 떨어지므로 넓힌다. 수정(20일차): 5.5 → 7 m — 물체에 부딪혀 기수가 5° 틀어진 채 판에 오르면 앞바퀴 하중이
        // 4배로 튀는 순간 옆으로 6 m/s 튕겨 판 옆 가장자리(2.75 m)로 떨어진 기록이 있다.
        plankWidth = 7f;
    }

    public void ResetPieces()
    {
        if (root != null) Rebuild();
    }

    // 길을 따라 잰 바이크 위치. 끼워 넣었을 때는 그 자리에서 잰 거리다.
    private float Here => embedded ? Vector3.Dot(body.position - embedOrigin, embedForward) : director.DistanceAlongTrack;

    private IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[Obstacle] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();

        // 레이스 디렉터가 스타트 라인 배치와 자동 탑승을 끝낼 때까지 기다린다.
        if (!embedded) yield return new WaitForSeconds(1.5f);
        impact = bike.GetComponent<TractionDebrisImpact>();
        if (impact == null) impact = bike.gameObject.AddComponent<TractionDebrisImpact>();

        // 수정(21일차): 드럼통·상자·통나무에 그림(TractionTexture, 못 찾으면 예전 단색). 그림은 ComfyUI(SDXL)로 뽑아 손봤다 —
        //   드럼통 = 빨간 칠 철판(drum_b_00001) + 코드로 합성한 위아래 테두리·가운데 고리 두 줄(옆면 UV 가로 = 둘레 1.82 m, 세로 = 높이 0.88 m에
        //     딱 한 장), 뚜껑은 BarrelVisual이 칠만 있는 곳을 보게 한다.
        //   상자 = 낡은 가로 판자(crate_b_00002) 위에 같은 판자를 잘라 만든 테두리·대각 버팀목·못을 합성(그림 모델이 상자 면을 자꾸 입체로
        //     그려서) — 기본 Cube의 면마다 0~1 UV에 한 면 그림이 그대로 들어간다.
        //   통나무 = 껍질(bark_b_00001) — 기본 Cylinder 옆면 UV(가로 = 둘레, 세로 = 길이)에, 둘레 1 m·길이 3.2 m라 0.5 m에 한 장이 되게 (2, 6.4).
        //   색은 모두 예전 단색의 평균에 맞췄다.
        barrelMaterial = TractionTexture.Make("Metal_Drum", new Color(0.75f, 0.28f, 0.18f), Vector2.one, 0.25f);
        crateMaterial = TractionTexture.Make("Wood_Crate", new Color(0.72f, 0.55f, 0.32f), Vector2.one);
        logMaterial = TractionTexture.Make("Wood_LogBark", new Color(0.42f, 0.30f, 0.20f), new Vector2(2f, 6.4f));
        // 수정(21일차): 시소 판자·받침대도 다리 판자 그림(Wood_Plank, 1 m에 한 장)을 예전 단색에 맞춰 곱해서 — UV는 BuildSeesaw에서 BoxUV로.
        standMaterial = TractionTexture.Make("Wood_Plank", new Color(0.42f, 0.30f, 0.20f), Vector2.one, 0.05f);
        TractionTexture.Tint(standMaterial, new Color(0.42f, 0.30f, 0.20f), TractionTexture.WoodPlankColor);
        plankMaterial = TractionTexture.Make("Wood_Plank", new Color(0.55f, 0.42f, 0.28f), Vector2.one, 0.05f); // 예전 색과 거의 같아 그대로

        Rebuild();
        if (embedded) { running = true; yield break; }
        Place(0f, 0f);
        Debug.Log($"[Obstacle] 드럼통 {barrelsAt:0} · 상자 {cratesAt:0} · 통나무 {logsAt:0} · 시소 {seesawAt:0} m. {placeKey} = 다시 놓고 {startDistance:0} m에 세우기");
        if (mode == Mode.Auto) StartCoroutine(AutoRuns());
        else running = true;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (!embedded && keyboard != null && keyboard[placeKey].wasPressedThisFrame) placeRequested = true;
    }

    private void FixedUpdate()
    {
        if (body == null || director == null) return;
        if (placeRequested)
        {
            placeRequested = false;
            Rebuild();
            Place(0f, 0f);
            return;
        }
        if (running) Measure();
    }

    // ---------- 놓기

    private void Rebuild()
    {
        if (root != null) Destroy(root.gameObject);
        root = new GameObject("Obstacles").transform;
        piles.Clear();
        plankMin = float.PositiveInfinity;
        plankMax = float.NegativeInfinity;

        BuildBarrels();
        BuildCrates();
        BuildLogs();
        BuildSeesaw();
        // 쌓아 둔 것이 놓는 순간의 작은 겹침 때문에 저절로 무너지지 않게 재워 둔다. 부딪히면 깨어난다.
        foreach (Pile pile in piles)
        {
            foreach (Rigidbody debris in pile.Bodies) debris.Sleep();
        }
    }

    private void Frame(float distance, out Vector3 center, out Vector3 forward, out Vector3 right)
    {
        if (embedded)
        {
            forward = embedForward;
            right = Vector3.Cross(Vector3.up, forward);
            center = embedOrigin + forward * distance;
            return;
        }
        forward = director.PointAtDistance(distance + 3f) - director.PointAtDistance(distance - 3f);
        forward.y = 0f;
        forward.Normalize();
        right = Vector3.Cross(Vector3.up, forward);
        center = director.PointAtDistance(distance);
        center.y = GroundHeight(center);
    }

    private Pile NewPile(string name, float distance)
    {
        Pile pile = new Pile { Name = name, Distance = distance };
        piles.Add(pile);
        return pile;
    }

    // 세운 드럼통 피라미드: 5-4-3.
    private void BuildBarrels()
    {
        const float radius = 0.29f, height = 0.88f;
        Pile pile = NewPile("드럼통", barrelsAt);
        Frame(barrelsAt, out Vector3 center, out _, out Vector3 right);
        for (int row = 0; row < 3; row++)
        {
            int count = 5 - row;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = center + right * ((i - (count - 1) * 0.5f) * (radius * 2f + 0.02f)) + Vector3.up * (height * (row + 0.5f) + 0.005f * row);
                pile.Bodies.Add(MakeCylinder("Barrel", p, Quaternion.identity, radius, height, barrelMass, barrelMaterial));
            }
        }
    }

    // 나무 상자 벽: 6칸 × 4단.
    private void BuildCrates()
    {
        const float size = 0.5f;
        Pile pile = NewPile("상자", cratesAt);
        Frame(cratesAt, out Vector3 center, out Vector3 forward, out Vector3 right);
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        for (int row = 0; row < 4; row++)
        {
            for (int i = 0; i < 6; i++)
            {
                Vector3 p = center + right * ((i - 2.5f + (row % 2) * 0.25f) * (size + 0.01f)) + Vector3.up * ((row + 0.5f) * size + 0.004f * row);
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetPositionAndRotation(p, rotation);
                go.transform.localScale = Vector3.one * size;
                pile.Bodies.Add(MakeBody(go, "Crate", crateMass, crateMaterial));
            }
        }
    }

    // 길을 가로막고 누운 통나무: 3-2-1.
    private void BuildLogs()
    {
        const float radius = 0.16f, length = 3.2f;
        Pile pile = NewPile("통나무", logsAt);
        Frame(logsAt, out Vector3 center, out Vector3 forward, out Vector3 right);
        Quaternion rotation = Quaternion.FromToRotation(Vector3.up, right);
        for (int row = 0; row < 3; row++)
        {
            int count = 3 - row;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = center + forward * ((i - (count - 1) * 0.5f) * (radius * 2f + 0.005f)) + Vector3.up * (radius + row * radius * 1.74f);
                pile.Bodies.Add(MakeCylinder("Log", p, rotation, radius, length, logMass, logMaterial, false));
            }
        }
    }

    // 바퀴가 판을 누르는 힘은 따로 걸지 않는다 — WheelCollider가 밟은 물체에 힘을 돌려준다(끄고 켜서 비교: 꺼도 −8°까지 넘어갔다).
    // 시소 다리: 가운데 경첩(HingeJoint). 무게중심을 조금 앞쪽(들어오는 쪽)에 둬서 늘 그쪽 끝이 내려가 있다.
    private void BuildSeesaw()
    {
        Frame(seesawAt, out Vector3 center, out Vector3 forward, out _);
        plankForward = forward;
        Vector3 position = center + Vector3.up * pivotHeight;

        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "SeesawPlank";
        go.transform.SetParent(root, true);
        go.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward, Vector3.up));
        go.transform.localScale = new Vector3(plankWidth, plankThickness, plankLength);
        go.GetComponent<MeshRenderer>().sharedMaterial = plankMaterial;
        TractionTexture.BoxUV(go); // 추가 생성(21일차): 나뭇결이 판 길이(z)를 따라 1 m에 한 장
        // 앞에서 밀려온 통나무가 판과 바이크 사이에 끼어 고꾸라졌다(두 번째 시험 100 km/h). 판은 물체와 부딪히지 않는다.
        go.GetComponent<Collider>().excludeLayers = 1 << TractionDebrisImpact.DebrisLayer;

        plank = go.AddComponent<Rigidbody>();
        plank.mass = plankMass;
        plank.angularDamping = 0.8f;
        plank.interpolation = RigidbodyInterpolation.Interpolate;
        plank.automaticCenterOfMass = false;
        plank.centerOfMass = new Vector3(0f, 0f, -0.35f);

        HingeJoint hinge = go.AddComponent<HingeJoint>();
        hinge.anchor = Vector3.zero;
        hinge.axis = Vector3.right;
        float tilt = Mathf.Asin(Mathf.Clamp01(pivotHeight / (plankLength * 0.5f))) * Mathf.Rad2Deg;
        hinge.limits = new JointLimits { min = -tilt, max = tilt };
        hinge.useLimits = true;

        // 받침대(보이기만 한다).
        GameObject stand = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(stand.GetComponent<Collider>());
        stand.transform.SetParent(root, true);
        stand.transform.SetPositionAndRotation(center + Vector3.up * (pivotHeight * 0.45f), go.transform.rotation);
        stand.transform.localScale = new Vector3(plankWidth, pivotHeight * 0.9f, 0.3f);
        stand.GetComponent<MeshRenderer>().sharedMaterial = standMaterial;
        TractionTexture.BoxUV(stand, 1); // 추가 생성(21일차): 판자와 다른 무늬 자리
    }

    // 추가 생성(20일차): 드럼통 부딪힘용 10각기둥 — 한 번 만들어 모든 드럼통이 같이 쓴다.
    private static Mesh barrelHull;

    // 추가 생성(21일차): 드럼통 보이는 메시. 기본 Cylinder의 뚜껑 UV는 원을 0~1 사각형에 펼친 것이라 옆면 그림(테두리·고리 띠 포함)이
    //   통째로 뚜껑에 찍힌다. 뚜껑 정점의 UV만 옆면 그림에서 띠가 없는 칠 부분(가운데 고리 두 줄 사이)으로 좁혀 넣는다 —
    //   지름 0.58 m 뚜껑에 옆면의 0.255 × 0.255 m 칸(가로 0.14·세로 0.29)을 같은 비율로. 한 번 만들어 모든 드럼통이 같이 쓴다.
    private static Mesh barrelVisual;

    private static Mesh BarrelVisual(Mesh source)
    {
        if (barrelVisual != null) return barrelVisual;
        barrelVisual = Instantiate(source);
        barrelVisual.name = "BarrelVisual";
        Vector3[] normals = barrelVisual.normals;
        Vector2[] uvs = barrelVisual.uv;
        for (int i = 0; i < uvs.Length; i++)
        {
            if (Mathf.Abs(normals[i].y) < 0.5f) continue;   // 옆면은 그대로
            uvs[i] = new Vector2(0.05f + uvs[i].x * 0.14f, 0.355f + uvs[i].y * 0.29f);
        }
        barrelVisual.uv = uvs;
        barrelVisual.RecalculateTangents();
        return barrelVisual;
    }

    // 수정(20일차): standing — 세우는 드럼통만 볼록 메시, 눕히는 통나무는 기본 캡슐 그대로.
    private Rigidbody MakeCylinder(string name, Vector3 position, Quaternion rotation, float radius, float height, float mass, Material material, bool standing = true)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        // 기본 원기둥의 콜라이더는 캡슐이라 세워 놓으면 둥근 바닥으로 쓰러진다. 볼록 메시로 바꾼다.
        // 수정(20일차): 렉 기록(12-03 F9)에서 다운힐 첫 구간 물체 42개가 한꺼번에 흩어지는 2.5초 동안 물리 한 스텝이 7~16 ms(평소 0.3 ms)였다.
        //   볼록 메시끼리 맞닿는 계산은 꼭짓점이 많을수록 비싸다. 보이는 원기둥(20각, 볼록 껍데기 40꼭짓점)은 그대로 두고 부딪힘 모양만
        //   10각기둥(20꼭짓점)으로 줄인다. 통나무는 누워 있어 둥근 끝(반지름 0.16 m)이 티가 안 나므로 캡슐을 그대로 쓴다 — 캡슐은
        //   수식으로 바로 접촉을 구해 볼록 메시보다 훨씬 싸다.
        if (standing)
        {
            MeshFilter filter = go.GetComponent<MeshFilter>();
            filter.sharedMesh = BarrelVisual(filter.sharedMesh); // 추가 생성(21일차): 뚜껑에 띠가 찍히지 않게
            Destroy(go.GetComponent<Collider>());
            MeshCollider collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = BarrelHull();
            collider.convex = true;
        }
        go.transform.SetPositionAndRotation(position, rotation);
        go.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
        return MakeBody(go, name, mass, material);
    }

    // 추가 생성(20일차): 기본 원기둥과 같은 크기(반지름 0.5, 높이 −1~1)의 10각기둥. 꼭짓점이 원 위에 있어 보이는 원기둥보다 밖으로 나가지 않는다
    // (나란히 0.02 m 띄워 세운 드럼통이 처음부터 겹치지 않는다). 유니티 기본 Cylinder에 맞춘 이유: 같은 localScale을 그대로 쓰려고.
    private static Mesh BarrelHull()
    {
        if (barrelHull != null) return barrelHull;
        const int sides = 10;
        Vector3[] vertices = new Vector3[sides * 2];
        for (int i = 0; i < sides; i++)
        {
            float angle = i * Mathf.PI * 2f / sides;
            Vector3 ring = new Vector3(Mathf.Cos(angle) * 0.5f, 0f, Mathf.Sin(angle) * 0.5f);
            vertices[i] = ring + Vector3.down;
            vertices[i + sides] = ring + Vector3.up;
        }
        // 볼록 메시는 꼭짓점으로 껍데기를 다시 만들지만 삼각형이 없는 메시는 받지 않으므로 옆면과 위아래 면을 넣는다.
        var triangles = new System.Collections.Generic.List<int>();
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            triangles.AddRange(new[] { i, i + sides, j + sides, i, j + sides, j });
            if (i >= 1 && i < sides - 1)
            {
                triangles.AddRange(new[] { 0, i + 1, i });
                triangles.AddRange(new[] { sides, sides + i, sides + i + 1 });
            }
        }
        barrelHull = new Mesh { name = "BarrelHull10" };
        barrelHull.SetVertices(vertices);
        barrelHull.SetTriangles(triangles, 0);
        barrelHull.RecalculateBounds();
        return barrelHull;
    }

    private Rigidbody MakeBody(GameObject go, string name, float mass, Material material)
    {
        go.name = name;
        go.layer = TractionDebrisImpact.DebrisLayer;
        go.transform.SetParent(root, true);
        go.GetComponent<MeshRenderer>().sharedMaterial = material;
        Rigidbody debris = go.AddComponent<Rigidbody>();
        debris.mass = mass;
        debris.interpolation = RigidbodyInterpolation.Interpolate;
        debris.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        // 겹쳐 놓인 물체를 떼어 낼 때 폭발하듯 튀지 않게 한다.
        debris.maxDepenetrationVelocity = 4f;
        // 추가 생성(20일차): 충돌음 — 드럼통은 금속, 상자·통나무는 나무. 바이크에 받히거나 서로·땅에 부딪힐 때 그 세기(충격량÷질량)만큼 난다.
        //   쌓아 둘 때의 작은 겹침은 속도 변화가 1.5 m/s에 못 미쳐 소리가 나지 않는다. 소리는 직접 타는 다운힐(Prepare)에서만.
        TractionImpactAudio.Kind kind = name == "Barrel" ? TractionImpactAudio.Kind.Barrel
                                      : name == "Log" ? TractionImpactAudio.Kind.Log : TractionImpactAudio.Kind.Crate;
        go.AddComponent<TractionImpactSound>().Set(kind, Random.Range(0.95f, 1.05f));
        return debris;
    }

    private static float GroundHeight(Vector3 point)
    {
        float best = float.NegativeInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * 100f, Vector3.down, 300f))
        {
            if (hit.collider is TerrainCollider || hit.collider.TryGetComponent(out TractionRoadSurface _)) best = Mathf.Max(best, hit.point.y);
        }
        return float.IsNegativeInfinity(best) ? point.y : best;
    }

    private void Place(float speed, float offset)
    {
        Frame(startDistance, out Vector3 center, out Vector3 forward, out Vector3 right);
        Vector3 position = center + right * offset + Vector3.up * 0.62f;
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        body.linearVelocity = forward * speed;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        // 앞선 시험에서 헛돌던 바퀴 회전이 남아 있으면 세우자마자 튀어 나간다(첫 시험: 75 km/h로 세웠는데 101 km/h로 진입).
        bike.FrontWheel.rotationSpeed = speed / bike.FrontWheel.radius * Mathf.Rad2Deg;
        bike.RearWheel.rotationSpeed = speed / bike.RearWheel.radius * Mathf.Rad2Deg;
        bike.transform.SetPositionAndRotation(position, rotation);
    }

    // ---------- 재기

    private float Along(Vector3 forward) => Vector3.Dot(body.linearVelocity, forward);

    private void Measure()
    {
        float here = Here;
        if (embedded && Mathf.Abs(body.position.y - embedOrigin.y) > 6f) return;
        foreach (Pile pile in piles)
        {
            if (pile.Reported) continue;
            Frame(pile.Distance, out _, out Vector3 forward, out _);
            float speed = Along(forward);
            if (!pile.Entered)
            {
                if (here < pile.Distance - 3f || here > pile.Distance + 5f) continue;
                pile.Entered = true;
                pile.EntryTime = Time.fixedTime;
                pile.EntrySpeed = pile.MinSpeed = speed;
                impact.ImpulseSum = 0f;
            }

            pile.MinSpeed = Mathf.Min(pile.MinSpeed, speed);
            float momentum = 0f;
            foreach (Rigidbody debris in pile.Bodies) momentum += debris.mass * Vector3.Dot(debris.linearVelocity, forward);
            pile.PeakMomentum = Mathf.Max(pile.PeakMomentum, momentum);

            if (here > pile.Distance + 8f || Time.fixedTime - pile.EntryTime > 2.5f) ReportPile(pile);
        }

        if (plank != null)
        {
            float tilt = Mathf.Asin(Mathf.Clamp(plank.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            // 올라타기 전(내려와 있던 쪽)과 가운데를 넘은 뒤를 따로 잰다.
            if (here < seesawAt) plankMax = Mathf.Max(plankMax, tilt);
            else plankMin = Mathf.Min(plankMin, tilt);
        }
    }

    private void ReportPile(Pile pile)
    {
        pile.Reported = true;
        int moved = 0;
        float movedMass = 0f;
        foreach (Rigidbody debris in pile.Bodies)
        {
            if (debris.linearVelocity.sqrMagnitude < 0.04f && debris.IsSleeping()) continue;
            moved++;
            movedMass += debris.mass;
        }
        float loss = pile.EntrySpeed > 1f ? (pile.EntrySpeed - pile.MinSpeed) / pile.EntrySpeed * 100f : 0f;
        Report($"{pile.Name}: {pile.EntrySpeed * 3.6f:0} → {pile.MinSpeed * 3.6f:0} km/h (−{loss:0}%), 움직인 것 {moved}/{pile.Bodies.Count}개 {movedMass:0} kg, " +
               $"운동량 — 바이크가 잃은 {body.mass * (pile.EntrySpeed - pile.MinSpeed):0} / 물체가 얻은 최대 {pile.PeakMomentum:0} N·s");
        lastLoss = loss;
    }

    private float lastLoss;

    // ---------- 자동 시험

    private IEnumerator AutoRuns()
    {
        TractionCrashSequence crash = director.GetComponent<TractionCrashSequence>();
        if (crash != null) crash.enabled = false;
        bike.AutopilotActive = true;

        float[] speeds = { 60f, 60f, 75f, 75f, 75f, 90f, 90f, 90f, 100f, 100f };
        float[] offsets = { 0f, 0.4f, 0f, -0.4f, 0.8f, 0f, 0.4f, -0.8f, 0f, 0.6f };
        int passed = 0;
        List<float> losses = new List<float>();
        for (int run = 0; run < speeds.Length; run++)
        {
            Rebuild();
            Place(speeds[run] / 3.6f, offsets[run]);
            running = true;
            Report($"[{run + 1}] {speeds[run]:0} km/h, 좌우 {offsets[run]:+0.0;-0.0;0.0} m");
            float began = Time.time, maxLean = 0f, maxPitch = 0f, air = 0f, maxSide = 0f;
            string result = "시간 초과";
            while (Time.time - began < 14f)
            {
                yield return new WaitForFixedUpdate();
                Steer(speeds[run] / 3.6f, offsets[run], out float side);
                maxSide = Mathf.Max(maxSide, Mathf.Abs(side - offsets[run]));
                maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));
                maxPitch = Mathf.Max(maxPitch, Mathf.Abs(Mathf.Asin(Mathf.Clamp(bike.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg));
                if (!bike.IsGrounded) air += Time.fixedDeltaTime;
                if (balance.HasGivenUp) { result = $"넘어짐 @ {director.DistanceAlongTrack:0} m"; break; }
                if (director.DistanceAlongTrack > endDistance && director.DistanceAlongTrack < endDistance + 40f) { result = "통과"; break; }
            }
            foreach (Pile pile in piles) if (pile.Entered && !pile.Reported) ReportPile(pile);
            foreach (Pile pile in piles) if (pile.Entered && pile.EntrySpeed > 1f) losses.Add((pile.EntrySpeed - pile.MinSpeed) / pile.EntrySpeed * 100f);
            if (result == "통과") passed++;
            Report($"[{run + 1}] {result} — {Time.time - began:0.0}초, 최대 린 {maxLean:0}°, 최대 피치 {maxPitch:0}°, 옆으로 {maxSide:0.0} m, 체공 {air:0.00}초, " +
                   $"시소 올라탈 때 {plankMax:0.0}° → 넘은 뒤 {plankMin:0.0}°");
            running = false;
        }
        float sum = 0f, worst = 0f;
        foreach (float loss in losses) { sum += loss; worst = Mathf.Max(worst, loss); }
        Report($"끝: {passed}/{speeds.Length} 통과, 속도 손실 평균 {(losses.Count > 0 ? sum / losses.Count : 0f):0}%·최대 {worst:0}%");
        bike.AutopilotActive = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    // 중심선에서 offset만큼 떨어진 직선을 따라간다(위치·옆 속도 PD).
    private void Steer(float targetSpeed, float offset, out float side)
    {
        Frame(director.DistanceAlongTrack, out Vector3 center, out _, out Vector3 right);
        side = Vector3.Dot(body.position - center, right);
        float speed = Mathf.Max(2f, bike.ForwardSpeed);
        float wanted = Mathf.Clamp(-1.2f * (side - offset) - 2f * Vector3.Dot(body.linearVelocity, right), -5f, 5f);
        float steer = Mathf.Atan(wanted * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg;
        bike.AutopilotSteer = Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimit), -1f, 1f);
        bike.AutopilotThrottle = Mathf.Clamp01((targetSpeed - bike.ForwardSpeed) * 0.5f);
        bike.AutopilotBrake = 0f;
    }

    private void Report(string line)
    {
        // 수정(20일차): 호출 기록(스택) 없이 남긴다 — 다운힐에 끼워 탈 때 물체 더미를 지나며 남기는 이 줄이 화면을 끊었다
        // (12-03 렉 미터: 그 판 첫 로그에서 스크립트 FixedUpdate 43~49 ms, 그 뒤로도 한 줄에 4~6 ms. 다운힐 Report와 같은 방식).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[Obstacle] " + line);
        message = line;
        messageUntil = Time.time + 3f;
#if UNITY_EDITOR
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "ObstacleTest.txt"), $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n");
#endif
    }

    private void OnGUI()
    {
        if (Time.time > messageUntil) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 20, alignment = TextAnchor.MiddleCenter };
        GUI.Label(new Rect(0f, Screen.height * 0.12f, Screen.width, 60f), message, style);
    }
}
