using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 산사태 다운힐 3단계 시험 — 출렁다리와 무너지는 길.
//
// 출렁다리는 판자(Rigidbody)를 경첩(HingeJoint)으로 이은 사슬이다. 판자마다 양옆 줄이 받쳐 주는 힘(스프링·댐퍼)만 코드로 걸고,
// 오토바이 무게로 처지고 출렁이는 것은 물리 엔진이 푼다(WheelCollider는 밟은 물체에 힘을 돌려준다 — 1단계에서 확인).
// 오토바이가 지나가면 뒤에서부터 경첩이 끊기며 무너져 쫓아온다. 무너지는 앞선(front)보다 느리면 같이 떨어진다.
// 이어지는 길은 콘크리트 판이 같은 방식으로 차례로 떨어진다.
//
// 다른 시험장처럼 Tools > Traction > Try Bridge를 누르면 Play 안에만 생긴다. 씬과 지형은 바꾸지 않는다.
public class TractionBridgeTest : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    // 판자·콘크리트 판의 레이어(이름 없는 사용자 레이어). 서로는 부딪히지 않게 해서 떨어질 때 옆 판에 걸리지 않게 한다.
    private const int PieceLayer = 11;
    // 추가 생성(21일차): 출렁다리 판자 오브젝트 이름 — 바이크 소리(TractionBikeContactAudio)가 바퀴가 판자 위인지 이 이름으로 가린다.
    public const string PlankName = "Plank";

    [Header("길(m)")]
    [SerializeField] private Vector2 startXZ = new Vector2(-150f, 45f);
    [SerializeField] private float height = 14f;
    [SerializeField] private float runUp = 60f;
    [SerializeField] private float islandLength = 14f;
    [SerializeField] private float runOut = 45f;
    [SerializeField] private float platformWidth = 7f;

    [Header("출렁다리")]
    [SerializeField] private int plankCount = 80;
    [SerializeField] private float plankLength = 0.5f;
    [SerializeField] private float plankWidth = 3.4f;
    [SerializeField] private float plankMass = 24f;
    [Tooltip("가운데가 처진 깊이(m).")]
    [SerializeField] private float sag = 0.5f;
    [Tooltip("판자 한 장을 받치는 줄의 세기(N/m). 작을수록 깊게 처진다.")]
    [SerializeField] private float ropeStiffness = 1000f;
    [SerializeField] private float ropeDamping = 240f;
    [Tooltip("좌우로 기우는 것을 받치는 세기(처짐 세기의 몇 배인지). 작으면 가운데에서 조금만 벗어나도 판자가 기울어 바이크가 옆으로 밀린다.")]
    [SerializeField] private float rollFactor = 6f;
    [SerializeField] private float rollDamping = 0.6f;
    [Tooltip("양 끝 판자를 이만큼(배) 더 단단하게 받친다. 끝이 무르면 건너편 땅과 꺾인 각이 커져 튕긴다.")]
    [SerializeField] private float endFactor = 8f;
    [SerializeField] private float endLength = 12f;

    [Header("무너지는 길")]
    [SerializeField] private int slabCount = 12;
    [SerializeField] private float slabLength = 4f;
    [SerializeField] private float slabWidth = 6f;
    [SerializeField] private float slabMass = 1500f;

    [Header("쫓아오는 붕괴")]
    [Tooltip("올라탄 뒤 무너지기 시작할 때까지(초).")]
    [SerializeField] private float collapseDelay = 0.8f;
    [Tooltip("무너지는 앞선이 따라오는 속도(m/s).")]
    [SerializeField] private float collapseSpeed = 16f;

    [Header("조향 보조")]
    // 흔들리는 좁은 다리에서 좌우 키 세 값만으로는 가운데를 지키기 어렵다(키보드 흉내 6번 중 3번 통과). 다리와 무너지는 길에서만 "가운데로
    // 돌아오는 조향"을 섞는다. 좌우 키는 따라갈 자리를 옮긴다. 힘은 더하지 않는다.
    [SerializeField, Range(0f, 1f)] private float steerAssist = 1f;
    [SerializeField] private float keyOffset = 0.5f;

    [Header("연습")]
    [SerializeField] private Key placeKey = Key.F7;

    private Mode mode = Mode.Manual;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private GUIStyle style;
    private Material roadMaterial, plankMaterial, slabMaterial, ropeMaterial;

    private Vector3 origin, forward, right;
    private float bridgeStart, bridgeEnd, slabStart, slabEnd, total;

    private Transform root;
    private readonly List<Rigidbody> planks = new List<Rigidbody>();
    private readonly List<HingeJoint> hinges = new List<HingeJoint>();
    private HingeJoint endHinge;
    private readonly List<Vector3> rest = new List<Vector3>();
    private readonly List<Rigidbody> slabs = new List<Rigidbody>();
    private readonly List<Collider> platforms = new List<Collider>();
    private LineRenderer[] ropes;
    private int brokenPlanks, fallenSlabs;
    private float bridgeEnteredAt, slabEnteredAt;

    private float s, side, above;
    private float deepest;
    private float closest;
    private bool placeRequested;
    private float fallenAt = -1f;

