using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UShape
{
    public static class SpriteShapeBaker
    {
        public const int DefaultResolution = 512;
        private const int MaxResolution = 2048;
        private const int MaxSourceSize = 4096;

        public static SpriteShapeAsset Bake(Sprite sprite, string assetPath) =>
            Bake(sprite, assetPath, DefaultResolution);

        /// <summary>
        /// Bakes a sprite. Resolution is the longest side of the result in pixels, without padding.
        /// Baking over an existing SpriteShapeAsset updates it and keeps every reference to it.
        /// </summary>
        public static SpriteShapeAsset Bake(Sprite sprite, string assetPath, int resolution)
        {
            if (!sprite) throw new ArgumentNullException(nameof(sprite));
            var image = ReadSprite(sprite);
            image.Coverage = new float[image.Width * image.Height];
            for (int i = 0; i < image.Coverage.Length; i++) image.Coverage[i] = image.Rgba[i * 4 + 3] / 255f;

            int longest = Mathf.Max(image.Width, image.Height);
            // Beyond twice the source size, extra pixels would only repeat the interpolated outline.
            int fieldSize = Mathf.Min(CheckResolution(resolution), longest * 2);
            return Save(sprite.name, image, fieldSize, assetPath);
        }

        /// <summary>Bakes an SVG file. Paths inside the project start with "Assets/".</summary>
        public static SpriteShapeAsset BakeSvg(string svgPath, string assetPath, int resolution = DefaultResolution)
        {
            string name = Path.GetFileNameWithoutExtension(svgPath);
            var svg = new SvgImage(File.ReadAllText(svgPath));
            resolution = CheckResolution(resolution);
            var size = Fit(svg.AspectRatio, 1, Mathf.Min(resolution * 2, MaxResolution));
            var image = svg.Render(size.x, size.y);
            string skipped = string.Join(", ", svg.Unsupported);
            if (skipped != "")
                Debug.LogWarning($"{svgPath}: Sprite Shape does not support {skipped}. Convert text and effects to paths before export.");
            return Save(name, image, resolution, assetPath);
        }

        private static int CheckResolution(int resolution)
        {
            if (resolution < 32 || resolution > MaxResolution)
                throw new ArgumentOutOfRangeException(nameof(resolution), $"Use a value from 32 to {MaxResolution}.");
            return resolution;
        }

        private static Vector2Int Fit(double width, double height, int longest)
        {
            double scale = longest / Math.Max(width, height);
            return new Vector2Int(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
        }

        private static SpriteShapeAsset Save(string name, ShapeImage image, int resolution, string assetPath)
        {
            var existing = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (existing && !(existing is SpriteShapeAsset))
                throw new ArgumentException("Another type of asset already uses this path.", nameof(assetPath));

            var content = Fit(image.Width, image.Height, resolution);
            int padding = Mathf.Max(16, Mathf.CeilToInt(Mathf.Min(content.x, content.y) * .25f));
            float range = padding - 2;
            var distances = SilhouetteField.Build(image, content.x, content.y, padding);
            if (distances == null)
                throw new ArgumentException("The source needs a visible shape with at least 50% alpha.");

            var shrunk = SilhouetteField.Shrink(image, Math.Min(image.Width, content.x), Math.Min(image.Height, content.y));
            SilhouetteField.ExtendColors(shrunk, distances, content.x, content.y, padding);

            Texture2D art = null;
            Texture2D field = null;
            try
            {
                art = CreateArtwork(name, shrunk);
                field = CreateField(name, distances, content + Vector2Int.one * (2 * padding), range);
                var asset = existing ? (SpriteShapeAsset)existing : ScriptableObject.CreateInstance<SpriteShapeAsset>();
                var users = existing ? Suspend(asset) : null;
                try
                {
                    if (existing)
                    {
                        foreach (var item in AssetDatabase.LoadAllAssetsAtPath(assetPath))
                            if (item is Texture2D) UnityEngine.Object.DestroyImmediate(item, true);
                    }
                    else AssetDatabase.CreateAsset(asset, assetPath);

                    AssetDatabase.AddObjectToAsset(art, asset);
                    AssetDatabase.AddObjectToAsset(field, asset);
                    using (var serialized = new SerializedObject(asset))
                    {
                        serialized.FindProperty("artwork").objectReferenceValue = art;
                        serialized.FindProperty("distanceField").objectReferenceValue = field;
                        serialized.FindProperty("distanceRange").floatValue = range;
                        serialized.FindProperty("contentSize").vector2Value = content;
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                    EditorUtility.SetDirty(asset);
                    AssetDatabase.SaveAssets();
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                }
                finally
                {
                    if (users != null)
                        foreach (var user in users) user.enabled = true;
                }
                return AssetDatabase.LoadAssetAtPath<SpriteShapeAsset>(assetPath);
            }
            finally
            {
                if (art && !EditorUtility.IsPersistent(art)) UnityEngine.Object.DestroyImmediate(art);
                if (field && !EditorUtility.IsPersistent(field)) UnityEngine.Object.DestroyImmediate(field);
            }
        }

        // Shapes share materials that hold the old textures. Disabling every user releases them.
        private static List<SpriteShape> Suspend(SpriteShapeAsset asset)
        {
            var users = new List<SpriteShape>();
            foreach (var shape in Resources.FindObjectsOfTypeAll<SpriteShape>())
            {
                if (shape.Asset != asset || !shape.isActiveAndEnabled) continue;
                users.Add(shape);
            }
            foreach (var shape in users) shape.enabled = false;
            return users;
        }

        private static ShapeImage ReadSprite(Sprite sprite)
        {
            // Read the original texture, including sprites that are packed or have a tight mesh.
            string path = AssetDatabase.GetAssetPath(sprite);
            var original = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (!original && sprite.packed)
                throw new ArgumentException("Select a sprite from its original texture.", nameof(sprite));
            var source = original ? original : sprite.texture;
            Rect rect = sprite.rect;
            var area = new Rect(rect.x / source.width, rect.y / source.height, rect.width / source.width, rect.height / source.height);

            // The file has neither the compression nor the size limit of the imported texture.
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (original && (extension == ".png" || extension == ".jpg" || extension == ".jpeg"))
            {
                var file = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    if (file.LoadImage(File.ReadAllBytes(path))) return ReadPixels(file, area);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(file);
                }
            }
            return ReadPixels(source, area);
        }

        private static ShapeImage ReadPixels(Texture2D source, Rect area)
        {
            float sourceWidth = area.width * source.width;
            float sourceHeight = area.height * source.height;
            float scale = Mathf.Min(1f, MaxSourceSize / Mathf.Max(sourceWidth, sourceHeight));
            int width = Mathf.Max(1, Mathf.RoundToInt(sourceWidth * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(sourceHeight * scale));
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(source, target, area.size, area.position);
                RenderTexture.active = target;
                copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                return new ShapeImage { Width = width, Height = height, Rgba = copy.GetRawTextureData() };
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        private static Texture2D CreateArtwork(string name, ShapeImage image)
        {
            var art = new Texture2D(image.Width, image.Height, TextureFormat.RGBA32, true)
            {
                name = name + " Artwork",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear
            };
            art.SetPixelData(image.Rgba, 0);
            art.Apply(true, true);
            return art;
        }

        private static Texture2D CreateField(string name, float[] distances, Vector2Int size, float range)
        {
            // Half floats are most precise around zero, which is exactly where the edge lies.
            var values = new ushort[distances.Length];
            for (int i = 0; i < values.Length; i++)
                values[i] = Mathf.FloatToHalf(Mathf.Clamp(distances[i] / range, -1f, 1f));

            var field = new Texture2D(size.x, size.y, TextureFormat.RHalf, false, true)
            {
                name = name + " Distance Field",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            field.SetPixelData(values, 0);
            field.Apply(false, true);
            return field;
        }
    }
}
