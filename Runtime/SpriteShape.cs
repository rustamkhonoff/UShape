using UnityEngine;

namespace UShape
{
    /// <summary>A uGUI Shape whose silhouette comes from baked sprite artwork.</summary>
    [AddComponentMenu("UI/Sprite Shape", 11)]
    public sealed class SpriteShape : Shape
    {
        [SerializeField] private SpriteShapeAsset asset;
        [SerializeField] private bool useSpriteColors;
        private SpriteShapeAsset materialAsset;
        private Material spriteMaterial;

        public SpriteShapeAsset Asset
        {
            get => asset;
            set
            {
                if (asset == value) return;
                asset = value;
                SetAllDirty();
            }
        }

        /// <summary>Multiplies the fill by the source artwork's color and alpha.</summary>
        public bool UseSpriteColors
        {
            get => useSpriteColors;
            set => SetVisual(ref useSpriteColors, value);
        }

        internal override bool HasRenderableShape => asset && asset.IsBaked;

        public override Material defaultMaterial
        {
            get
            {
                var atlas = StyleAtlas;
                if (atlas == null) return base.defaultMaterial;
                if (ReferenceEquals(asset, materialAsset) && spriteMaterial) return spriteMaterial;
                ReleaseSpriteMaterial();
                if (!HasRenderableShape) return base.defaultMaterial;
                spriteMaterial = atlas.AcquireSpriteMaterial(asset);
                materialAsset = asset;
                return spriteMaterial;
            }
        }

        protected override void OnDisable()
        {
            ReleaseSpriteMaterial();
            base.OnDisable();
        }

        private void ReleaseSpriteMaterial()
        {
            if (spriteMaterial) StyleAtlas?.ReleaseSpriteMaterial(materialAsset);
            materialAsset = null;
            spriteMaterial = null;
        }
    }
}
