using System.Collections.Generic;
using UnityEngine;

// Swings the skirt panels out of the legs' way.
//
// Same cause as the open hands, from the other side. Humanoid retargeting writes the bones the avatar
// maps and nothing else, and this character's 34 skirt bones are not mapped at all — so they hold
// their bind pose forever, a standing cone, while the legs fold forward into it. On foot that never
// showed, because walking keeps the thighs inside the cone; sitting on a bike puts them straight
// through it.
//
// No pose is authored and no angles are typed in. Each panel is told where it hangs and where the
// nearest thigh went, and it follows that thigh by however much it faces it. That keeps working when
// the legs move — walking, mounting, the seated pose — instead of fixing one frame of one clip, and
// it survives a change of character because everything it needs is measured off the rig.
//
// Runs in LateUpdate, after the Animator. Anything earlier is overwritten and looks like a no-op.
// Every bone is returned to its rest rotation first, so a frame's result never depends on the last
// one — nothing here accumulates.
[RequireComponent(typeof(Animator))]
public class TractionSkirtDriver : MonoBehaviour
{
    // Bones are found by name. There is no other handle on them: they are outside the Humanoid
    // avatar, so the Animator cannot name them and no component references them. One substring
    // catches all three families this character ships — Skirt_*, OuterSkirt_*, BackSkirt_*.
    private const string NameMarker = "Skirt";

    [SerializeField, Range(0f, 1f)] private float weight = 1f;
    // How far a panel goes toward lying along the thigh. 1 puts it flat on the leg, which reads as
    // shrink-wrapped; a little short of that leaves the cloth looking draped over it.
    [SerializeField, Range(0f, 1f)] private float follow = 0.8f;
    // How narrowly a panel has to face a thigh before it reacts. Higher keeps the back panels still
    // while the front ones lift, which is what a skirt does when you sit.
    //
    // 1, not the 2 this started at. Squaring was chosen with a standing pose in mind, where the thighs
    // point straight ahead and only the front panels are in the way. Sitting on the bike splays them
    // sideways as well — the measured knee bearing is (0, ±0.47, 0.88) — so the legs come out through
    // the SIDE panels, and those face the thigh at about 0.55. Squaring cut them to 0.30 and left the
    // panels that were actually being penetrated as the ones that barely moved.
    [SerializeField] private float facingSharpness = 1f;

    [Header("진단")]
    // 0보다 크면 방위 판정을 건너뛰고 모든 자락을 이 비율만큼 다리 쪽으로 눕힌다.
    //
    // Follow를 아무리 바꿔도 화면이 그대로일 때, 원인이 "본을 돌리는 배선이 안 돈다"인지
    // "방위 계산이 전부 0을 낸다"인지 갈라내는 스위치다. 이걸 올려서 치마가 움직이면 배선은
    // 정상이고 방위 계산이 범인이다.
    [SerializeField, Range(0f, 1f)] private float debugFollowAll;

    private Transform hips;
    private Transform[] thighs;
    private Transform[] knees;
    private Panel[] panels;
    // The body's up axis, in hips-local space. Measured from the spine rather than assumed to be the
    // hips' local Y, which differs per rig.
    private Vector3 bodyUp = Vector3.up;

    private struct Panel
    {
        public Transform Bone;
        public Quaternion RestLocalRotation;
        // Bone -> child, in hips space. Where the panel hangs when nothing disturbs it.
        public Vector3 RestDirection;
        // Which way round the body this panel sits, horizontal only. Taken from the bone's position
        // rather than its direction: a panel hangs straight down, so its direction says nothing about
        // whether it is the front panel or the back one.
        public Vector3 Facing;
    }

    private void Awake()
    {
        Animator animator = GetComponent<Animator>();
        hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Transform spine = animator.GetBoneTransform(HumanBodyBones.Spine);

        Transform thighL = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        Transform thighR = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        Transform kneeL = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        Transform kneeR = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);

        if (hips == null || thighL == null || thighR == null || kneeL == null || kneeR == null)
        {
            Debug.LogWarning("[Traction] 치마 구동에 필요한 골반·다리 본을 찾지 못했다. 비활성화한다.");
            enabled = false;
            return;
        }

        thighs = new[] { thighL, thighR };
        knees = new[] { kneeL, kneeR };

        if (spine != null)
        {
            Vector3 up = hips.InverseTransformDirection(spine.position - hips.position);
            if (up.sqrMagnitude > 1e-8f) bodyUp = up.normalized;
        }

