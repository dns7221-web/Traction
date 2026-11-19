using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

// 추가 생성(14일차): 주행 상세 기록(CSV)과, 그 기록이 쓰는 트랙 좌표(중심선 거리·코너 반경·좌우)를 묶은 클래스.
//
// 12일차에 자동 완주 테스트(TractionLapTest) 안에 만든 상세 기록을 그대로 떼어 냈다. 사람이 직접 탈 때 벽에 붙는 현상은
// 자동 주행(중심선에서 최대 9.4 m)으로는 재현되지 않아서, 직접 주행 기록기(TractionRideRecorder)도 같은 기록을 남겨야 한다.
// 두 곳에 같은 코드를 두면 열 하나를 고칠 때 한쪽만 바뀌어, 자동 주행 기록과 직접 주행 기록을 나란히 비교할 수 없게 된다.
//
// MonoBehaviour가 아닌 이유: 씬에 붙을 일이 없다. 기록을 연 쪽(완주 테스트·기록기)이 물리 스텝마다 Record를 부르고,
// 끝날 때 Save를 부른다.
//
// 남기는 때(12일차와 같다): ranges 구간 안 / 벽 근처 / 이벤트(벽 접근 시작·끝, 사고 등)가 있는 스텝. 그 밖의 스텝은 직전
// preTriggerSeconds초만 큐에 들고 있다가, 다음에 쓸 때 먼저 쏟아낸다 — 벽 접근 직전 몇 초가 같이 남는다.
// 매 스텝 전부 쓰면 6랩에 7만 줄 가까이 되어 정작 봐야 할 곳을 찾기 어렵다.
// 추가: 차체가 울타리에 실제로 닿아 있는 스텝(TractionBarrierContact)도 남긴다. 거리만으로 "벽 근처"를 추정하면
// 울타리 1 m 앞에서 버틴 것과 울타리에 붙어 미끄러지는 것을 구분할 수 없다.
public class TractionRideTrace
{
    // 중심선 샘플별 점·누적 거리·코너 반경. 레이스 디렉터와 같은 SampleCenterline()을 쓰므로 거리 좌표가 같다.
    // 완주 테스트는 이 배열로 속도 계획도 세운다 — 기록과 계획이 같은 거리 좌표를 써야 "계획 속도 대비 몇 km/h"를 맞춰 볼 수 있다.
    public readonly List<Vector3> Centerline;
    public readonly float[] Cumulative;
    public readonly float[] Radius;
    public readonly float Total;

    // 샘플별 코너 방향(+1 좌 / −1 우). "어느 쪽 코너에서 어느 쪽 벽으로 밀렸나"를 가르는 데 쓴다.
    private readonly float[] turnSign;

    private readonly TractionTrackPath track;
    private readonly TractionBikeController bike;
    private readonly TractionBikeBalance balance;
    private readonly TractionBikeCornering cornering;
    private readonly Rigidbody body;
    private readonly Vector2[] ranges;

    private readonly StringBuilder rows = new StringBuilder();
    // 아직 파일에 쓰지 않은 최근 행들. 한 번 쓴 행은 큐에 들어가지 않으므로 같은 행이 두 번 남지 않는다.
    private readonly Queue<string> preTrigger = new Queue<string>();
    private readonly int preTriggerCapacity;

