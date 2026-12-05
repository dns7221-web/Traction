using System.Collections.Generic;
using UnityEngine;

// 추가 생성(21일차): 코드로 만드는 물체에 그림을 입히는 공용 도구. 그림은 ComfyUI(SDXL, 이음매 없는 것은 둘레 패딩 노드 TractionSeamless)로
//   뽑아 손본 것들이고 Textures/Resources에 그림(name)과 노멀 맵(name_Normal)이 짝으로 있다 — 콘크리트, 나무 상자, 통나무 껍질,
//   드럼통 철판, 다리 판자. 원래 상자·통나무 쪽(TractionObstacleTest)과 콘크리트 쪽(TractionConcrete)에 따로 있던 것을 모았다.
public static class TractionTexture
{
    // 크기·무늬 밀기별 상자 메시(같은 것은 같은 메시를 쓴다 — 다시 세울 때마다 메시가 새로 쌓이지 않게)
    private static readonly Dictionary<(Vector3Int, int), Mesh> boxMeshes = new Dictionary<(Vector3Int, int), Mesh>();

    // 그림 재질(URP Lit). tiling = UV 1이 그림 몇 장인가. 그림을 못 찾으면 예전 단색(fallback) 그대로 — 그림이 없어도 게임은 돈다.
    //   기본 Cube·Cylinder와 RecalculateTangents를 부른 메시에는 접선이 있어 노멀 맵이 바로 먹는다.
    public static Material Make(string name, Color fallback, Vector2 tiling, float smoothness = 0.1f)
    {
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
        material.SetColor("_BaseColor", fallback);
        material.SetFloat("_Smoothness", smoothness);
        Texture2D map = Resources.Load<Texture2D>(name);
        if (map == null) return material;
        material.SetColor("_BaseColor", Color.white);
        material.SetTexture("_BaseMap", map);
        material.SetTextureScale("_BaseMap", tiling);   // URP Lit은 노멀 맵도 같은 배율을 쓴다
        Texture2D normal = Resources.Load<Texture2D>(name + "_Normal");
        if (normal != null)
        {
            material.SetTexture("_BumpMap", normal);
            material.EnableKeyword("_NORMALMAP");
        }
        return material;
    }

    // 추가 생성(21일차): 다리 판자 그림(Wood_Plank)을 구운 색 — 판자 그림을 다른 색 나무(시소 받침대 등)에 다시 쓸 때 Tint의 baked로.
    public static readonly Color WoodPlankColor = new Color(0.55f, 0.40f, 0.26f);

    // 추가 생성(21일차): 그림 하나를 다른 색 물체에 다시 쓴다. 그림은 baked 색 평균으로 구워 두었으니, 화면에서 look 색이 나오도록
    //   그림에 곱할 색을 선형 비율로 구해 _BaseColor에 넣는다(URP Lit은 _BaseColor × 그림, 선형 공간에서 곱한다).
    //   그림을 못 찾은 재질(예전 단색 그대로)은 건드리지 않는다. 어둡게 쓰는 용도(look이 baked보다 밝으면 곱할 색이 1을 넘는다).
    public static void Tint(Material material, Color look, Color baked)
    {
        if (material.GetTexture("_BaseMap") == null) return;
        Color a = look.linear, b = baked.linear;
        material.SetColor("_BaseColor", new Color(Mathf.LinearToGammaSpace(a.r / b.r), Mathf.LinearToGammaSpace(a.g / b.g),
                                                  Mathf.LinearToGammaSpace(a.b / b.b)));
    }

    // 유니티 기본 Cube(한 변 1 m, 면마다 정점 4개)의 UV를 면 크기(m)로 다시 넣는다. 기본 Cube의 UV는 면마다 0~1이라
    //   길쭉한 판·기둥에 그림이 늘어나 보인다. 공유 메시는 건드리지 않고 복사본을 쓴다(노멀 맵용 접선도 다시 계산).
    //   UV는 미터 단위라 재질 배율(1 / 그림 한 장 넓이)로 그림 크기를 정한다.
    //   variant: 같은 크기 상자가 줄지어 있을 때(다리 판자) 상자마다 무늬를 밀어 똑같은 판이 반복돼 보이지 않게 한다.
    public static void BoxUV(GameObject box, int variant = 0)
    {
        MeshFilter filter = box.GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null) return;
        Vector3 size = box.transform.lossyScale;
        var key = (Vector3Int.RoundToInt(size * 100f), variant);   // cm 단위로 같은 크기를 묶는다
        if (!boxMeshes.TryGetValue(key, out Mesh mesh) || mesh == null)
        {
            mesh = Object.Instantiate(filter.sharedMesh);
            mesh.name = "TexturedBox";
            Vector2 shift = new Vector2(variant * 1.37f, variant * 0.71f);   // 그림 한 장(1~4 m)과 맞아떨어지지 않는 값
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            Vector2[] uvs = new Vector2[vertices.Length];
            // 수정(21일차): 윗면·아랫면의 가로(u)를 상자의 긴 수평 축으로 — 시소 판자는 z로 길어서 x로 고정해 두면 결이 판을 가로질렀다.
            bool alongZ = size.z > size.x;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 p = Vector3.Scale(vertices[i], size);   // 상자 가운데 기준 실제 위치(m)
                Vector3 n = normals[i];
                // 면의 법선 축을 뺀 나머지 두 축(m)이 그 면의 UV. 가로(u)는 늘 x 또는 z — 판자처럼 긴 상자는 결이 길이를 따라간다.
                if (Mathf.Abs(n.x) > 0.5f) uvs[i] = new Vector2(p.z, p.y);
                else if (Mathf.Abs(n.y) > 0.5f) uvs[i] = alongZ ? new Vector2(p.z, p.x) : new Vector2(p.x, p.z);
                else uvs[i] = new Vector2(p.x, p.y);
                uvs[i] += shift;
            }
            mesh.uv = uvs;
            mesh.RecalculateTangents();
            boxMeshes[key] = mesh;
        }
        filter.sharedMesh = mesh;
    }
}
