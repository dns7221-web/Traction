using UnityEngine;

// 추가 생성(17일차): "이 콜라이더는 지형 위에 덮어 깐 노면이다"라는 표시만 하는 컴포넌트.
//
// 노면 메시(TractionTrackRoad가 만드는 TrackRoadSurface)는 아스팔트뿐 아니라 갓길(흙)까지 덮는다. 그런데
// TractionSurfaceGrip은 "지형(TerrainCollider)이 아니면 사람이 만든 단단한 면 = 아스팔트"로 보기 때문에, 표시가 없으면
// 갓길에서도 아스팔트 그립이 걸린다. 이 컴포넌트가 붙은 콜라이더는 지형처럼 "중심선에서의 거리"로 재질을 판정한다.
//
// 레이어나 태그 대신 컴포넌트로 표시한 이유: 레이어는 32개뿐이고 이미 울타리 전용 레이어를 쓰고 있다. 노면 메시는
// 지형과 똑같이 부딪혀야 하므로 지형과 같은 레이어에 두는 게 맞다. 태그는 문자열 비교라 오타가 컴파일에서 안 잡힌다.
[DisallowMultipleComponent]
public class TractionRoadSurface : MonoBehaviour
{
}
