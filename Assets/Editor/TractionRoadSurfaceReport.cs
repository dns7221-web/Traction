using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

// 추가 생성(15일차): 노면이 실제로 울퉁불퉁한지 잰다.
//
// 사용자 확인: 평지 직선인데 바이크가 덜컹거리고, 그 덜컹임에 머리카락 Cloth가 0.1초마다 튄다. 주행 기록(RideTrace)에서도 린 0°,
// 시속 108 km 직선에서 바퀴 하중이 0.02초마다 −4,300 ~ +7,700 N을 오갔다(정지 하중 약 1,100 N). 원인이 바퀴 물리인지 노면인지
// 가르려면 노면을 직접 재야 한다 — 노면이 매끄러운데 덜컹이면 바퀴 쪽, 노면이 거칠면 노면 쪽이다.
//
// 트랙 중심선을 따라 10 cm마다 지형 높이(Terrain.SampleHeight)를 읽고, 앞뒤 3 m 평균에서 얼마나 벗어나는지(요철)를 본다.
// 의도한 언덕·요철 피처는 수 m~수십 m 길이라 3 m 평균이 따라가고, 남는 것은 그보다 짧은 덜컹임이다.
// 높이맵 해상도·칸 크기와 16비트 높이 한 칸(지형 높이 / 65535)도 같이 찍는다 — 높이맵은 16비트라 그보다 작은 높이는 계단이 된다.
//
// 실행: Tools → Traction → 측정·기록 → Report Road Surface (Play가 아니어도 된다). 결과는 콘솔과 Logs/RoadSurface.txt.
public static class TractionRoadSurfaceReport
{
    private const float Step = 0.1f;          // 높이를 읽는 간격(m)
    private const float SmoothHalf = 1.5f;    // 요철을 잴 기준 = 앞뒤 1.5 m(합 3 m) 평균
    private const float Segment = 100f;       // 요약 구간 길이(m)

    [MenuItem("Tools/Traction/측정·기록/Report Road Surface", false, 35)]
    public static void Report()
    {
        Terrain terrain = Terrain.activeTerrain;
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (terrain == null || track == null)
        {
            Debug.LogError("[Traction] 지형(Terrain)이나 트랙(TractionTrackPath)을 찾지 못했다.");
            return;
        }
        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        Vector3 size = data.size;
        StringBuilder text = new StringBuilder();
        text.AppendLine($"지형: 크기 {size.x:0} × {size.z:0} m, 높이 {size.y:0} m, 높이맵 {res}×{res} → 칸 {size.x / (res - 1):0.000} m, " +
                        // 수정(17일차): 65535 → 32766. 유니티 지형은 높이를 정수 0~32766으로 저장한다(지형 에셋 원본에서 확인) — 한 칸이 생각의 2배였다.
                        $"높이 정수 한 칸 {size.y / 32766f * 1000f:0.0} mm");

        // 중심선을 10 cm 간격으로 다시 찍는다.
        List<Vector3> centerline = track.SampleCenterline();
        List<float> distance = new List<float>(), height = new List<float>();
        float total = 0f;
        for (int i = 1; i < centerline.Count; i++)
        {
            Vector3 a = centerline[i - 1], b = centerline[i];
            float length = Vector3.Distance(new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z));
            int n = Mathf.Max(1, Mathf.CeilToInt(length / Step));
            for (int k = 0; k < n; k++)
            {
                Vector3 p = Vector3.Lerp(a, b, (float)k / n);
                distance.Add(total + length * k / n);
                height.Add(terrain.SampleHeight(p) + terrain.transform.position.y);
            }
            total += length;
        }

        // 요철 = 높이 − 앞뒤 1.5 m 평균. 구간마다 제곱평균과 최대.
        int half = Mathf.RoundToInt(SmoothHalf / Step);
        int segments = Mathf.CeilToInt(total / Segment);
        double[] sumSq = new double[segments];
        float[] worst = new float[segments];
        int[] count = new int[segments];
        double allSq = 0;
        int allCount = 0;
        for (int i = half; i < height.Count - half; i++)
        {
            float mean = 0f;
            for (int k = -half; k <= half; k++) mean += height[i + k];
            mean /= 2 * half + 1;
            float bump = height[i] - mean;
            int s = Mathf.Min(segments - 1, (int)(distance[i] / Segment));
            sumSq[s] += bump * bump;
            worst[s] = Mathf.Max(worst[s], Mathf.Abs(bump));
            count[s]++;
            allSq += bump * bump;
            allCount++;
        }
        text.AppendLine($"트랙 {total:0} m, 10 cm마다 {height.Count}점. 3 m 평균에서 벗어난 요철 — 전체 제곱평균 {System.Math.Sqrt(allSq / Mathf.Max(1, allCount)) * 1000:0.0} mm");
        text.AppendLine("구간(m) | 요철 제곱평균 mm | 최대 mm");
        for (int s = 0; s < segments; s++)
        {
            if (count[s] == 0) continue;
            text.AppendLine($"  {s * Segment,5:0}~{(s + 1) * Segment,5:0} | {System.Math.Sqrt(sumSq[s] / count[s]) * 1000,6:0.0} | {worst[s] * 1000,6:0.0}");
        }

        // 출발 직후 20 m를 50 cm마다 그대로 — 계단인지 물결인지 눈으로 보려고.
        text.AppendLine("출발 지점부터 20 m, 50 cm마다 높이(m)와 앞 점과의 차(mm):");
        StringBuilder row = new StringBuilder("  ");
        for (int i = 0, last = -1; i < height.Count && distance[i] <= 20f; i += 5)
        {
            row.Append($"{distance[i]:0.0}:{height[i]:0.000}");
            if (last >= 0) row.Append($"({(height[i] - height[last]) * 1000f:+0;-0})");
            row.Append("  ");
            last = i;
        }
        text.AppendLine(row.ToString());

        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "RoadSurface.txt"));
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        Debug.Log($"[Traction] 노면 요철 — {path}\n{text}");
    }
}
