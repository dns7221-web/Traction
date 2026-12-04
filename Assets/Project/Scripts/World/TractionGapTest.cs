using System.Collections;
using System.Collections.Generic;
using System.IO;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 산사태 다운힐 2단계 시험 — 끊긴 길, 벽을 타고 건너기.
//
// 공중에 뜬 길이 왼쪽으로 휘다가 바닥이 끊긴다. 바깥쪽(오른쪽) 벽은 이어져 있어서 벽을 타야 건널 수 있다. 벽이 휘어 있어야 하는
// 이유: 벽이 바이크를 안쪽으로 밀어 주는 힘(구심력)이 곧 타이어를 벽에 누르는 힘이다. 곧은 벽에는 누르는 힘이 없어 못 탄다.
// 길의 곡률은 직선 → 원 → 직선 사이에서 천천히 바뀐다(클로소이드). 툭 바뀌면 진입하자마자 벽 꼭대기까지 튕겨 올라간다.
//
// 다른 시험장처럼 Tools > Traction > Try Gap을 누르면 Play 안에만 생긴다. 씬과 지형은 바꾸지 않는다.
public class TractionGapTest : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    [Header("길(m)")]
    [SerializeField] private Vector2 startXZ = new Vector2(-150f, 45f);
    [SerializeField] private float runUp = 95f;
    [SerializeField] private float turnRadius = 30f;
    [SerializeField] private float entryLength = 18f;
    [SerializeField] private float turnLength = 52f;
    [SerializeField] private float exitLength = 60f; // 28 m에서는 벽에서 초속 4 m로 급히 내려와 바닥에서 튀었다
    [SerializeField] private float runOut = 75f;
    [SerializeField] private float height = 10f;

    [Header("단면(m)")]
    [SerializeField] private float floorHalfWidth = 3f;
    [SerializeField] private float filletRadius = 5f;
    [SerializeField] private float wallHeight = 5f;
    [Tooltip("끊긴 구간에는 이 경사(도)보다 가파른 면만 남는다.")]
    [SerializeField] private float gapSlope = 50f;
    [Tooltip("휘는 길이 다 휜 뒤 이만큼(m) 더 가서 끊긴다. 바깥으로 밀려 벽에 오르는 데 20 m쯤 든다 — 첫 시험에서는 2 m라 오르기 전에 떨어졌다.")]
    [SerializeField] private float gapStartOffset = 24f;
    [SerializeField] private float gapLength = 30f;

    [Header("조향 보조")]
    // 벽에 오르내리는 조향은 좌우 키 세 값(−1·0·1)으로는 맞출 수 없었다(키보드 흉내 12번 중 0번 통과). 이 구간에서만 "알맞은 벽 높이를
    // 따라가는 조향"을 섞는다. 힘은 더하지 않으므로 느리면 그대로 미끄러져 떨어진다. 왼쪽 키는 낮게, 오른쪽 키는 높게 타게 한다.
    [SerializeField, Range(0f, 1f)] private float steerAssist = 1f;
    [Tooltip("좌우 키를 누르고 있을 때 따라갈 벽 경사를 바꾸는 폭(도).")]
    [SerializeField] private float keySlope = 10f;

    [Header("연출")]
    [Tooltip("벽에서 카메라를 기울이는 비율(0 = 안 기울임).")]
    [SerializeField, Range(0f, 1f)] private float cameraTilt = 0.45f;

    [Header("연습")]
    [SerializeField] private Key placeKey = Key.F7;

    private const float Step = 0.4f;

    private Mode mode = Mode.Manual;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private CinemachineCamera cinemachine;
    private GUIStyle style;
    private bool placeRequested;
    private float fallenAt = -1f;

    // 길 중심선(0.4 m 간격).
    private readonly List<Vector3> points = new List<Vector3>();
    private readonly List<Vector3> tangents = new List<Vector3>();
    private readonly List<float> curvatures = new List<float>();
    private float totalLength, gapStart, gapEnd, wallStart, wallEnd, floorY;

    // 이번 스텝의 위치: 길을 따라 s, 단면을 따라 잰 거리(가운데 0, 오른쪽·위 +), 경사(라디안), 바닥에서의 높이.
    private int nearest;
    private float s, across, slope, acrossRate, curvature, above;

    private StreamWriter trace;
    private int traceSkip;
    private int runNumber;

