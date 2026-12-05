using UnityEngine;

// 추가 생성(13일차): 뒷바퀴를 따라 움직이는 체인·고리 묶음(스윙암 흉내).
//
// TractionWheelVisual은 바퀴 메시를 서스펜션이 내려간 자리로 옮기지만, 체인과 바퀴를 두른 고리는 본체 메시에 들어 있어서
// 제자리에 남는다. 휠 콜라이더는 모델 바퀴 자리(서스펜션이 완전히 눌린 자리)에서 아래로만 늘어나므로, 서 있기만 해도
// 바퀴는 모델보다 6.1 cm 내려가 있다. 그래서 플레이 중에는 체인 고리가 스프로킷보다 6 cm 위에 떠서 타이어 어깨에 걸렸다.
//
// 실제 바이크의 스윙암처럼, 앞 스프로킷 중심(이 오브젝트의 위치)을 축으로 돌려 뒤쪽 끝(모델의 뒷바퀴 축 자리)이 지금
// 바퀴 중심을 향하게 한다. 회전만 하므로 앞 스프로킷을 감은 체인 앞끝은 제자리에 남는다. 바퀴는 서스펜션 방향(위아래)으로
// 곧게 움직이고 이쪽은 원호를 그리므로 팔 길이가 아주 조금 어긋나는데, 팔 약 41 cm에 6 cm 내려가도 0.5 cm 안쪽이라 무시한다.
//
// 만드는 곳: Tools → Traction → 바이크 설정 → Build Rear Wheel Follower(TractionRearWheelFollowerBuilder). 편집 모드에서는 돌리지 않으므로
// 모델 그대로 보인다.
public class TractionRearWheelFollower : MonoBehaviour
{
    [SerializeField] private WheelCollider wheel;
    [Tooltip("모델 자세(편집 모드)에서 뒷바퀴 축 위치, 부모 공간. 이 점이 지금 바퀴 중심을 따라간다.")]
    [SerializeField] private Vector3 restAxle;

    // 모델 자세의 회전. 매 프레임 여기에 스윙 각도만 얹는다.
    private Quaternion restRotation;

    // 만든 도구가 부른다. 직렬화 필드라 Inspector에서 고칠 일은 없지만, 값을 넣는 곳을 한 군데로 모으려고 둔다.
    public void Configure(WheelCollider rearWheel, Vector3 restAxleInParent)
    {
        wheel = rearWheel;
        restAxle = restAxleInParent;
    }

    private void Awake()
    {
        restRotation = transform.localRotation;
    }

    private void LateUpdate()
    {
        if (wheel == null || transform.parent == null) return;

        // LateUpdate에서 바퀴 메시(TractionWheelVisual)와 같은 GetWorldPose를 읽어서, 둘이 같은 프레임 자세를 쓴다.
        wheel.GetWorldPose(out Vector3 position, out _);
        Transform parent = transform.parent;
        Vector3 axleNow = parent.InverseTransformPoint(position);
        Vector3 pivot = transform.localPosition;
        // 바이크 좌우 축(부모 공간). 이 축으로만 돌려야 체인이 옆으로 기울지 않는다.
        Vector3 lateral = parent.InverseTransformDirection(wheel.transform.right);

        // 회전 중심에서 본 모델 축 자리와 지금 바퀴 중심을 측면(좌우 축에 수직인 면)에 투영해 그 사이 각도만큼 돌린다.
        // 회전 중심이 체인 쪽(왼쪽)에 있어 좌우 성분이 섞여 있으므로 투영하지 않으면 각도가 커진다.
        Vector3 from = Vector3.ProjectOnPlane(restAxle - pivot, lateral);
        Vector3 to = Vector3.ProjectOnPlane(axleNow - pivot, lateral);
        float angle = Vector3.SignedAngle(from, to, lateral);
        transform.localRotation = Quaternion.AngleAxis(angle, lateral) * restRotation;
    }
}
