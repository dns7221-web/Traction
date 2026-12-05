using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Strips the photographic base texture off toon materials and rebuilds their shading from colour.
//
// Converting an asset-store bike to the toon shader keeps its original albedo, which on these packs
// is a weathered, speckled PBR texture. Cel shading a photo texture does not read as stylised — it
// reads as a photo with hard bands over it, which is the dated look this removes.
//
// Same conclusion the terrain reached on day 2: an anime surface is carried by its colour and by
// the light ramp, not by detail in the map. So the map goes, the base colour stays as the part's
// identity, and the shade tones are derived from it — cooler and only slightly darker, because a
// shade that is merely darker is indistinguishable from a PBR shadow.
public static class TractionFlatToonStyler
{
    // How far the shaded tones drop in brightness. Small on purpose; the banding does the work.
    private const float FirstShadeValue = 0.78f;
    private const float SecondShadeValue = 0.62f;
    // How far the shaded tones move towards blue. This is what separates a stylised shade from a
    // plain darkening.
    private const float ShadeCoolness = 0.12f;

    [MenuItem("Tools/Traction/옛 도구/Flatten Toon Materials", false, 62)]
    public static void Flatten()
    {
        List<Material> materials = new List<Material>();
        foreach (Object obj in Selection.GetFiltered<Object>(SelectionMode.Assets))
        {
            if (obj is Material material)
            {
                materials.Add(material);
                continue;
            }

            string path = AssetDatabase.GetAssetPath(obj);
            if (!AssetDatabase.IsValidFolder(path)) continue;
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { path }))
            {
                materials.Add(AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid)));
            }
        }

        if (materials.Count == 0)
        {
            Debug.LogError("[Traction] Project 창에서 머티리얼이나 머티리얼 폴더를 선택하고 실행할 것.");
            return;
        }

        int changed = 0;
        foreach (Material material in materials)
        {
            if (material == null || !material.shader.name.Contains("Toon")) continue;

            Undo.RecordObject(material, "Flatten Toon Materials");

            // The part's identity colour: whatever tint the material already carries, or the average
            // of its map if the tint is plain white — which it usually is on a textured material.
            // _MainTex, not _BaseMap. Unity Toon Shader keeps the older name, and clearing the URP
            // one silently does nothing — the material has no such property, so the texture that is
            // actually being drawn stays exactly where it was.
            Color baseColor = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : Color.white;
            if (IsNearWhite(baseColor) && material.HasProperty("_MainTex"))
            {
                Color sampled = AverageColor(material.GetTexture("_MainTex") as Texture2D);
                if (sampled.a > 0f) baseColor = sampled;
            }
            baseColor.a = 1f;

            ClearTexture(material, "_MainTex");
            ClearTexture(material, "_1st_ShadeMap");
            ClearTexture(material, "_2nd_ShadeMap");
            // Both shade maps follow the base map when these are on, so with the maps gone the
            // shade colours below are what actually paint the shaded bands.
            SetFloat(material, "_Use_BaseAs1st", 1f);
            SetFloat(material, "_Use_1stAs2nd", 1f);

            SetColor(material, "_BaseColor", baseColor);
            SetColor(material, "_1st_ShadeColor", Shade(baseColor, FirstShadeValue));
            SetColor(material, "_2nd_ShadeColor", Shade(baseColor, SecondShadeValue));

            // Any specular highlight immediately reads as PBR rather than anime.
            SetFloat(material, "_HighColor_Power", 0f);
            SetFloat(material, "_RimLight", 0f);

            EditorUtility.SetDirty(material);
            changed++;
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"[Traction] 머티리얼 {changed}개를 단색 툰으로 정리했다. " +
                  "각 파트 색은 Inspector에서 Base Color로 바꿀 것 — 여러 개 동시 선택해서 한 번에 된다.");
    }

    private static bool IsNearWhite(Color c) => c.r > 0.9f && c.g > 0.9f && c.b > 0.9f;

    private static Color Shade(Color baseColor, float value)
    {
        Color.RGBToHSV(baseColor, out float h, out float s, out float v);
        Color shaded = Color.HSVToRGB(h, s, v * value);
        // Pulled towards a cool blue rather than simply dimmed.
        return Color.Lerp(shaded, new Color(0.35f, 0.45f, 0.75f), ShadeCoolness);
    }

    // Reads the map's average so a white-tinted material keeps the colour it looked like. Falls
    // back to alpha 0 when the texture cannot be read, which the caller treats as "no sample".
    private static Color AverageColor(Texture2D texture)
    {
        if (texture == null || !texture.isReadable) return new Color(0f, 0f, 0f, 0f);

        Color32[] pixels = texture.GetPixels32();
        if (pixels.Length == 0) return new Color(0f, 0f, 0f, 0f);

        long r = 0, g = 0, b = 0;
        // Sampled rather than summed in full: these maps are 2K or 4K and the average is stable
        // long before every pixel has been read.
        int step = Mathf.Max(1, pixels.Length / 4096);
        int count = 0;
        for (int i = 0; i < pixels.Length; i += step)
        {
            r += pixels[i].r;
            g += pixels[i].g;
            b += pixels[i].b;
            count++;
        }
        return new Color(r / (255f * count), g / (255f * count), b / (255f * count), 1f);
    }

    private static void ClearTexture(Material material, string property)
    {
        if (material.HasProperty(property)) material.SetTexture(property, null);
    }

    private static void SetColor(Material material, string property, Color color)
    {
        if (material.HasProperty(property)) material.SetColor(property, color);
    }

    private static void SetFloat(Material material, string property, float value)
    {
        if (material.HasProperty(property)) material.SetFloat(property, value);
    }
}
