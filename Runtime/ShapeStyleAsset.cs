using UnityEngine;

namespace UShape
{
    [CreateAssetMenu(menuName = "UShape/Shape Style", fileName = "Shape Style")]
    public sealed class ShapeStyleAsset : ScriptableObject
    {
        [SerializeField] private ShapeStyle style = new ShapeStyle();

        public ShapeStyle Style => style;
    }
}
