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
            Value(static (ShapeStyle s) => ref s.baseColor, static s => s.BaseColor, static (s, v) => s.BaseColor = v),
            Paint(static (ShapeStyle s) => ref s.fill, static s => s.Fill, static (s, v) => s.Fill = v),
            PaintColor(static (ShapeStyle s) => ref s.fillColor, static (ShapeStyle s) => ref s.fill,
                static s => s.Fill, static (s, v) => s.Fill = v),
            Value(static (ShapeStyle s) => ref s.fillMode, static s => s.FillMode, static (s, v) => s.FillMode = v),
            Value(static (ShapeStyle s) => ref s.fillAmount, static s => s.FillAmount, static (s, v) => s.FillAmount = v),
            Value(static (ShapeStyle s) => ref s.cornerRadii, static s => s.CornerRadii, static (s, v) => s.CornerRadii = v),
            Value(static (ShapeStyle s) => ref s.borderWidth, static s => s.BorderWidth, static (s, v) => s.BorderWidth = v),
            Value(static (ShapeStyle s) => ref s.borderSides, static s => s.BorderSides, static (s, v) => s.BorderSides = v),
            Paint(static (ShapeStyle s) => ref s.border, static s => s.Border, static (s, v) => s.Border = v),
            PaintColor(static (ShapeStyle s) => ref s.borderColor, static (ShapeStyle s) => ref s.border,
                static s => s.Border, static (s, v) => s.Border = v),
            Value(static (ShapeStyle s) => ref s.borderStroke, static s => s.BorderStroke, static (s, v) => s.BorderStroke = v),
            Value(static (ShapeStyle s) => ref s.outlineWidth, static s => s.OutlineWidth, static (s, v) => s.OutlineWidth = v),
            Paint(static (ShapeStyle s) => ref s.outline, static s => s.Outline, static (s, v) => s.Outline = v),
            PaintColor(static (ShapeStyle s) => ref s.outlineColor, static (ShapeStyle s) => ref s.outline,
                static s => s.Outline, static (s, v) => s.Outline = v),
            Value(static (ShapeStyle s) => ref s.outlineStroke, static s => s.OutlineStroke, static (s, v) => s.OutlineStroke = v),
            Binding(static (ShapeStyle s) => ref s.outerShadows,
                static (s, old) => s.CaptureShadowStack(old, true), static (s, v) => s.ApplyShadowStack(v, true)),
            Binding(static (ShapeStyle s) => ref s.innerShadows,
                static (s, old) => s.CaptureShadowStack(old, false), static (s, v) => s.ApplyShadowStack(v, false)),
            Value(static (ShapeStyle s) => ref s.visualScale, static s => s.Scale, static (s, v) => s.Scale = v, true),
            Value(static (ShapeStyle s) => ref s.visualOffset, static s => s.VisualOffset, static (s, v) => s.VisualOffset = v, true),
            Value(static (ShapeStyle s) => ref s.pointer, static s => s.Pointer, static (s, v) => s.Pointer = v),
            Value(static (ShapeStyle s) => ref s.blink, static s => s.Blink, static (s, v) => s.Blink = v)
        };

        internal void ApplyTo(Shape shape, bool includeTransform = true)
        {
            foreach (var binding in Bindings)
                binding.Apply(shape, this, includeTransform);
        }

        internal void CaptureOverrides(Shape shape, ShapeStyle destination)
        {
            foreach (var binding in Bindings)
                binding.Capture(shape, this, destination);
        }

        internal void RestoreOverrides(Shape shape)
        {
            foreach (var binding in Bindings)
            {
                binding.Apply(shape, this, false);
                binding.Clear(this);
            }
        }

        private interface IBinding
        {
            void Apply(Shape shape, ShapeStyle source, bool includeTransform);
            void Capture(Shape shape, ShapeStyle source, ShapeStyle destination);
            void Clear(ShapeStyle source);
        }

        private sealed class StyleBinding<T> : IBinding
        {
            private readonly Field<T> field;
            private readonly Func<Shape, T, T> read;
            private readonly Action<Shape, T> write;
            private readonly bool transform;
            private readonly Action<Shape, ShapeStyle> capture;

            public StyleBinding(Field<T> field, Func<Shape, T, T> read, Action<Shape, T> write,
                bool transform = false, Action<Shape, ShapeStyle> capture = null)
            {
                this.field = field;
                this.read = read;
                this.write = write;
                this.transform = transform;
                this.capture = capture;
            }

            public void Apply(Shape shape, ShapeStyle source, bool includeTransform)
            {
                ref var value = ref field(source);
                if (value.enabled && (!transform || includeTransform)) write(shape, value.value);
            }

            public void Capture(Shape shape, ShapeStyle source, ShapeStyle destination)
            {
                if (transform || !field(source).enabled) return;
                if (capture != null) capture(shape, destination);
                else Save(ref field(destination), shape, read);
            }

            public void Clear(ShapeStyle source) => field(source).enabled = false;
        }

        private static void Save<T>(ref ShapeStyleValue<T> value, Shape shape, Func<Shape, T, T> read)
        {
            if (!value.enabled) value = read(shape, value.value);
        }

        private static IBinding Binding<T>(Field<T> field, Func<Shape, T, T> get, Action<Shape, T> set) =>
            new StyleBinding<T>(field, get, set);

        private static IBinding Value<T>(Field<T> field, Func<Shape, T> get, Action<Shape, T> set, bool transform = false) =>
            new StyleBinding<T>(field, (shape, _) => get(shape), set, transform);

        private static IBinding Paint(Field<PanelPaint> field, Func<Shape, PanelPaint> get, Action<Shape, PanelPaint> set) =>
            new StyleBinding<PanelPaint>(field, (shape, old) => ApplyPaint(old, get(shape)),
                (shape, value) => set(shape, ApplyPaint(get(shape), value)));

        private static IBinding PaintColor(Field<Color> field, Field<PanelPaint> paint,
            Func<Shape, PanelPaint> get, Action<Shape, PanelPaint> set)
        {
            Func<Shape, PanelPaint, PanelPaint> savePaint = (shape, old) => ApplyPaint(old, get(shape));
            return new StyleBinding<Color>(field, null,
                (shape, value) =>
                {
                    var target = get(shape);
                    if (target == null)
                    {
                        target = new PanelPaint();
                        set(shape, target);
                    }
                    target.Color = value;
                },
                capture: (shape, destination) => Save(ref paint(destination), shape, savePaint));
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
