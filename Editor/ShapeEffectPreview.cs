using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UShape
{
    /// <summary>Plays Blink, March and Pulse on selected shapes outside Play Mode.</summary>
    [InitializeOnLoad]
    internal static class ShapeEffectPreview
    {
        private const string EnabledKey = "com.rustamkhonoff.ushape.EffectPreview";
        private const double FrameTime = 1 / 60d;

        private static readonly GUIContent PreviewLabel = new GUIContent("Preview",
            "Plays effects of the selected shapes in the Scene and Game views. Nothing is saved to the scene.");
        private static readonly GUIContent PlayLabel = new GUIContent("Play");
        private static readonly GUIContent PauseLabel = new GUIContent("Pause");
        private static readonly GUIContent RestartLabel = new GUIContent("Restart", "Starts again from the initial delay.");
        private static readonly List<Shape> shapes = new List<Shape>();
        private static bool enabled;
        private static bool paused;
        private static bool hadBlink;
        private static double time;
        private static double lastTick;

        public static bool IsPlaying => enabled && !paused && shapes.Count > 0;

        static ShapeEffectPreview()
        {
            enabled = EditorPrefs.GetBool(EnabledKey, true);
            Selection.selectionChanged += SyncSelection;
            EditorApplication.playModeStateChanged += _ => SyncSelection();
            EditorApplication.update += Tick;
            EditorApplication.delayCall += SyncSelection;
        }

        private static void SyncSelection()
        {
            foreach (var shape in shapes)
                if (shape) shape.SetPreview(false);
            bool changed = shapes.Count > 0;
            shapes.Clear();

            if (enabled && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                foreach (var item in Selection.gameObjects)
                {
                    if (EditorUtility.IsPersistent(item) || !item.TryGetComponent(out Shape shape)) continue;
                    shape.SetPreview(true);
                    shapes.Add(shape);
                }
            }

            hadBlink = false;
            paused = false;
            Restart();
            if (changed) Repaint();
        }

        private static void Restart()
        {
            time = 0;
            PanelAtlas.PreviewTime = 0;
            lastTick = EditorApplication.timeSinceStartup;
        }

        private static void Tick()
        {
            if (!IsPlaying) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - lastTick < FrameTime) return;

            bool animated = false;
            bool blinks = false;
            foreach (var shape in shapes)
            {
                if (!shape || !shape.isActiveAndEnabled) continue;
                blinks |= shape.RenderBlink.IsVisible;
                animated |= IsAnimated(shape);
            }
            // Turning Blink on starts its cycle from the delay, as it does in Play Mode.
            if (blinks && !hadBlink) Restart();
            hadBlink = blinks;
            if (animated) SetTime(time + now - lastTick);
            lastTick = now;
        }

        private static void SetTime(double value)
        {
            time = value;
            PanelAtlas.PreviewTime = (float)value;
            foreach (var shape in shapes)
                if (shape) shape.SetPreview(true);
            Repaint();
        }

        private static void Repaint()
        {
            // The player loop flushes canvas styles and redraws the Game view.
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        private static bool IsAnimated(Shape shape) => shape.RenderBlink.IsVisible
            || IsAnimated(shape.RenderBorderWidth, shape.RenderBorderStroke)
            || IsAnimated(shape.RenderOutlineWidth, shape.RenderOutlineStroke);

        private static bool IsAnimated(float width, PanelStroke stroke) => width > 0 && stroke.speed != 0
            && (stroke.motion == StrokeMotion.Pulse
                || stroke.motion == StrokeMotion.March && stroke.pattern != StrokePattern.Solid);

        public static void DrawControls(Shape shape)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(shape)
                || !shape.isActiveAndEnabled || !IsAnimated(shape)) return;
            // A Shape added to the selected object does not change the selection.
            if (enabled && !shapes.Contains(shape) && Selection.Contains(shape.gameObject)) SyncSelection();

            ShapeStyleGUI.DrawSection("Preview");
            using (new EditorGUILayout.HorizontalScope())
            {
                bool show = GUILayout.Toggle(enabled, PreviewLabel, EditorStyles.miniButtonLeft);
                if (show != enabled)
                {
                    enabled = show;
                    EditorPrefs.SetBool(EnabledKey, enabled);
                    SyncSelection();
                }
                using (new EditorGUI.DisabledScope(!enabled))
                {
                    if (GUILayout.Button(paused ? PlayLabel : PauseLabel, EditorStyles.miniButtonMid))
                    {
                        paused = !paused;
                        lastTick = EditorApplication.timeSinceStartup;
                    }
                    if (GUILayout.Button(RestartLabel, EditorStyles.miniButtonRight))
                    {
                        paused = false;
                        Restart();
                        SetTime(0);
                    }
                }
            }

            if (enabled && shape.RenderBlink.IsVisible) DrawTimeline(shape.RenderBlink);
        }

        private static void DrawTimeline(PanelBlink blink)
        {
            // Same limits as the values written for the shader.
            float delay = Mathf.Max(0, blink.initialDelay);
            float sweep = Mathf.Max(.01f, blink.duration);
            float cycle = sweep + Mathf.Max(0, blink.interval);
            float length = delay + cycle;
            float position = time < delay ? (float)time : delay + (float)((time - delay) % cycle);

            EditorGUILayout.Space(2);
            var bar = EditorGUILayout.GetControlRect(false, 16);
            int control = GUIUtility.GetControlID(FocusType.Passive, bar);
            var current = Event.current;
            switch (current.GetTypeForControl(control))
            {
                case EventType.MouseDown when current.button == 0 && bar.Contains(current.mousePosition):
                    GUIUtility.hotControl = control;
                    Scrub();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    Scrub();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    current.Use();
                    break;
                case EventType.Repaint:
                    EditorGUIUtility.AddCursorRect(bar, MouseCursor.SlideArrow);
                    bool dark = EditorGUIUtility.isProSkin;
                    var accent = dark ? new Color(.55f, .68f, .98f) : new Color(.24f, .36f, .68f);
                    EditorGUI.DrawRect(bar, dark ? new Color(1, 1, 1, .08f) : new Color(0, 0, 0, .1f));
                    EditorGUI.DrawRect(new Rect(bar.x + bar.width * delay / length, bar.y, bar.width * sweep / length, bar.height),
                        new Color(accent.r, accent.g, accent.b, .45f));
                    EditorGUI.DrawRect(new Rect(bar.x + (bar.width - 2) * position / length, bar.y - 1, 2, bar.height + 2),
                        dark ? Color.white : Color.black);
                    break;
            }

            string stage = position < delay ? "Delay" : position < delay + sweep ? "Sweep" : "Pause";
            EditorGUILayout.LabelField(stage, $"{position:0.00} / {length:0.00} s", EditorStyles.miniLabel);

            void Scrub()
            {
                paused = true;
                // Stay inside the cycle, its end already shows the next sweep.
                position = Mathf.Clamp01((current.mousePosition.x - bar.x) / bar.width) * length;
                SetTime(Mathf.Min(position, length - .001f));
                current.Use();
                GUI.changed = true;
            }
        }
    }
}
