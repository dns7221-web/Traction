using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// 추가 생성(12일차): 뒷바퀴 옆면 밖으로 튀어나온 스프로킷(체인 톱니)과, 그것과 맞물린 본체 쪽 체인을 타이어 옆면 안쪽으로 밀어 넣는다.
//
// 이 모델(SuperMotors_9_)의 뒷바퀴 메시에는 왼쪽 옆면에 스프로킷 고리 1개, 톱니 64개, 볼트 18개가 같이 들어 있다.
// 광폭 타이어 옆면보다 2~3 cm 바깥으로 나와 있어서 뒤에서 보면 타이어 옆에 흰 세로줄처럼 보였다. 피벗·축·방향은
// 정상이었으므로 코드가 아니라 메시 모양의 문제다.
// 수정: 본체 메시(_012)에도 같은 선상에 체인 고리, 축을 감싸는 고리, 볼트가 있다. 바퀴 스프로킷만 옮기면 체인과의 맞물림이
// 어긋나고 체인만 바깥에 남는다. 그래서 본체 쪽 조각도 바퀴와 같은 거리만큼 옮긴다.
//
// 수정(13일차): 안쪽으로 넣던 것을 바깥으로 빼는 쪽으로 바꿨다(TractionWheelSprocketInset → TractionRearChainLine,
// 메뉴 Inset Rear Sprocket → Offset Rear Chain Line).
//   이 타이어는 단면이 둥근 광폭 타이어다. 옆면은 반지름 20~26 cm에서만 −13 cm로 가장 넓고, 트레드 쪽(27~29 cm)으로 가면
//   −9 → −5 → 0 cm로 좁아진다. 체인은 스프로킷에서 엔진 쪽으로 가며 축에서 20~49 cm까지 멀어지므로 반드시 어딘가에서
//   타이어 반지름을 넘는다. 그래서 "가장 넓은 옆면보다 안쪽"으로 넣으면(5.7 cm) 체인이 트레드 어깨(27.5 cm 부근)에서
//   타이어를 뚫고 1~4 cm 나왔다 — 플레이 중 달릴 때 보였다. 끝까지 덮으려면 바이크 중심면(0 cm)까지 넣어야 해서, 넣는
//   방향으로는 풀 수 없다. 실제 광폭 타이어 바이크처럼 체인 라인을 타이어 밖으로 빼고, 반지름마다 잰 타이어 표면과
//   겹치지 않을 만큼만 옮긴다. 원본 모델도 체인 안쪽 끝(−11.6 cm)이 가장 넓은 옆면(−13.0 cm)에 1.4 cm 묻혀 있었다.
// 수정(13일차, 다시): 바깥으로 빼니 뒤(추격 카메라)에서 체인과 스프로킷이 타이어 옆으로 튀어나와 보였다. 그런데 위의 "어깨를
//   뚫고 나옴"은 사실 단면 때문만이 아니었다 — 플레이 중 뒷바퀴가 서스펜션에 앉아 6.1 cm 내려가는데 체인 고리는 본체에 붙어
//   제자리라, 고리 윗부분이 타이어 어깨 위로 떠 있었다. 그 어긋남은 TractionRearWheelFollowerBuilder(체인 쪽 부품이 바퀴를
//   따라 돈다)가 고친다. 그래서 다시 안쪽으로 넣되, 기준을 "뒤에서 봤을 때 타이어 최대 폭 안에 숨는 것"으로 잡는다. 이 큰
//   스프로킷(반지름 약 20 cm, 타이어의 70%)에서 엔진으로 가는 체인은 바퀴 앞쪽 위아래 어깨(반지름 26 cm 이후)에서 타이어 표면
//   밖으로 나올 수밖에 없다. 그 구간은 숨길 수 없어서 로그에 폭과 반지름만 남긴다.
//   추가: 바퀴 림(중심면을 가로지르는 조각)도 왼쪽 끝이 타이어보다 0.7 cm 밖이라 뒤에서 검은 띠로 보였다. 림은 옮기지 않고
//   스프로킷 쪽 절반의 폭만 같은 한계까지 줄인다(Squash).
//   추가: 사용자가 가리킨 "튀어나온 검은 체인"은 사실 타이어 옆면에 붙은 체인 무늬 고리(타이어 메시의 가장 큰 조각)였다.
//   트레드 옆면 띠보다 0.5 cm 바깥이라, 양쪽 모두 띠 안쪽으로 줄여 띠 뒤에 숨긴다(sidewall).
//
// 원본 FBX는 건드리지 않는다. 메시를 복사해 해당 조각의 정점만 축 방향으로 옮긴 뒤 별도 에셋으로 저장하고, 씬의 MeshFilter가
// 그 복사본을 쓰게 한다(프리팹 인스턴스 오버라이드). 앞바퀴에는 걸지 않는다 — 앞바퀴의 브레이크 디스크도 타이어 밖에 있지만
// 포크 옆에 붙어 있는 게 정상이고, 같은 기준으로 고르면 디스크까지 같이 옮겨진다.
//
// 조각 고르는 기준(전부 뒷바퀴 메시의 로컬 공간에서 잰다):
// - 바퀴: 메시를 연결 요소로 나누고, 가장 큰 요소(타이어)의 축 방향 폭을 기준면으로 삼는다. 중심면 한쪽에만 있으면서
//   기준면 밖으로 나간 요소가 대상이다(허브·림처럼 양쪽에 걸친 요소는 빠진다). 같은 쪽 대상은 같은 거리만큼 옮긴다 —
//   요소마다 따로 옮기면 고리와 톱니의 맞물림이 어긋난다.
// - 본체 등 나머지 부품: 모든 정점이 뒷바퀴 축에서 반지름의 2배 안에 있고(바퀴 둘레 조각), 기준면 밖으로 나간 요소가 대상이다.
//   옮기는 거리는 바퀴 스프로킷과 같다 — 고리·체인·볼트가 한 덩어리로 정렬을 유지해야 맞물림이 어긋나지 않는다.
//   본체 몸통처럼 바퀴 둘레를 벗어나 이어진 큰 요소는 건드리지 않는다.
//   수정: 처음에는 "한쪽에만 있고, 축에서 반지름 1.1배 안까지 들어오는 요소"로 골랐다. 그랬더니 축을 두른 큰 고리(중심면
//   양쪽에 조금씩 걸침, 1.1 cm 튀어나옴)와 체인 앞쪽 볼트 4개(축에서 30~34 cm, 0.6~2.1 cm)가 빠져서 살짝 튀어나온 채 남았다.
//   수정(13일차): 다시 "중심면 한쪽에만 있는 요소"로 좁혔다. 바깥으로 빼면 중심면을 가로지르는 고리는 반대쪽 끝이 타이어
//   안을 지나므로 아무리 옮겨도 타이어와 겹친다. 그런 요소는 원래 자리에 두고 로그에만 남긴다.
//
// 옮기는 거리(수정(13일차)): 대상 정점마다, 그 정점의 반지름에서 잰 타이어 표면보다 틈(ClearanceOfRadius)만큼 바깥에 오도록
// 필요한 거리를 구하고 그중 가장 큰 값을 쓴다. 타이어 반지름 밖(엔진 쪽으로 뻗은 체인)이나 안(축 고리) 정점은 타이어와 겹칠
// 수 없으므로 계산에서 뺀다.
// 수정(13일차, 다시): 대상 조각의 가장 바깥 정점이 타이어 최대 폭보다 틈만큼 안쪽에 오는 거리로 안쪽으로 옮긴다(SilhouetteShift).
// 반지름별 단면(BuildTireProfile)은 옮긴 뒤 타이어 표면 밖에 남는 구간을 재는 데만 쓴다(Exposure).
//
// 실행: Tools → Traction → Offset Rear Chain Line → 씬 저장. Use Model Parts As Wheels는 원본 메시로 되돌리므로 끝에서 이
// 보정을 다시 부른다.
// 수정(13일차): 메뉴에서 뺐다. 이제 Build Rear Wheel Follower(TractionRearWheelFollowerBuilder)가 이 보정을 먼저 부르고, 그 결과에서
// 체인·고리를 떼어 뒷바퀴를 따라가게 한다. 따라가기 오브젝트가 있을 때 이 보정만 따로 돌리면 그 조각을 한 번 더 옮기게 된다.
public static class TractionRearChainLine
{
    // 수정(13일차): private → internal. 따라가기 도구가 같은 폴더에 메시를 저장한다.
    internal const string MeshFolder = "Assets/Project/Meshes";
    // 수정(13일차): MarginOfRadius(안쪽으로 넣는 깊이, 반지름의 10%)를 없애고 이 값으로 바꿨다.
    // 빼낸 조각과 타이어 표면 사이에 남길 최소 틈(반지름 대비). 0.02면 약 0.6 cm — 맞닿아 깜빡이는 것(z-fighting)은 막고,
    // 체인이 타이어에서 떠 보이지 않을 만큼만 띄운다.
    // 수정(13일차, 다시): 이제는 넣은 조각의 가장 바깥 끝을 타이어 최대 폭보다 이만큼 안쪽에 두는 틈이다. 뒤에서 볼 때 타이어
    // 윤곽과 겹쳐 깜빡이지 않을 만큼만 둔다.
    private const float ClearanceOfRadius = 0.02f;
    // 추가 생성(13일차, 다시): 바로 뒤에서 이 각도(도)만큼 비스듬히 봐도 스프로킷이 안 보이게 더 넣는 깊이.
    // 이 타이어는 풍선처럼 둥글어 휠 쪽 가장자리(비드)가 좁고 가운데 구멍이 크다. 스프로킷을 최대 폭 바로 안쪽(−12.4 cm)에 두면
    // 정확히 뒤에서만 가려지고, 몇 도만 비스듬히 봐도 구멍으로 톱니가 보였다(사용자 확인). 가려 주는 타이어 뒷부분까지의 거리를
    // 바퀴 반지름으로 잡으면, 각도 θ에서 시선이 옆으로 비켜 가는 폭은 반지름·tanθ다. 추격 카메라가 코너에서 돌아가는 정도로 10°.
    private const float HiddenViewAngle = 10f;
    // 추가 생성(13일차, 다시): 바퀴 반지름의 이 비율까지 닿는 가로지르는 조각은 트레드(타이어)로 본다. 림은 반지름의 77%까지라 빠진다.
    private const float TreadOfRadius = 0.95f;
    // 추가 생성(13일차, 다시): 옆면 체인 무늬 고리에서 지울 바깥 면의 기준(최대 폭 대비). 0.7이면 −13 cm 기준 −9.1 cm보다 바깥.
    private const float RingCutOfFace = 0.7f;
    // 본체 조각을 "뒷바퀴 둘레 조각"으로 볼 범위(반지름 대비). 요소의 모든 정점이 축에서 이 거리 안에 있어야 한다.
    // 수정: 1.1(가장 가까운 점 기준) → 2.0(가장 먼 점 기준). 엔진까지 이어지는 체인이 1.8배, 본체 몸통은 5배라 그 사이로 잡았다.
    private const float NearWheelOfRadius = 2f;
    // 추가 생성(13일차): 타이어 단면을 재는 반지름 표본 수(축에서 바퀴 반지름까지). 256이면 실제 크기로 약 0.1 cm 간격이다.
    private const int ProfileSamples = 256;
    // 추가 생성(13일차): 보정 복사본 이름 꼬리표. 예전 꼬리표(_SprocketInset)가 남은 MeshFilter는 원본으로 되돌린다.
    private const string CopySuffix = "_ChainLine";
    private const string OldCopySuffix = "_SprocketInset";

