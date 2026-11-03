using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations.Rigging;

// 추가 생성(14일차): 라이더 접점 진단 — 탄 상태에서 손·발이 소켓(손잡이·발판)에 실제로 붙어 있는지 잰다.
//
// 사용자 보고: 안장에는 앉는데 손이 손잡이를 잡지 않는다. 화면으로 보면 한 손은 핸들 꼭대기, 한 손은 아래 막대 근처에 편 채 떠
// 있었다. 화면 해상도로는 몇 cm 차이를 읽을 수 없어서 숫자로 잰다. 볼 것은 셋이다.
// 1) IK가 돌고 있나: 손목(IK 팁)과 소켓(IK 타깃) 사이 거리. IK가 돌면 0에 가깝다. 리그 빌더의 그래프가 살아 있는지도 같이 본다
//    — 탈 때 애니메이터 컨트롤러를 갈아 끼우면 Animation Rigging의 본 연결이 끊긴다는 알려진 문제가 있다.
// 2) 닿을 수 있나: 어깨(IK 루트)→소켓 거리 ÷ 팔 길이(위팔+아래팔). 1을 넘으면 팔을 다 펴도 못 닿는다.
// 3) 소켓이 실제 봉·발판 위에 있나: 소켓에서 가장 가까운 바이크 메시 정점까지 거리.
//
// 실행: Play 중 바이크에 탄 상태에서 Tools → Traction → Report Rider Fit. 결과는 콘솔과 Logs/RiderFit.txt.
public static class TractionRiderFitReport
{
    [MenuItem("Tools/Traction/Report Rider Fit")]
    public static void Report()
    {
        if (!EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Report Rider Fit", "Play 중 바이크에 탄 상태에서 실행할 것.", "확인");
            return;
        }

        StringBuilder text = new StringBuilder();
        RigBuilder rigBuilder = Object.FindFirstObjectByType<RigBuilder>();
        TractionBikeController bike = Object.FindFirstObjectByType<TractionBikeController>();
        if (rigBuilder == null || bike == null)
        {
            Debug.LogError("[Traction] 리그 빌더나 바이크를 찾지 못했다.");
            return;
        }
        Animator animator = rigBuilder.GetComponent<Animator>();

        text.AppendLine($"리그 빌더 '{rigBuilder.name}': 켜짐 {rigBuilder.enabled}, 그래프 살아 있음 {rigBuilder.graph.IsValid()}");
        text.AppendLine($"애니메이터 컨트롤러: {(animator != null && animator.runtimeAnimatorController != null ? animator.runtimeAnimatorController.name : "없음")}");
        foreach (RigLayer layer in rigBuilder.layers)
        {
            if (layer.rig != null) text.AppendLine($"리그 '{layer.rig.name}': 레이어 활성 {layer.active}, 가중치 {layer.rig.weight:0.00}");
        }

        // 바이크 메시 정점(월드). 라이더 메시는 뺀다 — 라이더가 바이크 아래로 붙어 있어서 같이 잡힌다.
        List<Vector3> bikePoints = BikeVertices(bike, rigBuilder.transform);
        text.AppendLine($"바이크 메시 정점 {bikePoints.Count}개");

        foreach (TwoBoneIKConstraint ik in Object.FindObjectsByType<TwoBoneIKConstraint>(FindObjectsSortMode.None))
        {
            TwoBoneIKConstraintData d = ik.data;
            if (d.root == null || d.mid == null || d.tip == null || d.target == null) continue;

            float tipToTarget = Vector3.Distance(d.tip.position, d.target.position);
            float limb = Vector3.Distance(d.root.position, d.mid.position) + Vector3.Distance(d.mid.position, d.tip.position);
            float reach = Vector3.Distance(d.root.position, d.target.position) / Mathf.Max(0.001f, limb);
            float socketToMesh = Mathf.Sqrt(NearestSqr(bikePoints, d.target.position));
            float tipToMesh = Mathf.Sqrt(NearestSqr(bikePoints, d.tip.position));
            text.AppendLine($"[{ik.name}] 가중치 {ik.weight:0.00} | {d.tip.name} → {d.target.name}: {tipToTarget * 100f:0.0} cm | " +
                            $"닿는 비율 {reach * 100f:0}% (팔·다리 길이 {limb:0.000} m) | 소켓→바이크 메시 {socketToMesh * 100f:0.0} cm | " +
                            $"{d.tip.name}→바이크 메시 {tipToMesh * 100f:0.0} cm");
            // 손이면 손바닥 가운데(중지 첫마디)도 본다. 손목이 소켓에 있어도 손바닥이 봉에서 떠 있으면 "안 잡은" 것으로 보인다.
            Transform middle = FindChildContaining(d.tip, "Middle");
            if (middle != null)
            {
                float palmToMesh = Mathf.Sqrt(NearestSqr(bikePoints, middle.position));
                text.AppendLine($"    손바닥({middle.name})→바이크 메시 {palmToMesh * 100f:0.0} cm");
            }
        }

        TractionRiderHandGrip grip = Object.FindFirstObjectByType<TractionRiderHandGrip>();
        text.AppendLine(grip != null ? $"손가락 오므리기(TractionRiderHandGrip): 켜짐 {grip.enabled}" : "손가락 오므리기 컴포넌트 없음");

        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "RiderFit.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        Debug.Log($"[Traction] 라이더 접점 진단 — {path}\n{text}");
    }

    private static List<Vector3> BikeVertices(TractionBikeController bike, Transform rider)
    {
        List<Vector3> points = new List<Vector3>();
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>())
        {
            if (filter.transform.IsChildOf(rider) || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 m = filter.transform.localToWorldMatrix;
            foreach (Vector3 v in filter.sharedMesh.vertices) points.Add(m.MultiplyPoint3x4(v));
        }
        return points;
    }

    private static float NearestSqr(List<Vector3> points, Vector3 p)
    {
        float best = float.MaxValue;
        foreach (Vector3 q in points) best = Mathf.Min(best, (q - p).sqrMagnitude);
        return best;
    }

    private static Transform FindChildContaining(Transform root, string part)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>())
        {
            if (t != root && t.name.Contains(part)) return t;
        }
        return null;
    }
}
