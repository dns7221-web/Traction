using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성: 랩 판정 / 체크포인트 / 코스 이탈 / 리스폰을 한 곳에서 담당한다.
//
// TractionTrackPath 주석에 적어둔 "이후 랩 판정·리스폰·코스 이탈 판정이 전부 같은 곡선을 읽어야
// 한다"의 그 부분이다. 넷 다 결국 "지금 트랙의 어디쯤에 있는가" 하나에서 파생되므로, 중심선 위의
// 최근접 지점을 찾는 계산 하나만 두고 나머지는 거기서 뽑아낸다.
//
// 콜라이더 게이트(트리거 박스)를 안 쓴 이유:
// 1) 30 m/s에서 한 물리 스텝이 0.6 m다. 얇은 트리거는 놓치고, 두껍게 만들면 코너에서 인접
//    체크포인트와 겹친다. 중심선 투영은 애초에 통과를 놓칠 수 없다.
// 2) 트랙을 다시 그릴 때마다 게이트를 손으로 다시 배치해야 한다. 곡선에서 파생시키면 트랙을
//    바꾸는 순간 체크포인트도 같이 따라온다 — 지금처럼 레이아웃을 통째로 갈아엎을 때 이게 전부다.
// 3) 코스 이탈 판정에 필요한 "중심선까지의 거리"가 같은 계산에서 공짜로 나온다.
[DisallowMultipleComponent]
public class TractionRaceDirector : MonoBehaviour
{
    [Header("참조")]
    [SerializeField] private TractionTrackPath track;
    [Tooltip("진행도를 추적할 대상. 보통 바이크의 Rigidbody가 달린 오브젝트.")]
    [SerializeField] private Transform target;

    [Header("레이스")]
    [Tooltip("한 랩을 몇 개의 섹터로 나눌지. 섹터를 전부 밟아야 랩이 인정되므로, 코스를 가로질러 결승선만 다시 밟는 컷을 막는다.")]
    [SerializeField, Range(2, 8)] private int sectorCount = 4;

    [Header("코스 이탈")]
    [Tooltip("중심선에서 이만큼 더 벗어나면 이탈로 본다. 노면 절반폭 + 갓길에 더해지는 여유분(m).")]
    [SerializeField] private float offTrackMargin = 1.5f;

    [Header("리스폰")]
    [Tooltip("리스폰 키. 넘어졌을 때 R(제자리 세우기)과 달리 마지막으로 정상 주행하던 트랙 위로 되돌린다.")]
    [SerializeField] private Key respawnKey = Key.T;
    [Tooltip("리스폰 지점을 진행 방향 기준 몇 m 뒤로 물릴지. 코너에서 실수했는데 코너 한복판에 다시 놓이면 그대로 또 나간다.")]
    [SerializeField] private float respawnSetback = 25f;

    // 추가 생성: 트랙에서 완전히 벗어났거나 처음부터 다시 달리고 싶을 때. T(마지막 정상 지점)와
    // 역할이 다르다 — T는 실수 한 번을 물리는 것이고, 이쪽은 레이스 자체를 다시 시작하는 것이다.
    [Tooltip("스타트 라인으로 복귀하는 키. 랩 카운터와 현재 랩 타임은 초기화되지만 베스트 랩은 남는다.")]
    [SerializeField] private Key restartKey = Key.F5;

