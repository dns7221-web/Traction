using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;

// 추가 생성: 트랙 피처마다 바이크를 정해진 속도로 진입시켜 물리 반응을 측정하는 자동 시험 도구.
//
// 왜 필요한가: 사람이 몰면 진입 속도와 라인이 매번 달라서 "크레스트에서 101 km/h부터 뜬다" 같은
// 예측이 맞는지 판정할 수 없다. 같은 조건을 기계적으로 반복해야 측정끼리, 그리고 예측과 비교가 된다.
//
// 동작: Play를 누르면 피처마다 entrySpeedsKmh의 속도로 한 번씩(기본 3회) 달린다. 피처 runUp m 앞에
// 세우고 목표 속도를 준 뒤, 중심선 앞쪽 점을 향해 조향하며 피처를 지나간다. 결과는 콘솔과
// 프로젝트 폴더의 Logs/PhysicsProbe.csv에 남는다. 평소 주행·녹화 때는 이 컴포넌트를 꺼둘 것.
public class TractionPhysicsProbe : MonoBehaviour
{
    [Header("참조 (비워두면 자동으로 찾는다)")]
    [SerializeField] private TractionTrackPath track;
    [SerializeField] private TractionRaceDirector director;
    [SerializeField] private TractionBikeController bike;

    [Header("시험 조건")]
    [Tooltip("진입 속도(km/h). 피처마다 이 속도들로 한 번씩 달린다.")]
    [SerializeField] private float[] entrySpeedsKmh = { 80f, 95f, 108f };
    [Tooltip("피처 시작 몇 m 앞에서 출발할지. 자세가 안정되고 속도가 맞춰질 여유.")]
    [SerializeField] private float runUp = 80f;
    [Tooltip("조향 목표점을 중심선 몇 m 앞에 잡을지. 짧으면 지그재그, 길면 코너 안쪽을 자른다.")]
    [SerializeField] private float lookAhead = 15f;
    [Tooltip("목표점과의 각도(도)당 조향 입력.")]
    [SerializeField] private float steerGain = 0.05f;
    [SerializeField] private float timeoutSeconds = 25f;
    // 피처가 끝난 뒤에도 이만큼 더 측정한다 — 점프 착지가 피처 끝 근처에서 일어난다.
    private const float MeasureTail = 20f;

    private Rigidbody body;
    private TractionBikeBalance balance;
    private readonly StringBuilder csv = new StringBuilder();

    private IEnumerator Start()
    {
        if (track == null) track = FindFirstObjectByType<TractionTrackPath>();
        if (director == null) director = FindFirstObjectByType<TractionRaceDirector>();
        if (bike == null) bike = FindFirstObjectByType<TractionBikeController>();
        if (track == null || director == null || bike == null)
        {
            Debug.LogError("[Probe] 트랙 / 레이스 디렉터 / 바이크 중 하나가 씬에 없다.");
            yield break;
        }

        body = bike.GetComponent<Rigidbody>();
        balance = bike.GetComponent<TractionBikeBalance>();

        // 바이크의 SnapToGround와 레이스 디렉터의 첫 위치 계산이 끝나길 기다린다.
        yield return new WaitForSeconds(1f);

        // 수정: mid_load_g 열 추가 — 피처 한가운데 구간의 평균 하중(아래 RunTrial 주석 참고).
        csv.AppendLine("feature,start_m,entry_kmh,prediction,airtime_s,longest_air_s,liftoff_kmh,air_distance_m,max_load_g,mid_load_g,min_travel,climb_m,speed_top_kmh,exit_kmh,fell");
        bike.AutopilotActive = true;

        foreach (TractionTrackFeature f in track.Features)
        {
            foreach (float kmh in entrySpeedsKmh)
            {
                yield return RunTrial(f, kmh / 3.6f);
            }
        }

        bike.AutopilotActive = false;
        bike.AutopilotThrottle = 0f;
        bike.AutopilotSteer = 0f;

        Debug.Log($"[Probe] 측정 완료 — {SaveCsv()}");
        director.RestartFromStart();
    }

