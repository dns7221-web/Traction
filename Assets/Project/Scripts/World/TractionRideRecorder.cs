using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;

// 추가 생성(14일차): 직접 주행 기록기.
//
// 사람이 직접 타면 울타리에 붙어서 안 떨어지는 일이 매번 생기고, 가끔 코너에서 바깥으로 밀리거나 울타리를 넘어간다.
// 그런데 자동 완주 테스트는 중심선에서 최대 9.4 m까지만 벗어나서(울타리 16 m) 이 상황을 재현하지 못한다.
// 그래서 자동 주행 없이, 사람이 달리는 동안 완주 테스트와 같은 상세 기록(TractionRideTrace)을 남긴다.
// 자동 주행·배속을 쓰지 않는다는 것 말고는 완주 테스트와 같은 열·같은 판정 기준이라, 두 기록을 나란히 놓고 볼 수 있다.
//
// 남기는 것:
// - Logs/RideTrace_<시각>.csv: 울타리에 닿았거나 벽 근처(울타리 1.2 m 안쪽)인 스텝과 그 직전 preTriggerSeconds초, 사고 순간.
// - Logs/RideHistory.txt: 울타리 접촉 한 번, 벽 접근 한 번, 사고 하나를 각각 한 줄로 요약해 실행마다 덧붙인다.
//   붙어 있던 시간과 그동안 사람이 벽 반대쪽으로 꺾고 있었는지를 같이 센다 — "꺾어도 안 떨어진다"인지 "안 꺾었다"인지가
//   원인을 가르는 첫 질문이라서다.
//
// 실행: Tools → Traction → 측정·기록 → Record Manual Ride. Play가 시작되면 스스로 붙고(씬에 넣어둘 필요 없음), 평소처럼 타다가
// Play를 끄면 저장한다. 평소 Play에서는 붙지 않는다 — 측정용 오브젝트가 씬 파일에 섞이지 않게 완주 테스트와 같은 방식으로 띄운다.
public class TractionRideRecorder : MonoBehaviour
{
    private const string SessionKey = "Traction.RideRecorder.Pending";

    [Tooltip("울타리 접촉·벽 접근·사고가 시작되면 그 직전 이만큼(초)을 거슬러 올라가 같이 남긴다. " +
             "사람은 코너 진입부터 밀리기 시작하는 경우가 많아 완주 테스트(4초)보다 길게 잡았다.")]
    [SerializeField] private float preTriggerSeconds = 6f;
    [Tooltip("울타리에서 이 시간(초)보다 짧게 떨어졌다 다시 닿으면 한 번의 접촉으로 본다. 긁으며 미끄러질 때 접촉이 스텝마다 끊겼다 이어지기 때문이다.")]
    [SerializeField] private float contactGapSeconds = 0.3f;
    [Tooltip("한 물리 스텝에 이 거리(m) 넘게 옮겨지면 리스폰(T·F5)으로 본다. 40 m/s로 달려도 한 스텝(0.02초)에 0.8 m다. " +
             "R(제자리 세우기)은 거의 안 움직여서 잡히지 않는다.")]
    [SerializeField] private float teleportDistance = 5f;

    private TractionTrackPath track;
    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private Rigidbody body;
    private TractionBarrierContact contact;
    private TractionRideTrace trace;
    // 추가 생성(14일차): 사고 연출(레이스 디렉터가 붙인다). 연출이 시작되면 사고로 한 줄 남긴다.
    private TractionCrashSequence crash;

    // 울타리 위치(중심선에서 m). TractionTrackBarrier가 RunoffEdge + 0.5 m에 세운다.
    private float barrierLine;
    private string runStamp;
    private readonly StringBuilder report = new StringBuilder();
    private bool saved;

    // 울타리 접촉 한 번(접촉 에피소드)의 상태. 끝날 때 한 줄로 요약한다.
    private bool inContact;
    private float contactStartTime, contactStartDistance, contactEntryKmh, contactLastTouch;
    private float contactPeakImpulse, contactPushTime;
    private int contactSteps, steerAwaySteps, steerIntoSteps;
    private string contactPart;

