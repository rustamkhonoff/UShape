using System;
using UnityEngine;

namespace UShape
{
    [Serializable]
    public struct ShapeStyleValue<T>
    {
        public bool enabled;
        public T value;

        public static implicit operator ShapeStyleValue<T>(T value) =>
            new ShapeStyleValue<T> { enabled = true, value = value };
    }

    /// <summary>A set of optional overrides for a Shape.</summary>
    [Serializable]
    public sealed class ShapeStyle
    {
        [Header("Appearance")]
        public ShapeStyleValue<Color> baseColor = new ShapeStyleValue<Color> { value = Color.white };
        public ShapeStyleValue<PanelPaint> fill = new ShapeStyleValue<PanelPaint> { value = new PanelPaint() };
        public ShapeStyleValue<Color> fillColor = new ShapeStyleValue<Color> { value = Color.white };
        public ShapeStyleValue<ShapeFillMode> fillMode;
        public ShapeStyleValue<float> fillAmount = new ShapeStyleValue<float> { value = 1f };

        [Header("Edges")]
        public ShapeStyleValue<Vector4> cornerRadii;
        public ShapeStyleValue<float> borderWidth;
        public ShapeStyleValue<ShapeBorderSides> borderSides = new ShapeStyleValue<ShapeBorderSides> { value = ShapeBorderSides.All };
        public ShapeStyleValue<PanelPaint> border = new ShapeStyleValue<PanelPaint> { value = new PanelPaint() };
        public ShapeStyleValue<Color> borderColor = new ShapeStyleValue<Color> { value = Color.white };
        public ShapeStyleValue<PanelStroke> borderStroke = new ShapeStyleValue<PanelStroke> { value = PanelStroke.Default };
        public ShapeStyleValue<float> outlineWidth;
        public ShapeStyleValue<PanelPaint> outline = new ShapeStyleValue<PanelPaint> { value = new PanelPaint() };
        public ShapeStyleValue<Color> outlineColor = new ShapeStyleValue<Color> { value = Color.white };
        public ShapeStyleValue<PanelStroke> outlineStroke = new ShapeStyleValue<PanelStroke> { value = PanelStroke.Default };

        [Header("Shadows")]
        public ShapeStyleValue<PanelShadow[]> outerShadows;
        public ShapeStyleValue<PanelShadow[]> innerShadows;

        [Header("Transform and Effects")]
        public ShapeStyleValue<Vector2> visualScale = new ShapeStyleValue<Vector2> { value = Vector2.one };
        public ShapeStyleValue<Vector2> visualOffset;
        public ShapeStyleValue<PanelPointer> pointer = new ShapeStyleValue<PanelPointer>
        {
            value = new PanelPointer { position = .5f, width = 32, height = 16 }
        };
        public ShapeStyleValue<PanelBlink> blink = new ShapeStyleValue<PanelBlink> { value = PanelBlink.Default };

        internal void ApplyTo(Shape shape)
        {
            if (baseColor.enabled) shape.BaseColor = baseColor.value;
            if (fill.enabled) shape.Fill = ApplyPaint(shape.Fill, fill.value);
            if (fillColor.enabled) (shape.Fill ??= new PanelPaint()).Color = fillColor.value;
            if (fillMode.enabled) shape.FillMode = fillMode.value;
            if (fillAmount.enabled) shape.FillAmount = fillAmount.value;
            if (cornerRadii.enabled) shape.CornerRadii = cornerRadii.value;
            if (borderWidth.enabled) shape.BorderWidth = borderWidth.value;
            if (borderSides.enabled) shape.BorderSides = borderSides.value;
            if (border.enabled) shape.Border = ApplyPaint(shape.Border, border.value);
            if (borderColor.enabled) (shape.Border ??= new PanelPaint()).Color = borderColor.value;
            if (borderStroke.enabled) shape.BorderStroke = borderStroke.value;
            if (outlineWidth.enabled) shape.OutlineWidth = outlineWidth.value;
            if (outline.enabled) shape.Outline = ApplyPaint(shape.Outline, outline.value);
            if (outlineColor.enabled) (shape.Outline ??= new PanelPaint()).Color = outlineColor.value;
            if (outlineStroke.enabled) shape.OutlineStroke = outlineStroke.value;
            if (outerShadows.enabled) shape.ApplyShadowStack(outerShadows.value, true);
            if (innerShadows.enabled) shape.ApplyShadowStack(innerShadows.value, false);
            if (visualScale.enabled) shape.Scale = visualScale.value;
            if (visualOffset.enabled) shape.VisualOffset = visualOffset.value;
            if (pointer.enabled) shape.Pointer = pointer.value;
            if (blink.enabled) shape.Blink = blink.value;
        }

        private static PanelPaint ApplyPaint(PanelPaint destination, PanelPaint source)
        {
            if (source == null || ReferenceEquals(destination, source)) return source;
            destination ??= new PanelPaint();
            destination.Type = source.Type;
            destination.Color = source.Color;
            destination.Angle = source.Angle;
            destination.Center = source.Center;
            destination.Scale = source.Scale;
            destination.Offset = source.Offset;

            var gradient = source.Gradient;
            if (!Equals(destination.Gradient, gradient))
            {
                if (gradient == null)
                    destination.Gradient = null;
                else
                {
                    var copy = new Gradient { mode = gradient.mode, colorSpace = gradient.colorSpace };
                    copy.SetKeys(gradient.colorKeys, gradient.alphaKeys);
                    destination.Gradient = copy;
                }
            }
            return destination;
        }
    }

    [Serializable]
    public sealed class ShapeStylePreset
    {
        public string name;
        public ShapeStyleAsset asset;
        public ShapeStyle style = new ShapeStyle();

        internal ShapeStyle Value => asset ? asset.Style : style;
    }
}