    // 추가 생성(13일차): 메시 하나(바퀴 또는 본체 부품)를 재고 옮기는 데 필요한 것을 묶어 둔다.
    // 거리 계산(모든 부품을 다 본 뒤)과 실제 이동을 나눠야 해서, 부품마다 잰 값을 들고 있어야 한다.
    private class Part
    {
        public MeshFilter filter;
        public Mesh source;
        public Vector3[] vertices;
        public List<List<int>> components;
        // 이 부품의 로컬 정점을 뒷바퀴 메시의 로컬 공간으로 옮기는 행렬(바퀴 자신이면 단위 행렬).
        public Matrix4x4 toWheel;
        public float[] axialMin;
        public float[] axialMax;
        public float[] radialMax;
        // [0] = +축 쪽, [1] = −축 쪽에서 옮길 요소 번호.
        public readonly List<int>[] targets = { new List<int>(), new List<int>() };
        // 추가 생성(13일차, 다시): [0] = +축 쪽, [1] = −축 쪽에서 그쪽 절반 폭을 줄일 요소 번호(중심면을 가로지르는 림).
        public readonly List<int>[] squash = { new List<int>(), new List<int>() };
        // 추가 생성(13일차, 다시): [0] = +축 쪽, [1] = −축 쪽에서 체인 라인과 따로 넣을 요소 번호(바퀴를 두른 고리와 그 볼트).
        public readonly List<int>[] hoops = { new List<int>(), new List<int>() };
    }

    // 수정(13일차): 메뉴 항목(ApplyToSelection)을 지웠다 — 파일 머리 주석의 이유. 바이크를 찾는 부분은 따라가기 도구의 메뉴로 옮겼다.