    // 벽 접근(거리 기준) 한 번의 상태. 완주 테스트의 벽 접근 줄과 같은 기준이라 서로 비교할 수 있다.
    private bool nearWall;
    private float wallStart, wallEntryKmh, wallPeakOffset;

    private int contactsTotal, incidentsTotal;

#if UNITY_EDITOR
    // 메뉴(TractionLapTestMenu)에서 부른다. SessionState는 Play 진입 때의 도메인 리로드에도 남아서 정적 변수 대신 쓴다.
    public static void RequestRun()
    {
        UnityEditor.SessionState.SetBool(SessionKey, true);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    // 씬 로드 직후 표시가 있으면 기록기를 붙인다. 측정 프로브는 같은 바이크에 자동 주행을 걸므로 꺼 둔다.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BootFromMenu()
    {
        if (!UnityEditor.SessionState.GetBool(SessionKey, false)) return;
        UnityEditor.SessionState.SetBool(SessionKey, false);

        foreach (TractionPhysicsProbe probe in FindObjectsByType<TractionPhysicsProbe>(FindObjectsSortMode.None))
        {
            probe.enabled = false;
        }
        new GameObject("TractionRideRecorder (auto)").AddComponent<TractionRideRecorder>();
    }
#endif

    private IEnumerator Start()
    {
        track = FindFirstObjectByType<TractionTrackPath>();
        director = FindFirstObjectByType<TractionRaceDirector>();
        bike = FindFirstObjectByType<TractionBikeController>();
        if (track == null || director == null || bike == null)
        {
            Debug.LogError("[RideRecorder] 트랙 / 레이스 디렉터 / 바이크 중 하나가 씬에 없어 기록하지 않는다.");
            yield break;
        }
        balance = bike.GetComponent<TractionBikeBalance>();
        body = bike.GetComponent<Rigidbody>();
        // 측정할 때만 붙인다. 이미 붙어 있으면(완주 테스트가 같은 Play에서 붙였으면) 그것을 쓴다.
        contact = bike.GetComponent<TractionBarrierContact>();
        if (contact == null) contact = bike.gameObject.AddComponent<TractionBarrierContact>();
        barrierLine = track.RunoffEdge + 0.5f;
        crash = director.GetComponent<TractionCrashSequence>(); // 추가 생성(14일차)

        // 레이스 디렉터가 스타트 라인 배치와 자동 탑승을 끝낼 때까지 기다린다(완주 테스트와 같은 이유).
        yield return new WaitForSeconds(1.5f);

        // 직접 주행에는 정해 둔 기록 구간이 없다 — 어디서 벽에 붙을지 모르므로 접촉·벽 근처·사고만 남긴다.
        // 수정(17일차): 점프 피처(테이블탑·크레스트) 앞 60 m ~ 뒤 40 m는 매번 남긴다(완주 테스트와 같은 구간). 테이블탑 넘어짐을
        // 자동 주행 없이 직접 타서 확인하려는 것이다 — 자동 주행은 램프 위에서도 속도 계획대로 브레이크를 잡는다.
        trace = new TractionRideTrace(track, bike, TractionRideTrace.JumpRanges(track, 60f, 40f).ToArray(), preTriggerSeconds);
        runStamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        Debug.Log($"[RideRecorder] 기록 시작 — 평소처럼 타다가 Play를 끄면 Logs/RideTrace_{runStamp}.csv로 저장한다.");

        Vector3 lastPosition = body.position;
        bool fallen = false, overFence = false;
        bool wasCrashing = false; // 추가 생성(14일차)

        while (true)
        {
            yield return new WaitForFixedUpdate();

            float d = director.DistanceAlongTrack;
            float offset = director.DistanceFromCenter;
            float speed = bike.ForwardSpeed;
            TractionBarrierContact.Step wall = contact.Consume();
            string traceEvent = null;

            // 리스폰: 한 스텝에 크게 옮겨졌으면 사람이 T(마지막 정상 지점)·F5(스타트)를 누른 것이다.
            // 열린 접촉·벽 접근은 여기서 끊는다 — 리스폰으로 끝난 접촉이 "울타리에서 스스로 못 빠져나왔다"의 직접 증거다.
            bool teleported = Vector3.Distance(body.position, lastPosition) > teleportDistance;
            lastPosition = body.position;
            if (teleported)
            {
                if (inContact) EndContact("리스폰으로 끝");
                if (nearWall) EndWallApproach();
                fallen = false;
                overFence = false;
                traceEvent = "리스폰";
            }

            // --- 울타리 접촉(실제 충돌) ---
            if (wall.touching)
            {
                if (!inContact) BeginContact(d, speed, wall);
                contactLastTouch = Time.time;
                contactSteps++;
                contactPeakImpulse = Mathf.Max(contactPeakImpulse, wall.impulse);
                if (wall.pushSpeed > 0.1f) contactPushTime += Time.fixedDeltaTime;
                CountSteer(d);
                if (traceEvent == null && contactSteps == 1) traceEvent = "울타리 접촉 시작";
            }
            else if (inContact && Time.time - contactLastTouch > contactGapSeconds)
            {
                EndContact("떨어짐");
                traceEvent ??= "울타리 접촉 끝";
            }

            // --- 벽 접근(거리 기준, 완주 테스트와 같은 울타리 1.2 m 안쪽) ---
            bool wallNow = offset > barrierLine - 1.2f;
            if (wallNow && !nearWall)
            {
                nearWall = true;
                wallStart = d;
                wallEntryKmh = speed * 3.6f;
                wallPeakOffset = 0f;
                traceEvent ??= "벽 접근 시작";
            }
            if (wallNow) wallPeakOffset = Mathf.Max(wallPeakOffset, offset);
            else if (nearWall)
            {
                EndWallApproach();
                traceEvent ??= "벽 접근 끝";
            }

            // --- 사고(완주 테스트와 같은 기준). 사람이 직접 리스폰하므로 처음 생긴 스텝에만 남긴다 ---
            // 수정(14일차): 리스폰 없이 스스로 일어나도 다음 넘어짐을 셀 수 있게 표시를 푼다. 처음에는 리스폰에서만 풀어서,
            // 넘어졌다 일어난 뒤 다시 넘어지면 기록에서 빠졌다.
            if (balance != null && !balance.HasGivenUp) fallen = false;
            if (balance != null && balance.HasGivenUp && !fallen)
            {
                fallen = true;
                Incident("넘어짐", d, speed, offset);
                traceEvent = traceEvent == null ? "사고:넘어짐" : $"{traceEvent}/사고:넘어짐";
            }
            // 울타리는 위쪽이 바깥으로 10도 기울어 있어 꼭대기가 0.44 m 더 나가 있다. 그보다 더 멀면 넘어간 것이다.
            if (offset > barrierLine + 1.5f && !overFence)
            {
                overFence = true;
                Incident("울타리 넘음", d, speed, offset);
                traceEvent = traceEvent == null ? "사고:울타리 넘음" : $"{traceEvent}/사고:울타리 넘음";
            }

            // 추가 생성(14일차): 사고 연출이 시작된 스텝. 벽 충돌이면 벽에 수직으로 들어간 속도를 같이 남긴다 — 사고 기준값
            // (TractionBarrierScrape.crashNormalSpeed)이 적당한지 이 숫자들로 다시 본다.
            bool crashingNow = crash != null && crash.IsCrashing;
            if (crashingNow && !wasCrashing)
            {
                string why = crash.LastImpactSpeed > 0f ? $"{crash.LastReason}, 벽에 수직 {crash.LastImpactSpeed:0.0} m/s" : crash.LastReason;
                Incident($"사고 연출({why})", d, speed, offset);
                traceEvent = traceEvent == null ? "사고 연출" : $"{traceEvent}/사고 연출";
            }
            wasCrashing = crashingNow;

            trace.Record(director.LapsCompleted + 1, bike.DriftAssistActive, director.CurrentLapTime, d, speed, offset,
                         wallNow || wall.touching || inContact, bike.SteerInput, bike.ThrottleInput, bike.BrakeInput, wall, traceEvent);
        }
    }

    private void BeginContact(float distance, float speed, TractionBarrierContact.Step wall)
    {
        inContact = true;
        contactsTotal++;
        contactStartTime = Time.time;
        contactStartDistance = distance;
        contactEntryKmh = speed * 3.6f;
        contactPeakImpulse = 0f;
        contactPushTime = 0f;
        contactSteps = 0;
        steerAwaySteps = 0;
        steerIntoSteps = 0;
        contactPart = wall.part;
    }

    // 붙어 있는 동안 사람이 어느 쪽으로 꺾었는지 센다. steer는 + = 오른쪽(D)이고, 벽은 바이크가 있는 쪽(SideOf, + = 왼쪽)에 있다.
    // 왼쪽 벽(+1)에서 벗어나려면 오른쪽(+)으로, 오른쪽 벽(−1)에서는 왼쪽(−)으로 꺾어야 한다 → steer × side > 0 이 "벽 반대쪽".
    private void CountSteer(float distance)
    {
        float steer = bike.SteerInput;
        if (Mathf.Abs(steer) < 0.1f) return;
        if (steer * trace.SideOf(distance) > 0f) steerAwaySteps++;
        else steerIntoSteps++;
    }

    private void EndContact(string how)
    {
        inContact = false;
        // 마지막으로 닿은 때까지를 접촉 시간으로 친다(떨어진 뒤 판정을 기다린 contactGapSeconds는 빼고).
        float duration = Mathf.Max(contactLastTouch - contactStartTime, Time.fixedDeltaTime);
        int steps = Mathf.Max(1, contactSteps);
        Line($"울타리 접촉: @ {trace.Describe(contactStartDistance)} — {duration:0.0}초, 진입 {contactEntryKmh:0} km/h, " +
             $"끝날 때 {bike.ForwardSpeed * 3.6f:0} km/h, {how}. 벽 쪽으로 미는 시간 {contactPushTime:0.0}초, 최대 충격량 {contactPeakImpulse:0} N·s, " +
             $"조향 벽 반대쪽 {100f * steerAwaySteps / steps:0}% / 벽 쪽 {100f * steerIntoSteps / steps:0}%, 닿은 부분 '{contactPart}'");
    }

    private void EndWallApproach()
    {
        nearWall = false;
        Line($"벽 접근: @ {trace.Describe(wallStart)} (진입 {wallEntryKmh:0} km/h, 중심선에서 최대 {wallPeakOffset:0.0} m)");
    }

    private void Incident(string what, float distance, float speed, float offset)
    {
        incidentsTotal++;
        Line($"사고: {what} @ {trace.Describe(distance)} (속도 {speed * 3.6f:0} km/h, 중심선에서 {offset:0.0} m)");
    }

    private void Line(string text)
    {
        report.AppendLine(text);
        Debug.Log($"[RideRecorder] {text}");
    }

    // Play를 끄면 저장한다. OnDisable은 Play 종료 때 한 번 오고, OnDestroy까지 기다리면 다른 오브젝트가 먼저 사라져
    // 바이크 속도 같은 값을 읽을 수 없다.
    private void OnDisable()
    {
        if (saved || trace == null) return;
        saved = true;

        if (inContact) EndContact("Play 종료로 끝");
        if (nearWall) EndWallApproach();
        Line($"결과: 울타리 접촉 {contactsTotal}회, 사고 {incidentsTotal}건");

        string logs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs"));
        string tracePath = Path.Combine(logs, $"RideTrace_{runStamp}.csv");
        trace.Save(tracePath);
        // 이력 파일은 덧붙이기라 BOM은 파일이 처음 만들어질 때 한 번만 들어간다.
        File.AppendAllText(Path.Combine(logs, "RideHistory.txt"),
            $"=== {runStamp} (상세 기록: RideTrace_{runStamp}.csv) ==={System.Environment.NewLine}{report}{System.Environment.NewLine}",
            new UTF8Encoding(true));
        Debug.Log($"[RideRecorder] 저장 — {tracePath}");
    }
}
