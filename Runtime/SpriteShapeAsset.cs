using UnityEngine;

namespace UShape
{
    /// <summary>The artwork and distance field baked from one Sprite.</summary>
    public sealed class SpriteShapeAsset : ScriptableObject
    {
        [SerializeField] private Texture2D distanceField;
        [SerializeField] private Texture2D artwork;
        [SerializeField] private float distanceRange;

        internal Texture2D DistanceField => distanceField;
        internal Texture2D Artwork => artwork;
        internal bool IsBaked => distanceField && artwork && distanceRange > 0;

        internal Vector4 Metrics => new Vector4(
            artwork.width / (float)distanceField.width, artwork.height / (float)distanceField.height,
            distanceRange / artwork.width, distanceRange / artwork.height);
    }
}
