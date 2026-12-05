using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

// Builds the whole riding animator from the motorcycle pack's motion capture, and hands it to the
// ride controller.
//
// HUMANOID ONLY. Every clip here is a Humanoid take, and Humanoid retargeting needs a Humanoid
// Avatar at both ends — a Generic rider silently plays none of it. That is the reason the menu item
// says so: the failure mode is a character that stands there looking normal while nothing plays,
// which is easy to mistake for a wiring problem and waste an hour on.
//
// One state holding a 1D blend tree rather than clips wired together with transitions. The rider's
// lean is a continuous function of how hard the bike is cornering, not a set of discrete poses, and
// transitions between poses would need exit times and conditions that fight the physics. The same
// conclusion the on-foot locomotion reached on day 2, for the same reason.
public static class TractionRidingAnimatorBuilder
{
    private const string OutputFolder = "Assets/Project/Animation";
    private const string OutputPath = OutputFolder + "/TractionRiding.controller";
    private const string ClipRoot = "Assets/MotoInteractionAnimsFREE/Animations";

    // Blend tree entries, in ascending threshold order. -1 is full left lock, +1 full right.
    private static readonly (string Path, float Threshold)[] Motions =
    {
        (ClipRoot + "/Riding/Turn_V1/AS_Turn_V1_Left_Loop.fbx", -1f),
        (ClipRoot + "/Mounted/Idle/AS_Idle_Riding.fbx", 0f),
        (ClipRoot + "/Riding/Turn_V1/AS_Turn_V1_Right_Loop.fbx", 1f),
    };

    [MenuItem("Tools/Traction/라이더 설정/Build Riding Animator (Humanoid)", false, 54)]
    public static void BuildRidingAnimator()
    {
        AnimationClip[] clips = new AnimationClip[Motions.Length];
        for (int i = 0; i < Motions.Length; i++)
        {
            clips[i] = LoadClip(Motions[i].Path);
            if (clips[i] == null) return;
        }

        if (!AssetDatabase.IsValidFolder(OutputFolder))
        {
            Directory.CreateDirectory(OutputFolder);
            AssetDatabase.Refresh();
        }

        // Reused rather than recreated so the reference already sitting on the rider survives.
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

        controller.AddParameter(TractionLocomotionParams.Steer, AnimatorControllerParameterType.Float);

        AnimatorState state = controller.CreateBlendTreeInController("Riding", out BlendTree tree);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = TractionLocomotionParams.Steer;
        // Automatic thresholds would spread the three clips over 0..1; the parameter is signed.
        tree.useAutomaticThresholds = false;

        ChildMotion[] children = new ChildMotion[Motions.Length];
        for (int i = 0; i < Motions.Length; i++)
        {
            children[i] = new ChildMotion
            {
                motion = clips[i],
                threshold = Motions[i].Threshold,
                timeScale = 1f,
            };
        }
        tree.children = children;

        controller.layers[0].stateMachine.defaultState = state;

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        string assigned = Assign(controller);
        Debug.Log($"[Traction] 라이딩 애니메이터 {(created ? "생성" : "갱신")}: {OutputPath} " +
                  $"(좌 / 중립 / 우 블렌드, 파라미터 '{TractionLocomotionParams.Steer}'){assigned}");
    }

    private static AnimationClip LoadClip(string path)
    {
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
        {
            // The __preview__ copies Unity keeps beside imported clips are editor scratch data.
            if (asset is AnimationClip clip && !clip.name.StartsWith("__preview__"))
            {
                return clip;
            }
        }
        Debug.LogError($"[Traction] 클립을 찾을 수 없다: {path}");
        return null;
    }

    private static string Assign(AnimatorController controller)
    {
        TractionRideController rider =
            Object.FindFirstObjectByType<TractionRideController>(FindObjectsInactive.Include);
        if (rider == null) return " — 씬에 TractionRideController가 없어 직접 물려야 한다.";

        SerializedObject so = new SerializedObject(rider);
        SerializedProperty property = so.FindProperty("ridingAnimatorController");
        if (property == null) return string.Empty;

        property.objectReferenceValue = controller;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(rider);
        return $" — '{rider.name}'에 자동 할당했다.";
    }
}