    // 뒷바퀴 스프로킷과 그 옆 본체 조각을 타이어 밖으로 뺀 복사본으로 바꾼다. 바꿨거나 바꿀 것이 없으면 true.
    internal static bool Apply(TractionBikeController bike)
    {
        WheelCollider wheel = bike.RearWheel;
        MeshFilter wheelFilter = FindVisualFilter(bike, wheel);
        if (wheel == null || wheelFilter == null)
        {
            Debug.LogError("[Traction] 뒷바퀴 휠 콜라이더나 그것을 따라가는 모델 부품(TractionWheelVisual)을 찾지 못했다 — " +
                           "Use Model Parts As Wheels를 먼저 실행할 것.");
            return false;
        }

        Mesh wheelSource = OriginalMesh(wheelFilter);
        if (!IsUsable(wheelSource)) return false;

        // 메시 로컬 공간의 바퀴 축. 휠 콜라이더의 오른쪽(차축 방향)을 부품 로컬로 옮긴다.
        // InverseTransformDirection은 스케일을 무시하고 회전만 되돌려서 방향 벡터에 맞다.
        Vector3 axle = wheelFilter.transform.InverseTransformDirection(wheel.transform.right).normalized;
        Vector3 center = wheelSource.bounds.center;

        Part wheelPart = MakePart(wheelFilter, wheelSource, Matrix4x4.identity, center, axle, out float radius);

        // 가장 큰 요소가 타이어다(이 모델은 정점 1944개, 나머지는 400개 이하).
        int tire = 0;
        for (int c = 1; c < wheelPart.components.Count; c++)
        {
            if (wheelPart.components[c].Count > wheelPart.components[tire].Count) tire = c;
        }

        // 안전 검사: 타이어로 잡은 요소가 중심면 양쪽에 걸쳐 있어야 한다. 위치 묶기가 실패해 타이어가 반쪽씩 갈라져 잡히면
        // 한쪽 반이 "한쪽에만 있는 조각"으로 분류돼 같이 옮겨진다 — 그 경우 아무것도 바꾸지 않고 멈춘다.
        if (wheelPart.axialMin[tire] >= 0f || wheelPart.axialMax[tire] <= 0f)
        {
            Debug.LogError($"[Traction] '{wheelSource.name}'에서 타이어를 하나의 조각으로 찾지 못했다(가장 큰 조각이 한쪽에만 있다). 바꾸지 않았다.");
            return false;
        }

        // 추가 생성(13일차, 다시): 타이어 조각 묶음. 이 모델의 타이어는 옆면(정점 1944, 반지름 18.6~24.3 cm)과 트레드(360,
        // 21.5~29.1 cm)가 서로 떨어진 두 조각이다. 가장 큰 조각(옆면)만 타이어로 보면 트레드가 "중심면을 가로지르는 림"으로 잡혀
        // 폭이 줄어든다(깊이 넣었을 때 왼쪽 절반이 약 45% 줄었다). 바퀴 반지름의 TreadOfRadius까지 닿고 중심면을 가로지르는 조각도
        // 타이어로 묶어, 옮기지도 줄이지도 않고 옆면·단면을 잴 때도 같이 쓴다.
        HashSet<int> tireParts = new HashSet<int> { tire };
        List<int> tireVertices = new List<int>(wheelPart.components[tire]);
        for (int c = 0; c < wheelPart.components.Count; c++)
        {
            if (c == tire) continue;
            bool crosses = wheelPart.axialMin[c] < 0f && wheelPart.axialMax[c] > 0f;
            if (!crosses || wheelPart.radialMax[c] < radius * TreadOfRadius) continue;
            tireParts.Add(c);
            tireVertices.AddRange(wheelPart.components[c]);
        }

        float clearance = radius * ClearanceOfRadius;
        // 추가 생성(13일차, 다시): 최대 폭에서 안쪽으로 둘 깊이 = 틈 + 비스듬히 볼 때 비켜 가는 폭(HiddenViewAngle 주석).
        float depth = clearance + radius * Mathf.Tan(HiddenViewAngle * Mathf.Deg2Rad);
        // 수정(13일차, 다시): 옆면 위치를 타이어 조각 묶음 전체에서 잰다(옆면과 트레드 중 더 바깥).
        float[] faces = { float.MinValue, float.MaxValue };   // [0] = +축 쪽 옆면, [1] = −축 쪽 옆면
        foreach (int c in tireParts)
        {
            faces[0] = Mathf.Max(faces[0], wheelPart.axialMax[c]);
            faces[1] = Mathf.Min(faces[1], wheelPart.axialMin[c]);
        }
        // 추가 생성(13일차, 다시): 타이어 옆면의 체인 무늬 고리. 가장 큰 조각(정점 1944)은 휠 쪽 가장자리와 양쪽 옆면에 붙은 체인
        // 무늬 고리(반지름 20.5~24.5 cm, −13.0~−11.5 cm에 정점이 몰린 링크 모양)이고, 트레드 조각(360)에는 반지름 21.5~25.5 cm에
        // −12.5 cm의 평평한 옆면 띠가 있다. 고리가 그 띠보다 0.5 cm 바깥이라 뒤에서 보면 타이어 옆에 검은 체인이 튀어나와 보였다
        // (사용자 확인 — 스프로킷을 8.5 cm 넣어도 그대로였던 이유). 가장 큰 조각이 트레드까지 닿지 않으면 이 고리로 보고, 양쪽
        // 절반을 트레드 옆면 띠보다 틈만큼 안쪽으로 줄인다. 띠가 불투명한 면이라 그 뒤로 숨는다.
        int sidewall = -1;
        float[] treadFaces = { float.MinValue, float.MaxValue };
        if (tireParts.Count > 1 && wheelPart.radialMax[tire] < radius * TreadOfRadius)
        {
            sidewall = tire;
            foreach (int c in tireParts)
            {
                if (c == tire) continue;
                treadFaces[0] = Mathf.Max(treadFaces[0], wheelPart.axialMax[c]);
                treadFaces[1] = Mathf.Min(treadFaces[1], wheelPart.axialMin[c]);
            }
        }

        // 추가 생성(13일차): 반지름별 타이어 표면. 가장 넓은 옆면(faces) 하나로는 둥근 단면을 알 수 없다.
        // 수정(13일차, 다시): 옆면 조각만이 아니라 트레드까지 묶은 정점으로 잰다 — 옆면 조각은 반지름 24.3 cm까지라 어깨가 비었다.
        BuildTireProfile(wheelPart.vertices, wheelSource.triangles, tireVertices, center, axle, radius,
                         out float[] profilePos, out float[] profileNeg);

        // 바퀴 둘레의 다른 부품(본체 등). 편집 모드에서는 바퀴 부품이 모델에 들어 있던 자리 그대로라 본체와의 상대 위치가 원래 모델과 같다.
        HashSet<MeshFilter> wheelParts = new HashSet<MeshFilter>();
        foreach (TractionWheelVisual visual in bike.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            MeshFilter f = visual.GetComponent<MeshFilter>();
            if (f != null) wheelParts.Add(f);
        }
        List<Part> bodyParts = new List<Part>();
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>(true))
        {
            if (wheelParts.Contains(filter)) continue;
            Mesh source = OriginalMesh(filter);
            if (source == null || !source.isReadable) continue;
            Matrix4x4 toWheel = wheelFilter.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            bodyParts.Add(MakePart(filter, source, toWheel, center, axle, out _));
        }

        // 추가 생성: 옮기지 않은 조각 목록(설명). 로그로 결과를 바로 확인하려는 것이다.
        List<string> notes = new List<string>();
        float[] shifts = new float[2];
        // 추가 생성(13일차, 다시): 바퀴를 두른 고리와 볼트를 따로 넣을 거리(2b).
        float[] hoopShifts = new float[2];

