using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 산사태 탈출 다운힐 — 시험장 네 개를 한 길로 잇는다.
//
// 물체 돌파·시소(TractionObstacleTest) → 끊긴 길 벽 타기(TractionGapTest) → 출렁다리·무너지는 길(TractionBridgeTest) → 협곡 점프
// (TractionJumpTest) 순으로, 사이사이를 내리막 길로 잇는다. 각 장면은 시험장 코드를 그대로 쓰고 놓을 자리와 방향만 넘긴다(Embed).
// 다시 세우기·골인·시간은 여기서 맡는다. 떨어지면 그 장면 앞 내리막 길에 다시 선다.
//
// Tools > Traction > Try Downhill을 누르면 Play 안에만 생긴다. 씬과 지형은 바꾸지 않는다.
public class TractionDownhillRun : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    [SerializeField] private Vector3 top = new Vector3(-150f, 66f, 45f);
    [SerializeField] private float connectorLength = 60f;
    [SerializeField] private float connectorDrop = 4f;
    [SerializeField] private float roadWidth = 16f;
    [Tooltip("이음길 S자가 옆으로 비켜 가는 거리(m). 급한 쪽은 물체 구간 뒤 한 곳만.")]
    [SerializeField] private float sharpSway = 9f;
    [SerializeField] private float gentleSway = 5f;
    [SerializeField] private float dirtSway = 9f;
    [Tooltip("벽·다리 밖의 길에서 가운데로 돌아오는 조향을 섞는 비율. 벽과 다리는 그 장면이 따로 돕는다. 힘은 더하지 않는다.")]
    [SerializeField, Range(0f, 1f)] private float steerAssist = 0.8f;
    // 추가 생성(20일차): 직접 탈 때 위의 조향 보조를 쓸지. 사용자 결정으로 끔 — 보조가 휙휙 꺾어 길을 벗어나게 했고, 흙길에서 미끄러질 때
    // 카운터 조향까지 대신 해 버려 "접지력을 잃고 되찾는" 걸 플레이어가 하는 게 아니었다. 자동 시험(키보드 흉내 포함)은 그대로 보조를 쓴다.
    [SerializeField] private bool manualAssist = false;
    [Tooltip("좌우 키를 누르고 있을 때 따라갈 자리를 옮기는 폭(m).")]
    [SerializeField] private float keyOffset = 2f;
    // 추가 생성(20일차): 직접 탈 때 조향 보조가 휙휙 꺾던 것(사용자 확인). 키를 누르면 따라갈 선이 keyOffset만큼 순간이동하던 것을
    // keyLineSeconds에 걸쳐 옮기고, 길 가운데에서 벗어났을 때 되돌리는 힘을 5 → assistPull m/s²(린 약 17°)로 낮춘다.
    // 흙길에서 미끄러져 밖으로 밀린 뒤 점프 진입로에서 린 31°로 확 잡아당겼다가 반대로 넘어가며 이륙하던 기록이 있다.
    [SerializeField] private float keyLineSeconds = 0.4f;
    [SerializeField] private float assistPull = 3f;
    private float keyLine;
    [SerializeField] private Key placeKey = Key.F7;
    // WheelCollider의 감쇠는 밟은 물체와의 상대 속도에 걸리고 당기는 쪽으로도 작용한다. 판자가 아래로 꺼질 때 바퀴가 차체를 끌어내려(하중 −8,700~
    // −14,000 N) 뒷바퀴가 뜨고, 앞바퀴로만 달리는 동안 기수가 돌아가 떨어졌다. 줄인 쪽은 16번 모두 건넜고 그대로는 16번 중 11번이었다.
    // 추가 생성(20일차): 점프 직전에 방향을 고치던 회전이 공중에서도 그대로 남아 2.6초 동안 기수가 10.7°까지 돌았고, 착지 순간 타이어가 속도를
    // 그쪽으로 꺾어(옆으로 초속 10 m) 착지면 밖으로 나갔다(낙석을 피한 뒤 130 km/h). 두 바퀴가 다 떠 있는 동안에만 기수를 날아가는 방향으로
    // 맞춘다. 땅에서 같은 일을 하면 린·조향과 부딪혀 9번 모두 넘어졌다.
    [Tooltip("공중에서 기수를 날아가는 방향으로 맞추는 세기(rad/s² per rad)와 감쇠.")]
    [SerializeField] private float airHeadingGain = 12f;
    [SerializeField] private float airHeadingDamping = 6f;
    [Tooltip("출렁다리·무너지는 길에서 서스펜션 감쇠에 곱하는 값.")]
    [SerializeField, Range(0.1f, 1f)] private float bridgeDamper = 0.35f;

    private sealed class Section
    {
        public string Name;
        public Vector3 Point, Forward;
        public float Low;
        public System.Action Reset;
    }

    private Mode mode = Mode.Manual;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private Material material;
    // 추가 생성(21일차, 셋째): 아스팔트 그림은 길 면에만. 전에는 material에 바로 입혀서, material을 복사하는 흙길·제동 표지판까지
    //   아스팔트 그림·노멀이 따라갔다(흰 표지판이 짙은 아스팔트 무늬가 됨). 상자 UV인 기둥에도 무늬가 늘어져 보였다.
    private Material asphalt;
    private GUIStyle style;

    private readonly List<Section> sections = new List<Section>();

    // 추가 생성(20일차): 소리 녹음기(TractionAudioRecorder)가 몇 초에 어느 장면이었는지 적을 때 읽는다.
    public string SectionName => current >= 0 && current < sections.Count ? sections[current].Name : "";
    // 추가 생성(21일차): 다시 보기 기록기(TractionReplay)가 판이 처음부터 시작됐는지(시작 시각이 바뀜·다시 선 횟수 0)·골인했는지 읽는다.
    public bool IsManualRun => ready && mode == Mode.Manual;
    public float RunStartedAt => startedAt;
    public bool RunFinished => finished;
    public int RunRetries => retries;
    private readonly List<Vector3> path = new List<Vector3>();
    private Vector3 finishPoint, finishForward, lip;
    private Camera finale;
    private float finaleUntil;
    private int current, nearest, retries;
    private TractionRockslide rockslide;
    private GameObject lastRoad;
    private TractionRockfall rockfall;
    private readonly List<int> rockSpots = new List<int>(); // 바위가 떨어질 길 번호
    private int gapFrom, gapTo, bridgeFrom, bridgeTo, sharpFrom, sharpTo; // 벽·다리가 차지하는 길 번호
    private bool ready, finished, placeRequested, softened, keyPlaced;
    private JointSpring frontSpring, rearSpring;
    private float startedAt, finishTime, fallenAt = -1f;

