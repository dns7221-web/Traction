using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// 라이더 IK 소켓 4개(핸들 그립 좌/우, 발판 좌/우)를 모델 형상에서 찾아 놓는다.
//
// 왜 필요한가 — TractionRiderIKBuilder는 소켓을 시트 기준 하드코딩 오프셋(±0.25, 0.15, 0.55)으로
// 놓았다. 그 값들은 4일차 리스케일(휠베이스 1.78m) 이전 수치이고, 애초에 눈대중이었다. 4일차에
// "눈대중 배율 2.5~3.5 vs 실제 1.398"로 반나절을 쓴 것과 같은 부류의 문제다.
//
// 이름으로는 못 찾는다. SuperMotors_9_의 부품 13개가 전부 _001 ~ _013이라 handlebar 같은 단서가
// 하나도 없다. 5일차에 바퀴를 이름이 아니라 z 간격 1.266m로 판별한 것과 같은 상황이다.
//
// 그래서 기하로 찾는다. 소켓은 "어떤 부품 위의 한 점"이 아니라 리그 좌표계에서의 극점이다 —
// 그립은 시트보다 위이고 앞쪽인 영역에서 가장 바깥, 발판은 시트보다 아래이고 휠베이스 안쪽인
// 영역에서 가장 바깥. 기준선(시트 높이, 휠베이스, 축 위치)은 리그가 이미 전부 알고 있으므로
// 새로 정해야 할 마법의 숫자가 없다.
//
// 계산은 전부 바이크 루트의 로컬 축에서 한다. Renderer.bounds는 월드 축 정렬 상자라, 그걸 다시
// 리그 축으로 감싸면 5일차에 휠 반지름이 두 번 부풀었던 함정을 그대로 밟는다.
public static class TractionRiderSocketFitter
{
    // TractionRiderIKBuilder.Limbs가 참조하는 이름과 반드시 같아야 한다. 어긋나면 빌더가 소켓을
    // 못 찾고 자기 추정치로 새로 만들어, 여기서 맞춘 값이 조용히 버려진다.
    internal const string GripLeftName = "SKT_Grip_L";
    internal const string GripRightName = "SKT_Grip_R";
    internal const string PegLeftName = "SKT_Peg_L";
    internal const string PegRightName = "SKT_Peg_R";

    // |x|를 1cm 칸으로 나눠 바깥부터 훑는다. 극점 하나가 아니라 "실체가 있는 가장 바깥 덩어리"를
    // 찾기 위한 것이다 — 미러 지지대나 브레이크 레버 끝처럼 가느다란 것은 한 칸에 정점이 몇 개
    // 안 들어오므로 저절로 떨어져 나간다. 5일차에 바퀴 트레드를 각도 조각으로 훑으면서 "평균이
    // 아니라 바깥을 추적한다"고 한 것과 같은 수다.
    private const float BinSize = 0.01f;
    private const int MinBinVertices = 12;

    // 고른 칸에서 안쪽으로 이만큼까지의 정점을 모아 단면 중심을 낸다. 봉의 중심선을 얻기 위한 것.
    private const float ClusterDepth = 0.10f;

    // 그 슬랩을 다시 z로 쪼갤 때, 이보다 벌어지면 다른 부품으로 본다. 발판 단면(지름 3cm 안팎)
    // 안에서는 정점 간격이 이보다 훨씬 촘촘하므로 제 몸이 쪼개지지는 않는다.
    private const float ClusterGapZ = 0.04f;

    // 그립을 안쪽으로 당기는 양. 손은 바 끝 캡이 아니라 봉을 잡는다.
    private const float GripInset = 0.03f;

    // 발판 판정: 고른 덩어리의 z 폭이 이보다 넓으면 발판이 아니라 배기관이나 엔진 케이스다.
    // 발판은 옆으로 튀어나온 짧은 막대라 z로 길지 않고, 배기관은 정확히 그 반대다.
    private const float MaxPegSpanZ = 0.18f;

    // 편하게 핸들을 잡은 자세로 보는 리치 사용률. 100%면 팔을 다 편 것이고, 너무 낮으면 이번엔
    // 팔이 접힌다. 리스케일러도 같은 기준을 쓰므로 여기 한 곳에 둔다.
    internal const float ComfortableReachRatio = 0.80f;

    // 발판 위에서 발목까지. 소켓이 겨냥하는 IK 팁은 Foot 본(발목)이지 신발 바닥이 아니다.
    // 이 파일에서 형상으로 못 구하고 값을 정해야 하는 유일한 숫자이므로, 핸들로 만지는 걸
    // 전제로 작게 잡았다.
    private const float PegRise = 0.06f;
    // 추가 생성(14일차): 포워드 컨트롤로 볼 구간의 시작(안장보다 이만큼 앞부터). 엉덩이 바로 아래·뒤의 부품을 빼려는 값이다.
    private const float ForwardControlMinZ = 0.25f;

    // 추가 생성(14일차): 발판 소켓만 다시 맞춘다. 손잡이 소켓에 해 둔 손목 각도·손바닥 깊이 보정을 건드리지 않으려고 따로 둔다.
    [MenuItem("Tools/Traction/라이더 설정/Fit Rider Pegs", false, 67)]
    public static void FitRiderPegsMenu()
    {
        TractionBikeController bike = Object.FindFirstObjectByType<TractionBikeController>(FindObjectsInactive.Include);
        if (bike == null)
        {
            Debug.LogError("[Traction] 씬에 바이크 리그(TractionBikeController)가 없다.");
            return;
        }
        FitSockets(bike, null, fitGrips: false, fitPegs: true);
    }

    [MenuItem("Tools/Traction/라이더 설정/Fit Rider Sockets", false, 66)]
    public static void FitRiderSocketsMenu()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null
            ? selected.GetComponentInParent<TractionBikeController>()
            : Object.FindFirstObjectByType<TractionBikeController>(FindObjectsInactive.Include);

        if (bike == null)
        {
            Debug.LogError("[Traction] 씬에 바이크 리그(TractionBikeController)가 없다.");
            return;
        }

