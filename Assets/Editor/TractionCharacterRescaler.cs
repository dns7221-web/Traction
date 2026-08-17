using UnityEditor;
using UnityEngine;

// 캐릭터를 실제 신장에 맞춘다.
//
// 3일차 결론이 "세계가 실제 치수(지형 2km, 차량 30 m/s, 중력 9.81)로 설계돼 있으니 캐릭터 1.8m를
// 기준점으로 고정하고 나머지를 거기 맞춘다"였는데, 정작 캐릭터만 scale 1(약 1.45m)로 남아 있었다.
//
// 배율을 손으로 적지 않고 재서 쓴다. 4일차에 바이크 배율을 눈대중으로 2.5~3.5배라고 했다가 실제가
// 1.398배였던 것과 같은 자리다. "배율에는 정답이 없지만 휠베이스에는 정답이 있다"고 적었던 것이
// 여기서는 신장이다 — 목표 신장은 정할 수 있고, 현재 신장은 재면 나온다.
public static class TractionCharacterRescaler
{
    // 성인 기준 신장. 이 프로젝트에서 캐릭터는 크기의 기준점이지 맞추는 대상이 아니다.
    private const float TargetHeight = 1.8f;

    // 신장을 본에서 역산할 때 쓰는 인체 비율. 발목 관절과 머리 본(두개저)이 각각 신장의 몇 %에
    // 있는지다. 둘 다 가정이지만, 어느 캐릭터에나 같은 가정이 적용되므로 배율의 상대 오차로만
    // 남고, 아래 검산이 그 오차를 잡아준다.
    private const float AnkleHeightRatio = 0.039f;
    private const float HeadBoneHeightRatio = 0.87f;

    // 리치 사용률 기준은 소켓 피터와 공유한다. 두 도구가 서로 다른 "편한 자세"를 쓰면 검산이
    // 검산이 아니게 된다.
    private const float ComfortableReachRatio = TractionRiderSocketFitter.ComfortableReachRatio;

    [MenuItem("Tools/Traction/Rescale Character To Real Size")]
    public static void RescaleCharacter()
    {
        GameObject selected = Selection.activeGameObject;
        TractionRideController rider = selected != null
            ? selected.GetComponentInParent<TractionRideController>()
            : Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);

        if (rider == null)
        {
            Debug.LogError("[Traction] 씬에 캐릭터(TractionRideController)가 없다.");
            return;
        }

        Transform root = rider.transform;
        Animator animator = rider.GetComponentInChildren<Animator>();

        if (!TryMeasureHeight(animator, out float height))
        {
            Debug.LogError("[Traction] 캐릭터의 Humanoid 아바타에서 발·머리 본을 읽지 못했다. " +
                           "Rig가 Humanoid이고 Configure에서 Apply까지 됐는지 확인할 것.");
            return;
        }

        float factor = TargetHeight / height;
        string check = CrossCheck(animator, factor);

        if (Mathf.Abs(factor - 1f) < 0.005f)
        {
            Debug.Log($"[Traction] 캐릭터가 이미 {height:F3} m다. 그대로 둔다.{check}");
            return;
        }

        Undo.RecordObject(root, "Rescale Character");
        root.localScale *= factor;
        EditorUtility.SetDirty(root);

        string cameraNote = RescaleCameraPivot(rider, factor);

        Debug.Log($"[Traction] 캐릭터 리스케일: 본 기준 신장 {height:F3} m -> {TargetHeight:F2} m, " +
                  $"배율 {factor:F3} (스케일 {root.localScale.y:F3}).{cameraNote}{check}\n" +
                  "이어서 해야 할 것 — Build Locomotion Animator (발이 덮는 거리가 배율만큼 늘어나 " +
                  "임계값이 달라진다), Bike를 선택해 Fit Rider Sockets (리치 검사가 팔 길이 기준이다).");

