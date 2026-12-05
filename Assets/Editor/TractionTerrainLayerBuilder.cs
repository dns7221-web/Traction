using System.IO;
using UnityEditor;
using UnityEngine;

// Generates stylized terrain layers in the vein of Genshin / Wuthering Waves / Endfield: low-frequency,
// low-contrast albedo with posterized value steps, no photographic detail, and no specular. Photoreal
// terrain sets fight that look, so the textures are authored here instead of imported.
public static class TractionTerrainLayerBuilder
{
    private const string RootFolder = "Assets/Project/Terrain";
    private const string TextureFolder = RootFolder + "/Textures";
    private const int TextureSize = 512;

    // Cel-shaded terrain reads as painted mainly because the value range is quantized. Blending the
    // posterized result back toward the raw noise keeps the steps from looking like hard contours.
    private const int ValueSteps = 5;
    private const float PosterizeBlend = 0.72f;

    // Terrain layers, in the order the painter writes them into the alphamap.
    private static readonly LayerRecipe[] Recipes =
    {
        // Olive-leaning, deliberately desaturated. Anime grass looks vivid because of the sky and the
        // light ramp, not the albedo — a saturated green here just reads as a default Unity plane.
        // Frequency stays high enough that the posterized patches don't turn into puddle shapes.
        new LayerRecipe("Grass", new Color(0.40f, 0.47f, 0.30f), 0.06f, 7f, 12f),
        // Muted brown. A saturated one draws a hard orange ring where it meets the grass at the
        // mountain base, which reads as a decal rather than terrain.
        new LayerRecipe("Dirt", new Color(0.50f, 0.44f, 0.36f), 0.08f, 5f, 10f),
        // Light warm gravel for the scree band at the mountain base. Higher frequency = visible grit.
        new LayerRecipe("Gravel", new Color(0.62f, 0.58f, 0.51f), 0.11f, 11f, 6f),
        // Cool blue-grey rock. Hue pushed away from the warm layers so cliffs separate at a distance.
        // Low contrast: the mountains cover most of the horizon, and a strong one turns to dither
        // noise once the mips kick in at that distance.
        new LayerRecipe("Rock", new Color(0.51f, 0.53f, 0.58f), 0.07f, 3f, 18f),
        // 추가 생성: 트랙 노면. 검정에 가깝게 두면 툰 램프에서 그늘과 구분이 안 되므로 중간 명도로 잡고,
        // 채도는 살짝 푸른 쪽에 둔다 — 주변 잔디/흙이 전부 따뜻한 색이라 그래야 노면이 띠로 읽힌다.
        // 타일 4m는 바퀴(반지름 0.28m) 기준으로 속도감이 생기는 크기다. 크게 잡으면 고속에서 노면이 멈춰 보인다.
        new LayerRecipe("Asphalt", new Color(0.33f, 0.34f, 0.37f), 0.05f, 9f, 4f),
    };

    [MenuItem("Tools/Traction/트랙·지형/Build Terrain Layers", false, 72)]
    public static void BuildTerrainLayers()
    {
        Directory.CreateDirectory(TextureFolder);
        AssetDatabase.Refresh();

        foreach (LayerRecipe recipe in Recipes)
        {
            string texturePath = $"{TextureFolder}/T_{recipe.Name}.png";
            File.WriteAllBytes(texturePath, GenerateAlbedo(recipe).EncodeToPNG());
            AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceUpdate);
            ConfigureTextureImport(texturePath);

            Texture2D albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            string layerPath = $"{RootFolder}/TL_{recipe.Name}.terrainlayer";

            // Reuse the existing asset if there is one — replacing it would drop the terrain's reference.
            TerrainLayer layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(layerPath);
            bool isNew = layer == null;
            if (isNew)
            {
                layer = new TerrainLayer();
            }

            layer.diffuseTexture = albedo;
            layer.normalMapTexture = null;
            layer.tileSize = new Vector2(recipe.TileSize, recipe.TileSize);
            layer.tileOffset = Vector2.zero;
            // Flat shading is the point: any specular highlight immediately reads as "PBR", not anime.
            layer.metallic = 0f;
            layer.smoothness = 0f;
            layer.specular = Color.black;

            if (isNew)
            {
                AssetDatabase.CreateAsset(layer, layerPath);
            }
            else
            {
                EditorUtility.SetDirty(layer);
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[Traction] 터레인 레이어 {Recipes.Length}개 생성/갱신: {RootFolder}");
    }

    private static Texture2D GenerateAlbedo(LayerRecipe recipe)
    {
        Texture2D texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGB24, true);
        Color[] pixels = new Color[TextureSize * TextureSize];
        // Each layer gets its own slice of noise space so the four textures don't share a pattern.
        float seed = recipe.Name.GetHashCode() % 512;

        for (int y = 0; y < TextureSize; y++)
        {
            for (int x = 0; x < TextureSize; x++)
            {
                // Two octaves only. More octaves push it back toward photographic noise.
                float n = TileableNoise(x, y, recipe.Frequency, seed) * 0.68f
                        + TileableNoise(x, y, recipe.Frequency * 2.7f, seed + 37f) * 0.32f;

                float stepped = Mathf.Round(n * (ValueSteps - 1)) / (ValueSteps - 1);
                float value = Mathf.Lerp(n, stepped, PosterizeBlend);

                // Centred on 0 so the variation brightens and darkens the base colour evenly.
                float delta = (value - 0.5f) * 2f * recipe.Contrast;
                pixels[y * TextureSize + x] = new Color(
                    Mathf.Clamp01(recipe.BaseColor.r + delta),
                    Mathf.Clamp01(recipe.BaseColor.g + delta),
                    Mathf.Clamp01(recipe.BaseColor.b + delta));
            }
        }

        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    // Perlin noise doesn't wrap on its own, so blend the four shifted samples by position. Without
    // this the seam between tiles is a visible grid line across the whole 2km terrain.
    private static float TileableNoise(int x, int y, float frequency, float seed)
    {
        float u = x / (float)TextureSize;
        float v = y / (float)TextureSize;
        float fx = u * frequency + seed;
        float fy = v * frequency + seed;

        float n00 = Mathf.PerlinNoise(fx, fy);
        float n10 = Mathf.PerlinNoise(fx - frequency, fy);
        float n01 = Mathf.PerlinNoise(fx, fy - frequency);
        float n11 = Mathf.PerlinNoise(fx - frequency, fy - frequency);

        return Mathf.Lerp(Mathf.Lerp(n00, n10, u), Mathf.Lerp(n01, n11, u), v);
    }

    private static void ConfigureTextureImport(string path)
    {
        TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return;

        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = true;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.filterMode = FilterMode.Bilinear;
        importer.mipmapEnabled = true;
        importer.SaveAndReimport();
    }

    private readonly struct LayerRecipe
    {
        public readonly string Name;
        public readonly Color BaseColor;
        // How far the noise pushes the base colour. Keep small — wide value ranges read as photoreal.
        public readonly float Contrast;
        // Noise octaves across the texture. Low = broad painted patches, high = grit.
        public readonly float Frequency;
        // World-space metres one tile covers on the terrain.
        public readonly float TileSize;

        public LayerRecipe(string name, Color baseColor, float contrast, float frequency, float tileSize)
        {
            Name = name;
            BaseColor = baseColor;
            Contrast = contrast;
            Frequency = frequency;
            TileSize = tileSize;
        }
    }
}