    // ranges: 매 랩 항상 남길 중심선 거리 구간(x~y m). 직접 주행처럼 정해 둔 구간이 없으면 빈 배열.
    public TractionRideTrace(TractionTrackPath track, TractionBikeController bike, Vector2[] ranges, float preTriggerSeconds)
    {
        this.track = track;
        this.bike = bike;
        this.ranges = ranges ?? new Vector2[0];
        balance = bike.GetComponent<TractionBikeBalance>();
        cornering = bike.GetComponent<TractionBikeCornering>();
        body = bike.GetComponent<Rigidbody>();

        Centerline = track.SampleCenterline();
        int n = Centerline.Count;
        Cumulative = new float[n];
        Radius = new float[n];
        for (int i = 1; i < n; i++) Cumulative[i] = Cumulative[i - 1] + Vector3.Distance(Centerline[i - 1], Centerline[i]);
        Total = Cumulative[n - 1] + Vector3.Distance(Centerline[n - 1], Centerline[0]);
        for (int i = 0; i < n; i++) Radius[i] = track.RadiusAt(Centerline, i);

        // 반경과 같은 8 m 현으로 앞뒤 방향을 비교한다. 직선에서는 부호가 의미 없지만, Record는 반경 400 m 미만일 때만 이 값을 쓴다.
        turnSign = new float[n];
        int k = Mathf.Max(1, Mathf.RoundToInt(8f / Mathf.Max(0.01f, Total / n)));
        for (int i = 0; i < n; i++)
        {
            Vector3 a = Centerline[i] - Centerline[(i - k + n) % n];
            Vector3 b = Centerline[(i + k) % n] - Centerline[i];
            // 유니티(왼손 좌표계)에서 Cross(a, b).y는 좌회전일 때 음수다. 부호를 뒤집어 +좌 / −우로 맞춘다.
            turnSign[i] = -Mathf.Sign(Vector3.Cross(a, b).y);
        }

        preTriggerCapacity = Mathf.CeilToInt(preTriggerSeconds / Time.fixedDeltaTime);

        // 열 이름은 PhysicsProbe.csv처럼 영문 snake_case로 둔다.
        // 부호는 "+ = 왼쪽"이다(corner_r, offset_m, lean_deg, yaw_dps, slip_deg, heading_deg, target_lean_deg, target_yaw_dps).
        // corner_r 0은 직선. steer·steer_deg만 입력 그대로(+ = 오른쪽, D 키)다.
        // 수정(14일차): 맨 뒤(event 앞)에 실제 조향각·밸런스와 선회 보정의 목표값·울타리 접촉 5칸을 붙였다. 앞쪽 열 순서는
        // 12일차 LapTrace와 같아서, 예전 기록을 읽던 스크립트가 그대로 돈다(열 이름으로 읽는 한).
        rows.AppendLine("lap,drift,t_s,dist_m,corner_r,kmh,offset_m,lean_deg,yaw_dps,slip_deg,heading_deg,vy_ms,steer,throttle,brake," +
                        "front_grounded,front_collider,front_normal_y,front_load_n,front_side_slip," +
                        "rear_grounded,rear_collider,rear_normal_y,rear_load_n,rear_side_slip," +
                        "steer_deg,target_lean_deg,target_yaw_dps,wall_contact,wall_part,wall_normal_y,wall_impulse_ns,wall_push_ms," +
                        // 추가 생성(17일차): 피치(+ = 앞이 들림), 롤 속도(린과 같은 부호, + = 왼쪽으로 눕는 중), 밸런스가 이번 스텝에 건
                        // 롤 각가속도(rad/s²), 공중 자세 보조가 걸렸는지. 테이블탑 넘어짐은 "이륙 순간 롤 속도"가 원인이었는데
                        // 예전 기록에는 롤 속도 칸이 없어 린의 차분으로 거꾸로 셈해야 했고, 피치는 아예 없었다.
                        "pitch_deg,roll_rate_dps,balance_accel,air_assist,event");
    }

    public int IndexAt(float distance)
    {
        float d = Mathf.Repeat(distance, Mathf.Max(0.01f, Total));
        int index = System.Array.BinarySearch(Cumulative, d);
        if (index < 0) index = Mathf.Min(~index, Cumulative.Length - 1);
        return index;
    }

    // 사고 위치를 사람이 찾을 수 있게: 중심선 거리 + 그 지점의 코너 반경 + 걸쳐 있는 피처.
    public string Describe(float distance)
    {
        float r = Radius[IndexAt(distance)];
        string where = $"{distance:0} m";
        where += r < 400f ? $", 코너 r={r:0} m" : ", 직선";
        foreach (TractionTrackFeature f in track.Features)
        {
            if (distance >= f.startDistance - 20f && distance <= f.EndDistance + 20f) where += $", {f.kind} 구간";
        }
        return where;
    }

    // 추가 생성(14일차): 바이크가 중심선 왼쪽(+1)인지 오른쪽(−1)인지. 직접 주행 기록기가 "벽 반대쪽으로 꺾고 있었나"를 셀 때 쓴다.
    public float SideOf(float distance)
    {
        int i = IndexAt(distance);
        Vector3 tangent = Centerline[(i + 1) % Centerline.Count] - Centerline[i];
        tangent.y = 0f;
        // 왼손 좌표계에서 Cross(진행 방향, 위) = 왼쪽.
        Vector3 left = Vector3.Cross(tangent, Vector3.up);
        return Vector3.Dot(body.position - Centerline[i], left) >= 0f ? 1f : -1f;
    }

