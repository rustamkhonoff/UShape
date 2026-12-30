using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Scripting.APIUpdating;

namespace UShape
{
    public enum ShapeCornerType { Rounded, Chamfer }
    public enum GradientType { Solid, Linear, Radial, Angular, Diamond }
    public enum ShapeFillMode { None, Horizontal, Vertical, Radial }
    [Flags]
    public enum ShapeBorderSides
    {
        None = 0,
        Left = 1,
        Bottom = 2,
        Right = 4,
        Top = 8,
        All = Left | Bottom | Right | Top
    }
    public enum PointerSide { None, Top, Right, Bottom, Left }
    public enum StrokePattern { Solid, Dashed, Dotted }
    public enum StrokeMotion { None, March, Pulse }

    /// <summary>A single uGUI graphic that draws a rounded panel and its effects.</summary>
    [AddComponentMenu("UI/Shape", 10)]
    [MovedFrom(true, "RustamKhonoff.UIElement", "RustamKhonoff.UIElement", "Element")]
    [RequireComponent(typeof(RectTransform), typeof(CanvasRenderer))]
    public class Shape : MaskableGraphic, IShapeStyleTarget
    {
        [SerializeField] private ShapeCornerType cornerType;
        [Tooltip("Top-left, top-right, bottom-right, bottom-left, in local UI units. Chamfer sizes are measured along the edges.")]
        public Vector4 cornerRadii = new Vector4(16, 16, 16, 16);
        public PanelPaint fill = new PanelPaint();
        [SerializeField] private ShapeFillMode fillMode;
        [SerializeField, Range(0, 1)] private float fillAmount = 1f;
        public PanelPointer pointer = new PanelPointer
        {
            side = PointerSide.None,
            position = .5f,
            width = 32,
            height = 16
        };
        [SerializeField] private PanelBlink blink = PanelBlink.Default;
        [Min(0)] public float borderWidth;
        [SerializeField] private ShapeBorderSides borderSides = ShapeBorderSides.All;
        public PanelPaint border = new PanelPaint();
        public PanelStroke borderStroke = PanelStroke.Default;
        [Min(0)] public float outlineWidth;
        public PanelPaint outline = new PanelPaint();
        public PanelStroke outlineStroke = PanelStroke.Default;
        public const int MaxShadowsPerType = 4;

        public PanelShadow outerShadow = new PanelShadow();
        public PanelShadow innerShadow = new PanelShadow();
        [SerializeField] private List<PanelShadow> extraOuterShadows;
        [SerializeField] private List<PanelShadow> extraInnerShadows;
        [SerializeField, Min(0), Tooltip("Seconds to settle near a new style target in Play Mode. Zero applies changes immediately.")]
        private float styleTransitionDuration;

        /// <summary>Seconds to settle to a new continuous style target. Zero disables smoothing.</summary>
        public float StyleTransitionDuration
        {
            get => styleTransitionDuration;
            set
            {
                float duration = Mathf.Max(0, value);
                if (!StyleValue.Set(ref styleTransitionDuration, duration) || !HasTransition) return;
                if (duration == 0) Refresh();
                else QueueStyleUpdate(false);
            }
        }

        [SerializeField, Tooltip("Scale of the drawn shape around its center.")]
        private Vector2 visualScale = Vector2.one;
        [SerializeField, Tooltip("Offset of the drawn shape, in local UI units.")]
        private Vector2 visualOffset;
        private Vector4 renderedTransform;
        private Vector4 targetTransform;
        private bool hasLayerTransform;
        private bool transformMoving;
        private double transformLastTick;
        private double transformEndsAt;
        private float transformDuration;

        /// <summary>Scale of the drawn shape around its center.</summary>
        public Vector2 Scale
        {
            get => visualScale;
            set { if (StyleValue.Set(ref visualScale, value)) OnVisualTransformChanged(); }
        }

        /// <summary>Anchored position of the UI object and its hierarchy.</summary>
        public Vector2 RectPosition
        {
            get => rectTransform.anchoredPosition;
            set => rectTransform.anchoredPosition = value;
        }

        /// <summary>Offset of the drawn shape, in local UI units.</summary>
        public Vector2 VisualOffset
        {
            get => visualOffset;
            set { if (StyleValue.Set(ref visualOffset, value)) OnVisualTransformChanged(); }
        }

        private void OnVisualTransformChanged()
        {
            if (hasLayerTransform || transformMoving) QueueStyleUpdate(false);
            else SetVerticesDirty();
        }

