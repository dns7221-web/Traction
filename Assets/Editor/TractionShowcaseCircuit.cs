using UnityEditor;
using UnityEngine;

// 추가 생성(16일차, 자동 생성 — Tools/TrackDesign/showcase_circuit.py가 만든다. 직접 고치지 말고 스크립트를 고칠 것).
//
// 시연 영상용 코스 "Showcase Circuit". 길이 1465 m(한 바퀴 약 1분 목표), 컨트롤 포인트 122개, 최소 반경 31 m,
// 트랙 간 최소 간격 67 m. 짧은 한 바퀴 안에 물리를 한 번씩 보여 주는 순서: 스타트 직선(가속·크레스트) → 강제동 헤어핀
// (하중 이동·드리프트·부스트) → 요철(서스펜션) → 직각 코너 둘 → 고속 S(좌우 기울기 전환) → 테이블탑 → 스위퍼 → 언덕·골
// (오르막 감속·내리막 가속·컴프레션) → 마지막 코너.
public static class TractionShowcaseCircuit
{
    [MenuItem("Tools/Traction/Apply Showcase Circuit")]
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
        Debug.Log("[Traction] Showcase Circuit 적용 — 이어서 Tools > Traction > Build Track을 실행하고, F5로 스타트 라인에 바이크를 놓을 것.");
    }

    private static readonly Vector3[] Points =
    {
        new Vector3(-169.5f, 0f, -173.0f),
        new Vector3(-157.5f, 0f, -173.0f),
        new Vector3(-145.5f, 0f, -173.0f),
        new Vector3(-133.5f, 0f, -173.0f),
        new Vector3(-121.5f, 0f, -173.0f),
        new Vector3(-109.5f, 0f, -173.0f),
        new Vector3(-97.5f, 0f, -173.0f),
        new Vector3(-85.5f, 0f, -173.0f),
        new Vector3(-73.5f, 0f, -173.0f),
        new Vector3(-61.5f, 0f, -173.0f),
        new Vector3(-49.5f, 0f, -173.0f),
        new Vector3(-37.5f, 0f, -173.0f),
        new Vector3(-25.5f, 0f, -173.0f),
        new Vector3(-13.5f, 0f, -173.0f),
        new Vector3(-1.5f, 0f, -173.0f),
        new Vector3(10.5f, 0f, -173.0f),
        new Vector3(22.5f, 0f, -173.0f),
        new Vector3(34.5f, 0f, -173.0f),
        new Vector3(46.5f, 0f, -173.0f),
        new Vector3(58.5f, 0f, -173.0f),
        new Vector3(70.5f, 0f, -173.0f),
        new Vector3(82.5f, 0f, -173.0f),
        new Vector3(94.5f, 0f, -173.0f),
        new Vector3(106.5f, 0f, -173.0f),
        new Vector3(118.5f, 0f, -173.0f),
        new Vector3(130.5f, 0f, -173.0f),
        new Vector3(142.5f, 0f, -173.0f),
        new Vector3(154.5f, 0f, -173.0f),
        new Vector3(166.5f, 0f, -173.0f),
        new Vector3(178.5f, 0f, -173.0f),
        new Vector3(190.4f, 0f, -171.5f),
        new Vector3(201.1f, 0f, -166.0f),
        new Vector3(209.3f, 0f, -157.1f),
        new Vector3(213.8f, 0f, -146.0f),
        new Vector3(214.1f, 0f, -134.0f),
        new Vector3(210.3f, 0f, -122.6f),
        new Vector3(202.7f, 0f, -113.2f),
        new Vector3(192.3f, 0f, -107.1f),
        new Vector3(180.5f, 0f, -105.0f),
        new Vector3(168.5f, 0f, -105.0f),
        new Vector3(156.5f, 0f, -105.0f),
        new Vector3(144.5f, 0f, -105.0f),
        new Vector3(132.5f, 0f, -105.0f),
        new Vector3(120.5f, 0f, -105.0f),
        new Vector3(108.5f, 0f, -105.0f),
        new Vector3(96.5f, 0f, -105.0f),
        new Vector3(84.5f, 0f, -105.0f),
        new Vector3(72.5f, 0f, -105.0f),
        new Vector3(60.5f, 0f, -103.7f),
        new Vector3(49.3f, 0f, -98.9f),
        new Vector3(40.2f, 0f, -91.0f),
        new Vector3(33.7f, 0f, -80.8f),
        new Vector3(30.7f, 0f, -69.0f),
        new Vector3(31.0f, 0f, -56.9f),
        new Vector3(33.4f, 0f, -44.9f),
        new Vector3(38.0f, 0f, -33.6f),
        new Vector3(44.4f, 0f, -23.2f),
        new Vector3(52.4f, 0f, -14.0f),
        new Vector3(60.0f, 0f, -4.5f),
        new Vector3(65.8f, 0f, 6.3f),
        new Vector3(69.6f, 0f, 17.9f),
        new Vector3(71.4f, 0f, 29.9f),
        new Vector3(71.0f, 0f, 42.1f),
        new Vector3(68.6f, 0f, 54.1f),
        new Vector3(64.1f, 0f, 65.4f),
        new Vector3(57.7f, 0f, 75.8f),
        new Vector3(49.6f, 0f, 85.0f),
        new Vector3(42.0f, 0f, 94.5f),
        new Vector3(36.2f, 0f, 105.3f),
        new Vector3(32.4f, 0f, 116.9f),
        new Vector3(30.6f, 0f, 128.9f),
        new Vector3(29.7f, 0f, 141.0f),
        new Vector3(25.5f, 0f, 152.4f),
        new Vector3(18.1f, 0f, 162.0f),
        new Vector3(8.1f, 0f, 168.9f),
        new Vector3(-3.4f, 0f, 172.5f),
        new Vector3(-15.5f, 0f, 173.0f),
        new Vector3(-27.5f, 0f, 173.0f),
        new Vector3(-39.5f, 0f, 173.0f),
        new Vector3(-51.5f, 0f, 173.0f),
        new Vector3(-63.5f, 0f, 173.0f),
        new Vector3(-75.5f, 0f, 173.0f),
        new Vector3(-87.5f, 0f, 173.0f),
        new Vector3(-99.5f, 0f, 173.0f),
        new Vector3(-111.5f, 0f, 173.0f),
        new Vector3(-123.5f, 0f, 173.0f),
        new Vector3(-135.5f, 0f, 173.0f),
        new Vector3(-147.5f, 0f, 173.0f),
        new Vector3(-159.5f, 0f, 173.0f),
        new Vector3(-171.5f, 0f, 171.7f),
        new Vector3(-182.8f, 0f, 167.8f),
        new Vector3(-193.1f, 0f, 161.5f),
        new Vector3(-201.8f, 0f, 153.2f),
        new Vector3(-208.4f, 0f, 143.1f),
        new Vector3(-212.7f, 0f, 131.9f),
        new Vector3(-214.5f, 0f, 120.0f),
        new Vector3(-214.5f, 0f, 107.9f),
        new Vector3(-214.5f, 0f, 95.8f),
        new Vector3(-214.5f, 0f, 83.7f),
        new Vector3(-214.5f, 0f, 71.6f),
        new Vector3(-214.5f, 0f, 59.5f),
        new Vector3(-214.5f, 0f, 47.4f),
        new Vector3(-214.5f, 0f, 35.3f),
        new Vector3(-214.5f, 0f, 23.2f),
        new Vector3(-214.5f, 0f, 11.1f),
        new Vector3(-214.5f, 0f, -1.0f),
        new Vector3(-214.5f, 0f, -13.1f),
        new Vector3(-214.5f, 0f, -25.2f),
        new Vector3(-214.5f, 0f, -37.3f),
        new Vector3(-214.5f, 0f, -49.4f),
        new Vector3(-214.5f, 0f, -61.5f),
        new Vector3(-214.5f, 0f, -73.6f),
        new Vector3(-214.5f, 0f, -85.7f),
        new Vector3(-214.5f, 0f, -97.8f),
        new Vector3(-214.5f, 0f, -109.8f),
        new Vector3(-214.5f, 0f, -121.9f),
        new Vector3(-214.1f, 0f, -134.0f),
        new Vector3(-210.9f, 0f, -145.7f),
        new Vector3(-204.7f, 0f, -156.1f),
        new Vector3(-195.9f, 0f, -164.4f),
        new Vector3(-185.3f, 0f, -170.1f),
        new Vector3(-173.5f, 0f, -172.8f)
    };

    private static readonly TractionTrackFeature[] Features =
    {
        new TractionTrackFeature(TractionFeatureKind.Crest, 158f, 63f, 2.5f),
        new TractionTrackFeature(TractionFeatureKind.Whoops, 487f, 90f, 0.12f),
        new TractionTrackFeature(TractionFeatureKind.Tabletop, 982f, 60f, 2.5f),
        new TractionTrackFeature(TractionFeatureKind.Hill, 1179f, 136f, 7f),
        new TractionTrackFeature(TractionFeatureKind.Dip, 1315f, 55f, 1.8f)
    };
}
