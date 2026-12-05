using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 도로 위 "노면이 바뀌는 구간" 하나(시험용).
//
// 왜 필요한가: 노면 그립(아스팔트 1.0 / 흙 0.75 / 자갈 0.45)은 9일차부터 있었지만 재질을 "중심선까지의 거리"로만 정해서,
// 도로 위는 처음부터 끝까지 아스팔트였다. 표어("접지력을 잃고, 되찾고, 쓴다")를 보여 주려면 달리는 방향으로도 노면이 바뀌어야 한다.
//
// 구간 하나가 물리(TractionSurfaceGrip이 부르는 Apply)와 화면(도로 위에 까는 얇은 메시)을 같은 시작·길이·페더로 만든다 —
// 보이는 것과 느끼는 것이 어긋나지 않게 하는 TractionSurface의 원칙과 같다.
//
// 씬과 지형을 바꾸지 않는다. Tools > Traction > 장면 시험장 > Try Surface Zone을 누르면 Play에 들어가며 이 오브젝트가 생기고, Play를 끄면 사라진다.
// 코스에 넣기로 하면 그때 트랙 데이터로 옮긴다.
public class TractionSurfaceZone : MonoBehaviour
{
    public enum Kind { Dirt, Gravel }

    [Header("구간")]
    [SerializeField] private Kind kind = Kind.Dirt;
    // 능선 코스 마지막 S자 다음의 왼쪽 코너(1328~1388 m, 반경 49 m) 안쪽 40 m. 코너를 아스팔트로 들어가 중간에 잃고, 빠져나가기
    // 전에 되찾는다.
    [SerializeField] private float startDistance = 1338f;
    [SerializeField] private float length = 40f;
    [Tooltip("구간 앞뒤에서 그립이 바뀌는 길이(m). 0에 가까우면 바퀴가 닿는 순간 툭 바뀐다.")]
    [SerializeField] private float feather = 2f;

    [Header("연습")]
    [Tooltip("F7을 누르면 구간 시작에서 이만큼(m) 앞에 세운다.")]
    [SerializeField] private float practiceRunUp = 90f;
    [SerializeField] private Key practiceKey = Key.F7;

    // 도로에서 띄우는 높이(m). 지형과 노면 메시의 높이 차(하이트맵 한 단계 18 mm)보다 커야 지형이 뚫고 올라오지 않는다.
    private const float VisualLift = 0.03f;
    private const float VisualStep = 1f;
    private const int VisualColumns = 9;

    // 지금 켜진 구간. 없으면 TractionSurfaceGrip은 예전과 똑같이 동작한다.
    public static TractionSurfaceZone Active { get; private set; }

    private TractionRaceDirector director;
    private TractionTrackPath track;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private TractionSurfaceGrip grip;
    private Rigidbody body;
    private GUIStyle style;

    private float radius;
    private float zoneGrip = 1f;

    // 이번 통과에서 잰 값.
    private bool inside;
    private bool fell;
    private float entrySpeed;
    private float minSpeed;
    private float maxLean;
    private float maxSlip;
    private float maxOffset;
    private float insideTime;
    private float airTime;

#if UNITY_EDITOR
    // TractionRideRecorder와 같은 방식: Play에 들어가면 도메인이 다시 로드되므로 "켜 달라"는 표시를 SessionState에 남긴다.
    private const string SessionKey = "Traction.SurfaceZone";

    public static void RequestRun(Kind requested)
    {
        UnityEditor.SessionState.SetInt(SessionKey, (int)requested + 1);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootFromMenu()
    {
        int value = UnityEditor.SessionState.GetInt(SessionKey, 0);
        if (value == 0) return;
        UnityEditor.SessionState.SetInt(SessionKey, 0);

        // 측정 프로브는 같은 바이크에 자동 주행을 걸므로 꺼 둔다.
        foreach (TractionPhysicsProbe probe in FindObjectsByType<TractionPhysicsProbe>(FindObjectsSortMode.None))
        {
            probe.enabled = false;
        }
        TractionSurfaceZone zone = new GameObject("TractionSurfaceZone (auto)").AddComponent<TractionSurfaceZone>();
        zone.kind = (Kind)(value - 1);
    }
#endif

    private void OnEnable() => Active = this;

    private void OnDisable()
    {
        if (Active == this) Active = null;
        if (director != null) director.Respawned -= CancelPass;
    }

    // Awake가 아니라 Start인 이유: 중심선 누적 거리는 레이스 디렉터의 Awake에서 만들어진다.
    private void Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        track = FindFirstObjectByType<TractionTrackPath>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || track == null || bike == null || director.TotalLength <= 0f)
        {
            Debug.LogWarning("[SurfaceZone] 레이스 디렉터·트랙·바이크를 찾지 못했다. 끈다.");
            enabled = false;
            return;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        grip = bike.GetComponent<TractionSurfaceGrip>();
        body = bike.GetComponent<Rigidbody>();
        director.Respawned += CancelPass;

        if (grip != null)
        {
            zoneGrip = grip.GripOf(kind == Kind.Dirt
                ? new TractionSurfaceWeights { Dirt = 1f }
                : new TractionSurfaceWeights { Gravel = 1f });
        }
        radius = RadiusAround(startDistance + length * 0.5f, 10f);
        BuildVisual();

        Debug.Log($"[SurfaceZone] {KindName} 구간 {startDistance:0}~{startDistance + length:0} m, 반경 {radius:0} m, " +
                  $"μ {zoneGrip:0.00} → 예측 한계 {LimitSpeed * 3.6f:0} km/h (아스팔트 {AsphaltLimitSpeed * 3.6f:0} km/h). " +
                  $"{practiceKey} = {practiceRunUp:0} m 앞에 세우기");
    }