#if UNITY_EDITOR
    private const string SessionKey = "Traction.GapTest";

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
        new GameObject("TractionGapTest (auto)").AddComponent<TractionGapTest>().mode = (Mode)value;
    }
#endif

    // 추가 생성(19일차): 다운힐(TractionDownhillRun)이 이 장면을 길에 끼워 넣을 때 쓴다. 놓을 자리와 방향만 받고, 다시 세우기는 그쪽이 맡는다.
    private bool embedded;
    private Vector3 embedOrigin;
    private float embedHeading;

    public void Embed(Vector3 origin, float heading, float approach, float departure, float depth)
    {
        embedded = true;
        embedOrigin = origin;
        embedHeading = heading;
        runUp = approach;
        runOut = departure;
        height = depth;
        // 다운힐에서는 드리프트 부스트(상한 144 km/h)로 더 빨리 들어온다. 5 m 벽은 130 km/h를 넘으면 넘어갔다(사용자 주행). 시험에서 올라간
        // 높이는 128 km/h 4.9 m, 132 km/h 5.8 m, 142 km/h 7.6 m였고 8 m 벽은 151 km/h에서 넘어갔다.
        wallHeight = 11f;
    }

    public List<Vector3> Centerline
    {
        get
        {
            List<Vector3> list = new List<Vector3>();
            for (int i = 0; i < points.Count; i += 5) list.Add(points[i]);
            return list;
        }
    }
    public Vector3 EndPoint => points[points.Count - 1];
    public Vector3 EndForward => tangents[tangents.Count - 1];

    public void ResetPieces()
    {
        nearest = 0;
        assistIntegral = 0f;
    }

    private IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[Gap] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();
        cinemachine = FindFirstObjectByType<CinemachineCamera>();

        BuildPath();
        BuildMesh();
        if (embedded) yield break;

        yield return new WaitForSeconds(1.5f);
        director.Respawned += OnRespawned;
        Place(0f);
        Debug.Log($"[Gap] 길 {totalLength:0} m, 끊긴 곳 {gapStart:0}~{gapEnd:0} m, 벽 반경 {WallRadius:0} m — 수직 벽 최소 속도 " +
                  $"{MinSpeed(Mathf.PI * 0.5f, WallRadius) * 3.6f:0} km/h(타이어 μ {Grip:0.0}). {placeKey} = 처음 자리에 세우기");
        if (mode == Mode.Auto) StartCoroutine(AutoRuns());
    }

    private void OnDestroy()
    {
        if (director != null) director.Respawned -= OnRespawned;
        if (cinemachine != null) SetTilt(0f);
        if (bike != null) bike.AssistWeight = 0f;
        trace?.Dispose();
    }

    private void OnRespawned() => placeRequested = true;

    private float WallRadius => turnRadius + floorHalfWidth + filletRadius;
    private float ArcLength => filletRadius * Mathf.PI * 0.5f;
    private float Grip => bike.RearWheel.sidewaysFriction.extremumValue * bike.RearWheel.sidewaysFriction.stiffness;

    // 경사 θ, 반경 r에서 미끄러져 내려오지 않는 최소 속도(TractionWallTest와 같은 식).
    private float MinSpeed(float theta, float r)
    {
        float up = Mathf.Sin(theta) - Grip * Mathf.Cos(theta);
        float down = Mathf.Cos(theta) + Grip * Mathf.Sin(theta);
        return up <= 0f ? 0f : Mathf.Sqrt(r * Physics.gravity.magnitude * up / down);
    }

    // ---------- 길 만들기

    private float CurvatureAt(float distance)
    {
        float peak = 1f / turnRadius;
        float d = distance - runUp;
        if (d <= 0f) return 0f;
        if (d < entryLength) return peak * Mathf.SmoothStep(0f, 1f, d / entryLength);
        d -= entryLength;
        if (d < turnLength) return peak;
        d -= turnLength;
        return d < exitLength ? peak * (1f - Mathf.SmoothStep(0f, 1f, d / exitLength)) : 0f;
    }

    // 곡률을 적분해 중심선을 만든다. 왼쪽으로 휘면 곡률 +.
    private void BuildPath()
    {
        totalLength = runUp + entryLength + turnLength + exitLength + runOut;
        Vector3 p = new Vector3(startXZ.x, 0f, startXZ.y);
        if (embedded) p = new Vector3(embedOrigin.x, 0f, embedOrigin.z);
        float heading = embedded ? embedHeading : 0f, highest = float.NegativeInfinity;
        Terrain terrain = Terrain.activeTerrain;
        for (float d = 0f; d <= totalLength; d += Step)
        {
            float k = CurvatureAt(d);
            points.Add(p);
            tangents.Add(new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading)));
            curvatures.Add(k);
            if (terrain != null) highest = Mathf.Max(highest, terrain.SampleHeight(p) + terrain.transform.position.y);
            float middle = heading + k * Step * 0.5f;
            p += new Vector3(Mathf.Cos(middle), 0f, Mathf.Sin(middle)) * Step;
            heading += k * Step;
        }
        floorY = embedded ? embedOrigin.y : (terrain != null ? highest : 0f) + height;
        for (int i = 0; i < points.Count; i++) points[i] = new Vector3(points[i].x, floorY, points[i].z);

        gapStart = runUp + entryLength + gapStartOffset;
        gapEnd = gapStart + gapLength;
        wallStart = runUp - 12f;
        wallEnd = runUp + entryLength + turnLength + exitLength + 30f;
    }

    private static Vector3 RightOf(Vector3 tangent) => Vector3.Cross(Vector3.up, tangent);

    // 단면을 따라 잰 거리 c에서의 (오른쪽으로, 위로).
    private Vector2 ProfileAt(float c)
    {
        if (c <= floorHalfWidth) return new Vector2(c, 0f);
        float arc = c - floorHalfWidth;
        if (arc <= ArcLength)
        {
            float angle = arc / filletRadius;
            return new Vector2(floorHalfWidth + filletRadius * Mathf.Sin(angle), filletRadius * (1f - Mathf.Cos(angle)));
        }
        return new Vector2(floorHalfWidth + filletRadius, filletRadius + arc - ArcLength);
    }

    private float AcrossFor(float slopeDegrees) => floorHalfWidth + filletRadius * Mathf.Min(90f, slopeDegrees) * Mathf.Deg2Rad;

    private void BuildMesh()
    {
        List<float> profile = new List<float>();
        for (int i = 0; i <= 4; i++) profile.Add(Mathf.Lerp(-floorHalfWidth, floorHalfWidth, i / 4f));
        for (int i = 1; i <= 30; i++) profile.Add(floorHalfWidth + ArcLength * i / 30f);
        int wallRows = Mathf.Max(1, Mathf.CeilToInt(wallHeight));
        for (int i = 1; i <= wallRows; i++) profile.Add(floorHalfWidth + ArcLength + wallHeight * i / wallRows);
        int columns = profile.Count;

        List<Vector3> vertices = new List<Vector3>(points.Count * columns);
        // 추가 생성(21일차): 콘크리트 그림용 UV(m) — 단면을 따라 잰 거리 × 길을 따라 잰 거리. 휘어 올라가는 곡면·벽에서도
        //   그림이 면을 따라 늘어남 없이 깔린다(위에서 내려다본 투영이면 벽에서는 세로로 길게 늘어난다).
        List<Vector2> uvs = new List<Vector2>(points.Count * columns);
        for (int i = 0; i < points.Count; i++)
        {
            Vector3 right = RightOf(tangents[i]);
            for (int j = 0; j < columns; j++)
            {
                Vector2 p = ProfileAt(profile[j]);
                vertices.Add(points[i] + right * p.x + Vector3.up * p.y);
                uvs.Add(new Vector2(profile[j], i * Step));
            }
        }

        // 0 바닥, 1 벽 아래(오르는 곡면), 2 벽.
        List<int>[] parts = { new List<int>(), new List<int>(), new List<int>() };
        for (int i = 1; i < points.Count; i++)
        {
            float d = (i - 0.5f) * Step;
            bool gap = d > gapStart && d < gapEnd;
            bool wall = d > wallStart && d < wallEnd;
            for (int j = 1; j < columns; j++)
            {
                float middle = (profile[j - 1] + profile[j]) * 0.5f;
                float degrees = middle <= floorHalfWidth ? 0f : Mathf.Min(90f, (middle - floorHalfWidth) / filletRadius * Mathf.Rad2Deg);
                if (degrees > 0f && !wall) continue;
                if (gap && degrees < gapSlope) continue;

                List<int> triangles = parts[degrees <= 0f ? 0 : degrees < gapSlope ? 1 : 2];
                int current = i * columns + j, below = current - columns;
                triangles.Add(below - 1); triangles.Add(current - 1); triangles.Add(current);
                triangles.Add(below - 1); triangles.Add(current); triangles.Add(below);
            }
        }

        Mesh mesh = new Mesh { name = "GapTest", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = parts.Length;
        for (int i = 0; i < parts.Length; i++) mesh.SetTriangles(parts[i], i);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();   // 노멀 맵용 접선(UV를 넣은 뒤)
        mesh.RecalculateBounds();

        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null) gameObject.layer = terrain.gameObject.layer;
        gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
        // 수정(21일차): 바닥·곡면·벽 모두 콘크리트(콘크리트 수로처럼 한 재질로 이어지게). 바닥만 조금 어둡게 해 곡면이 시작되는 곳이 보이게 한다.
        //   그림을 못 찾으면 예전 단색(회색·갈색·황토).
        Color[] colors = { new Color(0.34f, 0.34f, 0.36f), new Color(0.47f, 0.40f, 0.32f), new Color(0.58f, 0.43f, 0.30f) };
        Color[] tints = { new Color(0.86f, 0.86f, 0.86f), Color.white, Color.white };
        Material[] materials = new Material[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            materials[i] = TractionConcrete.Make(tints[i], colors[i]);
            materials[i].name = "GapTest";
        }
        gameObject.AddComponent<MeshRenderer>().sharedMaterials = materials;

        // 받침 기둥(보이기만 한다). 끊긴 구간에는 세우지 않는다.
        for (float d = 6f; d < totalLength; d += 14f)
        {
            if (d > gapStart - 4f && d < gapEnd + 4f) continue;
            GameObject pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(pillar.GetComponent<Collider>());
            pillar.transform.SetParent(transform, true);
            int i = Mathf.Min(points.Count - 1, Mathf.RoundToInt(d / Step));
            pillar.transform.SetPositionAndRotation(points[i] + Vector3.down * (height * 0.5f + 1.2f), Quaternion.LookRotation(tangents[i]));
            pillar.transform.localScale = new Vector3(floorHalfWidth * 1.2f, height + 2f, 1.2f);
            pillar.GetComponent<MeshRenderer>().sharedMaterial = materials[1];
            TractionConcrete.BoxUV(pillar); // 추가 생성(21일차): 기둥 크기에 맞춘 UV(늘어나지 않게)
        }
    }

    // ---------- 놓기·재기

    private void Place(float speed)
    {
        int i = Mathf.RoundToInt(4f / Step);
        Vector3 position = points[i] + Vector3.up * 0.62f;
        Quaternion rotation = Quaternion.LookRotation(tangents[i], Vector3.up);
        body.linearVelocity = tangents[i] * speed;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        bike.FrontWheel.rotationSpeed = speed / bike.FrontWheel.radius * Mathf.Rad2Deg;
        bike.RearWheel.rotationSpeed = speed / bike.RearWheel.radius * Mathf.Rad2Deg;
        bike.transform.SetPositionAndRotation(position, rotation);
        nearest = i;
        fallenAt = -1f;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (!embedded && keyboard != null && keyboard[placeKey].wasPressedThisFrame) placeRequested = true;
    }

    // Cinemachine이 카메라를 놓기 전에 기울기를 넣는다. 평지에서는 뱅크각이 0이라 그대로다.
    private void LateUpdate()
    {
        if (cinemachine == null || balance == null) return;
        SetTilt(Mathf.Lerp(cinemachine.Lens.Dutch, balance.BankAngle * cameraTilt, 1f - Mathf.Exp(-4f * Time.deltaTime)));
    }

    private void SetTilt(float degrees)
    {
        LensSettings lens = cinemachine.Lens;
        lens.Dutch = degrees;
        cinemachine.Lens = lens;
    }

    private void FixedUpdate()
    {
        if (body == null || points.Count == 0) return;
        if (placeRequested)
        {
            placeRequested = false;
            Place(0f);
            return;
        }
        Locate();
        ApplyAssist();
        // 직접 탈 때 떨어지면 잠깐 뒤 처음 자리로 되돌린다.
        if (mode == Mode.Manual && !embedded)
        {
            if (above < -3f && fallenAt < 0f) fallenAt = Time.time;
            if (fallenAt > 0f && Time.time - fallenAt > 1.6f) Place(0f);
        }
    }

    private void Locate()
    {
        Vector3 contact = Vector3.zero;
        int count = 0;
        if (bike.FrontWheel.GetGroundHit(out WheelHit front)) { contact += front.point; count++; }
        if (bike.RearWheel.GetGroundHit(out WheelHit rear)) { contact += rear.point; count++; }
        Vector3 position = count > 0 ? contact / count : body.position;

        int best = nearest;
        float bestSqr = float.PositiveInfinity;
        for (int i = Mathf.Max(0, nearest - 25); i <= Mathf.Min(points.Count - 1, nearest + 25); i++)
        {
            Vector3 to = position - points[i];
            to.y = 0f;
            if (to.sqrMagnitude >= bestSqr) continue;
            bestSqr = to.sqrMagnitude;
            best = i;
        }
        nearest = best;
        curvature = curvatures[best];

        Vector3 offset = position - points[best];
        Vector3 right = RightOf(tangents[best]);
        float side = Vector3.Dot(offset, right);
        above = offset.y;
        s = best * Step + Vector3.Dot(offset, tangents[best]);

        if (side > floorHalfWidth && above >= filletRadius)
        {
            slope = Mathf.PI * 0.5f;
            across = floorHalfWidth + ArcLength + above - filletRadius;
        }
        else if (side > floorHalfWidth)
        {
            slope = Mathf.Clamp(Mathf.Atan2(side - floorHalfWidth, filletRadius - above), 0f, Mathf.PI * 0.5f);
            across = floorHalfWidth + filletRadius * slope;
        }
        else
        {
            slope = 0f;
            across = side;
        }
        acrossRate = Vector3.Dot(body.linearVelocity, right * Mathf.Cos(slope) + Vector3.up * Mathf.Sin(slope));
    }

    // ---------- 자동 시험

    private IEnumerator AutoRuns()
    {
        TractionCrashSequence crash = director.GetComponent<TractionCrashSequence>();
        if (crash != null) crash.enabled = false;
        bike.AutopilotActive = true;

        // 뒤쪽 12번은 사람이 키보드로 타는 흉내다(키는 −1·0·1뿐). 1 = 휘는 동안 왼쪽 키를 계속 누름, 2 = 아무 키도 안 누름,
        // 3 = 왼쪽 키를 0.3초 누르고 0.3초 떼기, 4 = 벽에 붙어 있는 동안 오른쪽(위) 키를 누름.
        float[] speeds = { 95f, 102f, 108f, 95f, 102f, 108f, 45f, 55f, 65f, 70f, 75f, 80f, 85f, 90f, 95f, 100f, 70f, 85f, 100f, 70f, 85f, 100f, 70f, 85f, 100f, 70f, 85f, 100f };
        int[] styles = { 2, 2, 2, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4 };
        string[] names = { "", " 왼쪽 계속", " 손 놓음", " 왼쪽 톡톡", " 벽에서 오른쪽" };
        int passed = 0;
        for (int run = 0; run < speeds.Length; run++)
        {
            runNumber = run + 1;
            autoFollowing = styles[run] == 0;
            bike.AssistWeight = 0f;
            float target = speeds[run] / 3.6f;
            Place(target);
            float began = Time.time, gapTime = 0f, minSlope = 90f, maxSlope = 0f, maxLoad = 0f, air = 0f, minSpeed = 999f, maxAcross = 0f, integral = 0f;
            string result = "시간 초과";
            // 옮긴 직후 두 스텝은 바퀴가 옛 자리의 접지를 들고 있어서 위치를 잘못 읽는다.
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            nearest = Mathf.RoundToInt(4f / Step);
            Locate();
            while (Time.time - began < 25f)
            {
                yield return new WaitForFixedUpdate();
                Steer(target, ref integral);
                if (styles[run] > 0 && s > runUp && s < wallEnd - 4f) bike.AutopilotSteer = KeyboardSteer(styles[run], Time.time - began);
                Trace();
                if (s > gapStart && s < gapEnd)
                {
                    gapTime += Time.fixedDeltaTime;
                    minSlope = Mathf.Min(minSlope, slope * Mathf.Rad2Deg);
                    maxSlope = Mathf.Max(maxSlope, slope * Mathf.Rad2Deg);
                    maxLoad = Mathf.Max(maxLoad, balance.NormalAcceleration / Physics.gravity.magnitude);
                    minSpeed = Mathf.Min(minSpeed, bike.ForwardSpeed);
                    maxAcross = Mathf.Max(maxAcross, across);
                }
                if (!bike.IsGrounded) air += Time.fixedDeltaTime;
                if (above < -2f) { result = $"추락 @ {s:0} m"; break; }
                if (balance.HasGivenUp) { result = $"넘어짐 @ {s:0} m(경사 {slope * Mathf.Rad2Deg:0}°)"; break; }
                if (s > totalLength - 20f) { result = "통과"; break; }
            }
            if (result == "통과") passed++;
            Report($"[{run + 1}] {speeds[run]:0} km/h{names[styles[run]]} → {result} — 끊긴 구간 {gapTime:0.0}초, 경사 {minSlope:0}~{maxSlope:0}°, 최저 {minSpeed * 3.6f:0} km/h, " +
                   $"하중 최대 {maxLoad:0.0} g, 단면 위치 최대 {maxAcross:0.0}(벽 끝 {floorHalfWidth + ArcLength + wallHeight:0.0}), 체공 {air:0.00}초");
            yield return new WaitForFixedUpdate();
        }
        Report($"끝: {passed}/{speeds.Length} 통과");
        bike.AutopilotActive = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    private float KeyboardSteer(int style, float time)
    {
        if (style == 1) return -1f;
        if (style == 3) return Mathf.Repeat(time, 0.6f) < 0.3f ? -1f : 0f;
        if (style == 4) return slope > 0.8f ? 1f : -1f;
        return 0f;
    }

    // 직선에서는 가운데, 끊긴 구간 앞에서부터 벽, 지난 뒤에는 다시 가운데. 단면 위치를 PD로 따라간다.
    private void Steer(float targetSpeed, ref float integral)
    {
        bike.AutopilotSteer = FollowSteer(0f, ref integral);
        bike.AutopilotThrottle = Mathf.Clamp01((targetSpeed - bike.ForwardSpeed) * 0.6f);
        bike.AutopilotBrake = 0f;
    }

    // 알맞은 단면 위치를 따라가는 조향(−1~1). slopeShift는 따라갈 벽 경사를 더하거나 뺀다(도).
    private float FollowSteer(float slopeShift, ref float integral)
    {
        float speed = Mathf.Max(2f, bike.ForwardSpeed);
        float local = curvature / Mathf.Max(0.2f, 1f + curvature * ProfileAt(across).x);
        float natural = Mathf.Atan(speed * speed * local / Physics.gravity.magnitude) * Mathf.Rad2Deg;
        bool onWall = s >= runUp + entryLength * 0.35f && s <= gapEnd + 2f;
        float goal = onWall ? AcrossFor(Mathf.Clamp(Mathf.Clamp(natural, 62f, 78f) + slopeShift, gapSlope + 6f, 86f)) : 0f;

        float error = Mathf.Clamp(goal - across, onWall ? -4f : -2.8f, 4f);
        integral = Mathf.Clamp(integral + error * 1.5f * Time.fixedDeltaTime, -4f, 4f);
        if (!onWall) integral = Mathf.MoveTowards(integral, 0f, 8f * Time.fixedDeltaTime);
        float outward = Mathf.Clamp(3f * error - 2.8f * acrossRate + integral, -9f, 9f);

        float hold = speed * speed * local * Mathf.Cos(slope);
        float steer = -Mathf.Atan((hold - outward) * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg;
        return Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimitFor(steer)), -1f, 1f);
    }

    private float assistIntegral;
    private bool assisting;

    // 휘기 시작할 때부터 벽에서 내려올 때까지만 조향 보조를 섞는다.
    private void ApplyAssist()
    {
        bool active = !autoFollowing && above > -1f && s > runUp - 2f && s < wallEnd;
        // 끼워 넣었을 때는 다른 장면의 보조를 지우지 않도록, 켰던 것만 끈다.
        active &= !embedded || above > -2f && above < 14f && (body.position - points[nearest]).sqrMagnitude < 25f * 25f;
        if (!active && embedded && !assisting) return;
        assisting = active || bike.AssistWeight > 0.001f;
        if (!active)
        {
            bike.AssistWeight = Mathf.MoveTowards(bike.AssistWeight, 0f, 2f * Time.fixedDeltaTime);
            assistIntegral = 0f;
            return;
        }
        bike.AssistSteer = FollowSteer(bike.SteerInput * keySlope, ref assistIntegral);
        float fade = Mathf.Clamp01((s - (runUp - 2f)) / 10f) * Mathf.Clamp01((wallEnd - s) / 12f);
        bike.AssistWeight = steerAssist * fade;
    }

    // 자동 시험이 직접 조종하는 동안에는 보조를 끈다(키보드 흉내에서는 켠다).
    private bool autoFollowing;

    private void Trace()
    {
#if UNITY_EDITOR
        if (trace == null)
        {
            string folder = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(folder);
            trace = new StreamWriter(Path.Combine(folder, "GapTrace.csv"), false, new System.Text.UTF8Encoding(true));
            trace.WriteLine("run,t,s,across,slope,above,kmh,rate,lean,target,bank,surface_lean,g_load,side_g,steer_in,steer_deg,limit,yaw,yaw_target,f_load,r_load,f_side,r_side,pitch");
        }
        if (traceSkip++ % 3 != 0) return;
        bool f = bike.FrontWheel.GetGroundHit(out WheelHit front), r = bike.RearWheel.GetGroundHit(out WheelHit rear);
        TractionBikeCornering cornering = bike.GetComponent<TractionBikeCornering>();
        float pitch = Mathf.Asin(Mathf.Clamp(bike.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        trace.WriteLine(System.FormattableString.Invariant(
            $"{runNumber},{Time.time:0.00},{s:0.0},{across:0.00},{slope * Mathf.Rad2Deg:0.0},{above:0.00},{bike.ForwardSpeed * 3.6f:0.0},{acrossRate:0.00},{balance.LeanAngle:0.0},{balance.TargetLeanAngle:0.0},{balance.BankAngle:0.0},{balance.SurfaceLean:0.0},{balance.NormalAcceleration / 9.81f:0.00},{balance.SideGravity:0.0},{bike.AutopilotSteer:0.00},{bike.CurrentSteerAngle:0.00},{bike.SteerLimit:0.00},{cornering.ActualYawRate:0.00},{cornering.TargetYawRate:0.00},{(f ? front.force : -1f):0},{(r ? rear.force : -1f):0},{(f ? front.sidewaysSlip : 0f):0.00},{(r ? rear.sidewaysSlip : 0f):0.00},{pitch:0.0}"));
        trace.Flush();
#endif
    }

    private static void Report(string line)
    {
        // 수정(20일차): 호출 기록(스택) 없이 남긴다 — 다운힐에 끼워 탈 때 물체 더미를 지나며 남기는 이 줄이 화면을 끊었다
        // (12-03 렉 미터: 그 판 첫 로그에서 스크립트 FixedUpdate 43~49 ms, 그 뒤로도 한 줄에 4~6 ms. 다운힐 Report와 같은 방식).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[Gap] " + line);
#if UNITY_EDITOR
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "GapTest.txt"), $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n");
#endif
    }

    private void OnGUI()
    {
        if (body == null || points.Count == 0 || bike == null) return;
        if (embedded && (s < 0f || s > totalLength || (body.position - points[nearest]).sqrMagnitude > 25f * 25f)) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleCenter, richText = true };
        Rect area = new Rect(0f, Screen.height * 0.12f, Screen.width, 40f);
        if (above < -3f) { GUI.Label(area, "<color=#ff6666>추락</color>", style); return; }

        float speed = body.linearVelocity.magnitude;
        if (slope * Mathf.Rad2Deg < 15f)
        {
            string where = s < gapStart ? $"끊긴 길까지 {gapStart - s:0} m   A·D를 놓고 W만" : "건넜다";
            GUI.Label(area, $"{where}   지금 {speed * 3.6f:0} km/h", style);
            return;
        }
        float local = curvature / Mathf.Max(0.2f, 1f + curvature * ProfileAt(across).x);
        float minimum = local > 0.002f ? MinSpeed(Mathf.Min(slope, 1.569f), 1f / local) : 0f;
        string color = speed < minimum ? "#ff6666" : "#88ff88";
        GUI.Label(area, $"벽 경사 {slope * Mathf.Rad2Deg:0}°   최소 속도 {minimum * 3.6f:0} km/h   지금 <color={color}>{speed * 3.6f:0} km/h</color>" +
                        $"   하중 {balance.NormalAcceleration / Physics.gravity.magnitude:0.0} g", style);
    }
}
