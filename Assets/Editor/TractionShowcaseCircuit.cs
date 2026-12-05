using UnityEditor;
using UnityEngine;

// 추가 생성(16일차, 자동 생성 — Tools/TrackDesign/showcase_circuit.py가 만든다. 직접 고치지 말고 스크립트를 고칠 것).
//
// 시연 영상용 코스 "Showcase Circuit". 길이 1510 m(한 바퀴 약 1분 목표), 컨트롤 포인트 125개, 최소 반경 32 m,
// 트랙 간 최소 간격 69 m. 짧은 한 바퀴 안에 물리를 한 번씩 보여 주는 순서: 스타트 직선(가속·크레스트) → 강제동 헤어핀
// (하중 이동·드리프트·부스트) → 요철(서스펜션) → 직각 코너 둘 → 고속 S(좌우 기울기 전환) → 테이블탑 → 스위퍼 → 언덕·골
// (오르막 감속·내리막 가속·컴프레션) → 마지막 코너.
public static class TractionShowcaseCircuit
{
    [MenuItem("Tools/Traction/트랙·지형/Apply Showcase Circuit", false, 42)]
    public static void Apply()
    {
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다.");
            return;
        }

        Undo.RegisterCompleteObjectUndo(track, "Apply Showcase Circuit");
        track.SetControlPoints(Points);
        track.SetFeatures(Features);
        EditorUtility.SetDirty(track);
        Debug.Log("[Traction] Showcase Circuit 적용 — 이어서 Tools > Traction > 트랙·지형 > Build Track을 실행하고, F5로 스타트 라인에 바이크를 놓을 것.");
    }

    private static readonly Vector3[] Points =
    {
        new Vector3(-205.7f, 0f, -152.5f),
        new Vector3(-193.7f, 0f, -152.5f),
        new Vector3(-181.7f, 0f, -152.5f),
        new Vector3(-169.7f, 0f, -152.5f),
        new Vector3(-157.7f, 0f, -152.5f),
        new Vector3(-145.6f, 0f, -152.5f),
        new Vector3(-133.6f, 0f, -152.5f),
        new Vector3(-121.6f, 0f, -152.5f),
        new Vector3(-109.6f, 0f, -152.5f),
        new Vector3(-97.6f, 0f, -152.5f),
        new Vector3(-85.6f, 0f, -152.5f),
        new Vector3(-73.6f, 0f, -152.5f),
        new Vector3(-61.6f, 0f, -152.5f),
        new Vector3(-49.5f, 0f, -152.5f),
        new Vector3(-37.5f, 0f, -152.5f),
        new Vector3(-25.5f, 0f, -152.5f),
        new Vector3(-13.5f, 0f, -152.5f),
        new Vector3(-1.5f, 0f, -152.5f),
        new Vector3(10.5f, 0f, -152.5f),
        new Vector3(22.5f, 0f, -152.5f),
        new Vector3(34.6f, 0f, -152.5f),
        new Vector3(46.6f, 0f, -152.5f),
        new Vector3(58.6f, 0f, -152.5f),
        new Vector3(70.6f, 0f, -152.5f),
        new Vector3(82.6f, 0f, -152.5f),
        new Vector3(94.6f, 0f, -152.5f),
        new Vector3(106.6f, 0f, -152.5f),
        new Vector3(118.6f, 0f, -152.5f),
        new Vector3(130.7f, 0f, -152.5f),
        new Vector3(142.7f, 0f, -152.5f),
        new Vector3(154.7f, 0f, -152.5f),
        new Vector3(166.7f, 0f, -152.5f),
        new Vector3(178.7f, 0f, -152.5f),
        new Vector3(190.9f, 0f, -151.8f),
        new Vector3(202.7f, 0f, -148.9f),
        new Vector3(213.9f, 0f, -144.1f),
        new Vector3(224.1f, 0f, -137.4f),
        new Vector3(233.0f, 0f, -129.0f),
        new Vector3(240.3f, 0f, -119.2f),
        new Vector3(245.8f, 0f, -108.3f),
        new Vector3(249.3f, 0f, -96.7f),
        new Vector3(250.7f, 0f, -84.5f),
        new Vector3(250.7f, 0f, -72.5f),
        new Vector3(250.7f, 0f, -60.5f),
        new Vector3(250.7f, 0f, -48.5f),
        new Vector3(250.7f, 0f, -36.5f),
        new Vector3(250.7f, 0f, -24.5f),
        new Vector3(250.7f, 0f, -12.5f),
        new Vector3(250.7f, 0f, -0.5f),
        new Vector3(250.7f, 0f, 11.5f),
        new Vector3(250.7f, 0f, 23.5f),
        new Vector3(250.7f, 0f, 35.5f),
        new Vector3(250.7f, 0f, 47.5f),
        new Vector3(250.7f, 0f, 59.5f),
        new Vector3(250.7f, 0f, 71.5f),
        new Vector3(250.7f, 0f, 83.5f),
        new Vector3(250.7f, 0f, 95.5f),
        new Vector3(250.7f, 0f, 107.5f),
        new Vector3(250.7f, 0f, 119.5f),
        new Vector3(247.8f, 0f, 131.4f),
        new Vector3(241.2f, 0f, 141.5f),
        new Vector3(231.4f, 0f, 148.8f),
        new Vector3(219.8f, 0f, 152.3f),
        new Vector3(207.6f, 0f, 151.6f),
        new Vector3(196.5f, 0f, 146.7f),
        new Vector3(187.6f, 0f, 138.4f),
        new Vector3(182.2f, 0f, 127.5f),
        new Vector3(180.7f, 0f, 115.5f),
        new Vector3(180.7f, 0f, 103.4f),
        new Vector3(180.7f, 0f, 91.2f),
        new Vector3(180.7f, 0f, 79.1f),
        new Vector3(180.7f, 0f, 67.0f),
        new Vector3(180.7f, 0f, 54.8f),
        new Vector3(180.7f, 0f, 42.7f),
        new Vector3(180.7f, 0f, 30.6f),
        new Vector3(180.5f, 0f, 18.5f),
        new Vector3(177.5f, 0f, 6.7f),
        new Vector3(171.1f, 0f, -3.6f),
        new Vector3(161.9f, 0f, -11.4f),
        new Vector3(150.7f, 0f, -16.2f),
        new Vector3(138.7f, 0f, -17.5f),
        new Vector3(126.7f, 0f, -17.5f),
        new Vector3(114.7f, 0f, -17.5f),
        new Vector3(102.7f, 0f, -17.5f),
        new Vector3(90.7f, 0f, -17.5f),
        new Vector3(78.7f, 0f, -17.5f),
        new Vector3(66.7f, 0f, -17.5f),
        new Vector3(54.7f, 0f, -17.5f),
        new Vector3(42.7f, 0f, -17.5f),
        new Vector3(30.7f, 0f, -17.5f),
        new Vector3(18.7f, 0f, -17.5f),
        new Vector3(6.7f, 0f, -17.5f),
        new Vector3(-5.3f, 0f, -17.5f),
        new Vector3(-17.3f, 0f, -17.5f),
        new Vector3(-29.3f, 0f, -17.5f),
        new Vector3(-41.3f, 0f, -17.5f),
        new Vector3(-53.3f, 0f, -17.5f),
        new Vector3(-65.5f, 0f, -17.1f),
        new Vector3(-77.5f, 0f, -14.1f),
        new Vector3(-88.3f, 0f, -8.2f),
        new Vector3(-97.6f, 0f, -0.1f),
        new Vector3(-107.7f, 0f, 6.5f),
        new Vector3(-119.0f, 0f, 10.6f),
        new Vector3(-131.0f, 0f, 11.8f),
        new Vector3(-142.9f, 0f, 10.1f),
        new Vector3(-154.1f, 0f, 5.6f),
        new Vector3(-163.9f, 0f, -1.5f),
        new Vector3(-173.4f, 0f, -9.4f),
        new Vector3(-184.5f, 0f, -14.8f),
        new Vector3(-196.6f, 0f, -17.3f),
        new Vector3(-208.7f, 0f, -18.1f),
        new Vector3(-220.3f, 0f, -21.5f),
        new Vector3(-230.7f, 0f, -27.5f),
        new Vector3(-239.4f, 0f, -35.9f),
        new Vector3(-245.9f, 0f, -46.1f),
        new Vector3(-249.7f, 0f, -57.5f),
        new Vector3(-250.7f, 0f, -69.5f),
        new Vector3(-250.7f, 0f, -81.5f),
        new Vector3(-250.7f, 0f, -93.5f),
        new Vector3(-250.7f, 0f, -105.5f),
        new Vector3(-249.6f, 0f, -117.5f),
        new Vector3(-245.3f, 0f, -128.8f),
        new Vector3(-238.2f, 0f, -138.6f),
        new Vector3(-228.8f, 0f, -146.1f),
        new Vector3(-217.7f, 0f, -150.9f)
    };

    private static readonly TractionTrackFeature[] Features =
    {
        new TractionTrackFeature(TractionFeatureKind.Hill, 20f, 296f, 12.0f),
        new TractionTrackFeature(TractionFeatureKind.Crest, 148f, 40f, 2.0f),
        new TractionTrackFeature(TractionFeatureKind.Dip, 316f, 55f, 2.0f),
        new TractionTrackFeature(TractionFeatureKind.Whoops, 831f, 55f, 0.12f),
        new TractionTrackFeature(TractionFeatureKind.Tabletop, 1034f, 50f, 2.0f),
        new TractionTrackFeature(TractionFeatureKind.Tabletop, 1124f, 50f, 2.0f)
    };
}
