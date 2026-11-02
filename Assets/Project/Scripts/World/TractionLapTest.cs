using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

// 추가 생성: 자동 완주 테스트.
//
// 측정 프로브(TractionPhysicsProbe)가 피처 하나를 정해진 속도로 지나가며 물리값을 재는 도구라면, 이쪽은
// "이 트랙을 실제로 한 바퀴 돌 수 있나"를 본다. 트랙을 고칠 때마다(요철·언덕 재설계, 울타리 높이, 드리프트 린 상한)
// 사람이 직접 돌아보는 대신 같은 운전을 기계적으로 반복해서, 고치기 전과 후를 같은 조건으로 비교한다.
//
// 운전: 코너 반경 r에서 린 한계로 낼 수 있는 속도 v = √(g·r·tan 린)을 구하고, 그 앞에서 제동 거리를 거꾸로 이어
// 붙여 트랙 전체의 속도 계획을 미리 만든다. 조향은 프로브와 같은 pure pursuit(중심선 앞쪽 점을 향한다).
// 1랩은 보통 주행, driftFromLap부터는 좁은 코너마다 드리프트를 눌러 린 상한까지 눕힌다 — 사람이 드리프트로 깊게
// 눕혔다가 울타리에 튕겨 트랙 밖으로 나가던 상황을 재현하려는 것이다.
//
// 사고(넘어짐·울타리 넘음·멈춤)는 기록하고 리스폰해서 이어 달린다. 첫 사고에서 멈추면 그 뒤 구간은 확인할 수 없다.
//
// 실행: Tools → Traction → Run Lap Test. Play가 시작되면 스스로 붙고(씬에 넣어둘 필요 없음), 끝나면 결과를
// 콘솔과 Logs/LapTest.txt에 남기고 Play를 끈다.
//
// 추가 생성(12일차): 상세 기록. 요약 한 줄로는 "벽에 붙었다"까지만 알 수 있고, 왜 붙었는지(착지 자세, 어느 쪽 벽,
// 바퀴가 무엇을 밟았는지)는 알 수 없었다. 그래서 물리 스텝마다의 상태를 Logs/LapTrace_<시각>.csv에 남긴다.
// 남기는 때는 두 가지다 — (1) traceRanges 구간은 매 랩 항상(벽에 붙은 랩과 안 붙은 랩을 같은 자리에서 비교),
// (2) 벽 접근·사고가 시작되면 직전 preTriggerSeconds초를 거슬러 올라가 같이 남기고, 벽에 붙어 있는 동안 계속 남긴다.
// 요약은 실행할 때마다 Logs/LapTestHistory.txt에 쌓인다. LapTest.txt는 마지막 실행만 남아서, 11일차 첫 실행
// 결과는 에디터 로그에만 남아 있었다.
public class TractionLapTest : MonoBehaviour
{
    private const string SessionKey = "Traction.LapTest.Pending";

    // 수정(12일차): 2랩(보통 1 + 드리프트 1) → 6랩(보통 3 + 드리프트 3). 같은 조건으로 두 번 돌렸는데 랩타임이 4초 달랐고,
    // 드리프트 사고도 한 번은 나고 한 번은 안 났다. 한 번의 Play로 재현율까지 보려고 랩 수를 늘렸다.
    // 테스트 오브젝트는 실행할 때 코드로 붙이므로 Inspector가 아니라 이 기본값이 실제 설정이다.
    [Header("주행")]
    [Tooltip("돌 바퀴 수.")]
    [SerializeField] private int laps = 6;
    [Tooltip("몇 번째 바퀴부터 좁은 코너에서 드리프트를 누를지(1부터). laps보다 크면 드리프트를 안 쓴다.")]
    [SerializeField] private int driftFromLap = 4;
    [Tooltip("이 반경(m)보다 좁은 코너에서 드리프트를 누른다.")]
    [SerializeField] private float driftRadius = 150f;
    [Tooltip("평지 최고 속도(m/s). 바이크 컨트롤러의 maxSpeed와 같게 둔다.")]
    [SerializeField] private float topSpeed = 30f;
    [Tooltip("린 한계로 낼 수 있는 코너 속도에 곱하는 여유. 1이면 한계 그대로 들어간다.")]
    [SerializeField, Range(0.5f, 1f)] private float cornerMargin = 0.9f;
    [Tooltip("속도 계획에 쓰는 감속도(m/s²). 실제 제동력보다 낮게 잡아야 코너 진입이 늦지 않는다.")]
    [SerializeField] private float planDeceleration = 4f;
    [SerializeField] private float lookAhead = 15f;
    [SerializeField] private float steerGain = 0.05f;