    // 물리 스텝 하나의 상태를 CSV 한 줄로 만들어 남기거나 잠깐 들고 있는다.
    // 부호는 전부 "+ = 왼쪽"으로 맞췄다. 그래야 "좌코너(corner_r > 0)에서 오른쪽 벽(offset_m < 0) = 바깥으로 밀렸다"를
    // 부호만 보고 읽을 수 있다.
    // 매 스텝 문자열을 만들어 GC 할당이 생기지만, 실제 게임이 아니라 측정 중에만 붙는 도구라 읽기 쉬운 쪽을 택했다.
    // 수정(14일차): 조향·스로틀·브레이크를 바이크의 자동 주행 값에서 읽던 것을 인자로 받는다. 직접 주행에서는 사람의 입력을 넘긴다.
    // wallNow는 "벽 근처(거리) 또는 울타리 접촉"이면 true — 둘 중 하나라도 해당하면 이 스텝을 남긴다.
    public void Record(int lap, bool drift, float lapTime, float distance, float speed, float offset, bool wallNow,
                       float steer, float throttle, float brake, TractionBarrierContact.Step wall, string traceEvent)
    {
        int i = IndexAt(distance);
        Vector3 tangent = Centerline[(i + 1) % Centerline.Count] - Centerline[i];
        tangent.y = 0f;
        // 크기는 레이스 디렉터 값을 그대로 쓰고 좌우 부호만 붙인다 — 요약 줄의 "중심선에서 최대 15.8 m"와 같은 숫자로 맞추려는 것이다.
        float side = SideOf(distance);

        Vector3 forward = Vector3.ProjectOnPlane(bike.transform.forward, Vector3.up);
        Vector3 velocity = Vector3.ProjectOnPlane(body.linearVelocity, Vector3.up);
        // Vector3.SignedAngle은 위에서 봐서 시계 방향(오른쪽)이 양수라서 뒤집는다.
        // slip = 차체가 향한 방향과 실제로 움직이는 방향의 차이(옆으로 미끄러지는 정도),
        // heading = 트랙 진행 방향과 차체가 향한 방향의 차이(착지 직후 틀어져 있는지, 벽 쪽을 보고 있는지).
        float slip = velocity.magnitude > 1f ? -Vector3.SignedAngle(forward, velocity, Vector3.up) : 0f;
        float heading = tangent.sqrMagnitude > 0.0001f ? -Vector3.SignedAngle(tangent, forward, Vector3.up) : 0f;
        // 각속도의 +Y도 위에서 봐서 시계 방향이라 뒤집는다.
        float yawRate = -body.angularVelocity.y * Mathf.Rad2Deg;
        float corner = Radius[i] < 400f ? turnSign[i] * Radius[i] : 0f;
        float lean = balance != null ? balance.LeanAngle : 0f;
        // 추가 생성(14일차): 밸런스가 눕히려는 린과 선회 보정이 만들려는 요레이트. 벽에 붙은 채 "조향을 꺾었는데 안 돈다"면
        // 목표가 0인지(입력이 안 들어감), 목표는 있는데 실제가 못 따라가는지(벽이 막음)를 이 두 칸으로 가른다.
        float targetLean = balance != null ? balance.TargetLeanAngle : 0f;
        float targetYaw = cornering != null ? -cornering.TargetYawRate * Mathf.Rad2Deg : 0f;
        // 추가 생성(17일차): 피치·롤 속도·밸런스 출력(헤더 주석). 롤 속도는 밸런스가 쓰는 것과 같은 식(차체 앞축 기준 각속도)이다.
        float pitch = PitchOf(bike.transform);
        float rollRate = RollRateOf(body, bike.transform);
        float balanceAccel = balance != null ? balance.AppliedAcceleration : 0f;
        int airAssist = balance != null && balance.AirAssistActive ? 1 : 0;

        // 수정(17일차): event 앞에 피치·롤 속도·밸런스 출력·공중 보조 4칸을 붙였다(event는 계속 맨 끝).
        string row = $"{lap},{(drift ? 1 : 0)},{lapTime:0.00},{distance:0.0},{corner:0},{speed * 3.6f:0.0},{side * offset:0.00}," +
                     $"{lean:0.0},{yawRate:0.0},{slip:0.0},{heading:0.0},{body.linearVelocity.y:0.00}," +
                     $"{steer:0.00},{throttle:0.00},{brake:0.00}," +
                     $"{WheelColumns(bike.FrontWheel)},{WheelColumns(bike.RearWheel)}," +
                     $"{bike.CurrentSteerAngle:0.0},{targetLean:0.0},{targetYaw:0.0},{WallColumns(wall)}," +
                     $"{pitch:0.0},{rollRate:0.0},{balanceAccel:0.00},{airAssist},{traceEvent}";

        bool inRange = false;
        foreach (Vector2 range in ranges)
        {
            if (distance >= range.x && distance <= range.y)
            {
                inRange = true;
                break;
            }
        }

        if (inRange || wallNow || traceEvent != null)
        {
            while (preTrigger.Count > 0) rows.AppendLine(preTrigger.Dequeue());
            rows.AppendLine(row);
        }
        else
        {
            preTrigger.Enqueue(row);
            while (preTrigger.Count > preTriggerCapacity) preTrigger.Dequeue();
        }
    }