        public Color BaseColor { get => color; set => color = value; }
        public ShapeCornerType CornerType { get => cornerType; set => SetVisual(ref cornerType, value); }
        public Vector4 CornerRadii { get => cornerRadii; set => SetVisual(ref cornerRadii, value); }
        public PanelPaint Fill { get => fill; set => ReplaceStyle(ref fill, value); }
        public ShapeFillMode FillMode { get => fillMode; set => SetVisual(ref fillMode, value); }
        public float FillAmount { get => fillAmount; set => SetVisual(ref fillAmount, Mathf.Clamp01(value)); }
        public float BorderWidth { get => borderWidth; set => SetVisual(ref borderWidth, Mathf.Max(0, value)); }
        public ShapeBorderSides BorderSides
        {
            get => borderSides;
            set => SetVisual(ref borderSides, value & ShapeBorderSides.All);
        }
        public PanelPaint Border { get => border; set => ReplaceStyle(ref border, value); }
        public PanelStroke BorderStroke { get => borderStroke; set => SetVisual(ref borderStroke, value); }
        public float BorderPhase { get => borderStroke.phase; set => SetVisual(ref borderStroke.phase, value); }
        public float OutlineWidth { get => outlineWidth; set => SetVisual(ref outlineWidth, Mathf.Max(0, value), true); }
        public PanelPaint Outline { get => outline; set => ReplaceStyle(ref outline, value); }
        public PanelStroke OutlineStroke { get => outlineStroke; set => SetVisual(ref outlineStroke, value); }
        public float OutlinePhase { get => outlineStroke.phase; set => SetVisual(ref outlineStroke.phase, value); }
        public PanelPointer Pointer { get => pointer; set => SetVisual(ref pointer, value, true); }
        public float PointerPosition { get => pointer.position; set => SetVisual(ref pointer.position, Mathf.Clamp01(value)); }
        public PanelBlink Blink { get => blink; set => SetVisual(ref blink, value); }

        /// <summary>Restarts the Blink clock, including its initial delay.</summary>
        public void RestartBlink()
        {
            blinkEpoch = Time.unscaledTime;
            QueueStyleUpdate(false);
        }
        public PanelShadow OuterShadow { get => outerShadow; set => ReplaceStyle(ref outerShadow, value, true); }
        public PanelShadow InnerShadow { get => innerShadow; set => ReplaceStyle(ref innerShadow, value); }

        public int OuterShadowCount => ShadowCount(extraOuterShadows);
        public int InnerShadowCount => ShadowCount(extraInnerShadows);

        public PanelShadow GetOuterShadow(int index) => GetShadow(outerShadow, extraOuterShadows, index);
        public PanelShadow GetInnerShadow(int index) => GetShadow(innerShadow, extraInnerShadows, index);
        public bool AddOuterShadow(PanelShadow layer) => AddShadow(ref extraOuterShadows, layer, true);
        public bool AddInnerShadow(PanelShadow layer) => AddShadow(ref extraInnerShadows, layer, false);
        public bool RemoveOuterShadow(PanelShadow layer) => RemoveShadow(ref outerShadow, extraOuterShadows, layer, true);
        public bool RemoveInnerShadow(PanelShadow layer) => RemoveShadow(ref innerShadow, extraInnerShadows, layer, false);

        /// <summary>Layers behind outerShadow, listed from front to back.</summary>
        public List<PanelShadow> AdditionalOuterShadows => extraOuterShadows ??= new List<PanelShadow>();

        /// <summary>Layers behind innerShadow, listed from front to back.</summary>
        public List<PanelShadow> AdditionalInnerShadows => extraInnerShadows ??= new List<PanelShadow>();

        private PanelAtlas atlas;
        private int materialVariant;
        private int slot = -1;
        private bool styleDirty = true;
        private bool paddingDirty;
        private bool observersNeedSync = true;
        private List<IPanelStyle> observed;
        private Action<bool> styleChanged;
        private Vector4 meshPadding;
        private bool meshWritesStencil;
        private bool hasWrittenStyle;
        private StyleTransition transition;
        private Vector4 effectPadding;
        private Vector4 pointerPadding;
        private Vector4 heldEffects;
        private Vector4 heldPointer;
        private float blinkEpoch;
        private bool blinkClockRegistered;
        private bool wasBlinkEnabled;
        [SerializeField] private List<ShapeStylePreset> styles;
        internal ShapePressable StylePressable { get; set; }
        // Shared scratch list. Styles resolve on the main thread, one Shape at a time.
        private static readonly List<ShapeStyle> LayerStack = new List<ShapeStyle>();
        private List<StyleLayer> addedStyles;
        private List<StyleCondition> styleConditions;
        private ShapeStyle overrideStyle;
        private ShapeStyle hoveredStyle;
        private ShapeStyle pressedStyle;
        private ShapeStyle resolvedStyle;
        private ShapeStyle activeLayers;
        private bool HasTransition => transition?.IsRunning == true || transformMoving;