    [Header("판정")]
    [Tooltip("속도가 1 m/s 아래로 이만큼(초) 머물면 멈춘 것으로 본다.")]
    [SerializeField] private float stuckSeconds = 6f;
    [Tooltip("한 바퀴 제한 시간(게임 시간, 초). 넘기면 테스트를 끝낸다.")]
    [SerializeField] private float lapTimeout = 600f;
    [Tooltip("테스트 동안의 Time.timeScale. 물리 스텝 크기는 그대로라 결과는 같고 빨리 끝난다.")]
    [SerializeField] private float timeScale = 3f;

    // 추가 생성: 상세 기록 설정.
    [Header("상세 기록")]
    // 수정(12일차): 테이블탑(2465~2525 m) 구간을 추가했다. 첫 상세 기록에서 4랩이 테이블탑 뒤 2540 m에서 벽에 붙었는데,
    // 기록이 시작된 2518 m에는 이미 125° 돌아가 있었다. 스핀 뒤라 느려서 직전 4초로는 이륙까지 거슬러 가지 못했다.
    [Tooltip("매 랩 이 중심선 거리 구간(x~y m)은 물리 스텝마다 기록한다. 기본값은 사고 구간 세 곳 — " +
             "테이블탑 이륙·착지(2540 m 벽 접근), 두 번째 크레스트와 그 뒤 직선(3310 m 벽 접근), " +
             "서쪽 코너에서 S자 첫 코너까지(3848·4020 m 벽 접근, 4036 m 넘어짐). " +
             "트랙을 다시 설계하면 거리가 바뀌니 같이 고칠 것.")]
    [SerializeField] private Vector2[] traceRanges =
    {
        new Vector2(2420f, 2620f), new Vector2(3150f, 3340f), new Vector2(3740f, 4060f)
    };
    [Tooltip("벽 접근·사고가 시작되면 그 직전 이만큼(초)을 거슬러 올라가 같이 남긴다. 4초면 100 km/h로 110 m라 크레스트 이륙부터 담긴다.")]
    [SerializeField] private float preTriggerSeconds = 4f;

    private TractionTrackPath track;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;

    // 중심선 샘플별 누적 거리·코너 반경·계획 속도. 레이스 디렉터와 같은 SampleCenterline()을 쓰므로 거리 좌표가 같다.
    private float[] cumulative;
    private float[] radius;
    private float[] planNormal;
    private float[] planDrift;
    private float total;

    // 울타리 위치(중심선에서 m). TractionTrackBarrier가 RunoffEdge + 0.5 m에 세운다.
    private float barrierLine;

    // 추가 생성: 상세 기록용. 중심선 점 목록(좌우 부호를 가르는 데 쓴다)과 샘플별 코너 방향(+1 좌 / −1 우).
    private List<Vector3> centerline;
    private float[] turnSign;
    private readonly StringBuilder trace = new StringBuilder();
    // 아직 파일에 쓰지 않은 최근 행들. 벽 접근·사고가 시작되면 이것부터 쏟아서 "직전에 무슨 일이 있었나"를 남긴다.
    // 매 스텝 전부 쓰면 6랩에 7만 줄 가까이 되어 정작 봐야 할 곳을 찾기 어려워서, 평소에는 이 큐에만 잠깐 들고 있는다.
    private readonly Queue<string> preTrigger = new Queue<string>();
    private int preTriggerCapacity;
    // 파일 이름에 넣는 실행 시각. 여러 번 돌려도 상세 기록이 서로 덮어쓰지 않게 한다.
    private string runStamp;

