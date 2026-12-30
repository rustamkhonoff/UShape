using UnityEngine;

namespace UShape
{
    /// <summary>The artwork and distance field baked from one Sprite or SVG file.</summary>
    public sealed class SpriteShapeAsset : ScriptableObject
    {
        [SerializeField] private Texture2D distanceField;
        [SerializeField] private Texture2D artwork;
        [SerializeField] private float distanceRange;
        [SerializeField] private Vector2 contentSize; // In field pixels. Zero in assets baked before 0.4.8.

        internal Texture2D DistanceField => distanceField;
        internal Texture2D Artwork => artwork;
        internal bool IsBaked => distanceField && artwork && distanceRange > 0;

        internal Vector4 Metrics
        {
            get
            {
                var size = contentSize.x > 0 ? contentSize : new Vector2(artwork.width, artwork.height);
                return new Vector4(size.x / distanceField.width, size.y / distanceField.height,
                    distanceRange / size.x, distanceRange / size.y);
            }
        }

        // Scale and offset from the stored value to a signed distance between -1 and 1.
        internal Vector4 Decode => distanceField.format == TextureFormat.RHalf
            ? new Vector4(1, 0)
            : new Vector4(2, -1);
    }
}
