using UnityEngine;

// 추가 생성(21일차): 아스팔트 텍스처 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 만든 이음매 없는 그림(사용자가 고른 d_1)과
//   그 밝기를 높이로 보고 계산한 노멀 맵을 길 재질(URP Lit)에 입힌다.
//   - 그림 평균 밝기(sRGB 0.20)가 예전 단색(0.20, 0.20, 0.22)과 같아서 기본 색은 흰색으로 둔다 — 길 밝기가 그대로라 흙길과의 구분도 그대로다.
//   - 길 메시는 코드로 만든 띠라 UV가 없다. 월드 X·Z를 그대로 UV로 쓴다(위에서 내려다본 투영, 흙길 조각과 같은 방식).
//     아스팔트는 방향이 없는 무늬라 길이 꺾여도 티가 안 나고, 조각 사이 이음매도 월드 좌표라 저절로 맞는다.
//   - 노멀 맵은 메시에 접선(tangent)이 있어야 제대로 보이므로 UV를 넣은 뒤 RecalculateTangents를 부른다.
//   - 수정(21일차): 그림 한 장을 4 m에 깔았더니 덩어리가 10~16 cm로 커져 자갈·카펫처럼 보였다(사용자 녹화). 같은 그림을 두 겹으로 나눴다 —
//     큰 얼룩(크게 흐린 것만, 살짝 푸른 짙은 회색, 12 m에 한 장)은 기본 그림(_BaseMap), 고운 입자(흐린 것을 뺀 결, 1 m에 한 장)는
//     URP Lit의 디테일 맵(_DetailAlbedoMap ×2, _DetailNormalMap)으로. 디테일은 밉맵으로 멀어질수록 0.5(=그대로)로 흐려져
//     멀리서는 매끈한 아스팔트, 가까이서만 결이 보인다. 반복도 12 m·1 m 두 주기가 겹쳐 눈에 덜 띈다. 무채색이 햇빛에 갈색으로 보여 푸른 기를 넣었다.
public static class TractionAsphalt
{
    public const float TileMeters = 4f;   // UV 1이 몇 m인가(PlanarUV)
    private const float MacroMeters = 12f;   // 큰 얼룩 한 장 넓이(m)
    private const float GrainMeters = 1f;    // 고운 입자 한 장 넓이(m)

    private static Texture2D baseMap, detailMap, normalMap;

    // 재질에 아스팔트 큰 얼룩(기본 그림)·고운 입자(디테일 그림·노멀)를 넣는다. 그림을 못 찾으면 예전 단색 그대로 둔다.
    public static void Apply(Material material)
    {
        if (baseMap == null) baseMap = Resources.Load<Texture2D>("Asphalt");
        if (detailMap == null) detailMap = Resources.Load<Texture2D>("Asphalt_Detail");
        if (normalMap == null) normalMap = Resources.Load<Texture2D>("Asphalt_Normal");
        if (baseMap == null) return;
        material.SetColor("_BaseColor", Color.white);
        material.SetTexture("_BaseMap", baseMap);
        material.SetTextureScale("_BaseMap", Vector2.one * (TileMeters / MacroMeters));
        if (detailMap == null) return;
        // 디테일 UV = 기본 그림 UV × 이 배율(URP Lit) → 12 m ÷ 1 m.
        material.SetTexture("_DetailAlbedoMap", detailMap);
        material.SetTextureScale("_DetailAlbedoMap", Vector2.one * (MacroMeters / GrainMeters));
        material.EnableKeyword("_DETAIL_MULX2");
        if (normalMap == null) return;
        // 디테일 노멀은 _NORMALMAP이 켜져야 쓰인다. 기본 노멀(_BumpMap)은 비워 두면 평평한 기본값이다.
        material.SetTexture("_DetailNormalMap", normalMap);
        material.SetFloat("_DetailNormalMapScale", 1f);
        material.EnableKeyword("_NORMALMAP");
    }

    // 메시 정점의 월드 X·Z ÷ TileMeters를 UV로. owner는 메시가 붙을(또는 붙은) 오브젝트의 부모 기준 — 정점이 그 좌표계에 있다.
    public static void PlanarUV(Mesh mesh, Transform owner)
    {
        Vector3[] vertices = mesh.vertices;
        Vector2[] uvs = new Vector2[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 world = owner != null ? owner.TransformPoint(vertices[i]) : vertices[i];
            uvs[i] = new Vector2(world.x / TileMeters, world.z / TileMeters);
        }
        mesh.uv = uvs;
        mesh.RecalculateTangents();
    }
}