    private readonly StringBuilder report = new StringBuilder();
    private int incidentsTotal;
    private int lapsDone;

#if UNITY_EDITOR
    // 메뉴(TractionLapTestMenu)에서 부른다. SessionState는 Play 진입 때의 도메인 리로드에도 남아서 정적 변수 대신 쓴다.
    public static void RequestRun()
    {
        UnityEditor.SessionState.SetBool(SessionKey, true);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    // 씬 로드 직후(씬 오브젝트의 Start보다 먼저) 표시가 있으면 테스트를 붙인다.
    // 측정 프로브가 켜져 있으면 같은 바이크를 두고 다투므로 Start 전에 꺼 둔다.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootFromMenu()
    {
        if (!UnityEditor.SessionState.GetBool(SessionKey, false)) return;
        UnityEditor.SessionState.SetBool(SessionKey, false);

        foreach (TractionPhysicsProbe probe in FindObjectsByType<TractionPhysicsProbe>(FindObjectsSortMode.None))
        {
            probe.enabled = false;
        }
        new GameObject("TractionLapTest (auto)").AddComponent<TractionLapTest>();
    }
#endif

    private IEnumerator Start()
    {
        track = FindFirstObjectByType<TractionTrackPath>();
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (track == null || director == null || bike == null)
        {
            Line("트랙 / 레이스 디렉터 / 바이크 중 하나가 씬에 없다.");
            Finish();
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();
        barrierLine = track.RunoffEdge + 0.5f;

        BuildPlan();

        // 추가 생성: 상세 기록 준비. 열 이름은 PhysicsProbe.csv처럼 영문 snake_case로 둔다.
        // 부호는 전부 "+ = 왼쪽"이다(corner_r, offset_m, lean_deg, yaw_dps, slip_deg, heading_deg). corner_r 0은 직선.
        runStamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        preTriggerCapacity = Mathf.CeilToInt(preTriggerSeconds / Time.fixedDeltaTime);
        trace.AppendLine("lap,drift,t_s,dist_m,corner_r,kmh,offset_m,lean_deg,yaw_dps,slip_deg,heading_deg,vy_ms,steer,throttle,brake," +
                         "front_grounded,front_collider,front_normal_y,front_load_n,front_side_slip," +
                         "rear_grounded,rear_collider,rear_normal_y,rear_load_n,rear_side_slip,event");

        // 레이스 디렉터가 스타트 라인 배치와 자동 탑승을 끝낼 때까지 기다린다(그쪽 Start가 한 프레임 쉬고 태운다).
        yield return new WaitForSeconds(1.5f);

        Time.timeScale = timeScale;
        bike.AutopilotActive = true;

        float progress = 0f;
        float lastDistance = director.DistanceAlongTrack;

        for (int lap = 1; lap <= laps; lap++)
        {
            bool driftLap = lap >= driftFromLap;
            float lapStart = Time.time;
            int incidents = 0;
            float maxLean = 0f, maxOffset = 0f, airTime = 0f, wallAirTime = 0f, topKmh = 0f;
            int wallTouches = 0;
            bool nearWall = false;
            // 추가 생성: 벽 접근 한 번의 시작 지점·진입 속도·최대 이탈·최대 린. 횟수만으로는 어느 코너에서 밀렸는지
            // 알 수 없어서(11일차, 1랩에 15.8 m까지 밀린 곳을 못 찾았다) 벽에서 벗어날 때 한 줄로 남긴다.
            float wallStart = 0f, wallEntryKmh = 0f, wallPeakOffset = 0f, wallPeakLean = 0f;
            bool wallDrift = false;
            float slowTime = 0f;
            bool timedOut = false;

            while (progress < lap * total)
            {
                yield return new WaitForFixedUpdate();

                // 진행 거리: 중심선 거리의 변화량을 누적한다. 결승선을 지날 때 0으로 감기는 것과
                // 리스폰으로 25 m 뒤로 물러나는 것을 둘 다 이 한 식으로 처리한다.
                float d = director.DistanceAlongTrack;
                float delta = d - lastDistance;
                if (delta < -total * 0.5f) delta += total;
                if (delta > total * 0.5f) delta -= total;
                progress += delta;
                lastDistance = d;

                float speed = bike.ForwardSpeed;
                Drive(d, speed, driftLap);

                // --- 기록 ---
                float offset = director.DistanceFromCenter;
                maxOffset = Mathf.Max(maxOffset, offset);
                topKmh = Mathf.Max(topKmh, speed * 3.6f);
                if (balance != null) maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));

                // 추가 생성: 이번 스텝에 생긴 일(상세 기록의 event 칸). 없으면 null.
                string traceEvent = null;

                // 벽 근처: 바이크 폭과 기울기를 감안해 울타리 1.2 m 안쪽부터 "붙었다"로 본다.
                bool wallNow = offset > barrierLine - 1.2f;
                if (wallNow && !nearWall)
                {
                    wallTouches++;
                    wallStart = d;
                    wallEntryKmh = speed * 3.6f;
                    wallPeakOffset = 0f;
                    wallPeakLean = 0f;
                    wallDrift = bike.AutopilotDrift;
                    traceEvent = "벽 접근 시작"; // 추가 생성
                }
                if (wallNow)
                {
                    wallPeakOffset = Mathf.Max(wallPeakOffset, offset);
                    if (balance != null) wallPeakLean = Mathf.Max(wallPeakLean, Mathf.Abs(balance.LeanAngle));
                }
                else if (nearWall)
                {
                    LogWallApproach(lap, wallStart, wallEntryKmh, wallPeakOffset, wallPeakLean, wallDrift);
                    traceEvent = "벽 접근 끝"; // 추가 생성
                }
                nearWall = wallNow;
                if (!bike.IsGrounded)
                {
                    airTime += Time.fixedDeltaTime;
                    // 벽에 붙은 채 떠 있는 시간 — 사람이 말한 "벽에서 퉁퉁 튄다"를 숫자로 본다.
                    if (wallNow) wallAirTime += Time.fixedDeltaTime;
                }

                // --- 사고 판정 ---
                string incident = null;
                if (balance != null && balance.HasGivenUp) incident = "넘어짐";
                // 울타리는 위쪽이 바깥으로 10도 기울어 있어 꼭대기가 0.44 m 더 나가 있다. 그보다 더 멀면 넘어간 것이다.
                else if (offset > barrierLine + 1.5f) incident = "울타리 넘음";
                else
                {
                    slowTime = Mathf.Abs(speed) < 1f ? slowTime + Time.fixedDeltaTime : 0f;
                    if (slowTime > stuckSeconds) incident = "멈춤";
                }

                // 추가 생성: 상세 기록. 사고가 나면 바로 아래에서 리스폰해 바이크가 옮겨지므로 그 전에 남긴다.
                if (incident != null) traceEvent = traceEvent == null ? $"사고:{incident}" : $"{traceEvent}/사고:{incident}";
                Trace(lap, driftLap, Time.time - lapStart, d, speed, offset, wallNow, traceEvent);

                if (incident != null)
                {
                    incidents++;
                    incidentsTotal++;
                    // 추가 생성: 벽에 붙은 채 사고가 나면 리스폰으로 접근 기록이 끊기므로 먼저 남긴다.
                    if (nearWall) LogWallApproach(lap, wallStart, wallEntryKmh, wallPeakOffset, wallPeakLean, wallDrift);
                    Line($"사고: {lap}랩 {incident} @ {Describe(d)} (속도 {speed * 3.6f:0} km/h, 중심선에서 {offset:0.0} m)");
                    yield return Recover(incident == "넘어짐");
                    slowTime = 0f;
                    nearWall = false;
                }

                if (Time.time - lapStart > lapTimeout)
                {
                    Line($"사고: {lap}랩 시간 초과({lapTimeout:0}초) @ {Describe(d)}");
                    timedOut = true;
                    break;
                }
            }

            // 추가 생성: 벽에 붙은 채로 결승선을 지났으면 그 접근도 이 랩 기록으로 남긴다.
            if (nearWall) LogWallApproach(lap, wallStart, wallEntryKmh, wallPeakOffset, wallPeakLean, wallDrift);

            float lapTime = Time.time - lapStart;
            string mode = driftLap ? "드리프트" : "보통";
            string verdict = timedOut ? "실패(시간 초과)" : incidents == 0 ? "완주" : $"완주(사고 {incidents}건, 리스폰)";
            Line($"{lap}랩({mode}): {verdict} {Mathf.FloorToInt(lapTime / 60f)}분 {lapTime % 60f:00.0}초, 최고 {topKmh:0} km/h, " +
                 $"최대 린 {maxLean:0.0}°, 중심선에서 최대 {maxOffset:0.0} m(울타리 {barrierLine:0.0} m), " +
                 $"벽 접근 {wallTouches}회, 벽 근처 체공 {wallAirTime:0.00}초, 전체 체공 {airTime:0.0}초");
            if (timedOut) break;
            lapsDone++;
        }

        Line($"결과: {lapsDone}/{laps}랩 완주, 사고 {incidentsTotal}건");
        Finish();
    }