#if UNITY_EDITOR
    private const string SessionKey = "Traction.BridgeTest";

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
        new GameObject("TractionBridgeTest (auto)").AddComponent<TractionBridgeTest>().mode = (Mode)value;
    }
#endif

    // 추가 생성(19일차): 다운힐(TractionDownhillRun)이 이 장면을 길에 끼워 넣을 때 쓴다. 놓을 자리와 방향만 받고, 다시 세우기는 그쪽이 맡는다.
    private bool embedded;
    private Vector3 embedOrigin, embedForward;

    public void Embed(Vector3 from, Vector3 direction, float approach, float departure, float depth)
    {
        embedded = true;
        embedOrigin = from;
        embedForward = direction;
        runUp = approach;
        runOut = departure;
        height = depth;
        // 앞 장면에서 흔들린 채 들어오므로 시험장보다 넓게 놓는다.
        plankWidth = 5f;
        slabWidth = 10f;
        platformWidth = 12f;
    }

    public float Total => total;

    public void ResetPieces()
    {
        if (root != null) Rebuild();
    }

    // 다른 장면에 있을 때 이 장면의 규칙이 걸리지 않게 하는 범위.
    // 높이도 본다 — 길이 위아래로 겹쳤을 때 다리의 보조가 8 m 위 길의 바이크를 끌어당겨 떨어뜨렸다.
    private bool Near => Mathf.Abs(above) < 6f && Mathf.Abs(side) < 12f && s > -5f && s < total + 5f;

    private IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[Bridge] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();

        // 수정(21일차): 길 발판(출렁다리 앞·사이 섬·무너지는 길 뒤)은 다운힐 길과 같은 아스팔트 그림 — 길에서 그대로 이어져 보이게
        //   (못 찾으면 예전 회색). UV는 MakeBox에서 상자 크기(m)로 넣으므로 아스팔트 배율도 1 m 기준으로.
        roadMaterial = MakeMaterial(new Color(0.34f, 0.34f, 0.36f));
        TractionAsphalt.Apply(roadMaterial, 1f);
        // 수정(21일차): 다리 판자는 낡은 나뭇결 그림(plank_b_00001, 색은 예전 갈색에 맞춤, 못 찾으면 예전 단색) — 1 m에 한 장.
        //   UV는 판자를 만들 때 TractionTexture.BoxUV로(판자는 x로 길어 결이 판자 길이를 따라간다, 판자마다 무늬를 민다).
        plankMaterial = TractionTexture.Make("Wood_Plank", TractionTexture.WoodPlankColor, Vector2.one, 0.05f);
        // 수정(21일차): 무너지는 판·기둥은 콘크리트 그림(못 찾으면 예전 회색). UV는 MakeBox에서 상자 크기에 맞춘다.
        slabMaterial = TractionConcrete.Make(Color.white, new Color(0.52f, 0.51f, 0.49f));
        // 수정(21일차): 밧줄은 세 가닥 꼰 그림(Rope — 그림 모델은 밧줄 전체·매듭을 그려서 코드로 만듦: 가닥 사이 홈·섬유 줄·둥근 단면 음영,
        //   평균은 예전 단색). 그림 가로 한 장 = 꼬임 한 바퀴 0.21 m(지름 7 cm의 약 3배). 밧줄 LineRenderer를 Tile로 두면 u가 길이(m)라
        //   재질 배율 1/0.21로 한 장 길이를 정한다. 못 찾으면 예전 단색.
        const float ropeLay = 0.21f;
        ropeMaterial = TractionTexture.Make("Rope", new Color(0.35f, 0.28f, 0.2f), new Vector2(1f / ropeLay, 1f), 0.05f);

        forward = embedded ? embedForward : Vector3.right;
        right = Vector3.Cross(Vector3.up, forward);
        bridgeStart = runUp;
        bridgeEnd = bridgeStart + plankCount * plankLength;
        slabStart = bridgeEnd + islandLength;
        slabEnd = slabStart + slabCount * slabLength;
        total = slabEnd + runOut;
        origin = embedded ? embedOrigin : new Vector3(startXZ.x, HighestGround() + height, startXZ.y);

        BuildPlatform(0f, bridgeStart);
        BuildPlatform(bridgeEnd, slabStart);
        BuildPlatform(slabEnd, total);
        Rebuild();
        if (embedded) yield break;

        yield return new WaitForSeconds(1.5f);
        director.Respawned += OnRespawned;
        Place(0f, 0f);
        Debug.Log($"[Bridge] 출렁다리 {bridgeStart:0}~{bridgeEnd:0} m, 무너지는 길 {slabStart:0}~{slabEnd:0} m. 붕괴는 {collapseDelay:0.0}초 뒤 " +
                  $"{collapseSpeed * 3.6f:0} km/h로 쫓아온다 → 다리 평균 {Needed(bridgeEnd - bridgeStart) * 3.6f:0} km/h, " +
                  $"길 평균 {Needed(slabEnd - slabStart) * 3.6f:0} km/h보다 빨라야 한다. {placeKey} = 다시 세우기");
        if (mode == Mode.Auto) StartCoroutine(AutoRuns());
    }

    private void OnDestroy()
    {
        if (director != null) director.Respawned -= OnRespawned;
        if (bike != null) bike.AssistWeight = 0f;
        trace?.Dispose();
    }

    private void OnRespawned() => placeRequested = true;

    // 길이 L을 붕괴에 잡히지 않고 지나려면 필요한 평균 속도: L / (지연 + L/붕괴 속도).
    private float Needed(float distance) => distance / (collapseDelay + distance / collapseSpeed);

    private Vector3 At(float distance, float sideways, float up) => origin + forward * distance + right * sideways + Vector3.up * up;

    private float HighestGround()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null) return 0f;
        float best = float.NegativeInfinity;
        for (float d = 0f; d <= 220f; d += 2f)
        {
            Vector3 p = new Vector3(startXZ.x, 0f, startXZ.y) + Vector3.right * d;
            best = Mathf.Max(best, terrain.SampleHeight(p) + terrain.transform.position.y);
        }
        return best;
    }

    // ---------- 만들기

    private static Material MakeMaterial(Color color)
    {
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", 0.05f);
        return material;
    }

    private GameObject MakeBox(string name, Transform parent, Vector3 center, Quaternion rotation, Vector3 size, Material material)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, true);
        go.transform.SetPositionAndRotation(center, rotation);
        go.transform.localScale = size;
        go.GetComponent<MeshRenderer>().sharedMaterial = material;
        // 추가 생성(21일차): 콘크리트·아스팔트 그림이 판·기둥·길 발판 크기에 맞게(늘어나지 않게)
        if (material == slabMaterial || material == roadMaterial) TractionTexture.BoxUV(go);
        return go;
    }

    private void BuildPlatform(float from, float to)
    {
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        GameObject go = MakeBox("Platform", transform, At((from + to) * 0.5f, 0f, -0.5f), rotation, new Vector3(platformWidth, 1f, to - from), roadMaterial);
        platforms.Add(go.GetComponent<Collider>());
        for (float d = from + 4f; d < to; d += 18f)
        {
            GameObject pillar = MakeBox("Pillar", transform, At(d, 0f, -height * 0.5f - 1.5f), rotation, new Vector3(platformWidth * 0.5f, height + 1f, 1.4f), slabMaterial);
            Destroy(pillar.GetComponent<Collider>());
        }
    }

    private void Rebuild()
    {
        if (root != null) Destroy(root.gameObject);
        root = new GameObject("BridgePieces").transform;
        planks.Clear();
        hinges.Clear();
        rest.Clear();
        slabs.Clear();
        brokenPlanks = fallenSlabs = 0;
        bridgeEnteredAt = slabEnteredAt = -1f;
        deepest = 0f;
        closest = float.PositiveInfinity;

        BuildBridge();
        BuildSlabs();
    }

    // 처진 모양(포물선)으로 판자를 놓고 이웃끼리 경첩으로 잇는다.
    private float SagAt(float u) => -4f * sag * u * (1f - u);

    private void BuildBridge()
    {
        for (int i = 0; i < plankCount; i++)
        {
            Vector3 a = At(bridgeStart + i * plankLength, 0f, SagAt((float)i / plankCount));
            Vector3 b = At(bridgeStart + (i + 1) * plankLength, 0f, SagAt((i + 1f) / plankCount));
            Vector3 along = (b - a).normalized;
            Quaternion rotation = Quaternion.LookRotation(along, Vector3.Cross(along, right));
            // 윗면이 처진 선에 오도록 두께 절반만큼 내린다. 틈으로 바퀴가 빠지지 않게 길이는 거의 꽉 채운다.
            const float thickness = 0.1f;
            Vector3 center = (a + b) * 0.5f - rotation * Vector3.up * (thickness * 0.5f);
            // 수정(21일차): 이름을 상수 PlankName으로(소리 쪽이 같은 이름을 읽는다).
            GameObject go = MakeBox(PlankName, root, center, rotation, new Vector3(plankWidth, thickness, Vector3.Distance(a, b) * 0.99f), plankMaterial);
            TractionTexture.BoxUV(go, i % 5); // 추가 생성(21일차): 나뭇결이 판자 크기에 맞게, 판자마다 무늬를 밀어서(다섯 가지)
            go.layer = PieceLayer;
            Collider collider = go.GetComponent<Collider>();
            collider.excludeLayers = 1 << PieceLayer;
            foreach (Collider platform in platforms) Physics.IgnoreCollision(collider, platform);

            Rigidbody plank = go.AddComponent<Rigidbody>();
            plank.mass = plankMass;
            plank.interpolation = RigidbodyInterpolation.Interpolate;
            plank.solverIterations = 30;
            plank.solverVelocityIterations = 10;
            plank.linearDamping = 0.05f;
            plank.angularDamping = 0.4f;
            planks.Add(plank);
            rest.Add(center);

            hinges.Add(MakeHinge(plank, i > 0 ? planks[i - 1] : null, -0.5f));
        }
        endHinge = MakeHinge(planks[plankCount - 1], null, 0.5f);

        ropes = new LineRenderer[2];
        for (int k = 0; k < 2; k++)
        {
            LineRenderer rope = new GameObject("Rope").AddComponent<LineRenderer>();
            rope.transform.SetParent(root, false);
            rope.sharedMaterial = ropeMaterial;
            rope.startWidth = rope.endWidth = 0.07f;
            rope.textureMode = LineTextureMode.Tile;   // 추가 생성(21일차): 그림이 길이(m)마다 반복(늘어나지 않게)
            rope.generateLightingData = true;          // 추가 생성(21일차): Lit 재질용 법선(카메라를 보는 띠)
            ropes[k] = rope;
        }
    }

    // 판자의 앞(-0.5)·뒤(+0.5) 윗모서리에 좌우 축 경첩을 단다. 윗모서리를 축으로 삼아야 굽어도 윗면에 턱이 생기지 않는다.
    private static HingeJoint MakeHinge(Rigidbody plank, Rigidbody to, float end)
    {
        HingeJoint hinge = plank.gameObject.AddComponent<HingeJoint>();
        hinge.connectedBody = to;
        hinge.anchor = new Vector3(0f, 0.5f, end);
        hinge.axis = Vector3.right;
        return hinge;
    }

    private void BuildSlabs()
    {
        const float thickness = 0.5f;
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        for (int i = 0; i < slabCount; i++)
        {
            GameObject go = MakeBox("Slab", root, At(slabStart + (i + 0.5f) * slabLength, 0f, -thickness * 0.5f), rotation,
                                    new Vector3(slabWidth, thickness, slabLength), slabMaterial);
            go.layer = PieceLayer;
            Collider collider = go.GetComponent<Collider>();
            collider.excludeLayers = 1 << PieceLayer;
            foreach (Collider platform in platforms) Physics.IgnoreCollision(collider, platform);
            Rigidbody slab = go.AddComponent<Rigidbody>();
            slab.mass = slabMass;
            slab.isKinematic = true;
            slab.interpolation = RigidbodyInterpolation.Interpolate;
            slabs.Add(slab);
            // 추가 생성(21일차): 떨어진 판이 어딘가에 부딪히면 큰 바위 충돌음(낮게 — 1.5 t 콘크리트). 직접 타는 판에서만 소리가 난다
            //   (TractionImpactAudio.Prepare 전에는 Play가 아무것도 안 한다).
            go.AddComponent<TractionImpactSound>().Set(TractionImpactAudio.Kind.RockHeavy, 0.7f);
        }
    }

    private void Place(float speed, float sideways)
    {
        Vector3 position = At(4f, sideways, 0.62f);
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
        body.linearVelocity = forward * speed;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        bike.FrontWheel.rotationSpeed = speed / bike.FrontWheel.radius * Mathf.Rad2Deg;
        bike.RearWheel.rotationSpeed = speed / bike.RearWheel.radius * Mathf.Rad2Deg;
        bike.transform.SetPositionAndRotation(position, rotation);
        fallenAt = -1f;
        Locate();
    }

    // ---------- 매 스텝

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (!embedded && keyboard != null && keyboard[placeKey].wasPressedThisFrame) placeRequested = true;
        DrawRopes();
    }

    private void FixedUpdate()
    {
        if (body == null || root == null) return;
        if (placeRequested)
        {
            placeRequested = false;
            Rebuild();
            Place(0f, 0f);
            return;
        }
        Locate();
        HoldBridge();
        Collapse();
        ApplyAssist();

        if (mode == Mode.Manual && !embedded)
        {
            if (above < -4f && fallenAt < 0f) fallenAt = Time.time;
            if (fallenAt > 0f && Time.time - fallenAt > 1.6f) placeRequested = true;
        }
    }

    private void Locate()
    {
        Vector3 local = body.position - origin;
        s = Vector3.Dot(local, forward);
        side = Vector3.Dot(local, right);
        above = local.y;
    }

    // 양옆 줄이 판자를 받치는 힘. 제자리에서는 무게와 정확히 비기고, 처진 만큼 더 세게 당긴다. 좌우를 따로 걸어 기우는 것도 받친다.
    private void HoldBridge()
    {
        float weight = plankMass * Physics.gravity.magnitude;
        for (int i = brokenPlanks; i < planks.Count; i++)
        {
            Rigidbody plank = planks[i];
            // 양 끝으로 갈수록 단단하게.
            float toEnd = Mathf.Min(i + 0.5f, planks.Count - i - 0.5f) * plankLength;
            float scale = Mathf.Lerp(1f, endFactor, Mathf.Pow(1f - Mathf.Clamp01(toEnd / endLength), 2f));
            Vector3 arm = plank.rotation * Vector3.right * (plankWidth * 0.5f);
            Vector3 leftPoint = plank.position - arm, rightPoint = plank.position + arm;
            float leftDrop = leftPoint.y - rest[i].y, rightDrop = rightPoint.y - rest[i].y;
            float leftSpeed = plank.GetPointVelocity(leftPoint).y, rightSpeed = plank.GetPointVelocity(rightPoint).y;
            float drop = (leftDrop + rightDrop) * 0.5f, speed = (leftSpeed + rightSpeed) * 0.5f;
            // 감쇠는 물리 한 스텝에 속도를 뒤집지 않는 범위여야 한다(감쇠 ÷ 질량 × 0.02초 < 1). 좌우 기울기에도 rollFactor(6배)를 곱했더니
            // 이 값이 5를 넘어 판자가 떨면서 바이크를 튕겼다(처짐이 0으로 나와서 알았다). 기울기 감쇠는 배율 없이, 양 끝은 제곱근으로 건다.
            float common = weight * 0.5f - (ropeStiffness * drop * scale + ropeDamping * speed * Mathf.Sqrt(scale)) * 0.5f;
            float tilt = (ropeStiffness * rollFactor * (rightDrop - drop) + ropeDamping * rollDamping * (rightSpeed - speed)) * 0.5f;
            // 줄은 당길 수만 있고 밀 수는 없다.
            plank.AddForceAtPosition(Vector3.up * Mathf.Max(0f, common + tilt), leftPoint);
            plank.AddForceAtPosition(Vector3.up * Mathf.Max(0f, common - tilt), rightPoint);
            deepest = Mathf.Min(deepest, plank.position.y - rest[i].y);
        }
    }

    private void Collapse()
    {
        if (bridgeEnteredAt < 0f && Near && s > bridgeStart + 1f && s < bridgeEnd && above > -3f) bridgeEnteredAt = Time.fixedTime;
        if (slabEnteredAt < 0f && Near && s > slabStart + 1f && s < slabEnd && above > -3f) slabEnteredAt = Time.fixedTime;

        if (bridgeEnteredAt >= 0f)
        {
            float front = (Time.fixedTime - bridgeEnteredAt - collapseDelay) * collapseSpeed;
            if (s < bridgeEnd && front > 0f) closest = Mathf.Min(closest, s - bridgeStart - front);
            while (brokenPlanks < planks.Count && (brokenPlanks + 1) * plankLength <= front) BreakPlank(brokenPlanks++);
        }
        if (slabEnteredAt >= 0f)
        {
            float front = (Time.fixedTime - slabEnteredAt - collapseDelay) * collapseSpeed;
            if (s < slabEnd && front > 0f) closest = Mathf.Min(closest, s - slabStart - front);
            while (fallenSlabs < slabs.Count && (fallenSlabs + 1) * slabLength <= front) DropSlab(fallenSlabs++);
        }
    }

    // i번 판자를 이웃에서 떼어 낸다. 마지막 판자는 건너편 기둥에서도 뗀다.
    private void BreakPlank(int i)
    {
        if (hinges[i] != null) Destroy(hinges[i]);
        if (i + 1 < hinges.Count && hinges[i + 1] != null) Destroy(hinges[i + 1]);
        if (i == planks.Count - 1 && endHinge != null) Destroy(endHinge);
        planks[i].AddTorque((right * Random.Range(-1f, 1f) + forward * Random.Range(-1f, 1f)) * 60f, ForceMode.Impulse);
    }

    private void DropSlab(int i)
    {
        slabs[i].isKinematic = false;
        slabs[i].angularVelocity = right * Random.Range(-0.5f, 0.3f) + forward * Random.Range(-0.5f, 0.5f);
        slabs[i].linearVelocity = Vector3.down * 0.5f;

        // 추가 생성(21일차): 무너지는 소리 — 판이 빠지는 순간 그 자리에서 콘크리트가 쩍 부러지는 소리.
        //   판은 서로 안 부딪히고 길 아래 허공으로 떨어져서, 바닥에 닿는 소리만으로는 카메라 근처에서 거의 들리지 않는다.
        //   판이 collapseSpeed로 차례로 빠지므로(4 m 판 · 16 m/s → 0.25초 간격) 소리가 바이크 뒤에서 쫓아오는 박자가 된다.
        // 수정(21일차): 큰 바위 소리(RockHeavy)를 다시 쓰던 것을 판 전용 소리(Slab, 들리는 거리 40 m)로 — 산사태 바위 소리와 섞여 안 들렸다(사용자).
        //   2초짜리 소리라 판마다 틀면 8개가 겹쳐 음 자리를 다 먹고 찢어지므로 SlabSoundGap마다 한 번만 낸다.
        if (Time.time >= nextSlabSound)
        {
            TractionImpactAudio.Play(TractionImpactAudio.Kind.Slab, slabs[i].position, 1f, Random.Range(0.92f, 1.05f));
            nextSlabSound = Time.time + SlabSoundGap;
        }
    }

    // 추가 생성(21일차): 판 무너지는 소리 사이 최소 간격(초) — 판 12장 중 6번쯤 난다.
    private const float SlabSoundGap = 0.45f;
    private float nextSlabSound;

    private void DrawRopes()
    {
        if (ropes == null || ropes[0] == null) return;
        int count = planks.Count - brokenPlanks;
        for (int k = 0; k < 2; k++)
        {
            float edge = (k == 0 ? -1f : 1f) * plankWidth * 0.5f;
            ropes[k].positionCount = Mathf.Max(0, count + 1);
            for (int i = 0; i < count; i++)
            {
                Transform plank = planks[brokenPlanks + i].transform;
                ropes[k].SetPosition(i, plank.position + plank.rotation * new Vector3(edge, 1f, 0f));
            }
            if (count >= 0) ropes[k].SetPosition(count, At(bridgeEnd, edge, 1.1f));
        }
    }

    // ---------- 자동 시험

    private IEnumerator AutoRuns()
    {
        TractionCrashSequence crash = director.GetComponent<TractionCrashSequence>();
        if (crash != null) crash.enabled = false;
        bike.AutopilotActive = true;

        // 0 = 자동 조종, 1 = 아무 키도 안 누름, 2 = 좌우 키를 0.15초씩 톡톡(중심에서 벗어나면 반대로), 3 = 왼쪽으로 치우쳐 들어감,
        // 4 = 왼쪽 키를 계속 누름, 5 = 왼쪽·오른쪽 키를 0.4초씩 번갈아 누름.
        float[] speeds = { 35f, 45f, 55f, 65f, 75f, 85f, 95f, 105f, 60f, 80f, 100f, 60f, 80f, 100f, 60f, 80f, 100f, 60f, 80f, 100f, 60f, 80f, 100f };
        int[] styles = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5 };
        string[] names = { "", " 손 놓음", " 톡톡", " 치우침", " 왼쪽 계속", " 번갈아" };
        int passed = 0;
        for (int run = 0; run < speeds.Length; run++)
        {
            Rebuild();
            float target = speeds[run] / 3.6f;
            Place(target, styles[run] == 3 ? -0.9f : 0f);
            yield return new WaitForFixedUpdate();
            float began = Time.time, maxPitch = 0f, maxLean = 0f, air = 0f, maxSide = 0f, maxLoad = 0f;
            string result = "시간 초과";
            while (Time.time - began < 30f)
            {
                yield return new WaitForFixedUpdate();
                Drive(styles[run], target, styles[run] == 3 ? -0.9f : 0f);
                maxPitch = Mathf.Max(maxPitch, Mathf.Abs(Mathf.Asin(Mathf.Clamp(bike.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg));
                maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));
                maxSide = Mathf.Max(maxSide, Mathf.Abs(side));
                Trace(run + 1);
                if (bike.RearWheel.GetGroundHit(out WheelHit rear)) maxLoad = Mathf.Max(maxLoad, rear.force);
                if (!bike.IsGrounded) air += Time.fixedDeltaTime;
                if (above < -3f) { result = $"추락 @ {s:0} m"; break; }
                if (balance.HasGivenUp) { result = $"넘어짐 @ {s:0} m"; break; }
                if (s > total - 25f) { result = "통과"; break; }
            }
            if (result == "통과") passed++;
            Report($"[{run + 1}] {speeds[run]:0} km/h{names[styles[run]]} → {result} — {Time.time - began:0.0}초, 다리 최대 처짐 {deepest:0.00} m, 붕괴와 거리 최소 {closest:0.0} m, " +
                   $"끊긴 판자 {brokenPlanks}/{plankCount}, 떨어진 판 {fallenSlabs}/{slabCount}, 피치 {maxPitch:0}°, 린 {maxLean:0}°, 옆으로 {maxSide:0.0} m, 체공 {air:0.00}초, 뒷바퀴 하중 최대 {maxLoad / 1000f:0.0} kN");
        }
        Report($"끝: {passed}/{speeds.Length} 통과");
        bike.AutopilotActive = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    private StreamWriter trace;

    private void Trace(int run)
    {
#if UNITY_EDITOR
        if (trace == null)
        {
            string folder = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(folder);
            trace = new StreamWriter(Path.Combine(folder, "BridgeTrace.csv"), false, new System.Text.UTF8Encoding(true));
            trace.WriteLine("run,t,s,side,above,kmh,lean,target,bank,steer,pitch,yaw,f_load,r_load,side_rate,heading");
        }
        if (s < bridgeStart - 2f) return;
        bool f = bike.FrontWheel.GetGroundHit(out WheelHit front), r = bike.RearWheel.GetGroundHit(out WheelHit rear);
        Vector3 nose = bike.transform.forward;
        trace.WriteLine(System.FormattableString.Invariant(
            $"{run},{Time.time:0.00},{s:0.0},{side:0.00},{above:0.00},{bike.ForwardSpeed * 3.6f:0.0},{balance.LeanAngle:0.0},{balance.TargetLeanAngle:0.0},{balance.BankAngle:0.0},{bike.CurrentSteerAngle:0.00},{Mathf.Asin(Mathf.Clamp(nose.y, -1f, 1f)) * Mathf.Rad2Deg:0.0},{body.angularVelocity.y:0.00},{(f ? front.force : -1f):0},{(r ? rear.force : -1f):0},{Vector3.Dot(body.linearVelocity, right):0.00},{Mathf.Atan2(Vector3.Dot(nose, right), Vector3.Dot(nose, forward)) * Mathf.Rad2Deg:0.0}"));
        trace.Flush();
#endif
    }

    private float tapUntil, tapDirection;

    private void Drive(int driveStyle, float targetSpeed, float offset)
    {
        float sideRate = Vector3.Dot(body.linearVelocity, right);
        bike.AutopilotThrottle = Mathf.Clamp01((targetSpeed - bike.ForwardSpeed) * 0.5f);
        bike.AutopilotBrake = 0f;
        if (driveStyle == 1) { bike.AutopilotSteer = 0f; return; }
        // 4·5는 다리와 무너지는 길 위에서만 누른다(그 밖에서는 가운데로).
        bool pieces = s > bridgeStart - 4f && s < slabEnd;
        if (driveStyle == 4 && pieces) { bike.AutopilotSteer = -1f; return; }
        if (driveStyle == 5 && pieces) { bike.AutopilotSteer = Mathf.Repeat(Time.time, 0.8f) < 0.4f ? -1f : 1f; return; }
        if (driveStyle == 2)
        {
            // 사람처럼: 벗어났다고 느끼면 반대 키를 짧게 누르고 잠깐 본다.
            if (Time.time > tapUntil + 0.2f && Mathf.Abs(side + sideRate * 0.5f) > 0.15f)
            {
                tapDirection = -Mathf.Sign(side + sideRate * 0.5f);
                tapUntil = Time.time + 0.15f;
            }
            bike.AutopilotSteer = Time.time < tapUntil ? tapDirection : 0f;
            return;
        }
        bike.AutopilotSteer = FollowSteer(offset);
    }

    // 가운데에서 offset만큼 떨어진 직선을 따라가는 조향(−1~1).
    private float FollowSteer(float offset)
    {
        float speed = Mathf.Max(2f, bike.ForwardSpeed);
        float wanted = Mathf.Clamp(-1.2f * (side - offset) - 2f * Vector3.Dot(body.linearVelocity, right), -5f, 5f);
        float steer = Mathf.Atan(wanted * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg;
        return Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimitFor(steer)), -1f, 1f);
    }

    // 다리 조금 앞에서부터 무너지는 길이 끝날 때까지만 조향 보조를 섞는다.
    private bool assisting;

    private void ApplyAssist()
    {
        if (embedded && !Near)
        {
            if (assisting) bike.AssistWeight = 0f;
            assisting = false;
            return;
        }
        assisting = true;
        float fade = above > -1f ? Mathf.Clamp01((s - (bridgeStart - 14f)) / 8f) * Mathf.Clamp01((slabEnd + 6f - s) / 8f) : 0f;
        bike.AssistSteer = FollowSteer(bike.SteerInput * keyOffset);
        bike.AssistWeight = steerAssist * fade;
    }

    private static void Report(string line)
    {
        // 수정(20일차): 호출 기록(스택) 없이 남긴다 — 다운힐에 끼워 탈 때 물체 더미를 지나며 남기는 이 줄이 화면을 끊었다
        // (12-03 렉 미터: 그 판 첫 로그에서 스크립트 FixedUpdate 43~49 ms, 그 뒤로도 한 줄에 4~6 ms. 다운힐 Report와 같은 방식).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[Bridge] " + line);
#if UNITY_EDITOR
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "BridgeTest.txt"), $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n");
#endif
    }

    private void OnGUI()
    {
        if (body == null || root == null) return;
        if (embedded && !Near) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleCenter, richText = true };
        Rect area = new Rect(0f, Screen.height * 0.12f, Screen.width, 40f);
        if (above < -4f) { GUI.Label(area, "<color=#ff6666>추락</color>", style); return; }

        float speed = body.linearVelocity.magnitude * 3.6f;
        bool onBridge = s > bridgeStart && s < bridgeEnd, onSlabs = s > slabStart && s < slabEnd;
        if (onBridge || onSlabs)
        {
            float entered = onBridge ? bridgeEnteredAt : slabEnteredAt;
            float start = onBridge ? bridgeStart : slabStart;
            float gap = entered < 0f ? 99f : s - start - Mathf.Max(0f, (Time.fixedTime - entered - collapseDelay) * collapseSpeed);
            string color = gap < 6f ? "#ff6666" : "#88ff88";
            GUI.Label(area, $"붕괴까지 <color={color}>{Mathf.Max(0f, gap):0} m</color>   지금 {speed:0} km/h", style);
            return;
        }
        string where = s < bridgeStart ? $"출렁다리까지 {bridgeStart - s:0} m" : s < slabStart ? $"무너지는 길까지 {slabStart - s:0} m" : "건넜다";
        GUI.Label(area, $"{where}   지금 {speed:0} km/h", style);
    }
}