    private string KindName => kind == Kind.Dirt ? "흙" : "자갈";

    // 평지 정상 선회: 필요한 옆힘 m·v²/r이 마찰 한계 μ·m·g를 넘지 않는 최고 속도.
    private float LimitSpeed => Mathf.Sqrt(radius * Physics.gravity.magnitude * zoneGrip);
    private float AsphaltLimitSpeed => Mathf.Sqrt(radius * Physics.gravity.magnitude);

    // 아스팔트 몫만 구간의 재질로 바꾼다. 갓길·자갈 트랩은 원래 재질 그대로 둔다.
    public TractionSurfaceWeights Apply(TractionSurfaceWeights w, float distanceAlong)
    {
        float moved = w.Asphalt * CoverageAt(distanceAlong);
        if (moved <= 0f) return w;

        w.Asphalt -= moved;
        if (kind == Kind.Dirt) w.Dirt += moved;
        else w.Gravel += moved;
        return w;
    }

    // 구간 안 1, 밖 0. 앞뒤 페더에서 부드럽게 바뀐다.
    private float CoverageAt(float distanceAlong)
    {
        float into = IntoZone(distanceAlong);
        if (into <= 0f || into >= length) return 0f;
        float edge = Mathf.Max(0.01f, feather);
        return TractionSurface.Smooth(into, 0f, edge) * (1f - TractionSurface.Smooth(into, length - edge, length));
    }

