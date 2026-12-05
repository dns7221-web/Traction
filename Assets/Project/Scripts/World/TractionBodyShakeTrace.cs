using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// 추가 생성(17일차): 평지에서 직진할 때 차체가 위아래로 "톡톡" 튀는 잔진동을 숫자로 잰다.
//
// 16일차 머리카락 기록(HairTrace.csv)에도 바이크 위아래 가속도 열이 있었지만, LateUpdate에서 "물리 스텝 한 번의 속도 변화"를
// 렌더 프레임 시간(약 6 ms)으로 나눠서 실제보다 약 3배 크게 찍혔고, 물리 스텝이 없던 프레임은 0이 섞였다. 그래서 이 기록기는
// FixedUpdate에서 물리 스텝 시간(0.02초)으로 나눈다.
//
// 재는 것(직진 조건을 만족하는 스텝만 — 속도 minSpeed 이상, 좌우 기울기 maxLean 미만, 두 바퀴 모두 접지, 착지 뒤 settleSeconds 지남):
// (요약 아래에 직진 구간별 줄도 남긴다 — 깔기 전/후는 같은 장소 구간끼리 비교한다)
// - 차체 위아래 가속도: 제곱평균(rms)·최대, 1초당 '톡'(tapAccel 넘는 스텝) 횟수. 눈에 보이는 "톡톡"에 가장 가까운 숫자.
// - 바퀴가 밟은 면의 높이 잡음: 바퀴 접지점 높이의 2차 차분(이웃 세 스텝 y[i+1] − 2·y[i] + y[i−1])의 rms(mm).
//   매끈한 언덕이면 곡률 때문에 1 mm 안팎만 남고, 노면이 1 m마다 꺾이면 커진다. 원인이 "노면"인지 "서스펜션"인지 가르는 열.
// - 바퀴 하중(WheelHit.force)의 표준편차: 노면 잡음이 댐퍼를 거쳐 차체로 들어가는 크기.
// - 노면 메시를 밟은 비율: 노면 메시(TractionRoadSurface)를 깔기 전/후를 같은 기록으로 비교하려고 남긴다.
//
// 실행: Tools → Traction → 측정·기록 → Record Body Shake. Play 전에 누르면 Play에 들어가며 스스로 붙고, Play 중에 누르면 바로 붙는다.
// 직진 구간을 recordSeconds초 모으면 Logs/BodyShake_<시각>.csv와 Logs/BodyShakeHistory.txt(한 줄 요약)에 남기고 스스로 없어진다.
// 그 전에 Play를 끄면 모인 만큼(1초 이상일 때) 저장한다.
public class TractionBodyShakeTrace : MonoBehaviour
{
    private const string SessionKey = "Traction.BodyShakeTrace.Pending";
    private const int MaxSamples = 30000; // 50 Hz로 10분. 직진을 오래 안 해도 메모리가 끝없이 늘지 않게 막는다.

    [Tooltip("이 속도(m/s)보다 빠를 때만 잰다. 15 m/s = 54 km/h. 잔진동은 빠를수록 커지므로 저속은 섞지 않는다.")]
    [SerializeField] private float minSpeed = 15f;
    [Tooltip("좌우 기울기가 이 각도(°)보다 작을 때만 잰다 — 직진만 본다. 코너에서는 원심력 때문에 하중이 원래 변한다.")]
    [SerializeField] private float maxLean = 8f;
    [Tooltip("조건에 맞는 스텝이 이만큼(초) 모이면 저장하고 끝낸다.")]
    [SerializeField] private float recordSeconds = 8f;
    [Tooltip("위아래 가속도가 이 값(m/s²)을 넘는 스텝을 '톡' 한 번으로 센다. 4 m/s² ≈ 0.4g.")]
    [SerializeField] private float tapAccel = 4f;
    [Tooltip("한 물리 스텝에 이 거리(m) 넘게 옮겨지면 리스폰(T·F5·크래쉬)으로 보고 그 스텝은 버린다. 40 m/s여도 한 스텝에 0.8 m다.")]
    [SerializeField] private float teleportDistance = 2f;
    // 추가 생성(17일차): 첫 깐 뒤 측정에서 크레스트 점프 착지 충격(258 m/s² 한 스텝)과 그 뒤 출렁임이 "직진"으로 섞여 요약 rms가 14로 튀었다.
    // 착지 출렁임은 노면 잔진동이 아니라 서스펜션의 정상 반응이므로 뺀다.
    [Tooltip("바퀴 하나라도 떴다가 내려오면 이 시간(초) 동안은 착지 출렁임으로 보고 재지 않는다.")]
    [SerializeField] private float settleSeconds = 1f;

