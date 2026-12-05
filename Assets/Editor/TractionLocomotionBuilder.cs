using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// 도보 로코모션 애니메이터를 1D 블렌드 트리로 만든다.
//
// HUMANOID 전용. 리타겟은 클립과 대상이 둘 다 Humanoid 아바타여야 성립한다. 한쪽이라도
// Generic이면 에러 없이 조용히 아무것도 재생되지 않아 배선 문제로 오해하기 쉬우므로,
// 이 툴은 클립과 대상 아바타를 둘 다 검사하고 무엇을 고쳐야 하는지까지 찍는다.
//
// 전이 대신 블렌드 트리인 이유는 그대로다 — 에셋 기본 컨트롤러는 idle을 허브로 하는 방사형
// 구조였고, 모든 전이에 Exit Time이 걸려 입력보다 최대 1초 늦게 반응했다. 속도 하나로 도는
// 블렌드 트리는 전이 자체가 없다.
public static class TractionLocomotionBuilder
{
    private const string OutputFolder = "Assets/Project/Animation";
    private const string OutputPath = OutputFolder + "/TractionLocomotion.controller";

    // 클립에 루트 모션이 없을 때 쓰는 추정 보폭(m). 한 사이클 = 두 걸음.
    private const float WalkStrideLength = 0.75f;
    private const float RunStrideLength = 1.5f;

    // 추가 생성: 달리기 목표 이동 속도(m/s). 이 맵을 도보로 가로지르기엔 클립이 만들어진 속도
    // (약 4.5)가 너무 느려서 올린 값이다. 걷기는 그대로 클립 속도를 쓴다.
    //
    // 이동 속도만 올리면 그 차이만큼 발이 미끄러지므로, 여기서는 클립 재생 속도(timeScale)를
    // 목표/원본 배율만큼 같이 올린다. 재생이 빨라진 만큼 클립도 1초에 목표 속도만큼의 거리를
    // 소화하게 되어, "클립 속도 = 실제 이동 속도"라는 원칙은 그대로 유지된다.
    private const float TargetRunSpeed = 6.5f;

    // 클립 출처. 위에서부터 보고 셋이 다 있는 첫 번째를 쓴다.
    //
    // 캐릭터 에셋에 딸려온 클립을 먼저 본다. Mixamo를 쓰면 받는 사람이 계정 로그인 → 3종 검색
    // → In Place 체크 → 파일명 변경 → 지정 폴더 배치까지 해야 하는데, 캐릭터는 어차피 받아야
    // 하므로 그 안의 클립을 쓰면 그 단계가 통째로 사라진다. 셋업 단계 하나가 곧 clone 후
    // 프로젝트가 안 돌아갈 경우의 수 하나다.
    //
    // 같은 에셋의 Animation 폴더에 있는 .anim 파일은 쓰지 않는다. 트랜스폼 커브가 본에 직접
    // 바인딩된 Generic 클립이라 Humanoid Animator에서는 재생되지 않는다. fbx 쪽을 Humanoid로
    // 임포트해야 리타겟 가능한 머슬 클립이 생긴다.
    private static readonly ClipSource[] ClipSources =
    {
        new ClipSource("Assets/SapphiArt/SapphiArtchan/FBX",
                       "Sapphiart@idle", "Sapphiart@walk", "Sapphiart@running"),
        // Mixamo를 따로 받아 뒀다면 그쪽이 우선순위가 낮은 대안으로 남는다.
        new ClipSource("Assets/Project/Animation/RunningAmation", "Idle", "Walking", "Running"),
    };

    private readonly struct ClipSource
    {
        public readonly string Folder;
        public readonly string Idle;
        public readonly string Walk;
        public readonly string Run;

        public ClipSource(string folder, string idle, string walk, string run)
        {
            Folder = folder;
            Idle = idle;
            Walk = walk;
            Run = run;
        }
    }

