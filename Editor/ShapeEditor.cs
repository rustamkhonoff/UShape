using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.UIElements;
using Button = UnityEngine.UIElements.Button;

namespace UShape
{
    [CustomEditor(typeof(Shape), true), CanEditMultipleObjects]
    public sealed class ShapeEditor : UnityEditor.Editor
    {
        private const string StylePath = "Packages/com.rustamkhonoff.ushape/Editor/ShapeInspector.uss";
        private const string SelectedGroupKey = "com.rustamkhonoff.ushape.SelectedGroup";
        private const string ActiveTab = "ushape-tab--active";
        private const string Leaving = "ushape-pane--leaving";
        private const int PaneFadeOutMs = 85;

        private static readonly string[] Groups = System.Linq.Enumerable.ToArray(
            System.Linq.Enumerable.Append(ShapeStyleGUI.Tabs, "Styles"));
        private readonly System.Collections.Generic.Dictionary<int, int> presetTabs = new();
        private static readonly GUIContent StyleTransition = new GUIContent("Style Transition (s)",
            "Smooths runtime property changes. New targets continue from the visible value.");
        private static readonly GUIContent RaycastPadding = new GUIContent("Raycast Padding",
            "Negative values expand the clickable area. Positive values shrink it.");
        private static readonly GUIContent[] RaycastSides =
        {
            new GUIContent("Left"), new GUIContent("Bottom"), new GUIContent("Right"), new GUIContent("Top")
        };
        private static readonly string[] VectorAxes = { "x", "y", "z", "w" };
        private int group;
        private bool showInteraction;
        private SerializedObject rects;
        private static readonly GUIContent SpriteSource = new GUIContent("Source Sprite or SVG",
            "A sprite, or an .svg file from the Project window.");
        private static readonly GUIContent BakeResolution = new GUIContent("Resolution",
            "Longest side of the baked shape. Higher values keep corners sharper and use more memory.");
        private static readonly int[] Resolutions = { 256, 512, 1024, 2048 };
        private static readonly GUIContent[] ResolutionLabels =
            System.Array.ConvertAll(Resolutions, size => new GUIContent(size.ToString()));
        private Object spriteSource;
        private int bakeResolution = SpriteShapeBaker.DefaultResolution;
        private static readonly GUIContent RectPositionLabel = new GUIContent("Rect Position", "Anchored position of the RectTransform.");

        private void OnEnable()
        {
            group = Mathf.Clamp(SessionState.GetInt(SelectedGroupKey, 0), 0, Groups.Length - 1);
        }

        private void OnDisable()
        {
            rects?.Dispose();
            rects = null;
        }

        private void SetGroup(int index)
        {
            group = index;
            SessionState.SetInt(SelectedGroupKey, index);
        }

