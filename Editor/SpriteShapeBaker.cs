using System;
using UnityEditor;
using UnityEngine;

namespace UShape
{
    public static class SpriteShapeBaker
    {
        private const int MaxSize = 1024;
        private const float NoDistance = 16_777_216f;

        public static SpriteShapeAsset Bake(Sprite sprite, string assetPath)
        {
            if (!sprite) throw new ArgumentNullException(nameof(sprite));
            if (AssetDatabase.LoadMainAssetAtPath(assetPath))
                throw new ArgumentException("Choose a new asset path.", nameof(assetPath));

            // Read the original texture, including sprites that are packed or have a tight mesh.
            var original = AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GetAssetPath(sprite));
            if (!original && sprite.packed)
                throw new ArgumentException("Select a sprite from its original texture.", nameof(sprite));
            var source = original ? original : sprite.texture;
            Rect rect = sprite.rect;
            float scale = Mathf.Min(1f, MaxSize / Mathf.Max(rect.width, rect.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(rect.width * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(rect.height * scale));
            int padding = Mathf.Clamp(Mathf.CeilToInt(Mathf.Min(width, height) * .25f), 16, 128);
            float range = padding - 2;

            Texture2D art = null;
            Texture2D field = null;
            try
            {
                art = ReadArtwork(sprite.name, source, rect, width, height);
                field = BakeField(art, padding, range);
                var asset = ScriptableObject.CreateInstance<SpriteShapeAsset>();
                using (var serialized = new SerializedObject(asset))
                {
                    serialized.FindProperty("artwork").objectReferenceValue = art;
                    serialized.FindProperty("distanceField").objectReferenceValue = field;
                    serialized.FindProperty("distanceRange").floatValue = range;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                AssetDatabase.CreateAsset(asset, assetPath);
                AssetDatabase.AddObjectToAsset(art, asset);
                AssetDatabase.AddObjectToAsset(field, asset);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAssetAtPath<SpriteShapeAsset>(assetPath);
            }
            finally
            {
                if (art && !EditorUtility.IsPersistent(art)) UnityEngine.Object.DestroyImmediate(art);
                if (field && !EditorUtility.IsPersistent(field)) UnityEngine.Object.DestroyImmediate(field);
            }
        }

        private static Texture2D ReadArtwork(string name, Texture2D source, Rect rect, int width, int height)
        {
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, target, new Vector2(rect.width / source.width, rect.height / source.height),
                    new Vector2(rect.x / source.width, rect.y / source.height));
                RenderTexture.active = target;
                var art = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    name = name + " Artwork",
                    wrapMode = TextureWrapMode.Clamp
                };
                art.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                return art;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static Texture2D BakeField(Texture2D art, int padding, float range)
        {
            int width = art.width + 2 * padding;
            int height = art.height + 2 * padding;
            var inside = new bool[width * height];
            Color32[] pixels = art.GetPixels32();
            bool hasSilhouette = false;
            for (int y = 0; y < art.height; y++)
            for (int x = 0; x < art.width; x++)
            {
                bool opaque = pixels[y * art.width + x].a >= 128;
                inside[(y + padding) * width + x + padding] = opaque;
                hasSilhouette |= opaque;
            }
            if (!hasSilhouette)
                throw new ArgumentException("The source sprite needs pixels with at least 50% alpha.");

            var toSolid = new float[inside.Length];
            var toEmpty = new float[inside.Length];
            int max = Mathf.Max(width, height);
            var scratch = new float[max];
            var sites = new int[max];
            var breaks = new float[max];
            BuildDistances(toSolid, inside, true, width, height, scratch, sites, breaks);
            BuildDistances(toEmpty, inside, false, width, height, scratch, sites, breaks);

            var bytes = new byte[inside.Length];
            for (int i = 0; i < bytes.Length; i++)
            {
                float distance = Mathf.Sqrt(inside[i] ? toEmpty[i] : toSolid[i]) - .5f;
                if (inside[i]) distance = -distance;
                bytes[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(.5f + distance / (2 * range)) * 255f);
            }

            var field = new Texture2D(width, height, TextureFormat.R8, false, true)
            {
                name = art.name.Replace(" Artwork", " Distance Field"),
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            field.SetPixelData(bytes, 0);
            field.Apply(false, true);
            art.Apply(false, true);
            return field;
        }

        private static void BuildDistances(float[] field, bool[] inside, bool solid, int width, int height,
            float[] scratch, int[] sites, float[] breaks)
        {
            for (int i = 0; i < inside.Length; i++) field[i] = inside[i] == solid ? 0 : NoDistance;
            for (int y = 0; y < height; y++) TransformLine(field, y * width, 1, width, scratch, sites, breaks);
            for (int x = 0; x < width; x++) TransformLine(field, x, width, height, scratch, sites, breaks);
        }

        private static void TransformLine(float[] field, int start, int stride, int length,
            float[] costs, int[] sites, float[] breaks)
        {
            // Lower envelope of the squared-distance parabolas for this row or column.
            int last = -1;
            for (int q = 0; q < length; q++)
            {
                float cost = costs[q] = field[start + q * stride];
                if (cost >= NoDistance) continue;
                float crossing = float.NegativeInfinity;
                while (last >= 0)
                {
                    int site = sites[last];
                    crossing = (cost - costs[site] + (q - site) * (q + site)) / (2f * (q - site));
                    if (crossing > breaks[last]) break;
                    last--;
                }
                sites[++last] = q;
                breaks[last] = last == 0 ? float.NegativeInfinity : crossing;
            }
            if (last < 0) return;

            int k = 0;
            for (int q = 0; q < length; q++)
            {
                while (k < last && breaks[k + 1] < q) k++;
                int delta = q - sites[k];
                field[start + q * stride] = delta * delta + costs[sites[k]];
            }
        }
    }
}