        for (int s = 0; s < 2; s++)
        {
            int side = s == 0 ? 1 : -1;

            // 1) 바퀴 메시: 중심면 한쪽에만 있으면서 그쪽 옆면 밖으로 나간 요소(스프로킷 고리·톱니·볼트).
            for (int c = 0; c < wheelPart.components.Count; c++)
            {
                // 수정(13일차, 다시): 가장 큰 조각만이 아니라 타이어 조각 묶음 전체를 뺀다.
                if (tireParts.Contains(c)) continue;
                if (IsOutside(wheelPart.axialMin[c], wheelPart.axialMax[c], faces[s], side)) wheelPart.targets[s].Add(c);
            }
            // 이쪽에 스프로킷이 없으면 체인 라인도 없다(반대쪽은 브레이크 쪽이라 건드리지 않는다).
            if (wheelPart.targets[s].Count == 0) continue;

            // 추가 생성(13일차, 다시): 중심면을 가로지르는 바퀴 조각 중 이쪽 끝이 "타이어 최대 폭 − 틈"을 넘는 것(림).
            // 이 모델의 림(정점 400, −13.7 ~ +12.5 cm)은 스프로킷을 넣은 뒤에도 왼쪽 끝이 타이어 밖에 0.7 cm 남아,
            // 뒤에서 보면 타이어 옆에 검은 띠로 보였다. 통째로 옮기면 반대쪽 끝이 반대쪽 옆면 밖으로 나가므로 이쪽 절반만 줄인다.
            // 수정(13일차, 다시): 한계를 틈(clearance)에서 깊이(depth)로 — 비스듬히 봐도 가려지게.
            float limit = faces[s] - side * depth;
            for (int c = 0; c < wheelPart.components.Count; c++)
            {
                // 수정(13일차, 다시): 타이어 조각 묶음(옆면·트레드)은 줄이지 않는다.
                if (tireParts.Contains(c) || wheelPart.targets[s].Contains(c)) continue;
                bool crosses = wheelPart.axialMin[c] < 0f && wheelPart.axialMax[c] > 0f;
                if (!crosses) continue;
                if ((Outer(wheelPart.axialMin[c], wheelPart.axialMax[c], side) - limit) * side > 0f) wheelPart.squash[s].Add(c);
            }

            // 2) 본체 등: 바퀴 둘레(반지름 2배 안)에서 같은 쪽 옆면 밖으로 나간 요소.
            foreach (Part part in bodyParts)
            {
                for (int c = 0; c < part.components.Count; c++)
                {
                    float outer = Outer(part.axialMin[c], part.axialMax[c], side);
                    if (outer * side <= faces[s] * side) continue;
                    if (part.radialMax[c] > radius * NearWheelOfRadius) continue;

                    // 수정(13일차): 중심면을 가로지르는 요소는 바깥으로 빼도 반대쪽 끝이 타이어 안을 지난다. 그대로 두고 남긴다.
                    // 수정(13일차, 다시): 가로지르는 요소는 아래 2b)에서 따로 본다(여기서는 건너뛰기만 한다).
                    bool oneSide = side > 0 ? part.axialMin[c] > 0f : part.axialMax[c] < 0f;
                    if (!oneSide) continue;
                    part.targets[s].Add(c);
                }
            }

            // 2b) 추가 생성(13일차, 다시): 바퀴를 두른 고리(중심면을 가로지르는 본체 조각)와 거기 박힌 볼트.
            // 고리(정점 316)는 축 뒤 24.5 cm, −13.2 cm에 서 있어서 뒤에서 보면 타이어 왼쪽 옆에 톱니 띠로 보였다. 체인 라인과 같은
            // 8.5 cm를 옮기면 오른쪽 끝(+7.3 cm)이 반대쪽 옆면 밖으로 나가므로, 고리 자기만큼만(트레드 옆면 띠 − 틈까지) 따로 넣는다.
            // 반대쪽 끝이 반대쪽 옆면 안에 남는 고리만 옮기고, 고리에 박힌 볼트(같은 쪽에만 있고 고리 반지름 안, 한계 밖)는 같은 거리만큼 옮긴다.
            float hoopLimit = (sidewall >= 0 ? treadFaces[s] : faces[s]) - side * clearance;
            float hoopNeed = 0f;
            float hoopReach = 0f;
            List<(Part part, int c)> bolts = new List<(Part part, int c)>();
            foreach (Part part in bodyParts)
            {
                for (int c = 0; c < part.components.Count; c++)
                {
                    if (part.targets[s].Contains(c) || part.radialMax[c] > radius * NearWheelOfRadius) continue;
                    float gap = (Outer(part.axialMin[c], part.axialMax[c], side) - hoopLimit) * side;
                    if (gap <= 0f) continue;
                    bool crosses = part.axialMin[c] < 0f && part.axialMax[c] > 0f;
                    if (!crosses)
                    {
                        bolts.Add((part, c));
                        continue;
                    }
                    float innerAfter = (side > 0 ? part.axialMin[c] : part.axialMax[c]) - side * gap;
                    bool fits = side > 0 ? innerAfter > faces[1] + clearance : innerAfter < faces[0] - clearance;
                    if (!fits)
                    {
                        notes.Add($"'{part.source.name}' 정점 {part.components[c].Count}개(중심면을 가로지르고 넣으면 반대쪽으로 넘어서 그대로)");
                        continue;
                    }
                    part.hoops[s].Add(c);
                    hoopNeed = Mathf.Max(hoopNeed, gap);
                    hoopReach = Mathf.Max(hoopReach, part.radialMax[c]);
                }
            }
            if (hoopNeed > 0f)
            {
                foreach ((Part part, int c) in bolts)
                {
                    if (part.radialMax[c] <= hoopReach) part.hoops[s].Add(c);
                }
            }
            hoopShifts[s] = hoopNeed;

            // 3) 옮길 거리: 대상 정점마다 그 반지름의 타이어 표면보다 틈만큼 바깥에 오도록 필요한 거리 중 최댓값.
            // 수정(13일차, 다시): 가장 바깥 정점이 타이어 최대 폭보다 틈만큼 안쪽에 오는 거리(안쪽 방향)로 바꿨다.
            // 수정(13일차, 다시): 틈(clearance) 대신 깊이(depth)만큼 안쪽에 오게 한다.
            float need = 0f;
            need = Mathf.Max(need, SilhouetteShift(wheelPart, s, side, faces[s], center, axle, depth));
            foreach (Part part in bodyParts)
            {
                need = Mathf.Max(need, SilhouetteShift(part, s, side, faces[s], center, axle, depth));
            }
            shifts[s] = need;
        }

