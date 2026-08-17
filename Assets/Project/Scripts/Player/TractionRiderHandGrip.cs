using UnityEngine;
using UnityEngine.Animations.Rigging;

// Curls the rider's fingers around the bars while riding.
//
// Why this needs code at all: Humanoid retargeting only writes bones the clip has curves for. Riding
// motion capture is shot without finger markers, so the fingers arrive with no animation and hold
// their bind pose — an open, flat hand. Laid on a handlebar that reads as resting on the bar rather
// than holding it, which is exactly what the IK'd hands looked like once they reached the grips.
//
// The skirt has the same cause from the other direction: its 34 bones are not part of the Humanoid
// avatar at all, so retargeting never touches them either and they keep a standing silhouette while
// the legs fold. Both are "bones the retarget leaves behind", and both are fixed the same way —
// write them from LateUpdate, after the Animator has laid down the pose it does know about.
//
// The curl axis is derived from the hand itself rather than typed in. Which local axis a finger bends
// around differs per rig, and getting it wrong bends fingers sideways; the direction across the palm
// (index knuckle to pinky knuckle) is that axis by definition, on any rig, and the thumb tells us
// which way is "closed".
[RequireComponent(typeof(Animator))]
public class TractionRiderHandGrip : MonoBehaviour
{
    // Degrees per joint, base to tip. A fist closes most at the middle joint, which is why these are
    // not equal — a uniform curl reads as a claw.
    [SerializeField] private float proximalCurl = 50f;
    [SerializeField] private float intermediateCurl = 60f;
    [SerializeField] private float distalCurl = 35f;
    // The thumb opposes rather than curls, so it travels far less before it meets the bar.
    [SerializeField] private float thumbCurl = 22f;

    // 0 = untouched animation pose, 1 = full grip. Driven from the rider's IK rig so the hands close
    // as they reach the bars instead of snapping shut the instant F is pressed.
    [SerializeField] private Rig sourceRig;
    [SerializeField, Range(0f, 1f)] private float manualWeight;

    private Animator animator;
    private Hand left;
    private Hand right;

    // One hand's bones plus the curl axis measured off them.
    private readonly struct Hand
    {
        public readonly Transform[] Joints;
        public readonly float[] Angles;
        // World-space at capture time. Recomputed every frame because the wrist moves.
        public readonly Transform Wrist;
        public readonly Transform IndexBase;
        public readonly Transform PinkyBase;
        public readonly Transform MiddleBase;
        public readonly Transform ThumbBase;

        public bool Valid => Joints != null && Joints.Length > 0;

        public Hand(Transform[] joints, float[] angles, Transform wrist,
            Transform indexBase, Transform pinkyBase, Transform middleBase, Transform thumbBase)
        {
            Joints = joints;
            Angles = angles;
            Wrist = wrist;
            IndexBase = indexBase;
            PinkyBase = pinkyBase;
            MiddleBase = middleBase;
            ThumbBase = thumbBase;
        }
    }

    private void Awake()
    {
        animator = GetComponent<Animator>();
        if (sourceRig == null) sourceRig = GetComponentInChildren<Rig>();

        left = BuildHand(true);
        right = BuildHand(false);

        if (!left.Valid && !right.Valid)
        {
            // Loud, because the failure is silent otherwise: the hands simply stay open and it reads
            // as the grip sockets being in the wrong place rather than as missing bones.
            Debug.LogWarning("[Traction] 손가락 본을 찾지 못했다. 아바타에 손가락이 매핑돼 있지 않고 " +
                             "이름 규칙(Index_01_L 등)에도 안 맞는다. 손은 편 채로 남는다.");
            enabled = false;
        }
    }

    // After the Animator, before rendering. Running earlier means the Animator overwrites this and
    // nothing appears to happen.
    private void LateUpdate()
    {
        float weight = Mathf.Clamp01(sourceRig != null ? sourceRig.weight : manualWeight);
        if (weight <= 0.001f) return;

        Curl(left, weight);
        Curl(right, weight);
    }

    private void Curl(Hand hand, float weight)
    {
        if (!hand.Valid) return;
        if (!TryGetBendAxis(hand, out Vector3 axis)) return;

        for (int i = 0; i < hand.Joints.Length; i++)
        {
            Transform joint = hand.Joints[i];
            if (joint == null) continue;

            // World-space so every finger uses the same measured axis. Applied base to tip, and each
            // child has already inherited its parent's turn by the time we get to it, so the angles
            // add up into a curl rather than fighting each other.
            joint.rotation = Quaternion.AngleAxis(hand.Angles[i] * weight, axis) * joint.rotation;
        }
    }