        // Keeps what the caller passed, so assets and presets resolve to their current style.
        private readonly struct StyleLayer
        {
            private readonly object source;

            public StyleLayer(object source) => this.source = source;

            public bool Matches(object other) => source is string name
                ? other is string otherName && string.Equals(name, otherName, StringComparison.Ordinal)
                : ReferenceEquals(source, other);

            public ShapeStyle Resolve(Shape shape) => source switch
            {
                ShapeStyle style => style,
                ShapeStyleAsset asset => asset ? asset.Style : null,
                string name => shape.FindPreset(name),
                _ => null
            };
        }

        /// <summary>
        /// Adds a style on top of the previously added ones without changing the base style.
        /// Adding an active style again keeps its place and picks up edits to its fields.
        /// </summary>
        public void AddStyle(ShapeStyle style)
        {
            if (style == null) return;
            Unbind(style);
            AddLayer(style);
        }

        public void AddStyle(ShapeStyleAsset asset)
        {
            if (!asset) return;
            Unbind(asset);
            AddLayer(asset);
        }

        /// <summary>Adds the first preset matching the name. Returns false if absent.</summary>
        public bool AddStyle(string name)
        {
            if (FindPreset(name) == null) return false;
            Unbind(name);
            AddLayer(name);
            return true;
        }

        /// <summary>Removes an added style and its UseStyle condition. Returns false if it had neither.</summary>
        public bool RemoveStyle(ShapeStyle style) => Unbind(style) | RemoveLayer(style);
        public bool RemoveStyle(ShapeStyleAsset asset) => Unbind(asset) | RemoveLayer(asset);
        public bool RemoveStyle(string name) => Unbind(name) | RemoveLayer(name);

        /// <summary>
        /// Adds the style when active is true and removes it otherwise. Does nothing if the state is the same,
        /// so it can be called on every view update.
        /// </summary>
        public void UseStyle(ShapeStyle style, bool active) => SetLayer(style, active);
        public void UseStyle(ShapeStyleAsset asset, bool active) => SetLayer(asset, active && asset);

        /// <summary>Switches the first preset matching the name. Returns false if absent.</summary>
        public bool UseStyle(string name, bool active)
        {
            bool found = FindPreset(name) != null;
            SetLayer(name, active && found);
            return found;
        }

        /// <summary>
        /// Binds the style to a condition checked now and then once per frame while the Shape is enabled.
        /// Bind once: a new condition for the same style replaces the previous one. RemoveStyle unbinds it.
        /// </summary>
        public void UseStyle(ShapeStyle style, Func<bool> condition)
        {
            if (style != null) Bind(style, condition);
        }

        public void UseStyle(ShapeStyleAsset asset, Func<bool> condition)
        {
            if (asset) Bind(asset, condition);
        }

        /// <summary>Binds the first preset matching the name. Returns false if absent.</summary>
        public bool UseStyle(string name, Func<bool> condition)
        {
            if (FindPreset(name) == null) return false;
            Bind(name, condition);
            return true;
        }

        private readonly struct StyleCondition
        {
            public readonly object Source;
            public readonly Func<bool> IsActive;

            public StyleCondition(object source, Func<bool> isActive)
            {
                Source = source;
                IsActive = isActive;
            }
        }

        private void SetLayer(object source, bool active)
        {
            Unbind(source);
            SwitchLayer(source, active);
        }

        private void SwitchLayer(object source, bool active)
        {
            if (source == null || FindLayer(source) >= 0 == active) return;
            if (active) AddLayer(source);
            else RemoveLayer(source);
        }

        private void Bind(object source, Func<bool> condition)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            Unbind(source);
            (styleConditions ??= new List<StyleCondition>()).Add(new StyleCondition(source, condition));
            if (atlas != null) PanelAtlas.WatchConditions(this);
            UpdateCondition(styleConditions.Count - 1);
        }

        private bool Unbind(object source)
        {
            if (source == null || styleConditions == null) return false;
            for (int i = 0; i < styleConditions.Count; i++)
            {
                if (!new StyleLayer(source).Matches(styleConditions[i].Source)) continue;
                styleConditions.RemoveAt(i);
                if (styleConditions.Count == 0) PanelAtlas.UnwatchConditions(this);
                return true;
            }
            return false;
        }

        internal void UpdateStyleConditions()
        {
            // A condition is user code and may rebind styles, so check the list on every step.
            for (int i = 0; i < styleConditions.Count; i++) UpdateCondition(i);
        }

        private void UpdateCondition(int index)
        {
            var condition = styleConditions[index];
            bool active;
            try
            {
                active = condition.IsActive();
            }
            catch (Exception exception)
            {
                // Drop a broken condition instead of logging it every frame.
                Debug.LogException(exception, this);
                SetLayer(condition.Source, false);
                return;
            }
            if (index < styleConditions.Count && ReferenceEquals(styleConditions[index].IsActive, condition.IsActive))
                SwitchLayer(condition.Source, active);
        }

        /// <summary>Removes every added style and condition. OverrideStyle and interaction styles stay.</summary>
        public void ClearStyles()
        {
            styleConditions?.Clear();
            PanelAtlas.UnwatchConditions(this);
            if (addedStyles == null || addedStyles.Count == 0) return;
            addedStyles.Clear();
            OnLayersChanged();
        }