    // 계획 속도를 따라가도록 스로틀·브레이크를 주고, 중심선 앞쪽 점을 향해 조향한다.
    private void Drive(float distance, float speed, bool driftLap)
    {
        float[] plan = driftLap ? planDrift : planNormal;
        // 0.5초 뒤 도달할 지점의 계획 속도를 목표로 삼는다 — 제동·가속이 실제로 걸리기까지의 지연만큼 미리 맞춘다.
        float target = plan[IndexAt(distance + Mathf.Max(0f, speed) * 0.5f)];
        if (speed > target + 0.5f)
        {
            bike.AutopilotThrottle = 0f;
            bike.AutopilotBrake = Mathf.Clamp01((speed - target) * 0.3f);
        }
        else
        {
            bike.AutopilotBrake = 0f;
            bike.AutopilotThrottle = Mathf.Clamp01((target - speed) * 0.5f);
        }

        Vector3 aim = director.PointAtDistance(distance + lookAhead) - body.position;
        aim.y = 0f;
        Vector3 forward = bike.transform.forward;
        forward.y = 0f;
        // 양수 = 목표가 오른쪽 = D(+1) 방향(프로브와 같은 부호).
        bike.AutopilotSteer = Mathf.Clamp(Vector3.SignedAngle(forward, aim, Vector3.up) * steerGain, -1f, 1f);

        bike.AutopilotDrift = driftLap && speed > 5f && radius[IndexAt(distance)] < driftRadius;
    }