#if UNITY_EDITOR
    private const string SessionKey = "Traction.DownhillRun";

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
        Launch((Mode)value);
    }
#endif

    // 추가 생성(20일차): 그냥 Play를 누르면 다운힐(직접 타기)로 시작한다 — 대표 맵(사용자 결정). 빌드에서도 같다.
    // 에디터에서는 Tools > Traction > Play Starts Downhill로 끌 수 있다(끄면 예전처럼 능선 서킷).
    public const string DefaultKey = "Traction.PlayStartsDownhill";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootByDefault()
    {
#if UNITY_EDITOR
        if (!UnityEditor.EditorPrefs.GetBool(DefaultKey, true)) return;
#endif
        new GameObject("DownhillDefaultStart").AddComponent<DefaultStart>();
    }

    // Tools 메뉴의 다른 시험(벽·점프·완주 시험 등)은 같은 순간(AfterSceneLoad)에 자기 오브젝트를 만드는데, 그 순서는 정해져 있지 않다.
    // 그래서 한 단계 미뤄(Start) 아무 시험도 없고 레이스 씬(레이스 디렉터가 있음)일 때만 다운힐을 띄운다.
    private sealed class DefaultStart : MonoBehaviour
    {
        private void Start()
        {
            bool busy = FindAnyObjectByType<TractionRaceDirector>() == null
                        || FindAnyObjectByType<TractionDownhillRun>() != null || FindAnyObjectByType<TractionLapTest>() != null
                        || FindAnyObjectByType<TractionWallTest>() != null || FindAnyObjectByType<TractionObstacleTest>() != null
                        || FindAnyObjectByType<TractionGapTest>() != null || FindAnyObjectByType<TractionBridgeTest>() != null
                        || FindAnyObjectByType<TractionJumpTest>() != null || FindAnyObjectByType<TractionSurfaceZone>() != null
                        || FindAnyObjectByType<TractionRideRecorder>() != null || FindAnyObjectByType<TractionBodyShakeTrace>() != null;
            if (!busy) Launch(Mode.Manual);
            Destroy(gameObject);
        }
    }

    // 수정(20일차): 메뉴로 띄울 때와 그냥 Play일 때가 같은 길을 쓰도록 나눴다.
    private static void Launch(Mode mode)
    {
        foreach (TractionPhysicsProbe probe in FindObjectsByType<TractionPhysicsProbe>(FindObjectsSortMode.None))
        {
            probe.enabled = false;
        }
        new GameObject("TractionDownhillRun (auto)").AddComponent<TractionDownhillRun>().mode = mode;
    }

    private IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[Downhill] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();
        director.ShowHud = false; // 한 번 내려가는 길이라 랩 표시는 뜻이 없다.
        frontSpring = bike.FrontWheel.suspensionSpring;
        rearSpring = bike.RearWheel.suspensionSpring;
        material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        // 수정(20일차): 회갈색이면 흙길과 구분이 안 돼서 짙은 아스팔트 회색으로.
        material.SetColor("_BaseColor", new Color(0.20f, 0.20f, 0.22f));
        material.SetFloat("_Smoothness", 0.05f);
        // 추가 생성(21일차): 아스팔트 그림(그림이 없으면 위 단색 그대로). 수정(셋째): 복사본에만 — material은 단색으로 남긴다.
        asphalt = new Material(material);
        TractionAsphalt.Apply(asphalt);

        // 1) 물체 돌파와 시소
        Vector3 at = top, forward = Vector3.right;
        // 출발 자리 뒤의 비탈. 산사태가 여기서 쏟아져 내려온다(달리는 길은 길어지지 않는다).
        Road(at - forward * 60f + Vector3.up * 18f, forward, 60f, 18f, 18f);
        TractionObstacleTest obstacles = Child<TractionObstacleTest>("Obstacles");
        obstacles.Embed(at + forward * 10f, forward);
        AddSection("물체 돌파", at + forward * 4f, forward, at.y, obstacles.ResetPieces);
        // 시소가 점프대가 되어 20~30 m를 날아가므로 뒤에 착지할 평지를 넉넉히 둔다(180 m일 때 꺾이는 곳에 떨어져 8번 중 7번 실패).
        rockSpots.Add(path.Count + 104); // 시소에서 내려앉은 뒤(208 m)
        // 수정(20일차): 폭 18 → 24 m. 시소에서 옆으로 6 m/s 튕긴 뒤 길 가운데에서 9 m를 넘어 떨어졌다 — 보조 없이 손으로 되잡을 여유를 둔다.
        Road(at, forward, 235f, 0f, 24f);
        at += forward * 235f;
        yield return null;

        // 2) 끊긴 길 벽 타기
        TractionGapTest gap = Child<TractionGapTest>("Gap");
        Section gapSection = AddSection("벽 타기", at + forward * 2f, forward, 0f, gap.ResetPieces);
        // 급한 S자(반경 약 41 m) — 브레이크로 70 km/h 남짓까지 줄이고 들어가야 한다. 이 이음길에는 낙석을 두지 않는다.
        BrakeBoards(at, forward, 10f);
        // 뒤 12 m는 곧게 — 벽 장면의 진입로는 폭 6 m라 누운 채 들어가면 떨어졌다.
        sharpFrom = path.Count - 20; // 제동 표지(약 60 m 앞)부터
        at = Connector(at, forward, sharpSway, 0.8f);
        sharpTo = path.Count;
        gapSection.Low = at.y;
        gap.Embed(at, Mathf.Atan2(forward.z, forward.x), 45f, 35f, at.y - 12f);
        yield return null;
        yield return null;
        int gapStart = path.Count;
        path.AddRange(gap.Centerline);
        gapTo = path.Count + 1;
        // 벽 장면이 스스로 돕기 시작하는 곳(진입로 약 28 m)까지는 이쪽 보조가 맡아 S자에서 나온 기울기를 펴고 줄을 맞춘다. 장면 첫머리에서
        // 넘겼더니 S자 끝의 조향 보조 값이 그대로 남아 곧은 진입로에서 계속 돌았다(8번 중 6번 추락).
        gapFrom = gapStart;
        while (gapFrom < gapTo - 3 && Vector3.Distance(path[gapFrom], path[gapStart]) < 28f) gapFrom++;
        at = gap.EndPoint;
        forward = gap.EndForward;

        // 3) 출렁다리와 무너지는 길
        TractionBridgeTest bridge = Child<TractionBridgeTest>("Bridge");
        Section bridgeSection = AddSection("출렁다리", at + forward * 2f, forward, 0f, bridge.ResetPieces);
        at = Connector(at, forward, -gentleSway);
        bridgeSection.Low = at.y;
        bridge.Embed(at, forward, 15f, 20f, at.y - 12f);
        yield return null;
        yield return null;
        bridgeFrom = path.Count - 4;
        StraightPath(at, at + forward * bridge.Total);
        bridgeTo = path.Count + 4;
        at += forward * bridge.Total;

        // 4) 협곡 점프
        TractionJumpTest jump = Child<TractionJumpTest>("Jump");
        Section jumpSection = AddSection("협곡 점프", at + forward * 2f, forward, 0f, jump.ResetPieces);
        // 수정(20일차): 낙석은 하나만. 14 m 간격 두 개였을 때 첫 바위를 피하려고 키를 누르고 있으면 둘째가 바로 그 선을 겨눠
        // 미끄러운 흙길 S자에서 피할 수 없었다(사용자 '무조건 맞음', 108 → 50 km/h로 두 번 맞은 기록).
        rockSpots.Add(path.Count + 7);
        // 흙길 S자(반경 약 64 m): 실제 μ 0.86에서 약 84 km/h를 넘으면 꼬리가 미끄러지고, 뒤의 아스팔트 진입로(55 m)에서 다시 붙잡는다.
        // 완만한 S자(반경 115 m)로는 한계에 닿지 않았다(미끄럼 0.04~0.08, 린 약 20°).
        at = Connector(at, forward, dirtSway);
        Dirt(lastRoad);
        jump.Embed(at, forward, 55f, at.y - 14f);
        yield return null;
        yield return null;
        jumpSection.Low = jump.EndPoint.y;
        StraightPath(at, jump.EndPoint);
        lip = jump.Lip;
        finishPoint = jump.EndPoint - forward * 25f;
        finishForward = forward;
        // 골인한 뒤 멈출 자리(달리는 길은 여기서 끝났다).
        Road(jump.EndPoint, forward, 90f, 0f);

        yield return new WaitForSeconds(1.2f);
        director.Respawned += OnRespawned;
        rockslide = Child<TractionRockslide>("Rockslide");
        rockslide.Setup(path, bike, bridgeFrom, bridgeTo, mode == Mode.Manual);
        rockslide.SlowAt(sharpFrom, sharpTo);
        rockfall = Child<TractionRockfall>("Rockfall");
        // 보조 없이 탈 때는 키가 "옮겨 갈 선"이 아니므로 낙석은 지금 자리를 겨눈다(keyOffset 0).
        rockfall.Setup(rockslide, bike, rockSpots, mode == Mode.Manual && !manualAssist ? 0f : keyOffset, mode == Mode.Manual);
        PlaceAt(0, 0f);
        ready = true;
        startedAt = Time.time;
        if (mode == Mode.Manual) StartMusic(); // 추가 생성(20일차): 직접 탈 때만. 자동 시험은 조용히 돈다.
        Debug.Log($"[Downhill] 길 {path.Count * 2f:0} m, 장면 {sections.Count}개, 낙차 {top.y - jump.EndPoint.y:0} m. {placeKey} = 지금 장면 다시");
        if (mode == Mode.Auto) StartCoroutine(AutoRuns());
    }

    private void OnDestroy()
    {
        if (director != null)
        {
            director.Respawned -= OnRespawned;
            director.ShowHud = true;
        }
        if (bike == null) return;
        bike.AssistWeight = 0f;
        Soften(false);
    }

    private void OnRespawned() => placeRequested = true;

    // ---------- 길

    private T Child<T>(string childName) where T : Component
    {
        GameObject go = new GameObject(childName);
        go.transform.SetParent(transform, false);
        return go.AddComponent<T>();
    }

    private Section AddSection(string sectionName, Vector3 point, Vector3 forward, float low, System.Action reset)
    {
        Section section = new Section { Name = sectionName, Point = point, Forward = forward, Low = low, Reset = reset };
        sections.Add(section);
        return section;
    }

    private Vector3 Connector(Vector3 from, Vector3 forward, float offset = 0f, float portion = 1f)
    {
        Road(from, forward, connectorLength, connectorDrop, 0f, offset, portion);
        return from + forward * connectorLength + Vector3.Cross(Vector3.up, forward) * offset + Vector3.down * connectorDrop;
    }

    // 추가 생성(20일차): 옆으로 offset만큼 비켜 가는 S자. 옆 위치 = offset × (u − sin 2πu ÷ 2π)라서 양 끝은 곧고(곡률 0) 방향도 처음과 같다.
    // 가장 급한 곳의 반경은 (휘는 길이)² ÷ (2π × offset) — 48 m에 9 m면 약 41 m(눕기 한계 45°로 약 72 km/h), 60 m에 5 m면 약 115 m(감속 없이 120 km/h).
    private static float Sway(float u) => u - Mathf.Sin(2f * Mathf.PI * u) / (2f * Mathf.PI);

    // portion: 길의 앞쪽 이만큼 안에서 S자를 끝내고 나머지는 곧게 둔다.
    private static Vector3 RoadPoint(Vector3 from, Vector3 forward, Vector3 right, float length, float drop, float offset, float u, out Vector3 along,
                                     float portion = 1f)
    {
        float v = Mathf.Min(1f, u / portion);
        along = (forward * length + right * (u < portion ? offset * (1f - Mathf.Cos(2f * Mathf.PI * v)) / portion : 0f)).normalized;
        return from + forward * (length * u) + right * (offset * Sway(v)) + Vector3.down * (drop * Mathf.SmoothStep(0f, 1f, u));
    }

    // drop만큼 부드럽게 내려가는 길. offset이 0이 아니면 S자.
    private void Road(Vector3 from, Vector3 forward, float length, float drop, float wide = 0f, float offset = 0f, float portion = 1f)
    {
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        int count = Mathf.CeilToInt(length) + 1;
        List<Vector3> vertices = new List<Vector3>();
        List<int> triangles = new List<int>();
        List<Vector3> centers = new List<Vector3>(), sides = new List<Vector3>(); // 추가 생성(21일차, 셋째): 차선용 길 점·옆 방향
        for (int i = 0; i < count; i++)
        {
            float u = i / (count - 1f);
            Vector3 p = RoadPoint(from, forward, right, length, drop, offset, u, out Vector3 along, portion);
            Vector3 side = Vector3.Cross(Vector3.up, along);
            if (i % 2 == 0) path.Add(p);
            centers.Add(p); sides.Add(side); // 추가 생성(21일차, 셋째)
            float half = (wide > 0f ? wide : roadWidth) * 0.5f;
            vertices.Add(p - side * half);
            vertices.Add(p + side * half);
            if (i == 0) continue;
            int b = i * 2;
            triangles.Add(b - 2); triangles.Add(b); triangles.Add(b + 1);
            triangles.Add(b - 2); triangles.Add(b + 1); triangles.Add(b - 1);
        }
        Mesh mesh = new Mesh { name = "DownhillRoad" };
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        TractionAsphalt.PlanarUV(mesh, transform); // 추가 생성(21일차): 아스팔트 그림용 UV(길 오브젝트는 이 오브젝트 아래 원점에 놓인다)
        mesh.RecalculateBounds();

        GameObject go = new GameObject("Road");
        lastRoad = go;
        go.transform.SetParent(transform, false);
        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null) go.layer = terrain.gameObject.layer;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = asphalt; // 수정(셋째): 길 면만 아스팔트 그림
        TractionAsphalt.Markings(go.transform, centers, sides, (wide > 0f ? wide : roadWidth) * 0.5f); // 추가 생성(21일차, 셋째): 차선
        for (float d = 8f; d < length; d += 22f)
        {
            GameObject pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(pillar.GetComponent<Collider>());
            pillar.transform.SetParent(transform, true);
            Vector3 p = RoadPoint(from, forward, right, length, drop, offset, d / length, out Vector3 along, portion) + Vector3.down * 0.8f;
            pillar.transform.SetPositionAndRotation(new Vector3(p.x, p.y * 0.5f, p.z), Quaternion.LookRotation(along));
            pillar.transform.localScale = new Vector3(roadWidth * 0.5f, p.y, 1.5f);
            pillar.GetComponent<MeshRenderer>().sharedMaterial = material;
        }
    }

    // 추가 생성(21일차): 흙길 그림 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 뽑은 이음매 없는 흙 그림(사용자가 고른 dirt_f_00002:
    //   고운 흙에 짙은 얼룩, 잔돌 드문드문)과 그 밝기에서 큰 얼룩을 뺀 결로 계산한 노멀 맵(평균 기울기 8°).
    //   색은 지형 흙 그림(T_Dirt) 평균에 채널별로 맞춰 구웠다 — 화면에서 예전 흙길·지형 흙과 같은 색이라 아스팔트와의 구분도 그대로다.
    private const float DirtMeters = 4f;   // 흙 그림 한 장 넓이(m)
    private static Texture2D dirtMap, dirtNormal;

    // 추가 생성(20일차): 길 조각을 흙길로. 그립은 TractionSurfacePatch가 정한다(실제 μ 약 0.86, 아스팔트는 2.0 그대로).
    private void Dirt(GameObject road)
    {
        road.name = "DirtRoad";
        // 추가 생성(21일차, 셋째): 흙길에는 차선이 없다 — Road()가 붙인 차선 띠를 뗀다.
        Transform markings = road.transform.Find("RoadMarkings");
        if (markings != null) Destroy(markings.gameObject);
        road.AddComponent<TractionSurfacePatch>();
        Material dirt = new Material(material);
        dirt.SetFloat("_Smoothness", 0f);
        if (dirtMap == null) dirtMap = Resources.Load<Texture2D>("Dirt");
        if (dirtNormal == null) dirtNormal = Resources.Load<Texture2D>("Dirt_Normal");
        // 수정(20일차): 색만 칠하면 갈색 아스팔트처럼 보여서(사용자 확인) 지형의 흙 레이어 텍스처를 입힌다.
        // 길 메시에는 UV가 없어서 위에서 내려다본 좌표(x, z)를 타일 크기로 나눠 붙인다(TractionSurfaceZone과 같은 방식).
        // 수정(21일차): 흙길 그림이 있으면 그것을 쓰고, 지형 흙 레이어는 그림을 못 찾았을 때만.
        TerrainLayer layer = dirtMap == null ? TractionSurfaceZone.FindLayer("Dirt") : null;
        if (dirtMap != null)
        {
            // Road()가 이미 월드 X·Z ÷ TractionAsphalt.TileMeters UV와 접선(노멀 맵용)을 넣어 두었다 — 그 UV에 배율만 건다.
            //   URP Lit은 노멀 맵도 기본 그림과 같은 배율(_BaseMap_ST)을 쓴다.
            dirt.SetColor("_BaseColor", Color.white);
            dirt.SetTexture("_BaseMap", dirtMap);
            dirt.SetTextureScale("_BaseMap", Vector2.one * (TractionAsphalt.TileMeters / DirtMeters));
            if (dirtNormal != null)
            {
                dirt.SetTexture("_BumpMap", dirtNormal);
                dirt.SetFloat("_BumpScale", 1f);
                dirt.EnableKeyword("_NORMALMAP");
            }
        }
        else if (layer != null && layer.diffuseTexture != null)
        {
            Vector2 tile = layer.tileSize.x > 0.01f && layer.tileSize.y > 0.01f ? layer.tileSize : new Vector2(4f, 4f);
            Mesh mesh = road.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] vertices = mesh.vertices;
            Vector2[] uvs = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 world = road.transform.TransformPoint(vertices[i]);
                uvs[i] = new Vector2(world.x / tile.x, world.z / tile.y);
            }
            mesh.uv = uvs;
            dirt.SetTexture("_BaseMap", layer.diffuseTexture);
            dirt.SetColor("_BaseColor", Color.white);
        }
        else
        {
            dirt.SetColor("_BaseColor", new Color(0.66f, 0.46f, 0.24f)); // 텍스처가 없으면 밝은 황토색.
        }
        road.GetComponent<MeshRenderer>().sharedMaterial = dirt;
    }

    // 급한 S자 앞의 제동 표지 기둥(높이 3·2·1단). 바이크가 앞으로 숙이며 서는 모습이 여기서 보인다.
    private void BrakeBoards(Vector3 entry, Vector3 forward, float side)
    {
        Material white = new Material(material);
        white.SetColor("_BaseColor", new Color(0.92f, 0.92f, 0.9f));
        Material red = new Material(material);
        red.SetColor("_BaseColor", new Color(0.8f, 0.12f, 0.1f));
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        for (int k = 3; k >= 1; k--)
        {
            Vector3 foot = entry - forward * (30f * k) + right * side;
            for (int band = 0; band < k; band++)
            {
                GameObject piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(piece.GetComponent<Collider>());
                piece.transform.SetParent(transform, true);
                piece.transform.SetPositionAndRotation(foot + Vector3.up * (0.45f + band * 0.6f), Quaternion.LookRotation(forward));
                piece.transform.localScale = new Vector3(0.9f, 0.55f, 0.15f);
                piece.GetComponent<MeshRenderer>().sharedMaterial = band % 2 == 0 ? red : white;
            }
        }
    }

    private void StraightPath(Vector3 from, Vector3 to)
    {
        int count = Mathf.CeilToInt(Vector3.Distance(from, to) / 2f);
        for (int i = 0; i <= count; i++) path.Add(Vector3.Lerp(from, to, i / (float)count));
    }

    // ---------- 다시 세우기

    private void PlaceAt(int index, float speed)
    {
        current = index;
        keyLine = 0f;
        if (mode == Mode.Manual) EndFinale();
        Section section = sections[index];
        section.Reset();
        Vector3 position = section.Point + Vector3.up * 0.62f;
        Quaternion rotation = Quaternion.LookRotation(section.Forward, Vector3.up);
        body.linearVelocity = section.Forward * speed;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        bike.FrontWheel.rotationSpeed = speed / bike.FrontWheel.radius * Mathf.Rad2Deg;
        bike.RearWheel.rotationSpeed = speed / bike.RearWheel.radius * Mathf.Rad2Deg;
        bike.transform.SetPositionAndRotation(position, rotation);
        fallenAt = -1f;

        float best = float.PositiveInfinity;
        for (int i = 0; i < path.Count; i++)
        {
            float sqr = (path[i] - position).sqrMagnitude;
            if (sqr < best) { best = sqr; nearest = i; }
        }
        rockslide.Begin(nearest, retries > 0);
        rockfall.Begin();
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard[placeKey].wasPressedThisFrame) return;
        // 골인한 뒤에는 처음부터 다시.
        if (finished) { finished = false; startedAt = Time.time; retries = 0; current = 0; }
        placeRequested = keyPlaced = true;
    }

    private void FixedUpdate()
    {
        if (!ready) return;
        DuckMusic(); // 추가 생성(20일차)
        if (placeRequested)
        {
            // 직접 누른 F7이 아니면(추락·휩쓸림·크래시 뒤 레이스 디렉터가 다시 세운 것도) 직전 기록을 남긴다.
            if (mode == Mode.Manual && !keyPlaced) SaveFall($"{sections[current].Name} {(rockslide.Caught ? "휩쓸림" : fallenAt > 0f ? "추락" : "크래시")} {Time.time - startedAt:0.0}초");
            placeRequested = keyPlaced = false;
            retries++;
            PlaceAt(current, 0f);
            return;
        }

        for (int i = Mathf.Max(0, nearest - 10); i <= Mathf.Min(path.Count - 1, nearest + 20); i++)
        {
            if ((path[i] - body.position).sqrMagnitude < (path[nearest] - body.position).sqrMagnitude) nearest = i;
        }

        rockslide.BikeNode = nearest;
        if (!bike.IsGrounded && (nearest < gapFrom || nearest > gapTo)) AirHeading();
        Soften(nearest >= bridgeFrom && nearest <= bridgeTo);
        bool own = nearest >= gapFrom && nearest <= gapTo || nearest >= bridgeFrom && nearest <= bridgeTo;
        if (!own)
        {
            keyLine = Mathf.MoveTowards(keyLine, bike.SteerInput * keyOffset, keyOffset / keyLineSeconds * Time.fixedDeltaTime);
            bike.AssistSteer = FollowSteer(keyLine, assistPull);
            bike.AssistWeight = autoFollowing || mode == Mode.Manual && !manualAssist ? 0f : steerAssist;
        }

        if (current + 1 < sections.Count)
        {
            Section next = sections[current + 1];
            Vector3 to = body.position - next.Point;
            if (to.sqrMagnitude < 30f * 30f && Vector3.Dot(to, next.Forward) > 0f && bike.IsGrounded)
            {
                current++;
                next.Reset(); // 오래 세워 둔 다리 대신 새로 놓은 다리를 만난다.
            }
        }
        Vector3 beyond = body.position - finishPoint;
        if (!finished && beyond.sqrMagnitude < 40f * 40f && Vector3.Dot(beyond, finishForward) > 0f)
        {
            finished = true;
            rockslide.Finish();
            if (mode == Mode.Manual) StartFinale();
            finishTime = Time.time - startedAt;
            Report($"골인 {finishTime:0.0}초, 다시 선 횟수 {retries}");
        }

        if (finished && mode == Mode.Manual)
        {
            bike.AutopilotThrottle = 0f;
            bike.AutopilotBrake = bike.ForwardSpeed > 1f ? 0.6f : 0.2f;
            bike.AutopilotSteer = FollowSteer(0f);
            if (finale != null && Time.unscaledTime > finaleUntil) finale.enabled = false;
        }

        if (mode == Mode.Manual && !finished)
        {
            if ((body.position.y < sections[current].Low - 7f || rockslide.Caught) && fallenAt < 0f) fallenAt = Time.time;
            if (fallenAt > 0f && Time.time - fallenAt > 0.8f) placeRequested = true;
            else Trace(0, Time.time - startedAt);
        }
    }

    private void AirHeading()
    {
        Vector3 going = Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up), nose = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up);
        if (going.magnitude < 8f || nose.sqrMagnitude < 0.01f || balance.HasGivenUp) return;
        float off = Vector3.SignedAngle(going, nose, Vector3.up) * Mathf.Deg2Rad;
        float turn = Mathf.Clamp(-off * airHeadingGain - body.angularVelocity.y * airHeadingDamping, -8f, 8f);
        body.AddTorque(Vector3.up * turn, ForceMode.Acceleration);
    }

    private void Soften(bool soft)
    {
        if (soft == softened) return;
        softened = soft;
        JointSpring front = frontSpring, rear = rearSpring;
        if (soft)
        {
            front.damper *= bridgeDamper;
            rear.damper *= bridgeDamper;
        }
        bike.FrontWheel.suspensionSpring = front;
        bike.RearWheel.suspensionSpring = rear;
    }

    // ---------- 마지막 장면

    // 골인하면 조작을 거두고 세우면서, 협곡을 옆에서 보는 카메라로 바꿔 산사태가 쏟아지는 것을 보여 준다.
    private void StartFinale()
    {
        bike.AutopilotActive = true;
        rockslide.Pour(lip);
        Camera main = Camera.main;
        if (finale == null)
        {
            finale = new GameObject("DownhillFinale").AddComponent<Camera>();
            finale.transform.SetParent(transform, true);
            finale.depth = main != null ? main.depth + 2f : 20f;
            finale.fieldOfView = 50f;
            if (main != null) finale.farClipPlane = main.farClipPlane;
        }
        Vector3 right = Vector3.Cross(Vector3.up, finishForward);
        finale.transform.position = lip + finishForward * 30f + right * 24f + Vector3.up * 5f;
        finale.transform.LookAt(lip + finishForward * 5f + Vector3.down * 3f);
        finale.enabled = true;
        finaleUntil = Time.unscaledTime + 5.5f;
    }

    private void EndFinale()
    {
        if (finale != null) finale.enabled = false;
        bike.AutopilotActive = false;
        bike.AutopilotBrake = bike.AutopilotSteer = bike.AutopilotThrottle = 0f;
    }

    // ---------- 자동 시험

    private IEnumerator AutoRuns()
    {
        TractionCrashSequence crash = director.GetComponent<TractionCrashSequence>();
        if (crash != null) crash.enabled = false;
        bike.AutopilotActive = true;
        float[] speeds = { 85f, 100f, 85f, 95f, 105f, 85f, 95f, 105f };
        int[] styles = { 0, 0, 1, 1, 1, 2, 2, 2 };
        int passed = 0;
        for (int run = 0; run < speeds.Length; run++)
        {
            for (int i = sections.Count - 1; i >= 0; i--) sections[i].Reset();
            PlaceAt(0, 0f);
            yield return new WaitForFixedUpdate();
            finished = false;
            float target = speeds[run] / 3.6f, began = startedAt = Time.time;
            string outcome = "시간 초과", times = "";
            int seen = 0;
            while (Time.time - began < 120f)
            {
                yield return new WaitForFixedUpdate();
                Trace(run + 1, Time.time - began);
                Drive(target, styles[run]);
                if (current != seen) { times += $" {sections[seen].Name} {Time.time - began:0}초"; seen = current; }
                if (finished) { outcome = "골인"; break; }
                if (body.position.y < sections[current].Low - 5f) { outcome = $"추락({sections[current].Name})"; break; }
                if (rockslide.Caught) { outcome = $"휩쓸림({sections[current].Name})"; break; }
                if (balance.HasGivenUp) { outcome = $"넘어짐({sections[current].Name})"; break; }
            }
            if (outcome == "골인") passed++;
            Report($"[{run + 1}] {speeds[run]:0} km/h{(styles[run] == 1 ? " 톡톡" : styles[run] == 2 ? " 손 놓음" : "")} → {outcome} {Time.time - began:0.0}초 | 산사태 최소 {rockslide.SmallestGap:0} m, 낙석 {rockfall.Hits}/{rockfall.Dropped} 맞음·아슬 {rockfall.NearMisses} |{times}");
        }
        Report($"끝: {passed}/{speeds.Length} 골인");
        bike.AutopilotActive = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    private float tapUntil, tapDirection;

    // 자동 조종이 직접 길을 따라갈 때는 보조를 끈다(사람 흉내에서는 켠다).
    private bool autoFollowing;

    private void PathFrame(out float side, out float rate)
    {
        int a = Mathf.Max(0, nearest - 2), b = Mathf.Min(path.Count - 1, nearest + 2);
        Vector3 tangent = path[b] - path[a];
        tangent.y = 0f;
        Vector3 right = Vector3.Cross(Vector3.up, tangent.normalized);
        side = Vector3.Dot(body.position - path[nearest], right);
        rate = Vector3.Dot(body.linearVelocity, right);
    }

    // 길 가운데에서 offset만큼 떨어진 선을 따라가는 조향(−1~1). pull = 벗어났을 때 되돌리는 가속도 상한(m/s², 시험 조종은 5 그대로).
    private float FollowSteer(float offset, float pull = 5f)
    {
        PathFrame(out float side, out float rate);
        float speed = Mathf.Max(2f, bike.ForwardSpeed);
        // 수정(20일차): S자에서는 길이 휘는 만큼(v²κ)을 미리 더한다. 되먹임만으로는 반경 41 m에서 크게 뒤처진다.
        // 벽 구간은 그 장면이 따로 돕고, 장면이 이어지는 자리의 꺾임이 튀지 않게 반경 35 m까지만 본다.
        float bend = nearest >= gapFrom && nearest <= gapTo ? 0f : Mathf.Clamp(Curvature(nearest + 2), -1f / 35f, 1f / 35f);
        float wanted = Mathf.Clamp(-1.2f * (side - offset) - 2f * rate, -pull, pull) + speed * speed * bend;
        float steer = Mathf.Atan(wanted * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg;
        return Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimitFor(steer)), -1f, 1f);
    }

    // 길 번호 i에서 수평 곡률(1/m, 오른쪽으로 휘면 +).
    private float Curvature(int i)
    {
        i = Mathf.Clamp(i, 2, path.Count - 3);
        Vector3 a = path[i] - path[i - 2], b = path[i + 2] - path[i];
        a.y = b.y = 0f;
        float length = (a.magnitude + b.magnitude) * 0.5f;
        return length < 0.1f ? 0f : Vector3.SignedAngle(a, b, Vector3.up) * Mathf.Deg2Rad / length;
    }

    // 앞 70 m 안의 코너를 보고 지금 낼 수 있는 속도(시험 조종용). 린 40°(tan 0.84)까지, 감속은 6 m/s².
    private float CornerSpeed()
    {
        float best = float.PositiveInfinity;
        for (int i = nearest; i < Mathf.Min(path.Count - 3, nearest + 35); i++)
        {
            float k = Mathf.Abs(Curvature(i));
            if (k < 1e-4f) continue;
            float corner = Mathf.Sqrt(9.81f * 0.84f / k), ahead = (i - nearest) * 2f;
            best = Mathf.Min(best, Mathf.Sqrt(corner * corner + 2f * 6f * ahead));
        }
        return best;
    }

    // 0 = 길 가운데를 따라감, 1 = 좌우 키를 0.15초씩 톡톡(사람 흉내), 2 = 손 놓음, 3 = 손을 놓고 있다가 낙석만 피함.
    private void Drive(float targetSpeed, int driveStyle)
    {
        autoFollowing = driveStyle == 0;
        if (nearest < gapFrom || nearest > gapTo) targetSpeed = Mathf.Min(targetSpeed, CornerSpeed());
        bike.AutopilotThrottle = Mathf.Clamp01((targetSpeed - bike.ForwardSpeed) * 0.6f);
        bike.AutopilotBrake = bike.ForwardSpeed > targetSpeed + 1f ? Mathf.Clamp((bike.ForwardSpeed - targetSpeed) * 0.25f, 0.3f, 1f) : 0f;
        if (driveStyle == 0) { bike.AutopilotSteer = FollowSteer(0f); return; }
        if (driveStyle == 2) { bike.AutopilotSteer = 0f; return; }
        PathFrame(out float side, out float rate);
        if (driveStyle == 3)
        {
            // 낙석 자리에 있으면 그 반대쪽 키를 누른다.
            bool threat = rockfall.TryThreat(out float rock) && Mathf.Abs(side - rock) < 2.5f;
            bike.AutopilotSteer = !threat ? 0f : side - rock > 0.3f ? 1f : side - rock < -0.3f ? -1f : side > 0f ? -1f : 1f;
            return;
        }
        if (Time.time > tapUntil + 0.2f && Mathf.Abs(side + rate * 0.5f) > 0.2f)
        {
            tapDirection = -Mathf.Sign(side + rate * 0.5f);
            tapUntil = Time.time + 0.15f;
        }
        bike.AutopilotSteer = Time.time < tapUntil ? tapDirection : 0f;
    }

    // ---------- 상세 기록(자동 시험에서만)

    // 이번 물리 스텝에 차체가 무엇에 닿았는지. 바퀴(WheelCollider)가 밟은 것은 여기 오지 않는다.
    private sealed class ContactLog : MonoBehaviour
    {
        public string What = "";
        public float Impulse;

        private void OnCollisionEnter(Collision collision) => Note(collision);
        private void OnCollisionStay(Collision collision) => Note(collision);

        private void Note(Collision collision)
        {
            float impulse = collision.impulse.magnitude;
            if (What != "" && impulse <= Impulse) return;
            What = collision.collider.name + "<" + collision.GetContact(0).thisCollider.name;
            Impulse = impulse;
        }

        public void Clear()
        {
            What = "";
            Impulse = 0f;
        }
    }

    private StreamWriter trace;
    private ContactLog contacts;
    // 추가 생성(20일차): 직접 탈 때는 직전 12초만 메모리에 두고, 떨어지거나 휩쓸린 순간에만 Logs/DownhillFall_시각.csv로 뒤에서 쓴다(화면이 안 끊기게).
    private readonly Queue<string> recent = new Queue<string>();
    private const string TraceHeader = "run,t,section,node,s,side,side_rate,above,vy,kmh,lean,target,bank,steer,input,assist,pitch,w_pitch,w_yaw,w_roll,f_load,r_load,f_on,r_on,f_slip,r_slip,heading,hit,impulse,throttle,brake";

    private void Trace(int run, float t)
    {
#if UNITY_EDITOR
        // 수정(21일차): 닿은 것 기록(ContactLog)은 파일과 따로 한 번만 붙인다. 예전에는 둘 다 trace(파일)가 null일 때 만들었는데, 직접 탈 때는
        //   파일을 열지 않아 trace가 늘 null이라 물리 스텝(0.02초)마다 ContactLog가 바이크에 하나씩 더 붙었다 — 5분이면 약 1만 5천 개.
        //   차체가 물체에 닿으면 붙은 수만큼 충돌 콜백이 불리므로 물체 돌파 순간 물리 한 스텝이 탈수록 커졌다
        //   (12-05 렉 미터, 첫 드럼통 충돌: 9초 3.6 → 59초 13 → 107초 40 → 152초 73 → 213초 132 → 259초 222 ms. 부딪히기 전 물리는 늘 0.2 ms).
        if (contacts == null)
        {
            contacts = bike.GetComponent<ContactLog>();   // 이 오브젝트가 다시 만들어졌어도 바이크에 남은 것을 다시 쓴다
            if (contacts == null) contacts = bike.gameObject.AddComponent<ContactLog>();
        }
        if (mode == Mode.Auto && trace == null)
        {
            string folder = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(folder);
            trace = new StreamWriter(Path.Combine(folder, "DownhillTrace.csv"), false, new System.Text.UTF8Encoding(true));
            trace.WriteLine(TraceHeader);
        }
        PathFrame(out float side, out float rate);
        bool f = bike.FrontWheel.GetGroundHit(out WheelHit front), r = bike.RearWheel.GetGroundHit(out WheelHit rear);
        Vector3 nose = bike.transform.forward, spin = bike.transform.InverseTransformDirection(body.angularVelocity);
        float s = Vector3.Dot(body.position - sections[current].Point, sections[current].Forward);
        string line = System.FormattableString.Invariant(
            $"{run},{t:0.00},{current},{nearest},{s:0.0},{side:0.00},{rate:0.00},{body.position.y - path[nearest].y:0.00},{body.linearVelocity.y:0.00},{bike.ForwardSpeed * 3.6f:0.0},{balance.LeanAngle:0.0},{balance.TargetLeanAngle:0.0},{balance.BankAngle:0.0},{bike.CurrentSteerAngle:0.00},{bike.SteerInput:0.00},{bike.AssistWeight:0.00},{Mathf.Asin(Mathf.Clamp(nose.y, -1f, 1f)) * Mathf.Rad2Deg:0.0},{spin.x:0.00},{spin.y:0.00},{spin.z:0.00},{(f ? front.force : -1f):0},{(r ? rear.force : -1f):0},{(f ? front.collider.name : "-")},{(r ? rear.collider.name : "-")},{(f ? front.sidewaysSlip : 0f):0.00},{(r ? rear.sidewaysSlip : 0f):0.00},{Vector3.SignedAngle(Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up), Vector3.ProjectOnPlane(nose, Vector3.up), Vector3.up):0.0},{contacts.What},{contacts.Impulse:0},{bike.ThrottleInput:0.00},{bike.BrakeInput:0.00}");
        contacts.Clear();
        if (mode == Mode.Auto)
        {
            trace.WriteLine(line);
            trace.Flush();
            return;
        }
        recent.Enqueue(line);
        while (recent.Count > 600) recent.Dequeue();
#endif
    }

    private void SaveFall(string why)
    {
#if UNITY_EDITOR
        if (recent.Count == 0) return;
        string file = Path.Combine(Application.dataPath, "..", "Logs", $"DownhillFall_{System.DateTime.Now:MMdd_HHmmss}.csv");
        string text = $"# {why}\n{TraceHeader}\n" + string.Join("\n", recent) + "\n";
        recent.Clear();
        System.Threading.Tasks.Task.Run(() => File.WriteAllText(file, text, new System.Text.UTF8Encoding(true)));
#endif
    }

    // 추가 생성(20일차): 배경음악 — ComfyUI의 ACE-Step 1.5로 만든 140 BPM 추격 음악(후보 A2, 48초)을 두 파일로 나눠 쓴다.
    //   도입(0~8마디, 13.7초)은 한 번만, 본편(8~24마디, 27.4초)은 끝없이 돈다. 원곡은 24마디에서 끝나고 무음이 4초 붙어 통째로는 못 돌린다.
    //   두 소리원을 AudioSource.PlayScheduled로 오디오 시계(dspTime)에 맞춰 잇는다 — Update에서 "끝났으면 다음 것"을 틀면
    //   프레임만큼 늦어 이음매에 틈이 생긴다. 반복 파일 끝 30 ms는 만들 때 본편 시작 직전 소리로 넘겨 둬서 돌아갈 때 튀지 않는다.
    //   다시 서기(PlaceAt)는 음악을 건드리지 않는다 — 떨어질 때마다 처음부터 나오면 거슬린다.
    private void StartMusic()
    {
        AudioClip intro = Resources.Load<AudioClip>("Music/DownhillChase_Intro");
        AudioClip loop = Resources.Load<AudioClip>("Music/DownhillChase_Loop");
        if (intro == null || loop == null)
        {
            Debug.LogWarning("[Downhill] Resources/Music/DownhillChase_*.wav를 찾지 못해 배경음악 없이 탄다.");
            return;
        }
        AudioSource first = MusicSource(intro, false);
        AudioSource rest = MusicSource(loop, true);
        music = new[] { first, rest };
        // 지금 바로 걸면 첫 버퍼에 못 맞춰 앞이 잘릴 수 있어 0.1초 뒤로 잡는다.
        double at = AudioSettings.dspTime + 0.1;
        first.PlayScheduled(at);
        rest.PlayScheduled(at + (double)intro.samples / intro.frequency);
    }

    // 추가 생성(20일차): 음악용 소리원 — 2D(카메라 위치와 상관없이 같은 크기), 우선순위 최고(소리원이 많아져도 음악이 먼저 꺼지지 않게),
    // 소리 설정 창의 배경음악 슬라이더를 따르도록 믹서 Music 그룹으로 보낸다.
    private AudioSource MusicSource(AudioClip clip, bool loop)
    {
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = loop;
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        source.priority = 0;
        // 수정(20일차): 원곡이 크게 마스터링돼 있어(평균 −14 dBFS, 효과음보다 9~11 dB 큼) 슬라이더 20%에서도 컸다(사용자). 기본을 0.4배(−8 dB)로.
        source.volume = MusicLevel;
        TractionSoundSettings.Route(source, TractionSoundSettings.Channel.Music);
        return source;
    }

    // 추가 생성(20일차): 음악 줄이기 — 산사태가 가까울수록(Threat 0~1) 음악을 0.4 → 0.12배(−10 dB)로 내려 굉음이 앞에 나오게 한다.
    //   믹서 그룹 볼륨(노출 파라미터)은 소리 설정 슬라이더가 쓰므로 건드리지 않고 음악 소리원의 볼륨만 바꾼다.
    private AudioSource[] music;
    private const float MusicLevel = 0.4f;
    private const float MusicDucked = 0.12f;

    private void DuckMusic()
    {
        if (music == null || rockslide == null) return;
        float level = Mathf.Lerp(MusicLevel, MusicDucked, rockslide.Threat);
        foreach (AudioSource source in music) source.volume = level;
    }

    private static void Report(string line)
    {
        // 직접 탈 때는 화면이 끊기지 않게 한다. 결과를 적는 순간 점프 착지에서 307 ms, 골인에서 79 ms가 튀었다(12-01 렉 미터 기록).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[Downhill] " + line);
        TractionLogFile.Append("DownhillRun.txt", line); // 수정(21일차): Task.Run 따로 쓰던 것을 공용(순서 지킴)으로
    }

    private void OnGUI()
    {
        if (!ready) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, richText = true };
        string text = finished ? $"<color=#ffd84d>골인  {finishTime:0.0}초   다시 선 횟수 {retries}</color>   {placeKey} = 처음부터"
                               : $"{sections[current].Name}   {Time.time - startedAt:0.0}초";
        GUI.Label(new Rect(0f, Screen.height * 0.06f, Screen.width, 40f), text, style);
    }
}