        private void AddLayer(object source)
        {
            addedStyles ??= new List<StyleLayer>();
            if (FindLayer(source) < 0) addedStyles.Add(new StyleLayer(source));
            OnLayersChanged();
        }

        private bool RemoveLayer(object source)
        {
            int index = FindLayer(source);
            if (index < 0) return false;
            addedStyles.RemoveAt(index);
            OnLayersChanged();
            return true;
        }

        private int FindLayer(object source)
        {
            if (source == null || addedStyles == null) return -1;
            for (int i = 0; i < addedStyles.Count; i++)
                if (addedStyles[i].Matches(source)) return i;
            return -1;
        }

        /// <summary>Overrides enabled fields of the base and added styles. Interaction styles take priority.</summary>
        public ShapeStyle OverrideStyle
        {
            get => overrideStyle;
            set
            {
                if (overrideStyle == null && value == null) return;
                overrideStyle = value;
                OnLayersChanged();
            }
        }

        internal void SetInteractionStyles(ShapeStyle hovered, ShapeStyle pressed)
        {
            if (hoveredStyle == null && pressedStyle == null && hovered == null && pressed == null) return;
            hoveredStyle = hovered;
            pressedStyle = pressed;
            OnLayersChanged();
        }

        private void OnLayersChanged()
        {
            observersNeedSync = true;
            QueueStyleUpdate(true);
        }

        private void ResolveLayers()
        {
            var previousTint = RenderTint;
            LayerStack.Clear();
            if (addedStyles != null)
                foreach (var layer in addedStyles) PushLayer(layer.Resolve(this));
            PushLayer(overrideStyle);
            PushLayer(hoveredStyle);
            PushLayer(pressedStyle);
            if (LayerStack.Count == 0)
            {
                activeLayers?.Resolve(LayerStack);
                activeLayers = null;
            }
            else
            {
                resolvedStyle ??= new ShapeStyle();
                resolvedStyle.Resolve(LayerStack);
                activeLayers = resolvedStyle;
                LayerStack.Clear();
            }
            if (!previousTint.Equals(RenderTint)) DirtyStyleGeometry();
        }

        private static void PushLayer(ShapeStyle style)
        {
            if (style != null) LayerStack.Add(style);
        }

        private static T Resolve<T>(ShapeStyleValue<T>? value, T fallback) =>
            value.HasValue ? value.Value.Or(fallback) : fallback;

        private Color RenderTint => Resolve(activeLayers?.baseColor, color);
        internal ShapeCornerType RenderCornerType => Resolve(activeLayers?.cornerType, cornerType);
        internal Vector4 RenderCornerRadii => Resolve(activeLayers?.cornerRadii, cornerRadii);
        internal ShapeFillMode RenderFillMode => Resolve(activeLayers?.fillMode, fillMode);
        internal float RenderFillAmount => Mathf.Clamp01(Resolve(activeLayers?.fillAmount, fillAmount));
        internal float RenderBorderWidth => Mathf.Max(0, Resolve(activeLayers?.borderWidth, borderWidth));
        internal ShapeBorderSides RenderBorderSides => Resolve(activeLayers?.borderSides, borderSides);
        internal PanelStroke RenderBorderStroke => Resolve(activeLayers?.borderStroke, borderStroke);
        internal float RenderOutlineWidth => Mathf.Max(0, Resolve(activeLayers?.outlineWidth, outlineWidth));
        internal PanelStroke RenderOutlineStroke => Resolve(activeLayers?.outlineStroke, outlineStroke);
        internal PanelPointer RenderPointer => Resolve(activeLayers?.pointer, pointer);
        internal PanelBlink RenderBlink => Resolve(activeLayers?.blink, blink);
        internal PanelPaint RenderFill => Resolve(activeLayers?.fill, fill);
        internal PanelPaint RenderBorder => Resolve(activeLayers?.border, border);
        internal PanelPaint RenderOutline => Resolve(activeLayers?.outline, outline);
        internal Color RenderFillColor => Resolve(activeLayers?.fillColor, RenderFill?.color ?? Color.white);
        internal Color RenderBorderColor => Resolve(activeLayers?.borderColor, RenderBorder?.color ?? Color.white);
        internal Color RenderOutlineColor => Resolve(activeLayers?.outlineColor, RenderOutline?.color ?? Color.white);

        private ShapeStyleValue<PanelShadow[]> RenderShadowLayer(bool outer) =>
            activeLayers == null ? default : outer ? activeLayers.outerShadows : activeLayers.innerShadows;

        internal int RenderShadowCount(bool outer)
        {
            var layer = RenderShadowLayer(outer);
            return layer.enabled ? Mathf.Min(layer.value?.Length ?? 0, MaxShadowsPerType)
                : outer ? OuterShadowCount : InnerShadowCount;
        }

