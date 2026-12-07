using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UShape
{
    [CustomEditor(typeof(ShapeStyleAsset)), CanEditMultipleObjects]
    internal sealed class ShapeStyleAssetEditor : UnityEditor.Editor
    {
        private int tab;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            tab = GUILayout.Toolbar(tab, ShapeStyleGUI.Tabs);
            new ShapeStyleGUI(serializedObject.FindProperty("style"), false).Draw(tab);
            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(ShapePressable)), CanEditMultipleObjects]
    internal sealed class ShapePressableEditor : UnityEditor.Editor
    {
        private static readonly string[] States = { "Hovered", "Pressed" };
        private int state;
        private int tab;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var targetProperty = serializedObject.FindProperty("target");
            EditorGUILayout.PropertyField(targetProperty);
            state = GUILayout.Toolbar(state, States);

            string key = state == 0 ? "hovered" : "pressed";
            var asset = serializedObject.FindProperty(key + "Asset");
            EditorGUILayout.PropertyField(asset, new GUIContent("Style Asset"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(key + "RectOffset"), new GUIContent("Rect Offset"), true);
            if (!asset.objectReferenceValue || asset.hasMultipleDifferentValues)
            {
                var shape = targetProperty.objectReferenceValue as Shape;
                if (!shape && !serializedObject.isEditingMultipleObjects)
                    shape = ((ShapePressable)target).GetComponent<Shape>();
                tab = GUILayout.Toolbar(tab, ShapeStyleGUI.Tabs);
                new ShapeStyleGUI(serializedObject.FindProperty(key), shape is SpriteShape).Draw(tab);
            }
            serializedObject.ApplyModifiedProperties();
        }
    }

    // A ShapeStyle can also be embedded in an unrelated component's inspector.
    [CustomPropertyDrawer(typeof(ShapeStyle))]
    internal sealed class EmbeddedShapeStyleDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var fold = new Foldout { text = property.displayName, value = property.isExpanded };
            var copy = property.Copy();
            int tab = 0;
            fold.RegisterValueChangedCallback(evt => copy.isExpanded = evt.newValue);
            fold.Add(new IMGUIContainer(() =>
            {
                var serialized = copy.serializedObject;
                serialized.UpdateIfRequiredOrScript();
                tab = GUILayout.Toolbar(tab, ShapeStyleGUI.Tabs);
                new ShapeStyleGUI(copy, false).Draw(tab);
                serialized.ApplyModifiedProperties();
            }));
            return fold;
        }

        // An IMGUI property drawer receives a fixed rectangle. Use standard
        // fields when an external IMGUI editor embeds the entire style.
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float height = EditorGUIUtility.singleLineHeight;
            if (!property.isExpanded) return height;
            var child = property.Copy();
            var end = child.GetEndProperty();
            for (bool enter = true; child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end); enter = false)
                height += EditorGUIUtility.standardVerticalSpacing + EditorGUI.GetPropertyHeight(child, true);
            return height;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using var scope = new EditorGUI.PropertyScope(position, label, property);
            position.height = EditorGUIUtility.singleLineHeight;
            property.isExpanded = EditorGUI.Foldout(position, property.isExpanded, scope.content, true);
            if (!property.isExpanded) return;
            using var indent = new EditorGUI.IndentLevelScope();
            var child = property.Copy();
            var end = child.GetEndProperty();
            for (bool enter = true; child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end); enter = false)
            {
                position.y += position.height + EditorGUIUtility.standardVerticalSpacing;
                position.height = EditorGUI.GetPropertyHeight(child, true);
                EditorGUI.PropertyField(position, child, true);
            }
        }
    }
}