    [MenuItem("Tools/Traction/라이더 설정/Build Locomotion Animator (Humanoid)", false, 53)]
    public static void BuildLocomotionAnimator()
    {
        if (!TryResolveClips(out AnimationClip idle, out AnimationClip walk, out AnimationClip run)) return;

        // 추가 생성: 대상 캐릭터의 스케일을 클립 속도보다 먼저 읽는다.
        //
        // 클립이 만든 보폭은 캐릭터의 로컬 단위이고, 화면에서 발이 덮는 거리는 거기에 캐릭터
        // 스케일이 곱해진 값이다. 그래서 캐릭터를 1.8m로 키우면 같은 걷기 클립이 1.41이 아니라
        // 1.41 × 배율만큼의 땅을 덮는다. 스케일을 무시하면 캐릭터를 키운 그 순간 정확히 배율만큼
        // 발이 미끄러지기 시작하는데, 원인이 애니메이션 쪽에 안 보여서 찾기가 고약하다.
        Animator target = ResolveTargetAnimator();
        float characterScale = target != null ? target.transform.lossyScale.y : 1f;

        // 임계값을 손으로 적지 않고 클립에서 역산한다. 이 값과 실제 이동 속도가 어긋난 만큼 발이
        // 미끄러지는데, 손으로 적어두면 클립을 갈아끼울 때마다 어긋난 채로 남는다.
        float walkSpeed = AuthoredSpeed(walk, WalkStrideLength) * characterScale;
        // 추가 생성: 달리기만 클립 속도를 그대로 쓰지 않고 목표 속도로 끌어올린다.
        // authoredRunSpeed = 클립이 원래 의도한 속도, runTimeScale = 클립을 몇 배로 돌려야
        // 발이 땅에 붙어 있는지. 0으로 나누는 것만 막고 나머지는 단순 비율이다.
        float authoredRunSpeed = AuthoredSpeed(run, RunStrideLength) * characterScale;
        float runSpeed = TargetRunSpeed;
        float runTimeScale = authoredRunSpeed > 0.01f ? TargetRunSpeed / authoredRunSpeed : 1f;

        if (!AssetDatabase.IsValidFolder(OutputFolder))
        {
            Directory.CreateDirectory(OutputFolder);
            AssetDatabase.Refresh();
        }

        // 이미 있으면 에셋을 지우지 않고 내용만 갈아끼운다. 지우면 씬의 Animator 참조가 끊긴다.
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(OutputPath);
        bool created = controller == null;
        if (created)
        {
            controller = AnimatorController.CreateAnimatorControllerAtPath(OutputPath);
        }
        else
        {
            while (controller.parameters.Length > 0) controller.RemoveParameter(0);

            AnimatorStateMachine existing = controller.layers[0].stateMachine;
            foreach (ChildAnimatorState child in existing.states)
            {
                existing.RemoveState(child.state);
            }
        }

        controller.AddParameter(TractionLocomotionParams.Speed, AnimatorControllerParameterType.Float);

        AnimatorState state = controller.CreateBlendTreeInController("Locomotion", out BlendTree tree);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = TractionLocomotionParams.Speed;
        // 자동 임계값은 0~1로 균등 분배해버린다. 여기 들어가는 건 m/s 단위 실제 속도다.
        tree.useAutomaticThresholds = false;
        tree.children = new[]
        {
            new ChildMotion { motion = idle, threshold = 0f, timeScale = 1f },
            new ChildMotion { motion = walk, threshold = walkSpeed, timeScale = 1f },
            // 추가 생성: 달리기만 임계값과 재생 속도를 목표 속도에 맞춰 같이 옮긴다.
            new ChildMotion { motion = run,  threshold = runSpeed,  timeScale = runTimeScale },
        };

        controller.layers[0].stateMachine.defaultState = state;

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        string assigned = Assign(target, controller, walkSpeed, runSpeed);
        Debug.Log($"[Traction] 로코모션 애니메이터 {(created ? "생성" : "갱신")}: {OutputPath} " +
                  $"(임계값 0 / {walkSpeed:F2} / {runSpeed:F2} m/s, " +
                  // 추가 생성: 목표 속도를 올린 뒤 발 미끄러짐을 의심할 때 제일 먼저 볼 값이라 같이 찍는다.
                  // 캐릭터 스케일도 같이 찍는다 — 임계값이 여기 곱해져 나오므로, 값이 예상과 다르면
                  // 클립이 아니라 이쪽부터 봐야 한다.
                  $"달리기 클립 {authoredRunSpeed:F2} m/s ×{runTimeScale:F2} 배속, " +
                  $"캐릭터 스케일 {characterScale:F3}){assigned}");
    }

    // 클립이 "원래 의도한" 이동 속도. 루트 모션이 있으면 그게 정답이고, 없으면(제자리 클립)
    // 보폭과 길이로 추정한다.
    private static float AuthoredSpeed(AnimationClip clip, float strideLength)
    {
        Vector3 rootMotion = clip.averageSpeed;
        rootMotion.y = 0f;
        if (rootMotion.magnitude > 0.1f)
        {
            return rootMotion.magnitude;
        }

        // 한 사이클에 두 걸음.
        return clip.length > 0.01f ? strideLength * 2f / clip.length : 1f;
    }

    // 셋이 모두 있는 첫 출처를 쓴다. 일부만 있는 출처를 반쯤 쓰면 블렌드 트리에 빈 슬롯이
    // 남는데, 빈 슬롯은 해당 속도 구간에서 T 포즈로만 드러나서 원인을 찾기 어렵다.
    private static bool TryResolveClips(out AnimationClip idle, out AnimationClip walk, out AnimationClip run)
    {
        foreach (ClipSource source in ClipSources)
        {
            idle = LoadClip(source.Folder, source.Idle);
            walk = LoadClip(source.Folder, source.Walk);
            run = LoadClip(source.Folder, source.Run);
            if (idle != null && walk != null && run != null)
            {
                Debug.Log($"[Traction] 클립 출처: {source.Folder}");
                return true;
            }
        }

        idle = walk = run = null;
        string checkedFolders = string.Join("\n  ", System.Array.ConvertAll(ClipSources, s => s.Folder));
        Debug.LogError($"[Traction] 로코모션 클립 3종을 찾을 수 없다. 확인한 곳:\n  {checkedFolders}");
        return false;
    }

