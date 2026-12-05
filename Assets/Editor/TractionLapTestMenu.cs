using UnityEditor;

// 추가 생성: 자동 완주 테스트(TractionLapTest) 실행 메뉴. 누르면 Play에 들어가고, 테스트가 스스로 붙어서 달린 뒤
// 결과를 Logs/LapTest.txt에 남기고 Play를 끈다. 씬에 테스트 오브젝트를 넣어두지 않는 이유: 평소 Play에서
// 실수로 자동 주행이 켜지면 안 되고, 씬 파일에 테스트용 변경이 섞이지도 않는다.
public static class TractionLapTestMenu
{
    [MenuItem("Tools/Traction/자동 시험/Run Lap Test", false, 21)]
    public static void Run()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Lap Test", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionLapTest.RequestRun();
    }

    // 추가 생성(14일차): 직접 주행 기록(TractionRideRecorder). 누르면 Play에 들어가고 기록기가 스스로 붙는다. 평소처럼 타다가
    // Play를 끄면 Logs/RideTrace_<시각>.csv와 Logs/RideHistory.txt에 남는다. 자동 주행으로는 재현되지 않는
    // "사람이 탈 때만 생기는 일"(울타리에 붙음)을 같은 형식의 기록으로 보려는 것이다.
    [MenuItem("Tools/Traction/측정·기록/Record Manual Ride", false, 22)]
    public static void RecordManualRide()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Record Manual Ride", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionRideRecorder.RequestRun();
    }

    // 추가 생성(19일차): 노면이 바뀌는 코너 시험(TractionSurfaceZone). Play에 들어가며 도로 위에 흙/자갈 구간이 생기고, Play를 끄면 사라진다.
    [MenuItem("Tools/Traction/장면 시험장/Try Surface Zone (Dirt)", false, 35)]
    public static void TryDirtZone() => TrySurfaceZone(TractionSurfaceZone.Kind.Dirt);

    [MenuItem("Tools/Traction/장면 시험장/Try Surface Zone (Gravel)", false, 36)]
    public static void TryGravelZone() => TrySurfaceZone(TractionSurfaceZone.Kind.Gravel);

    private static void TrySurfaceZone(TractionSurfaceZone.Kind kind)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Surface Zone", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionSurfaceZone.RequestRun(kind);
    }

    // 추가 생성(19일차): 뱅크·벽 타기 시험장(TractionWallTest). Auto는 25° → 60° → 수직을 스스로 타고 결과를 Logs/WallTest.txt에 남긴다.
    [MenuItem("Tools/Traction/장면 시험장/Try Wall", false, 34)]
    public static void TryWall() => RunWallTest(TractionWallTest.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Wall (Auto)", false, 37)]
    public static void TryWallAuto() => RunWallTest(TractionWallTest.Mode.Auto);

    private static void RunWallTest(TractionWallTest.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Wall", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionWallTest.RequestRun(mode);
    }

    // 추가 생성(19일차): 산사태 다운힐 1단계 — 물체 돌파와 시소 다리(TractionObstacleTest). Auto는 10번 지나가고 Logs/ObstacleTest.txt에 남긴다.
    [MenuItem("Tools/Traction/장면 시험장/Try Obstacles", false, 20)]
    public static void TryObstacles() => RunObstacleTest(TractionObstacleTest.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Obstacles (Auto)", false, 33)]
    public static void TryObstaclesAuto() => RunObstacleTest(TractionObstacleTest.Mode.Auto);

    private static void RunObstacleTest(TractionObstacleTest.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Obstacles", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionObstacleTest.RequestRun(mode);
    }

    // 추가 생성(19일차): 산사태 다운힐 2단계 — 끊긴 길을 벽을 타고 건너기(TractionGapTest). Auto는 속도를 바꿔 10번 지나가고 Logs/GapTest.txt에 남긴다.
    [MenuItem("Tools/Traction/장면 시험장/Try Gap", false, 21)]
    public static void TryGap() => RunGapTest(TractionGapTest.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Gap (Auto)", false, 34)]
    public static void TryGapAuto() => RunGapTest(TractionGapTest.Mode.Auto);

    private static void RunGapTest(TractionGapTest.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Gap", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionGapTest.RequestRun(mode);
    }

    // 추가 생성(19일차): 산사태 다운힐 3단계 — 출렁다리와 무너지는 길(TractionBridgeTest). Auto는 Logs/BridgeTest.txt에 남긴다.
    [MenuItem("Tools/Traction/장면 시험장/Try Bridge", false, 22)]
    public static void TryBridge() => RunBridgeTest(TractionBridgeTest.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Bridge (Auto)", false, 35)]
    public static void TryBridgeAuto() => RunBridgeTest(TractionBridgeTest.Mode.Auto);

    private static void RunBridgeTest(TractionBridgeTest.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Bridge", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionBridgeTest.RequestRun(mode);
    }

    // 추가 생성(19일차): 산사태 다운힐 4단계 앞부분 — 협곡 대형 점프와 예측 궤적(TractionJumpTest). Auto는 Logs/JumpTest.txt에 남긴다.
    [MenuItem("Tools/Traction/장면 시험장/Try Jump", false, 23)]
    public static void TryJump() => RunJumpTest(TractionJumpTest.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Jump (Auto)", false, 36)]
    public static void TryJumpAuto() => RunJumpTest(TractionJumpTest.Mode.Auto);

    private static void RunJumpTest(TractionJumpTest.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Jump", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionJumpTest.RequestRun(mode);
    }

    // 추가 생성(19일차): 산사태 탈출 다운힐 — 네 장면을 한 길로(TractionDownhillRun). Auto는 Logs/DownhillRun.txt에 남긴다.
    [MenuItem("Tools/Traction/Try Downhill", false, 1)]
    public static void TryDownhill() => RunDownhill(TractionDownhillRun.Mode.Manual);

    [MenuItem("Tools/Traction/자동 시험/Try Downhill (Auto)", false, 32)]
    public static void TryDownhillAuto() => RunDownhill(TractionDownhillRun.Mode.Auto);

    private static void RunDownhill(TractionDownhillRun.Mode mode)
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Try Downhill", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionDownhillRun.RequestRun(mode);
    }

    // 추가 생성(20일차): 그냥 Play를 누르면 다운힐로 시작할지(기본 켬, 체크 표시). 끄면 예전처럼 능선 서킷을 탄다.
    private const string PlayDownhillMenu = "Tools/Traction/Play Starts Downhill";

    [MenuItem(PlayDownhillMenu, false, 2)]
    public static void TogglePlayDownhill()
    {
        EditorPrefs.SetBool(TractionDownhillRun.DefaultKey, !EditorPrefs.GetBool(TractionDownhillRun.DefaultKey, true));
    }

    [MenuItem(PlayDownhillMenu, true)]
    public static bool TogglePlayDownhillCheck()
    {
        Menu.SetChecked(PlayDownhillMenu, EditorPrefs.GetBool(TractionDownhillRun.DefaultKey, true));
        return !EditorApplication.isPlaying;
    }

    // 추가 생성(17일차): 차체 잔진동 기록(TractionBodyShakeTrace). Play 전에 누르면 Play에 들어가며 붙고, Play 중에 누르면 바로 붙는다.
    // 직진 구간 8초를 모으면 Logs/BodyShake_<시각>.csv와 Logs/BodyShakeHistory.txt에 남긴다. 노면 메시를 깔기 전/후를 같은 숫자로 비교하려는 것이다.
    [MenuItem("Tools/Traction/측정·기록/Record Body Shake", false, 23)]
    public static void RecordBodyShake()
    {
        TractionBodyShakeTrace.RequestRun();
    }
}