    // 사고 뒤 처리: 넘어졌으면 1초 기다렸다가(실제로 쓰러지는 걸 로그 시점에 남기려고) 마지막 정상 지점 뒤로 리스폰한다.
    private IEnumerator Recover(bool fell)
    {
        bike.AutopilotThrottle = 0f;
        bike.AutopilotBrake = 0f;
        bike.AutopilotDrift = false;
        if (fell) yield return new WaitForSeconds(1f);
        director.Respawn();
        // 리스폰 직후 한 스텝은 레이스 디렉터의 최근접 지점이 비어 있다(-1). 다음 스텝부터 거리를 읽는다.
        yield return new WaitForFixedUpdate();
    }

    // 중심선 누적 거리·코너 반경·두 가지 속도 계획을 만든다.
    private void BuildPlan()
    {
        List<Vector3> line = track.SampleCenterline();
        int n = line.Count;
        cumulative = new float[n];
        radius = new float[n];
        for (int i = 1; i < n; i++) cumulative[i] = cumulative[i - 1] + Vector3.Distance(line[i - 1], line[i]);
        total = cumulative[n - 1] + Vector3.Distance(line[n - 1], line[0]);
        for (int i = 0; i < n; i++) radius[i] = track.RadiusAt(line, i);

        // 추가 생성: 상세 기록이 "어느 쪽 코너에서 어느 쪽 벽으로 밀렸나"를 가르는 데 쓴다.
        // 반경과 같은 8 m 현으로 앞뒤 방향을 비교한다. 직선에서는 부호가 의미 없지만, Trace는 반경 400 m 미만일 때만 이 값을 쓴다.
        centerline = line;
        turnSign = new float[n];
        int k = Mathf.Max(1, Mathf.RoundToInt(8f / Mathf.Max(0.01f, total / n)));
        for (int i = 0; i < n; i++)
        {
            Vector3 a = line[i] - line[(i - k + n) % n];
            Vector3 b = line[(i + k) % n] - line[i];
            // 유니티(왼손 좌표계)에서 Cross(a, b).y는 좌회전일 때 음수다. 부호를 뒤집어 +좌 / −우로 맞춘다.
            turnSign[i] = -Mathf.Sign(Vector3.Cross(a, b).y);
        }

        planNormal = SpeedPlan(line, bike.MaxCorneringLean);
        planDrift = SpeedPlan(line, bike.DriftLeanLimit);
    }