        // 3b) 추가 생성(13일차, 다시): 바퀴 메시에서 한쪽에만 있고 트레드 옆면 띠(− 틈) 밖으로 나온 나머지 조각(양쪽 다).
        // 유니티의 조각 나누기는 위치가 정확히 같아야 묶으므로, 옆면 체인 무늬 고리의 링크 일부가 큰 조각에 붙지 않고 따로 떨어진
        // 작은 조각으로 남는다. 이것들은 "한쪽에만 있고 가장 넓은 옆면(−13.0 cm)을 넘지 않아" 위의 어느 규칙에도 안 걸려서, 고리를
        // 줄인 뒤에도 뒤에서 보면 타이어 옆에 톱니 띠로 남았다(Hierarchy에서 바퀴만 숨기면 사라지는 것으로 확인). 띠 안쪽으로 같은 거리만큼 넣는다.
        float[] linkShifts = new float[2];
        if (sidewall >= 0)
        {
            for (int s = 0; s < 2; s++)
            {
                int side = s == 0 ? 1 : -1;
                float linkLimit = treadFaces[s] - side * clearance;
                for (int c = 0; c < wheelPart.components.Count; c++)
                {
                    if (tireParts.Contains(c) || wheelPart.targets[s].Contains(c) || wheelPart.squash[s].Contains(c)) continue;
                    bool oneSide = side > 0 ? wheelPart.axialMin[c] > 0f : wheelPart.axialMax[c] < 0f;
                    if (!oneSide) continue;
                    float gap = (Outer(wheelPart.axialMin[c], wheelPart.axialMax[c], side) - linkLimit) * side;
                    if (gap <= 0f) continue;
                    wheelPart.hoops[s].Add(c);
                    linkShifts[s] = Mathf.Max(linkShifts[s], gap);
                }
            }
        }

        // 4) 옮기기. 거리가 0이면(이미 타이어 폭 안이면) 그 쪽은 건드리지 않는다.
        List<string> report = new List<string>();
        // 추가 생성(13일차, 다시): 옮긴 뒤 타이어 표면 밖에 남은 정점의 최대 폭과 반지름 범위(바퀴 메시 단위).
        ExposureStats exposure = new ExposureStats { radiusMin = float.MaxValue };
        // 추가 생성(13일차, 다시): 폭을 줄인 조각 목록(설명).
        List<string> squashNotes = new List<string>();
        // 추가 생성(13일차, 다시): 바퀴 메시에서 지울 정점(옆면 체인 무늬 고리의 바깥 면). 이 정점을 쓰는 삼각형을 복사본에서 뺀다.
        bool[] removed = new bool[wheelPart.vertices.Length];
        List<Part> allParts = new List<Part> { wheelPart };
        allParts.AddRange(bodyParts);
        foreach (Part part in allParts)
        {
            Vector3[] moved = (Vector3[])part.vertices.Clone();
            int count = 0;
            for (int s = 0; s < 2; s++)
            {
                int side = s == 0 ? 1 : -1;
                // 추가 생성(13일차, 다시): 림처럼 가로지르는 조각은 이쪽 절반 폭만 줄인다(옮기기와 따로 — 거리가 0이어도 할 수 있다).
                if (part.squash[s].Count > 0)
                {
                    count += Squash(moved, part, part.squash[s], side, faces[s] - side * depth, center, axle, squashNotes,
                                    "중심면을 가로지르는 림");
                }
                // 추가 생성(13일차, 다시): 타이어 옆면의 체인 무늬 고리를 트레드 옆면 띠 안쪽으로(양쪽 다, 스프로킷과 상관없이).
                if (part == wheelPart && sidewall >= 0)
                {
                    float ringLimit = treadFaces[s] - side * clearance;
                    // 수정(13일차, 다시): 스프로킷 쪽에서는 림·스프로킷과 같은 깊이(depth)까지 넣는다. 트레드는 반지름 22.9 cm 바깥에만
                    // 있어서 그 안쪽(19.8~22.9 cm)의 고리를 가려 주지 못한다. 림·스프로킷은 이미 7 cm 넘게 들어가 있으니 고리만 바퀴
                    // 구멍 가장자리에 테처럼 남아 튀어나와 보였다(사용자 확인 — 바퀴만 빼서 보면 정확히 이 부분). 반대쪽은 그대로 둔다.
                    if (wheelPart.targets[s].Count > 0) ringLimit = faces[s] - side * depth;
                    float ringOuter = Outer(part.axialMin[sidewall], part.axialMax[sidewall], side);
                    // 추가 생성(13일차, 다시): 스프로킷 쪽에서는 줄이지 않고 체인 링크가 몰린 바깥 면을 지운다. 깊이까지 줄여도 사용자
                    // 화면에서는 계속 튀어나와 보였다(사용자 판단: "넣는 게 안 되는 것 같으니 지워 버려"). 휠 쪽 가장자리(비드) 쪽
                    // 안쪽 부분은 남겨 구멍이 뚫리지 않게 한다.
                    if (wheelPart.targets[s].Count > 0)
                    {
                        int cut = MarkRingCut(part, sidewall, side, faces[s], center, axle, ref removed);
                        squashNotes.Add($"'{part.source.name}' 옆면 체인 무늬 고리의 바깥 면 정점 {cut}개 지움({(side > 0 ? "+" : "−")}축 쪽)");
                        if (cut > 0) count++;
                    }
                    else if ((ringOuter - ringLimit) * side > 0f)
                    {
                        count += Squash(moved, part, new List<int> { sidewall }, side, ringLimit, center, axle, squashNotes,
                                        "타이어 옆면 체인 무늬 고리");
                    }
                }

                // 추가 생성(13일차, 다시): 바퀴를 두른 고리와 볼트를 자기 거리만큼 안쪽으로(2b).
                // 바퀴 메시에서는 같은 목록에 옆면 체인 무늬 고리에서 떨어진 링크 조각이 들어 있다(3b) — 거리도 그쪽 값을 쓴다.
                float ownShift = part == wheelPart ? linkShifts[s] : hoopShifts[s];
                if (ownShift > 0f && part.hoops[s].Count > 0)
                {
                    Vector3 hoopDelta = part.toWheel.inverse.MultiplyVector(-side * ownShift * axle);
                    count += Shift(moved, part.components, part.hoops[s], hoopDelta);
                    float hoopCm = wheelFilter.transform.TransformVector(axle * ownShift).magnitude * 100f;
                    string what = part == wheelPart ? "옆면 체인 무늬 고리에서 떨어진 조각" : "바퀴를 두른 고리와 볼트";
                    squashNotes.Add($"'{part.source.name}' 조각 {part.hoops[s].Count}개({what}, {(side > 0 ? "+" : "−")}축 쪽 {hoopCm:0.0} cm 안쪽으로)");
                }

                if (shifts[s] <= 0f || part.targets[s].Count == 0) continue;
                // 바퀴 공간에서 정한 이동(바깥 = +side 방향)을 이 부품의 로컬 공간 벡터로 바꾼다(부품마다 회전·스케일이 다를 수 있다).
                // 수정(13일차, 다시): 안쪽(−side 방향)으로 옮긴다.
                Vector3 delta = part.toWheel.inverse.MultiplyVector(-side * shifts[s] * axle);
                count += Shift(moved, part.components, part.targets[s], delta);
                // 추가 생성(13일차, 다시): 옮긴 뒤 타이어 표면 밖에 남는 정점(어깨에서 엔진으로 나가는 체인)을 잰다.
                Exposure(part, moved, s, side, side > 0 ? profilePos : profileNeg, center, axle, radius, ref exposure);
            }

            if (count > 0)
            {
                // 수정(13일차, 다시): 지울 정점(removed)이 있으면 그 정점을 쓰는 삼각형도 뺀 복사본을 만든다.
                AssignCopy(part.filter, part.source, moved, part == wheelPart ? removed : null);
                report.Add($"'{part.source.name}' 조각 {count}개");
            }
            else
            {
                // 추가 생성(13일차): 예전 보정(안쪽으로 넣은 복사본)이 끼워져 있으면 원본으로 되돌린다.
                RestoreOriginal(part.filter);
            }
        }