    private static AnimationClip LoadClip(string folder, string clipName)
    {
        string path = $"{folder}/{clipName}.fbx";
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
        {
            // 임포트된 클립 옆에 유니티가 두는 __preview__ 사본은 에디터 임시 데이터다.
            if (asset is not AnimationClip clip || clip.name.StartsWith("__preview__")) continue;

            // Generic으로 임포트된 fbx도 AnimationClip은 멀쩡히 돌려준다. 그래서 그냥 통과시키면
            // 블렌드 트리는 정상으로 보이는데 재생만 안 되는 상태가 되고, 화면에는 T 포즈로만
            // 나타난다. 여기서 걸러야 원인이 임포트 설정이라는 게 드러난다.
            if (!clip.isHumanMotion)
            {
                Debug.LogError($"[Traction] '{path}'가 Humanoid가 아니다. Rig 탭에서 " +
                               "Animation Type을 Humanoid로 바꾸고 Apply를 누른 뒤 다시 실행한다.");
                return null;
            }
            return clip;
        }
        return null;
    }

    // 추가 생성: 대상 캐릭터의 Animator를 한 곳에서 정한다.
    //
    // 선택이 없으면 씬의 캐릭터로 넘어간다. 예전에는 "선택 안 했으면 그냥 안 맞춰준다"로 끝나도
    // 됐지만, 이제 캐릭터 스케일이 블렌드 임계값에 곱해져 들어가므로 선택을 놓친 실행이
    // "스케일 1로 잘못 계산한 컨트롤러"를 만들어 버린다. 조용히 틀리는 쪽이 안 하는 쪽보다 나쁘다.
    private static Animator ResolveTargetAnimator()
    {
        GameObject selected = Selection.activeGameObject;
        if (selected != null)
        {
            Animator fromSelection = selected.GetComponentInChildren<Animator>();
            if (fromSelection != null) return fromSelection;
        }

        TractionRideController rider =
            Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        return rider != null ? rider.GetComponentInChildren<Animator>() : null;
    }

    // 컨트롤러만 물리고 끝내지 않고 이동 속도까지 같이 맞춘다. 클립이 만들어진 속도와 실제 이동
    // 속도는 항상 같이 움직여야 하고, 한쪽만 바꾸는 게 발 미끄러짐의 원인이다.
    private static string Assign(Animator animator, AnimatorController controller,
        float walkSpeed, float runSpeed)
    {
        if (animator == null) return " — 캐릭터를 찾지 못했다. Animator와 이동 속도는 손으로 물릴 것.";

        // 리타겟의 나머지 절반. 클립이 Humanoid여도 대상이 Generic이면 결과는 똑같이 T 포즈다.
        // 할당 자체는 그대로 진행한다 — 아바타만 고치면 되는 상태이므로, 여기서 멈추면 오히려
        // 무엇이 남았는지 알기 어렵다.
        if (animator.avatar == null || !animator.avatar.isHuman)
        {
            Debug.LogError($"[Traction] '{animator.gameObject.name}'의 아바타가 Humanoid가 아니다. " +
                           "캐릭터 fbx의 Rig 탭에서 Humanoid로 바꾸고 Apply → Configure에서도 " +
                           "Apply를 누른 뒤(Done만 누르면 저장되지 않는다) 다시 실행한다.");
        }

        Undo.RecordObject(animator, "Build Locomotion Animator");
        animator.runtimeAnimatorController = controller;
        // 루트 모션이 켜져 있으면 클립의 이동과 스크립트의 이동이 겹쳐 이중으로 밀린다.
        animator.applyRootMotion = false;
        EditorUtility.SetDirty(animator);

        // 추가 생성: Animator가 자식에 있을 수 있으므로 위로 먼저 찾는다. 예전에는 선택한
        // 오브젝트에서 아래로만 찾았는데, 그건 항상 루트를 선택한다는 전제였다.
        SimpleCharacterMovement movement = animator.GetComponentInParent<SimpleCharacterMovement>();
        if (movement == null) movement = animator.GetComponentInChildren<SimpleCharacterMovement>();
        if (movement == null) return $" — '{animator.gameObject.name}'의 Animator에 할당했다.";

        SerializedObject so = new SerializedObject(movement);
        so.FindProperty("walkSpeed").floatValue = walkSpeed;
        so.FindProperty("runSpeed").floatValue = runSpeed;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(movement);

        return $" — '{animator.gameObject.name}'의 Animator와 이동 속도({walkSpeed:F2} / {runSpeed:F2})까지 맞췄다.";
    }
}
