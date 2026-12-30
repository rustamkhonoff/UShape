using System;
using UnityEditor;
using UnityEngine;

namespace UShape
{
    internal readonly struct ShapeStyleGUI
    {
        public static readonly string[] Tabs = { "Appearance", "Edges", "Shadows", "Transform", "Effects" };
        private static readonly GUIContent BaseColor = new GUIContent("Base Color", "Multiplies all layers and effects.");
        private static readonly GUIContent AllCorners = new GUIContent("All Corners", "Set the same radius on all four corners.");
        private static readonly GUIContent TopLeft = new GUIContent("Top Left");
        private static readonly GUIContent TopRight = new GUIContent("Top Right");
        private static readonly GUIContent BottomRight = new GUIContent("Bottom Right");
        private static readonly GUIContent BottomLeft = new GUIContent("Bottom Left");
        private static readonly GUIContent ScaleLabel = new GUIContent("Visual Scale", "Scale of the drawn shape around its center.");
        private static readonly GUIContent OffsetLabel = new GUIContent("Visual Offset", "Offset of the drawn shape, in local UI units.");
        private readonly SerializedObject serialized;
        private readonly SerializedProperty root;
        private readonly bool overrides;
        private readonly bool sprite;

        public ShapeStyleGUI(SerializedObject serialized, bool sprite)
        {
            this.serialized = serialized;
            root = null;
            overrides = false;
            this.sprite = sprite;
        }

        public ShapeStyleGUI(SerializedProperty root, bool sprite)
        {
            serialized = root.serializedObject;
            this.root = root;
            overrides = true;
            this.sprite = sprite;
        }

        private SerializedProperty Find(string name) =>
            overrides ? root.FindPropertyRelative(name) : serialized.FindProperty(name);

        public void Draw(int tab)
        {
            switch (tab)
            {
                case 0:
                    DrawField(overrides ? "baseColor" : "m_Color", BaseColor);
                    DrawSection("Fill");
                    DrawBlock("fill", "Fill Paint", DrawPaint);
                    if (overrides) DrawField("fillColor", "Color Override");
                    var mode = Find("fillMode");
                    DrawField("fillMode", "Fill Mode");
                    var value = overrides ? mode.FindPropertyRelative("value") : mode;
                    if (overrides || value.hasMultipleDifferentValues || value.intValue != (int)ShapeFillMode.None)
                        DrawField("fillAmount", "Fill Amount");
                    break;
                case 1:
                    if (!sprite)
                    {
                        DrawSection("Corners");
                        var type = Find("cornerType");
                        DrawField("cornerType", "Corner Type");
                        var cornerValue = overrides ? type.FindPropertyRelative("value") : type;
                        string label = overrides || cornerValue.hasMultipleDifferentValues ? "Corner Size"
                            : cornerValue.intValue == (int)ShapeCornerType.Chamfer ? "Chamfer Size" : "Corner Radius";
                        DrawBlock("cornerRadii", label, DrawCornerRadius);
                    }
                    DrawStroke("Border", "borderWidth", "border", "borderStroke");
                    DrawStroke("Outline", "outlineWidth", "outline", "outlineStroke");
                    break;
                case 2:
                    if (overrides)
                    {
                        DrawBlock("outerShadows", "Outer Shadows", static list => DrawShadowStack("Outer Shadows", null, list));
                        DrawBlock("innerShadows", "Inner Shadows", static list => DrawShadowStack("Inner Shadows", null, list));
                    }
                    else
                    {
                        DrawShadowStack("Outer Shadows", Find("outerShadow"), Find("extraOuterShadows"));
                        DrawShadowStack("Inner Shadows", Find("innerShadow"), Find("extraInnerShadows"));
                    }
                    break;
                case 3:
                    DrawField("visualScale", ScaleLabel);
                    DrawField("visualOffset", OffsetLabel);
                    break;
                case 4:
                    DrawSection("Blink");
                    DrawBlock("blink", "Blink", DrawBlink);
                    if (!sprite)
                    {
                        DrawSection("Pointer");
                        DrawBlock("pointer", "Pointer", DrawPointer);
                    }
                    break;
            }
        }

        private void DrawField(string name, string label) => DrawField(name, new GUIContent(label));
        private void DrawField(string name, GUIContent label) => EditorGUILayout.PropertyField(Find(name), label, true);

        private void DrawBlock(string name, string label, Action<SerializedProperty> draw)
        {
            var property = Find(name);
            if (!overrides)
            {
                draw(property);
                return;
            }

            var enabled = property.FindPropertyRelative("enabled");
            EditorGUILayout.PropertyField(enabled, new GUIContent("Override " + label));
            if (!enabled.boolValue && !enabled.hasMultipleDifferentValues) return;
            using var indent = new EditorGUI.IndentLevelScope();
            draw(property.FindPropertyRelative("value"));
        }

        internal static void DrawSection(string label)
        {
            EditorGUILayout.Space(4);
            var heading = EditorGUILayout.GetControlRect(false, 22);
            var line = new Rect(heading.x, heading.yMax - 1, heading.width, 1);
            Color divider = EditorGUIUtility.isProSkin ? new Color(1, 1, 1, .10f) : new Color(0, 0, 0, .13f);
            EditorGUI.DrawRect(line, divider);
            EditorGUI.LabelField(heading, label, EditorStyles.boldLabel);
            EditorGUILayout.Space(4);
        }

        private static void DrawCornerRadius(SerializedProperty radii)
        {
            var value = radii.vector4Value;
            bool mixed = radii.hasMultipleDifferentValues || value.x != value.y || value.x != value.z || value.x != value.w;
            var field = EditorGUILayout.GetControlRect();
            EditorGUI.BeginProperty(field, AllCorners, radii);
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            float common = EditorGUI.FloatField(field, AllCorners, value.x);
            if (EditorGUI.EndChangeCheck()) radii.vector4Value = Vector4.one * Mathf.Max(0, common);
            EditorGUI.showMixedValue = previousMixed;
            EditorGUI.EndProperty();

            using (new EditorGUI.IndentLevelScope())
            {
                DrawRadius(radii.FindPropertyRelative("x"), TopLeft);
                DrawRadius(radii.FindPropertyRelative("y"), TopRight);
                DrawRadius(radii.FindPropertyRelative("z"), BottomRight);
                DrawRadius(radii.FindPropertyRelative("w"), BottomLeft);
            }
        }

        private static void DrawBlink(SerializedProperty blink)
        {
            var enabled = blink.FindPropertyRelative("enabled");
            EditorGUILayout.PropertyField(enabled);
            if (enabled.boolValue || enabled.hasMultipleDifferentValues)
            {
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("width"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("blur"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("color"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("angle"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("duration"), new GUIContent("Duration (s)"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("interval"), new GUIContent("Pause (s)"));
                EditorGUILayout.PropertyField(blink.FindPropertyRelative("initialDelay"), new GUIContent("Initial Delay (s)"));
            }

        }

        private static void DrawPointer(SerializedProperty pointer)
        {
            var side = pointer.FindPropertyRelative("side");
            EditorGUILayout.PropertyField(side);
            if (!side.hasMultipleDifferentValues && side.enumValueIndex == (int)PointerSide.None) return;
            EditorGUILayout.PropertyField(pointer.FindPropertyRelative("position"));
            EditorGUILayout.PropertyField(pointer.FindPropertyRelative("width"));
            EditorGUILayout.PropertyField(pointer.FindPropertyRelative("height"));
        }

        private static void DrawRadius(SerializedProperty radius, GUIContent label)
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(radius, label);
            if (EditorGUI.EndChangeCheck() && radius.floatValue < 0) radius.floatValue = 0;
        }

        private void DrawStroke(string label, string widthProperty, string paintProperty, string strokeProperty)
        {
            DrawSection(label);
            DrawField(widthProperty, "Width");
            if (widthProperty == "borderWidth" && !sprite) DrawField("borderSides", "Sides");
            DrawBlock(paintProperty, label + " Paint", DrawPaint);
            if (overrides) DrawField(paintProperty + "Color", "Color Override");
            if (!sprite) DrawBlock(strokeProperty, label + " Pattern", DrawStrokePattern);
        }

        private static void DrawStrokePattern(SerializedProperty stroke)
        {
            var pattern = stroke.FindPropertyRelative("pattern");
            var motion = stroke.FindPropertyRelative("motion");
            EditorGUILayout.Space(3);
            EditorGUILayout.PropertyField(pattern);
            EditorGUILayout.PropertyField(motion, new GUIContent("Animation", "March advances the pattern. Pulse fades the stroke in and out."));
            bool mixedPattern = pattern.hasMultipleDifferentValues;
            bool patterned = mixedPattern || pattern.enumValueIndex != (int)StrokePattern.Solid;
            bool animated = motion.hasMultipleDifferentValues || motion.enumValueIndex != (int)StrokeMotion.None;
            if (mixedPattern || pattern.enumValueIndex == (int)StrokePattern.Dashed)
                EditorGUILayout.PropertyField(stroke.FindPropertyRelative("dashLength"));
            if (patterned) EditorGUILayout.PropertyField(stroke.FindPropertyRelative("gap"));
            if (patterned || animated) EditorGUILayout.PropertyField(stroke.FindPropertyRelative("phase"));
            if (animated) EditorGUILayout.PropertyField(stroke.FindPropertyRelative("speed"));
            if (!patterned && !motion.hasMultipleDifferentValues && motion.enumValueIndex == (int)StrokeMotion.March)
                EditorGUILayout.HelpBox("March needs a dashed or dotted pattern.", MessageType.None);
        }

        private static void DrawShadowStack(string label, SerializedProperty first, SerializedProperty extra)
        {
            DrawSection(label);
            int count = Mathf.Min((first == null ? 0 : 1) + extra.arraySize, Shape.MaxShadowsPerType);

            for (int i = 0; i < count; i++)
            {
                var layer = GetLayer(first, extra, i);
                ShadowAction action = DrawShadowLayer(layer, i, count, first == null);
                if (action == ShadowAction.Remove)
                {
                    RemoveShadow(first, extra, i);
                    break;
                }
                if (action == ShadowAction.Up || action == ShadowAction.Down)
                {
                    MoveShadow(first, extra, i, i + (action == ShadowAction.Up ? -1 : 1));
                    break;
                }
            }

            using (new EditorGUI.DisabledScope(extra.serializedObject.isEditingMultipleObjects || count >= Shape.MaxShadowsPerType))
            {
                if (GUILayout.Button("+ Add Shadow", EditorStyles.miniButton))
                    AddShadow(first, extra);
            }
        }

        private enum ShadowAction { None, Up, Down, Remove }

        private static ShadowAction DrawShadowLayer(SerializedProperty layer, int index, int count, bool stackAllowsEmpty)
        {
            var enabled = layer.FindPropertyRelative("enabled");
            ShadowAction action = ShadowAction.None;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PropertyField(enabled, GUIContent.none, GUILayout.Width(16));
                    layer.isExpanded = GUILayout.Toggle(layer.isExpanded, "Shadow " + (index + 1),
                        EditorStyles.foldout, GUILayout.ExpandWidth(true));

                    using (new EditorGUI.DisabledScope(layer.serializedObject.isEditingMultipleObjects))
                    {
                        if (ShadowButton("↑", "Move toward the front", index > 0)) action = ShadowAction.Up;
                        if (ShadowButton("↓", "Move toward the back", index < count - 1)) action = ShadowAction.Down;
                        if (ShadowButton("−", "Remove shadow", index > 0 || count > 1 || enabled.boolValue || stackAllowsEmpty))
                            action = ShadowAction.Remove;
                    }
                }

                if (layer.isExpanded)
                {
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("color"));
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("offset"));
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("blur"));
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("spread"));
                }
            }
            return action;
        }

        private static bool ShadowButton(string label, string tooltip, bool available)
        {
            using (new EditorGUI.DisabledScope(!available))
                return GUILayout.Button(new GUIContent(label, tooltip), EditorStyles.miniButton, GUILayout.Width(22));
        }

        private static SerializedProperty GetLayer(SerializedProperty first, SerializedProperty extra, int index) =>
            first == null ? extra.GetArrayElementAtIndex(index) : index == 0 ? first : extra.GetArrayElementAtIndex(index - 1);

        private static void AddShadow(SerializedProperty first, SerializedProperty extra)
        {
            var enabled = first?.FindPropertyRelative("enabled");
            if (enabled != null && !enabled.boolValue && extra.arraySize == 0)
            {
                enabled.boolValue = true;
                first.isExpanded = true;
                return;
            }

            int index = extra.arraySize;
            extra.InsertArrayElementAtIndex(index);
            var layer = extra.GetArrayElementAtIndex(index);
            SetShadow(layer, new PanelShadow { enabled = true });
            layer.isExpanded = true;
        }

        private static void RemoveShadow(SerializedProperty first, SerializedProperty extra, int index)
        {
            if (first == null || index > 0)
            {
                extra.DeleteArrayElementAtIndex(first == null ? index : index - 1);
                return;
            }

            if (extra.arraySize == 0)
            {
                first.FindPropertyRelative("enabled").boolValue = false;
                first.isExpanded = false;
                return;
            }

            SetShadow(first, ReadShadow(extra.GetArrayElementAtIndex(0)));
            extra.DeleteArrayElementAtIndex(0);
        }

        private static void MoveShadow(SerializedProperty first, SerializedProperty extra, int from, int to)
        {
            if (first == null || (from > 0 && to > 0))
            {
                int offset = first == null ? 0 : 1;
                extra.MoveArrayElement(from - offset, to - offset);
                return;
            }

            // The first layer keeps its original serialized property path.
            var second = extra.GetArrayElementAtIndex(0);
            var firstValue = ReadShadow(first);
            SetShadow(first, ReadShadow(second));
            SetShadow(second, firstValue);
        }

        private static PanelShadow ReadShadow(SerializedProperty layer) => new PanelShadow
        {
            enabled = layer.FindPropertyRelative("enabled").boolValue,
            color = layer.FindPropertyRelative("color").colorValue,
            offset = layer.FindPropertyRelative("offset").vector2Value,
            blur = layer.FindPropertyRelative("blur").floatValue,
            spread = layer.FindPropertyRelative("spread").floatValue
        };

        private static void SetShadow(SerializedProperty layer, PanelShadow value)
        {
            layer.FindPropertyRelative("enabled").boolValue = value.enabled;
            layer.FindPropertyRelative("color").colorValue = value.color;
            layer.FindPropertyRelative("offset").vector2Value = value.offset;
            layer.FindPropertyRelative("blur").floatValue = value.blur;
            layer.FindPropertyRelative("spread").floatValue = value.spread;
        }

        private static void DrawPaint(SerializedProperty paint)
        {
            var type = paint.FindPropertyRelative("type");
            EditorGUILayout.PropertyField(type);
            EditorGUILayout.PropertyField(paint.FindPropertyRelative("color"));
            if (!type.hasMultipleDifferentValues && type.enumValueIndex == (int)GradientType.Solid) return;

            EditorGUILayout.PropertyField(paint.FindPropertyRelative("gradient"));
            EditorGUILayout.PropertyField(paint.FindPropertyRelative("angle"));
            EditorGUILayout.PropertyField(paint.FindPropertyRelative("center"));
            EditorGUILayout.PropertyField(paint.FindPropertyRelative("scale"));
            EditorGUILayout.PropertyField(paint.FindPropertyRelative("offset"));
        }

    }
}
