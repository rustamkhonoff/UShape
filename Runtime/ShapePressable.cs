using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UShape
{
    [DisallowMultipleComponent]
    [AddComponentMenu("UI/Shape Pressable")]
    public sealed class ShapePressable : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler, ICancelHandler
    {
        [Tooltip("Defaults to the Shape on this GameObject.")]
        public Shape target;
        public ShapeStyle hovered = new ShapeStyle();
        public ShapeStyleAsset hoveredAsset;
        public ShapeStyleValue<Vector2> hoveredRectOffset;
        [Tooltip("Unset fields inherit Hovered.")]
        public ShapeStyle pressed = new ShapeStyle();
        public ShapeStyleAsset pressedAsset;
        public ShapeStyleValue<Vector2> pressedRectOffset;

        private ShapeStyle HoverStyle => hoveredAsset ? hoveredAsset.Style : hovered;
        private ShapeStyle PressStyle => pressedAsset ? pressedAsset.Style : pressed;

        private Selectable selectable;
        private Shape activeTarget;
        private ShapeStyle normal;
        private int? pressedPointer;
        private bool inside;
        private Shape animatedShape;
        private Coroutine motion;
        private Vector2 currentScale, goalScale;
        private Vector2 currentVisualOffset, goalVisualOffset;
        private Vector2 currentRectOffset, goalRectOffset;
        private Vector2 rectBasePosition;
        private bool hasRectBase;
        private bool restoringTransform;
        private float motionDuration;
        private double finishAt;

        private void OnEnable()
        {
            if (!target) TryGetComponent(out target);
            TryGetComponent(out selectable);
        }

        private void OnDisable()
        {
            ResetInteraction();
            ClearTransform();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (pressedPointer.HasValue && pressedPointer != eventData.pointerId) return;
            inside = true;
            Apply();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (pressedPointer.HasValue && pressedPointer != eventData.pointerId) return;
            inside = false;
            Apply();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || pressedPointer.HasValue || !CanInteract()) return;
            pressedPointer = eventData.pointerId;
            inside = true;
            Apply();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || pressedPointer != eventData.pointerId) return;
            pressedPointer = null;
            Apply();
        }

        public void OnCancel(BaseEventData eventData) => ResetInteraction();

        private bool CanInteract() => isActiveAndEnabled && (!selectable || selectable.IsActive() && selectable.IsInteractable());

        private void Apply()
        {
            bool interacting = inside && target && CanInteract();
            if (activeTarget != target || !interacting) Restore();
            if (interacting && !activeTarget)
            {
                activeTarget = target;
                var previous = activeTarget.StylePressable;
                if (previous && previous != this)
                {
                    previous.ResetInteraction();
                    previous.ClearTransform();
                }
                activeTarget.StylePressable = this;
            }
            ApplyTransform(interacting);
            if (interacting) ApplyOverrides(activeTarget);
        }

        internal void ApplyBaseStyle(Shape shape, ShapeStyle style)
        {
            if (activeTarget != shape)
            {
                style.ApplyTo(shape);
                return;
            }

            normal?.RestoreOverrides(shape);
            var previousScale = shape.Scale;
            var previousOffset = shape.VisualOffset;
            style.ApplyTo(shape);
            bool interacting = inside && CanInteract();
            if (interacting) ApplyOverrides(shape);
            if (animatedShape == shape)
            {
                if (HoverStyle?.visualScale.enabled == true || PressStyle?.visualScale.enabled == true)
                    currentScale += previousScale - shape.Scale;
                if (HoverStyle?.visualOffset.enabled == true || PressStyle?.visualOffset.enabled == true)
                    currentVisualOffset += previousOffset - shape.VisualOffset;
                shape.SetPressTransform(currentScale, currentVisualOffset);
            }
            ApplyTransform(interacting);
        }

        private void ApplyOverrides(Shape shape)
        {
            normal ??= new ShapeStyle();
            normal.RestoreOverrides(shape);
            var hover = HoverStyle;
            var press = pressedPointer.HasValue ? PressStyle : null;
            hover?.CaptureOverrides(shape, normal);
            press?.CaptureOverrides(shape, normal);
            hover?.ApplyTo(shape, false);
            press?.ApplyTo(shape, false);
        }

        private void ResetInteraction()
        {
            pressedPointer = null;
            inside = false;
            Restore();
            if (isActiveAndEnabled) ApplyTransform(false);
        }

        private void ApplyTransform(bool interacting)
        {
            if (!ReferenceEquals(animatedShape, null) && (!animatedShape || animatedShape != target))
                ClearTransform();
            var hover = HoverStyle;
            var pressedStyle = PressStyle;
            if (!animatedShape)
            {
                if (!interacting || !target) return;
                if (!(hover?.visualScale.enabled ?? false) && !(pressedStyle?.visualScale.enabled ?? false) &&
                    !(hover?.visualOffset.enabled ?? false) && !(pressedStyle?.visualOffset.enabled ?? false) &&
                    !hoveredRectOffset.enabled && !pressedRectOffset.enabled) return;
                animatedShape = target;
            }

            restoringTransform = !interacting;
            bool press = interacting && pressedPointer.HasValue;
            var scale = animatedShape.Scale;
            var offset = animatedShape.VisualOffset;
            goalScale = Resolve(hover?.visualScale ?? default, pressedStyle?.visualScale ?? default, scale, interacting, press) - scale;
            goalVisualOffset = Resolve(hover?.visualOffset ?? default, pressedStyle?.visualOffset ?? default, offset, interacting, press) - offset;
            goalRectOffset = Resolve(hoveredRectOffset, pressedRectOffset, Vector2.zero, interacting, press);
            if (!hasRectBase && !goalRectOffset.Equals(Vector2.zero))
            {
                // Snapshot before the coroutine yields or layout changes.
                rectBasePosition = animatedShape.RectPosition;
                hasRectBase = true;
            }
            motionDuration = animatedShape.StyleTransitionDuration;
            if (motionDuration <= 0f || (currentScale.Equals(goalScale) &&
                currentVisualOffset.Equals(goalVisualOffset) && currentRectOffset.Equals(goalRectOffset)))
            {
                if (motion != null) StopCoroutine(motion);
                motion = null;
                ApplyGoal();
                return;
            }

            finishAt = Time.unscaledTimeAsDouble + motionDuration;
            if (motion == null) motion = StartCoroutine(AnimateTransform());
        }

        private static Vector2 Resolve(ShapeStyleValue<Vector2> hover, ShapeStyleValue<Vector2> press,
            Vector2 normal, bool isHovered, bool isPressed) =>
            isPressed && press.enabled ? press.value : isHovered && hover.enabled ? hover.value : normal;

        private IEnumerator AnimateTransform()
        {
            while (animatedShape)
            {
                yield return null;
                if (!animatedShape || Time.unscaledTimeAsDouble >= finishAt) break;
                float step = 1f - Mathf.Exp(-4.60517f * Time.unscaledDeltaTime / motionDuration);
                currentScale = Vector2.LerpUnclamped(currentScale, goalScale, step);
                currentVisualOffset = Vector2.LerpUnclamped(currentVisualOffset, goalVisualOffset, step);
                animatedShape.SetPressTransform(currentScale, currentVisualOffset);
                if (hasRectBase)
                    ApplyRectOffset(Vector2.LerpUnclamped(currentRectOffset, goalRectOffset, step));
            }
            motion = null;
            ApplyGoal();
        }

        private void ApplyGoal()
        {
            if (!animatedShape)
            {
                ClearTransform();
                return;
            }
            currentScale = goalScale;
            currentVisualOffset = goalVisualOffset;
            animatedShape.SetPressTransform(currentScale, currentVisualOffset);
            if (hasRectBase)
            {
                ApplyRectOffset(goalRectOffset);
                hasRectBase = !goalRectOffset.Equals(Vector2.zero);
            }
            if (restoringTransform) animatedShape = null;
        }

        private void ApplyRectOffset(Vector2 offset)
        {
            currentRectOffset = offset;
            animatedShape.RectPosition = rectBasePosition + offset;
        }

        private void ClearTransform()
        {
            if (motion != null) StopCoroutine(motion);
            motion = null;
            if (animatedShape)
            {
                animatedShape.SetPressTransform(Vector2.zero, Vector2.zero);
                if (hasRectBase) ApplyRectOffset(Vector2.zero);
            }
            hasRectBase = false;
            animatedShape = null;
            currentScale = Vector2.zero;
            currentVisualOffset = currentRectOffset = Vector2.zero;
        }

        private void Restore()
        {
            if (activeTarget)
            {
                normal?.RestoreOverrides(activeTarget);
                if (activeTarget.StylePressable == this) activeTarget.StylePressable = null;
            }
            activeTarget = null;
        }
    }
}