        panels = CollectPanels();
        if (panels.Length == 0)
        {
            Debug.LogWarning("[Traction] 치마 본을 찾지 못했다(이름에 'Skirt'가 들어가고 자식이 있는 것). " +
                             "비활성화한다.");
            enabled = false;
            return;
        }

        ReportSkinning();
    }

    // 찾은 본이 실제로 메시를 움직이는지 확인한다.
    //
    // 이름이 본처럼 생겼다고 스킨 웨이트를 받는 건 아니다. 치마가 골반 본에만 물려 있고 Skirt_*는
    // 껍데기로만 남아 있는 리그도 흔한데, 그러면 이 컴포넌트는 정상 동작하면서 화면은 하나도 안
    // 바뀐다 — "돌긴 도는데 아무 일도 안 일어나는" 실패 방식이고, 원인을 로직에서 찾게 만든다.
    //
    // SkinnedMeshRenderer.bones가 곧 답이다. 거기 없는 본은 무슨 짓을 해도 메시에 안 닿는다.
    private void ReportSkinning()
    {
        HashSet<Transform> skinned = new HashSet<Transform>();
        foreach (SkinnedMeshRenderer renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            foreach (Transform bone in renderer.bones)
            {
                if (bone != null) skinned.Add(bone);
            }
        }

        int driven = 0;
        foreach (Panel panel in panels)
        {
            if (skinned.Contains(panel.Bone)) driven++;
        }

        string sample = panels.Length > 0 ? panels[0].Bone.name : "-";
        if (driven == 0)
        {
            Debug.LogWarning($"[Traction] 치마 본 {panels.Length}개를 찾았지만 " +
                             "그중 메시에 물린 것이 하나도 없다. 이 본들은 돌려도 옷이 안 움직인다 — " +
                             "치마가 골반 본에만 스킨돼 있다는 뜻이고, 본을 돌리는 방식으로는 못 고친다.");
            enabled = false;
            return;
        }

        Debug.Log($"[Traction] 치마 본 {panels.Length}개 (메시에 물린 것 {driven}개). 예: '{sample}'. " +
                  $"몸 위쪽 축 {bodyUp}");
    }

    // Rest data is read here, before anything has animated: skirt bones are untouched by the
    // retarget, so their local rotations at Awake are the bind pose by definition.
    private Panel[] CollectPanels()
    {
        List<Panel> found = new List<Panel>();

        foreach (Transform bone in GetComponentsInChildren<Transform>(true))
        {
            if (!bone.name.Contains(NameMarker)) continue;
            // Tips have nothing to point, and mesh nodes that happen to be named after the skirt
            // have no children either — this drops both.
            if (bone.childCount == 0) continue;

            Vector3 direction = hips.InverseTransformDirection(bone.GetChild(0).position - bone.position);
            if (direction.sqrMagnitude < 1e-8f) continue;

            Vector3 offset = hips.InverseTransformPoint(bone.position);
            Vector3 facing = Horizontal(offset);
            // A panel sitting on the body's centre line has no side to face. It still hangs, so it
            // stays in the list with the facing of its own hang direction as a fallback.
            if (facing.sqrMagnitude < 1e-6f) facing = Horizontal(direction);
            if (facing.sqrMagnitude < 1e-6f) continue;

            found.Add(new Panel
            {
                Bone = bone,
                RestLocalRotation = bone.localRotation,
                RestDirection = direction.normalized,
                Facing = facing.normalized,
            });
        }

        return found.ToArray();
    }

    private void LateUpdate()
    {
        // Reset first, always. These bones are ours alone — nothing else writes them — so last
        // frame's result is still sitting there, and applying on top of it would wind the skirt up
        // a little more every frame.
        for (int i = 0; i < panels.Length; i++)
        {
            panels[i].Bone.localRotation = panels[i].RestLocalRotation;
        }

        if (weight <= 0.001f) return;

        // Where each leg went, and which way round the body it points now. The knee gives both: its
        // direction from the hip is the thigh, and its horizontal offset is the side it swung to,
        // which is what separates the left-front panels from the right-front ones.
        Vector3[] legDirections = new Vector3[thighs.Length];
        Vector3[] legFacings = new Vector3[thighs.Length];
        for (int i = 0; i < thighs.Length; i++)
        {
            Vector3 direction = hips.InverseTransformDirection(knees[i].position - thighs[i].position);
            legDirections[i] = direction.sqrMagnitude > 1e-8f ? direction.normalized : Vector3.zero;

            Vector3 facing = Horizontal(hips.InverseTransformPoint(knees[i].position));
            legFacings[i] = facing.sqrMagnitude > 1e-6f ? facing.normalized : Vector3.zero;
        }

        foreach (Panel panel in panels)
        {
            ApplyPanel(panel, legDirections, legFacings);
        }
    }

    // 이 자락이 어느 다리를, 얼마나 따라가야 하는지.
    //
    // 둘을 섞지 않고 가장 강한 쪽 하나를 쓴다. 앞 중앙 자락이 양쪽에서 반반씩 당겨지면 결국
    // 아래로 되돌아가서, 정작 제일 관통이 심한 자락이 안 움직인다.
    private bool TryGetInfluence(Panel panel, Vector3[] legDirections, Vector3[] legFacings,
        out float best, out Vector3 target)
    {
        best = 0f;
        target = Vector3.zero;

        for (int i = 0; i < legDirections.Length; i++)
        {
            if (legFacings[i] == Vector3.zero || legDirections[i] == Vector3.zero) continue;

            float facing = Vector3.Dot(panel.Facing, legFacings[i]);
            // 진단 모드에서는 방위 판정을 건너뛴다. 자락이 어느 쪽을 보든 무조건 따라가게 해서,
            // "배선이 안 도는 것"과 "방위 계산이 0을 내는 것"을 갈라낸다.
            float influence = debugFollowAll > 0f
                ? debugFollowAll
                : (facing <= 0f ? 0f : Mathf.Pow(facing, facingSharpness));

            if (influence > best)
            {
                best = influence;
                target = legDirections[i];
            }
        }

        return best > 0.001f && target != Vector3.zero;
    }

    private void ApplyPanel(Panel panel, Vector3[] legDirections, Vector3[] legFacings)
    {
        if (!TryGetInfluence(panel, legDirections, legFacings, out float best, out Vector3 target)) return;

        // Toward the thigh, never past it. Slerp because these are directions — lerping shortens the
        // vector as the two diverge, which would make the panel visibly retract toward the hip.
        Vector3 wanted = Vector3.Slerp(panel.RestDirection, target, best * follow * weight);

        // Applied as the rotation from where the panel currently points to where it should. The bone
        // is already at rest, so "currently" is the rest direction.
        Quaternion turn = Quaternion.FromToRotation(
            hips.TransformDirection(panel.RestDirection),
            hips.TransformDirection(wanted));
        panel.Bone.rotation = turn * panel.Bone.rotation;
    }

    private Vector3 Horizontal(Vector3 v) => v - bodyUp * Vector3.Dot(v, bodyUp);

    // 자락별 방위 정렬을 그대로 찍는다. Play 중 컴포넌트 헤더를 우클릭해서 실행한다.
    //
    // 화면만 보고 "안 움직인다"에서 원인으로 가는 길이 없어서 넣었다. 여기 찍히는 dot 값이
    // 전부 0 근처면 자락과 다리의 방위가 같은 평면에서 비교되고 있지 않다는 뜻이고, 그건
    // 수평면을 정하는 bodyUp이 틀렸다는 신호다.
    [ContextMenu("Log Panel Influences")]
    private void LogInfluences()
    {
        if (panels == null || panels.Length == 0)
        {
            Debug.Log("[Traction] 치마 자락이 없다. Play 중에 실행할 것.");
            return;
        }

        Vector3 kneeFacingL = Horizontal(hips.InverseTransformPoint(knees[0].position));
        Vector3 kneeFacingR = Horizontal(hips.InverseTransformPoint(knees[1].position));
        string report = $"[Traction] 치마 방위 진단 — bodyUp {bodyUp}, " +
                        $"왼무릎 방위 {kneeFacingL.normalized} (크기 {kneeFacingL.magnitude:F3}), " +
                        $"오른무릎 방위 {kneeFacingR.normalized} (크기 {kneeFacingR.magnitude:F3})";

        foreach (Panel panel in panels)
        {
            float dotL = Vector3.Dot(panel.Facing, kneeFacingL.normalized);
            float dotR = Vector3.Dot(panel.Facing, kneeFacingR.normalized);
            report += $"\n  {panel.Bone.name,-26} 방위 {panel.Facing} " +
                      $"dot 좌 {dotL:F2} 우 {dotR:F2}";
        }

        Debug.Log(report);
    }
}