    private IEnumerator RunTrial(TractionTrackFeature f, float entrySpeed)
    {
        director.PlaceAtDistance(f.startDistance - runUp);
        yield return new WaitForFixedUpdate();
        // 출발 속도를 직접 준다. 정지 상태에서 가속하면 runUp 안에 목표 속도에 못 미칠 수 있다.
        body.linearVelocity = bike.transform.forward * entrySpeed;

        float total = director.TotalLength;
        float g = TractionTrackProfile.Gravity;
        float time = 0f;

        // 하중 기준값: 출발 직후 평지에서의 평균 하중. 측정 하중을 이걸로 나눠 g 배수로 만든다.
        float baselineSum = 0f;
        int baselineCount = 0;

        float entryKmh = -1f, liftoffKmh = -1f, exitKmh = 0f;
        float airtime = 0f, longestAir = 0f, airDistance = 0f, airStart = 0f;
        float maxLoad = 0f, minTravel = 1f;
        // 추가 생성: 피처 한가운데(35~65%) 구간의 평균 하중. 최대값은 댐퍼가 순간적으로 내는 충격까지 잡아서
        // 3~9g로 튀었다 — 골 79 km/h처럼 트래블이 12% 남아 바닥을 안 쳤는데도 4g가 나온 게 그 증거다.
        // 원심력 예측(골 1 + v²/gr, 크레스트 1 − v²/gr)과 비교할 값은 순간값이 아니라 이 평균이다.
        float midLoadSum = 0f;
        int midLoadCount = 0;
        float entryY = float.NaN, topY = float.NegativeInfinity, speedAtTop = 0f;
        Vector3 airStartPos = Vector3.zero;
        bool wasAirborne = false, fell = false;

        while (time < timeoutSeconds)
        {
            yield return new WaitForFixedUpdate();
            time += Time.fixedDeltaTime;

            // 피처 시작점 기준 상대 거리. 폐루프라 한 바퀴의 절반을 넘으면 반대쪽으로 감는다.
            float rel = director.DistanceAlongTrack - f.startDistance;
            if (rel > total * 0.5f) rel -= total;
            if (rel < -total * 0.5f) rel += total;
            if (rel > f.length + MeasureTail) break;

            float speed = bike.ForwardSpeed;
            Steer(director.DistanceAlongTrack);
            // 언덕은 탄력만으로 오르게 스로틀을 뗀다(에너지 비교). 나머지는 진입 속도를 유지한다.
            bool coast = f.kind == TractionFeatureKind.Hill && rel >= 0f;
            bike.AutopilotThrottle = coast ? 0f : Mathf.Clamp((entrySpeed - speed) * 0.5f, 0f, 1f);

            fell |= balance != null && balance.HasGivenUp;
            if (fell) break;

            float load = WheelLoad(out float travel);
            if (rel < 0f)
            {
                if (rel > -runUp * 0.5f && bike.IsGrounded) { baselineSum += load; baselineCount++; }
                continue;
            }

            // --- 여기부터 피처 구간 측정 ---
            if (entryKmh < 0f) { entryKmh = speed * 3.6f; entryY = body.position.y; }
            if (body.position.y > topY) { topY = body.position.y; speedAtTop = speed; }
            maxLoad = Mathf.Max(maxLoad, load);
            if (rel >= f.length * 0.35f && rel <= f.length * 0.65f && bike.IsGrounded) { midLoadSum += load; midLoadCount++; } // 추가 생성
            if (bike.IsGrounded) minTravel = Mathf.Min(minTravel, travel);

            bool airborne = !bike.IsGrounded;
            if (airborne && !wasAirborne)
            {
                airStart = time;
                airStartPos = body.position;
                if (liftoffKmh < 0f) liftoffKmh = speed * 3.6f;
            }
            else if (!airborne && wasAirborne)
            {
                float duration = time - airStart;
                airtime += duration;
                longestAir = Mathf.Max(longestAir, duration);
                Vector3 flight = body.position - airStartPos;
                flight.y = 0f;
                airDistance = Mathf.Max(airDistance, flight.magnitude);
            }
            wasAirborne = airborne;
            exitKmh = speed * 3.6f;
        }

        float baseline = baselineCount > 0 ? baselineSum / baselineCount : body.mass * g;
        float maxLoadG = baseline > 0f ? maxLoad / baseline : 0f;
        float midLoadG = baseline > 0f && midLoadCount > 0 ? midLoadSum / midLoadCount / baseline : 0f; // 추가 생성
        float climb = float.IsNaN(entryY) ? 0f : topY - entryY;
        string prediction = TractionTrackProfile.Describe(f).Replace("\"", "'");

        csv.AppendLine($"{f.kind},{f.startDistance:0},{entryKmh:0},\"{prediction}\",{airtime:0.00},{longestAir:0.00}," +
                       $"{liftoffKmh:0},{airDistance:0.0},{maxLoadG:0.00},{midLoadG:0.00},{minTravel:0.00},{climb:0.0},{speedAtTop * 3.6f:0},{exitKmh:0},{fell}");
        Debug.Log($"[Probe] {f.kind} 진입 {entryKmh:0} km/h — 체공 {airtime:0.00}s(최장 {longestAir:0.00}s, {airDistance:0.0}m), " +
                  $"이륙 {liftoffKmh:0} km/h, 최대하중 {maxLoadG:0.00}g, 구간평균 {midLoadG:0.00}g, 최소 트래블 {minTravel:P0}, 상승 {climb:0.0}m, " +
                  $"정상 {speedAtTop * 3.6f:0} km/h, 이탈 {exitKmh:0} km/h{(fell ? ", 넘어짐" : "")} | 예측: {prediction}");
        SaveCsv(); // 추가 생성
    }

