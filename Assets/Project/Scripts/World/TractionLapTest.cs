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
// 실행: Tools → Traction → 자동 시험 → Run Lap Test. Play가 시작되면 스스로 붙고(씬에 넣어둘 필요 없음), 끝나면 결과를
// 콘솔과 Logs/LapTest.txt에 남기고 Play를 끈다.
//
// 추가 생성(12일차): 상세 기록. 요약 한 줄로는 "벽에 붙었다"까지만 알 수 있고, 왜 붙었는지(착지 자세, 어느 쪽 벽,
// 바퀴가 무엇을 밟았는지)는 알 수 없었다. 그래서 물리 스텝마다의 상태를 Logs/LapTrace_<시각>.csv에 남긴다.
// 남기는 때는 두 가지다 — (1) traceRanges 구간은 매 랩 항상(벽에 붙은 랩과 안 붙은 랩을 같은 자리에서 비교),
// (2) 벽 접근·사고가 시작되면 직전 preTriggerSeconds초를 거슬러 올라가 같이 남기고, 벽에 붙어 있는 동안 계속 남긴다.
// 요약은 실행할 때마다 Logs/LapTestHistory.txt에 쌓인다. LapTest.txt는 마지막 실행만 남아서, 11일차 첫 실행
// 결과는 에디터 로그에만 남아 있었다.
//
// 수정(14일차): 상세 기록(행 만들기·직전 몇 초 큐·바퀴 칸)과 그것이 쓰는 트랙 좌표를 TractionRideTrace로 옮겼다.
// 직접 주행 기록기(TractionRideRecorder)도 같은 기록을 남겨야 해서다. 차체가 울타리에 실제로 닿은 것(TractionBarrierContact)도
// 같은 기록에 칸으로 들어간다.
//
// 수정(17일차): 운전을 사람이 타는 것에 가깝게 고쳤다. 자동 주행이 직선에서 흔들리고 램프 위에서 브레이크를 잡아 점프 테스트의
// 조건을 흐렸다(LapTrace_20261119_230444.csv). 조향은 pure pursuit 대신 곡률 피드포워드 + 중심선 횡오차 PD(Drive 주석),
// 공중에서는 핸들을 곧게 둔다. 제동은 점프 피처 구간과 공중에서 잡지 않고, 거기서 줄여야 할 속도는 계획이 램프 앞에서 줄인다.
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
    // 추가 생성(17일차): 점프 구간 제동 금지. 1~3랩은 첫 테이블탑 램프 위(1036~1046 m)에서 브레이크 0.18~0.28을 잡았다 — 내리막으로
    // topSpeed를 0.5 m/s 넘긴 것을 다듬는 제동이었다. 사람은 램프에 오르면서 브레이크를 잡지 않는다.
    [Tooltip("점프 피처(Tabletop·Crest) 시작 이만큼(m) 앞부터 피처 끝(착지)까지는 브레이크를 잡지 않는다. " +
             "그 안에서 줄여야 할 속도는 속도 계획이 이 앞에서 미리 줄인다.")]
    [SerializeField] private float jumpNoBrakeBefore = 10f;
    [Tooltip("점프 앞에서 미리 줄이더라도 테이블을 넘기는 최소 속도 × 이 배수 아래로는 줄이지 않는다(테이블 위에 떨어지는 것을 막는다).")]
    [SerializeField] private float tabletopSpeedMargin = 1.1f;

    // 수정(17일차): pure pursuit(lookAhead 15 m, steerGain 0.05)를 곡률 피드포워드 + 횡오차 PD로 바꿨다. 옛 방식은 30 m/s에서
    // 감쇠비가 약 0.34라 코너를 빠져나온 뒤 직선 내내 4초 주기로 흔들렸다(첫 테이블탑 앞 직선에서 린 −22°→+16°, 중심선 +1.8→−1.4 m).
    // 조향 입력 s는 바이크에서 "횡가속도 ≈ s·g·tan(최대 린)"으로 작동하므로(TractionBikeController.SteerLimitAtCurrentSpeed),
    // 원하는 횡가속도를 그 값으로 나눠 조향을 만든다. 그래서 속도가 달라도 복귀하는 모양이 같다.
    // 추가 생성(18일차): 직선(앞뒤가 모두 반경 400 m 이상)에서 린이 이 값(°)을 넘으면 그 스텝과 직전 몇 초를 상세 기록에 남긴다.
    [Tooltip("직선에서 린이 이 값(°)을 넘으면 상세 기록에 '직선 큰 린'으로 남긴다.")]
    [SerializeField] private float straightLeanTrace = 8f;

    [Header("조향")]
    [Tooltip("중심선으로 돌아오는 빠르기(rad/s). 횡오차에 대한 2차 응답의 고유 진동수다.")]
    [SerializeField] private float steerFrequency = 1f;
    [Tooltip("중심선 복귀의 감쇠비. 1 이상이면 반대쪽으로 넘어가지 않는다. 린이 목표 린을 늦게 따라가므로 1보다 조금 크게 둔다.")]
    [SerializeField] private float steerDamping = 1.1f;
    [Tooltip("코너 곡률을 이만큼(초) 앞에서 읽어 미리 눕기 시작한다. 린이 목표를 따라가는 지연(약 0.35초)과 조향 스무딩(약 0.12초)을 합친 값.")]
    [SerializeField] private float curvaturePreview = 0.5f;
    [Tooltip("중심선 복귀(피드백)에 쓰는 조향의 최대치. 착지 직후처럼 크게 틀어졌을 때 한 번에 풀 조향으로 꺾지 않게 한다.")]
    [SerializeField, Range(0.1f, 1f)] private float maxCorrectionSteer = 0.5f;
    // 추가 생성(18일차): 조향 → 린 지연 보상(SteerToCenterline 주석).
    [Tooltip("조향을 바꾼 뒤 린이 따라오기까지의 지연(초). 이만큼 뒤의 중심선 오차를 지금 횡가속도로 예측해 PD에 넣는다. 0이면 보상하지 않는다.")]
    [SerializeField, Range(0f, 1f)] private float steerLagCompensation = 0.4f;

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
    // 추가 생성(17일차): 점프 피처(테이블탑·크레스트) 구간을 트랙에서 읽어 매 랩 기록한다. traceRanges는 5.8 km 코스의 거리로
    // 박혀 있어서, 1510 m 능선 코스에서는 한 구간도 걸리지 않았다 — 16일차 능선 코스 완주 테스트의 상세 기록이 비어 있던(0행) 이유다.
    // 트랙을 다시 설계해도 피처 목록을 따라가므로 거리를 손으로 고칠 필요가 없다.
    [Tooltip("켜면 트랙의 Tabletop·Crest 피처 앞뒤를 매 랩 기록한다(traceRanges에 더해서).")]
    [SerializeField] private bool traceJumpFeatures = true;
    [Tooltip("점프 피처 시작 이만큼(m) 앞부터 기록한다. 60 m면 100 km/h로 2초 — 램프에 오르기 전 자세(롤 속도)가 담긴다.")]
    [SerializeField] private float jumpTraceBefore = 60f;
    [Tooltip("점프 피처 끝 이만큼(m) 뒤까지 기록한다. 착지 뒤 흔들림이 가라앉는 것까지 본다.")]
    [SerializeField] private float jumpTraceAfter = 40f;

    // 추가 생성(17일차): 점프 요약. 테이블탑 넘어짐을 고치고 "몇 번 뛰어서 몇 번 넘어졌나, 착지 린이 얼마였나"를 CSV를 열지 않고
    // 요약 파일만으로 확인하려고 둔다. 원인을 찾을 때는 CSV를 스크립트로 훑어 점프마다 이륙·착지 값을 뽑아야 했다.
    [Header("점프 요약")]
    [Tooltip("두 바퀴가 다 뜬 시간이 이보다 짧으면 점프로 치지 않는다(요철에서 잠깐 뜨는 것을 거른다).")]
    [SerializeField] private float minJumpAirtime = 0.3f;
    [Tooltip("착지 후 이만큼(초) 동안의 최대 하중·요·린을 본다. 4랩 넘어짐은 착지 0.3초 뒤에 시작됐다.")]
    [SerializeField] private float postLandingSeconds = 1f;

    private TractionTrackPath track;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;

    // 중심선 샘플별 누적 거리·코너 반경·계획 속도. 레이스 디렉터와 같은 SampleCenterline()을 쓰므로 거리 좌표가 같다.
    // 수정(14일차): 누적 거리·반경·전체 길이는 상세 기록(trace)이 만든 배열을 그대로 가리킨다. 계획과 기록이 같은 거리 좌표를 쓴다.
    private float[] cumulative;
    private float[] radius;
    private float[] planNormal;
    private float[] planDrift;
    private float total;

    // 추가 생성(17일차): 중심선 점 목록(상세 기록과 같은 것), 샘플별 부호 있는 곡률(1/m, + = 오른쪽으로 도는 코너),
    // 브레이크를 잡지 않는 점프 구간 표시와 그 구간에서 지켜야 할 최소 속도(테이블탑을 넘기는 속도).
    private List<Vector3> centerline;
    private float[] curvature;
    private int chordSamples;
    // 추가 생성(18일차): 조향 지연 보상용 — 지난 물리 스텝의 수평 속도와, 중심선에 대한 횡가속도(왼쪽 +, 저역 필터).
    private Vector3 prevVelocity;
    private bool hasPrevVelocity;
    private float relativeLateralAccel;
    private bool[] noBrake;
    private float[] jumpFloor;

    // 울타리 위치(중심선에서 m). TractionTrackBarrier가 RunoffEdge + 0.5 m에 세운다.
    private float barrierLine;

    // 추가 생성: 상세 기록용.
    // 수정(14일차): 중심선 점 목록·코너 방향·기록 버퍼·직전 몇 초 큐를 TractionRideTrace로 옮겼다(파일 머리 주석).
    private TractionRideTrace trace;
    // 추가 생성(14일차): 차체의 울타리 접촉을 스텝마다 받아 오는 컴포넌트. 실행할 때 바이크에 붙인다.
    private TractionBarrierContact contact;
    // 추가 생성(14일차): 사고 연출·자동 복귀(레이스 디렉터가 붙인다). 있으면 사고 뒤 복귀를 그쪽에 맡긴다 — 둘 다 리스폰하면 두 번 옮겨진다.
    private TractionCrashSequence crash;
    // 파일 이름에 넣는 실행 시각. 여러 번 돌려도 상세 기록이 서로 덮어쓰지 않게 한다.
    private string runStamp;

    private readonly StringBuilder report = new StringBuilder();
    private int incidentsTotal;
    private int lapsDone;

    // 추가 생성(17일차): 점프 하나(두 바퀴가 다 뜬 순간 ~ 착지 후 postLandingSeconds)의 수치. 부호는 상세 기록과 같다
    // (린·롤 속도 + = 왼쪽, 피치 + = 앞이 들림).
    private class Jump
    {
        public int lap;
        public string label;             // 이륙 지점의 피처(예: "Tabletop 1034 m"). 연속 테이블탑 두 개를 따로 센다.
        public float takeoffDistance, takeoffKmh, takeoffPitch, takeoffLean, takeoffRollRate;
        public float airTime, airPeakLean;
        public float lastAirVy;          // 마지막 공중 스텝의 수직 속도 = 착지 순간의 내려오는 속도
        public bool landed;
        public float landTime, landLean, landPitch, landVy;
        public string firstWheel;
        public int bounces;              // 착지 뒤 다시 뜬 횟수(4랩 넘어짐은 뒷바퀴로 닿았다가 한 번 튀었다)
        public float peakLoad, peakYaw, peakLean;
        public string incident;          // 착지 후 관찰 중에 난 사고(넘어짐 등). 없으면 null.
    }

    // 추가 생성(17일차): 진행 중인 점프(공중이거나 착지 직후 관찰 중). 없으면 null.
    private Jump jump;
    private bool wasAirborne;
    private readonly List<Jump> jumps = new List<Jump>();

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

        // 추가 생성: 상세 기록 준비.
        // 수정(14일차): 열 이름과 부호 규약은 TractionRideTrace 생성자로 옮겼다(기록 자체는 BuildPlan에서 만든다).
        runStamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        // 추가 생성(14일차): 울타리 접촉 수집. 측정할 때만 붙이므로 씬의 바이크에는 없다.
        contact = bike.GetComponent<TractionBarrierContact>();
        if (contact == null) contact = bike.gameObject.AddComponent<TractionBarrierContact>();
        crash = director.GetComponent<TractionCrashSequence>(); // 추가 생성(14일차)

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
            // 추가 생성(17일차): 직선 최대 린과 마지막으로 떠 있던(또는 리스폰한) 시각. 자동 주행이 직선에서 흔들리는지를 요약 줄로 본다.
            float maxStraightLean = 0f;
            float maxStraightLeanAt = 0f; // 추가 생성(18일차): 직선 최대 린이 나온 중심선 거리(m). 어디서 흔들리는지 요약 줄에서 바로 찾는다.
            // 추가 생성(18일차): 그 지점의 반경(m)과, 그 반경을 그 속도로 돌 때 필요한 린(°) = atan(v²/(g·r)).
            // 반경 400 m 이상도 완만하게 휘어 있으면 108 km/h에서 10° 넘게 눕는 게 맞다 — 흔들림과 구별하려고 같이 찍는다.
            float maxStraightLeanRadius = float.PositiveInfinity;
            float maxStraightLeanNeed = 0f;
            float lastUnsettled = Time.time;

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
                // 추가 생성(14일차): 지난 물리 스텝의 울타리 접촉. 기록하지 않는 스텝에도 비워 둬야 다음 스텝에 섞이지 않는다.
                TractionBarrierContact.Step wallHit = contact.Consume();

                // --- 기록 ---
                float offset = director.DistanceFromCenter;
                maxOffset = Mathf.Max(maxOffset, offset);
                topKmh = Mathf.Max(topKmh, speed * 3.6f);
                if (balance != null) maxLean = Mathf.Max(maxLean, Mathf.Abs(balance.LeanAngle));
                // 추가 생성(17일차): 직선 최대 린. 지금 위치와 30 m 뒤가 둘 다 직선(반경 400 m 이상)이고, 점프 구간이 아니고,
                // 뜨거나 리스폰한 지 1.5초가 지났을 때만 센다 — 코너 탈출 직후 린이 풀리는 구간과 착지 흔들림은 뺀다.
                // 수정(18일차): 앞쪽도 직선이어야 센다(곡률을 읽는 거리 + 현 반 길이 8 m + 여유 7 m). 조향이 curvaturePreview초 앞의
                // 코너를 읽고 미리 눕기 시작해서, 코너 진입 직전의 린(15~20°, LapTrace_20261120_220203)이 직선 린으로 잡혔다.
                if (!bike.IsGrounded) lastUnsettled = Time.time;
                float straightAhead = Mathf.Max(0f, speed) * curvaturePreview + 15f;
                bool straightLeanHot = false; // 추가 생성(18일차): 직선에서 린이 straightLeanTrace°를 넘은 스텝 — 상세 기록에 남긴다(아래 traceEvent).
                if (balance != null && Time.time - lastUnsettled > 1.5f && !noBrake[IndexAt(d)]
                    && radius[IndexAt(d)] >= 400f && radius[IndexAt(d - 30f)] >= 400f
                    && radius[IndexAt(d + straightAhead)] >= 400f)
                {
                    float lean = Mathf.Abs(balance.LeanAngle);
                    straightLeanHot = lean > straightLeanTrace; // 추가 생성(18일차)
                    if (lean > maxStraightLean)
                    {
                        maxStraightLean = lean;
                        maxStraightLeanAt = d;
                        // 추가 생성(18일차): 그 순간의 반경과 필요한 린(위 선언 주석). 직선(반경 무한대)이면 필요한 린은 0이다.
                        maxStraightLeanRadius = radius[IndexAt(d)];
                        maxStraightLeanNeed = float.IsInfinity(maxStraightLeanRadius) ? 0f
                            : Mathf.Atan(speed * speed / (Physics.gravity.magnitude * maxStraightLeanRadius)) * Mathf.Rad2Deg;
                    }
                }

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
                // 추가 생성(18일차): 직선에서 크게 누운 스텝도 상세 기록에 남긴다. 이벤트가 붙으면 직전 preTriggerSeconds초가 같이 남아서
                // 코너를 어떻게 빠져나왔는지(중심선에서 얼마나 벗어났는지, 조향이 무엇이었는지)까지 볼 수 있다. 코스마다 거리를 traceRanges에
                // 적어 넣지 않아도 된다.
                if (straightLeanHot && traceEvent == null) traceEvent = "직선 큰 린";
                if (!bike.IsGrounded)
                {
                    airTime += Time.fixedDeltaTime;
                    // 벽에 붙은 채 떠 있는 시간 — 사람이 말한 "벽에서 퉁퉁 튄다"를 숫자로 본다.
                    if (wallNow) wallAirTime += Time.fixedDeltaTime;
                }
                WatchJump(lap, d, speed); // 추가 생성(17일차)

                // --- 사고 판정 ---
                string incident = null;
                // 추가 생성(14일차): 울타리에 세게 박아 사고 연출이 시작된 것(넘어지지 않아도 사고다).
                if (crash != null && crash.IsCrashing) incident = $"사고 연출({crash.LastReason})";
                else if (balance != null && balance.HasGivenUp) incident = "넘어짐";
                // 울타리는 위쪽이 바깥으로 10도 기울어 있어 꼭대기가 0.44 m 더 나가 있다. 그보다 더 멀면 넘어간 것이다.
                else if (offset > barrierLine + 1.5f) incident = "울타리 넘음";
                else
                {
                    slowTime = Mathf.Abs(speed) < 1f ? slowTime + Time.fixedDeltaTime : 0f;
                    if (slowTime > stuckSeconds) incident = "멈춤";
                }

                // 추가 생성: 상세 기록. 사고가 나면 바로 아래에서 리스폰해 바이크가 옮겨지므로 그 전에 남긴다.
                if (incident != null) traceEvent = traceEvent == null ? $"사고:{incident}" : $"{traceEvent}/사고:{incident}";
                // 수정(14일차): TractionRideTrace.Record로 바꿨다. 조향·스로틀·브레이크는 자동 주행 값을 넘기고(예전과 같다),
                // 울타리에 실제로 닿은 스텝도 벽 근처와 똑같이 남긴다.
                trace.Record(lap, driftLap, Time.time - lapStart, d, speed, offset, wallNow || wallHit.touching,
                             bike.AutopilotSteer, bike.AutopilotThrottle, bike.AutopilotBrake, wallHit, traceEvent);

                if (incident != null)
                {
                    incidents++;
                    incidentsTotal++;
                    // 추가 생성: 벽에 붙은 채 사고가 나면 리스폰으로 접근 기록이 끊기므로 먼저 남긴다.
                    if (nearWall) LogWallApproach(lap, wallStart, wallEntryKmh, wallPeakOffset, wallPeakLean, wallDrift);
                    Line($"사고: {lap}랩 {incident} @ {Describe(d)} (속도 {speed * 3.6f:0} km/h, 중심선에서 {offset:0.0} m)");
                    // 추가 생성(17일차): 점프 중이거나 착지 직후면 그 점프에 사고를 붙여 바로 마감한다. 리스폰으로 옮겨진 뒤의 값이
                    // 착지 수치에 섞이지 않게 리스폰 전에 끝낸다.
                    if (jump != null)
                    {
                        jump.incident = incident;
                        FinishJump();
                    }
                    // 수정(14일차): 사고 연출이 맡는 사고(벽 충돌, 넘어짐)는 연출이 리스폰할 때까지 기다린다. 나머지는 예전처럼 직접 되돌린다.
                    bool crashHandles = crash != null && (crash.IsCrashing || (crash.HandlesFalls && incident == "넘어짐"));
                    if (crashHandles) yield return WaitForCrash();
                    else yield return Recover(incident == "넘어짐");
                    slowTime = 0f;
                    nearWall = false;
                    wasAirborne = false; // 추가 생성(17일차): 리스폰 전 공중 상태가 다음 점프 판정에 남지 않게 한다.
                    lastUnsettled = Time.time; // 추가 생성(17일차): 리스폰 직후 자세를 잡는 동안은 직선 린에 넣지 않는다.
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
            // 추가 생성(18일차): 직선 최대 린이 나온 곳의 반경 표시. 완전한 직선이면 "직선"으로 쓴다.
            string straightRadius = float.IsInfinity(maxStraightLeanRadius) ? "직선" : $"반경 {maxStraightLeanRadius:0} m";
            string verdict = timedOut ? "실패(시간 초과)" : incidents == 0 ? "완주" : $"완주(사고 {incidents}건, 리스폰)";
            Line($"{lap}랩({mode}): {verdict} {Mathf.FloorToInt(lapTime / 60f)}분 {lapTime % 60f:00.0}초, 최고 {topKmh:0} km/h, " +
                 $"최대 린 {maxLean:0.0}°(직선 {maxStraightLean:0.0}° @ {maxStraightLeanAt:0} m, {straightRadius}·필요 {maxStraightLeanNeed:0.0}°),중심선에서 최대 {maxOffset:0.0} m(울타리 {barrierLine:0.0} m), " + // 수정(17·18일차)
                 $"벽 접근 {wallTouches}회, 벽 근처 체공 {wallAirTime:0.00}초, 전체 체공 {airTime:0.0}초");
            if (timedOut) break;
            lapsDone++;
        }

        SummarizeJumps(); // 추가 생성(17일차)
        Line($"결과: {lapsDone}/{laps}랩 완주, 사고 {incidentsTotal}건");
        Finish();
    }

    // 추가 생성(17일차): 점프 관찰. 물리 스텝마다 부른다.
    // 두 바퀴가 다 뜨면 이륙 값(속도·피치·린·롤 속도)을 잡고, 공중 시간과 공중 최대 린을 쌓고, 한 바퀴라도 닿으면 착지 값을 잡는다.
    // 착지 뒤 postLandingSeconds 동안 최대 하중·요·린을 더 보고 한 줄로 마감한다. 착지 직후 다시 뜨는 것은 새 점프가 아니라
    // 튕김으로 센다 — 4랩 넘어짐처럼 뒷바퀴가 닿았다 튀고 앞바퀴만 닿는 경우를 한 점프로 봐야 착지가 어땠는지 읽힌다.
    // 직접 상태를 들고 판정하는 이유: 유니티에는 "바퀴가 땅을 떠났다/닿았다" 이벤트가 없고 WheelCollider.isGrounded를 폴링할 수밖에 없다.
    private void WatchJump(int lap, float distance, float speed)
    {
        bool airborne = !bike.IsGrounded;
        float lean = balance != null ? balance.LeanAngle : 0f;
        Transform t = bike.transform;

        // 새로 떴는데 앞 점프가 요철에서 잠깐 뜬 것(minJumpAirtime 미만)이었으면, 그 착지 관찰에 이번 이륙을 튕김으로 붙이지 말고
        // 버린다. 안 그러면 테이블탑 직전 요철의 관찰 창(1초)이 진짜 이륙을 삼킨다.
        if (airborne && !wasAirborne && jump != null && jump.landed && jump.airTime < minJumpAirtime)
        {
            jump = null;
        }

        if (airborne && jump == null)
        {
            jump = new Jump
            {
                lap = lap,
                label = FeatureAt(distance),
                takeoffDistance = distance,
                takeoffKmh = speed * 3.6f,
                takeoffPitch = TractionRideTrace.PitchOf(t),
                takeoffLean = lean,
                takeoffRollRate = TractionRideTrace.RollRateOf(body, t),
            };
        }
        if (jump == null)
        {
            wasAirborne = airborne;
            return;
        }

        if (airborne)
        {
            if (!jump.landed)
            {
                jump.airTime += Time.fixedDeltaTime;
                jump.airPeakLean = Mathf.Max(jump.airPeakLean, Mathf.Abs(lean));
                jump.lastAirVy = body.linearVelocity.y;
            }
            else if (!wasAirborne)
            {
                jump.bounces++;
            }
        }
        else if (!jump.landed)
        {
            jump.landed = true;
            jump.landTime = Time.time;
            jump.landLean = lean;
            jump.landPitch = TractionRideTrace.PitchOf(t);
            jump.landVy = jump.lastAirVy;
            bool front = bike.FrontWheel != null && bike.FrontWheel.isGrounded;
            bool rear = bike.RearWheel != null && bike.RearWheel.isGrounded;
            jump.firstWheel = front && rear ? "두 바퀴 같이" : front ? "앞바퀴 먼저" : "뒷바퀴 먼저";
        }

        if (jump.landed)
        {
            jump.peakLoad = Mathf.Max(jump.peakLoad, Mathf.Max(WheelLoad(bike.FrontWheel), WheelLoad(bike.RearWheel)));
            jump.peakYaw = Mathf.Max(jump.peakYaw, Mathf.Abs(body.angularVelocity.y) * Mathf.Rad2Deg);
            jump.peakLean = Mathf.Max(jump.peakLean, Mathf.Abs(lean));
            if (Time.time - jump.landTime >= postLandingSeconds) FinishJump();
        }
        wasAirborne = airborne;
    }

    // 추가 생성(17일차): 진행 중인 점프를 한 줄로 남기고 목록에 넣는다. 요철에서 잠깐 뜬 것(minJumpAirtime 미만)은 버린다.
    private void FinishJump()
    {
        Jump j = jump;
        jump = null;
        if (j == null || j.airTime < minJumpAirtime) return;
        jumps.Add(j);

        string landing = j.landed
            ? $"착지 린 {j.landLean:+0.0;-0.0;0.0}°, 피치 {j.landPitch:+0.0;-0.0;0.0}°, 수직 {j.landVy:0.0} m/s, {j.firstWheel}" +
              (j.bounces > 0 ? $", 튕김 {j.bounces}번" : "") +
              $", 최대 하중 {j.peakLoad:0} N / 착지 후 {postLandingSeconds:0.#}초 최대 요 {j.peakYaw:0}°/s, 최대 린 {j.peakLean:0.0}°"
            : "착지 전에 끝남";
        Line($"점프: {j.lap}랩 {j.label} @ {j.takeoffDistance:0} m — 이륙 {j.takeoffKmh:0} km/h, 피치 {j.takeoffPitch:+0.0;-0.0;0.0}°, " +
             $"린 {j.takeoffLean:+0.0;-0.0;0.0}°, 롤 속도 {j.takeoffRollRate:+0;-0;0}°/s / 체공 {j.airTime:0.00}초, " +
             $"공중 최대 린 {j.airPeakLean:0.0}° / {landing}{(j.incident != null ? $" → {j.incident}" : "")}");
    }

    // 추가 생성(17일차): 점프 피처별 요약 한 줄씩. 결과 줄 바로 위에 남겨 "테이블탑 넘어짐 0회"를 한눈에 확인한다.
    private void SummarizeJumps()
    {
        if (jump != null) FinishJump();

        List<string> labels = new List<string>();
        foreach (Jump j in jumps)
        {
            if (!labels.Contains(j.label)) labels.Add(j.label);
        }

        foreach (string label in labels)
        {
            int count = 0, accidents = 0;
            float maxLandLean = 0f, maxRollRate = 0f, minAir = float.MaxValue, maxAir = 0f;
            foreach (Jump j in jumps)
            {
                if (j.label != label) continue;
                count++;
                if (j.incident != null) accidents++;
                if (j.landed) maxLandLean = Mathf.Max(maxLandLean, Mathf.Abs(j.landLean));
                maxRollRate = Mathf.Max(maxRollRate, Mathf.Abs(j.takeoffRollRate));
                minAir = Mathf.Min(minAir, j.airTime);
                maxAir = Mathf.Max(maxAir, j.airTime);
            }
            Line($"점프 요약: {label} {count}회 — 사고 {accidents}회, 착지 린 최대 {maxLandLean:0.0}°, " +
                 $"이륙 롤 속도 최대 {maxRollRate:0}°/s, 체공 {minAir:0.00}~{maxAir:0.00}초");
        }
    }

    // 추가 생성(17일차): 이 거리에 걸친 점프 피처 이름. 테이블탑·크레스트를 먼저 찾고(능선 Hill 안에 Crest가 들어 있다),
    // 없으면 아무 피처, 그것도 없으면 "지형"(피처 밖에서 뜬 것)이다. 앞뒤 20 m 여유는 Describe와 같다.
    private string FeatureAt(float distance)
    {
        string any = null;
        foreach (TractionTrackFeature f in track.Features)
        {
            if (distance < f.startDistance - 20f || distance > f.EndDistance + 20f) continue;
            string name = $"{f.kind} {f.startDistance:0} m";
            if (f.kind == TractionFeatureKind.Tabletop || f.kind == TractionFeatureKind.Crest) return name;
            if (any == null) any = name;
        }
        return any ?? "지형";
    }

    // 추가 생성(17일차): 바퀴 하나가 지금 받는 하중(N). 떠 있으면 0.
    private static float WheelLoad(WheelCollider wheel)
    {
        return wheel != null && wheel.GetGroundHit(out WheelHit hit) ? hit.force : 0f;
    }

    // 계획 속도를 따라가도록 스로틀·브레이크를 주고, 중심선을 따라가도록 조향한다.
    private void Drive(float distance, float speed, bool driftLap)
    {
        float[] plan = driftLap ? planDrift : planNormal;
        // 0.5초 뒤 도달할 지점의 계획 속도를 목표로 삼는다 — 제동·가속이 실제로 걸리기까지의 지연만큼 미리 맞춘다.
        float target = plan[IndexAt(distance + Mathf.Max(0f, speed) * 0.5f)];
        // 추가 생성(17일차): 떠 있거나 점프 구간(램프 앞 ~ 착지)이면 브레이크를 잡지 않는다. 공중 제동은 바퀴만 세우고 차체 피치를 흔든다.
        bool airborne = !bike.IsGrounded;
        bool brakeAllowed = !airborne && !noBrake[IndexAt(distance)];
        if (speed > target + 0.5f)
        {
            bike.AutopilotThrottle = 0f;
            // 수정(17일차): 앞에 줄여야 할 코너가 없으면(계획이 최고 속도) 스로틀만 놓는다. 내리막으로 topSpeed를 조금 넘긴 것을
            // 브레이크로 다듬으면 램프 위에서 제동이 걸렸다(파일 머리 주석).
            bool slowingForCorner = target < topSpeed - 0.01f;
            bike.AutopilotBrake = brakeAllowed && slowingForCorner ? Mathf.Clamp01((speed - target) * 0.3f) : 0f;
        }
        else
        {
            bike.AutopilotBrake = 0f;
            bike.AutopilotThrottle = Mathf.Clamp01((target - speed) * 0.5f);
        }

        // 수정(17일차): 공중에서는 핸들을 곧게 둔다. 옛 조향은 공중에서 틀어진 헤딩을 쫓아 조향을 1.0까지 채운 채 착지했다
        // (6랩: 공중 헤딩 30°, 조향 1.0으로 착지해 린 −41°). 땅에서는 중심선을 따라간다(SteerToCenterline).
        bike.AutopilotSteer = airborne ? 0f : SteerToCenterline(distance, speed);
        // 추가 생성(18일차): 떠 있는 동안은 횡가속도를 재지 않는다. 착지 순간의 속도 변화가 횡가속도로 읽히지 않게 다시 시작한다.
        if (airborne) hasPrevVelocity = false;

        bike.AutopilotDrift = driftLap && speed > 5f && radius[IndexAt(distance)] < driftRadius;
    }

    // 추가 생성(17일차): 중심선을 따라가는 조향. 원하는 횡가속도(오른쪽 +, m/s²)를 두 부분으로 만든다.
    // (1) 피드포워드: 앞으로 curvaturePreview초 뒤 지점의 곡률 κ로 v²κ — 코너가 요구하는 만큼 미리 눕는다.
    // (2) 피드백: 중심선에서 벗어난 거리 e와 벗어나는 속도 ė(둘 다 왼쪽 +)로 ω²·e + 2ζω·ė — 질량-스프링-댐퍼처럼 돌아온다.
    // ė는 차체가 향한 방향이 아니라 실제 속도에서 읽는다. 린이 있는 채로 램프에서 피치가 들리면 차체 방향의 수평 성분이
    // 몇 도 돌아가 보여서(옛 기록의 램프 위 헤딩 0→5°), 그것을 헤딩 오차로 읽으면 조향이 튄다.
    private float SteerToCenterline(float distance, float speed)
    {
        int n = centerline.Count;
        int i = IndexAt(distance);
        // 진행 방향은 앞뒤 8 m 현으로 잡는다. 이웃 샘플 두 개로 잡으면 샘플 간격의 잔떨림이 그대로 조향에 들어간다.
        Vector3 tangent = centerline[(i + chordSamples) % n] - centerline[(i - chordSamples + n) % n];
        tangent.y = 0f;
        if (tangent.sqrMagnitude < 0.0001f) return 0f;
        tangent.Normalize();
        // 왼손 좌표계에서 Cross(진행 방향, 위) = 왼쪽(TractionRideTrace.SideOf와 같다).
        Vector3 left = Vector3.Cross(tangent, Vector3.up);
        Vector3 toBike = body.position - centerline[i];
        toBike.y = 0f;
        Vector3 velocity = body.linearVelocity;
        velocity.y = 0f;
        float offset = Vector3.Dot(toBike, left);
        float offsetRate = Vector3.Dot(velocity, left);

        float v = Mathf.Max(0f, speed);
        float feedForward = v * v * curvature[IndexAt(distance + v * curvaturePreview)];

        // 추가 생성(18일차): 중심선에 대한 횡가속도(왼쪽 +, m/s²) = 바이크 실제 가속도의 왼쪽 성분 + κ·v·(진행 방향 속도).
        // 둘째 항은 중심선이 휘면서 "왼쪽" 방향 자체가 돌아가는 몫이다 — 코너를 완벽히 따라가면 두 항이 지워져 0이 된다.
        // 물리 스텝마다 속도 차이로 재니 노면 충격이 그대로 들어와서 0.1초 저역 필터를 건다.
        if (hasPrevVelocity)
        {
            float dt = Time.fixedDeltaTime;
            float raw = Vector3.Dot((velocity - prevVelocity) / dt, left)
                        + curvature[i] * v * Vector3.Dot(velocity, tangent);
            relativeLateralAccel = Mathf.Lerp(relativeLateralAccel, raw, 1f - Mathf.Exp(-dt / 0.1f));
        }
        else
        {
            relativeLateralAccel = 0f;
        }
        prevVelocity = velocity;
        hasPrevVelocity = true;

        // 추가 생성(18일차): 지연 보상. 조향을 바꿔도 린이 목표를 따라가기까지 약 steerLagCompensation초가 걸려서, 그동안 바이크는
        // 지금의 횡가속도로 계속 움직인다. 그래서 그만큼 뒤의 벗어난 거리·속도를 예측해 PD에 넣는다(지연이 있는 대상에 거는 예측 보상).
        // 이것이 없으면 코너 출구에서 이미 24° 누운 채 중심선 쪽으로 계속 돌아 헤딩이 3~4° 넘어가고, 그걸 세우느라 반대쪽으로
        // 10~13° 눕는 S자가 생겼다(LapTrace_20261120_222851, 직선 큰 린 23회 모두 코너 출구).
        float lag = steerLagCompensation;
        float predictedOffset = offset + offsetRate * lag + 0.5f * relativeLateralAccel * lag * lag;
        float predictedRate = offsetRate + relativeLateralAccel * lag;
        // 수정(18일차): 지금 값 대신 예측 값으로 PD를 계산한다. steerLagCompensation = 0이면 예전과 같다.
        float correction = steerFrequency * steerFrequency * predictedOffset + 2f * steerDamping * steerFrequency * predictedRate;

        // 조향 1.0이 내는 횡가속도. 드리프트를 누르는 동안은 린 한계가 올라가 같은 조향으로 더 돈다(MaxCorneringLean이 반영한다).
        float perSteer = Physics.gravity.magnitude * Mathf.Tan(bike.MaxCorneringLean * Mathf.Deg2Rad);
        float correctionSteer = Mathf.Clamp(correction / perSteer, -maxCorrectionSteer, maxCorrectionSteer);
        return Mathf.Clamp(feedForward / perSteer + correctionSteer, -1f, 1f);
    }

    // 사고 뒤 처리: 넘어졌으면 1초 기다렸다가(실제로 쓰러지는 걸 로그 시점에 남기려고) 마지막 정상 지점 뒤로 리스폰한다.
    private IEnumerator Recover(bool fell)
    {
        bike.AutopilotThrottle = 0f;
        bike.AutopilotBrake = 0f;
        bike.AutopilotDrift = false;
        hasPrevVelocity = false; // 추가 생성(18일차): 리스폰으로 옮겨진 속도 차이를 횡가속도로 읽지 않게 한다.
        if (fell) yield return new WaitForSeconds(1f);
        director.Respawn();
        // 리스폰 직후 한 스텝은 레이스 디렉터의 최근접 지점이 비어 있다(-1). 다음 스텝부터 거리를 읽는다.
        yield return new WaitForFixedUpdate();
    }

    // 추가 생성(14일차): 사고 연출이 시작해서 끝날(리스폰할) 때까지 기다린다. 자동 주행 입력은 꺼 둔다.
    // 넘어짐은 같은 물리 스텝에 연출이 아직 시작 전일 수 있어서 시작부터 기다린다. 10초(게임 시간) 안에 끝나지 않으면
    // (예: 플레이어가 타고 있지 않아 연출이 안 붙음) 예전처럼 직접 되돌린다.
    private IEnumerator WaitForCrash()
    {
        bike.AutopilotThrottle = 0f;
        bike.AutopilotBrake = 0f;
        bike.AutopilotDrift = false;
        float limit = Time.time + 10f;
        while (!crash.IsCrashing && Time.time < limit) yield return new WaitForFixedUpdate();
        while (crash.IsCrashing && Time.time < limit) yield return new WaitForFixedUpdate();
        if (Time.time >= limit) yield return Recover(true);
        // 리스폰 직후 한 스텝은 레이스 디렉터의 최근접 지점이 비어 있다(Recover와 같은 이유).
        yield return new WaitForFixedUpdate();
    }

    // 중심선 누적 거리·코너 반경·두 가지 속도 계획을 만든다.
    // 수정(14일차): 중심선 샘플·누적 거리·반경과 코너 방향(turnSign)은 TractionRideTrace 생성자가 만든다. 여기서는 그 배열을
    // 받아 속도 계획만 세운다 — 기록과 계획이 같은 거리 좌표를 쓰게 하려는 것이다.
    private void BuildPlan()
    {
        // 수정(17일차): traceRanges에 트랙의 점프 피처 구간을 더해서 넘긴다(필드 주석). 거리 0 아래로는 자른다 — 결승선 직후
        // 피처라면 앞쪽 몇십 m가 빠지지만, 지금 두 코스 모두 점프 피처가 결승선에서 100 m 넘게 떨어져 있다.
        // 구간 계산은 직접 주행 기록기와 같이 쓰도록 TractionRideTrace.JumpRanges에 있다.
        List<Vector2> ranges = new List<Vector2>(traceRanges);
        if (traceJumpFeatures) ranges.AddRange(TractionRideTrace.JumpRanges(track, jumpTraceBefore, jumpTraceAfter));
        trace = new TractionRideTrace(track, bike, ranges.ToArray(), preTriggerSeconds);
        List<Vector3> line = trace.Centerline;
        cumulative = trace.Cumulative;
        radius = trace.Radius;
        total = trace.Total;
        centerline = line; // 추가 생성(17일차)

        BuildCurvature(); // 추가 생성(17일차)
        BuildJumpZones(); // 추가 생성(17일차)

        // 수정(17일차): 드리프트 린은 드리프트를 실제로 누르는 코너에만 쓴다(SpeedPlan 주석).
        planNormal = SpeedPlan(line, bike.MaxCorneringLean, bike.MaxCorneringLean);
        planDrift = SpeedPlan(line, bike.MaxCorneringLean, bike.DriftLeanLimit);
    }

    // 추가 생성(17일차): 샘플별 부호 있는 곡률(1/m, + = 오른쪽으로 도는 코너). 반경(trace.Radius)은 부호가 없어서 조향의
    // 피드포워드에 못 쓴다. 반경·코너 방향과 같은 8 m 현으로 앞뒤 방향의 각도 차를 재고, 두 현 길이의 평균으로 나눈다.
    private void BuildCurvature()
    {
        int n = centerline.Count;
        curvature = new float[n];
        chordSamples = Mathf.Max(1, Mathf.RoundToInt(8f / Mathf.Max(0.01f, total / n)));
        for (int i = 0; i < n; i++)
        {
            Vector3 a = centerline[i] - centerline[(i - chordSamples + n) % n];
            Vector3 b = centerline[(i + chordSamples) % n] - centerline[i];
            a.y = 0f;
            b.y = 0f;
            float arc = 0.5f * (a.magnitude + b.magnitude);
            // Vector3.SignedAngle은 위에서 봐서 시계 방향(오른쪽으로 도는 것)이 양수다.
            curvature[i] = arc > 0.01f ? Vector3.SignedAngle(a, b, Vector3.up) * Mathf.Deg2Rad / arc : 0f;
        }
    }

    // 추가 생성(17일차): 브레이크를 잡지 않는 점프 구간(Tabletop·Crest 시작 jumpNoBrakeBefore m 앞 ~ 피처 끝)과 그 구간에서
    // 지킬 최소 속도. 테이블탑은 램프 발치에서 √(넘김 속도² + 2·g·높이) × 여유가 있어야 테이블을 넘긴다 — 꼭대기에서의
    // 넘김 속도(TractionTrackProfile.TabletopClearSpeed)에 오르며 잃는 만큼을 더한 것이다. 크레스트는 넘을 거리가 없어 0이다.
    // 지금 두 코스 모두 점프 피처가 결승선에서 100 m 넘게 떨어져 있어서 구간이 결승선을 넘어 감기는 경우는 다루지 않는다.
    private void BuildJumpZones()
    {
        int n = centerline.Count;
        noBrake = new bool[n];
        jumpFloor = new float[n];
        foreach (TractionTrackFeature f in track.Features)
        {
            if (f.kind != TractionFeatureKind.Tabletop && f.kind != TractionFeatureKind.Crest) continue;
            float start = f.startDistance - jumpNoBrakeBefore;
            float floor = 0f;
            if (f.kind == TractionFeatureKind.Tabletop)
            {
                float clear = TractionTrackProfile.TabletopClearSpeed(f);
                floor = tabletopSpeedMargin * Mathf.Sqrt(clear * clear + 2f * TractionTrackProfile.Gravity * f.height);
            }
            for (int i = 0; i < n; i++)
            {
                if (cumulative[i] < start || cumulative[i] > f.EndDistance) continue;
                noBrake[i] = true;
                jumpFloor[i] = Mathf.Max(jumpFloor[i], floor);
            }
        }
    }

    // 코너 속도 한계 v = 여유 × √(g·r·tan 린)을 깔고, 뒤에서 앞으로 거꾸로 훑으며 v[i] ≤ √(v[i+1]² + 2·a·ds)로 잘라
    // 제동 구간을 만든다. 폐루프라 결승선 너머의 코너가 출발 직후에 영향을 주도록 두 번 돈다.
    // 수정(17일차): 두 가지를 고쳤다.
    // (1) 점프 구간 안에서는 감속하지 않으므로 v[i] ≤ max(v[i+1], 그 구간 최소 속도)로 출구 속도를 그대로 넘겨받는다. 그러면 착지 뒤
    //     코너 때문에 줄여야 할 속도는 램프 앞에서 줄이게 된다. 다만 테이블을 못 넘길 만큼은 줄이지 않는다 — 그 차이는 착지 뒤에 세게 잡는다.
    // (2) 드리프트 린(driftLean)은 드리프트를 누르는 코너(driftRadius 미만)에만 쓰고, 나머지는 보통 린(lean)으로 잡는다. 예전에는
    //     드리프트 랩의 모든 코너를 드리프트 린으로 계획했는데, Drive는 driftRadius 이상 코너에서 드리프트를 누르지 않는다.
    //     지금 값(150 m)에서는 그 코너들이 어차피 topSpeed에 걸려 결과가 같지만, driftRadius를 줄이면 린 한계를 넘는 계획이 된다.
    private float[] SpeedPlan(List<Vector3> line, float leanDegrees, float driftLeanDegrees)
    {
        int n = line.Count;
        float g = Physics.gravity.magnitude;
        float tanLean = Mathf.Tan(leanDegrees * Mathf.Deg2Rad);
        float tanDrift = Mathf.Tan(driftLeanDegrees * Mathf.Deg2Rad);
        float[] v = new float[n];
        for (int i = 0; i < n; i++)
        {
            float tan = radius[i] < driftRadius ? tanDrift : tanLean; // 수정(17일차)
            float corner = float.IsInfinity(radius[i]) ? topSpeed : cornerMargin * Mathf.Sqrt(g * radius[i] * tan);
            v[i] = Mathf.Min(topSpeed, corner);
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                int j = (i + 1) % n;
                float ds = Vector3.Distance(line[i], line[j]);
                // 수정(17일차): 점프 구간은 감속 없이 출구 속도를 넘겨받는다(위 주석 (1)).
                float reachable = noBrake[i] ? Mathf.Max(v[j], jumpFloor[i]) : Mathf.Sqrt(v[j] * v[j] + 2f * planDeceleration * ds);
                v[i] = Mathf.Min(v[i], reachable);
            }
        }
        return v;
    }

    // 수정(14일차): 본문을 TractionRideTrace로 옮겼다. 직접 주행 기록기도 같은 거리 → 샘플 변환을 쓴다.
    private int IndexAt(float distance) => trace.IndexAt(distance);

    // 사고 위치를 사람이 찾을 수 있게: 중심선 거리 + 그 지점의 코너 반경 + 걸쳐 있는 피처.
    // 수정(14일차): 본문을 TractionRideTrace로 옮겼다. 직접 주행 기록의 요약 줄도 같은 형식으로 위치를 적는다.
    private string Describe(float distance) => trace.Describe(distance);

    // 추가 생성: 벽 접근 한 번을 한 줄로. 위치는 접근이 시작된 지점 — 밀려 나가기 시작한 코너를 찾으려는 것이다.
    private void LogWallApproach(int lap, float start, float entryKmh, float peakOffset, float peakLean, bool drift)
    {
        Line($"벽 접근: {lap}랩 @ {Describe(start)} (진입 {entryKmh:0} km/h, 중심선에서 최대 {peakOffset:0.0} m, " +
             $"최대 린 {peakLean:0.0}°{(drift ? ", 드리프트 중" : "")})");
    }

    // 수정(14일차): 물리 스텝 하나를 CSV 한 줄로 남기던 Trace와 바퀴 접지 5칸(WheelColumns)은 주석까지 그대로
    // TractionRideTrace.Record / WheelColumns로 옮겼다. 직접 주행 기록기와 같은 코드를 쓰려는 것이다.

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
            trace.Save(tracePath); // 수정(14일차): 기록 버퍼가 TractionRideTrace로 옮겨 갔다.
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