    // The axis fingers bend around, measured live.
    //
    // Across the palm (index knuckle to pinky knuckle) is that axis on any rig. The remaining question
    // is the sign — which of the two ways round is "closing" — and the thumb answers it, because the
    // thumb sits on the palm side by construction.
    private bool TryGetBendAxis(Hand hand, out Vector3 axis)
    {
        axis = Vector3.zero;
        if (hand.IndexBase == null || hand.PinkyBase == null ||
            hand.MiddleBase == null || hand.Wrist == null)
        {
            return false;
        }

        Vector3 across = hand.PinkyBase.position - hand.IndexBase.position;
        Vector3 along = hand.MiddleBase.position - hand.Wrist.position;
        if (across.sqrMagnitude < 1e-8f || along.sqrMagnitude < 1e-8f) return false;

        across.Normalize();
        along.Normalize();

        // Rotating `along` about `across` by a positive angle sends it toward this vector.
        Vector3 toward = Vector3.Cross(across, along);
        // The thumb marks the palm side. Without a thumb bone, fall back to the wrist's own down
        // axis, which is the palm side on a rig posed with palms facing inward.
        Vector3 palmSide = hand.ThumbBase != null
            ? hand.ThumbBase.position - hand.MiddleBase.position
            : -hand.Wrist.up;

        axis = Vector3.Dot(toward, palmSide) >= 0f ? across : -across;
        return true;
    }

    // Humanoid mapping first, bone names second. The mapping is the reliable route when it exists,
    // but a rig can carry finger bones without them being mapped — and this character's avatar was
    // auto-mapped, which is exactly the case where that happens quietly.
    private Hand BuildHand(bool isLeft)
    {
        Transform wrist = Bone(isLeft ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand, isLeft, "Hand");
        Transform indexBase = Finger(isLeft, "Index", 1, HumanBodyBones.LeftIndexProximal, HumanBodyBones.RightIndexProximal);
        Transform pinkyBase = Finger(isLeft, "Pinky", 1, HumanBodyBones.LeftLittleProximal, HumanBodyBones.RightLittleProximal);
        Transform middleBase = Finger(isLeft, "Middle", 1, HumanBodyBones.LeftMiddleProximal, HumanBodyBones.RightMiddleProximal);
        Transform thumbBase = Finger(isLeft, "Thumb", 1, HumanBodyBones.LeftThumbProximal, HumanBodyBones.RightThumbProximal);

        System.Collections.Generic.List<Transform> joints = new System.Collections.Generic.List<Transform>();
        System.Collections.Generic.List<float> angles = new System.Collections.Generic.List<float>();

        AddFinger(joints, angles, isLeft, "Index",
            HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal,
            HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal,
            proximalCurl, intermediateCurl, distalCurl);
        AddFinger(joints, angles, isLeft, "Middle",
            HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal,
            HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal,
            proximalCurl, intermediateCurl, distalCurl);
        AddFinger(joints, angles, isLeft, "Ring",
            HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal,
            HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal,
            proximalCurl, intermediateCurl, distalCurl);
        AddFinger(joints, angles, isLeft, "Pinky",
            HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal,
            HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal,
            proximalCurl, intermediateCurl, distalCurl);
        AddFinger(joints, angles, isLeft, "Thumb",
            HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal,
            HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal,
            thumbCurl, thumbCurl, thumbCurl * 0.8f);

        return new Hand(joints.ToArray(), angles.ToArray(), wrist,
                        indexBase, pinkyBase, middleBase, thumbBase);
    }

    private void AddFinger(System.Collections.Generic.List<Transform> joints,
        System.Collections.Generic.List<float> angles, bool isLeft, string name,
        HumanBodyBones l1, HumanBodyBones l2, HumanBodyBones l3,
        HumanBodyBones r1, HumanBodyBones r2, HumanBodyBones r3,
        float a1, float a2, float a3)
    {
        Transform j1 = Finger(isLeft, name, 1, l1, r1);
        Transform j2 = Finger(isLeft, name, 2, l2, r2);
        Transform j3 = Finger(isLeft, name, 3, l3, r3);

        if (j1 != null) { joints.Add(j1); angles.Add(a1); }
        if (j2 != null) { joints.Add(j2); angles.Add(a2); }
        if (j3 != null) { joints.Add(j3); angles.Add(a3); }
    }

    private Transform Finger(bool isLeft, string name, int segment, HumanBodyBones leftBone, HumanBodyBones rightBone)
    {
        Transform mapped = animator.GetBoneTransform(isLeft ? leftBone : rightBone);
        if (mapped != null) return mapped;

        // SapphiArt-chan's naming: Index_01_L, Thumb_03_R, and so on.
        return FindByName($"{name}_{segment:00}_{(isLeft ? "L" : "R")}");
    }

    private Transform Bone(HumanBodyBones bone, bool isLeft, string fallbackName)
    {
        Transform mapped = animator.GetBoneTransform(bone);
        return mapped != null ? mapped : FindByName($"{fallbackName}_{(isLeft ? "L" : "R")}");
    }

    private Transform FindByName(string name)
    {
        foreach (Transform child in GetComponentsInChildren<Transform>(true))
        {
            if (child.name == name) return child;
        }
        return null;
    }
}
