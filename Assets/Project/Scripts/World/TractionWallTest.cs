using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(19일차): 뱅크·벽 타기 시험장(그릇 모양).
//
// 평평한 바닥에서 시작해 반경 filletRadius로 휘어 올라가 수직 벽이 되는 회전면이다. 바닥을 원으로 돌며 속도를 올리면 25° 뱅크, 60°
// 경사, 수직 벽을 한곳에서 차례로 시험할 수 있다.
//
// TractionSurfaceZone과 같은 방식이다: Tools > Traction > Try Wall을 누르면 Play에 들어가며 트랙 안쪽 빈 땅에 생기고, Play를 끄면
// 사라진다. 씬과 지형은 바꾸지 않는다. 면에 TractionRoadSurface를 붙이지 않는다 — 붙이면 트랙 중심선에서의 거리로 재질을 판정해
// 자갈·풀 그립이 걸린다(없으면 사람이 만든 단단한 면 = 아스팔트).
//
// 자동 시연(Auto)은 25° → 60° → 수직 순으로 올라가 자세를 재고, 마지막에 스로틀을 놓아 "몇 km/h에서 벽이 못 버티는지"를
// 예측(v = √(r·g/μ))과 비교해 Logs/WallTest.txt에 남긴다.
public class TractionWallTest : MonoBehaviour
{
    public enum Mode { Manual = 1, Auto = 2 }

    [Header("그릇 모양(m)")]
    [SerializeField] private Vector2 centerXZ = new Vector2(40f, 60f);
    [SerializeField] private float floorRadius = 14f;
    [SerializeField] private float filletRadius = 10f;
    [SerializeField] private float wallHeight = 8f;
    [Tooltip("둘레를 나누는 개수. 적으면 면이 꺾인 곳마다 바퀴가 튄다.")]
    [SerializeField] private int segments = 240;

    [Header("연습")]
    [SerializeField] private Key placeKey = Key.F7; // F8은 렉 미터 숨기기 키와 겹친다

    // 자동 시연 한 단계: 올라갈 경사(도, 90 = 수직 벽), 목표 속도(m/s), 유지 시간(초).
    private struct Stage
    {
        public float Slope;
        public float Speed;
        public float Seconds;
    }

    // 속도는 옆힘이 0이 되는 속도 √(r·g·tan θ) 근처에서 시작해, 수직 벽은 최소 속도의 1.5배쯤.
    private static readonly Stage[] Stages =
    {
        new Stage { Slope = 25f, Speed = 9.5f, Seconds = 10f },
        new Stage { Slope = 60f, Speed = 19f, Seconds = 12f },
        new Stage { Slope = 90f, Speed = 24f, Seconds = 12f },
    };

    private Mode mode = Mode.Manual;
    private Vector3 center;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private GUIStyle style;
    private bool placeRequested;

    // 이번 물리 스텝의 위치: 축에서의 거리, 면을 따라 잰 거리, 그 지점의 경사(라디안).
    private float radius, along, slope, alongRate;

    // 자동 시연 상태.
    private int stage;
    private float stageTime;
    private float settleTime;
    private float climbIntegral;
    private bool coasting;
    private float coastTime;
    private float slideTime;
    private float holdSpeed;
    private bool finished;
    private float lastTimeInAir;
    private int falls;
    private bool wasDown;
    private StreamWriter trace;
    private int traceSkip;

    // 한 단계의 뒤쪽 절반에서 모으는 평균.
    private int samples;
    private float sumSlope, sumSpeed, sumLean, sumSurfaceLean, sumLoad, sumBank, minSlope, maxSlope, airTime;

#if UNITY_EDITOR
    private const string SessionKey = "Traction.WallTest";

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
        TractionWallTest test = new GameObject("TractionWallTest (auto)").AddComponent<TractionWallTest>();
        test.mode = (Mode)value;
    }
