using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UShape
{
    internal static class SpriteShapeMenu
    {
        private const string MenuPath = "Assets/Create/UShape/Sprite Shape from Selection";

        public static bool IsSource(Object source) => IsSvg(source) || FindSprite(source);

        public static SpriteShapeAsset Bake(Object source, string assetPath, int resolution) => IsSvg(source)
            ? SpriteShapeBaker.BakeSvg(AssetDatabase.GetAssetPath(source), assetPath, resolution)
            : SpriteShapeBaker.Bake(FindSprite(source), assetPath, resolution);

        private static bool IsSvg(Object source) =>
            source && AssetDatabase.GetAssetPath(source).EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

        // A texture dropped from the Project window stands for its only sprite.
        private static Sprite FindSprite(Object source)
        {
            if (source is Sprite sprite) return sprite;
            if (!(source is Texture2D)) return null;
            var sprites = AssetDatabase.LoadAllAssetRepresentationsAtPath(AssetDatabase.GetAssetPath(source)).OfType<Sprite>().ToArray();
            return sprites.Length == 1 ? sprites[0] : null;
        }

        [MenuItem(MenuPath, true)]
        private static bool CanBakeSelection() => Selection.objects.Any(IsSource);

        [MenuItem(MenuPath, false, 2)]
        private static void BakeSelection()
        {
            var sources = Selection.objects.Where(IsSource).ToArray();
            var results = new Object[sources.Length];
            try
            {
                for (int i = 0; i < sources.Length; i++)
                {
                    EditorUtility.DisplayProgressBar("Baking Sprite Shapes", sources[i].name, i / (float)sources.Length);
                    string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(sources[i])).Replace('\\', '/');
                    string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{sources[i].name} Shape.asset");
                    try
                    {
                        results[i] = Bake(sources[i], path, SpriteShapeBaker.DefaultResolution);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception, sources[i]);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Selection.objects = results.Where(item => item).ToArray();
        }
    }
}
