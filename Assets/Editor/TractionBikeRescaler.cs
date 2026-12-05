using UnityEditor;
using UnityEngine;

// Rescales a finished bike rig to a real-world wheelbase, moving every dependent number with it.
//
// Scaling a bike by hand means touching seven things that all have to stay consistent: the visual's
// scale, both wheel positions, both radii, both suspension distances, the seat, the IK sockets and
// the chassis collider. Miss one and the failure is indirect — a wheel radius that no longer
// matches its axle height buries the bike, a stale collider drags on the ground, a seat left behind
// puts the rider inside the engine. Every one of those has already happened on this bike.
//
// Wheelbase is the input rather than a scale factor because it is the number with a right answer:
// a sports bike measures 1.38-1.45m between axles, and everything else on a bike is proportional
// to it. Matching it makes the model the right size relative to a 1.7m rider, and it is also what
// the lean equation divides by, so getting it wrong makes the bike twitchy as well as ugly.
public static class TractionBikeRescaler
{
    // 1.38-1.45m is a sports bike. This model is a chopper — long forks, wheelbase-to-wheel ratio
    // of 6.3 against a sports bike's 4.5 — and squeezing it to sports-bike length would leave the
    // wheels comically small for the frame. Cruisers run 1.65-1.75m.
    private const float TargetWheelbase = 1.7f;

    [MenuItem("Tools/Traction/바이크 설정/Rescale Bike To Real Size", false, 44)]
    public static void Rescale()
    {
        GameObject selected = Selection.activeGameObject;
        TractionBikeController bike = selected != null ? selected.GetComponentInParent<TractionBikeController>() : null;
        if (bike == null)
        {
            Debug.LogError("[Traction] 바이크 리그(TractionBikeController가 붙은 오브젝트)를 선택하고 실행할 것.");
            return;
        }

        Transform root = bike.transform;
        WheelCollider front = FindWheel(root, "WheelFront");
        WheelCollider rear = FindWheel(root, "WheelRear");
        if (front == null || rear == null)
        {
            Debug.LogError("[Traction] WheelFront / WheelRear를 찾을 수 없다.");
            return;
        }

        float current = Vector3.Distance(front.transform.localPosition, rear.transform.localPosition);
        if (current < 0.01f)
        {
            Debug.LogError("[Traction] 현재 휠베이스가 0에 가깝다. 휠 위치를 먼저 잡을 것.");
            return;
        }

        float factor = TargetWheelbase / current;
        if (Mathf.Abs(factor - 1f) < 0.001f)
        {
            Debug.Log($"[Traction] 이미 목표 크기다 (휠베이스 {current:F2}m).");
            return;
        }

        // The visual carries the model's own scale, so it is scaled rather than repositioned.
        Transform visual = root.Find("Visual");
        if (visual != null)
        {
            Undo.RecordObject(visual, "Rescale Bike");
            visual.localScale *= factor;
        }

        // Measured after the scale, because that is what the wheels are about to be placed against.
        // Axle height is tied to the radius rather than scaled on its own — a wheel resting on the
        // ground has its axle exactly one radius above it, and drift between the two is what buries
        // the bike or leaves it hovering. What that height is measured FROM is the ground line, and
        // this model's ground line is not the rig's origin: it hangs well below its own pivot.
        //
        // Reading zero for it used to work, back when the builder placed the wheels from body
        // proportions and put the model's lowest point at the origin by construction. Fitting the
        // wheels to the mesh instead broke that quietly, and the wheels ended up a ground line's
        // worth into the air — visible as gizmos floating over the bike rather than as any error.
        float groundY = TractionBikeSetup.TryMeasureModelBounds(root, out Bounds model) ? model.min.y : 0f;

        foreach (WheelCollider wheel in new[] { front, rear })
        {
            Undo.RecordObject(wheel.transform, "Rescale Bike");
            Vector3 position = wheel.transform.localPosition * factor;
            Undo.RecordObject(wheel, "Rescale Bike");
            wheel.radius *= factor;
            wheel.suspensionDistance *= factor;
            position.y = groundY + wheel.radius;
            wheel.transform.localPosition = position;

            // The suspension has to hold the same mass over a shorter travel, so the spring rate
            // rises as the travel shrinks rather than staying put and bottoming out.
            JointSpring spring = wheel.suspensionSpring;
            spring.spring /= factor;
            spring.damper /= factor;
            wheel.suspensionSpring = spring;

            wheel.forceAppPointDistance = wheel.radius;

            // Wheel meshes cut out by the splitter live under the collider, and carry the model's
            // scale the same way the chassis visual does — left alone they stay full size while the
            // body shrinks, and the bike becomes two enormous wheels with nothing between them.
            // Nothing to do on a model whose wheels are their own parts: those hang off Visual and
            // were already scaled with it above.
            foreach (Transform child in wheel.transform)
            {
                Undo.RecordObject(child, "Rescale Bike");
                child.localScale *= factor;
                child.localPosition *= factor;
            }
        }

        // Everything else parented to the root is a point on the bike, so it moves with the scale.
        foreach (Transform child in root)
        {
            if (child == visual) continue;
            if (child.name == "Wheels") continue;

            Undo.RecordObject(child, "Rescale Bike");
            child.localPosition *= factor;
        }

        BoxCollider chassis = root.GetComponent<BoxCollider>();
        if (chassis != null)
        {
            Undo.RecordObject(chassis, "Rescale Bike");
            chassis.center *= factor;
            chassis.size *= factor;
        }

        EditorUtility.SetDirty(root.gameObject);
        Debug.Log($"[Traction] 휠베이스 {current:F2}m -> {TargetWheelbase:F2}m (배율 {factor:F3}). " +
                  $"휠 반지름 {front.radius:F3}m. 바퀴 메시를 휠 밑에 붙여뒀다면 같이 줄었는지 확인할 것.");
    }

    private static WheelCollider FindWheel(Transform root, string name)
    {
        foreach (WheelCollider wheel in root.GetComponentsInChildren<WheelCollider>())
        {
            if (wheel.name == name) return wheel;
        }
        return null;
    }
}