        Selection.activeGameObject = root.gameObject;
    }

    // 캐릭터의 신장을 본에서 낸다.
    //
    // 처음에는 Renderer.bounds로 쟀는데 1.836 m가 나왔고, 그 값이 틀렸다. SkinnedMeshRenderer의
    // bounds는 지금 화면에 보이는 실루엣이 아니라 바인드 포즈에서 계산된 여유 있는 상자다 —
    // 머리카락도 들어가고 패딩도 붙는다. 그걸 신장으로 쓰면 실제보다 큰 캐릭터로 판정되고,
    // 배율이 거꾸로(0.98배) 나와서 캐릭터가 더 작아진다. 실제로 그렇게 됐고, 증상은 엉뚱한
    // 데서 나왔다 — 라이더의 팔이 핸들바에 안 닿았다.
    //
    // 5일차의 "Renderer.bounds는 월드 축 정렬 상자다"와 같은 계열이다. 유니티가 주는 크기가
    // 내가 생각한 크기인지를 매번 다시 물어야 한다.
    //
    // 본은 머리카락에 영향받지 않는다. 발목과 머리 본 사이를 재고, 그 구간이 신장의 몇 %인지로
    // 나눈다. 비율은 가정이고, 그래서 아래 CrossCheck가 따로 있다.
    private static bool TryMeasureHeight(Animator animator, out float height)
    {
        height = 0f;
        if (animator == null || animator.avatar == null || !animator.avatar.isHuman) return false;

        Transform foot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
        Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
        if (foot == null || head == null) return false;

        float span = head.position.y - foot.position.y;
        if (span < 0.01f) return false;

        height = span / (HeadBoneHeightRatio - AnkleHeightRatio);
        return true;
    }

    // 두 번째 방법으로 같은 배율을 낸다.
    //
    // 5일차에 휠베이스와 바퀴 비율을 서로 다른 방법으로 재서 맞았을 때 "이번엔 제대로 측정됐다"고
    // 판단했다. 여기서도 같은 걸 한다 — 바이크의 안장~그립 거리는 캐릭터를 키워도 변하지 않으므로,
    // "그 거리를 편하게 잡으려면 손 리치가 얼마여야 하는가"에서 배율이 독립적으로 나온다.
    //
    // 둘이 어긋나면 위의 인체 비율 가정이나 소켓 위치 중 하나가 틀린 것이고, 어느 쪽이든 배율을
    // 확정하기 전에 알아야 한다.
    private static string CrossCheck(Animator animator, float factor)
    {
        float handReach = TractionRiderSocketFitter.MeasureHandReach(animator);
        if (handReach <= 0f || !TractionRiderSocketFitter.TryMeasureSeatToGrip(out float seatToGrip))
        {
            return string.Empty;
        }

        float ergonomicFactor = seatToGrip / (ComfortableReachRatio * handReach);
        string verdict = Mathf.Abs(ergonomicFactor - factor) <= factor * 0.15f
            ? "두 방법이 일치한다"
            : "두 방법이 어긋난다 — 인체 비율 가정이나 그립 소켓 위치 중 하나를 의심할 것";

        return $"\n검산: 안장→그립 {seatToGrip:F3} m를 손 리치의 " +
               $"{ComfortableReachRatio * 100f:F0}%로 잡으려면 배율 {ergonomicFactor:F3} " +
               $"(현재 손 리치 {handReach:F3} m). {verdict}.";
    }

    // 카메라 피벗 높이도 같이 옮긴다.
    //
    // MouseLookPivot은 오프셋을 대상의 스케일과 무관한 월드 벡터로 더한다(followTarget.position +
    // cameraPivotOffset). 그래서 캐릭터만 키우면 1.5m 오프셋이 정수리 위에서 가슴께로 내려앉는다 —
    // 2일차에 "정수리만 보임"으로 하루를 쓴 그 값이고, 높이 조준점은 한 곳에서만 관리하기로 했으니
    // 그 한 곳이 같이 움직여야 한다.
    //
    // 라이딩 쪽 오프셋은 건드리지 않는다. 그건 캐릭터가 아니라 바이크 기준이라 캐릭터 배율과
    // 아무 상관이 없다.
    private static string RescaleCameraPivot(TractionRideController rider, float factor)
    {
        SerializedObject so = new SerializedObject(rider);
        SerializedProperty offset = so.FindProperty("onFootPivotOffset");
        if (offset == null) return string.Empty;

        Vector3 before = offset.vector3Value;
        Vector3 after = before * factor;
        offset.vector3Value = after;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(rider);

        return $" 도보 카메라 피벗 {before.y:F2} -> {after.y:F2} m.";
    }
}
