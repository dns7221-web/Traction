using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 산사태 다운힐 4단계 시험(앞부분) — 협곡 대형 점프와 예측 궤적.
//
// 두 바퀴가 램프를 떠나는 순간의 위치와 속도만으로 포물선 p = p0 + v0·t + ½·g·t²을 그려 놓고, 실제로 난 길을 다른 색으로 겹쳐
// 그린다. 착지하면 예측과 실제의 체공 시간·거리를 나란히 보여 준다. 예측에 맞추려고 바이크를 건드리는 것은 없다.
//
// 모양(m, 램프 끝이 원점): 15° 램프 → 22 m 협곡 → 10° 내리막 착지면 60 m → 평지. 착지면이 내리막이라 멀리 날아도 노면과 만나는
// 각이 작다. 협곡을 넘는 최소 속도는 x = 22 m에서 포물선 높이가 착지면 시작(0.6 m)보다 높을 조건으로 약 79 km/h다.
//
// 다른 시험장처럼 Tools > Traction > Try Jump를 누르면 Play 안에만 생긴다. 씬과 지형은 바꾸지 않는다.
public class TractionJumpTest : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    [Header("모양(m, 도)")]
    [SerializeField] private Vector2 startXZ = new Vector2(-150f, 45f);
    [SerializeField] private float runUp = 110f;
    [SerializeField] private float rampAngle = 15f;
    [SerializeField] private float rampRadius = 34f;
    [SerializeField] private float gap = 22f;
    [SerializeField] private float landingRise = 0.6f;
    [SerializeField] private float landingAngle = 10f;
    [SerializeField] private float landingLength = 95f; // 사용자가 132 km/h로 89 m를 날아 60 m 착지면을 지나쳤다
    [SerializeField] private float runOut = 60f;
    [SerializeField] private float width = 8f;
    [SerializeField] private float height = 26f; // 착지면이 내려가는 깊이(95 m × tan 10° ≈ 17 m)보다 깊어야 한다

    [Header("연출")]
    [Tooltip("공중에 있는 동안의 배속(직접 탈 때만). 1이면 슬로모션 없음.")]
    [SerializeField, Range(0.1f, 1f)] private float airTimeScale = 0.45f;

    [Header("연습")]
    [SerializeField] private Key placeKey = Key.F7;

    private Mode mode = Mode.Manual;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private GUIStyle style;

    private Vector3 lip;                 // 램프 끝
    private Vector3 forward = Vector3.right, right;
    private float s, side, above;        // 램프 끝 기준 앞·옆·위
    private bool placeRequested;
    private float fallenAt = -1f;

    private bool flying, flown, slowing;
    private Vector3 takeoffPoint, takeoffVelocity;
    private float takeoffTime, predictedTime, predictedDistance, actualTime, actualDistance, offsetY, worstGap;
    private string result = "", pendingReport = "";
    private float reportAt, scaleTarget = 1f;
    private LineRenderer predictedLine, actualLine;
    private readonly List<Vector3> actual = new List<Vector3>();

#if UNITY_EDITOR
    private const string SessionKey = "Traction.JumpTest";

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
        new GameObject("TractionJumpTest (auto)").AddComponent<TractionJumpTest>().mode = (Mode)value;
    }
