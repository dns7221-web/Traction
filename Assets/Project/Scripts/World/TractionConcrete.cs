using UnityEngine;

// 추가 생성(21일차): 콘크리트 텍스처 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 뽑은 이음매 없는 그림(사용자가 고른 conc_a_00001:
//   매끈한 타설 콘크리트에 작은 기포 구멍과 은은한 얼룩)과, 그 밝기에서 큰 얼룩을 뺀 결로 계산한 노멀 맵(평균 기울기 약 5°, 기포가 오목).
//   - 색: 원본 색은 버리고 밝기 비율(무늬)만 남겨, 햇빛 받는 바닥에서 화면 sRGB 155 무채색이 나오게 구웠다(아스팔트 셋째에서 구한 빛 기준).
//     노란 햇빛에 맞춰 그림 자체는 살짝 푸른 회색(sRGB 0.41·0.45·0.47)이다.
//   - 쓰는 곳: 끊긴 길 벽 타기(TractionGapTest — 바닥·곡면·벽·받침 기둥), 무너지는 길(TractionBridgeTest — 판·기둥).
//   - UV는 미터 단위로 넣고 재질 배율(1 / TileMeters)로 그림 크기를 정한다. 코드로 만든 면은 실제 길이(m)를 UV로 넣고,
//     상자(Cube)는 TractionTexture.BoxUV가 면마다 크기에 맞춘다 — 크기가 달라도 무늬 크기가 같고 늘어나지 않는다.
//   - 수정(21일차): 재질 만들기·상자 UV는 다른 그림(나무·철판)도 쓰게 되어 TractionTexture로 옮겼다. 여기는 콘크리트 값만 남는다.
public static class TractionConcrete
{
    public const float TileMeters = 4f;   // 그림 한 장 넓이(m)

    // 콘크리트 재질. tint는 그림에 곱한다(흰색 = 그대로). 그림을 못 찾으면 fallback 단색(예전 색).
    public static Material Make(Color tint, Color fallback, float smoothness = 0.05f)
    {
        Material material = TractionTexture.Make("Concrete", fallback, Vector2.one / TileMeters, smoothness);
        if (material.GetTexture("_BaseMap") != null) material.SetColor("_BaseColor", tint);
        return material;
    }
}