        FitSockets(bike, null);
    }

    // 소켓 4개를 만들고(없으면) 형상에서 찾은 위치로 옮긴다.
    //
    // restrictTo에 트랜스폼을 주면 그 아래 메시만 본다. 자동 판별이 엉뚱한 걸 집었을 때 쓰는
    // 탈출구로, 휠 에디터의 Fit Wheels From Selection과 같은 발상이다 — 사용자가 직접 가리킨
    // 부품을 읽는 건 어떤 휴리스틱보다도 확실하므로, 이 경로는 판단을 아예 하지 않는다.
    //
    // fitGrips / fitPegs로 한 쌍만 맞출 수 있다. IK 빌더가 이걸 쓴다 — 소켓 넷 중 일부만 없어진
    // 상태에서 넷을 다 다시 맞추면 살아남은 쪽에 해둔 미세조정이 조용히 사라진다.
    internal static void FitSockets(TractionBikeController bike, Transform[] restrictTo,
        bool fitGrips = true, bool fitPegs = true)
    {
        Transform root = bike.transform;

        if (!TractionBikeSetup.TryMeasureModelBounds(root, out Bounds model))
        {
            Debug.LogError($"[Traction] '{root.name}' 아래에서 렌더러를 찾지 못했다.");
            return;
        }

        if (!TryGatherVertices(root, restrictTo, out List<Vector3> vertices))
        {
            return;
        }

        Vector3 seat = root.InverseTransformPoint(bike.SeatAnchor.position);

        // 앞뒤 축의 z. 발판 탐색 구간을 휠베이스 안쪽으로 가두는 데 쓴다. 바깥으로 열어두면
        // 앞 포크나 뒤 머플러 끝이 후보가 된다.
        if (!TryGetAxleRange(root, out float rearZ, out float frontZ))
        {
            Debug.LogError("[Traction] 휠 콜라이더 앞/뒤를 찾을 수 없다. 리그를 먼저 세울 것.");
            return;
        }

        // 라이더에서 팔·다리 길이와 앉았을 때의 어깨·골반 위치를 읽는다. 없거나 Humanoid가
        // 아니면 리치 검사 없이 진행한다 — 자동 판별의 정확도가 떨어질 뿐 못 쓰는 건 아니다.
        RiderReach reach = MeasureRiderReach(seat);

        SearchBand gripBand = new SearchBand(
            // 시트 높이에서 10cm를 빼고 시작한다. 초퍼는 핸들이 시트보다 확실히 위지만
            // 슈퍼모토·스트리트파이터는 시트와 비슷하거나 조금 아래다. 이 모델이 어느 쪽인지
            // 모델을 보기 전엔 알 수 없으므로 양쪽을 다 덮는다 — 대신 연료탱크가 대역에 들어오는데,
            // 탱크는 핸들바만큼 넓지 않아서 "가장 바깥"에서 지고, 진다는 게 이 방식의 요지다.
            minY: seat.y - 0.10f,
            maxY: model.max.y,
            minZ: seat.z,
            maxZ: model.max.z,
            maxSpanZ: 0f,
            inset: GripInset,
            rise: 0f);

        SearchBand pegBand = new SearchBand(
            // 지면선은 리그 원점(y=0)이 아니라 모델의 최저점이다. 5일차에 리스케일러가 이걸
            // 원점으로 가정해서 휠 기즈모가 차체 한가운데로 떠올랐다.
            minY: model.min.y,
            maxY: seat.y - 0.15f,
            minZ: rearZ,
            maxZ: frontZ,
            maxSpanZ: MaxPegSpanZ,
            inset: 0f,
            rise: PegRise);

        // 추가 생성: 탐색에 들어간 값을 먼저 통째로 찍는다. 못 찾았을 때 대역 자체가 말이 되는지
        // (시트가 엉뚱한 데 있지는 않은지, 모델 중심선이 x=0에서 얼마나 벗어나 있는지)를 봐야
        // 하는데, 그건 결과만 봐서는 알 수 없다.
        Debug.Log($"[Traction] 소켓 탐색 입력 — 정점 {vertices.Count}개, " +
                  $"시트 (x {seat.x:F3}, y {seat.y:F3}, z {seat.z:F3}), " +
                  $"모델 x [{model.min.x:F3}, {model.max.x:F3}] y [{model.min.y:F3}, {model.max.y:F3}] " +
                  $"z [{model.min.z:F3}, {model.max.z:F3}], 축 z [{rearZ:F3}, {frontZ:F3}], " +
                  $"손 리치 {reach.HandReach:F3} m, 발 리치 {reach.FootReach:F3} m " +
                  $"({(reach.HasRider ? "라이더에서 측정" : "라이더 없음 — 리치 검사 생략")})");

        bool gripOk = false, pegOk = false;
        float gripWidth = 0f, gripReach = 0f, pegWidth = 0f, pegReach = 0f;

        if (fitGrips)
        {
            gripOk = TryFitPair(root, vertices, gripBand, GripLeftName, GripRightName,
                reach.Anchor, reach.HandReach, out gripWidth, out gripReach, out string why);
            Report(gripOk, gripWidth, gripReach, reach.HandReach, "그립", why);

            // 위치가 정해진 뒤에 손목 각도와 손바닥 깊이를 얹는다. 순서가 뒤바뀌면 뒤로 물린
            // 만큼을 다음 피팅이 다시 봉 위로 되돌린다.
            if (gripOk)
            {
                OrientGrips(root, root.Find(GripLeftName), root.Find(GripRightName));
            }
        }

        if (fitPegs)
        {
            // 추가 생성(14일차): 안장 앞쪽(포워드 컨트롤) 구간을 먼저 본다.
            // 휠베이스 전체에서 "가장 바깥"을 고르면, 초퍼·크루저처럼 발판이 엔진 앞에 달린 바이크에서는 안장 뒤의 배기관·커버나
            // 안장 바로 아래 빈 공간 근처가 같이 후보가 된다. 이 모델에서 그렇게 잡힌 소켓은 바이크 메시에서 11~13 cm 떨어진
            // 허공이었고(Report Rider Fit), 라이더는 발을 엉덩이 밑에 접은 채(다리 길이의 32%) 탔다. 실제 발판은 안장보다
            // 약 50 cm 앞, 37 cm 아래의 크롬 막대였다(화면으로 확인). 앞쪽 구간에서 못 찾으면(스포츠 바이크의 백스텝처럼
            // 발판이 엉덩이 근처에 있는 경우) 예전 구간으로 다시 찾는다.
            SearchBand forwardBand = new SearchBand(
                minY: model.min.y,
                maxY: seat.y - 0.15f,
                minZ: seat.z + ForwardControlMinZ,
                maxZ: frontZ,
                maxSpanZ: MaxPegSpanZ,
                inset: 0f,
                rise: PegRise);
            pegOk = TryFitPair(root, vertices, forwardBand, PegLeftName, PegRightName,
                reach.Anchor, reach.FootReach, out pegWidth, out pegReach, out string forwardWhy);
            if (pegOk)
            {
                Debug.Log("[Traction] 발판: 안장 앞쪽(포워드 컨트롤) 구간에서 찾았다.");
                Report(pegOk, pegWidth, pegReach, reach.FootReach, "발판", forwardWhy);
            }
            else
            {
                pegOk = TryFitPair(root, vertices, pegBand, PegLeftName, PegRightName,
                    reach.Anchor, reach.FootReach, out pegWidth, out pegReach, out string why);
                Report(pegOk, pegWidth, pegReach, reach.FootReach, "발판", why);
            }
        }

        if (!gripOk && !pegOk)
        {
            Debug.LogError("[Traction] 아무것도 찾지 못했다. 하이라키에서 핸들바(또는 발판) 부품을 " +
                           "선택하고 Inspector의 'Fit Sockets From Selection'을 쓸 것.");
            return;
        }

        Selection.activeGameObject = root.gameObject;
    }

    // 소켓 4개가 존재하는지만 보장한다. IK 빌더가 부르는 경로 — 이미 있는 소켓은 손대지 않는다.
    // 핸들로 맞춰둔 위치를 빌더 재실행이 덮어쓰면 안 되기 때문이다. 새로 만든 게 하나라도 있으면
    // 그때만 형상에서 맞춘다.
    internal static void EnsureSockets(TractionBikeController bike,
        out Transform gripLeft, out Transform gripRight, out Transform pegLeft, out Transform pegRight)
    {
        Transform root = bike.transform;
        bool gripCreated = false, pegCreated = false;

        gripLeft = EnsureSocket(root, GripLeftName, ref gripCreated);
        gripRight = EnsureSocket(root, GripRightName, ref gripCreated);
        pegLeft = EnsureSocket(root, PegLeftName, ref pegCreated);
        pegRight = EnsureSocket(root, PegRightName, ref pegCreated);

        // 쌍 단위로 나눠 넘긴다. 그립만 없어졌다면 그립만 맞추고, 발판에 해둔 미세조정은 남긴다.
        if (gripCreated || pegCreated) FitSockets(bike, null, gripCreated, pegCreated);
    }

    // Scene 뷰 핸들. 왼쪽만 끌 수 있고 오른쪽은 x 반전으로 따라온다.
    //
    // 좌우가 어긋난 소켓은 어느 각도에서 봐도 보이지 않는 종류의 오차다 — 정면에서 보면 둘 다
    // 대칭으로 보이고, 옆에서 보면 하나가 다른 하나를 가린다. 5일차에 휠 축을 바이크 옆면
    // 평면에만 가둔 것과 같은 이유로 구속을 걸었고, 덤으로 맞출 것이 4개에서 2개로 준다.
    internal static void DrawSocketHandles(TractionBikeController bike)
    {
        Transform root = bike.transform;
        DrawSeatHandle(bike, root);
        DrawMirroredPair(root, GripLeftName, GripRightName, Color.cyan, "그립");
        DrawMirroredPair(root, PegLeftName, PegRightName, Color.magenta, "발판");
    }

    // 안장 핸들. 그립·발판 대역이 둘 다 여기서 시작하므로, 이 하나가 틀리면 나머지가 같이 틀린다.
    //
    // 리그에서 유일하게 아무것도 재지 않고 놓인 값이다 — TractionBikeSetup이 차체 높이의 72%라는
    // 비례로 찍고 로그에 "안장에 맞게 옮길 것"이라고만 남긴다. 그래서 다른 값들과 달리 자동으로
    // 맞출 방법이 없고, 대신 맞았는지 아닌지를 볼 수 있는 숫자를 옆에 띄운다.
    //
    // 바이크 옆면 평면에 가둔다. 안장은 중심선 위에 있고, 좌우로 어긋난 안장은 어느 각도에서 봐도
    // 보이지 않는다 — 5일차에 휠 축을 같은 이유로 같은 평면에 가뒀다.
    private static void DrawSeatHandle(TractionBikeController bike, Transform root)
    {
        Transform seat = bike.SeatAnchor;
        if (seat == null || seat == root) return;

        float size = HandleUtility.GetHandleSize(seat.position);
        Handles.color = Color.yellow;
        Handles.DrawWireDisc(seat.position, root.right, size * 0.1f);
        Handles.Label(seat.position + root.up * size * 0.35f, SeatSummary(bike));

        EditorGUI.BeginChangeCheck();
        Vector3 moved = Handles.Slider2D(seat.position, root.right, root.forward, root.up,
                                         size * 0.12f, Handles.SphereHandleCap, 0f);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(seat, "Move Seat Anchor");
            seat.position = moved;
        }
    }

    // 안장 위치를 읽을 수 있게 숫자로 내놓는다.
    //
    // 앞뒤 위치를 휠베이스 비율이 아니라 뒷축으로부터의 거리로 낸다. 처음에 비율로 냈다가 이
    // 모델에서 틀렸는데, 이유가 차종에 있다 — 초퍼는 포크가 길게 누워 앞바퀴만 멀리 나가므로
    // 휠베이스가 부풀고, 라이더 위치는 그대로인데 비율만 작게 나온다. 뒷축에서 앞으로 얼마인지는
    // 그 영향을 안 받는다.
    //
    // 범위를 붙이지 않는다. 안장 높이도 앞뒤 위치도 차종에 따라 크게 달라서, 여기 적어둔 범위는
    // 검산이 아니라 잘못된 확신이 된다. 실제로 표준 오토바이 범위를 적어놨다가 멀쩡한 초퍼 안장을
    // 틀렸다고 판정했다. 판정할 수 있는 건 아래 리치뿐이고, 그건 라이더에서 잰다.
    internal static string SeatSummary(TractionBikeController bike)
    {
        Transform root = bike.transform;
        Transform seat = bike.SeatAnchor;
        if (seat == null || seat == root) return "안장 앵커 없음";

        Vector3 local = root.InverseTransformPoint(seat.position);
        if (!TryGetGroundLine(root, out float groundY) ||
            !TryGetAxleRange(root, out float rearZ, out float frontZ))
        {
            return $"안장 (y {local.y:F3}, z {local.z:F3}) — 휠이 없어 검산 불가";
        }

        // warn: false — 이 요약은 Inspector와 Scene 뷰가 매 리페인트마다 부른다. 경고를 켜두면
        // 라이더가 없는 씬에서 콘솔이 초당 수십 줄로 채워진다.
        RiderReach reach = MeasureRiderReach(local, false);
        string reachNote = reach.HandReach > 0f
            ? $"   손 리치 {reach.HandReach:F3} m / 발 리치 {reach.FootReach:F3} m"
            : "   라이더 없음";

        return $"안장 지면에서 {local.y - groundY:F3} m, 뒷축에서 앞으로 {local.z - rearZ:F3} m " +
               $"(휠베이스 {frontZ - rearZ:F3} m){reachNote}";
    }

    // 안장을 앞으로 밀어 콕핏 길이를 라이더 리치에 맞춘다.
    //
    // 앞(z)으로만 민다. 안장의 높이는 안장 면이 정하는 것이고 그건 모델의 사정이지 계산의 대상이
    // 아니다 — 시트→그립 방향으로 비스듬히 밀면 목표 거리는 맞지만 안장이 공중으로 떠오른다.
    //
    // 그래서 z만으로 못 맞추는 경우가 생긴다. 좌우 폭(핸들바 절반)과 높이차만으로 이미 목표를
    // 넘으면 앞으로 아무리 밀어도 안 되는데, 그건 이 바이크가 이 라이더에게 안 맞는다는 뜻이므로
    // 조용히 근사치를 놓지 않고 그렇게 찍는다.
    internal static void MoveSeatToComfortableReach(TractionBikeController bike)
    {
        Transform root = bike.transform;
        Transform seat = bike.SeatAnchor;
        Transform grip = root.Find(GripLeftName);
        if (seat == null || seat == root || grip == null)
        {
            Debug.LogError("[Traction] 안장 앵커와 그립 소켓이 둘 다 있어야 한다. " +
                           "먼저 Fit Rider Sockets를 실행할 것.");
            return;
        }

        TractionRideController rider =
            Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        float handReach = MeasureHandReach(rider != null ? rider.GetComponentInChildren<Animator>() : null);
        if (handReach <= 0f)
        {
            Debug.LogError("[Traction] 라이더의 리치를 읽지 못했다. Humanoid 아바타가 필요하다.");
            return;
        }

        Vector3 s = root.InverseTransformPoint(seat.position);
        Vector3 g = root.InverseTransformPoint(grip.position);
        float target = handReach * ComfortableReachRatio;

        float side = g.x - s.x;
        float rise = g.y - s.y;
        float ahead = g.z - s.z;

        // 앞으로 민 뒤 남아야 할 z 거리의 제곱. 음수면 z를 아무리 줄여도 목표에 못 닿는다.
        float remaining = target * target - side * side - rise * rise;
        if (remaining <= 0f)
        {
            Debug.LogWarning($"[Traction] 안장을 앞으로 밀어서는 못 맞춘다. " +
                             $"핸들 반폭 {Mathf.Abs(side):F3} m와 높이차 {Mathf.Abs(rise):F3} m만으로 " +
                             $"이미 목표 {target:F3} m를 넘는다. " +
                             "핸들이 더 낮거나 좁은 바이크가 필요하다.");
            return;
        }

        float forward = ahead - Mathf.Sqrt(remaining);
        if (forward <= 0.001f)
        {
            Debug.Log($"[Traction] 안장이 이미 리치 안에 있다 (앞으로 {forward:F3} m). 그대로 둔다.");
            return;
        }

        Undo.RecordObject(seat, "Move Seat To Comfortable Reach");
        seat.position = root.TransformPoint(new Vector3(s.x, s.y, s.z + forward));
        EditorUtility.SetDirty(seat);

        float before = Vector3.Distance(s, g);
        float after = Vector3.Distance(root.InverseTransformPoint(seat.position), g);
        Debug.Log($"[Traction] 안장을 앞으로 {forward:F3} m 옮겼다. " +
                  $"안장→그립 {before:F3} → {after:F3} m / 리치 {handReach:F3} m " +
                  $"({after / handReach * 100f:F0}%)\n{SeatSummary(bike)}\n" +
                  "안장 메시 위에 남아 있는지는 눈으로 확인할 것 — 이 계산은 라이더 리치만 보고 " +
                  "안장 형상은 모른다. 확인 후 Fit Rider Sockets를 다시 돌려 발판까지 맞춘다.");
    }

    // 소켓 두 쌍의 리치 사용률. 핸들로 끌면서 읽으라고 있는 값이다.
    //
    // 간격만으로는 판단이 안 된다. 발판이 진짜 발판인지, 동승자 발판이나 프레임 브래킷인지는
    // 폭이 아니라 "라이더가 거기 발을 올렸을 때 무릎이 얼마나 접히는가"로 갈린다. 정상 주행
    // 자세는 60~70%(무릎 80~100도)이고, 40% 아래로 내려가면 뒤꿈치가 엉덩이에 붙는 자세다.
    internal static string ReachSummary(TractionBikeController bike)
    {
        Transform root = bike.transform;
        Transform seat = bike.SeatAnchor;
        if (seat == null || seat == root) return string.Empty;

        Vector3 s = root.InverseTransformPoint(seat.position);
        RiderReach reach = MeasureRiderReach(s, false);
        if (!reach.HasRider) return "리치 — 라이더 없음";

        return $"리치 사용률   그립 {Ratio(root, s, GripLeftName, reach.HandReach)}   " +
               $"발판 {Ratio(root, s, PegLeftName, reach.FootReach)}   (편한 자세 " +
               $"{ComfortableReachRatio * 100f:F0}% 안팎, 발판은 60~70%)";
    }

    private static string Ratio(Transform root, Vector3 seat, string socketName, float maxReach)
    {
        Transform socket = root.Find(socketName);
        if (socket == null || maxReach <= 0f) return "—";

        float distance = Vector3.Distance(seat, root.InverseTransformPoint(socket.position));
        return $"{distance / maxReach * 100f:F0}%";
    }

    // 지면선. 바퀴가 땅에 닿는 높이이지 리그 원점이 아니다 — 이 모델은 원점보다 한참 아래에 있다.
    private static bool TryGetGroundLine(Transform root, out float groundY)
    {
        groundY = float.PositiveInfinity;
        foreach (WheelCollider wheel in root.GetComponentsInChildren<WheelCollider>())
        {
            float bottom = root.InverseTransformPoint(wheel.transform.position).y - wheel.radius;
            if (bottom < groundY) groundY = bottom;
        }
        return !float.IsPositiveInfinity(groundY);
    }

    private static void DrawMirroredPair(Transform root, string leftName, string rightName,
        Color color, string label)
    {
        Transform left = root.Find(leftName);
        Transform right = root.Find(rightName);
        if (left == null || right == null) return;

        float size = HandleUtility.GetHandleSize(left.position);

        Handles.color = color;
        Handles.SphereHandleCap(0, right.position, Quaternion.identity, size * 0.09f, EventType.Repaint);
        Handles.DrawDottedLine(left.position, right.position, 3f);
        Handles.Label(left.position + root.up * size * 0.3f,
                      $"{label}  간격 {Vector3.Distance(left.localPosition, right.localPosition):F3} m");

        // 바이크 축 기준 position 핸들. 월드 축으로 끌면 바이크가 비스듬히 주차돼 있을 때
        // "앞으로 3cm"가 대각선 이동이 된다.
        EditorGUI.BeginChangeCheck();
        Vector3 moved = Handles.PositionHandle(left.position, root.rotation);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(left, "Move Rider Socket");
            Undo.RecordObject(right, "Move Rider Socket");
            left.position = moved;
            Vector3 local = left.localPosition;
            right.localPosition = new Vector3(-local.x, local.y, local.z);
        }
    }

    // 한 쌍(좌/우)을 찾아 배치한다. 좌우를 따로 찾은 뒤 |x|를 평균내서 양쪽에 같은 크기로 쓴다.
    //
    // 평균을 내는 이유: 핸들바도 발판도 x=0 대칭이므로 |x_L|과 |x_R|은 원래 같아야 한다. 한쪽에만
    // 달린 것(클러치 레버, 킥스탠드, 한쪽 머플러)이 한 쪽 값을 밀어내도 평균이 절반으로 눌러준다.
    private static bool TryFitPair(Transform root, List<Vector3> vertices, SearchBand band,
        string leftName, string rightName, Vector3 anchor, float maxReach,
        out float width, out float reachDistance, out string diagnosis)
    {
        width = 0f;
        reachDistance = 0f;
        diagnosis = string.Empty;

        bool hasLeft = TryFindOutermost(vertices, -1f, band, anchor, maxReach,
            out Vector3 left, out string leftWhy);
        bool hasRight = TryFindOutermost(vertices, 1f, band, anchor, maxReach,
            out Vector3 right, out string rightWhy);
        if (!hasLeft && !hasRight)
        {
            diagnosis = $"\n  좌 — {leftWhy}\n  우 — {rightWhy}";
            return false;
        }

        // 한쪽만 찾았으면 그걸 미러해서 반대쪽을 만든다. 부품이 한쪽만 따로 떨어져 나온 모델에서
        // 실제로 생기는 상황이고, 대칭 가정이 여기서도 그대로 성립한다.
        if (!hasLeft) left = new Vector3(-right.x, right.y, right.z);
        if (!hasRight) right = new Vector3(-left.x, left.y, left.z);

        float halfWidth = (Mathf.Abs(left.x) + Mathf.Abs(right.x)) * 0.5f;
        float y = (left.y + right.y) * 0.5f + band.Rise;
        float z = (left.z + right.z) * 0.5f;

        bool created = false;
        Transform leftSocket = EnsureSocket(root, leftName, ref created);
        Transform rightSocket = EnsureSocket(root, rightName, ref created);

        Undo.RecordObject(leftSocket, "Fit Rider Sockets");
        Undo.RecordObject(rightSocket, "Fit Rider Sockets");
        leftSocket.localPosition = new Vector3(-halfWidth, y, z);
        rightSocket.localPosition = new Vector3(halfWidth, y, z);

        width = halfWidth * 2f;
        reachDistance = Vector3.Distance(anchor, leftSocket.localPosition);
        return true;
    }

    // 그립 소켓을 손목이 있어야 할 자리로 물리고, 봉을 쥔 손목 각도를 준다.
    //
    // 위치: IK의 팁은 Hand 본, 즉 손목이다. 손목을 봉에 올려놓으면 손바닥이 봉 너머로 나간다.
    // 소켓은 봉에서 손바닥 깊이만큼 물러난 곳이어야 하고, 그 깊이는 손목→중지 첫마디 거리로
    // 잰다 — 손가락 본이 있으니 상수를 적을 이유가 없다.
    //
    // 회전: 봉을 바이크의 좌우축으로 본다. 실제 핸들바는 조금 젖혀져 있지만, 지금 눈에 띄는 건
    // 몇 도의 차이가 아니라 모캡이 다른 바이크의 각도를 그대로 들고 온 것이다. 손 자체의 축
    // (검지 관절→소지 관절 = 손바닥을 가로지르는 방향)을 읽어서 그게 봉과 나란해지게 맞춘다.
    // 리그마다 손의 로컬 축이 달라서, 각도를 적어두면 캐릭터를 바꾸는 순간 손이 뒤집힌다.
    private static void OrientGrips(Transform root, Transform leftSocket, Transform rightSocket)
    {
        TractionRideController rider =
            Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        Animator animator = rider != null ? rider.GetComponentInChildren<Animator>() : null;
        if (animator == null || !animator.isHuman) return;

        // 손가락이 향할 방향: 앞으로, 살짝 아래로. 봉을 위에서 감싸 쥔 손의 손가락이 가는 쪽이다.
        Vector3 fingerDir = new Vector3(0f, -0.4f, 1f).normalized;

        // 좌우를 각자의 본에서 따로 읽는다.
        //
        // 처음에는 왼손 프레임 하나를 재서 양쪽에 썼는데, 그러면 한쪽 손이 뒤집힌다. 오른손의
        // 로컬 축은 왼손의 거울이고 거울은 회전이 아니므로, 같은 보정을 두 번 쓸 수 없다.
        // 3일차에 SignedAngle의 부호를 좌우 대칭이라고 가정했다가 D를 누르면 왼쪽으로 갔던 것과
        // 같은 자리다.
        bool ok = Apply(leftSocket, -1f, fingerDir, animator, true)
                  & Apply(rightSocket, 1f, fingerDir, animator, false);
        if (!ok) return;

        Debug.Log("[Traction] 그립 손목 각도·손바닥 깊이 적용 (좌우 각자의 본에서 측정). " +
                  "손이 뒤집혀 보이면 RiderRig의 IK_Hand_L/R에서 Target Rotation Weight를 0으로 " +
                  "내리면 예전 동작(모캡 손목 각도 유지)으로 돌아간다.");
    }

    private static bool Apply(Transform socket, float outward, Vector3 fingerDir,
        Animator animator, bool isLeft)
    {
        if (socket == null) return false;
        if (!TryGetHandFrame(animator, isLeft, out Quaternion handFrame, out float palmDepth)) return false;

        Undo.RecordObject(socket, "Fit Rider Sockets");

        // 손바닥 깊이만큼 손가락이 가는 반대쪽으로 물린다 = 손목 자리.
        socket.localPosition -= fingerDir * palmDepth;

        // 손바닥을 가로지르는 방향이 봉(바이크 좌우축)과 나란해지는 회전.
        Vector3 across = new Vector3(outward, 0f, 0f);
        Quaternion target = Quaternion.LookRotation(fingerDir, Vector3.Cross(across, fingerDir));
        socket.localRotation = target * Quaternion.Inverse(handFrame);
        return true;
    }

    // 한쪽 손의 고유 축을 그 손 자신에게서 읽는다. 반환값은 "손목 로컬에서 본 손의 프레임"이고,
    // 손바닥 깊이는 손목→중지 첫마디 거리다.
    private static bool TryGetHandFrame(Animator animator, bool isLeft,
        out Quaternion frame, out float palmDepth)
    {
        frame = Quaternion.identity;
        palmDepth = 0f;

        Transform wrist = animator.GetBoneTransform(
            isLeft ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
        Transform index = animator.GetBoneTransform(
            isLeft ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
        Transform pinky = animator.GetBoneTransform(
            isLeft ? HumanBodyBones.LeftLittleProximal : HumanBodyBones.RightLittleProximal);
        Transform middle = animator.GetBoneTransform(
            isLeft ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);

        if (wrist == null || index == null || pinky == null || middle == null)
        {
            Debug.LogWarning($"[Traction] {(isLeft ? "왼" : "오른")}손의 손가락 본이 아바타에 " +
                             "매핑돼 있지 않아 손목 각도를 맞출 수 없다. 위치만 맞춘다.");
            return false;
        }

        Vector3 across = wrist.InverseTransformDirection(pinky.position - index.position).normalized;
        Vector3 along = wrist.InverseTransformDirection(middle.position - wrist.position);
        palmDepth = along.magnitude;
        if (palmDepth < 0.001f) return false;

        along.Normalize();
        frame = Quaternion.LookRotation(along, Vector3.Cross(across, along));
        return true;
    }

    // 대역 안에서 sign 쪽의 "가장 바깥에 있는 실체 있는 덩어리"를 찾는다.
    //
    // 바깥 칸부터 안쪽으로 내려오며 세 가지를 묻고, 다 통과하는 첫 칸에서 멈춘다.
    //   1. 정점이 충분히 많은가        — 가느다란 지지대·레버 끝을 버린다
    //   2. z로 너무 길지 않은가        — 발판을 찾을 때 배기관·엔진 케이스를 버린다
    //   3. 라이더가 닿는 거리인가      — 핸들바보다 넓게 나온 미러를 버린다
    //
    // 극점을 그냥 쓰지 않는 이유가 전부 여기 들어있다. 이 셋 중 뭐 하나라도 빼면 눈으로 봐야만
    // 알 수 있는 오답이 나오고, 그게 이 프로젝트에서 반복해서 시간을 뺏긴 실패 방식이다.
    // 추가 생성: 실패했을 때 세 관문 중 무엇이 걸렀는지 집계해서 돌려준다.
    //
    // 처음엔 성공/실패만 돌려줬는데, 못 찾았을 때 남는 정보가 "못 찾았다"뿐이라 상수를 추측으로
    // 만지는 것 말고 할 수 있는 게 없었다. 3일차에 F3 오버레이를 먼저 만들고 그 숫자로 원인을
    // 좁힌 것과 같은 이유로, 여기서도 판정이 아니라 근거를 남긴다.
    private static bool TryFindOutermost(List<Vector3> vertices, float sign, SearchBand band,
        Vector3 anchor, float maxReach, out Vector3 socket, out string diagnosis)
    {
        socket = Vector3.zero;

        List<Vector3> inBand = new List<Vector3>();
        Dictionary<int, int> binCounts = new Dictionary<int, int>();
        int maxBin = int.MinValue;

        foreach (Vector3 v in vertices)
        {
            if (v.y < band.MinY || v.y > band.MaxY) continue;
            if (v.z < band.MinZ || v.z > band.MaxZ) continue;

            float outward = v.x * sign;
            if (outward <= 0f) continue;

            inBand.Add(v);
            int bin = (int)(outward / BinSize);
            binCounts.TryGetValue(bin, out int count);
            binCounts[bin] = count + 1;
            if (bin > maxBin) maxBin = bin;
        }

        if (maxBin == int.MinValue)
        {
            diagnosis = $"대역 안에 정점이 하나도 없다 " +
                        $"(y [{band.MinY:F3}, {band.MaxY:F3}], z [{band.MinZ:F3}, {band.MaxZ:F3}], " +
                        $"{(sign < 0f ? "x<0" : "x>0")} 쪽)";
            return false;
        }

        int tooFew = 0, tooWide = 0, tooFar = 0;
        float widestSpanZ = 0f;
        float nearestReach = float.PositiveInfinity;

        for (int bin = maxBin; bin >= 0; bin--)
        {
            if (!binCounts.TryGetValue(bin, out int count) || count < MinBinVertices)
            {
                tooFew++;
                continue;
            }

            // 칸의 바깥 면. 여기서 안쪽으로 ClusterDepth 만큼이 봉(또는 발판)의 몸통이다.
            float outerX = (bin + 1) * BinSize;
            ClusterResult result = MeasureCluster(inBand, sign, outerX, band.MaxSpanZ,
                out Vector3 center, out float spanZ);

            if (result == ClusterResult.TooFew)
            {
                tooFew++;
                continue;
            }

            if (result == ClusterResult.TooWide)
            {
                tooWide++;
                if (spanZ > widestSpanZ) widestSpanZ = spanZ;
                continue;
            }

            Vector3 candidate = new Vector3(
                sign * Mathf.Max(0f, outerX - band.Inset), center.y, center.z);

            // maxReach가 0이면 라이더를 못 읽은 것이므로 검사를 건너뛴다.
            if (maxReach > 0f)
            {
                float distance = Vector3.Distance(anchor, candidate);
                if (distance > maxReach)
                {
                    tooFar++;
                    if (distance < nearestReach) nearestReach = distance;
                    continue;
                }
            }

            socket = candidate;
            diagnosis = string.Empty;
            return true;
        }

        diagnosis = $"대역 정점 {inBand.Count}개, 최대 |x| {(maxBin + 1) * BinSize:F3} m, " +
                    $"탈락 — 정점부족 {tooFew}칸, z폭초과 {tooWide}칸" +
                    (tooWide > 0 ? $"(최대 {widestSpanZ:F3} m > {band.MaxSpanZ:F3})" : "") +
                    $", 리치초과 {tooFar}칸" +
                    (tooFar > 0 ? $"(최소 {nearestReach:F3} m > {maxReach:F3})" : "");
        return false;
    }

    private enum ClusterResult { Ok, TooFew, TooWide }

    // 바깥 면에서 ClusterDepth 안쪽까지의 슬랩을 다시 z로 쪼개, 그 안에서 부품 하나에 해당하는
    // 덩어리를 고른다.
    //
    // 처음에는 슬랩 전체를 한 덩어리로 보고 평균과 z 폭을 냈는데, 그게 틀렸다는 게 진단 로그에서
    // 드러났다 — 발판을 찾을 때 z 폭이 1.638 m로 나왔고, 그건 바이크 전체 길이다. 발판이 있는
    // x 위치에는 프레임 레일과 배기관도 같이 지나가므로, x로만 잘라낸 슬랩은 부품 하나가 아니라
    // 그 높이에 있는 모든 것의 모음이 된다. 발판을 못 찾은 게 아니라 발판만 떼어내질 못한 것이다.
    //
    // z로 정렬해서 간격이 벌어지는 곳마다 끊으면 슬랩이 부품별 덩어리로 나뉜다. 그러면 배기관은
    // 긴 덩어리 하나로 남아 z폭 검사에서 떨어지고, 발판은 짧은 덩어리로 따로 남는다. 형상을
    // 아는 게 아니라 "떨어져 있으면 다른 것"이라는 사실만 쓴다.
    private static ClusterResult MeasureCluster(List<Vector3> inBand, float sign, float outerX,
        float maxSpanZ, out Vector3 center, out float spanZ)
    {
        center = Vector3.zero;
        spanZ = 0f;

        float innerX = outerX - ClusterDepth;
        List<Vector3> slab = new List<Vector3>();
        foreach (Vector3 v in inBand)
        {
            float outward = v.x * sign;
            if (outward < innerX || outward > outerX) continue;
            slab.Add(v);
        }

        if (slab.Count < MinBinVertices) return ClusterResult.TooFew;

        slab.Sort((a, b) => a.z.CompareTo(b.z));

        int bestStart = -1, bestCount = 0;
        float widest = 0f;
        int start = 0;

        for (int i = 1; i <= slab.Count; i++)
        {
            // 마지막 정점 다음에서도 한 번 끊어, 마지막 덩어리가 평가 없이 버려지지 않게 한다.
            bool split = i == slab.Count || slab[i].z - slab[i - 1].z > ClusterGapZ;
            if (!split) continue;

            int count = i - start;
            float span = slab[i - 1].z - slab[start].z;

            if (count >= MinBinVertices)
            {
                if (maxSpanZ > 0f && span > maxSpanZ)
                {
                    // 떨어진 이유를 남긴다. 가장 넓은 덩어리가 무엇이었는지가 진단의 실마리다.
                    if (span > widest) widest = span;
                }
                // 정점이 가장 많은 덩어리를 쓴다. 발판·그립은 슬랩 안에서 실체가 가장 큰 것이고,
                // 스치듯 걸린 브래킷 조각은 여기서 진다.
                else if (count > bestCount)
                {
                    bestCount = count;
                    bestStart = start;
                    spanZ = span;
                }
            }

            start = i;
        }

        if (bestStart < 0)
        {
            spanZ = widest;
            return widest > 0f ? ClusterResult.TooWide : ClusterResult.TooFew;
        }

        float sumY = 0f, sumZ = 0f;
        for (int i = bestStart; i < bestStart + bestCount; i++)
        {
            sumY += slab[i].y;
            sumZ += slab[i].z;
        }

        center = new Vector3(0f, sumY / bestCount, sumZ / bestCount);
        return ClusterResult.Ok;
    }

    // 바이크 루트 로컬 좌표계의 정점 전부.
    private static bool TryGatherVertices(Transform root, Transform[] restrictTo,
        out List<Vector3> vertices)
    {
        vertices = new List<Vector3>(1 << 16);

        HashSet<Transform> allowed = null;
        if (restrictTo != null && restrictTo.Length > 0)
        {
            allowed = new HashSet<Transform>(restrictTo);
        }

        // 바퀴는 뺀다. 낮고 넓은 영역에 정점이 촘촘해서 발판 탐색을 방해한다. 선택 지정 모드에서는
        // 사용자가 고른 것만 보므로 이 판단이 필요 없다.
        HashSet<Transform> excluded = new HashSet<Transform>();
        if (allowed == null &&
            TractionBikeSetup.TryFindWheelParts(root,
                out TractionBikeSetup.WheelPart front, out TractionBikeSetup.WheelPart rear))
        {
            excluded.Add(front.Part);
            excluded.Add(rear.Part);
        }

        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
        {
            // 팩이 같이 넣어주는 충돌 프록시. 실제 부품과 형상이 달라서 극점을 엉뚱하게 만든다.
            if (filter.name.Contains("crash_collider")) continue;
            if (excluded.Contains(filter.transform)) continue;
            if (allowed != null && !IsUnderAny(filter.transform, allowed)) continue;

            Mesh mesh = filter.sharedMesh;
            if (mesh == null) continue;

            // 유니티는 기본적으로 메시를 GPU에만 올리고 CPU 사본을 버린다. 5일차에 스플리터가
            // 같은 데서 막혔고, 증상이 "버튼을 눌러도 아무 일이 없다"라서 원인을 찍어줘야 한다.
            if (!mesh.isReadable)
            {
                Debug.LogError($"[Traction] '{mesh.name}'의 Read/Write Enabled가 꺼져 있다. " +
                               "모델 임포터에서 켠 뒤 다시 실행할 것.");
                return false;
            }

            Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            foreach (Vector3 v in mesh.vertices)
            {
                vertices.Add(toRoot.MultiplyPoint3x4(v));
            }
        }

        if (vertices.Count == 0)
        {
            Debug.LogError($"[Traction] '{root.name}' 아래에서 읽을 메시를 찾지 못했다.");
            return false;
        }
        return true;
    }

    private static bool IsUnderAny(Transform target, HashSet<Transform> roots)
    {
        for (Transform t = target; t != null; t = t.parent)
        {
            if (roots.Contains(t)) return true;
        }
        return false;
    }

    private static bool TryGetAxleRange(Transform root, out float rearZ, out float frontZ)
    {
        rearZ = 0f;
        frontZ = 0f;

        List<float> z = new List<float>();
        foreach (WheelCollider wheel in root.GetComponentsInChildren<WheelCollider>())
        {
            z.Add(root.InverseTransformPoint(wheel.transform.position).z);
        }
        if (z.Count < 2) return false;

        z.Sort();
        rearZ = z[0];
        frontZ = z[z.Count - 1];
        return true;
    }

    // 시트를 기준으로 손과 발이 닿는 최대 거리.
    //
    // 전부 본 사이 거리라 현재 포즈와 무관하다. 서 있는 캐릭터에서 읽어도, 앉은 캐릭터에서 읽어도
    // 같은 값이 나온다 — 자세를 추정하지 않기로 한 것이 이 함수의 요지다.
    //
    // 월드 거리를 그대로 쓴다. 캐릭터 스케일이 이미 곱해져 있어서 미터로 나오고, 바이크 루트는
    // 스케일 1로 세워져 있으므로(TractionBikeSetup) 루트 로컬도 미터다. 여기서 스케일을 한 번 더
    // 건드리면 캐릭터를 리스케일한 순간부터 조용히 어긋난다.
    private static RiderReach MeasureRiderReach(Vector3 seat, bool warn = true)
    {
        RiderReach reach = new RiderReach { Anchor = seat };

        TractionRideController rider =
            Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        Animator animator = rider != null ? rider.GetComponentInChildren<Animator>() : null;
        if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
        {
            if (warn)
            {
                Debug.LogWarning("[Traction] 라이더가 없거나 Humanoid가 아니라 리치 검사를 건너뛴다. " +
                                 "이 검사가 핸들바보다 넓게 나온 미러를 걸러내는 장치이므로, " +
                                 "그립이 엉뚱한 데 잡히면 이것부터 확인할 것.");
            }
            return reach;
        }

        Transform legRoot = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        Transform legMid = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        Transform foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);

        reach.HandReach = MeasureHandReach(animator);
        if (reach.HandReach > 0f) reach.HasRider = true;

        if (legRoot != null && legMid != null && foot != null)
        {
            // 골반이 곧 기준점이라 상체 항이 없다.
            reach.FootReach = Vector3.Distance(legRoot.position, legMid.position)
                              + Vector3.Distance(legMid.position, foot.position);
            reach.HasRider = true;
        }

        return reach;
    }

    // 골반에서 손끝까지, 상체를 포함한 길이. 리스케일러도 같은 값을 쓰므로 여기 한 곳에 둔다.
    //
    // 상체(골반→어깨)를 더하는 게 요점이다. 앉은 사람은 상체를 앞으로 숙여서 팔 길이보다 훨씬
    // 멀리 손을 보낼 수 있고, 그게 라이딩 자세다.
    internal static float MeasureHandReach(Animator animator)
    {
        if (animator == null || animator.avatar == null || !animator.avatar.isHuman) return 0f;

        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Transform armRoot = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform armMid = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        Transform hand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        if (hips == null || armRoot == null || armMid == null || hand == null) return 0f;

        return Vector3.Distance(hips.position, armRoot.position)
               + Vector3.Distance(armRoot.position, armMid.position)
               + Vector3.Distance(armMid.position, hand.position);
    }

    // 안장에서 그립까지. 리스케일러가 "이 바이크에 이 캐릭터가 맞는가"를 되짚는 데 쓴다.
    // 바이크 쪽 치수라 캐릭터를 키워도 변하지 않는다 — 그래서 검산의 기준이 될 수 있다.
    internal static bool TryMeasureSeatToGrip(out float distance)
    {
        distance = 0f;

        TractionBikeController bike =
            Object.FindFirstObjectByType<TractionBikeController>(FindObjectsInactive.Include);
        if (bike == null) return false;

        Transform grip = bike.transform.Find(GripLeftName);
        Transform seat = bike.SeatAnchor;
        if (grip == null || seat == null || seat == bike.transform) return false;

        distance = Vector3.Distance(seat.position, grip.position);
        return distance > 0.01f;
    }

    private static Transform EnsureSocket(Transform root, string name, ref bool created)
    {
        Transform existing = root.Find(name);
        if (existing != null) return existing;

        GameObject socket = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(socket, "Fit Rider Sockets");
        socket.transform.SetParent(root, false);
        created = true;
        return socket.transform;
    }

    // 맞춘 결과를 숫자로 찍는다.
    //
    // 나쁜 소켓의 실패 방식은 "조금 어색해 보인다"가 아니라 "IK가 사지를 쭉 펴버린다"이고, 그건
    // 화면을 봐야 아는 게 아니라 리치와 비교하면 나오는 값이다. 3~5일차에 반복해서 배운
    // "눈이 아니라 숫자로 판단한다"를 소켓에도 적용한 것.
    //
    // 100%는 "앉은 채로 최대한 뻗어야 겨우 닿는다"는 뜻이지 정상 자세가 아니다. 편하게 잡는
    // 자세는 대략 70~90% 구간이고, 그 아래로 너무 내려가면 이번엔 팔이 접힌다.
    private static void Report(bool ok, float width, float distance, float maxReach,
        string label, string diagnosis)
    {
        if (!ok)
        {
            Debug.LogWarning($"[Traction] {label} 소켓을 찾지 못했다. 해당 부품을 선택하고 " +
                             "Inspector의 'Fit Sockets From Selection'으로 지정할 것." + diagnosis);
            return;
        }

        if (maxReach <= 0f)
        {
            Debug.Log($"[Traction] {label} 소켓: 간격 {width:F3} m (라이더가 없어 리치 검사 생략).");
            return;
        }

        float ratio = distance / maxReach * 100f;
        string line = $"[Traction] {label} 소켓: 간격 {width:F3} m, " +
                      $"시트→소켓 {distance:F3} m / 앉은 채 최대 리치 {maxReach:F3} m ({ratio:F0}%)";

        if (ratio > 95f)
        {
            Debug.LogWarning(line + " — 사지를 거의 다 편 자세다. 시트 위치부터 확인할 것.");
        }
        else
        {
            Debug.Log(line);
        }
    }

    // 탐색 대역. 전부 리그가 이미 아는 값(시트 높이, 축 위치, 모델 바운드)에서 나온다.
    private readonly struct SearchBand
    {
        public readonly float MinY, MaxY, MinZ, MaxZ;
        // 0이면 검사하지 않는다. 발판에만 건다.
        public readonly float MaxSpanZ;
        // 바깥 면에서 안쪽으로 당기는 양.
        public readonly float Inset;
        // 찾은 중심에서 위로 올리는 양.
        public readonly float Rise;

        public SearchBand(float minY, float maxY, float minZ, float maxZ,
            float maxSpanZ, float inset, float rise)
        {
            MinY = minY;
            MaxY = maxY;
            MinZ = minZ;
            MaxZ = maxZ;
            MaxSpanZ = maxSpanZ;
            Inset = inset;
            Rise = rise;
        }
    }

    // 라이더에서 읽은 리치. 기준점은 시트 하나이고, 거기서 손과 발이 닿을 수 있는 최대 거리다.
    //
    // 처음에는 "앉았을 때의 어깨 위치"를 추정해서 팔 길이와 비교했는데, 그 어깨 위치를 선 자세의
    // 본 배치에서 뽑았다. 라이딩 자세는 상체를 앞으로 숙이므로 실제 리치가 그보다 한참 길고,
    // 결과적으로 멀쩡한 핸들바까지 "못 닿는다"로 걸러냈다.
    //
    // 그래서 자세 추정을 아예 없앴다. 골반에서 어깨까지 + 팔 길이는 앉은 사람이 상체를 최대로
    // 숙였을 때 손이 가는 한계이고, 이건 자세와 무관하게 본 길이만으로 나온다. 미러를 거르는
    // 목적에도 이쪽이 맞다 — 이 거리를 넘으면 어떤 자세로도 닿지 않는다.
    private sealed class RiderReach
    {
        // 바이크 루트 로컬. 시트 앵커 = 앉았을 때의 골반.
        public Vector3 Anchor;
        public bool HasRider;
        // 골반→어깨 + 팔. 손이 닿는 한계.
        public float HandReach;
        // 다리. 발이 닿는 한계. 골반이 곧 기준점이므로 상체 항이 없다.
        public float FootReach;
    }
}