    // 물리 스텝 하나의 기록.
    private struct Sample
    {
        public float time, speed, lean, accelUp;
        public float frontY, rearY, frontLoad, rearLoad;
        public bool frontOnRoad, rearOnRoad; // 노면 메시를 밟았으면 true, 지형이면 false
        public bool valid;                   // 직진 조건을 만족했나
    }

    private readonly List<Sample> samples = new List<Sample>();
    private TractionBikeController bike;
    private Rigidbody body;
    private WheelCollider frontWheel, rearWheel;
    private Vector3 lastVelocity, lastPosition;
    private bool hasLast;
    private bool recording;
    private float validSeconds;
    private bool saved;
    private string runStamp;
    private float lastAirTime = float.NegativeInfinity; // 추가 생성(17일차): 마지막으로 바퀴가 뜬 시각

#if UNITY_EDITOR
    // 메뉴(TractionLapTestMenu)에서 부른다. Play 중이면 바로 붙이고, 아니면 표시를 남기고 Play에 들어간다.
    // SessionState는 Play 진입 때의 도메인 리로드에도 남아서 정적 변수 대신 쓴다(TractionRideRecorder와 같은 방식).
    public static void RequestRun()
    {
        if (UnityEditor.EditorApplication.isPlaying)
        {
            Spawn();
            return;
        }
        UnityEditor.SessionState.SetBool(SessionKey, true);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    // 씬 로드 직후 표시가 있으면 기록기를 붙인다. 평소 Play에서는 붙지 않는다 — 측정용 오브젝트가 씬 파일에 섞이지 않게.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootFromMenu()
    {
        if (!UnityEditor.SessionState.GetBool(SessionKey, false)) return;
        UnityEditor.SessionState.SetBool(SessionKey, false);
        Spawn();
    }
#endif

    // 기록기 오브젝트를 하나만 띄운다. 메뉴를 두 번 눌러도 기록이 겹치지 않게 이미 있으면 그대로 둔다.
    private static void Spawn()
    {
        if (FindFirstObjectByType<TractionBodyShakeTrace>() != null)
        {
            Debug.Log("[BodyShake] 이미 기록 중이다.");
            return;
        }
        new GameObject("TractionBodyShakeTrace (auto)").AddComponent<TractionBodyShakeTrace>();
    }

    private IEnumerator Start()
    {
        // 레이스 디렉터가 스타트 라인 배치와 자동 탑승을 끝낼 때까지 기다린다(완주 테스트·직접 주행 기록과 같은 이유).
        yield return new WaitForSeconds(1.5f);

        bike = FindFirstObjectByType<TractionBikeController>();
        body = bike != null ? bike.GetComponent<Rigidbody>() : null;
        if (bike == null || body == null || bike.FrontWheel == null || bike.RearWheel == null)
        {
            Debug.LogError("[BodyShake] 바이크(TractionBikeController·Rigidbody·바퀴 둘)를 찾지 못해 기록하지 않는다.");
            Destroy(gameObject);
            yield break;
        }
        frontWheel = bike.FrontWheel;
        rearWheel = bike.RearWheel;
        runStamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        recording = true;
        Debug.Log($"[BodyShake] 기록 시작 — {minSpeed * 3.6f:0} km/h 넘게, 기울기 {maxLean:0}° 안으로 직진을 {recordSeconds:0}초 모으면 저장한다.");
    }

    // 물리 스텝마다 한 줄. 가속도는 "직전 스텝과의 속도 차 / 물리 스텝 시간"이다 — 렌더 프레임이 아니라 물리 스텝 단위로 재야
    // 스텝 사이에 생기는 튐을 정확한 크기로 볼 수 있다.
    private void FixedUpdate()
    {
        if (!recording || saved || body == null) return;

        Vector3 velocity = body.linearVelocity;
        Vector3 position = body.position;
        if (!hasLast || (position - lastPosition).sqrMagnitude > teleportDistance * teleportDistance)
        {
            // 첫 스텝이거나 리스폰으로 옮겨졌으면 속도 차가 의미 없으므로 기준만 잡고 넘어간다.
            lastVelocity = velocity;
            lastPosition = position;
            hasLast = true;
            return;
        }

        Sample s = new Sample();
        s.time = Time.time;
        s.speed = velocity.magnitude;
        s.accelUp = (velocity.y - lastVelocity.y) / Time.fixedDeltaTime;
        // 좌우 기울기: 차체 오른쪽 축이 월드 위로 얼마나 들렸나. 똑바로 서 있으면 0°.
        s.lean = Mathf.Asin(Mathf.Clamp(Vector3.Dot(bike.transform.right, Vector3.up), -1f, 1f)) * Mathf.Rad2Deg;

        bool frontGrounded = frontWheel.GetGroundHit(out WheelHit frontHit);
        bool rearGrounded = rearWheel.GetGroundHit(out WheelHit rearHit);
        if (frontGrounded)
        {
            s.frontY = frontHit.point.y;
            s.frontLoad = frontHit.force;
            s.frontOnRoad = frontHit.collider != null && frontHit.collider.TryGetComponent(out TractionRoadSurface _);
        }
        if (rearGrounded)
        {
            s.rearY = rearHit.point.y;
            s.rearLoad = rearHit.force;
            s.rearOnRoad = rearHit.collider != null && rearHit.collider.TryGetComponent(out TractionRoadSurface _);
        }
        // 수정(17일차): 착지 뒤 settleSeconds 동안은 빼는 조건을 더했다(필드 주석).
        if (!frontGrounded || !rearGrounded) lastAirTime = s.time;
        bool settled = s.time - lastAirTime >= settleSeconds;
        s.valid = frontGrounded && rearGrounded && settled && s.speed > minSpeed && Mathf.Abs(s.lean) < maxLean;

        if (samples.Count < MaxSamples) samples.Add(s);
        lastVelocity = velocity;
        lastPosition = position;

        if (s.valid) validSeconds += Time.fixedDeltaTime;
        if (validSeconds >= recordSeconds)
        {
            Save(false);
            Destroy(gameObject);
        }
    }

    // Play를 끄면 오브젝트가 꺼지면서 여기로 온다. 1초도 못 모았으면 비교할 만한 숫자가 아니라 버린다.
    private void OnDisable()
    {
        if (!saved && recording && validSeconds >= 1f) Save(true);
    }

    // CSV 전체와 한 줄 요약을 남긴다.
    private void Save(bool partial)
    {
        if (saved) return;
        saved = true;

        // --- 요약 계산 ---
        int validCount = 0, taps = 0;
        double accelSq = 0, speedSum = 0;
        float accelMax = 0f;
        int wheelSamples = 0, roadHits = 0;
        double frontLoadSum = 0, frontLoadSq = 0, rearLoadSum = 0, rearLoadSq = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            Sample s = samples[i];
            if (!s.valid) continue;
            validCount++;
            accelSq += s.accelUp * s.accelUp;
            accelMax = Mathf.Max(accelMax, Mathf.Abs(s.accelUp));
            if (Mathf.Abs(s.accelUp) > tapAccel) taps++;
            speedSum += s.speed;
            wheelSamples += 2;
            if (s.frontOnRoad) roadHits++;
            if (s.rearOnRoad) roadHits++;
            frontLoadSum += s.frontLoad; frontLoadSq += s.frontLoad * s.frontLoad;
            rearLoadSum += s.rearLoad; rearLoadSq += s.rearLoad * s.rearLoad;
        }
        if (validCount == 0) return;

        float accelRms = (float)System.Math.Sqrt(accelSq / validCount);
        float tapsPerSecond = taps / Mathf.Max(0.01f, validSeconds);
        float meanKmh = (float)(speedSum / validCount) * 3.6f;
        float roadShare = wheelSamples > 0 ? 100f * roadHits / wheelSamples : 0f;
        float frontLoadStd = StdDev(frontLoadSum, frontLoadSq, validCount);
        float rearLoadStd = StdDev(rearLoadSum, rearLoadSq, validCount);
        float frontRoughMm = ContactRoughness(true) * 1000f;
        float rearRoughMm = ContactRoughness(false) * 1000f;

        string summary = string.Format(CultureInfo.InvariantCulture,
            "직진 {0:0.0}초(평균 {1:0} km/h){2}: 차체 위아래 가속도 rms {3:0.00} m/s², 최대 {4:0.0}, '톡'(>{5:0} m/s²) {6:0.0}회/초 | " +
            "접지면 높이 잡음(2차 차분 rms) 앞 {7:0.0} mm·뒤 {8:0.0} mm | 하중 표준편차 앞 {9:0} N·뒤 {10:0} N | 노면 메시 밟음 {11:0}%",
            validSeconds, meanKmh, partial ? " (Play 종료로 중간 저장)" : "", accelRms, accelMax, tapAccel, tapsPerSecond,
            frontRoughMm, rearRoughMm, frontLoadStd, rearLoadStd, roadShare);
        // 추가 생성(17일차): 직진 구간별 줄. 전체 요약에는 크레스트 꼭대기·골 바닥처럼 일부러 만든 피처의 하중 변화가 섞이므로,
        // 노면 메시를 깔기 전/후는 "같은 높이(같은 장소)·같은 속도" 구간끼리 비교한다.
        summary += RunBreakdown();

        // --- 파일 ---
        string logs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs"));
        Directory.CreateDirectory(logs);
        string csvPath = Path.Combine(logs, $"BodyShake_{runStamp}.csv");
        StringBuilder csv = new StringBuilder("t,kmh,lean_deg,accel_up,front_y,rear_y,front_load_n,rear_load_n,front_on_road,rear_on_road,valid\n");
        foreach (Sample s in samples)
        {
            csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0:0.000},{1:0.0},{2:0.0},{3:0.00},{4:0.0000},{5:0.0000},{6:0},{7:0},{8},{9},{10}",
                s.time, s.speed * 3.6f, s.lean, s.accelUp, s.frontY, s.rearY, s.frontLoad, s.rearLoad,
                s.frontOnRoad ? 1 : 0, s.rearOnRoad ? 1 : 0, s.valid ? 1 : 0));
        }
        File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(true));
        // 이력 파일은 덧붙이기라 BOM은 파일이 처음 만들어질 때 한 번만 들어간다.
        File.AppendAllText(Path.Combine(logs, "BodyShakeHistory.txt"),
            $"{runStamp}  {summary}{System.Environment.NewLine}", new UTF8Encoding(true));
        Debug.Log($"[BodyShake] {summary}\n저장 — {csvPath}");
    }

    // 바퀴 접지점 높이의 2차 차분 rms(m). 이웃한 세 스텝이 모두 직진 조건을 만족할 때만 쓴다 — 중간에 끊기면 차분이 거짓으로 커진다.
    // 경사가 일정한 오르막은 2차 차분이 0이라 언덕 자체는 잡히지 않고, 경사가 짧은 간격으로 바뀌는 "꺾임"만 남는다.
    private float ContactRoughness(bool front)
    {
        double sum = 0;
        int count = 0;
        for (int i = 1; i + 1 < samples.Count; i++)
        {
            if (!samples[i - 1].valid || !samples[i].valid || !samples[i + 1].valid) continue;
            float a = front ? samples[i - 1].frontY : samples[i - 1].rearY;
            float b = front ? samples[i].frontY : samples[i].rearY;
            float c = front ? samples[i + 1].frontY : samples[i + 1].rearY;
            float d2 = c - 2f * b + a;
            sum += d2 * d2;
            count++;
        }
        return count > 0 ? (float)System.Math.Sqrt(sum / count) : 0f;
    }

    // 추가 생성(17일차): 직진 조건이 끊기지 않고 0.5초 넘게 이어진 구간마다 한 줄씩 만든다.
    // 높이(앞바퀴 접지점 Y)는 장소를 가리키는 표시 — 같은 출발 직선은 매번 같은 높이에서 시작한다.
    private string RunBreakdown()
    {
        StringBuilder text = new StringBuilder();
        int start = -1;
        for (int i = 0; i <= samples.Count; i++)
        {
            bool valid = i < samples.Count && samples[i].valid;
            if (valid && start < 0) start = i;
            if (valid || start < 0) continue;

            int count = i - start;
            if (count >= 25)
            {
                double accelSq = 0, speedSum = 0;
                float accelMax = 0f;
                int taps = 0;
                for (int k = start; k < i; k++)
                {
                    float a = samples[k].accelUp;
                    accelSq += a * a;
                    accelMax = Mathf.Max(accelMax, Mathf.Abs(a));
                    if (Mathf.Abs(a) > tapAccel) taps++;
                    speedSum += samples[k].speed;
                }
                float seconds = count * Time.fixedDeltaTime;
                text.Append(string.Format(CultureInfo.InvariantCulture,
                    "{0}    구간 {1:0.0}초({2:0} km/h, 높이 {3:0.0} m에서 시작): rms {4:0.00} m/s², 최대 {5:0.0}, '톡' {6:0.0}회/초",
                    System.Environment.NewLine, seconds, speedSum / count * 3.6, samples[start].frontY,
                    System.Math.Sqrt(accelSq / count), accelMax, taps / seconds));
            }
            start = -1;
        }
        return text.ToString();
    }

    // 합과 제곱합으로 표준편차를 낸다. 샘플을 한 번만 훑으려고 이렇게 했다.
    private static float StdDev(double sum, double sumSq, int count)
    {
        if (count < 2) return 0f;
        double mean = sum / count;
        double variance = sumSq / count - mean * mean;
        return variance > 0 ? (float)System.Math.Sqrt(variance) : 0f;
    }
}
