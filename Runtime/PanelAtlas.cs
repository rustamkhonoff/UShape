using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace UShape
{
    // A page owns immutable material bindings. StencilMaterial can safely cache copies.
    internal sealed class PanelAtlas
    {
        private const int Capacity = 64;
        private const int StyleWidth = StyleTransition.RowWidth;
        private const int OuterShadowStart = 11;
        private const int InnerShadowStart = OuterShadowStart + Shape.MaxShadowsPerType * 2;
        private const int RampWidth = 256;
        private const int PointerEntry = InnerShadowStart + Shape.MaxShadowsPerType * 2;
        private const int InnerReachEntry = PointerEntry + 1;
        private const int BorderStrokeEntry = InnerReachEntry + 1;
        private const int OutlineStrokeEntry = BorderStrokeEntry + 1;
        private const int BlinkEntry = OutlineStrokeEntry + 1;
        private const int PaintCount = 3;

        private static readonly List<PanelAtlas> Pages = new List<PanelAtlas>();
        private static readonly HashSet<PanelAtlas> DirtyPages = new HashSet<PanelAtlas>();
        private static HashSet<Shape> pendingStyles = new HashSet<Shape>();
        private static HashSet<Shape> processingStyles = new HashSet<Shape>();
        private static bool flushingStyles;
        private static readonly HashSet<Shape> transitions = new HashSet<Shape>();
        private static readonly List<Shape> advancing = new List<Shape>();
        private static readonly HashSet<Shape> conditionals = new HashSet<Shape>();
        private static readonly List<Shape> checking = new List<Shape>();
        private static Shader shader;
        private static readonly int BlinkTimeId = Shader.PropertyToID("_UShapeBlinkTime");
        private static int blinkClockUsers;

        private readonly Stack<int> freeSlots = new Stack<int>(Capacity);
        private readonly Texture2D styles;
        private readonly Texture2D ramps;
        private readonly Gradient[] rampSnapshots = new Gradient[Capacity * PaintCount];
        private Dictionary<SpriteShapeAsset, (Material material, int users)> spriteMaterials;
        internal const int GradientVariant = 1;
        internal const int ChamferVariant = 2;
        private Material[] materialVariants;
        private bool stylesDirty;
        private bool rampsDirty;

        public readonly Material Material;
        public Texture Ramps => ramps;

        private PanelAtlas()
        {
            for (int slot = Capacity - 1; slot >= 0; slot--) freeSlots.Push(slot);

            styles = new Texture2D(StyleWidth, Capacity, TextureFormat.RGBAFloat, false, true)
            {
                name = "UShape Styles",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            ramps = new Texture2D(RampWidth, Capacity * PaintCount, TextureFormat.RGBA32, false)
            {
                name = "UShape Gradients",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            Material = new Material(shader) { name = "UShape Batch", hideFlags = HideFlags.HideAndDontSave };
            Material.SetTexture("_StyleTex", styles);
            // CanvasRenderer can replace _MainTex. Keep the shared ramps on the material.
            Material.SetTexture("_GradientTex", ramps);
        }

        public static PanelAtlas Acquire(out int slot)
        {
            slot = -1;
            if (!shader) shader = Resources.Load<Shader>("RustamKhonoffUShape");
            if (!shader) return null;

            foreach (var page in Pages)
            {
                if (page.freeSlots.Count == 0) continue;
                slot = page.freeSlots.Pop();
                return page;
            }

            if (Pages.Count == 0)
            {
                Canvas.preWillRenderCanvases += FlushStyles;
                Canvas.willRenderCanvases += UploadDirtyPages;
            }
            var newPage = new PanelAtlas();
            Pages.Add(newPage);
            slot = newPage.freeSlots.Pop();
            return newPage;
        }

        public void Release(int slot)
        {
            freeSlots.Push(slot);
            if (freeSlots.Count != Capacity) return;

            Pages.Remove(this);
            DirtyPages.Remove(this);
            DestroyResource(Material);
            if (materialVariants != null)
            {
                foreach (var variant in materialVariants)
                    if (variant) DestroyResource(variant);
            }
            DestroyResource(styles);
            DestroyResource(ramps);
            if (Pages.Count == 0)
            {
                Canvas.preWillRenderCanvases -= FlushStyles;
                Canvas.willRenderCanvases -= UploadDirtyPages;
            }
        }

        public Material GetMaterial(int variant)
        {
            if (variant == 0) return Material;
            materialVariants ??= new Material[3];
            int index = variant - 1;
            if (materialVariants[index]) return materialVariants[index];

            var material = new Material(Material) { hideFlags = HideFlags.HideAndDontSave };
            bool gradient = (variant & GradientVariant) != 0;
            bool chamfer = (variant & ChamferVariant) != 0;
            if (gradient) material.EnableKeyword("USHAPE_GRADIENT_CENTER");
            if (chamfer) material.EnableKeyword("USHAPE_CHAMFER");
            material.name = chamfer
                ? gradient ? "UShape Chamfer Gradient Batch" : "UShape Chamfer Batch"
                : "UShape Gradient Batch";
            materialVariants[index] = material;
            return material;
        }

        public Material AcquireSpriteMaterial(SpriteShapeAsset asset)
        {
            spriteMaterials ??= new Dictionary<SpriteShapeAsset, (Material, int)>();
            if (spriteMaterials.TryGetValue(asset, out var entry))
            {
                spriteMaterials[asset] = (entry.material, entry.users + 1);
                return entry.material;
            }

            var material = new Material(Material) { name = "UShape Sprite Batch", hideFlags = HideFlags.HideAndDontSave };
            material.EnableKeyword("USHAPE_SPRITE");
            material.SetTexture("_SpriteField", asset.DistanceField);
            material.SetTexture("_SpriteArt", asset.Artwork);
            material.SetVector("_SpriteMetrics", asset.Metrics);
            material.SetVector("_SpriteDecode", asset.Decode);
            spriteMaterials.Add(asset, (material, 1));
            return material;
        }

        public void ReleaseSpriteMaterial(SpriteShapeAsset asset)
        {
            if (!spriteMaterials.TryGetValue(asset, out var entry)) return;
            if (entry.users > 1)
                spriteMaterials[asset] = (entry.material, entry.users - 1);
            else
            {
                spriteMaterials.Remove(asset);
                DestroyResource(entry.material);
            }
        }

        public static void QueueStyle(Shape element) => pendingStyles.Add(element);
        public static void CancelStyle(Shape element) => pendingStyles.Remove(element);
        public static void TrackTransition(Shape element) => transitions.Add(element);
        public static void StopTransition(Shape element) => transitions.Remove(element);
        public static void WatchConditions(Shape element) => conditionals.Add(element);
        public static void UnwatchConditions(Shape element) => conditionals.Remove(element);
        public static void AcquireBlinkClock()
        {
            if (blinkClockUsers++ == 0) UpdateBlinkClock();
        }

        public static void ReleaseBlinkClock() => blinkClockUsers--;

#if UNITY_EDITOR
        /// <summary>Seconds on the clock shared by shapes previewed outside Play Mode.</summary>
        internal static float PreviewTime;
        private static float BlinkTime => Application.isPlaying ? Time.unscaledTime : PreviewTime;
#else
        private const float PreviewTime = 0;
        private static float BlinkTime => Time.unscaledTime;
#endif

        private static void UpdateBlinkClock() => Shader.SetGlobalFloat(BlinkTimeId, BlinkTime);

        private static void FlushStyles()
        {
            if (blinkClockUsers > 0) UpdateBlinkClock();
            if (flushingStyles) return;
            if (conditionals.Count > 0) CheckConditions();
            if (pendingStyles.Count == 0 && transitions.Count == 0) return;
            // Padding changes must reach Graphic before the canvas rebuilds. A dirty callback
            // can schedule another element, so flush a separate set.
            var batch = pendingStyles;
            pendingStyles = processingStyles;
            processingStyles = batch;
            flushingStyles = true;
            try
            {
                double now = Time.unscaledTimeAsDouble;
                foreach (var element in batch)
                    if (element) element.FlushStyleUpdates(now);

                // Callbacks from a geometry update may start or stop another shape.
                advancing.AddRange(transitions);
                foreach (var element in advancing)
                    if (element && transitions.Contains(element)) element.AdvanceStyleTransition(now);
            }
            finally
            {
                batch.Clear();
                advancing.Clear();
                flushingStyles = false;
            }
        }

        // Runs before the flush so a changed condition is visible in the same frame.
        private static void CheckConditions()
        {
            flushingStyles = true;
            try
            {
                // Conditions are user code and may enable or disable other shapes.
                checking.AddRange(conditionals);
                foreach (var element in checking)
                    if (element && conditionals.Contains(element)) element.UpdateStyleConditions();
            }
            finally
            {
                checking.Clear();
                flushingStyles = false;
            }
        }

        public void WriteStyle(int slot, Shape element)
        {
            WriteTargets(element, slot, new StyleRow(this, slot));
            QueueUpload();
        }

        public bool RetargetStyle(int slot, Shape element, StyleTransition transition, double now, float duration)
        {
            Array.Clear(transition.Target, 0, transition.Target.Length);
            WriteTargets(element, slot, new StyleRow(this, slot, transition.Target));
            stylesDirty |= transition.Retarget(styles.GetRawTextureData<Color>(), slot * StyleWidth, now, duration);
            QueueUpload();
            return transition.IsRunning;
        }

        public bool AdvanceStyle(int slot, StyleTransition transition, double now)
        {
            stylesDirty |= transition.Step(styles.GetRawTextureData<Color>(), slot * StyleWidth, now);
            QueueUpload();
            return transition.IsRunning;
        }

        private void QueueUpload()
        {
            if (stylesDirty || rampsDirty) DirtyPages.Add(this);
        }

        private void WriteTargets(Shape element, int slot, StyleRow row)
        {
            var r = element.RenderCornerRadii;
            var radii = new Color(Mathf.Max(0, r.x), Mathf.Max(0, r.y), Mathf.Max(0, r.z), Mathf.Max(0, r.w));
            var fillGradient = GetGradient(element.RenderFill);
            var sprite = element as SpriteShape;
            bool hasPointer = !sprite && element.RenderPointer.IsVisible;
            int flags = (fillGradient != null ? 4 : 0)
                | (radii.r == radii.g && radii.r == radii.b && radii.r == radii.a ? 8 : 0)
                | (hasPointer ? 16 : 0);
            if (sprite && sprite.UseSpriteColors) flags |= 1 << 16;
            if (!sprite)
            {
                var sides = element.RenderBorderSides;
                row.Set(StyleTransition.BorderSidesEntry, new Color(
                    (sides & ShapeBorderSides.Left) != 0 ? 1 : 0,
                    (sides & ShapeBorderSides.Bottom) != 0 ? 1 : 0,
                    (sides & ShapeBorderSides.Right) != 0 ? 1 : 0,
                    (sides & ShapeBorderSides.Top) != 0 ? 1 : 0));
            }

            // Four bits per stroke: two for pattern, two for motion.
            flags |= EncodeStroke(element.RenderBorderWidth, element.RenderBorderStroke, element.IsPreviewing, row, BorderStrokeEntry) << 5;
            flags |= EncodeStroke(element.RenderOutlineWidth, element.RenderOutlineStroke, element.IsPreviewing, row, OutlineStrokeEntry) << 9;
            if (element.HasLiveBlink)
            {
                flags |= 1 << 13;
                var blink = element.RenderBlink;
                float angle = blink.angle * Mathf.Deg2Rad;
                row.Set(BlinkEntry, new Color(Mathf.Cos(angle), Mathf.Sin(angle), blink.width * .5f, Mathf.Max(0, blink.blur)));
                row.Set(BlinkEntry + 1, ToWorkingColorSpace(blink.color));
                row.Set(BlinkEntry + 2, new Color(element.BlinkEpoch + Mathf.Max(0, blink.initialDelay),
                    Mathf.Max(.01f, blink.duration), Mathf.Max(0, blink.interval), 0));
            }
            flags |= (int)element.RenderFillMode << 14;
            row.Set(StyleTransition.FillAmountEntry, new Color(element.RenderFillAmount, 0, 0, 0));

            int outerCount = WriteShadows(row, OuterShadowStart, element, true, out _);
            int innerCount = WriteShadows(row, InnerShadowStart, element, false, out Vector4 innerReach);
            if (innerCount > 0)
                row.Set(InnerReachEntry, new Color(innerReach.x, innerReach.y, innerReach.z, innerReach.w));

            if (hasPointer)
            {
                var pointer = element.RenderPointer;
                row.Set(PointerEntry, new Color((float)pointer.side, Mathf.Clamp01(pointer.position), pointer.width, pointer.height));
            }
            // Each count fits in three bits. The shader only visits enabled and visible layers.
            int shadowCounts = outerCount | (innerCount << 3);

            row.Set(0, radii);
            row.Set(1, new Color(Mathf.Max(0, element.RenderBorderWidth), Mathf.Max(0, element.RenderOutlineWidth), flags, shadowCounts));
            WritePaint(row, 2, slot, 0, element.RenderFill, element.RenderFillColor, fillGradient);
            WritePaint(row, 5, slot, 1, element.RenderBorder, element.RenderBorderColor, GetGradient(element.RenderBorder));
            WritePaint(row, 8, slot, 2, element.RenderOutline, element.RenderOutlineColor, GetGradient(element.RenderOutline));
        }

        private static int EncodeStroke(float width, PanelStroke stroke, bool preview, StyleRow row, int entry)
        {
            if (width <= 0 && !row.IsTransitionTarget) return 0;
            var motion = stroke.motion == StrokeMotion.March && stroke.pattern == StrokePattern.Solid
                ? StrokeMotion.None
                : stroke.motion;
            if (preview && stroke.speed != 0)
            {
                // Scene view cameras freeze _Time, so the preview moves the phase itself.
                // The tiny speed keeps Pulse active in the shader without visible motion.
                stroke.phase = Mathf.Repeat(stroke.phase + PreviewTime * stroke.speed, 1);
                stroke.speed = 1e-12f;
            }
            int mode = (int)stroke.pattern | ((int)motion << 2);
            if (mode != 0)
                row.Set(entry, new Color(Mathf.Max(.1f, stroke.dashLength), Mathf.Max(0, stroke.gap), stroke.phase, stroke.speed));
            return mode;
        }

        internal static Gradient GetGradient(PanelPaint paint) =>
            paint != null && paint.type != GradientType.Solid ? paint.gradient : null;

        private readonly struct StyleRow
        {
            private readonly PanelAtlas atlas;
            private readonly NativeArray<Color> data;
            private readonly int start;
            private readonly Color[] target;

            public bool IsTransitionTarget => target != null;

            public StyleRow(PanelAtlas atlas, int slot, Color[] target = null)
            {
                this.atlas = atlas;
                data = target == null ? atlas.styles.GetRawTextureData<Color>() : default;
                start = slot * StyleWidth;
                this.target = target;
            }

            public void Set(int entry, Color value)
            {
                if (target != null)
                {
                    target[entry] = value;
                    return;
                }
                int index = start + entry;
                if (data[index].Equals(value)) return;
                var writable = data;
                writable[index] = value;
                atlas.stylesDirty = true;
            }
        }

        private void WritePaint(StyleRow row, int index, int slot, int layer,
            PanelPaint paint, Color tint, Gradient gradient)
        {
            row.Set(index, ToWorkingColorSpace(tint));
            if (gradient == null)
            {
                row.Set(index + 1, Color.clear);
                return;
            }

            float angle = paint.angle * Mathf.Deg2Rad;
            float type = (float)paint.type + (gradient.mode == GradientMode.Fixed ? 8 : 0);
            row.Set(index + 1, new Color(type, Mathf.Cos(angle), Mathf.Sin(angle), paint.offset));
            row.Set(index + 2, new Color(paint.center.x, paint.center.y,
                Mathf.Max(.001f, Mathf.Abs(paint.scale.x)), Mathf.Max(.001f, Mathf.Abs(paint.scale.y))));

            int rampRow = slot * PaintCount + layer;
            var snapshot = rampSnapshots[rampRow];
            if (snapshot != null && snapshot.Equals(gradient)) return;

            var pixels = ramps.GetRawTextureData<Color32>();
            int firstPixel = rampRow * RampWidth;
            bool linearKeys = gradient.colorSpace == ColorSpace.Linear;
            for (int x = 0; x < RampWidth; x++)
            {
                Color value = gradient.Evaluate(x / (RampWidth - 1f));
                // The ramp stores sRGB so the GPU can decode it in linear projects.
                pixels[firstPixel + x] = linearKeys ? value.gamma : value;
            }

            if (snapshot == null) rampSnapshots[rampRow] = snapshot = new Gradient();
            snapshot.SetKeys(gradient.colorKeys, gradient.alphaKeys);
            snapshot.mode = gradient.mode;
            snapshot.colorSpace = gradient.colorSpace;
            rampsDirty = true;
        }

        private int WriteShadows(StyleRow row, int start, Shape element, bool outer, out Vector4 reach)
        {
            int count = 0;
            reach = Vector4.zero;
            int limit = element.RenderShadowCount(outer);
            for (int i = 0; i < limit; i++)
            {
                var layer = element.RenderShadow(outer, i);
                if (!Shape.HasShadow(layer)) continue;
                WriteShadow(row, start + count * 2, layer);
                if (!outer) IncludeInnerReach(ref reach, layer);
                count++;
            }
            return count;
        }

        private static void IncludeInnerReach(ref Vector4 reach, PanelShadow shadow)
        {
            float softnessAndSpread = Mathf.Max(0, shadow.blur) + Mathf.Max(0, shadow.spread);
            // Conservative inset on the left, bottom, right and top of the unshifted body.
            reach.x = Mathf.Max(reach.x, softnessAndSpread + shadow.offset.x);
            reach.y = Mathf.Max(reach.y, softnessAndSpread + shadow.offset.y);
            reach.z = Mathf.Max(reach.z, softnessAndSpread - shadow.offset.x);
            reach.w = Mathf.Max(reach.w, softnessAndSpread - shadow.offset.y);
        }

        private void WriteShadow(StyleRow row, int index, PanelShadow shadow)
        {
            row.Set(index, ToWorkingColorSpace(shadow.color));
            row.Set(index + 1, new Color(shadow.offset.x, shadow.offset.y, Mathf.Max(0, shadow.blur), shadow.spread));
        }

        private static Color ToWorkingColorSpace(Color color) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;

        private static void UploadDirtyPages()
        {
            foreach (var page in DirtyPages)
            {
                if (page.stylesDirty) page.styles.Apply(false, false);
                if (page.rampsDirty) page.ramps.Apply(false, false);
                page.stylesDirty = false;
                page.rampsDirty = false;
            }
            DirtyPages.Clear();
        }

        private static void DestroyResource(UnityEngine.Object resource)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(resource);
            else UnityEngine.Object.DestroyImmediate(resource);
        }
    }
}
