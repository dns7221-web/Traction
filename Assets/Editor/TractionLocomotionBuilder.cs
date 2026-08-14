using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// 도보 로코모션 애니메이터를 1D 블렌드 트리로 만든다.
//
// HUMANOID 전용. 클립이 Humanoid 모캡(Mixamo)이라 대상 캐릭터도 Humanoid 아바타여야 한다.
// Generic 리그에 물리면 에러 없이 조용히 아무것도 재생되지 않는다.
//
// 전이 대신 블렌드 트리인 이유는 그대로다 — 에셋 기본 컨트롤러는 idle을 허브로 하는 방사형
// 구조였고, 모든 전이에 Exit Time이 걸려 입력보다 최대 1초 늦게 반응했다. 속도 하나로 도는
// 블렌드 트리는 전이 자체가 없다.
public static class TractionLocomotionBuilder
{
    private const string OutputFolder = "Assets/Project/Animation";
    private const string OutputPath = OutputFolder + "/TractionLocomotion.controller";
    private const string ClipFolder = "Assets/Project/Animation/RunningAmation";

    // 클립에 루트 모션이 없을 때 쓰는 추정 보폭(m). 한 사이클 = 두 걸음.
    private const float WalkStrideLength = 0.75f;
    private const float RunStrideLength = 1.5f;

    [MenuItem("Tools/Traction/Build Locomotion Animator (Humanoid)")]
    public static void BuildLocomotionAnimator()
    {
        AnimationClip idle = LoadClip("Idle");
        AnimationClip walk = LoadClip("Walking");
        AnimationClip run = LoadClip("Running");
        if (idle == null || walk == null || run == null) return;

        // 임계값을 손으로 적지 않고 클립에서 역산한다. 이 값과 실제 이동 속도가 어긋난 만큼 발이
        // 미끄러지는데, 손으로 적어두면 클립을 갈아끼울 때마다 어긋난 채로 남는다.
        float walkSpeed = AuthoredSpeed(walk, WalkStrideLength);
        float runSpeed = AuthoredSpeed(run, RunStrideLength);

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
            new ChildMotion { motion = run,  threshold = runSpeed,  timeScale = 1f },
        };

        controller.layers[0].stateMachine.defaultState = state;

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        string assigned = AssignToSelection(controller, walkSpeed, runSpeed);
        Debug.Log($"[Traction] 로코모션 애니메이터 {(created ? "생성" : "갱신")}: {OutputPath} " +
                  $"(임계값 0 / {walkSpeed:F2} / {runSpeed:F2} m/s){assigned}");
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

    private static AnimationClip LoadClip(string clipName)
    {
        string path = $"{ClipFolder}/{clipName}.fbx";
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
        {
            // 임포트된 클립 옆에 유니티가 두는 __preview__ 사본은 에디터 임시 데이터다.
            if (asset is AnimationClip clip && !clip.name.StartsWith("__preview__"))
            {
                return clip;
            }
        }
        Debug.LogError($"[Traction] 클립을 찾을 수 없다: {path}");
        return null;
    }

    // 컨트롤러만 물리고 끝내지 않고 이동 속도까지 같이 맞춘다. 클립이 만들어진 속도와 실제 이동
    // 속도는 항상 같이 움직여야 하고, 한쪽만 바꾸는 게 발 미끄러짐의 원인이다.
    private static string AssignToSelection(AnimatorController controller, float walkSpeed, float runSpeed)
    {
        GameObject selected = Selection.activeGameObject;
        if (selected == null) return " — 캐릭터를 선택하고 실행하면 Animator와 이동 속도까지 맞춰준다.";

        Animator animator = selected.GetComponentInChildren<Animator>();
        if (animator == null) return " — 선택한 오브젝트에 Animator가 없다.";

        Undo.RecordObject(animator, "Build Locomotion Animator");
        animator.runtimeAnimatorController = controller;
        // 루트 모션이 켜져 있으면 클립의 이동과 스크립트의 이동이 겹쳐 이중으로 밀린다.
        animator.applyRootMotion = false;
        EditorUtility.SetDirty(animator);

        SimpleCharacterMovement movement = selected.GetComponentInChildren<SimpleCharacterMovement>();
        if (movement == null) return $" — '{animator.gameObject.name}'의 Animator에 할당했다.";

        SerializedObject so = new SerializedObject(movement);
        so.FindProperty("walkSpeed").floatValue = walkSpeed;
        so.FindProperty("runSpeed").floatValue = runSpeed;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(movement);

        return $" — '{animator.gameObject.name}'의 Animator와 이동 속도({walkSpeed:F2} / {runSpeed:F2})까지 맞췄다.";
    }
}