    // 구간 시작에서 얼마나 들어왔는지(m). 폐루프라 반 바퀴를 넘으면 음수(아직 앞)로 감는다.
    private float IntoZone(float distanceAlong)
    {
        float total = director != null ? director.TotalLength : 0f;
        float into = distanceAlong - startDistance;
        if (total > 0f) into = Mathf.Repeat(into + total * 0.5f, total) - total * 0.5f;
        return into;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard[practiceKey].wasPressedThisFrame)
        {
            CancelPass();
            director.PlaceAtDistance(startDistance - practiceRunUp);
        }
    }

    private void FixedUpdate()
    {
        if (director == null || body == null) return;

        float into = IntoZone(director.DistanceAlongTrack);
        bool now = into > 0f && into < length && director.DistanceFromCenter < track.RunoffEdge;

        if (now && !inside)
        {
            inside = true;
            fell = false;
            entrySpeed = minSpeed = body.linearVelocity.magnitude;
            maxLean = maxSlip = maxOffset = insideTime = airTime = 0f;
        }
        if (now) Measure();
        if (!now && inside) FinishPass(into >= length);
    }

    private void Measure()
    {
        insideTime += Time.fixedDeltaTime;
        if (!bike.IsGrounded) airTime += Time.fixedDeltaTime;
        minSpeed = Mathf.Min(minSpeed, body.linearVelocity.magnitude);
        maxOffset = Mathf.Max(maxOffset, director.DistanceFromCenter);
        if (balance != null)
        {
            maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));
            fell |= balance.HasGivenUp;
        }

        // 차체 미끄럼각: 바이크가 보는 방향과 실제로 가는 방향의 차이(수평면).
        Vector3 velocity = Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up);
        Vector3 forward = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up);
        if (velocity.sqrMagnitude > 9f && forward.sqrMagnitude > 0.01f)
        {
            maxSlip = Mathf.Max(maxSlip, Vector3.Angle(forward, velocity));
        }
    }

    private void FinishPass(bool leftThroughEnd)
    {
        inside = false;
        string outcome = fell ? "넘어짐" : leftThroughEnd ? "통과" : "코스 이탈";
        Debug.Log($"[SurfaceZone] {KindName} {outcome} — 진입 {entrySpeed * 3.6f:0} km/h(예측 한계 {LimitSpeed * 3.6f:0}), " +
                  $"구간 안 최저 {minSpeed * 3.6f:0} km/h, 최대 린 {maxLean:0.0}°(예측 한계 {Mathf.Atan(zoneGrip) * Mathf.Rad2Deg:0.0}°), " +
                  $"최대 미끄럼 {maxSlip:0.0}°, 중심선에서 최대 {maxOffset:0.0} m, {insideTime:0.00}초(체공 {airTime:0.00}초)");
    }

    // 리스폰·F7로 옮겨지면 재던 통과는 버린다.
    private void CancelPass() => inside = false;

    // 화면 위쪽에 예측 한계와 지금 속도를 같이 보여 준다. 구간 근처에서만 뜬다.
    private void OnGUI()
    {
        if (director == null || body == null) return;
        float into = IntoZone(director.DistanceAlongTrack);
        if (into < -80f || into > length + 15f) return;

        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleCenter, richText = true };
        float speed = body.linearVelocity.magnitude * 3.6f;
        float limit = LimitSpeed * 3.6f;
        string color = speed > limit ? "#ff6666" : "#88ff88";
        string where = into < 0f ? $"{KindName} 구간까지 {-into:0} m" : into < length ? $"{KindName} 위" : "아스팔트";
        string gripText = grip != null ? $"   그립 앞 {grip.FrontGrip:0.00} 뒤 {grip.RearGrip:0.00}" : "";
        GUI.Label(new Rect(0f, Screen.height * 0.12f, Screen.width, 40f),
                  $"{where}   예측 한계 {limit:0} km/h   지금 <color={color}>{speed:0} km/h</color>{gripText}", style);
    }

    // 중심선 세 점을 지나는 원의 반경(수평면).
    private float RadiusAround(float distance, float chord)
    {
        Vector3 a = director.PointAtDistance(distance - chord), b = director.PointAtDistance(distance), c = director.PointAtDistance(distance + chord);
        a.y = b.y = c.y = 0f;
        float area2 = Vector3.Cross(b - a, c - a).magnitude;
        if (area2 < 0.01f) return 9999f;
        return Vector3.Distance(a, b) * Vector3.Distance(b, c) * Vector3.Distance(a, c) / (2f * area2);
    }

    // 도로 폭만큼의 얇은 띠를 노면 바로 위에 깐다. 콜라이더는 없다 — 바퀴는 원래 노면을 밟고 그립만 바뀐다.
    private void BuildVisual()
    {
        int rows = Mathf.Max(2, Mathf.CeilToInt(length / VisualStep) + 1);
        float halfWidth = track.RoadHalfWidth;
        TerrainLayer layer = FindLayer(kind == Kind.Dirt ? "Dirt" : "Gravel");
        Vector2 tile = layer != null && layer.tileSize.x > 0.01f && layer.tileSize.y > 0.01f ? layer.tileSize : new Vector2(4f, 4f);

        List<Vector3> vertices = new List<Vector3>(rows * VisualColumns);
        List<Vector2> uvs = new List<Vector2>(rows * VisualColumns);
        List<int> triangles = new List<int>((rows - 1) * (VisualColumns - 1) * 6);
        for (int row = 0; row < rows; row++)
        {
            float d = startDistance + length * row / (rows - 1);
            Vector3 center = director.PointAtDistance(d);
            Vector3 ahead = director.PointAtDistance(d + 2f) - director.PointAtDistance(d - 2f);
            ahead.y = 0f;
            Vector3 right = Vector3.Cross(Vector3.up, ahead.normalized);
            for (int column = 0; column < VisualColumns; column++)
            {
                float across = Mathf.Lerp(-halfWidth, halfWidth, column / (VisualColumns - 1f));
                Vector3 point = center + right * across;
                point.y = GroundHeight(point) + VisualLift;
                vertices.Add(point);
                uvs.Add(new Vector2(point.x / tile.x, point.z / tile.y));
                if (row == 0 || column == 0) continue;

                int current = row * VisualColumns + column;
                int below = current - VisualColumns;
                triangles.Add(below - 1); triangles.Add(current - 1); triangles.Add(current);
                triangles.Add(below - 1); triangles.Add(current); triangles.Add(below);
            }
        }

        Mesh mesh = new Mesh { name = "SurfaceZone" };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer meshRenderer = gameObject.AddComponent<MeshRenderer>();
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "SurfaceZone" };
        material.SetFloat("_Smoothness", 0f);
        Color fallback = kind == Kind.Dirt ? new Color(0.5f, 0.38f, 0.26f) : new Color(0.55f, 0.53f, 0.5f);
        // 지형이 같은 재질을 칠할 때 쓰는 텍스처를 그대로 써서 갓길·자갈 트랩과 같은 땅으로 보이게 한다.
        if (layer != null && layer.diffuseTexture != null) material.SetTexture("_BaseMap", layer.diffuseTexture);
        else material.SetColor("_BaseColor", fallback);
        meshRenderer.sharedMaterial = material;
    }

    // 수정(20일차): 다운힐 흙길도 같은 텍스처를 쓰도록 internal로.
    internal static TerrainLayer FindLayer(string keyword)
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null || terrain.terrainData == null) return null;
        foreach (TerrainLayer layer in terrain.terrainData.terrainLayers)
        {
            if (layer != null && layer.name.Contains(keyword)) return layer;
        }
        return null;
    }

    // 지형과 노면 메시 중 높은 쪽. 울타리·바이크는 걸러 낸다.
    private static float GroundHeight(Vector3 point)
    {
        float best = float.NegativeInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * 100f, Vector3.down, 300f))
        {
            if (hit.collider is TerrainCollider || hit.collider.TryGetComponent(out TractionRoadSurface _))
            {
                best = Mathf.Max(best, hit.point.y);
            }
        }
        return float.IsNegativeInfinity(best) ? point.y : best;
    }
}