        public override VisualElement CreateInspectorGUI()
        {
            var stylesheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (!stylesheet) return new IMGUIContainer(OnInspectorGUI);

            var root = new VisualElement();
            root.styleSheets.Add(stylesheet);
            root.AddToClassList("ushape-inspector");
            root.AddToClassList(EditorGUIUtility.isProSkin ? "ushape-dark" : "ushape-light");

            var tabs = new VisualElement { name = "shape-tabs" };
            tabs.AddToClassList("ushape-tabs");
            root.Add(tabs);

            var rail = new VisualElement { pickingMode = PickingMode.Ignore };
            rail.AddToClassList("ushape-tab-rail");
            tabs.Add(rail);

            var indicator = new VisualElement { name = "shape-tab-indicator", pickingMode = PickingMode.Ignore };
            indicator.AddToClassList("ushape-tab-indicator");
            indicator.style.width = Length.Percent(100f / Groups.Length);
            rail.Add(indicator);

            var pane = new VisualElement { name = "shape-pane" };
            pane.AddToClassList("ushape-pane");
            root.Add(pane);

            var buttons = new Button[Groups.Length];
            IVisualElementScheduledItem pending = null;
            int displayedGroup = group;
            for (int i = 0; i < buttons.Length; i++)
            {
                int index = i;
                var button = new Button(() => SelectGroup(index)) { text = Groups[i], name = "shape-tab-" + i };
                button.AddToClassList("ushape-tab");
                buttons[i] = button;
                tabs.Add(button);
            }

            UpdateTabs();
            ShowGroup(group);

            var interaction = new Foldout { text = "Interaction", value = showInteraction };
            interaction.AddToClassList("ushape-interaction");
            interaction.RegisterValueChangedCallback(evt => showInteraction = evt.newValue);
            interaction.Add(new IMGUIContainer(DrawInteraction));
            root.Add(interaction);
            return root;

            void SelectGroup(int index)
            {
                if (group == index) return;
                SetGroup(index);
                UpdateTabs();
                pending?.Pause();

                if (displayedGroup == index)
                {
                    pane.RemoveFromClassList(Leaving);
                    return;
                }

                pane.AddToClassList(Leaving);
                pending = pane.schedule.Execute(() =>
                {
                    ShowGroup(index);
                    pane.RemoveFromClassList(Leaving);
                }).StartingIn(PaneFadeOutMs);
            }

            void UpdateTabs()
            {
                indicator.style.translate = new Translate(Length.Percent(100f * group), 0);
                for (int i = 0; i < buttons.Length; i++)
                    buttons[i].EnableInClassList(ActiveTab, group == i);
            }

            void ShowGroup(int index)
            {
                displayedGroup = index;
                pane.Clear();
                var properties = new IMGUIContainer(() => DrawGroup(index)) { name = "shape-properties-" + index };
                pane.Add(properties);
                // Keeps the preview playhead moving.
                properties.schedule.Execute(() =>
                {
                    if (ShapeEffectPreview.IsPlaying) properties.MarkDirtyRepaint();
                }).Every(33);
            }
        }

        public override void OnInspectorGUI()
        {
            int selected = GUILayout.Toolbar(group, Groups);
            if (selected != group) SetGroup(selected);
            DrawGroup(group);
            showInteraction = EditorGUILayout.Foldout(showInteraction, "Interaction", true);
            if (showInteraction) DrawInteraction();
        }

        private void DrawGroup(int index)
        {
            serializedObject.Update();
            if (index == 0)
            {
                if (target is SpriteShape) DrawSpriteSource();
                EditorGUILayout.PropertyField(serializedObject.FindProperty("styleTransitionDuration"), StyleTransition);
            }
            else if (index == 3)
            {
                DrawRectPosition();
            }

            if (index == ShapeStyleGUI.Tabs.Length) DrawPresets();
            else new ShapeStyleGUI(serializedObject, target is SpriteShape).Draw(index);
            serializedObject.ApplyModifiedProperties();
            if (index == 1 || index == 4) ShapeEffectPreview.DrawControls((Shape)target);
        }

        private void DrawRectPosition()
        {
            rects ??= new SerializedObject(System.Array.ConvertAll(targets, item => ((Shape)item).rectTransform));
            rects.Update();
            EditorGUILayout.PropertyField(rects.FindProperty("m_AnchoredPosition"), RectPositionLabel);
            rects.ApplyModifiedProperties();
        }

        private void DrawInteraction()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_RaycastTarget"));
            DrawRaycastPadding();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Maskable"));
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawRaycastPadding()
        {
            var padding = serializedObject.FindProperty("m_RaycastPadding");
            var row = EditorGUILayout.GetControlRect();
            using (new EditorGUI.PropertyScope(row, RaycastPadding, padding))
                padding.isExpanded = EditorGUI.Foldout(row, padding.isExpanded, RaycastPadding, true);

            if (!padding.isExpanded) return;
            using (new EditorGUI.IndentLevelScope())
            {
                for (int i = 0; i < RaycastSides.Length; i++)
                    EditorGUILayout.PropertyField(padding.FindPropertyRelative(VectorAxes[i]), RaycastSides[i]);
            }
        }

