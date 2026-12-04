using UnityEngine;

// 추가 생성(21일차): 아스팔트 텍스처 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 만든 이음매 없는 그림(사용자가 고른 d_1)과
//   그 밝기를 높이로 보고 계산한 노멀 맵을 길 재질(URP Lit)에 입힌다.
//   - 그림 평균 밝기(sRGB 0.20)가 예전 단색(0.20, 0.20, 0.22)과 같아서 기본 색은 흰색으로 둔다 — 길 밝기가 그대로라 흙길과의 구분도 그대로다.
//   - 길 메시는 코드로 만든 띠라 UV가 없다. 월드 X·Z를 그대로 UV로 쓴다(위에서 내려다본 투영, 흙길 조각과 같은 방식).
//     아스팔트는 방향이 없는 무늬라 길이 꺾여도 티가 안 나고, 조각 사이 이음매도 월드 좌표라 저절로 맞는다.
//   - 노멀 맵은 메시에 접선(tangent)이 있어야 제대로 보이므로 UV를 넣은 뒤 RecalculateTangents를 부른다.
public static class TractionAsphalt
{
    public const float TileMeters = 4f;   // 그림 한 장이 덮는 넓이(m)

    private static Texture2D baseMap, normalMap;

    // 재질에 아스팔트 그림·노멀 맵을 넣는다. 그림을 못 찾으면 예전 단색 그대로 둔다.
    public static void Apply(Material material)
    {
        if (baseMap == null) baseMap = Resources.Load<Texture2D>("Asphalt");
        if (normalMap == null) normalMap = Resources.Load<Texture2D>("Asphalt_Normal");
        if (baseMap == null) return;
        material.SetColor("_BaseColor", Color.white);
        material.SetTexture("_BaseMap", baseMap);
        if (normalMap == null) return;
        material.SetTexture("_BumpMap", normalMap);
        material.SetFloat("_BumpScale", 1f);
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
