using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// SapphiArt 기본 컨트롤러는 idle을 허브로 하는 방사형 구조(hit/KO/winpose 데모용)라 이동에 안 맞는다.
// 걷기<->달리기 직접 전이가 없고, 전이마다 Exit Time이 켜져 있어 입력보다 최대 1초 늦게 반응한다.
// 여기서는 전이 자체가 없는 1D 블렌드 트리로 대체한다. 속도 하나로 idle/walk/run이 연속 블렌딩된다.
public static class TractionLocomotionBuilder
{
    private const string OutputFolder = "Assets/Project/Animation";
    private const string OutputPath = OutputFolder + "/TractionLocomotion.controller";
    private const string ClipFolder = "Assets/SapphiArt/SapphiArtchan/Animation";

    // SimpleCharacterMovement가 매 프레임 실제 수평 속도(m/s)를 여기에 넣는다.
    private const string SpeedParameter = TractionLocomotionParams.Speed;

    // 각 클립이 "원래 의도한" 이동 속도. 클립 길이에서 역산했다.
    // walk.anim 1.067초 = 1사이클(2보), 키 1.8m 기준 보폭 약 0.75m -> 1.5m / 1.067s ≈ 1.4m/s
    // running.anim 0.667초 = 1사이클(2보), 달리기 보폭 약 1.5m -> 3.0m / 0.667s ≈ 4.5m/s
    // 이 값과 실제 이동 속도가 어긋난 만큼 발이 미끄러진다. 캐릭터 이동 속도를 여기에 맞추는 게 기본이고,
    // 다른 속도를 쓰고 싶으면 이 임계값이 아니라 이동 속도 쪽을 바꾸면 안 된다 — 둘을 같이 움직여야 한다.
    private const float IdleSpeed = 0f;
    private const float WalkSpeed = 1.4f;
    private const float RunSpeed = 4.5f;

    [MenuItem("Tools/Traction/Build Locomotion Animator")]
    public static void BuildLocomotionAnimator()
    {
        AnimationClip idle = LoadClip("idle");
        AnimationClip walk = LoadClip("walk");
        AnimationClip run = LoadClip("running");
        if (idle == null || walk == null || run == null)
        {
            return;
        }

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
            while (controller.parameters.Length > 0)
            {
                controller.RemoveParameter(0);
            }

            AnimatorStateMachine existing = controller.layers[0].stateMachine;
            foreach (ChildAnimatorState child in existing.states)
            {
                existing.RemoveState(child.state);
            }
        }

        controller.AddParameter(SpeedParameter, AnimatorControllerParameterType.Float);

        // CreateBlendTreeInController가 상태 생성 + 블렌드 트리를 컨트롤러의 서브 에셋으로 등록까지 해준다.
        AnimatorState state = controller.CreateBlendTreeInController("Locomotion", out BlendTree tree);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = SpeedParameter;
        // 자동 임계값은 0~1로 균등 분배해버린다. 우리는 m/s 단위 실제 속도를 넣으므로 직접 지정한다.
        tree.useAutomaticThresholds = false;
        tree.children = new[]
        {
            new ChildMotion { motion = idle, threshold = IdleSpeed, timeScale = 1f },
            new ChildMotion { motion = walk, threshold = WalkSpeed, timeScale = 1f },
            new ChildMotion { motion = run,  threshold = RunSpeed,  timeScale = 1f },
        };

        controller.layers[0].stateMachine.defaultState = state;

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        string assigned = TryAssignToSelection(controller);
        Debug.Log($"[Traction] Locomotion 애니메이터 {(created ? "생성" : "갱신")}: {OutputPath} " +
                  $"(임계값 {IdleSpeed} / {WalkSpeed} / {RunSpeed} m/s){assigned}");
    }

    private static AnimationClip LoadClip(string clipName)
    {
        string path = $"{ClipFolder}/{clipName}.anim";
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
        {
            Debug.LogError($"[Traction] 클립을 찾을 수 없다: {path}. SapphiArt 에셋이 임포트됐는지 확인.");
        }
        return clip;
    }

    // 캐릭터를 선택한 상태로 실행했으면 곧바로 물려준다. 아니면 직접 드래그하라고 알린다.
    private static string TryAssignToSelection(AnimatorController controller)
    {
        GameObject selected = Selection.activeGameObject;
        if (selected == null)
        {
            return " — 캐릭터의 Animator에 직접 물려야 한다.";
        }

        Animator animator = selected.GetComponentInChildren<Animator>();
        if (animator == null)
        {
            return " — 선택한 오브젝트에 Animator가 없다. 직접 물려야 한다.";
        }

        Undo.RecordObject(animator, "Assign Locomotion Controller");
        animator.runtimeAnimatorController = controller;
        EditorUtility.SetDirty(animator);
        return $" — '{animator.gameObject.name}'의 Animator에 자동 할당했다.";
    }
}
