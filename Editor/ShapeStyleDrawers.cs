using UnityEditor;
using UnityEngine;

namespace UShape
{
    [CustomPropertyDrawer(typeof(ShapeStyleValue<>))]
    internal sealed class ShapeStyleValueDrawer : PropertyDrawer
    {
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            var enabled = property.FindPropertyRelative("enabled");
            return enabled.boolValue || enabled.hasMultipleDifferentValues
                ? EditorGUI.GetPropertyHeight(property.FindPropertyRelative("value"), label, true)
                : EditorGUIUtility.singleLineHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            // PropertyField uses shared temporary GUIContent for nested controls.
            // Keep the row label independent of the unlabeled checkbox.
            var fieldLabel = GetFieldLabel(property, label);
            using var scope = new EditorGUI.PropertyScope(position, fieldLabel, property);
            var enabled = property.FindPropertyRelative("enabled");
            position = EditorGUI.IndentedRect(position);
            var toggle = new Rect(position.x, position.y, 18, EditorGUIUtility.singleLineHeight);
            position.xMin += toggle.width;
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            try
            {
                EditorGUI.PropertyField(toggle, enabled, GUIContent.none);
                if (enabled.boolValue || enabled.hasMultipleDifferentValues)
                    EditorGUI.PropertyField(position, property.FindPropertyRelative("value"), fieldLabel, true);
                else
                    EditorGUI.LabelField(new Rect(position.x, position.y, position.width, toggle.height), fieldLabel);
            }
            finally
            {
                EditorGUI.indentLevel = indent;
            }
        }

        private static GUIContent GetFieldLabel(SerializedProperty property, GUIContent label)
        {
            var content = label == null ? new GUIContent() : new GUIContent(label);
            if (string.IsNullOrEmpty(content.text)) content.text = property.displayName;
            if (string.IsNullOrEmpty(content.tooltip)) content.tooltip = property.tooltip;
            return content;
        }
    }

    [CustomPropertyDrawer(typeof(ShapeStylePreset))]
    internal sealed class ShapeStylePresetDrawer : PropertyDrawer
    {
        private static float Line => EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            if (!property.isExpanded) return EditorGUIUtility.singleLineHeight;
            float height = EditorGUIUtility.singleLineHeight + Line * 2;
            var asset = property.FindPropertyRelative("asset");
            if (!asset.objectReferenceValue || asset.hasMultipleDifferentValues)
                height += EditorGUIUtility.standardVerticalSpacing +
                    EditorGUI.GetPropertyHeight(property.FindPropertyRelative("style"), true);
            return height;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using var scope = new EditorGUI.PropertyScope(position, label, property);
            var name = property.FindPropertyRelative("name");
            if (!name.hasMultipleDifferentValues && !string.IsNullOrEmpty(name.stringValue))
                label = new GUIContent(name.stringValue);

            var row = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            property.isExpanded = EditorGUI.Foldout(row, property.isExpanded, label, true);
            if (!property.isExpanded) return;

            using var indent = new EditorGUI.IndentLevelScope();
            row.y += Line;
            EditorGUI.PropertyField(row, name);
            var asset = property.FindPropertyRelative("asset");
            row.y += Line;
            EditorGUI.PropertyField(row, asset);
            if (!asset.objectReferenceValue || asset.hasMultipleDifferentValues)
            {
                row.y += Line;
                var style = property.FindPropertyRelative("style");
                row.height = EditorGUI.GetPropertyHeight(style, true);
                EditorGUI.PropertyField(row, style, true);
            }
        }
    }
}