#endif

    private System.Collections.IEnumerator Start()
    {
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (director == null || bike == null)
        {
            Debug.LogWarning("[WallTest] 레이스 디렉터나 바이크를 찾지 못했다. 끈다.");
            enabled = false;
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();

        center = new Vector3(centerXZ.x, HighestGround(floorRadius + filletRadius + 4f) + 0.3f, centerXZ.y);
        BuildBowl();

        // 레이스 디렉터가 스타트 라인 배치와 자동 탑승을 끝낼 때까지 기다린다(완주 테스트와 같은 시간).
        yield return new WaitForSeconds(1.5f);
        director.Respawned += OnRespawned;
        Place();
        Debug.Log($"[WallTest] 그릇 중심 ({center.x:0}, {center.z:0}), 벽 반경 {WallRadius:0} m — 수직 벽 예측 최소 속도 " +
                  $"{MinSpeed(Mathf.PI * 0.5f, WallRadius) * 3.6f:0} km/h. {placeKey} = 바닥에 다시 세우기");
        if (mode == Mode.Auto) bike.AutopilotActive = true;
    }

    private void OnDestroy()
    {
        if (director != null) director.Respawned -= OnRespawned;
        if (mode == Mode.Auto && bike != null) bike.AutopilotActive = false;
        trace?.Dispose();
    }

    private float WallRadius => floorRadius + filletRadius;
    private float ArcLength => filletRadius * Mathf.PI * 0.5f;
    // 타이어가 실제로 버티는 옆 마찰계수: 마찰 곡선의 최대값 × stiffness(노면 그립 배율이 이미 곱해져 있다). 노면 그립 배율(1.0)을
    // 그대로 쓰면 안 된다 — 이 바이크의 stiffness는 2라서 첫 측정이 예측(55 km/h)보다 훨씬 느린 속도까지 벽에 붙어 있었다.
    private float Grip => bike.RearWheel.sidewaysFriction.extremumValue * bike.RearWheel.sidewaysFriction.stiffness;

    // 면을 따라 잰 거리 s에서의 (축에서의 거리, 높이).
    private Vector2 ProfileAt(float s)
    {
        if (s <= floorRadius) return new Vector2(Mathf.Max(0f, s), 0f);
        float arc = s - floorRadius;
        if (arc <= ArcLength)
        {
            float angle = arc / filletRadius;
            return new Vector2(floorRadius + filletRadius * Mathf.Sin(angle), filletRadius * (1f - Mathf.Cos(angle)));
        }
        return new Vector2(WallRadius, filletRadius + arc - ArcLength);
    }

    // 경사(도)에 해당하는 s. 90이면 수직 벽이 시작되고 1 m 위.
    private float AlongFor(float slopeDegrees)
    {
        if (slopeDegrees >= 90f) return floorRadius + ArcLength + 1f;
        return floorRadius + filletRadius * slopeDegrees * Mathf.Deg2Rad;
    }

    // 경사 θ, 반경 r에서 미끄러져 내려오지 않는 최소 속도: v² = r·g·(sinθ − μcosθ)/(cosθ + μsinθ). 수직이면 r·g/μ.
    private float MinSpeed(float theta, float r)
    {
        float up = Mathf.Sin(theta) - Grip * Mathf.Cos(theta);
        float down = Mathf.Cos(theta) + Grip * Mathf.Sin(theta);
        return up <= 0f ? 0f : Mathf.Sqrt(r * Physics.gravity.magnitude * up / down);
    }

    private void OnRespawned() => placeRequested = true;

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard[placeKey].wasPressedThisFrame) placeRequested = true;
    }

    private void FixedUpdate()
    {
        if (body == null || director == null) return;
        if (placeRequested)
        {
            placeRequested = false;
            Place();
            return;
        }

        LocateOnBowl();
        if (mode == Mode.Auto && !finished) Trace();
        if (mode == Mode.Auto && !finished && bike.AutopilotActive) Drive();
    }

    // 바닥 바깥쪽에 반시계 방향(중심이 왼쪽)으로 세운다.
    private void Place()
    {
        Vector3 position = center + new Vector3(floorRadius * 0.7f, 1f, 0f);
        Quaternion rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        bike.transform.SetPositionAndRotation(position, rotation);
        settleTime = climbIntegral = 0f;
    }

    private void LocateOnBowl()
    {
        Vector3 contact = Vector3.zero;
        int count = 0;
        if (bike.FrontWheel.GetGroundHit(out WheelHit front)) { contact += front.point; count++; }
        if (bike.RearWheel.GetGroundHit(out WheelHit rear)) { contact += rear.point; count++; }
        Vector3 local = (count > 0 ? contact / count : body.position) - center;

        Vector3 outward = new Vector3(local.x, 0f, local.z);
        radius = outward.magnitude;
        outward = radius > 0.01f ? outward / radius : Vector3.right;

        if (local.y >= filletRadius && radius > floorRadius)
        {
            slope = Mathf.PI * 0.5f;
            along = floorRadius + ArcLength + local.y - filletRadius;
        }
        else if (radius > floorRadius)
        {
            slope = Mathf.Clamp(Mathf.Atan2(radius - floorRadius, filletRadius - local.y), 0f, Mathf.PI * 0.5f);
            along = floorRadius + filletRadius * slope;
        }
        else
        {
            slope = 0f;
            along = radius;
        }
        alongRate = Vector3.Dot(body.linearVelocity, outward * Mathf.Cos(slope) + Vector3.up * Mathf.Sin(slope));
        if (count == 0) lastTimeInAir = Time.fixedTime;
    }

    // 자동 시연. 면을 따라 잰 위치 오차를 옆 가속도로 바꿔(PD) 조향하고, 속도는 스로틀로만 맞춘다.
    private void Drive()
    {
        float dt = Time.fixedDeltaTime;
        settleTime += dt;
        float speed = Mathf.Max(0f, bike.ForwardSpeed);

        if (balance.HasGivenUp)
        {
            if (!wasDown) { falls++; Report($"넘어짐 — {StageName()}, {speed * 3.6f:0} km/h, 경사 {slope * Mathf.Rad2Deg:0}°"); }
            wasDown = true;
            if (coasting) { Finish("활주 중 넘어짐"); return; }
            if (falls > 5) { Finish("넘어짐 5회 초과"); return; }
            placeRequested = true;
            ResetStage();
            return;
        }
        wasDown = false;

        Stage goal = Stages[Mathf.Min(stage, Stages.Length - 1)];
        // 속도가 붙기 전에 올라가면 미끄러져 내려오므로, 목표 경사의 최소 속도 여유가 생긴 만큼만 올라간다.
        float allowed = goal.Slope;
        // 속도를 줄이는 마지막 단계에서는 스스로 내려오지 않는다 — 내려오면 타이어 한계가 아니라 이 규칙을 재는 셈이 된다.
        while (!coasting && allowed > 5f && speed < MinSpeed(Mathf.Min(allowed, 89.9f) * Mathf.Deg2Rad, WallRadius) * 1.15f) allowed -= 5f;
        float target = Mathf.Min(AlongFor(allowed), AlongFor(goal.Slope));
        // 위치 오차를 바로 가속도로 바꾸지 않고 "올라가는 속도"(최대 1.2 m/s)로 바꿔 따라간다. 첫 시험에서는 초속 5 m로 올라가 벽
        // 꼭대기(4 m)를 넘어 날아갔다 — 자세 제어는 맞았는데 조종이 너무 급했다.
        float climb = Mathf.Clamp(0.6f * (target - along), -1.2f, 1.2f);
        // 적분 항: 휘어 올라가는 면에서는 조향각이 만드는 선회가 기하 공식보다 25%쯤 커서, 비례 항만으로는 중간에 멈춰 섰다(두 번째 시험).
        climbIntegral = Mathf.Clamp(climbIntegral + (climb - alongRate) * 1.5f * dt, -6f, 6f);
        float outward = Mathf.Clamp(2f * (climb - alongRate) + climbIntegral, -7f, 7f);

        float circle = radius > 1f ? speed * speed * Mathf.Cos(slope) / radius : 0f;
        float sideAcceleration = circle - outward;
        float steer = speed > 2f ? -Mathf.Atan(sideAcceleration * bike.Wheelbase / (speed * speed)) * Mathf.Rad2Deg : 0f;
        bike.AutopilotSteer = Mathf.Clamp(steer / Mathf.Max(0.2f, bike.SteerLimit), -1f, 1f);

        // 낮은 곳에서는 그 자리에서 돌 수 있는 속도까지만 낸다.
        float cap = slope < 0.15f ? Mathf.Sqrt(Mathf.Max(4f, radius) * Physics.gravity.magnitude * 0.6f) : goal.Speed;
        // 마지막 단계는 스로틀을 확 놓지 않고 1초에 0.8 m/s씩 줄인다. 확 놓으면 조종이 못 따라와 타이어 한계보다 한참 빠른 속도에서 밀린다.
        float wanted = coasting ? Mathf.Max(0f, goal.Speed - 0.8f * coastTime) : Mathf.Min(goal.Speed, slope < 0.15f ? cap : goal.Speed);
        bike.AutopilotThrottle = Mathf.Clamp01((wanted - speed) * 0.6f);
        bike.AutopilotBrake = 0f;

        if (coasting) { WatchSlide(speed, dt); return; }

        bool arrived = Mathf.Abs(along - AlongFor(goal.Slope)) < 1.5f;
        if (arrived) stageTime += dt;
        if (arrived && stageTime > goal.Seconds * 0.5f) Sample(speed, dt);
        if (stageTime >= goal.Seconds)
        {
            ReportStage(goal);
            ResetStage();
            stage++;
            if (stage >= Stages.Length) { coasting = true; coastTime = 0f; slideTime = 0f; }
        }
        else if (settleTime > 45f)
        {
            Report($"{StageName()}: 45초 안에 도달·유지 못 함 — 지금 경사 {slope * Mathf.Rad2Deg:0}°, {speed * 3.6f:0} km/h, " +
                   $"면 위치 {along:0.0}(목표 {AlongFor(goal.Slope):0.0}), 유지 {stageTime:0.0}초");
            Finish("도달 실패");
        }
    }

    // 속도를 천천히 줄이며 벽이 못 버티는 속도를 잰다. 내려오는 속도가 2 m/s를 0.2초 넘게 넘으면 조종으로 되돌리지 못하고 미끄러지는 것으로 본다.
    private void WatchSlide(float speed, float dt)
    {
        coastTime += dt;
        if (slope * Mathf.Rad2Deg > 85f && along > AlongFor(90f) - 0.3f) holdSpeed = speed; // 목표 높이에서 30 cm 안에 머문 최저 속도
        slideTime = alongRate < -2f ? slideTime + dt : 0f;
        if (slideTime > 0.2f || speed < 1f || coastTime > 60f || slope * Mathf.Rad2Deg < 60f)
        {
            float predicted = MinSpeed(Mathf.PI * 0.5f, WallRadius);
            bike.RearWheel.GetGroundHit(out WheelHit rear);
            Report($"속도 줄이기: 수직 벽에서 버틴 최저 속도 {holdSpeed * 3.6f:0} km/h, {speed * 3.6f:0} km/h에서 미끄러져 내려옴" +
                   $"(경사 {slope * Mathf.Rad2Deg:0}°, 내려오는 속도 {-alongRate:0.0} m/s, 뒷바퀴 옆 미끄럼 {rear.sidewaysSlip:0.00}) — " +
                   $"예측 최소 {predicted * 3.6f:0} km/h(μ {Grip:0.00})");
            Finish("끝까지 완료");
        }
    }

    private string StageName() => coasting ? "활주" : $"{Stages[Mathf.Min(stage, Stages.Length - 1)].Slope:0}° 단계";

    private void ResetStage()
    {
        stageTime = settleTime = 0f;
        samples = 0;
        sumSlope = sumSpeed = sumLean = sumSurfaceLean = sumLoad = sumBank = airTime = 0f;
        minSlope = float.PositiveInfinity;
        maxSlope = float.NegativeInfinity;
    }

    private void Sample(float speed, float dt)
    {
        if (samples == 0) { minSlope = float.PositiveInfinity; maxSlope = float.NegativeInfinity; airTime = 0f; }
        samples++;
        sumSlope += slope;
        sumSpeed += speed;
        sumLean += balance.LeanAngle;
        sumSurfaceLean += balance.SurfaceLean;
        sumBank += balance.BankAngle;
        sumLoad += balance.NormalAcceleration;
        minSlope = Mathf.Min(minSlope, along);
        maxSlope = Mathf.Max(maxSlope, along);
        if (!bike.IsGrounded) airTime += dt;
    }

    private void ReportStage(Stage goal)
    {
        if (samples == 0) { Report($"{StageName()}: 표본 없음"); return; }
        float n = samples, v = sumSpeed / n, g = Physics.gravity.magnitude;
        float r = ProfileAt(AlongFor(goal.Slope)).x;
        Report($"{StageName()} 유지 {goal.Seconds:0}초 — 실제 경사 {sumSlope / n * Mathf.Rad2Deg:0.0}°, {v * 3.6f:0} km/h, " +
               $"린 {sumLean / n:0.0}°(예측 atan(v²/rg) {Mathf.Atan(v * v / (r * g)) * Mathf.Rad2Deg:0.0}°), 노면 기준 린 {sumSurfaceLean / n:0.0}°, " +
               $"뱅크각 {sumBank / n:0.0}°, 겉보기 하중 {sumLoad / n / g:0.00} g, 면 위치 흔들림 {maxSlope - minSlope:0.0} m, 체공 {airTime:0.00}초, 넘어짐 {falls}회");
    }

    private void Finish(string reason)
    {
        finished = true;
        bike.AutopilotThrottle = 0f;
        bike.AutopilotSteer = 0f;
        bike.AutopilotBrake = 1f;
        Report($"끝: {reason}, 넘어짐 {falls}회");
#if UNITY_EDITOR
        // 화면 없이 돌린 시험이면 유니티를 끈다.
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
    }

    // 자동 시연 상세 기록(0.06초 간격). 넘어진 순간을 되짚어 볼 때 쓴다.
    private void Trace()
    {
#if UNITY_EDITOR
        if (trace == null)
        {
            string folder = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(folder);
            trace = new StreamWriter(Path.Combine(folder, "WallTrace.csv"), false, new System.Text.UTF8Encoding(true));
            trace.WriteLine("t,stage,along,slope,kmh,along_rate,lean,target,bank,surface_lean,g_load,side_g,weight,steer_in,steer_deg,limit," +
                            "yaw,yaw_target,f_load,r_load,f_side,r_side,vx,vy,vz,wx,wy,wz,given_up");
        }
        if (traceSkip++ % 3 != 0) return;
        bool f = bike.FrontWheel.GetGroundHit(out WheelHit front), r = bike.RearWheel.GetGroundHit(out WheelHit rear);
        Vector3 v = body.linearVelocity, w = bike.transform.InverseTransformDirection(body.angularVelocity);
        TractionBikeCornering cornering = bike.GetComponent<TractionBikeCornering>();
        trace.WriteLine(System.FormattableString.Invariant(
            $"{Time.time:0.00},{stage},{along:0.00},{slope * Mathf.Rad2Deg:0.0},{bike.ForwardSpeed * 3.6f:0.0},{alongRate:0.00},{balance.LeanAngle:0.0},{balance.TargetLeanAngle:0.0},{balance.BankAngle:0.0},{balance.SurfaceLean:0.0},{balance.NormalAcceleration / 9.81f:0.00},{balance.SideGravity:0.0},{balance.SurfaceWeight:0.00},{bike.AutopilotSteer:0.00},{bike.CurrentSteerAngle:0.00},{bike.SteerLimit:0.00},{cornering.ActualYawRate:0.00},{cornering.TargetYawRate:0.00},{(f ? front.force : -1f):0},{(r ? rear.force : -1f):0},{(f ? front.sidewaysSlip : 0f):0.00},{(r ? rear.sidewaysSlip : 0f):0.00},{v.x:0.0},{v.y:0.0},{v.z:0.0},{w.x:0.00},{w.y:0.00},{w.z:0.00},{(balance.HasGivenUp ? 1 : 0)}"));
        trace.Flush();
#endif
    }

    private static void Report(string line)
    {
        // 수정(20일차): 호출 기록(스택) 없이 남긴다 — 다운힐에 끼워 탈 때 물체 더미를 지나며 남기는 이 줄이 화면을 끊었다
        // (12-03 렉 미터: 그 판 첫 로그에서 스크립트 FixedUpdate 43~49 ms, 그 뒤로도 한 줄에 4~6 ms. 다운힐 Report와 같은 방식).
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[WallTest] " + line);
#if UNITY_EDITOR
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "WallTest.txt"), $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n");
#endif
    }

    // 경사·속도·최소 속도·하중을 보여 준다.
    private void OnGUI()
    {
        if (body == null || balance == null || radius > WallRadius + 6f) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleCenter, richText = true };

        float speed = body.linearVelocity.magnitude;
        float minimum = MinSpeed(Mathf.Min(slope, 1.569f), Mathf.Max(1f, radius));
        string color = speed < minimum ? "#ff6666" : "#88ff88";
        GUI.Label(new Rect(0f, Screen.height * 0.12f, Screen.width, 40f),
                  $"경사 {slope * Mathf.Rad2Deg:0}°   이 경사 최소 속도 {minimum * 3.6f:0} km/h   지금 <color={color}>{speed * 3.6f:0} km/h</color>" +
                  $"   하중 {balance.NormalAcceleration / Physics.gravity.magnitude:0.0} g   노면 기준 린 {balance.SurfaceLean:0}°", style);
    }

    private float HighestGround(float range)
    {
        float best = float.NegativeInfinity;
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null) return 0f;
        for (float x = -range; x <= range; x += 2f)
        {
            for (float z = -range; z <= range; z += 2f)
            {
                Vector3 point = new Vector3(centerXZ.x + x, 0f, centerXZ.y + z);
                best = Mathf.Max(best, terrain.SampleHeight(point) + terrain.transform.position.y);
            }
        }
        return best;
    }

    // 회전면 메시. 경사 구간별로 색을 나눠(바닥·~30°·~70°·그 위) 지금 얼마나 기운 곳인지 보이게 한다.
    private void BuildBowl()
    {
        List<float> rings = new List<float>();
        for (int i = 0; i <= 8; i++) rings.Add(floorRadius * i / 8f);
        for (int i = 1; i <= 30; i++) rings.Add(floorRadius + ArcLength * i / 30f);
        int wallRings = Mathf.Max(1, Mathf.CeilToInt(wallHeight));
        for (int i = 1; i <= wallRings; i++) rings.Add(floorRadius + ArcLength + wallHeight * i / wallRings);

        List<Vector3> vertices = new List<Vector3>(rings.Count * segments);
        foreach (float s in rings)
        {
            Vector2 p = ProfileAt(s);
            for (int k = 0; k < segments; k++)
            {
                float a = 2f * Mathf.PI * k / segments;
                vertices.Add(new Vector3(p.x * Mathf.Cos(a), p.y, p.x * Mathf.Sin(a)));
            }
        }

        List<int>[] parts = { new List<int>(), new List<int>(), new List<int>(), new List<int>() };
        for (int ring = 1; ring < rings.Count; ring++)
        {
            float middle = (rings[ring - 1] + rings[ring]) * 0.5f;
            float degrees = middle <= floorRadius ? 0f : Mathf.Min(90f, (middle - floorRadius) / filletRadius * Mathf.Rad2Deg);
            List<int> triangles = parts[degrees <= 0f ? 0 : degrees < 30f ? 1 : degrees < 70f ? 2 : 3];
            for (int k = 0; k < segments; k++)
            {
                int next = (k + 1) % segments;
                int innerA = (ring - 1) * segments + k, innerB = (ring - 1) * segments + next;
                int outerA = ring * segments + k, outerB = ring * segments + next;
                // 안쪽(위)에서 보이는 방향. 중심의 첫 고리는 한 점이라 삼각형 하나만 쓴다.
                if (ring > 1) { triangles.Add(innerA); triangles.Add(innerB); triangles.Add(outerB); }
                triangles.Add(innerA); triangles.Add(outerB); triangles.Add(outerA);
            }
        }

        Mesh mesh = new Mesh { name = "WallTestBowl" };
        mesh.SetVertices(vertices);
        mesh.subMeshCount = parts.Length;
        for (int i = 0; i < parts.Length; i++) mesh.SetTriangles(parts[i], i);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        transform.position = center;
        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null) gameObject.layer = terrain.gameObject.layer;
        gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
        MeshRenderer meshRenderer = gameObject.AddComponent<MeshRenderer>();
        Color[] colors =
        {
            new Color(0.32f, 0.33f, 0.36f), new Color(0.30f, 0.45f, 0.62f), new Color(0.72f, 0.58f, 0.28f), new Color(0.68f, 0.32f, 0.28f),
        };
        Material[] materials = new Material[colors.Length];
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        for (int i = 0; i < colors.Length; i++)
        {
            materials[i] = new Material(shader) { name = "WallTestBowl" };
            materials[i].SetColor("_BaseColor", colors[i]);
            materials[i].SetFloat("_Smoothness", 0.1f);
        }
        meshRenderer.sharedMaterials = materials;
    }
}
