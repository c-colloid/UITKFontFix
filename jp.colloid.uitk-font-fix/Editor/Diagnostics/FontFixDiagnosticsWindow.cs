using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Colloid.UitkFontFix
{
    /// <summary>
    /// Diagnostics window (Window > UITK Font Fix > Diagnostics): a
    /// read-only report of which font candidates resolved, the CJK
    /// atlas state and the known-trap checklist, plus a foldout that
    /// edits the configuration in place. Dogfoods the kit --
    /// the window root gets ApplyCjkUi when the system language wants
    /// it, and the report body gets ApplyMono.
    /// </summary>
    public class FontFixDiagnosticsWindow : EditorWindow
    {
        [MenuItem("Window/UITK Font Fix/Diagnostics")]
        public static void Open()
        {
            var window = GetWindow<FontFixDiagnosticsWindow>();
            window.titleContent = new GUIContent("Font Fix Diagnostics");
            window.minSize = new Vector2(440f, 320f);
            window.Show();
        }

        public void CreateGUI()
        {
            Rebuild();
            // Dogfooding: this window applies the resolved fonts to its
            // own tree, and its own buttons drop the caches. Without
            // this it would keep painting with a destroyed FontAsset.
            // Idempotent by construction (CreateGUI can run again after
            // a domain reload, which clears the subscription anyway).
            FontFix.CachesInvalidated -= OnCachesInvalidated;
            FontFix.CachesInvalidated += OnCachesInvalidated;
        }

        private void OnDisable()
        {
            FontFix.CachesInvalidated -= OnCachesInvalidated;
        }

        private void OnCachesInvalidated()
        {
            // Re-APPLY only. Rebuilding the tree here would destroy the
            // very button whose click callback is on the stack.
            ReapplyFonts();
            RefreshReport();
        }

        private void ReapplyFonts()
        {
            VisualElement root = rootVisualElement;
            if (root != null && FontFix.ShouldPreferCjkUi(Application.systemLanguage))
            {
                FontFix.ApplyCjkUi(root);
            }
            if (_report != null)
            {
                FontFix.ApplyMono(_report);
            }
        }

        private TextField _report;
        private FontFixSettingsForm _form;

        private void Rebuild()
        {
            VisualElement root = rootVisualElement;
            root.Clear();

            // Safe timing: CreateGUI runs well after serialization, so
            // reading the system language here is allowed (never do this
            // from a ScriptableObject constructor/field initializer).
            if (FontFix.ShouldPreferCjkUi(Application.systemLanguage))
            {
                FontFix.ApplyCjkUi(root);
            }

            var toolbar = new VisualElement();
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.marginTop = 4f;
            toolbar.style.marginBottom = 4f;
            toolbar.style.marginLeft = 4f;
            toolbar.style.marginRight = 4f;

            var refreshButton = new Button(OnRefreshClicked)
            {
                text = "Re-probe"
            };
            var copyButton = new Button(OnCopyClicked)
            {
                text = "Copy report"
            };
            toolbar.Add(refreshButton);
            toolbar.Add(copyButton);
            root.Add(toolbar);

            var scroll = new ScrollView();
            scroll.style.flexGrow = 1f;

            // Edit-and-reprobe loop lives HERE so font picking can be
            // iterated in one window; "Save to project" writes the same
            // file the Project Settings pane manages. Refreshing only
            // the report keeps the foldout and half-edited fields
            // intact, and Re-probe pushes those pending edits first so
            // the probe always reflects what is on screen.
            var editSection = new Foldout
            {
                text = "Edit configuration",
                value = false
            };
            _form = FontFixSettingsUi.CreateForm(RefreshReport);
            editSection.Add(_form.Root);
            scroll.Add(editSection);

            _report = new TextField
            {
                multiline = true,
                isReadOnly = true,
                value = FontFixDiagnostics.BuildReport()
            };
            FontFix.ApplyMono(_report);
            scroll.Add(_report);
            root.Add(scroll);
        }

        private void RefreshReport()
        {
            if (_report != null)
            {
                _report.value = FontFixDiagnostics.BuildReport();
            }
        }

        private void OnRefreshClicked()
        {
            if (_form != null)
            {
                _form.ApplyFields();
            }
            FontFix.ResetCaches();
            RefreshReport();
        }

        private void OnCopyClicked()
        {
            EditorGUIUtility.systemCopyBuffer = FontFixDiagnostics.BuildReport();
        }
    }
}