    // 추가 생성(17일차): 점프 연습. 누를 때마다 지금 위치에서 다음 점프 피처(테이블탑·크레스트) 앞 도움닫기 자리에 세운다.
    // 테이블탑 넘어짐을 자동 주행 없이 확인하려면 점프대에 같은 조건으로 여러 번 들어가 봐야 하는데, 한 바퀴를 돌아오면
    // 매번 1분이 걸리고 진입 조건(앞 코너 탈출 자세)도 달라진다. 정지 상태에서 출발하므로 W를 누르고 있으면 매번 같은 속도로 들어간다.
    [Tooltip("점프 연습 키. 다음 점프 피처 앞 도움닫기 자리에 세운다.")]
    [SerializeField] private Key jumpPracticeKey = Key.F6;
    [Tooltip("점프 피처 시작 몇 m 앞에 세울지. 바로 앞 피처와 5 m보다 가까워지면 그 끝 5 m 뒤로 줄인다(요철 위에 세우지 않게).")]
    [SerializeField] private float jumpPracticeRunUp = 150f;
    [Tooltip("이 반경(m)보다 좁은 코너는 도움닫기에 넣지 않는다. 조향 없이 W만 눌러도 점프대에 똑바로 들어가게 하려는 것이다.")]
    [SerializeField] private float jumpPracticeStraightRadius = 300f; // 추가 생성(17일차)

    // 추가 생성: 게임 시작 시 동작.
    [Header("시작")]
    [Tooltip("Play를 누르면 바이크를 스타트 라인에 세운다. 트랙을 바꿔도 바이크를 손으로 옮길 필요가 없다.")]
    [SerializeField] private bool placeAtStartOnPlay = true;
    [Tooltip("스타트 라인에 세운 바이크에 플레이어를 바로 태운다.")]
    [SerializeField] private bool mountPlayerOnPlay = true;

    // 추가 생성(14일차): 아케이드식 울타리 처리.
    [Header("울타리·사고")]
    [Tooltip("켜면 시작할 때 바이크에 TractionBarrierScrape(스치면 불꽃·감속, 넘어지지 않음)를, 이 오브젝트에 " +
             "TractionCrashSequence(세게 박거나 넘어지면 사고 연출 뒤 자동 리스폰)를 붙인다. 이미 붙어 있으면 그것을 쓴다.")]
    [SerializeField] private bool arcadeBarrier = true;

    [Header("표시")]
    [SerializeField] private bool showHud = true;
    [SerializeField] private Key hudToggleKey = Key.F4;

    // 중심선 샘플과 각 샘플까지의 누적 거리. 진행도·랩·리스폰이 전부 이 두 배열을 읽는다.
    private List<Vector3> centerline;
    private float[] cumulative;
    private float totalLength;
    private float spacing;

    private Rigidbody targetBody;
    private int nearestIndex = -1;
    private bool[] sectorVisited;
    private int lastSector = -1;

    private float lapStartTime;
    private int lapsCompleted;
    private float bestLapTime = float.PositiveInfinity;
    private float lastLapTime;
    private int lastValidIndex;

    public int LapsCompleted => lapsCompleted;
    public float CurrentLapTime => Time.time - lapStartTime;
    public float BestLapTime => bestLapTime;
    public float ProgressRatio => totalLength > 0f && nearestIndex >= 0 ? cumulative[nearestIndex] / totalLength : 0f;
    public float DistanceFromCenter { get; private set; }
    // 추가 생성: 자동 측정(TractionPhysicsProbe)이 쓰는 트랙 좌표. 피처가 "중심선 몇 m"로 정의되므로 같은 좌표로 읽는다.
    public float TotalLength => totalLength;
    public float DistanceAlongTrack => nearestIndex >= 0 && cumulative != null ? cumulative[nearestIndex] : 0f;

    // 추가 생성: 중심선 거리 distance의 지점. 측정 도구가 앞쪽 목표점을 잡아 조향할 때 쓴다.
    public Vector3 PointAtDistance(float distance)
    {
        return centerline[IndexAtDistance(distance)];
    }

    // 추가 생성: 중심선 거리 distance 지점에 트랙 방향으로 세운다.
    public void PlaceAtDistance(float distance)
    {
        if (centerline == null || centerline.Count < 2) return;
        PlaceAt(IndexAtDistance(distance));
    }