    // 코너 속도 한계 v = 여유 × √(g·r·tan 린)을 깔고, 뒤에서 앞으로 거꾸로 훑으며 v[i] ≤ √(v[i+1]² + 2·a·ds)로 잘라
    // 제동 구간을 만든다. 폐루프라 결승선 너머의 코너가 출발 직후에 영향을 주도록 두 번 돈다.
    private float[] SpeedPlan(List<Vector3> line, float leanDegrees)
    {
        int n = line.Count;
        float g = Physics.gravity.magnitude;
        float tanLean = Mathf.Tan(leanDegrees * Mathf.Deg2Rad);
        float[] v = new float[n];
        for (int i = 0; i < n; i++)
        {
            float corner = float.IsInfinity(radius[i]) ? topSpeed : cornerMargin * Mathf.Sqrt(g * radius[i] * tanLean);
            v[i] = Mathf.Min(topSpeed, corner);
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                int j = (i + 1) % n;
                float ds = Vector3.Distance(line[i], line[j]);
                v[i] = Mathf.Min(v[i], Mathf.Sqrt(v[j] * v[j] + 2f * planDeceleration * ds));
            }
        }
        return v;
    }

    private int IndexAt(float distance)
    {
        float d = Mathf.Repeat(distance, Mathf.Max(0.01f, total));
        int index = System.Array.BinarySearch(cumulative, d);
        if (index < 0) index = Mathf.Min(~index, cumulative.Length - 1);
        return index;
    }

    // 사고 위치를 사람이 찾을 수 있게: 중심선 거리 + 그 지점의 코너 반경 + 걸쳐 있는 피처.
    private string Describe(float distance)
    {
        float r = radius[IndexAt(distance)];
        string where = $"{distance:0} m";
        where += r < 400f ? $", 코너 r={r:0} m" : ", 직선";
        foreach (TractionTrackFeature f in track.Features)
        {
            if (distance >= f.startDistance - 20f && distance <= f.EndDistance + 20f) where += $", {f.kind} 구간";
        }
        return where;
    }

    // 추가 생성: 벽 접근 한 번을 한 줄로. 위치는 접근이 시작된 지점 — 밀려 나가기 시작한 코너를 찾으려는 것이다.
    private void LogWallApproach(int lap, float start, float entryKmh, float peakOffset, float peakLean, bool drift)
    {
        Line($"벽 접근: {lap}랩 @ {Describe(start)} (진입 {entryKmh:0} km/h, 중심선에서 최대 {peakOffset:0.0} m, " +
             $"최대 린 {peakLean:0.0}°{(drift ? ", 드리프트 중" : "")})");
    }

    // 추가 생성: 물리 스텝 하나의 상태를 CSV 한 줄로 만들어 남기거나 잠깐 들고 있는다.
    // 부호는 전부 "+ = 왼쪽"으로 맞췄다. 그래야 "좌코너(corner_r > 0)에서 오른쪽 벽(offset_m < 0) = 바깥으로 밀렸다"를
    // 부호만 보고 읽을 수 있다.
    // 쓰는 때: 기록 구간 안 / 벽에 붙어 있는 동안 / 이벤트(벽 접근 시작·끝, 사고)가 있는 스텝. 그 밖의 스텝은 preTrigger에
    // 넣어 두었다가 다음에 쓸 때 먼저 쏟아낸다 — 벽 접근 직전 몇 초가 같이 남는다. 한 번 쓴 행은 큐에 들어가지 않으므로
    // 같은 행이 두 번 남지 않는다.
    // 매 스텝 문자열을 만들어 GC 할당이 생기지만, 실제 게임이 아니라 측정 중에만 붙는 도구라 읽기 쉬운 쪽을 택했다.
    private void Trace(int lap, bool driftLap, float lapTime, float distance, float speed, float offset, bool wallNow, string traceEvent)
    {
        int i = IndexAt(distance);
        Vector3 tangent = centerline[(i + 1) % centerline.Count] - centerline[i];
        tangent.y = 0f;
        // 왼손 좌표계에서 Cross(진행 방향, 위) = 왼쪽. 크기는 레이스 디렉터 값을 그대로 쓰고 좌우 부호만 붙인다 —
        // 요약 줄의 "중심선에서 최대 15.8 m"와 같은 숫자로 맞추려는 것이다.
        Vector3 left = Vector3.Cross(tangent, Vector3.up);
        float side = Vector3.Dot(body.position - centerline[i], left) >= 0f ? 1f : -1f;

        Vector3 forward = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up);
        Vector3 velocity = Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up);
        // Vector3.SignedAngle은 위에서 봐서 시계 방향(오른쪽)이 양수라서 뒤집는다.
        // slip = 차체가 향한 방향과 실제로 움직이는 방향의 차이(옆으로 미끄러지는 정도),
        // heading = 트랙 진행 방향과 차체가 향한 방향의 차이(착지 직후 틀어져 있는지).
        float slip = velocity.magnitude > 1f ? -Vector3.SignedAngle(forward, velocity, Vector3.up) : 0f;
        float heading = tangent.sqrMagnitude > 0.0001f ? -Vector3.SignedAngle(tangent, forward, Vector3.up) : 0f;
        // 각속도의 +Y도 위에서 봐서 시계 방향이라 뒤집는다.
        float yawRate = -body.angularVelocity.y * Mathf.Rad2Deg;
        float corner = radius[i] < 400f ? turnSign[i] * radius[i] : 0f;
        float lean = balance != null ? balance.LeanAngle : 0f;

        string row = $"{lap},{(driftLap ? 1 : 0)},{lapTime:0.00},{distance:0.0},{corner:0},{speed * 3.6f:0.0},{side * offset:0.00}," +
                     $"{lean:0.0},{yawRate:0.0},{slip:0.0},{heading:0.0},{body.linearVelocity.y:0.00}," +
                     $"{bike.AutopilotSteer:0.00},{bike.AutopilotThrottle:0.00},{bike.AutopilotBrake:0.00}," +
                     $"{WheelColumns(bike.FrontWheel)},{WheelColumns(bike.RearWheel)},{traceEvent}";

        bool inRange = false;
        foreach (Vector2 range in traceRanges)
        {
            if (distance >= range.x && distance <= range.y)
            {
                inRange = true;
                break;
            }
        }

        if (inRange || wallNow || traceEvent != null)
        {
            while (preTrigger.Count > 0) trace.AppendLine(preTrigger.Dequeue());
            trace.AppendLine(row);
        }
        else
        {
            preTrigger.Enqueue(row);
            while (preTrigger.Count > preTriggerCapacity) preTrigger.Dequeue();
        }
    }

    // 추가 생성: 바퀴 하나의 접지 상태 5칸(접지 여부, 밟은 콜라이더, 접촉 법선 Y, 하중, 옆 슬립).
    // 바퀴가 울타리를 밟고 있으면 콜라이더 이름이 TrackBarrier로, 법선 Y가 0에 가깝게(세워진 옆면) 찍힌다 —
    // "휠 콜라이더가 울타리를 땅으로 읽는다"는 가설을 직접 확인하는 칸이다. 이름의 쉼표는 CSV 칸이 밀리지 않게 지운다.
    private static string WheelColumns(WheelCollider wheel)
    {
        if (wheel == null || !wheel.GetGroundHit(out WheelHit hit)) return "0,,,,";
        string name = hit.collider != null ? hit.collider.name.Replace(',', ' ') : "";
        return $"1,{name},{hit.normal.y:0.00},{hit.force:0},{hit.sidewaysSlip:0.00}";
    }

    private void Line(string text)
    {
        report.AppendLine(text);
        Debug.Log($"[LapTest] {text}");
    }

    // 결과를 파일로 남기고 원래 상태로 돌린 뒤 Play를 끈다.
    private void Finish()
    {
        Time.timeScale = 1f;
        if (bike != null)
        {
            bike.AutopilotActive = false;
            bike.AutopilotThrottle = 0f;
            bike.AutopilotBrake = 0f;
            bike.AutopilotSteer = 0f;
            bike.AutopilotDrift = false;
        }

        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LapTest.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, report.ToString(), new UTF8Encoding(true));
        Debug.Log($"[LapTest] 테스트 종료 — {path}");

        // 추가 생성: 상세 기록과 실행 이력. runStamp가 없으면(트랙·바이크를 못 찾아 바로 끝난 경우) 남길 것도 없다.
        // 이력 파일은 덧붙이기라 BOM은 파일이 처음 만들어질 때 한 번만 들어간다.
        if (runStamp != null)
        {
            string logs = Path.GetDirectoryName(path);
            string tracePath = Path.Combine(logs, $"LapTrace_{runStamp}.csv");
            File.WriteAllText(tracePath, trace.ToString(), new UTF8Encoding(true));
            File.AppendAllText(Path.Combine(logs, "LapTestHistory.txt"),
                $"=== {runStamp} (상세 기록: LapTrace_{runStamp}.csv) ==={System.Environment.NewLine}{report}{System.Environment.NewLine}",
                new UTF8Encoding(true));
            Debug.Log($"[LapTest] 상세 기록 — {tracePath}");
        }

#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#endif
    }

    // 도중에 Play를 끄면 timeScale이 남지 않게 되돌린다.
    private void OnDisable()
    {
        Time.timeScale = 1f;
    }
}
