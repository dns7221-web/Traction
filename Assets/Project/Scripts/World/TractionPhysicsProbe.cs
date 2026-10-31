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
// 추가 생성: onlyKinds에 종류를 넣으면 그 피처만 잰다(예: Hill만 다시 재기). 언덕에서 탄력이 다해 멈추면
// 타임아웃을 기다리지 않고 그 회를 끝낸다.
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
    // 추가 생성: 전부 다시 돌리면 18회라 언덕 하나 재려고 몇 분을 기다려야 했다. 비워두면 전부 잰다.
    [Tooltip("측정할 피처 종류. 비워두면 전부 잰다.")]
    [SerializeField] private TractionFeatureKind[] onlyKinds = new TractionFeatureKind[0];
    // 추가 생성: 언덕에서 이 속도 아래로 떨어지면 정상에 못 간 것으로 보고 회를 끝낸다.
    [Tooltip("언덕에서 이 속도(m/s) 아래로 떨어지면 멈춘 것으로 보고 그 회를 끝낸다.")]
    [SerializeField] private float stallSpeed = 0.5f;
    // 추가 생성: 회마다 출발점에 세운 뒤 이만큼 기다렸다가 출발시킨다. 조향이 0으로 돌아오고 서스펜션이 자리를 잡는다.
    [Tooltip("출발점에 세운 뒤 출발까지 기다리는 시간(초). 이전 회의 조향·서스펜션 상태가 가라앉을 여유.")]
    [SerializeField] private float settleSeconds = 1f;
    // 추가 생성: 출발 속도까지 올리는 시간. 0이면 예전처럼 한 번에 준다.
    [Tooltip("정지 상태에서 진입 속도까지 올리는 시간(초). 바퀴가 차체 속도를 따라 돌 여유.")]
    [SerializeField] private float launchSeconds = 0.5f;
    // 추가 생성: 런업을 피처 앞 직선 안으로 줄일 때, 트랙 방향이 피처 방향에서 몇 도까지 벗어나도 직선으로 볼지.
    [Tooltip("피처 앞 트랙이 피처 방향에서 이 각도(도) 안이면 직선으로 보고 런업에 쓴다.")]
    [SerializeField] private float straightTolerance = 2f;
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
        // 수정: expected(이번 진입 속도에서의 예측), stalled(언덕 도중 멈춤), energy_kept_pct(언덕 에너지 보존율) 열 추가.
        // 기존 열 순서는 그대로 두고 끝에 붙였다.
        csv.AppendLine("feature,start_m,entry_kmh,prediction,airtime_s,longest_air_s,liftoff_kmh,air_distance_m,max_load_g,mid_load_g,min_travel,climb_m,speed_top_kmh,exit_kmh,fell,expected,stalled,energy_kept_pct,run_up_m");
        bike.AutopilotActive = true;

        int trials = 0; // 추가 생성
        foreach (TractionTrackFeature f in track.Features)
        {
            // 추가 생성: onlyKinds가 비어 있지 않으면 거기 든 종류만 잰다.
            if (onlyKinds.Length > 0 && System.Array.IndexOf(onlyKinds, f.kind) < 0) continue;

            foreach (float kmh in entrySpeedsKmh)
            {
                yield return RunTrial(f, kmh / 3.6f);
                trials++; // 추가 생성
            }
        }

        // 추가 생성: 필터에 맞는 피처가 하나도 없으면 아무것도 안 하고 곧바로 "완료"가 찍혀 헷갈린다.
        if (trials == 0) Debug.LogWarning("[Probe] onlyKinds에 해당하는 피처가 트랙에 없다 — 측정한 회가 없다.");

        bike.AutopilotActive = false;
        bike.AutopilotThrottle = 0f;
        bike.AutopilotSteer = 0f;
        bike.AutopilotNeutral = false; // 추가 생성

        Debug.Log($"[Probe] 측정 완료 — {SaveCsv()}");
        director.RestartFromStart();
    }

    private IEnumerator RunTrial(TractionTrackFeature f, float entrySpeed)
    {
        // 추가 생성: 이전 회에서 넘어온 조종 상태를 지우고, 매 회 같은 조건(정지 → 출발)에서 시작한다.
        bike.AutopilotThrottle = 0f;
        bike.AutopilotSteer = 0f;
        bike.AutopilotNeutral = false;

        // 추가 생성: 런업을 피처 앞 직선 길이 안으로 줄인다. 언덕은 반경 60m 코너가 끝나고 20m 뒤에 시작해서,
        // 런업 80m를 그대로 쓰면 출발점이 코너 한가운데였다. 그 코너를 108 km/h로 돌려면 린 57도가 필요한데
        // 아스팔트 한계는 45도라 넘어졌고(10일차 언덕 108 km/h 3번 연속), 95 km/h(필요 50도)는 바깥으로 밀리며
        // 88~90 km/h로 감속된 채 진입했다. 이전 회 조향각이나 멈춘 바퀴를 의심했지만 둘 다 아니었다.
        float usedRunUp = StraightBefore(f.startDistance);
        if (usedRunUp < runUp * 0.5f)
            Debug.LogWarning($"[Probe] {f.kind}({f.startDistance:0}m) 앞 직선이 {usedRunUp:0}m뿐이다 — 런업을 줄여서 잰다.");

        director.PlaceAtDistance(f.startDistance - usedRunUp);
        // 수정: 한 스텝이 아니라 settleSeconds 동안 세워둔다. 조향이 0으로 돌아오고 서스펜션이 자리를 잡는다.
        float settled = 0f;
        do
        {
            yield return new WaitForFixedUpdate();
            settled += Time.fixedDeltaTime;
        } while (settled < settleSeconds);

        // 출발 속도를 직접 준다. 정지 상태에서 가속하면 runUp 안에 목표 속도에 못 미칠 수 있다.
        // 수정: 한 번에 주지 않고 launchSeconds에 걸쳐 올린다. 서 있는 동안 주차 브레이크로 바퀴가 멈춰 있어서,
        // 차체만 순간 108 km/h가 되면 바퀴가 따라 돌 때까지 타이어가 최대 마찰로 차체를 잡아챈다. 언덕 회차가
        // 깨진 원인은 이게 아니라 코너 런업이었지만(위 StraightBefore 주석), 출발 충격을 줄이는 쪽이 측정에 낫다.
        // 0.5초면 바퀴가 마찰만으로 충분히 따라 돈다(필요 각가속도 약 220 rad/s², 마찰이 낼 수 있는 값 약 530 rad/s²).
        // 바퀴가 공회전하지 않게 가속 동안은 중립으로 둔다.
        bike.AutopilotNeutral = true;
        int launchSteps = Mathf.Max(1, Mathf.RoundToInt(launchSeconds / Time.fixedDeltaTime));
        for (int step = 1; step <= launchSteps; step++)
        {
            body.linearVelocity = bike.transform.forward * (entrySpeed * step / launchSteps);
            yield return new WaitForFixedUpdate();
        }
        bike.AutopilotNeutral = false;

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
        bool stalled = false; // 추가 생성: 언덕을 오르다 정상 전에 멈췄는지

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
            // 추가 생성: 탄력으로 오르는 동안은 중립. 엔진 브레이크가 걸리면 에너지 비교가 안 된다.
            bike.AutopilotNeutral = coast;

            fell |= balance != null && balance.HasGivenUp;
            if (fell) break;

            float load = WheelLoad(out float travel);
            if (rel < 0f)
            {
                // 수정: 기준 하중 구간도 실제로 쓴 런업(usedRunUp)의 뒤쪽 절반으로 잡는다.
                if (rel > -usedRunUp * 0.5f && bike.IsGrounded) { baselineSum += load; baselineCount++; }
                continue;
            }

            // --- 여기부터 피처 구간 측정 ---
            if (entryKmh < 0f) { entryKmh = speed * 3.6f; entryY = body.position.y; }
            if (body.position.y > topY) { topY = body.position.y; speedAtTop = speed; }
            maxLoad = Mathf.Max(maxLoad, load);
            // 수정: 구간 경계(35~65%)를 TractionTrackProfile 상수로 옮겼다. 예측(PredictAt)이 같은 구간으로 평균을 내야 비교가 된다.
            if (rel >= f.length * TractionTrackProfile.MidWindowStart && rel <= f.length * TractionTrackProfile.MidWindowEnd && bike.IsGrounded) { midLoadSum += load; midLoadCount++; } // 추가 생성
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

            // 추가 생성: 언덕을 탄력으로 오르다 멈췄으면 여기서 끝낸다. 그대로 두면 뒤로 굴러 피처 앞(rel < 0)까지
            // 내려가고, 그 순간 위의 스로틀 계산이 다시 가속해 "오르다 서기"를 timeoutSeconds 동안 반복한다.
            // 10일차 측정에서 바이크가 멈춘 것처럼 보여 측정이 끝나기 전에 Play를 멈춘 원인이다.
            // 수정: 땅에 닿아 있을 때만 멈춘 것으로 본다. 공중에서 뒤집히며 날아가는 바이크도 ForwardSpeed가 음수라
            // "멈춤"으로 잡혔다(10일차 2회차) — 그건 멈춤이 아니라 사고다.
            if (f.kind == TractionFeatureKind.Hill && bike.IsGrounded && speed < stallSpeed)
            {
                stalled = true;
                break;
            }
        }

        float baseline = baselineCount > 0 ? baselineSum / baselineCount : body.mass * g;
        float maxLoadG = baseline > 0f ? maxLoad / baseline : 0f;
        float midLoadG = baseline > 0f && midLoadCount > 0 ? midLoadSum / midLoadCount / baseline : 0f; // 추가 생성
        float climb = float.IsNaN(entryY) ? 0f : topY - entryY;
        string prediction = TractionTrackProfile.Describe(f).Replace("\"", "'");

        // 추가 생성: 이번 회 속도에서의 예측. 테이블탑 비행거리는 이륙 순간 속도로 정해지므로 이륙 속도로 계산한다
        // (램프를 오르며 2~3 km/h 줄어든다). 피처에 닿기 전에 넘어졌으면 진입 속도가 없어 비워둔다.
        float predictKmh = f.kind == TractionFeatureKind.Tabletop && liftoffKmh > 0f ? liftoffKmh : entryKmh;
        string expected = predictKmh > 0f ? TractionTrackProfile.PredictAt(f, predictKmh / 3.6f).Replace("\"", "'") : "";

        // 추가 생성: 언덕에서 진입 운동에너지 중 남은 비율(%) = (정상 속도² + 2g·상승) / 진입 속도².
        // 넘었으면 정상 속도로, 멈췄으면 최고 높이로 같은 식이 된다. 100에서 빠진 만큼이 구름저항·공기저항 손실이다.
        string energyKept = "";
        if (f.kind == TractionFeatureKind.Hill && entryKmh > 0f)
        {
            float v0 = entryKmh / 3.6f;
            energyKept = $"{(speedAtTop * speedAtTop + 2f * g * climb) / (v0 * v0) * 100f:0}";
        }

        // 수정: 끝에 expected, stalled, energy_kept_pct 열 추가.
        csv.AppendLine($"{f.kind},{f.startDistance:0},{entryKmh:0},\"{prediction}\",{airtime:0.00},{longestAir:0.00}," +
                       $"{liftoffKmh:0},{airDistance:0.0},{maxLoadG:0.00},{midLoadG:0.00},{minTravel:0.00},{climb:0.0},{speedAtTop * 3.6f:0},{exitKmh:0},{fell}," +
                       $"\"{expected}\",{stalled},{energyKept},{usedRunUp:0}"); // 수정: run_up_m(실제 쓴 런업) 열 추가
        // 수정: 멈춤·에너지 보존율과 이번 속도 예측을 같이 찍는다. 피처 예측(108 km/h 기준)은 맨 끝에 남겼다.
        Debug.Log($"[Probe] {f.kind} 진입 {entryKmh:0} km/h — 체공 {airtime:0.00}s(최장 {longestAir:0.00}s, {airDistance:0.0}m), " +
                  $"이륙 {liftoffKmh:0} km/h, 최대하중 {maxLoadG:0.00}g, 구간평균 {midLoadG:0.00}g, 최소 트래블 {minTravel:P0}, 상승 {climb:0.0}m, " +
                  $"정상 {speedAtTop * 3.6f:0} km/h, 이탈 {exitKmh:0} km/h{(fell ? ", 넘어짐" : "")}{(stalled ? ", 정상 전에 멈춤" : "")}" +
                  $"{(energyKept.Length > 0 ? $", 에너지 {energyKept}% 남음" : "")}" +
                  $"{(usedRunUp < runUp ? $", 런업 {usedRunUp:0}m" : "")}" + // 추가 생성: 런업을 줄였을 때만 찍는다
                  $" | 이번 속도 예측: {expected} | 피처 예측: {prediction}");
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

    // 추가 생성: 피처 시작점에서 뒤로 가며, 트랙 방향이 피처 방향에서 straightTolerance도 안쪽인 거리(m)를 잰다.
    // 최대 runUp까지. 5m 구간의 방향을 비교하므로 반경 60m 코너면 코너에 걸친 첫 5m 구간이 약 2.4도 벗어나
    // 거기서 멈춘다 — 언덕은 직선 시작점(피처 20m 앞)까지만 런업으로 쓴다.
    private float StraightBefore(float startDistance)
    {
        const float Step = 5f;
        Vector3 reference = HeadingAt(startDistance, Step);
        for (float back = Step; back <= runUp; back += Step)
        {
            if (Vector3.Angle(reference, HeadingAt(startDistance - back, Step)) > straightTolerance) return back - Step;
        }
        return runUp;
    }

    // 추가 생성: 중심선 distance 지점에서 step m 앞까지의 수평 방향.
    private Vector3 HeadingAt(float distance, float step)
    {
        Vector3 heading = director.PointAtDistance(distance + step) - director.PointAtDistance(distance);
        heading.y = 0f;
        return heading;
    }

    // 중심선 lookAhead m 앞의 점을 향하도록 조향한다(pure pursuit). 피처는 전부 직선에 있어서 이 정도면 충분하다.
    // 수정: 피처는 직선에 있어도 런업까지 직선이라는 보장은 없었다(언덕은 코너 직후). 런업은 StraightBefore가 직선 안으로 줄인다.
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