    // 추가 생성: 회마다 CSV를 덮어쓴다. 마지막에 한 번만 쓰면 중간에 Play를 멈췄을 때 결과가 통째로 사라진다.
    private string SaveCsv()
    {
        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "PhysicsProbe.csv"));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true)); // BOM: 엑셀에서 한글이 안 깨지게
        return path;
    }

    // 중심선 lookAhead m 앞의 점을 향하도록 조향한다(pure pursuit). 피처는 전부 직선에 있어서 이 정도면 충분하다.
    private void Steer(float distanceAlongTrack)
    {
        Vector3 target = director.PointAtDistance(distanceAlongTrack + lookAhead);
        Vector3 toTarget = target - body.position;
        toTarget.y = 0f;
        Vector3 forward = bike.transform.forward;
        forward.y = 0f;
        // 양수 = 목표가 오른쪽 = D(+1) 방향.
        float angle = Vector3.SignedAngle(forward, toTarget, Vector3.up);
        bike.AutopilotSteer = Mathf.Clamp(angle * steerGain, -1f, 1f);
    }

    // 두 바퀴 하중 합(N)과 둘 중 작은 서스펜션 트래블(1 = 다 늘어남, 0 = 바닥).
    // 트래블 계산은 F3 오버레이(TractionBikeDebugOverlay)와 같은 식이다.
    private float WheelLoad(out float minTravelNow)
    {
        float sum = 0f;
        minTravelNow = 1f;
        foreach (WheelCollider wheel in new[] { bike.FrontWheel, bike.RearWheel })
        {
            if (wheel == null || !wheel.GetGroundHit(out WheelHit hit)) continue;
            sum += hit.force;
            float travel = (-wheel.transform.InverseTransformPoint(hit.point).y - wheel.radius) / wheel.suspensionDistance;
            minTravelNow = Mathf.Min(minTravelNow, Mathf.Clamp01(travel));
        }
        return sum;
    }
}
