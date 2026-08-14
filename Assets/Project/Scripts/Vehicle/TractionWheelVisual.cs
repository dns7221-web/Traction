using UnityEngine;

// Drives a wheel's mesh from its WheelCollider.
//
// WheelCollider is invisible and never moves its own Transform — it reports where the wheel ended
// up through GetWorldPose instead, which folds together three things the physics worked out this
// step: the suspension travel, the steering angle, and how far the wheel has rolled. Feeding that
// straight into the visual is what makes the suspension and the rolling readable, which on this
// bike is the only way they are visible at all: the model ships as one merged mesh and had to be
// cut apart before there was a wheel to turn.
public class TractionWheelVisual : MonoBehaviour
{
    [SerializeField] private WheelCollider wheel;

    private void LateUpdate()
    {
        if (wheel == null) return;

        // LateUpdate, after the physics step and after anything that moves the bike itself, so the
        // wheel is never drawn a frame behind the chassis it belongs to.
        wheel.GetWorldPose(out Vector3 position, out Quaternion rotation);
        transform.SetPositionAndRotation(position, rotation);
    }
}
