using System;
using UnityEngine;

namespace UShape
{
    [Serializable]
    public struct ShapeStyleValue<T>
    {
        public bool enabled;
        public T value;

        internal T Or(T fallback) => enabled ? value : fallback;

        public static implicit operator ShapeStyleValue<T>(T value) =>
            new ShapeStyleValue<T> { enabled = true, value = value };
    }

    /// <summary>A component that can consume the fields it supports from a shared style.</summary>
    public interface IShapeStyleTarget
    {
        void Apply(ShapeStyle style);
    }

    /// <summary>A set of optional visual overrides.</summary>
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
        public ShapeStyleValue<ShapeCornerType> cornerType;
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

        private delegate ref ShapeStyleValue<T> Field<T>(ShapeStyle style);

        private static readonly IBinding[] Bindings =
        {
            Value(static (ShapeStyle s) => ref s.baseColor, static (s, v) => s.BaseColor = v),
            Paint(static (ShapeStyle s) => ref s.fill, static s => s.Fill, static (s, v) => s.Fill = v),
            PaintColor(static (ShapeStyle s) => ref s.fillColor, static s => s.fill.enabled,
                static s => s.Fill, static (s, v) => s.Fill = v),
            Value(static (ShapeStyle s) => ref s.fillMode, static (s, v) => s.FillMode = v),
            Value(static (ShapeStyle s) => ref s.fillAmount, static (s, v) => s.FillAmount = v),
            Value(static (ShapeStyle s) => ref s.cornerType, static (s, v) => s.CornerType = v),
            Value(static (ShapeStyle s) => ref s.cornerRadii, static (s, v) => s.CornerRadii = v),
            Value(static (ShapeStyle s) => ref s.borderWidth, static (s, v) => s.BorderWidth = v),
            Value(static (ShapeStyle s) => ref s.borderSides, static (s, v) => s.BorderSides = v),
            Paint(static (ShapeStyle s) => ref s.border, static s => s.Border, static (s, v) => s.Border = v),
            PaintColor(static (ShapeStyle s) => ref s.borderColor, static s => s.border.enabled,
                static s => s.Border, static (s, v) => s.Border = v),
            Value(static (ShapeStyle s) => ref s.borderStroke, static (s, v) => s.BorderStroke = v),
            Value(static (ShapeStyle s) => ref s.outlineWidth, static (s, v) => s.OutlineWidth = v),
            Paint(static (ShapeStyle s) => ref s.outline, static s => s.Outline, static (s, v) => s.Outline = v),
            PaintColor(static (ShapeStyle s) => ref s.outlineColor, static s => s.outline.enabled,
                static s => s.Outline, static (s, v) => s.Outline = v),
            Value(static (ShapeStyle s) => ref s.outlineStroke, static (s, v) => s.OutlineStroke = v),
            Value(static (ShapeStyle s) => ref s.outerShadows, static (s, v) => s.ApplyShadowStack(v, true)),
            Value(static (ShapeStyle s) => ref s.innerShadows, static (s, v) => s.ApplyShadowStack(v, false)),
            Value(static (ShapeStyle s) => ref s.visualScale, static (s, v) => s.Scale = v),
            Value(static (ShapeStyle s) => ref s.visualOffset, static (s, v) => s.VisualOffset = v),
            Value(static (ShapeStyle s) => ref s.pointer, static (s, v) => s.Pointer = v),
            Value(static (ShapeStyle s) => ref s.blink, static (s, v) => s.Blink = v)
        };

        internal void ApplyTo(Shape shape)
        {
            foreach (var binding in Bindings)
                binding.Apply(shape, this);
        }

        internal void Resolve(ShapeStyle external, ShapeStyle hovered, ShapeStyle pressed)
        {
            foreach (var binding in Bindings)
                binding.Resolve(this, external, hovered, pressed);
        }

        private interface IBinding
        {
            void Apply(Shape shape, ShapeStyle source);
            void Resolve(ShapeStyle destination, ShapeStyle external, ShapeStyle hovered, ShapeStyle pressed);
        }

        private sealed class StyleBinding<T> : IBinding
        {
            private readonly Field<T> field;
            private readonly Action<Shape, T> write;
            private readonly Func<ShapeStyle, bool> replacesLowerField;

            public StyleBinding(Field<T> field, Action<Shape, T> write, Func<ShapeStyle, bool> replacesLowerField = null)
            {
                this.field = field;
                this.write = write;
                this.replacesLowerField = replacesLowerField;
            }

            public void Apply(Shape shape, ShapeStyle source)
            {
                ref var value = ref field(source);
                if (value.enabled) write(shape, value.value);
            }

            public void Resolve(ShapeStyle destination, ShapeStyle external, ShapeStyle hovered, ShapeStyle pressed)
            {
                ref var value = ref field(destination);
                if (TryResolve(pressed, ref value) || TryResolve(hovered, ref value) || TryResolve(external, ref value))
                    return;
                value = default;
            }

            private bool TryResolve(ShapeStyle source, ref ShapeStyleValue<T> value)
            {
                if (source == null) return false;
                ref var candidate = ref field(source);
                if (candidate.enabled)
                {
                    value = candidate;
                    return true;
                }

                // A whole-paint override replaces the lower layers' color, too.
                if (replacesLowerField == null || !replacesLowerField(source)) return false;
                value = default;
                return true;
            }
        }

        private static IBinding Value<T>(Field<T> field, Action<Shape, T> set) => new StyleBinding<T>(field, set);

        private static IBinding Paint(Field<PanelPaint> field, Func<Shape, PanelPaint> get, Action<Shape, PanelPaint> set) =>
            new StyleBinding<PanelPaint>(field, (shape, value) => set(shape, ApplyPaint(get(shape), value)));

        private static IBinding PaintColor(Field<Color> field, Func<ShapeStyle, bool> replacesPaint,
            Func<Shape, PanelPaint> get, Action<Shape, PanelPaint> set) =>
            new StyleBinding<Color>(field, (shape, value) =>
            {
                var target = get(shape);
                if (target == null)
                {
                    target = new PanelPaint();
                    set(shape, target);
                }
                target.Color = value;
            }, replacesPaint);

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
