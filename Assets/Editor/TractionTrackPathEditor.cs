using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// 트랙 편집은 좌표 필드로는 수렴하지 않는다. 5일차 휠 에디터와 같은 이유다 —
// 값 두 개가 서로 얽혀 있으면 숫자를 번갈아 치는 것으로는 답에 도달하지 못하고,
// Scene 뷰에서 형상을 직접 끌고 판정은 도구가 숫자로 해줘야 한다.
//
// 여기서 얽혀 있는 것은 "코너 모양"과 "코너 반경"이다. 컨트롤 포인트를 옮기면 이웃 코너의 반경까지
// 같이 변하므로(Catmull-Rom은 앞뒤 점이 접선을 결정한다), 반경을 눈으로 판단하면 절대 못 맞춘다.
[CustomEditor(typeof(TractionTrackPath))]
public class TractionTrackPathEditor : Editor
{
    // 반경이 이 값 이하인 구간은 빨갛게 칠한다. 헤어핀(R≈35)보다 더 좁으면 설계 의도를 벗어난 것이다.
    private const float TightRadius = 35f;
    // 이 값 이상이면 사실상 직선으로 본다.
    private const float OpenRadius = 200f;
    // Scene 뷰 표시용 샘플 간격(m). 실제 지형 계산에 쓰는 간격과 별개로 성글게 잡아 매 프레임 부담을 줄인다.
    private const float PreviewSpacing = 6f;

    private List<Vector3> previewCache;
    private int previewHash;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        TractionTrackPath track = (TractionTrackPath)target;
        List<Vector3> centerline = track.SampleCenterline();

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("측정값", EditorStyles.boldLabel);

        if (centerline.Count < 3)
        {
            EditorGUILayout.HelpBox("컨트롤 포인트가 3개 이상이어야 한다.", MessageType.Warning);
            return;
        }

        float length = track.MeasureLength(centerline);

        // 최소 반경과 그 위치. 이 값이 README 구간표의 헤어핀 반경과 맞는지가 판정 기준이다.
        float minRadius = float.PositiveInfinity;
        int minIndex = 0;
        for (int i = 0; i < centerline.Count; i++)
        {
            float radius = track.RadiusAt(centerline, i);
            if (radius < minRadius)
            {
                minRadius = radius;
                minIndex = i;
            }
        }

        EditorGUILayout.LabelField("총 길이", $"{length:0} m");
        EditorGUILayout.LabelField("최소 코너 반경", $"{minRadius:0.0} m  (x {centerline[minIndex].x:0}, z {centerline[minIndex].z:0})");
        EditorGUILayout.LabelField("전체 폭", $"노면 {track.RoadHalfWidth * 2f:0.0} m + 갓길 {track.ShoulderWidth * 2f:0.0} m, 지형 영향 {track.InfluenceRadius * 2f:0.0} m");

        // 속도 한계는 린 각도에서 역산한다 — TractionBikeController가 조향 한계를 구하는 식의 역방향이다.
        // tan(lean) = v² / (g · R) 이므로 v = sqrt(g · R · tan(lean)).
        // 최대 린 45도를 가정하면 tan = 1이라 v = sqrt(g · R)이 된다.
        float cornerSpeed = Mathf.Sqrt(9.81f * minRadius);
        EditorGUILayout.LabelField("최소 코너 통과 속도", $"{cornerSpeed:0.0} m/s ({cornerSpeed * 3.6f:0} km/h) — 린 45도 기준");

        EditorGUILayout.Space();
        if (GUILayout.Button("Build Track (지형 재생성)"))
        {
            TractionTrackBuilder.BuildTrack();
        }