        private void DrawSpriteSource()
        {
            ShapeStyleGUI.DrawSection("Sprite");
            var asset = serializedObject.FindProperty("asset");
            EditorGUILayout.PropertyField(asset, new GUIContent("Baked Sprite"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("useSpriteColors"));
            if (serializedObject.isEditingMultipleObjects) return;

            spriteSource = EditorGUILayout.ObjectField(SpriteSource, spriteSource, typeof(Object), false);
            bakeResolution = EditorGUILayout.IntPopup(BakeResolution, bakeResolution, ResolutionLabels, Resolutions);
            bool supported = SpriteShapeMenu.IsSource(spriteSource);
            if (spriteSource && !supported)
                EditorGUILayout.HelpBox("Use a Sprite or an .svg file. Expand a sprite sheet and pick one of its sprites.", MessageType.Info);
            using (new EditorGUI.DisabledScope(!supported))
            {
                if (!GUILayout.Button("Bake Sprite Shape")) return;
            }
            string current = AssetDatabase.GetAssetPath(asset.objectReferenceValue);
            string folder = System.IO.Path.GetDirectoryName(current != "" ? current : AssetDatabase.GetAssetPath(spriteSource));
            string path = EditorUtility.SaveFilePanelInProject("Save Sprite Shape", spriteSource.name + " Shape", "asset",
                "Replace an existing Sprite Shape to update it everywhere.", folder);
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                asset.objectReferenceValue = SpriteShapeMenu.Bake(spriteSource, path, bakeResolution);
            }
            catch (System.Exception exception)
            {
                Debug.LogException(exception, target);
            }
        }

        private void DrawPresets()
        {
            var presets = serializedObject.FindProperty("styles");
            if (serializedObject.isEditingMultipleObjects)
            {
                EditorGUILayout.PropertyField(presets, true);
                return;
            }

            for (int i = 0; i < presets.arraySize; i++)
            {
                var preset = presets.GetArrayElementAtIndex(i);
                var name = preset.FindPropertyRelative("name");
                using var card = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                using (new EditorGUILayout.HorizontalScope())
                {
                    preset.isExpanded = EditorGUILayout.Foldout(preset.isExpanded,
                        string.IsNullOrEmpty(name.stringValue) ? "Style " + (i + 1) : name.stringValue, true);
                    if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(65)))
                    {
                        presets.DeleteArrayElementAtIndex(i);
                        break;
                    }
                }
                if (!preset.isExpanded) continue;
                EditorGUILayout.PropertyField(name);
                var asset = preset.FindPropertyRelative("asset");
                EditorGUILayout.PropertyField(asset);
                if (!asset.objectReferenceValue)
                {
                    if (!presetTabs.TryGetValue(i, out int tab)) tab = 0;
                    tab = GUILayout.Toolbar(tab, ShapeStyleGUI.Tabs);
                    presetTabs[i] = tab;
                    new ShapeStyleGUI(preset.FindPropertyRelative("style"), target is SpriteShape).Draw(tab);
                }
            }