        internal PanelShadow RenderShadow(bool outer, int index)
        {
            var layer = RenderShadowLayer(outer);
            return layer.enabled ? layer.value[index] : outer ? GetOuterShadow(index) : GetInnerShadow(index);
        }


        internal float BlinkEpoch => IsPreviewing ? 0 : blinkEpoch;

#if UNITY_EDITOR
        [NonSerialized] private bool previewing;

        /// <summary>Plays effects on the preview clock while the Editor is not in Play Mode.</summary>
        internal bool IsPreviewing => previewing && !Application.isPlaying;

        internal void SetPreview(bool active)
        {
            previewing = active;
            QueueStyleUpdate(false);
        }
#else
        internal bool IsPreviewing => false;
#endif

        internal bool HasLiveBlink => blinkClockRegistered;
        internal PanelAtlas StyleAtlas => atlas;
        internal virtual bool HasRenderableShape => true;

        public override Material defaultMaterial => atlas == null ? base.defaultMaterial
            : atlas.GetMaterial(materialVariant);
        public override Texture mainTexture => atlas != null ? atlas.Ramps : Texture2D.whiteTexture;

        protected override void OnEnable()
        {
            base.OnEnable();
            // Graphic registers CanvasUpdateRegistry before the atlas subscribes to the render event.
            atlas = PanelAtlas.Acquire(out slot);
            if (atlas == null) Debug.LogError("UShape shader was not found in Resources.", this);
            EnsureCanvasChannels();
            blinkEpoch = Time.unscaledTime;
            wasBlinkEnabled = blink.enabled;
            styleDirty = true;
            observersNeedSync = true;
            if (atlas != null) SyncObservedStyles();
            if (atlas != null && styleConditions?.Count > 0) PanelAtlas.WatchConditions(this);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            PanelAtlas.CancelStyle(this);
            PanelAtlas.UnwatchConditions(this);
            if (blinkClockRegistered)
            {
                PanelAtlas.ReleaseBlinkClock();
                blinkClockRegistered = false;
            }
            PanelAtlas.StopTransition(this);
            transition?.Cancel();
            transformMoving = hasLayerTransform = false;
            hasWrittenStyle = false;
            if (observed != null)
            {
                foreach (var style in observed) style.Changed -= styleChanged;
                observed.Clear();
            }
            atlas?.Release(slot);
            atlas = null;
            materialVariant = 0;
            slot = -1;
            paddingDirty = false;
        }