    // 누적 거리 배열에서 이분 탐색. 폐루프라 음수나 한 바퀴 넘는 값은 감아서 쓴다.
    private int IndexAtDistance(float distance)
    {
        float d = Mathf.Repeat(distance, Mathf.Max(0.01f, totalLength));
        int index = System.Array.BinarySearch(cumulative, d);
        if (index < 0) index = Mathf.Min(~index, centerline.Count - 1);
        return index;
    }
    public bool IsOffTrack { get; private set; }

    // 추가 생성(14일차): 바이크를 트랙 위에 옮겨 놓을 때마다(T 리스폰·F5 재시작·시작 배치·사고 뒤 복귀) 알린다.
    // 사고 연출(TractionCrashSequence)이 "연출 도중 다른 쪽이 먼저 옮겼다"를 알고 두 번 옮기지 않게 하려고 둔다.
    public event System.Action Respawned;

    private void Awake()
    {
        if (track == null) track = FindFirstObjectByType<TractionTrackPath>();
        if (target != null) targetBody = target.GetComponent<Rigidbody>();
        BuildCenterline();
        SetUpArcadeBarrier();
    }

    // 추가 생성(14일차): 울타리 스치기 처리를 바이크에, 사고 연출을 이 오브젝트에 붙이고 서로 연결한다.
    // 씬 파일에 컴포넌트를 추가하지 않고 실행할 때 붙이는 이유: 씬에는 사용자가 직접 바꾼 값들이 커밋되지 않은 채 섞여 있어서
    // 씬 변경을 따로 골라 커밋해야 한다. 레이스를 여는 이 오브젝트가 "이 레이스의 규칙"으로 붙이면 씬을 건드리지 않고,
    // 자동 완주 테스트도 사람과 같은 규칙으로 달린다.
    private void SetUpArcadeBarrier()
    {
        if (!arcadeBarrier || target == null) return;
        TractionBikeController bike = target.GetComponent<TractionBikeController>();
        if (bike == null) return;

        if (bike.GetComponent<TractionBarrierScrape>() == null) bike.gameObject.AddComponent<TractionBarrierScrape>();
        TractionCrashSequence crash = GetComponent<TractionCrashSequence>();
        if (crash == null) crash = gameObject.AddComponent<TractionCrashSequence>();
        crash.Bind(this, bike);
    }

    // 수정: 코루틴으로 바꿨다. 시작 시 스타트 라인 배치와 자동 탑승을 하기 위해서다.
    private IEnumerator Start()
    {
        lapStartTime = Time.time;

        // 추가 생성: 트랙을 갈아엎어도 바이크를 손으로 옮길 필요가 없도록 시작 시 스타트 라인에 세운다.
        if (!placeAtStartOnPlay) yield break;
        RestartFromStart();

        // 한 프레임 기다린다. TractionRideController.Start가 플레이어를 "걷는 상태"로 초기화하는데,
        // Start끼리는 실행 순서가 정해져 있지 않아서 같은 프레임에 태우면 바로 다시 내려질 수 있다.
        yield return null;
        if (!mountPlayerOnPlay || target == null) yield break;

        TractionRideController rider = FindFirstObjectByType<TractionRideController>();
        TractionBikeController bike = target.GetComponent<TractionBikeController>();
        if (rider != null && bike != null) rider.MountBike(bike);
    }

    // 중심선을 한 번만 뽑아서 캐시한다. SampleCenterline()은 3.9km / 0.8m 간격이면 약 5000개를
    // 만드는데, 이걸 매 프레임 다시 뽑으면 그것만으로 프레임을 다 쓴다.
    private void BuildCenterline()
    {
        if (track == null) return;

        centerline = track.SampleCenterline();
        if (centerline == null || centerline.Count < 2) return;

        spacing = track.SampleSpacing;
        cumulative = new float[centerline.Count];
        float sum = 0f;
        for (int i = 1; i < centerline.Count; i++)
        {
            sum += Vector3.Distance(centerline[i - 1], centerline[i]);
            cumulative[i] = sum;
        }
        // 폐루프면 마지막 샘플에서 첫 샘플로 돌아오는 구간까지가 한 바퀴다.
        totalLength = sum + Vector3.Distance(centerline[centerline.Count - 1], centerline[0]);
        sectorVisited = new bool[sectorCount];
    }