            if (GUILayout.Button("Add Style", EditorStyles.miniButton))
            {
                int index = presets.arraySize;
                serializedObject.ApplyModifiedProperties();
                var shape = (Shape)target;
                Undo.RecordObject(shape, "Add Shape Style");
                shape.Styles.Add(new ShapeStylePreset { name = "Style " + (index + 1) });
                PrefabUtility.RecordPrefabInstancePropertyModifications(shape);
                serializedObject.Update();
                serializedObject.FindProperty("styles").GetArrayElementAtIndex(index).isExpanded = true;
            }
        }

        [MenuItem("GameObject/UI/Shape Example", false, 2031)]
        private static void CreateExample(MenuCommand command)
        {
            var panel = CreateShapeObject(command);
            Undo.RecordObject(panel, "Style Shape");
            panel.SetCornerRadius(22);
            panel.fill.type = GradientType.Linear;
            panel.fill.angle = 90;
            panel.fill.gradient.SetKeys(
                new[] { new GradientColorKey(new Color(.08f, .48f, .02f), 0), new GradientColorKey(new Color(.56f, .9f, .22f), 1) },
                new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1) });
            panel.borderWidth = 4;
            panel.border.color = new Color(.72f, .98f, .4f);
            panel.outerShadow.enabled = true;
            panel.outerShadow.offset = new Vector2(0, -6);
            panel.outerShadow.color = new Color32(20, 95, 8, 255);
            panel.outerShadow.blur = 0;
            panel.AdditionalOuterShadows.Add(new PanelShadow
            {
                enabled = true,
                offset = new Vector2(0, -12),
                blur = 20
            });
            panel.Refresh();
            EditorUtility.SetDirty(panel);
        }

        [MenuItem("GameObject/UI/Shape Tooltip Example", false, 2032)]
        private static void CreateTooltipExample(MenuCommand command)
        {
            var panel = CreateShapeObject(command);
            Undo.RecordObject(panel, "Style Shape Tooltip");
            panel.gameObject.name = "Shape Tooltip";
            panel.cornerRadii = Vector4.one * 24;
            panel.pointer = new PanelPointer
            {
                side = PointerSide.Top,
                position = .5f,
                width = 36,
                height = 18
            };
            panel.fill.type = GradientType.Linear;
            panel.fill.angle = 90;
            panel.fill.gradient.SetKeys(
                new[] { new GradientColorKey(new Color32(89, 31, 171, 255), 0),
                        new GradientColorKey(new Color32(155, 87, 238, 255), 1) },
                new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1) });
            panel.borderWidth = 3;
            panel.border.color = new Color32(255, 212, 68, 255);
            panel.outerShadow = new PanelShadow
            {
                enabled = true,
                color = new Color(0, 0, 0, .35f),
                offset = new Vector2(0, -7),
                blur = 14
            };
            panel.Refresh();
            EditorUtility.SetDirty(panel);
        }

        [MenuItem("GameObject/UI/Shape Dashed Example", false, 2033)]
        private static void CreateDashedExample(MenuCommand command)
        {
            var panel = CreateShapeObject(command);
            Undo.RecordObject(panel, "Style Dashed Shape");
            panel.gameObject.name = "Shape Dashed";
            panel.rectTransform.sizeDelta = new Vector2(320, 112);
            panel.cornerRadii = Vector4.one * 20;
            panel.fill.color = new Color32(39, 16, 87, 255);
            panel.borderWidth = 2;
            panel.border.color = new Color32(235, 163, 48, 255);
            panel.borderStroke = new PanelStroke
            {
                pattern = StrokePattern.Dashed,
                dashLength = 12,
                gap = 8,
                motion = StrokeMotion.March,
                speed = .75f
            };
            panel.Refresh();
            EditorUtility.SetDirty(panel);
        }

        [MenuItem("GameObject/UI/Shape", false, 2030)]
        private static void CreateShape(MenuCommand command) => CreateShapeObject(command);

        private static Shape CreateShapeObject(MenuCommand command)
        {
            var parent = command.context as GameObject;
            var canvas = parent ? parent.GetComponentInParent<Canvas>() : Object.FindAnyObjectByType<Canvas>();
            if (!canvas)
            {
                var root = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                Undo.RegisterCreatedObjectUndo(root, "Create Canvas");
                canvas = root.GetComponent<Canvas>();
                if (!Object.FindAnyObjectByType<EventSystem>())
                {
                    var events = new GameObject("EventSystem", typeof(EventSystem));
#if ENABLE_INPUT_SYSTEM
                    var inputModule = System.Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
                    if (inputModule != null) events.AddComponent(inputModule);
#elif ENABLE_LEGACY_INPUT_MANAGER
                    events.AddComponent<StandaloneInputModule>();
#endif
                    Undo.RegisterCreatedObjectUndo(events, "Create EventSystem");
                }
            }
            var go = new GameObject("Shape", typeof(RectTransform), typeof(CanvasRenderer), typeof(Shape));
            Undo.RegisterCreatedObjectUndo(go, "Create Shape");
            GameObjectUtility.SetParentAndAlign(go, parent && parent.GetComponentInParent<Canvas>() ? parent : canvas.gameObject);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(240, 100);
            Selection.activeGameObject = go;
            return go.GetComponent<Shape>();
        }
    }
}