        protected override void OnCanvasHierarchyChanged()
        {
            base.OnCanvasHierarchyChanged();
            if (isActiveAndEnabled) EnsureCanvasChannels();
        }

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            if (isActiveAndEnabled) EnsureCanvasChannels();
        }

        private void EnsureCanvasChannels()
        {
            var target = canvas;
            if (target && (target.additionalShaderChannels & AdditionalCanvasShaderChannels.TexCoord1) == 0)
                target.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
        }

        /// <summary>Sets the same radius on all four corners.</summary>
        public void SetCornerRadius(float radius) => CornerRadii = Vector4.one * Mathf.Max(0, radius);

        /// <summary>Applies the enabled overrides using this Shape's style transition.</summary>
        public void Apply(ShapeStyle style)
        {
            style?.ApplyTo(this);
        }

        public void Apply(ShapeStyleAsset asset)
        {
            if (asset) Apply(asset.Style);
        }

        /// <summary>Presets available by name on this Shape.</summary>
        public List<ShapeStylePreset> Styles => styles ??= new List<ShapeStylePreset>();

        /// <summary>Applies the first preset matching the name. Returns false if absent.</summary>
        public bool Apply(string name)
        {
            var style = FindPreset(name);
            if (style == null) return false;
            Apply(style);
            return true;
        }

        private ShapeStyle FindPreset(string name)
        {
            if (string.IsNullOrEmpty(name) || styles == null) return null;
            foreach (var preset in styles)
                if (preset != null && string.Equals(preset.name, name, StringComparison.Ordinal))
                    return preset.Value;
            return null;
        }

        internal void ApplyShadowStack(PanelShadow[] source, bool outer)
        {
            ref PanelShadow first = ref (outer ? ref outerShadow : ref innerShadow);
            ref List<PanelShadow> extra = ref (outer ? ref extraOuterShadows : ref extraInnerShadows);
            int count = Mathf.Min(source?.Length ?? 0, MaxShadowsPerType);
            if (first == null)
            {
                first = new PanelShadow();
                observersNeedSync = true;
                QueueStyleUpdate(outer);
            }
            CopyShadow(first, count > 0 ? source[0] : null);

            int extraCount = Mathf.Max(0, count - 1);
            if ((extra?.Count ?? 0) > extraCount)
            {
                extra.RemoveRange(extraCount, extra.Count - extraCount);
                observersNeedSync = true;
                QueueStyleUpdate(outer);
            }
            for (int i = 0; i < extraCount; i++)
            {
                extra ??= new List<PanelShadow>(extraCount);
                if (i == extra.Count || extra[i] == null)
                {
                    var layer = new PanelShadow();
                    if (i == extra.Count) extra.Add(layer);
                    else extra[i] = layer;
                    observersNeedSync = true;
                    QueueStyleUpdate(outer);
                }
                CopyShadow(extra[i], source[i + 1]);
            }
        }

        private static void CopyShadow(PanelShadow destination, PanelShadow source)
        {
            destination.Enabled = source?.Enabled ?? false;
            if (source == null) return;
            destination.Color = source.Color;
            destination.Offset = source.Offset;
            destination.Blur = source.Blur;
            destination.Spread = source.Spread;
        }

        internal static bool HasShadow(PanelShadow shadow) =>
            shadow != null && shadow.enabled && shadow.color.a > 0;

        private static int ShadowCount(List<PanelShadow> extra) =>
            1 + Mathf.Min(extra?.Count ?? 0, MaxShadowsPerType - 1);

        private static PanelShadow GetShadow(PanelShadow first, List<PanelShadow> extra, int index)
        {
            if ((uint)index >= (uint)ShadowCount(extra)) throw new ArgumentOutOfRangeException(nameof(index));
            return index == 0 ? first : extra[index - 1];
        }

        private bool AddShadow(ref List<PanelShadow> extra, PanelShadow layer, bool affectsPadding)
        {
            if (layer == null || ShadowCount(extra) >= MaxShadowsPerType) return false;
            (extra ??= new List<PanelShadow>()).Add(layer);
            observersNeedSync = true;
            QueueStyleUpdate(affectsPadding);
            return true;
        }

        private bool RemoveShadow(ref PanelShadow first, List<PanelShadow> extra, PanelShadow layer, bool affectsPadding)
        {
            if (layer == null) return false;
            if (ReferenceEquals(first, layer))
            {
                if (extra != null && extra.Count > 0)
                {
                    first = extra[0];
                    extra.RemoveAt(0);
                }
                else
                {
                    first = new PanelShadow();
                }
            }
            else if (extra == null || !extra.Remove(layer))
            {
                return false;
            }

            observersNeedSync = true;
            QueueStyleUpdate(affectsPadding);
            return true;
        }

        private protected void SetVisual<T>(ref T field, T value, bool affectsPadding = false)
        {
            if (StyleValue.Set(ref field, value)) QueueStyleUpdate(affectsPadding);
        }

        private void ReplaceStyle<T>(ref T field, T value, bool affectsPadding = false) where T : class, IPanelStyle
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            observersNeedSync = true;
            QueueStyleUpdate(affectsPadding);
        }

        private void QueueStyleUpdate(bool affectsPadding)
        {
            styleDirty = true;
            paddingDirty |= affectsPadding;
            if (atlas != null) PanelAtlas.QueueStyle(this);
        }

        /// <summary>Applies the target style immediately, including edits to legacy fields.</summary>
        public void Refresh()
        {
            styleDirty = true;
            paddingDirty = true;
            observersNeedSync = true;
            if (atlas == null) return;

            WriteStyle(false, 0d);
            ApplyPaddingUpdate();
        }

        internal void FlushStyleUpdates(double now)
        {
            if (atlas == null) return;
            if (styleDirty) WriteStyle(true, now);
            ApplyPaddingUpdate();
        }

        internal void AdvanceStyleTransition(double now)
        {
            if (atlas == null || !HasTransition)
            {
                PanelAtlas.StopTransition(this);
                return;
            }

            if (styleTransitionDuration <= 0 || !Application.isPlaying)
            {
                Refresh();
                return;
            }

            if (transition?.IsRunning == true && !atlas.AdvanceStyle(slot, transition, now))
            {
                atlas.WriteStyle(slot, this);
                paddingDirty = true;
                ApplyPaddingUpdate();
            }

            if (transformMoving && now > transformLastTick)
            {
                if (now >= transformEndsAt)
                {
                    renderedTransform = targetTransform;
                    transformMoving = false;
                }
                else
                {
                    float weight = 1f - Mathf.Exp(-StyleTransition.SettleRate * (float)(now - transformLastTick) / transformDuration);
                    renderedTransform = Vector4.LerpUnclamped(renderedTransform, targetTransform, weight);
                }
                transformLastTick = now;
                DirtyStyleGeometry();
            }

            if (!HasTransition) PanelAtlas.StopTransition(this);
        }

        private Vector4 BaseTransform => new Vector4(visualScale.x, visualScale.y, visualOffset.x, visualOffset.y);

        private void ResolveTransform(bool canTransition, double now, Vector4 previous)
        {
            bool hadLayer = hasLayerTransform;
            hasLayerTransform = activeLayers != null && (activeLayers.visualScale.enabled || activeLayers.visualOffset.enabled);
            var scale = Resolve(activeLayers?.visualScale, visualScale);
            var offset = Resolve(activeLayers?.visualOffset, visualOffset);
            var desired = new Vector4(scale.x, scale.y, offset.x, offset.y);
            if (canTransition && (hadLayer || hasLayerTransform || transformMoving) && !previous.Equals(desired))
            {
                if (!transformMoving || !targetTransform.Equals(desired) || transformDuration != styleTransitionDuration)
                {
                    renderedTransform = previous;
                    transformLastTick = now;
                    transformEndsAt = now + styleTransitionDuration;
                    transformDuration = styleTransitionDuration;
                }
                targetTransform = desired;
                transformMoving = true;
            }
            else
            {
                transformMoving = false;
                renderedTransform = targetTransform = desired;
                if (!previous.Equals(desired)) DirtyStyleGeometry();
            }
        }

        private void DirtyStyleGeometry()
        {
            if (!CanvasUpdateRegistry.IsRebuildingGraphics()) SetVerticesDirty();
        }

        private void ApplyPaddingUpdate()
        {
            if (!paddingDirty) return;
            paddingDirty = false;
            if (!meshPadding.Equals(GetRenderPadding())) SetVerticesDirty();
        }

        private void WriteStyle(bool allowTransition, double now)
        {
            var previousTransform = hasLayerTransform || transformMoving ? renderedTransform : BaseTransform;
            ResolveLayers();
            SyncBlinkClock();
            if (observersNeedSync) SyncObservedStyles();
            var nextEffects = paddingDirty || !hasWrittenStyle ? GetEffectPadding() : effectPadding;
            var nextPointer = paddingDirty || !hasWrittenStyle ? GetPointerPadding() : pointerPadding;
            bool wasRunning = transition?.IsRunning == true;
            bool canTransition = allowTransition && hasWrittenStyle && styleTransitionDuration > 0 && Application.isPlaying;
            ResolveTransform(canTransition, now, previousTransform);
            if (canTransition)
            {
                transition ??= new StyleTransition();
                if (atlas.RetargetStyle(slot, this, transition, now, styleTransitionDuration))
                {
                    // Reserve both endpoint extents. Shrinking can wait until the tween ends.
                    heldEffects = MaxPadding(wasRunning ? heldEffects : effectPadding, nextEffects);
                    heldPointer = MaxPadding(wasRunning ? heldPointer : pointerPadding, nextPointer);
                }
                else
                {
                    paddingDirty |= wasRunning;
                }
            }
            else
            {
                if (wasRunning)
                {
                    transition.Cancel();
                    paddingDirty = true;
                }
                atlas.WriteStyle(slot, this);
            }

            if (HasTransition) PanelAtlas.TrackTransition(this);
            else PanelAtlas.StopTransition(this);

            effectPadding = nextEffects;
            pointerPadding = nextPointer;
            hasWrittenStyle = true;
            styleDirty = false;

            int variant = 0;
            if (!(this is SpriteShape))
            {
                if (PanelAtlas.GetGradient(RenderFill) != null) variant |= PanelAtlas.GradientVariant;
                if (RenderCornerType == ShapeCornerType.Chamfer) variant |= PanelAtlas.ChamferVariant;
            }
            if (materialVariant == variant) return;
            materialVariant = variant;
            if (CanvasUpdateRegistry.IsRebuildingGraphics()) base.UpdateMaterial();
            else SetMaterialDirty();
        }

        private void SyncBlinkClock()
        {
            var blink = RenderBlink;
            if (wasBlinkEnabled != blink.enabled)
            {
                wasBlinkEnabled = blink.enabled;
                blinkEpoch = Time.unscaledTime;
            }

            bool needsClock = (Application.isPlaying || IsPreviewing) && blink.IsVisible;
            if (blinkClockRegistered == needsClock) return;
            blinkClockRegistered = needsClock;
            if (needsClock) PanelAtlas.AcquireBlinkClock();
            else PanelAtlas.ReleaseBlinkClock();
        }

        private Vector4 GetRenderPadding() => transition?.IsRunning == true
            ? heldEffects + heldPointer
            : effectPadding + pointerPadding;

        private static Vector4 MaxPadding(Vector4 a, Vector4 b) =>
            new Vector4(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y), Mathf.Max(a.z, b.z), Mathf.Max(a.w, b.w));

        private void SyncObservedStyles()
        {
            observersNeedSync = false;
            observed ??= new List<IPanelStyle>(5);
            styleChanged ??= QueueStyleUpdate;
            for (int i = observed.Count - 1; i >= 0; i--)
            {
                var style = observed[i];
                if (UsesStyle(style)) continue;
                style.Changed -= styleChanged;
                observed.RemoveAt(i);
            }

            Observe(RenderFill);
            Observe(RenderBorder);
            Observe(RenderOutline);
            for (int i = 0; i < RenderShadowCount(true); i++) Observe(RenderShadow(true, i));
            for (int i = 0; i < RenderShadowCount(false); i++) Observe(RenderShadow(false, i));
        }

        private bool UsesStyle(IPanelStyle style) =>
            ReferenceEquals(style, RenderFill) || ReferenceEquals(style, RenderBorder) ||
            ReferenceEquals(style, RenderOutline) || UsesShadow(style, true) || UsesShadow(style, false);

        private bool UsesShadow(IPanelStyle style, bool outer)
        {
            int count = RenderShadowCount(outer);
            for (int i = 0; i < count; i++)
                if (ReferenceEquals(style, RenderShadow(outer, i))) return true;
            return false;
        }

        private void Observe(IPanelStyle style)
        {
            if (style == null || observed.Contains(style)) return;
            style.Changed += styleChanged;
            observed.Add(style);
        }

        protected override void OnDidApplyAnimationProperties()
        {
            base.OnDidApplyAnimationProperties();
            Refresh();
        }

        private Vector4 GetPointerPadding()
        {
            var shape = Vector4.zero;
            var pointer = RenderPointer;
            if (this is SpriteShape || !pointer.IsVisible) return shape;

            switch (pointer.side)
            {
                case PointerSide.Left: shape.x = pointer.height; break;
                case PointerSide.Right: shape.y = pointer.height; break;
                case PointerSide.Bottom: shape.z = pointer.height; break;
                case PointerSide.Top: shape.w = pointer.height; break;
            }
            return shape;
        }

        private Vector4 GetEffectPadding()
        {
            float outline = RenderOutlineWidth + 2;
            var padding = Vector4.one * outline;
            int count = RenderShadowCount(true);
            for (int i = 0; i < count; i++) ExpandForShadow(ref padding, RenderShadow(true, i));
            return padding;
        }

        private static void ExpandForShadow(ref Vector4 padding, PanelShadow layer)
        {
            if (!HasShadow(layer)) return;

            float shadow = layer.spread + Mathf.Max(0, layer.blur) + 2;
            Vector2 offset = layer.offset;
            padding.x = Mathf.Max(padding.x, shadow - offset.x);
            padding.y = Mathf.Max(padding.y, shadow + offset.x);
            padding.z = Mathf.Max(padding.z, shadow - offset.y);
            padding.w = Mathf.Max(padding.w, shadow + offset.y);
        }

        private bool WritesStencil => isMaskingGraphic && atlas != null && material.shader == atlas.Material.shader;

        protected override void UpdateMaterial()
        {
            // uGUI Mask toggles material dirtiness without requesting a mesh rebuild.
            if (meshWritesStencil != WritesStencil) UpdateGeometry();
            base.UpdateMaterial();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            meshWritesStencil = WritesStencil;
            if (atlas == null || !HasRenderableShape) return;
            if (styleDirty) WriteStyle(true, Time.unscaledTimeAsDouble);

            Rect r = GetPixelAdjustedRect();
            if (r.width <= 0 || r.height <= 0) return;
            meshPadding = GetRenderPadding();
            paddingDirty = false;
            var instance = new Vector4(slot, r.width * .5f, r.height * .5f, meshWritesStencil ? 1 : 0);
            float left = -instance.y - meshPadding.x;
            float right = instance.y + meshPadding.y;
            float bottom = -instance.z - meshPadding.z;
            float top = instance.z + meshPadding.w;
            var transform = hasLayerTransform || transformMoving ? renderedTransform : BaseTransform;
            Vector2 origin = r.center + new Vector2(transform.z, transform.w);
            Vector2 scale = new Vector2(transform.x, transform.y);
            var tint = RenderTint;
            AddVertex(vh, new Vector2(left, bottom), origin, scale, instance, tint);
            AddVertex(vh, new Vector2(left, top), origin, scale, instance, tint);
            AddVertex(vh, new Vector2(right, top), origin, scale, instance, tint);
            AddVertex(vh, new Vector2(right, bottom), origin, scale, instance, tint);
            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
            if (meshWritesStencil)
            {
                // Back faces write the silhouette, front faces draw the full style.
                vh.AddTriangle(0, 2, 1);
                vh.AddTriangle(2, 0, 3);
            }
        }

        private static void AddVertex(VertexHelper vh, Vector2 local, Vector2 origin, Vector2 scale, Vector4 instance, Color tint)
        {
            UIVertex vertex = UIVertex.simpleVert;
            vertex.position = origin + Vector2.Scale(local, scale);
            vertex.color = tint;
            vertex.uv0 = local;
            vertex.uv1 = instance;
            vh.AddVert(vertex);
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            styleDirty = true;
            paddingDirty = true;
            observersNeedSync = true;
            base.OnValidate();
        }
#endif
    }
}