        EditorGUILayout.HelpBox(
            "Scene 뷰에서 구를 끌면 컨트롤 포인트가 지면 평면 위에서만 움직인다.\n" +
            "높이(크레스트·점프대)는 Control Points의 Y로 넣는다 — 절대 높이가 아니라 구릉 위 오프셋이다.\n" +
            "빨간 구간은 반경 35m 이하, 초록은 200m 이상(직선에 가까움)이다.",
            MessageType.Info);
    }

    private void OnSceneGUI()
    {
        TractionTrackPath track = (TractionTrackPath)target;
        IReadOnlyList<Vector3> points = track.ControlPoints;

        DrawCenterline(track);

        // 컨트롤 포인트는 지면 평면(XZ)에만 붙여 움직인다.
        // 자유 이동 핸들을 쓰면 카메라 각도에 따라 Y가 슬금슬금 딸려 들어가는데,
        // 여기서 Y는 높이가 아니라 크레스트 오프셋이라 그렇게 바뀌면 의미가 망가진다.
        for (int i = 0; i < points.Count; i++)
        {
            Vector3 point = points[i];
            float size = HandleUtility.GetHandleSize(point) * 0.14f;

            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.Slider2D(point, Vector3.up, Vector3.right, Vector3.forward, size, Handles.SphereHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(track, "Move Track Point");
                // Y는 핸들이 아니라 Inspector에서만 바꾼다.
                track.SetControlPoint(i, new Vector3(moved.x, point.y, moved.z));
                EditorUtility.SetDirty(track);
            }

            Handles.Label(point + Vector3.up * 6f, $"{i}");
        }
    }

    // 중심선과 노면 양 끝을 그린다. 색은 곡률에서 나온다 — 어디가 헤어핀인지 화면에서 바로 읽히게.
    private void DrawCenterline(TractionTrackPath track)
    {
        List<Vector3> centerline = GetPreview(track);
        if (centerline.Count < 3) return;

        int count = centerline.Count;
        int spans = track.ClosedLoop ? count : count - 1;
        float halfWidth = track.RoadHalfWidth;

        for (int i = 0; i < spans; i++)
        {
            Vector3 a = centerline[i];
            Vector3 b = centerline[(i + 1) % count];

            float radius = track.RadiusAt(centerline, i, PreviewSpacing * 2f, PreviewSpacing);
            Handles.color = RadiusColor(radius);
            Handles.DrawLine(a, b, 3f);

            // 진행 방향의 오른쪽 벡터로 노면 폭을 그린다. 폭이 화면에 보여야 코스가 붙는지 판단이 된다.
            Vector3 forward = (b - a).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized * halfWidth;
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            Handles.DrawLine(a + right, b + right);
            Handles.DrawLine(a - right, b - right);
        }
    }

    private static Color RadiusColor(float radius)
    {
        if (float.IsPositiveInfinity(radius)) return Color.green;
        float t = Mathf.InverseLerp(TightRadius, OpenRadius, radius);
        return Color.Lerp(new Color(1f, 0.25f, 0.2f), new Color(0.3f, 1f, 0.4f), t);
    }

    // OnSceneGUI는 매 프레임 돌기 때문에 중심선을 그때마다 다시 뽑으면 편집 중에 눈에 띄게 무겁다.
    // 컨트롤 포인트가 바뀔 때만 다시 계산한다.
    private List<Vector3> GetPreview(TractionTrackPath track)
    {
        int hash = 17;
        IReadOnlyList<Vector3> points = track.ControlPoints;
        for (int i = 0; i < points.Count; i++)
        {
            hash = hash * 31 + points[i].GetHashCode();
        }
        hash = hash * 31 + track.ClosedLoop.GetHashCode();
        hash = hash * 31 + track.RoadHalfWidth.GetHashCode();

        if (previewCache != null && hash == previewHash)
        {
            return previewCache;
        }

        previewHash = hash;
        previewCache = SampleCoarse(track);
        return previewCache;
    }

    // 표시용 성근 샘플링. 실제 지형 계산이 쓰는 SampleCenterline()과 간격만 다르다.
    private static List<Vector3> SampleCoarse(TractionTrackPath track)
    {
        List<Vector3> result = new List<Vector3>();
        int segments = track.SegmentCount;
        if (segments <= 0) return result;

        for (int s = 0; s < segments; s++)
        {
            // 세그먼트 길이를 대충 재서 그에 비례한 스텝 수를 준다. 긴 직선에 점을 낭비하지 않기 위해서다.
            float approxLength = Vector3.Distance(track.Evaluate(s, 0f), track.Evaluate(s, 1f));
            int steps = Mathf.Clamp(Mathf.CeilToInt(approxLength / PreviewSpacing), 2, 64);
            for (int i = 0; i < steps; i++)
            {
                result.Add(track.Evaluate(s, i / (float)steps));
            }
        }

        if (!track.ClosedLoop)
        {
            result.Add(track.Evaluate(segments - 1, 1f));
        }
        return result;
    }
}