        // 이동 거리를 m로 보여 준다. 메시 단위에 부품 스케일이 곱해진 값이라 TransformVector로 바꾼다.
        float shiftMetres = wheelFilter.transform.TransformVector(axle * Mathf.Max(shifts[0], shifts[1])).magnitude;
        string noteText = notes.Count > 0 ? "\n옮기지 않은 조각:\n  " + string.Join("\n  ", notes) : "";
        // 추가 생성(13일차, 다시): 폭을 줄인 조각(림)도 같이 보여 준다.
        if (squashNotes.Count > 0) noteText = "\n폭을 줄인 조각:\n  " + string.Join("\n  ", squashNotes) + noteText;
        // 추가 생성(13일차, 다시): 숨길 수 없는 구간(타이어 표면 밖에 남은 정점)을 cm로 보여 준다.
        float toCm = wheelFilter.transform.TransformVector(axle).magnitude * 100f;
        string exposureText = exposure.count > 0
            ? $"\n타이어 표면 밖에 남은 정점 {exposure.count}개: 반지름 {exposure.radiusMin * toCm:0.0}~{exposure.radiusMax * toCm:0.0} cm, 최대 {exposure.width * toCm:0.0} cm"
            : "\n타이어 표면 밖에 남은 정점 없음";
        if (report.Count == 0)
        {
            // 수정(13일차, 다시): 문구를 "타이어 폭 안"으로 바꿨다.
            Debug.Log($"[Traction] 체인 라인이 이미 타이어 폭 안에 있다. 바꾸지 않았다.{noteText}");
            return true;
        }
        // 수정(13일차, 다시): 바깥 이동 → 안쪽 이동. 숨기는 각도도 같이 보여 준다.
        Debug.Log($"[Traction] 체인 라인 안쪽 이동 {shiftMetres * 100f:0.0} cm(뒤에서 ±{HiddenViewAngle:0}°까지 가림) — " +
                  $"{string.Join(", ", report)}. 씬을 저장할 것.{exposureText}{noteText}");
        return true;
    }

    // 추가 생성(13일차, 다시): 옮긴 뒤 타이어 표면 밖에 남은 정점 통계.
    private struct ExposureStats
    {
        public int count;
        public float width;
        public float radiusMin;
        public float radiusMax;
    }

    // 추가 생성(13일차, 다시): 한 부품의 s쪽 대상 조각을 가장 바깥 정점이 타이어 최대 폭(face)보다 clearance만큼 안쪽에 오게 하려면
    // 안쪽으로 몇(바퀴 메시 단위) 옮겨야 하나. 뒤에서 봤을 때 타이어 윤곽 안에 숨기려는 것이다.
    private static float SilhouetteShift(Part part, int s, int side, float face, Vector3 center, Vector3 axle, float clearance)
    {
        float need = 0f;
        foreach (int c in part.targets[s])
        {
            foreach (int v in part.components[c])
            {
                float along = Vector3.Dot(part.toWheel.MultiplyPoint3x4(part.vertices[v]) - center, axle);
                need = Mathf.Max(need, (along - face) * side + clearance);
            }
        }
        return need;
    }

    // 추가 생성(13일차, 다시): 중심면을 가로지르는 조각(림)의 side쪽 절반만 축 방향으로 줄여, 바깥 끝이 limit에 오게 한다.
    // 통째로 옮기면 반대쪽 끝이 반대쪽 옆면 밖으로 나가고, 넘친 정점만 잘라 맞추면 테두리 모양이 납작하게 찌그러진다.
    // 조각의 축 방향 가운데를 기준으로 이쪽 절반을 같은 비율로 당기면, 가운데(허브 쪽)와 반대쪽은 그대로 두고 테두리만 들어간다.
    // 수정(13일차, 다시): 줄일 조각 목록과 설명(why)을 받는다 — 림과 타이어 옆면 체인 무늬 고리가 한계가 달라 따로 부른다.
    private static int Squash(Vector3[] moved, Part part, List<int> comps, int side, float limit, Vector3 center, Vector3 axle,
                              List<string> notes, string why)
    {
        foreach (int c in comps)
        {
            float mid = (part.axialMin[c] + part.axialMax[c]) * 0.5f;
            float outer = Outer(part.axialMin[c], part.axialMax[c], side);
            float k = (limit - mid) / (outer - mid);
            foreach (int v in part.components[c])
            {
                float along = Vector3.Dot(part.toWheel.MultiplyPoint3x4(moved[v]) - center, axle);
                if ((along - mid) * side <= 0f) continue;
                float target = mid + (along - mid) * k;
                moved[v] += part.toWheel.inverse.MultiplyVector((target - along) * axle);
            }
            notes.Add($"'{part.source.name}' 정점 {part.components[c].Count}개({why}, {(side > 0 ? "+" : "−")}축 쪽 절반 폭을 {(1f - k) * 100f:0}% 줄임)");
        }
        return comps.Count;
    }

    // 추가 생성(13일차, 다시): 옆면 체인 무늬 고리에서 side쪽 바깥 면(체인 링크가 몰린 곳)의 정점을 지울 표시를 한다.
    // 원래 위치 기준으로 축 방향 거리가 최대 폭(face)의 RingCutOfFace를 넘는 정점이다. 이 모델에서 링크는 −13.0~−11.5 cm에
    // 몰려 있고, 휠 쪽 가장자리로 굽어 들어가는 옆면은 −7.5 cm 안쪽이라 남는다. 지운 정점 수를 돌려준다.
    private static int MarkRingCut(Part part, int c, int side, float face, Vector3 center, Vector3 axle, ref bool[] removed)
    {
        int cut = 0;
        float threshold = Mathf.Abs(face) * RingCutOfFace;
        foreach (int v in part.components[c])
        {
            float along = Vector3.Dot(part.vertices[v] - center, axle);
            if (along * side <= threshold) continue;
            removed[v] = true;
            cut++;
        }
        return cut;
    }

    // 추가 생성(13일차, 다시): 옮긴 정점(moved) 중 그 반지름의 타이어 표면보다 바깥에 있는 것을 센다. 타이어 반지름 밖이나
    // 안(축 근처)은 타이어 표면이 없으므로 세지 않는다.
    private static void Exposure(Part part, Vector3[] moved, int s, int side, float[] profile, Vector3 center, Vector3 axle,
                                 float radius, ref ExposureStats stats)
    {
        foreach (int c in part.targets[s])
        {
            foreach (int v in part.components[c])
            {
                Vector3 offset = part.toWheel.MultiplyPoint3x4(moved[v]) - center;
                float along = Vector3.Dot(offset, axle);
                float across = Mathf.Sqrt(Mathf.Max(0f, offset.sqrMagnitude - along * along));
                if (!ProfileAt(profile, across, radius, side, out float surface)) continue;
                float outside = (along - surface) * side;
                if (outside <= 0f) continue;
                stats.count++;
                stats.width = Mathf.Max(stats.width, outside);
                stats.radiusMin = Mathf.Min(stats.radiusMin, across);
                stats.radiusMax = Mathf.Max(stats.radiusMax, across);
            }
        }
    }

    // 추가 생성(13일차): 메시를 연결 요소로 나누고 요소별 축 방향 범위·축에서의 최대 거리를 잰다.
    private static Part MakePart(MeshFilter filter, Mesh source, Matrix4x4 toWheel, Vector3 center, Vector3 axle, out float radius)
    {
        Part part = new Part
        {
            filter = filter,
            source = source,
            vertices = source.vertices,
            toWheel = toWheel
        };
        part.components = FindComponents(part.vertices, source.triangles);
        Measure(part.vertices, part.components, toWheel, center, axle,
                out part.axialMin, out part.axialMax, out part.radialMax, out radius);
        return part;
    }

    // 수정(13일차, 다시): 바깥으로 뺄 거리를 구하던 RequiredShift(반지름별 표면보다 틈만큼 바깥)를 지웠다.
    // 안쪽으로 넣는 거리는 SilhouetteShift가, 표면 밖에 남는 구간은 Exposure가 잰다.

    // 추가 생성(13일차): 반지름별 타이어 표면의 축 방향 위치를 표본으로 만든다. pos[k]는 +축 쪽 가장 바깥, neg[k]는 −축 쪽
    // 가장 바깥이다(반지름 = radius·k/(표본 수−1)). 타이어가 없는 반지름은 NaN.
    // 정점만 보면 고리(링)와 고리 사이 반지름에서 표면을 모르므로, 삼각형 변을 따라 보간해서 그 사이도 채운다.
    private static void BuildTireProfile(Vector3[] vertices, int[] triangles, List<int> tireComponent, Vector3 center, Vector3 axle,
                                         float radius, out float[] pos, out float[] neg)
    {
        pos = new float[ProfileSamples];
        neg = new float[ProfileSamples];
        for (int k = 0; k < ProfileSamples; k++)
        {
            pos[k] = float.NaN;
            neg[k] = float.NaN;
        }

        bool[] inTire = new bool[vertices.Length];
        foreach (int v in tireComponent) inTire[v] = true;

        float step = radius / (ProfileSamples - 1);
        float[] along = new float[vertices.Length];
        float[] across = new float[vertices.Length];
        foreach (int v in tireComponent)
        {
            Vector3 offset = vertices[v] - center;
            along[v] = Vector3.Dot(offset, axle);
            across[v] = Mathf.Sqrt(Mathf.Max(0f, offset.sqrMagnitude - along[v] * along[v]));
            Record(pos, neg, Mathf.RoundToInt(across[v] / step), along[v]);
        }

        for (int t = 0; t < triangles.Length; t += 3)
        {
            if (!inTire[triangles[t]]) continue;
            for (int e = 0; e < 3; e++)
            {
                int a = triangles[t + e];
                int b = triangles[t + (e + 1) % 3];
                float ra = across[a], rb = across[b];
                if (Mathf.Approximately(ra, rb)) continue;
                int kLo = Mathf.CeilToInt(Mathf.Min(ra, rb) / step);
                int kHi = Mathf.FloorToInt(Mathf.Max(ra, rb) / step);
                for (int k = kLo; k <= kHi; k++)
                {
                    float u = (k * step - ra) / (rb - ra);
                    Record(pos, neg, k, Mathf.Lerp(along[a], along[b], u));
                }
            }
        }
    }

    // 추가 생성(13일차): 표본 k에 표면 위치 하나를 반영한다(양쪽 모두 가장 바깥 값만 남긴다).
    private static void Record(float[] pos, float[] neg, int k, float along)
    {
        if (k < 0 || k >= pos.Length) return;
        pos[k] = float.IsNaN(pos[k]) ? along : Mathf.Max(pos[k], along);
        neg[k] = float.IsNaN(neg[k]) ? along : Mathf.Min(neg[k], along);
    }

    // 추가 생성(13일차): 반지름 r에서 side쪽 타이어 표면 위치. 이웃한 두 표본 중 더 바깥 값을 써서 표본 사이에서 표면을
    // 안쪽으로 잘못 잡지 않게 한다. 두 표본 모두 타이어가 없으면 false.
    private static bool ProfileAt(float[] profile, float r, float radius, int side, out float surface)
    {
        surface = 0f;
        float x = r / radius * (profile.Length - 1);
        int k0 = Mathf.FloorToInt(x);
        if (k0 < 0 || k0 >= profile.Length) return false;
        int k1 = Mathf.Min(k0 + 1, profile.Length - 1);
        bool has0 = !float.IsNaN(profile[k0]);
        bool has1 = !float.IsNaN(profile[k1]);
        if (!has0 && !has1) return false;
        if (has0 && has1) surface = side > 0 ? Mathf.Max(profile[k0], profile[k1]) : Mathf.Min(profile[k0], profile[k1]);
        else surface = has0 ? profile[k0] : profile[k1];
        return true;
    }

    // 중심면 한쪽에만 있으면서 그쪽 옆면(face) 밖으로 나간 요소인가.
    private static bool IsOutside(float min, float max, float face, int side)
    {
        bool oneSide = side > 0 ? min > 0f : max < 0f;
        return oneSide && Outer(min, max, side) * side > face * side;
    }

    private static float Outer(float min, float max, int side) => side > 0 ? max : min;

    // 요소별 축 방향 범위와 축에서의 최대 거리, 전체에서 축까지 가장 먼 거리(바퀴라면 반지름)를 잰다.
    // toWheel은 정점을 바퀴 로컬 공간으로 옮기는 행렬이다(바퀴 자신이면 단위 행렬).
    // 수정: 요소별 "축에서 가장 가까운 거리" 대신 "가장 먼 거리"를 낸다. 바퀴 둘레 조각인지를 가장 먼 점으로 판단하도록 바꿨다.
    private static void Measure(Vector3[] vertices, List<List<int>> components, Matrix4x4 toWheel, Vector3 center, Vector3 axle,
                                out float[] axialMin, out float[] axialMax, out float[] radialMax, out float radius)
    {
        int count = components.Count;
        axialMin = new float[count];
        axialMax = new float[count];
        radialMax = new float[count];
        radius = 0f;
        for (int c = 0; c < count; c++)
        {
            axialMin[c] = float.MaxValue;
            axialMax[c] = float.MinValue;
            radialMax[c] = 0f;
            foreach (int v in components[c])
            {
                Vector3 offset = toWheel.MultiplyPoint3x4(vertices[v]) - center;
                float along = Vector3.Dot(offset, axle);
                float across = Mathf.Sqrt(Mathf.Max(0f, offset.sqrMagnitude - along * along));
                axialMin[c] = Mathf.Min(axialMin[c], along);
                axialMax[c] = Mathf.Max(axialMax[c], along);
                radialMax[c] = Mathf.Max(radialMax[c], across);
                radius = Mathf.Max(radius, across);
            }
        }
    }

    // 고른 요소의 정점을 delta만큼 옮기고 옮긴 요소 수를 돌려준다.
    private static int Shift(Vector3[] vertices, List<List<int>> components, List<int> targets, Vector3 delta)
    {
        foreach (int c in targets)
        {
            foreach (int v in components[c]) vertices[v] += delta;
        }
        return targets.Count;
    }

    // 이미 보정된 복사본이 끼워져 있으면 원본에서 다시 시작한다. 복사본을 또 옮기면 두 번 옮겨진다.
    // 수정(13일차): private → internal(따라가기 도구가 원본 이름을 얻는 데 쓴다).
    internal static Mesh OriginalMesh(MeshFilter filter)
    {
        MeshFilter prefabFilter = PrefabUtility.GetCorrespondingObjectFromSource(filter);
        if (prefabFilter != null && prefabFilter.sharedMesh != null) return prefabFilter.sharedMesh;
        return filter.sharedMesh;
    }

    // 추가 생성(13일차): 이 도구(또는 예전 Inset Rear Sprocket)가 끼운 복사본이면 원본 메시로 되돌린다.
    // 프리팹 인스턴스면 오버라이드 자체를 지워서, 씬 파일에 원본과 같은 값의 오버라이드가 남지 않게 한다.
    // anyCopy가 true면 이름 꼬리표를 보지 않고 되돌린다(따라가기 도구가 나눠 둔 _Body 메시를 되돌릴 때).
    internal static void RestoreOriginal(MeshFilter filter, bool anyCopy = false)
    {
        Mesh current = filter.sharedMesh;
        if (current == null) return;
        if (!anyCopy && !current.name.EndsWith(CopySuffix) && !current.name.EndsWith(OldCopySuffix)) return;

        SerializedObject so = new SerializedObject(filter);
        SerializedProperty mesh = so.FindProperty("m_Mesh");
        if (PrefabUtility.IsPartOfPrefabInstance(filter) && mesh.prefabOverride)
        {
            PrefabUtility.RevertPropertyOverride(mesh, InteractionMode.UserAction);
            return;
        }
        Undo.RecordObject(filter, "Offset Rear Chain Line");
        filter.sharedMesh = OriginalMesh(filter);
        EditorUtility.SetDirty(filter);
    }

    private static bool IsUsable(Mesh mesh)
    {
        if (mesh != null && mesh.isReadable) return true;
        Debug.LogError($"[Traction] '{(mesh != null ? mesh.name : "?")}'를 읽을 수 없다. 모델 임포트 설정에서 Read/Write를 켤 것.");
        return false;
    }

    // 옮긴 정점으로 원본 복사본을 만들어 저장하고 MeshFilter에 끼운다.
    // 수정(13일차): 복사본 이름 꼬리표 _SprocketInset → _ChainLine.
    // 수정(13일차, 다시): removed가 있으면 그 정점을 하나라도 쓰는 삼각형을 서브메시마다 뺀다(정점 배열은 그대로 둔다).
    private static void AssignCopy(MeshFilter filter, Mesh source, Vector3[] vertices, bool[] removed = null)
    {
        Mesh copy = Object.Instantiate(source);
        copy.name = source.name + CopySuffix;
        copy.vertices = vertices;
        if (removed != null)
        {
            List<int> kept = new List<int>();
            for (int sm = 0; sm < copy.subMeshCount; sm++)
            {
                int[] tris = copy.GetTriangles(sm);
                kept.Clear();
                for (int t = 0; t < tris.Length; t += 3)
                {
                    if (removed[tris[t]] || removed[tris[t + 1]] || removed[tris[t + 2]]) continue;
                    kept.Add(tris[t]);
                    kept.Add(tris[t + 1]);
                    kept.Add(tris[t + 2]);
                }
                copy.SetTriangles(kept, sm);
            }
        }
        copy.RecalculateBounds();
        Mesh asset = SaveMesh(copy, $"{MeshFolder}/{copy.name}.asset");

        Undo.RecordObject(filter, "Offset Rear Chain Line");
        filter.sharedMesh = asset;
        EditorUtility.SetDirty(filter);
        PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
    }

    // 바퀴 휠 콜라이더를 따라가는 모델 부품(TractionWheelVisual)의 MeshFilter. wheel 필드가 private이라 SerializedObject로 읽는다.
    // 수정(13일차): private → internal(따라가기 도구도 뒷바퀴 부품을 찾는다).
    internal static MeshFilter FindVisualFilter(TractionBikeController bike, WheelCollider wheel)
    {
        if (wheel == null) return null;
        foreach (TractionWheelVisual visual in bike.GetComponentsInChildren<TractionWheelVisual>(true))
        {
            SerializedObject so = new SerializedObject(visual);
            if (so.FindProperty("wheel").objectReferenceValue == wheel) return visual.GetComponent<MeshFilter>();
        }
        return null;
    }

    // 삼각형으로 이어진 정점끼리 묶어 연결 요소를 만든다(유니온-파인드).
    // 위치가 같은 정점도 하나로 묶는다. UV 이음매나 노멀이 갈라지는 곳은 같은 점이 정점 두 개로 나뉘어 있어서,
    // 삼각형만 보면 고리 하나가 여러 조각으로 쪼개진다.
    // 수정(13일차): private → internal(따라가기 도구가 같은 기준으로 조각을 나눈다).
    internal static List<List<int>> FindComponents(Vector3[] vertices, int[] triangles)
    {
        int[] parent = new int[vertices.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;

        int Find(int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }
            return a;
        }
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        for (int t = 0; t < triangles.Length; t += 3)
        {
            Union(triangles[t], triangles[t + 1]);
            Union(triangles[t], triangles[t + 2]);
        }

        Dictionary<Vector3, int> samePosition = new Dictionary<Vector3, int>();
        for (int v = 0; v < vertices.Length; v++)
        {
            if (samePosition.TryGetValue(vertices[v], out int other)) Union(v, other);
            else samePosition[vertices[v]] = v;
        }

        Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
        for (int v = 0; v < vertices.Length; v++)
        {
            int root = Find(v);
            if (!groups.TryGetValue(root, out List<int> list)) groups[root] = list = new List<int>();
            list.Add(v);
        }
        return new List<List<int>>(groups.Values);
    }

    // 같은 경로에 이미 있으면 내용만 덮어쓴다. 지우고 다시 만들면 그 에셋을 가리키던 MeshFilter 참조가 끊긴다
    // (TractionWheelMeshSplitter.SaveMesh와 같은 이유).
    // 수정(13일차): private → internal(따라가기 도구가 나눈 메시를 같은 방식으로 저장한다).
    internal static Mesh SaveMesh(Mesh mesh, string path)
    {
        if (!AssetDatabase.IsValidFolder(MeshFolder)) AssetDatabase.CreateFolder("Assets/Project", "Meshes");

        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(mesh, existing);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            return existing;
        }

        AssetDatabase.CreateAsset(mesh, path);
        AssetDatabase.SaveAssets();
        return mesh;
    }
}