    // 추가 생성(17일차): 트랙의 점프 피처(Tabletop·Crest) 앞뒤 구간. 완주 테스트와 직접 주행 기록기가 같이 쓴다 —
    // 둘 다 같은 구간을 매 랩 남겨야 자동 주행과 직접 주행의 점프를 나란히 비교할 수 있다. 거리 0 아래로는 자른다.
    public static List<Vector2> JumpRanges(TractionTrackPath track, float before, float after)
    {
        List<Vector2> ranges = new List<Vector2>();
        foreach (TractionTrackFeature f in track.Features)
        {
            if (f.kind != TractionFeatureKind.Tabletop && f.kind != TractionFeatureKind.Crest) continue;
            ranges.Add(new Vector2(Mathf.Max(0f, f.startDistance - before), f.EndDistance + after));
        }
        return ranges;
    }

    // 추가 생성(17일차): 차체 피치(도). + = 앞이 들림. 진행 방향 벡터가 수평면에서 얼마나 위를 보는지다.
    // 완주 테스트의 점프 요약도 같은 함수를 써서, 요약 줄과 CSV의 숫자가 같은 정의를 갖게 한다.
    public static float PitchOf(Transform bikeTransform)
    {
        return Mathf.Asin(Mathf.Clamp(bikeTransform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
    }

    // 추가 생성(17일차): 롤 속도(도/초). 차체 앞축 기준 각속도라 TractionBikeBalance의 rollRate와 같은 값이고,
    // 부호도 린과 같다(+ = 린이 왼쪽으로 커지는 중) — 밸런스가 transform.forward로 토크를 걸어 린을 키우는 쪽이 + 이기 때문이다.
    public static float RollRateOf(Rigidbody body, Transform bikeTransform)
    {
        return Vector3.Dot(body.angularVelocity, bikeTransform.forward) * Mathf.Rad2Deg;
    }

    // 바퀴 하나의 접지 상태 5칸(접지 여부, 밟은 콜라이더, 접촉 법선 Y, 하중, 옆 슬립).
    // 바퀴가 울타리를 밟고 있으면 콜라이더 이름이 TrackBarrier로, 법선 Y가 0에 가깝게(세워진 옆면) 찍힌다 —
    // "휠 콜라이더가 울타리를 땅으로 읽는다"는 가설을 직접 확인하는 칸이다. 이름의 쉼표는 CSV 칸이 밀리지 않게 지운다.
    private static string WheelColumns(WheelCollider wheel)
    {
        if (wheel == null || !wheel.GetGroundHit(out WheelHit hit)) return "0,,,,";
        string name = hit.collider != null ? hit.collider.name.Replace(',', ' ') : "";
        return $"1,{name},{hit.normal.y:0.00},{hit.force:0},{hit.sidewaysSlip:0.00}";
    }

    // 추가 생성(14일차): 울타리 접촉 5칸(닿았나, 바이크 쪽 어느 콜라이더가 닿았나, 접촉 법선 Y, 이번 스텝 충격량, 벽 쪽으로 미는 속도).
    // 법선 Y가 0에 가까우면 세워진 면에 옆으로 붙은 것이고, 미는 속도가 +면 이번 스텝에도 벽 쪽으로 파고들고 있는 것이다.
    private static string WallColumns(TractionBarrierContact.Step wall)
    {
        if (!wall.touching) return "0,,,,";
        string part = wall.part != null ? wall.part.Replace(',', ' ') : "";
        return $"1,{part},{wall.normalY:0.00},{wall.impulse:0.0},{wall.pushSpeed:0.00}";
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, rows.ToString(), new UTF8Encoding(true));
    }
}