#endif

    // 추가 생성(19일차): 다운힐(TractionDownhillRun)이 이 장면을 길에 끼워 넣을 때 쓴다. 놓을 자리와 방향만 받고, 다시 세우기는 그쪽이 맡는다.
    private bool embedded;
    private Vector3 embedOrigin, embedForward;

    public void Embed(Vector3 from, Vector3 direction, float approach, float depth)
    {
        embedded = true;
        embedOrigin = from;
        embedForward = direction;
        runUp = approach;
        height = depth;
        // 수정(20일차): 다운힐에서는 점프대·착지면 폭 8 → 16 m(앞 흙길과 같은 폭). 조향 보조 없이 흙길 S자를 빠져나오면 옆으로 2~3 m/s 흐르는 채로
        // 이륙해 약 2.5초 동안 7 m쯤 비껴 착지면(가운데에서 4 m)을 벗어났다(크래시 3건, 이륙 자세는 똑바름). 16 m 길에서 8 m 점프대로 좁아지는 것도 함께 없앤다.
        width = 16f;
    }

    private float Last => gap + landingLength + runOut;
    public Vector3 Lip => lip;
    public Vector3 EndPoint => lip + forward * Last + Vector3.up * SurfaceAt(Last);

    public void ResetPieces()
    {
        if (slowing) Time.timeScale = 1f;
        flying = flown = slowing = false;
    }

    private IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[Jump] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();
        if (embedded) forward = embedForward;
        right = Vector3.Cross(Vector3.up, forward);
        if (embedded) lip = embedOrigin + forward * runUp + Vector3.up * RampHeight;
        else lip = new Vector3(startXZ.x + runUp, HighestGround() + height, startXZ.y);

        BuildMesh();
        predictedLine = MakeLine(new Color(1f, 0.85f, 0.2f), 0.12f);
        actualLine = MakeLine(new Color(0.25f, 0.9f, 1f), 0.07f);
        // 수정(21일차): 다운힐에 끼워 넣은 점프에서는 예측(노란)·실제(파란) 궤적 선을 숨긴다 — 영상 연출에 방해(사용자).
        //   선 계산·기록은 그대로 두고 그리기만 끈다(점프 시험장 단독 실행에서는 보인다). 다시 보기도 이 켜짐 상태를 따라 숨긴다.
        if (embedded) predictedLine.enabled = actualLine.enabled = false;
        if (embedded) yield break;

        yield return new WaitForSeconds(1.5f);
        director.Respawned += OnRespawned;
        Place(0f);
        Debug.Log($"[Jump] 협곡 {gap:0} m, 넘는 최소 속도 {MinimumSpeed() * 3.6f:0} km/h. 노랑 = 예측, 하늘색 = 실제. {placeKey} = 다시 세우기");
        if (mode == Mode.Auto) StartCoroutine(AutoRuns());
    }

    private void OnDestroy()
    {
        if (director != null) director.Respawned -= OnRespawned;
        if (slowing) Time.timeScale = 1f;
    }

    private void OnRespawned() => placeRequested = true;

    // 램프 각 a로 떠서 x = gap, y = landingRise를 지나는 속도.
    private float MinimumSpeed()
    {
        float a = rampAngle * Mathf.Deg2Rad, cos = Mathf.Cos(a);
        return Mathf.Sqrt(Physics.gravity.magnitude * gap * gap / (2f * cos * cos * (gap * Mathf.Tan(a) - landingRise)));
    }

    private float HighestGround()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null) return 0f;
        float best = float.NegativeInfinity;
        for (float d = 0f; d <= 300f; d += 3f)
        {
            best = Mathf.Max(best, terrain.SampleHeight(new Vector3(startXZ.x + d, 0f, startXZ.y)) + terrain.transform.position.y);
        }
        return best;
    }

    // ---------- 만들기

    private float RampLength => rampRadius * Mathf.Sin(rampAngle * Mathf.Deg2Rad);
    private float RampHeight => rampRadius * (1f - Mathf.Cos(rampAngle * Mathf.Deg2Rad));

    // 램프 끝을 원점으로 본 면의 높이. 협곡 위에서는 NaN.
    private float SurfaceAt(float x)
    {
        if (x <= -RampLength) return -RampHeight;
        if (x <= 0f)
        {
            float run = x + RampLength;
            return -RampHeight + rampRadius - Mathf.Sqrt(Mathf.Max(0f, rampRadius * rampRadius - run * run));
        }
        if (x < gap) return float.NaN;

        float slope = Mathf.Tan(landingAngle * Mathf.Deg2Rad), d = x - gap;
        if (d <= landingLength) return landingRise - slope * d;
        // 내리막에서 평지로 20 m에 걸쳐 펴진다.
        float end = landingRise - slope * landingLength, ease = Mathf.Min(d - landingLength, 20f);
        return end - slope * (ease - ease * ease / 40f);
    }

    private void BuildMesh()
    {
        List<Vector3> vertices = new List<Vector3>();
        List<int> triangles = new List<int>();
        float last = gap + landingLength + runOut;
        AddStrip(vertices, triangles, -runUp, 0f, 0.4f);
        AddStrip(vertices, triangles, gap, last, 0.5f);

        Mesh mesh = new Mesh { name = "JumpTest" };
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        TractionAsphalt.PlanarUV(mesh, transform); // 추가 생성(21일차): 아스팔트 그림용 UV
        mesh.RecalculateBounds();
        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null) gameObject.layer = terrain.gameObject.layer;
        gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        // 수정(20일차): 바로 앞 흙길(황토색)과 구분되게 다운힐 길과 같은 짙은 아스팔트 회색으로.
        material.SetColor("_BaseColor", new Color(0.20f, 0.20f, 0.22f));
        material.SetFloat("_Smoothness", 0.05f);
        // 추가 생성(21일차): 다운힐 길과 같은 아스팔트 그림. 수정(셋째): 복사본에만 — 기둥(상자 UV)은 단색 그대로.
        Material asphalt = new Material(material);
        TractionAsphalt.Apply(asphalt);
        gameObject.AddComponent<MeshRenderer>().sharedMaterial = asphalt;

        for (float x = -runUp + 6f; x < last; x += 18f)
        {
            float y = SurfaceAt(x);
            if (float.IsNaN(y)) continue;
            GameObject pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(pillar.GetComponent<Collider>());
            pillar.transform.SetParent(transform, true);
            float depth = height + y + 2f;
            pillar.transform.position = lip + forward * x + Vector3.up * (y - 1.2f - depth * 0.5f);
            pillar.transform.localScale = new Vector3(2f, depth, width * 0.6f);
            pillar.GetComponent<MeshRenderer>().sharedMaterial = material;
        }
    }

    private void AddStrip(List<Vector3> vertices, List<int> triangles, float from, float to, float step)
    {
        int count = Mathf.CeilToInt((to - from) / step) + 1, first = vertices.Count;
        for (int i = 0; i < count; i++)
        {
            float x = Mathf.Min(to, from + i * step);
            float y = SurfaceAt(x);
            vertices.Add(lip + forward * x - right * (width * 0.5f) + Vector3.up * y);
            vertices.Add(lip + forward * x + right * (width * 0.5f) + Vector3.up * y);
            if (i == 0) continue;
            int b = first + i * 2;
            triangles.Add(b - 2); triangles.Add(b); triangles.Add(b + 1);
            triangles.Add(b - 2); triangles.Add(b + 1); triangles.Add(b - 1);
        }
    }

    private LineRenderer MakeLine(Color color, float lineWidth)
    {
        LineRenderer line = new GameObject("Trajectory").AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.sharedMaterial = new Material(Shader.Find("Sprites/Default"));
        line.startColor = line.endColor = color;
        line.startWidth = line.endWidth = lineWidth;
        line.positionCount = 0;
        return line;
    }

    // ---------- 매 스텝

    private void Place(float speed)
    {
        Vector3 position = lip + forward * (-runUp + 4f) + Vector3.up * (SurfaceAt(-runUp) + 0.62f);
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        body.linearVelocity = forward * speed;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        bike.FrontWheel.rotationSpeed = speed / bike.FrontWheel.radius * Mathf.Rad2Deg;
        bike.RearWheel.rotationSpeed = speed / bike.RearWheel.radius * Mathf.Rad2Deg;
        bike.transform.SetPositionAndRotation(position, rotation);
        if (slowing) Time.timeScale = 1f;
        flying = flown = slowing = false;
        fallenAt = -1f;
        Locate();
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (!embedded && keyboard != null && keyboard[placeKey].wasPressedThisFrame) placeRequested = true;

        // 배속을 한 번에 바꾸면(0.45 → 1) 착지 순간 화면이 튀어 렉처럼 보인다. 0.4초쯤에 걸쳐 바꾼다.
        if (mode == Mode.Manual && slowing)
        {
            Time.timeScale = Mathf.MoveTowards(Time.timeScale, scaleTarget, Time.unscaledDeltaTime * 1.4f);
            if (!flying && Time.timeScale >= 0.999f) slowing = false;
        }
        if (pendingReport.Length > 0 && Time.unscaledTime > reportAt)
        {
            Report(pendingReport);
            pendingReport = "";
        }
    }

    private void Locate()
    {
        Vector3 local = body.worldCenterOfMass - lip;
        s = Vector3.Dot(local, forward);
        side = Vector3.Dot(local, right);
        above = local.y;
    }

    private void FixedUpdate()
    {
        if (body == null || predictedLine == null) return;
        if (placeRequested)
        {
            placeRequested = false;
            Place(0f);
            return;
        }
        Locate();
        if (!flying && !flown && Mathf.Abs(side) < 8f && Mathf.Abs(above) < 8f && s > -1.5f && s < gap && !bike.IsGrounded) TakeOff();
        else if (flying) Fly();

        if (mode == Mode.Manual && !embedded)
        {
            if (above < -height + 2f && fallenAt < 0f) fallenAt = Time.time;
            if (fallenAt > 0f && Time.time - fallenAt > 0.6f) placeRequested = true;
        }
    }

    private Vector3 PredictedAt(float t) => takeoffPoint + takeoffVelocity * t + 0.5f * t * t * Physics.gravity;

    private void TakeOff()
    {
        flying = true;
        slowing = mode == Mode.Manual;
        takeoffPoint = body.worldCenterOfMass;
        takeoffVelocity = body.linearVelocity;
        takeoffTime = Time.fixedTime;
        worstGap = 0f;
        actual.Clear();

        // 착지 예측: 무게중심이 면에서 떨어진 높이가 정지 상태와 같아지는 순간(평지에서 잰 높이를 쓴다).
        offsetY = 0.55f;
        predictedTime = 0f;
        List<Vector3> points = new List<Vector3>();
        for (float t = 0f; t < 6f; t += 0.02f)
        {
            Vector3 p = PredictedAt(t);
            points.Add(p);
            predictedTime = t;
            float surface = SurfaceAt(Vector3.Dot(p - lip, forward));
            if (t > 0.1f && !float.IsNaN(surface) && p.y - lip.y - offsetY <= surface) break;
            if (p.y < lip.y - height) break;
        }
        predictedDistance = Vector3.Dot(PredictedAt(predictedTime) - takeoffPoint, forward);
        predictedLine.positionCount = points.Count;
        predictedLine.SetPositions(points.ToArray());
        result = "";
        scaleTarget = airTimeScale;
    }

    private void Fly()
    {
        float t = Time.fixedTime - takeoffTime;
        Vector3 p = body.worldCenterOfMass;
        actual.Add(p);
        actualLine.positionCount = actual.Count;
        actualLine.SetPosition(actual.Count - 1, p);
        worstGap = Mathf.Max(worstGap, Vector3.Distance(p, PredictedAt(t)));
        if (t > predictedTime - 0.15f) scaleTarget = 1f;

        bool landed = t > 0.15f && bike.IsGrounded;
        if (!landed && above > -height) return;
        flying = false;
        flown = true;
        actualTime = t;
        actualDistance = Vector3.Dot(p - takeoffPoint, forward);
        scaleTarget = 1f;
        result = $"이륙 {takeoffVelocity.magnitude * 3.6f:0} km/h   체공 예측 {predictedTime:0.00} / 실제 {actualTime:0.00}초   " +
                 $"거리 예측 {predictedDistance:0.0} / 실제 {actualDistance:0.0} m   궤적 차이 최대 {worstGap:0.00} m";
        // 파일 쓰기와 로그는 착지 순간에 하면 화면이 끊기므로 조금 뒤에 남긴다.
        pendingReport = result;
        reportAt = Time.unscaledTime + 1.5f;
    }

    // ---------- 자동 시험

    private IEnumerator AutoRuns()
    {
        TractionCrashSequence crash = director.GetComponent<TractionCrashSequence>();
        if (crash != null) crash.enabled = false;
        bike.AutopilotActive = true;

        // 앞 5번은 가운데를 지키는 조종, 뒤 2번은 손을 놓는다.
        float[] speeds = { 72f, 84f, 92f, 100f, 108f, 90f, 105f };
        int passed = 0;
        for (int run = 0; run < speeds.Length; run++)
        {
            bool hands = run < 5;
            float target = speeds[run] / 3.6f;
            Place(target);
            yield return new WaitForFixedUpdate();
            float began = Time.time, maxPitch = 0f, maxLean = 0f, load = 0f;
            string outcome = "시간 초과";
            while (Time.time - began < 20f)
            {
                yield return new WaitForFixedUpdate();
                float speed = Mathf.Max(2f, bike.ForwardSpeed);
                float wanted = Mathf.Clamp(-1.2f * side - 2f * Vector3.Dot(body.linearVelocity, right), -5f, 5f);
                float steer = Mathf.Atan(wanted * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg;
                bike.AutopilotSteer = hands ? Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimitFor(steer)), -1f, 1f) : 0f;
                bike.AutopilotThrottle = flying ? 0f : Mathf.Clamp01((target - bike.ForwardSpeed) * 0.6f);
                bike.AutopilotBrake = 0f;
                maxPitch = Mathf.Max(maxPitch, Mathf.Abs(Mathf.Asin(Mathf.Clamp(bike.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg));
                maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));
                if (bike.RearWheel.GetGroundHit(out WheelHit rear)) load = Mathf.Max(load, rear.force);
                if (above < -height + 1f) { outcome = "추락"; break; }
                if (balance.HasGivenUp) { outcome = "넘어짐"; break; }
                if (s > gap + landingLength + 25f) { outcome = "통과"; break; }
            }
            if (outcome == "통과") passed++;
            Report($"[{run + 1}] {speeds[run]:0} km/h{(hands ? "" : " 손 놓음")} → {outcome} @ {s:0} m, 피치 {maxPitch:0}°, 린 {maxLean:0}°, 뒷바퀴 {load / 1000f:0.0} kN");
        }
        Report($"끝: {passed}/{speeds.Length} 통과, 넘는 최소 속도 예측 {MinimumSpeed() * 3.6f:0} km/h");
        bike.AutopilotActive = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    private static void Report(string line)
    {
        // 직접 탈 때는 화면이 끊기지 않게 한다. 결과를 적는 순간 점프 착지에서 307 ms, 골인에서 79 ms가 튀었다(12-01 렉 미터 기록).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[Jump] " + line);
#if UNITY_EDITOR
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "JumpTest.txt"), text = $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n";
        if (Application.isBatchMode) File.AppendAllText(file, text);
        else System.Threading.Tasks.Task.Run(() => File.AppendAllText(file, text));
#endif
    }

    private void OnGUI()
    {
        if (body == null || predictedLine == null) return;
        if (embedded && (Mathf.Abs(side) > 15f || s < -runUp || s > Last)) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, richText = true };
        float speed = body.linearVelocity.magnitude * 3.6f, need = MinimumSpeed() * 3.6f;
        string color = speed < need ? "#ff6666" : "#88ff88";
        string text = flying ? $"예측 체공 {predictedTime:0.00}초 · {predictedDistance:0.0} m"
                    : flown ? result
                    : $"협곡까지 {Mathf.Max(0f, -s):0} m   넘는 최소 속도 {need:0} km/h   지금 <color={color}>{speed:0} km/h</color>";
        GUI.Label(new Rect(0f, Screen.height * 0.12f, Screen.width, 40f), text, style);
    }
}