    private void FixedUpdate()
    {
        if (centerline == null || centerline.Count < 2 || target == null) return;

        nearestIndex = FindNearestIndex(target.position);
        DistanceFromCenter = HorizontalDistance(target.position, centerline[nearestIndex]);
        IsOffTrack = DistanceFromCenter > track.RoadHalfWidth + track.ShoulderWidth + offTrackMargin;
        if (!IsOffTrack)
        {
            // 마지막으로 "정상 주행 중"이던 지점. 리스폰이 여기로 되돌린다.
            lastValidIndex = nearestIndex;
        }

        UpdateSectors();
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null) return;

        if (kb[respawnKey].wasPressedThisFrame) Respawn();
        if (kb[restartKey].wasPressedThisFrame) RestartFromStart();
        if (kb[hudToggleKey].wasPressedThisFrame) showHud = !showHud;
        if (kb[jumpPracticeKey].wasPressedThisFrame) PlaceBeforeNextJump(); // 추가 생성(17일차)
    }

    // 추가 생성(17일차): 점프 연습(jumpPracticeKey). 지금 거리보다 앞에 있는 첫 점프 피처를 고르고(없으면 한 바퀴 감아서 첫 것),
    // 그 앞 도움닫기 자리에 세운다. 도움닫기 거리는 바로 앞 피처 끝과 겹치지 않게 줄인다 — 능선 코스의 첫 테이블탑은 앞 150 m 안에
    // 요철이 끝나므로, 요철 위에 세우면 출발 자세가 매번 달라진다. 같은 피처 안에 들어 있는 피처(능선 Hill 안의 Crest)는 앞 피처로 치지 않는다.
    private void PlaceBeforeNextJump()
    {
        if (track == null || centerline == null || centerline.Count < 2) return;

        float here = DistanceAlongTrack;
        bool found = false;
        TractionTrackFeature next = default;
        float bestAhead = float.PositiveInfinity;
        foreach (TractionTrackFeature f in track.Features)
        {
            if (f.kind != TractionFeatureKind.Tabletop && f.kind != TractionFeatureKind.Crest) continue;
            // 지금 위치에서 그 피처 시작까지 앞쪽 거리(한 바퀴 감기). 1 m 이내는 방금 세운 자리로 보고 건너뛴다 — 연달아 누르면 다음 점프로 넘어간다.
            float ahead = Mathf.Repeat(f.startDistance - jumpPracticeRunUp - here, totalLength);
            if (ahead < 1f) ahead += totalLength;
            if (ahead < bestAhead)
            {
                bestAhead = ahead;
                next = f;
                found = true;
            }
        }
        if (!found) return;

        float runUp = jumpPracticeRunUp;
        foreach (TractionTrackFeature f in track.Features)
        {
            if (f.EndDistance > next.startDistance || f.startDistance >= next.startDistance) continue;
            runUp = Mathf.Min(runUp, next.startDistance - f.EndDistance - 5f);
        }
        // 수정(17일차): 도움닫기는 점프 앞 직선 안에서만 잡는다. 능선 코스 첫 테이블탑은 앞 60 m만 직선이고 그 앞이 반경 45 m
        // 우코너라, 150 m 앞에 세우면 W만 눌러서는 코너 바깥 울타리에 박혔다(직접 주행 시험 첫 실행). 점프 시작에서 거꾸로 걸어가며
        // 반경이 jumpPracticeStraightRadius보다 좁아지는 곳에서 멈춘다. 반경은 레이스 디렉터와 같은 8 m 현 기준(TractionTrackPath.RadiusAt)이다.
        int startIndex = IndexAtDistance(next.startDistance);
        float straight = 0f;
        for (int k = 1; k < centerline.Count && straight < runUp; k++)
        {
            int i = (startIndex - k + centerline.Count) % centerline.Count;
            if (track.RadiusAt(centerline, i) < jumpPracticeStraightRadius) break;
            straight += Vector3.Distance(centerline[i], centerline[(i + 1) % centerline.Count]);
        }
        runUp = Mathf.Max(20f, Mathf.Min(runUp, straight));
        PlaceAtDistance(next.startDistance - runUp);
        Debug.Log($"[RaceDirector] 점프 연습: {next.kind} {next.startDistance:0} m 앞 {runUp:0} m에 세움");
    }

    // 추가 생성: 임의 지점(바퀴 접지점 등)에서 중심선까지의 수평 거리. TractionSurfaceGrip이
    // 바퀴마다 노면 재질을 판정할 때 쓴다.
    //
    // 바퀴는 차체 중심에서 1m 남짓 떨어져 있을 뿐이라, 이번 스텝의 최근접 인덱스 앞뒤 몇 m만
    // 훑으면 된다. 같은 "트랙 어디쯤인가" 계산을 그립 쪽에서 따로 또 하지 않으려고 여기에 뒀다.
    // 아직 최근접 지점이 없으면(첫 스텝, 리스폰 직후) 차체 기준 거리로 대신한다.
    public float DistanceFromCenterAt(Vector3 position)
    {
        if (centerline == null || centerline.Count < 2 || nearestIndex < 0) return DistanceFromCenter;

        int count = centerline.Count;
        int window = Mathf.Max(4, Mathf.CeilToInt(4f / Mathf.Max(0.1f, spacing)));
        float bestSqr = float.PositiveInfinity;
        for (int offset = -window; offset <= window; offset++)
        {
            int i = ((nearestIndex + offset) % count + count) % count;
            bestSqr = Mathf.Min(bestSqr, HorizontalSqrDistance(position, centerline[i]));
        }
        return Mathf.Sqrt(bestSqr);
    }

    // 추가 생성(19일차): 임의 지점(바퀴 접지점)이 중심선 위 몇 m인지. 노면 구간(TractionSurfaceZone)이 앞뒤 바퀴를 따로 판정할 때 쓴다.
    // DistanceFromCenterAt과 같은 이유로 이번 스텝의 최근접 인덱스 앞뒤 몇 m만 훑는다.
    public float DistanceAlongAt(Vector3 position)
    {
        if (centerline == null || centerline.Count < 2 || nearestIndex < 0) return DistanceAlongTrack;

        int count = centerline.Count;
        int window = Mathf.Max(4, Mathf.CeilToInt(4f / Mathf.Max(0.1f, spacing)));
        int best = nearestIndex;
        float bestSqr = float.PositiveInfinity;
        for (int offset = -window; offset <= window; offset++)
        {
            int i = ((nearestIndex + offset) % count + count) % count;
            float sqr = HorizontalSqrDistance(position, centerline[i]);
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            best = i;
        }
        return cumulative[best];
    }

    // 최근접 샘플 찾기. 직전 인덱스 주변만 훑는다.
    //
    // 전수 탐색은 5000개 × 50fps = 초당 25만 번인데, 실제로는 한 물리 스텝에 최대 0.6 m(30 m/s ×
    // 0.02 s)밖에 못 움직이므로 직전 위치에서 한 칸 남짓 벗어날 수가 없다. 국소 탐색으로 충분하다.
    // 다만 리스폰이나 첫 프레임처럼 위치가 순간이동한 경우에는 국소 탐색이 엉뚱한 곳에 붙으므로,
    // 찾은 지점이 너무 멀면 전수 탐색으로 되돌아간다.
    private int FindNearestIndex(Vector3 position)
    {
        int count = centerline.Count;
        if (nearestIndex < 0) return FindNearestBruteForce(position);

        int window = Mathf.Max(8, Mathf.CeilToInt(30f / Mathf.Max(0.1f, spacing)));
        int best = nearestIndex;
        float bestSqr = float.PositiveInfinity;
        for (int offset = -window; offset <= window; offset++)
        {
            int i = ((nearestIndex + offset) % count + count) % count;
            float sqr = HorizontalSqrDistance(position, centerline[i]);
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = i;
            }
        }

        // 국소 탐색 반경 밖으로 벗어났다 = 순간이동했거나 트랙에서 크게 떨어졌다.
        float reach = window * spacing;
        if (bestSqr > reach * reach) return FindNearestBruteForce(position);
        return best;
    }

    private int FindNearestBruteForce(Vector3 position)
    {
        int best = 0;
        float bestSqr = float.PositiveInfinity;
        for (int i = 0; i < centerline.Count; i++)
        {
            float sqr = HorizontalSqrDistance(position, centerline[i]);
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = i;
            }
        }
        return best;
    }

    // 섹터를 전부 밟은 상태에서 마지막 섹터 → 첫 섹터로 넘어갈 때만 한 랩으로 센다.
    // 이 조건이 없으면 결승선 근처에서 앞뒤로 왔다갔다 하는 것만으로 랩이 계속 올라간다.
    private void UpdateSectors()
    {
        int sector = Mathf.Clamp(Mathf.FloorToInt(ProgressRatio * sectorCount), 0, sectorCount - 1);
        if (sector == lastSector) return;

        if (lastSector == sectorCount - 1 && sector == 0)
        {
            if (AllSectorsVisited())
            {
                CompleteLap();
            }
            System.Array.Clear(sectorVisited, 0, sectorVisited.Length);
        }

        sectorVisited[sector] = true;
        lastSector = sector;
    }

    private bool AllSectorsVisited()
    {
        for (int i = 0; i < sectorVisited.Length; i++)
        {
            if (!sectorVisited[i]) return false;
        }
        return true;
    }

    private void CompleteLap()
    {
        lastLapTime = Time.time - lapStartTime;
        if (lastLapTime < bestLapTime) bestLapTime = lastLapTime;
        lapsCompleted++;
        lapStartTime = Time.time;
    }

    // 마지막으로 정상 주행하던 지점보다 조금 뒤에, 트랙 방향으로 세워 놓는다.
    [ContextMenu("Respawn")]
    public void Respawn()
    {
        if (centerline == null || centerline.Count < 2 || target == null) return;

        int back = Mathf.Max(1, Mathf.RoundToInt(respawnSetback / Mathf.Max(0.1f, spacing)));
        int index = ((lastValidIndex - back) % centerline.Count + centerline.Count) % centerline.Count;
        PlaceAt(index);
    }

    // 추가 생성: 스타트 라인으로 되돌리고 레이스를 다시 시작한다(F5).
    // 베스트 랩은 지우지 않는다 — 그건 이번 주행의 상태가 아니라 세션 전체의 기록이고,
    // 재시작할 때마다 날아가면 기록으로서 의미가 없다.
    public void RestartFromStart()
    {
        if (centerline == null || centerline.Count < 2) BuildCenterline();
        if (centerline == null || centerline.Count < 2) return;

        PlaceAt(0);
        lapsCompleted = 0;
        lastLapTime = 0f;
        lapStartTime = Time.time;
        if (sectorVisited != null) System.Array.Clear(sectorVisited, 0, sectorVisited.Length);
        lastSector = -1;
    }

    // 스타트 지점에 세우고 베스트 랩까지 포함해 전부 초기화한다.
    // 트랙 레이아웃을 새로 그린 뒤에는 이전 기록이 다른 코스의 것이므로 같이 지워야 한다.
    [ContextMenu("Place At Start")]
    public void PlaceAtStart()
    {
        RestartFromStart();
        bestLapTime = float.PositiveInfinity;
    }

    private void PlaceAt(int index)
    {
        Vector3 point = centerline[index];
        Vector3 ahead = centerline[(index + 5) % centerline.Count];
        Vector3 forward = ahead - point;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;

        // 중심선의 Y는 컨트롤 포인트에서 온 값이라 실제 카빙된 노면 높이와 조금 다를 수 있다.
        // 위에서 아래로 쏴서 진짜 지면을 찾는다. 대상 자신의 콜라이더는 걸러낸다 — 안 그러면
        // 차체 위쪽을 지면으로 읽고 바이크를 자기 키만큼 공중에 띄운다. TractionBikeController의
        // SnapToGround가 같은 함정을 밟았던 것과 같은 이유다.
        Vector3 origin = point + Vector3.up * 100f;
        float groundY = point.y;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 300f);
        float best = float.NegativeInfinity;
        foreach (RaycastHit hit in hits)
        {
            if (targetBody != null && hit.collider.attachedRigidbody == targetBody) continue;
            best = Mathf.Max(best, hit.point.y);
        }
        if (!float.IsNegativeInfinity(best)) groundY = best;

        Vector3 position = new Vector3(point.x, groundY + 1f, point.z);
        Quaternion rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);

        if (targetBody != null)
        {
            targetBody.linearVelocity = Vector3.zero;
            targetBody.angularVelocity = Vector3.zero;
            targetBody.position = position;
            targetBody.rotation = rotation;
        }
        target.SetPositionAndRotation(position, rotation);

        // 순간이동했으므로 국소 탐색 캐시를 버린다.
        nearestIndex = -1;
        lastValidIndex = index;
        Respawned?.Invoke(); // 추가 생성(14일차)
    }

    private static float HorizontalSqrDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        return Mathf.Sqrt(HorizontalSqrDistance(a, b));
    }

    private static string FormatTime(float seconds)
    {
        if (float.IsInfinity(seconds) || seconds <= 0f) return "--:--.---";
        int minutes = Mathf.FloorToInt(seconds / 60f);
        float rest = seconds - minutes * 60f;
        return $"{minutes}:{rest:00.000}";
    }

    // 추가 생성(20일차): 다운힐처럼 랩이 없는 장면에서 끈다.
    public bool ShowHud
    {
        get => showHud;
        set => showHud = value;
    }

    private void OnGUI()
    {
        if (!showHud || centerline == null || centerline.Count < 2) return;

        // 수정(20일차): 오른쪽 위는 렉 미터(com.dhs.lagmeter, 위치 고정) 자리라 겹쳤다. 위쪽 가운데로 옮긴다.
        const float Width = 230f;
        GUILayout.BeginArea(new Rect((Screen.width - Width) * 0.5f, 12f, Width, 150f), GUI.skin.box);
        GUILayout.Label($"LAP {lapsCompleted + 1}   {ProgressRatio * 100f:0}%");
        GUILayout.Label($"현재   {FormatTime(CurrentLapTime)}");
        GUILayout.Label($"직전   {FormatTime(lastLapTime)}");
        GUILayout.Label($"베스트 {FormatTime(bestLapTime)}");
        if (IsOffTrack)
        {
            GUI.contentColor = Color.red;
            GUILayout.Label($"코스 이탈 — {respawnKey} 리스폰");
            GUI.contentColor = Color.white;
        }
        GUILayout.EndArea();
    }

    // 체크포인트(섹터 경계)를 씬 뷰에 그린다. 숫자로만 있으면 어디가 섹터 경계인지 안 보인다.
    private void OnDrawGizmosSelected()
    {
        if (centerline == null || centerline.Count < 2) return;

        Gizmos.color = Color.cyan;
        for (int s = 0; s < sectorCount; s++)
        {
            int index = Mathf.Clamp(Mathf.RoundToInt(centerline.Count * (s / (float)sectorCount)), 0, centerline.Count - 1);
            Vector3 point = centerline[index];
            Vector3 ahead = centerline[(index + 5) % centerline.Count] - point;
            Vector3 side = Vector3.Cross(Vector3.up, ahead.normalized) * (track != null ? track.RoadHalfWidth : 6f);
            Gizmos.DrawLine(point - side, point + side);
            Gizmos.DrawWireSphere(point, 2f);
        }
    }
}
