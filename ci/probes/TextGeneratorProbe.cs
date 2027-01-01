using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Colloid.UitkFontFix;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using FontAsset = UnityEngine.TextCore.Text.FontAsset;

namespace Colloid.UitkFontFix.Probes
{
    /// <summary>
    /// Draws real editor windows and reports what each text generator
    /// does with the package's assets. Findings are PROBE log lines and
    /// PNG files; only the repair cases assert, because text must look
    /// the same after a repair. Needs a display (Xvfb is enough), so it
    /// is not part of the package tests.
    /// </summary>
    public class TextGeneratorProbe
    {
        private const string Family = "Noto Sans CJK JP";
        private const int W = 560;
        private const int RowH = 40;
        private const BindingFlags Any = BindingFlags.Instance
            | BindingFlags.Public | BindingFlags.NonPublic;

        // Kanji/kana built from codepoints to keep the source ASCII.
        private static readonly string Ja = Chars(
            0x65E5, 0x672C, 0x8A9E, 0x306E, 0x76F4, 0x9AA8, 0x6F22, 0x5B57)
            + " Abg";

        private static string Chars(params int[] codes)
        {
            var b = new StringBuilder();
            foreach (int c in codes) { b.Append(char.ConvertFromUtf32(c)); }
            return b.ToString();
        }

        private sealed class ProbeWindow : EditorWindow { }

        private ProbeWindow _window;
        private static string _lastThrow;
        private bool _markerMissing;
        private readonly List<string> _names = new List<string>();
        private readonly List<VisualElement> _rows = new List<VisualElement>();
        private readonly Dictionary<string, int> _logs = new Dictionary<string, int>();
        private static string OutDir
        {
            get
            {
                string d = Environment.GetEnvironmentVariable("PROBE_OUT");
                if (string.IsNullOrEmpty(d)) { d = "ProbeOut"; }
                Directory.CreateDirectory(d);
                return d;
            }
        }

        private static void Say(string text)
        {
            Debug.Log("PROBE| " + Application.unityVersion + " | " + text);
            File.AppendAllText(Path.Combine(OutDir, "probe.txt"), text + "\n");
        }

        private void OnLog(string message, string stack, LogType type)
        {
            if (message.StartsWith("PROBE|")) { return; }
            string line = type + ": " + message.Split('\n')[0];
            string top = string.IsNullOrEmpty(stack) ? "" : stack.Split('\n')[0];
            if (type == LogType.Exception) { line += " @ " + top; }
            int n;
            _logs.TryGetValue(line, out n);
            _logs[line] = n + 1;
        }

        private void FlushLogs(string label)
        {
            foreach (KeyValuePair<string, int> e in _logs)
            {
                Say("  log[" + label + "] x" + e.Value + " " + e.Key);
            }
            _logs.Clear();
        }

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = true;
            _lastThrow = null;
            _markerMissing = false;
            Application.logMessageReceived += OnLog;
            FontFixSettings.ResetToDefaults();
            FontFixSettings.CjkUiFontNames = new[] { Family };
            FontFix.ResetCaches();
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            if (_window != null) { _window.Close(); }
            FontFixSettings.ResetToDefaults();
            FontFix.ResetCaches();
        }

        private void Open(int rows)
        {
            _rows.Clear();
            _names.Clear();
            _window = ScriptableObject.CreateInstance<ProbeWindow>();
            _window.ShowPopup();
            _window.position = new Rect(20, 20, W, 20 + rows * RowH);
            _window.rootVisualElement.style.backgroundColor = Color.black;
            AddMarker();
        }

        private void AddMarker()
        {
            var marker = new VisualElement();
            marker.style.width = 16;
            marker.style.height = 16;
            marker.style.backgroundColor = Color.red;
            marker.style.marginBottom = 4;
            _window.rootVisualElement.Add(marker);
        }

        private T Row<T>(string name, T element, VisualElement parent) where T : VisualElement
        {
            element.style.height = RowH;
            element.style.marginTop = 0;
            element.style.marginBottom = 0;
            element.style.flexShrink = 0;
            element.style.fontSize = 24;
            element.style.color = Color.white;
            parent.Add(element);
            _names.Add(name);
            _rows.Add(element);
            return element;
        }

        private static IEnumerator Frames(EditorWindow window, int n)
        {
            for (int i = 0; i < n; i++)
            {
                if (window != null)
                {
                    window.Repaint();
                    RepaintNow(window);
                }
                yield return null;
            }
        }

        // Batch mode does not pump window repaints on its own.
        private static void RepaintNow(EditorWindow window)
        {
            object view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(window);
            if (view == null)
            {
                Say("  WARNING window has no host view");
                return;
            }
            for (Type t = view.GetType(); t != null; t = t.BaseType)
            {
                MethodInfo m = t.GetMethod("RepaintImmediately",
                    Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null)
                {
                    try { m.Invoke(view, null); }
                    catch (TargetInvocationException e)
                    {
                        string line = "draw threw " + e.InnerException.GetType().Name;
                        if (line != _lastThrow) { Say("  " + line); }
                        _lastThrow = line;
                    }
                    return;
                }
            }
        }

        private Color32[] Capture(string file)
        {
            object view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(_window);
            MethodInfo grab = null;
            for (Type t = view.GetType(); t != null && grab == null; t = t.BaseType)
            {
                grab = t.GetMethod("GrabPixels", Any | BindingFlags.DeclaredOnly);
            }
            int h = (int)_window.position.height;
            var rt = new RenderTexture(W, h, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            grab.Invoke(view, new object[] { rt, new Rect(0, 0, W, h) });
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(W, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, W, h), 0, 0);
            tex.Apply();
            RenderTexture.active = old;
            Color32[] px = tex.GetPixels32();
            // Normalize to bottom-up order using the red top-left marker.
            Color32 probe = px[(h - 6) * W + 5];
            if (!(probe.r > 150 && probe.g < 90))
            {
                var flipped = new Color32[px.Length];
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(px, y * W, flipped, (h - 1 - y) * W, W);
                }
                px = flipped;
                tex.SetPixels32(px);
                tex.Apply();
                probe = px[(h - 6) * W + 5];
                if (!(probe.r > 150 && probe.g < 90))
                {
                    _markerMissing = true;
                    Say("  WARNING marker not found in " + file);
                }
            }
            File.WriteAllBytes(Path.Combine(OutDir, file + ".png"), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            return px;
        }

        private void Band(int row, out int y0, out int y1)
        {
            int h = (int)_window.position.height;
            Rect b = _rows[row].worldBound;
            y0 = Mathf.Clamp(h - (int)b.yMax, 0, h);
            y1 = Mathf.Clamp(h - (int)b.yMin, 0, h);
        }

        private long Ink(Color32[] px, int row)
        {
            int y0, y1;
            Band(row, out y0, out y1);
            long sum = 0;
            for (int i = y0 * W; i < y1 * W && i < px.Length; i++) { sum += px[i].g; }
            return sum / 255;
        }

        private double Diff(Color32[] a, Color32[] b, int row)
        {
            int y0, y1;
            Band(row, out y0, out y1);
            long d = 0, t = 0;
            for (int i = y0 * W; i < y1 * W && i < a.Length && i < b.Length; i++)
            {
                d += Math.Abs(a[i].g - b[i].g);
                t += Math.Max(a[i].g, b[i].g);
            }
            return t == 0 ? 0 : (double)d / t;
        }

        private static string Generator(TextElement e)
        {
            try
            {
                object handle = typeof(TextElement).GetProperty("uitkTextHandle", Any).GetValue(e);
                object adv = null, perm = null;
                for (Type t = handle.GetType(); t != null; t = t.BaseType)
                {
                    PropertyInfo p = t.GetProperty("useAdvancedText", Any | BindingFlags.DeclaredOnly);
                    if (p != null && adv == null) { adv = p.GetValue(handle); }
                    p = t.GetProperty("IsCachedPermanentATG", Any | BindingFlags.DeclaredOnly)
                        ?? t.GetProperty("IsCachedPermanent", Any | BindingFlags.DeclaredOnly);
                    if (p != null && perm == null) { perm = p.GetValue(handle); }
                }
                return "advanced=" + (adv ?? "n/a") + " permanent=" + (perm ?? "n/a");
            }
            catch (Exception ex) { return "unknown(" + ex.GetType().Name + ")"; }
        }

        private static string State(FontAsset a)
        {
            if (ReferenceEquals(a, null)) { return "null"; }
            if (a == null) { return "destroyed"; }
            var b = new StringBuilder("material=" + (a.material != null) + " pages=[");
            for (int i = 0; i < a.atlasTextureCount; i++)
            {
                Texture2D p = a.atlasTextures[i];
                b.Append(p == null ? "DEAD" : p.hideFlags.ToString()).Append(';');
            }
            return b.Append("] glyphs=" + a.glyphTable.Count).ToString();
        }

        private static void Damage(FontAsset a, bool material)
        {
            if (material) { UnityEngine.Object.DestroyImmediate(a.material); }
            for (int i = 0; i < a.atlasTextureCount; i++)
            {
                if (a.atlasTextures[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(a.atlasTextures[i]);
                }
            }
        }

        // Shifts where the visible glyphs land, so stale coordinates are
        // visible once a repair repacks the atlas from empty.
        private static void Prewarm(FontAsset a)
        {
            var b = new StringBuilder();
            for (int c = 0x4E00; c < 0x4E00 + 40; c++) { b.Append((char)c); }
            a.TryAddCharacters(b.ToString());
        }

        private VisualElement BuildTextRows()
        {
            var root = new VisualElement();
            _window.rootVisualElement.Add(root);
            FontFix.ApplyCjkUi(root);
            Row("regular", new Label(Ja), root);
            Row("bold", new Label(Ja), root).style.unityFontStyleAndWeight = FontStyle.Bold;
            Row("link", new Label("<a href=\"https://example.com\">" + Ja + "</a>"), root);
            Row("bold-link", new Label("<a href=\"https://example.com\">" + Ja + "</a>"), root)
                .style.unityFontStyleAndWeight = FontStyle.Bold;
            Row("selectable", new Label(Ja), root);
            MakeSelectable((Label)_rows[_rows.Count - 1]);
            var field = Row("textfield", new TextField { value = Ja }, root);
            field.ElementAt(0).style.color = Color.white;
            return root;
        }

        private static void MakeSelectable(Label label)
        {
            label.focusable = true;
            ((ITextSelection)label).isSelectable = true;
        }

        private void DescribeRows(string when)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                var te = _rows[i] as TextElement ?? _rows[i].Q<TextElement>();
                Say("  " + when + " " + _names[i] + ": " + (te == null ? "-" : Generator(te)));
            }
        }

        [UnityTest, Order(1)]
        public IEnumerator A_Appearance()
        {
            Say("== A appearance; graphics=" + SystemInfo.graphicsDeviceType
                + " cjk=" + FontFix.CjkUiFontSource + " mono=" + FontFix.EditorMonoFontSource);
            Open(12);
            VisualElement win = _window.rootVisualElement;
            Row("default-regular", new Label(Ja), win);
            Row("default-bold", new Label(Ja), win).style.unityFontStyleAndWeight = FontStyle.Bold;
            var cjk = new VisualElement();
            win.Add(cjk);
            FontFix.ApplyCjkUi(cjk);
            Row("cjk-regular", new Label(Ja), cjk);
            Row("cjk-bold", new Label(Ja), cjk).style.unityFontStyleAndWeight = FontStyle.Bold;
            FontFix.ApplyMono(Row("mono", new Label("il1 O0 {}" + Ja), cjk));
            string dirty = "a" + Chars(0x26A0, 0xFE0F) + "b" + Chars(0x200B) + "c"
                + Chars(0xFEFF) + "d " + Chars(0x845B, 0xE0100) + " " + Chars(0x1F600) + "e";
            Row("dirty-default", new Label(dirty), win);
            Row("dirty-cjk", new Label(dirty), cjk);
            Row("clean-cjk", new Label(FontFix.SanitizeDisplayText(dirty)), cjk);
            Font os = Font.CreateDynamicFontFromOSFont(Family, 24);
            Say("  LoadFontFace(OS Font)=" + UnityEngine.TextCore.LowLevel.FontEngine.LoadFontFace(os, 12));
            Row("os-font", new Label(Ja), win).style.unityFontDefinition =
                new StyleFontDefinition(FontDefinition.FromFont(os));
            yield return Frames(_window, 12);
            Color32[] px = Capture("A_appearance");
            DescribeRows("drawn");
            for (int i = 0; i < _rows.Count; i++)
            {
                Say("  ink " + _names[i] + "=" + Ink(px, i) + " width="
                    + ((TextElement)_rows[i]).MeasureTextSize(((TextElement)_rows[i]).text, 0,
                        VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x);
            }
            FontAsset bold = FontFix.GetCjkUiFontAsset("Bold");
            Say("  base " + State(FontFix.CjkUiFontAsset));
            Say("  bold " + State(bold));
            FlushLogs("A");
            UnityEngine.Object.DestroyImmediate(os);
        }

        private IEnumerator RepairCase(string id, bool damageBase, bool damageBold)
        {
            Say("== " + id);
            FontAsset baseAsset = FontFix.CjkUiFontAsset;
            FontAsset bold = FontFix.GetCjkUiFontAsset("Bold");
            Prewarm(baseAsset);
            Prewarm(bold);
            Open(7);
            VisualElement content = BuildTextRows();
            _rows[4].Focus();
            yield return Frames(_window, 12);
            Color32[] before = Capture(id + "_1_before");
            DescribeRows("before");
            FlushLogs(id + " before");

            Color32[] after = null;
            bool same = true, focusKept = true;
            for (int round = 1; round <= 2; round++)
            {
                if (damageBase) { Damage(baseAsset, true); }
                if (damageBold) { Damage(bold, true); }
                same &= ReferenceEquals(baseAsset, FontFix.CjkUiFontAsset);
                Say("  repaired in place=" + same + " base " + State(baseAsset) + " | bold " + State(bold));
                yield return Frames(_window, 12);
                after = Capture(id + "_2_after_" + round);
                focusKept &= content.focusController.focusedElement == _rows[4];
                DescribeRows("after");
                FlushLogs(id + " after");
            }
            Say("  focus kept=" + focusKept);

            content.RemoveFromHierarchy();
            _rows.Clear();
            _names.Clear();
            BuildTextRows();
            _rows[4].Focus();
            yield return Frames(_window, 12);
            Color32[] fresh = Capture(id + "_3_fresh");
            for (int i = 0; i < _rows.Count; i++)
            {
                Say(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "  {0}: ink before={1} after={2} fresh={3} diff(before,fresh)={4:0.000} diff(after,fresh)={5:0.000}",
                    _names[i], Ink(before, i), Ink(after, i), Ink(fresh, i),
                    Diff(before, fresh, i), Diff(after, fresh, i)));
            }
            FlushLogs(id + " fresh");
            if (_markerMissing) { Assert.Ignore("the window was not drawn on this editor"); }
            Assert.IsTrue(same && focusKept);
            for (int i = 0; i < _rows.Count; i++)
            {
                Assert.Greater(Ink(after, i), 0, _names[i]);
                Assert.Less(Diff(after, fresh, i), 0.01, _names[i]);
            }
        }

        [UnityTest, Order(2)]
        public IEnumerator B_RepairBase() { return RepairCase("B_repair_base", true, false); }

        [UnityTest, Order(3)]
        public IEnumerator C_RepairBoldOnly() { return RepairCase("C_repair_bold", false, true); }

        private IEnumerator SceneLoadCase(string id, FontAsset asset)
        {
            Say("== " + id);
            Open(2);
            Label label = Row(id, new Label(Ja), _window.rootVisualElement);
            label.style.unityFontDefinition =
                new StyleFontDefinition(FontDefinition.FromSDFFont(asset));
            yield return Frames(_window, 12);
            long before = Ink(Capture(id + "_1_before"), 0);
            Say("  before " + State(asset));
            FlushLogs(id + " before");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Say("  loaded " + State(asset));
            label.MarkDirtyRepaint();
            yield return Frames(_window, 12);
            Say("  ink before=" + before + " after=" + Ink(Capture(id + "_2_after"), 0));
            FlushLogs(id + " after");
        }

        [UnityTest, Order(4)]
        public IEnumerator D1_SceneLoadPackage()
        {
            return SceneLoadCase("D1_package", FontFix.CjkUiFontAsset);
        }

        private static string NativePointer(FontAsset a)
        {
            FieldInfo f = typeof(FontAsset).GetField("m_NativeFontAsset", Any);
            return f == null ? "n/a" : ((IntPtr)f.GetValue(a)).ToString("x");
        }

        /// <summary>
        /// Counts windows whose bold text draws nothing although its face
        /// is healthy, over many create/draw/destroy cycles. prewarm adds
        /// characters to both faces before the first draw; boldRows > 1
        /// makes several text jobs use the bold face for the first time
        /// together.
        /// </summary>
        private IEnumerator BoldStress(string id, bool package, bool prewarm, int boldRows)
        {
            const int Cycles = 40;
            int blank = 0;
            var seen = new Dictionary<string, string>();
            Say("== " + id);
            for (int n = 0; n < Cycles; n++)
            {
                FontAsset regular, bold;
                if (!package)
                {
                    regular = FontAsset.CreateFontAsset(Family, "Regular");
                    bold = FontAsset.CreateFontAsset(Family, "Bold");
                    regular.hideFlags = bold.hideFlags = HideFlags.HideAndDontSave;
                    regular.fontWeightTable[7].regularTypeface = bold;
                }
                else
                {
                    FontFix.ResetCaches();
                    regular = FontFix.CjkUiFontAsset;
                    bold = FontFix.GetCjkUiFontAsset("Bold");
                }
                if (prewarm)
                {
                    Prewarm(regular);
                    Prewarm(bold);
                }
                Open(2 + boldRows);
                _window.rootVisualElement.style.unityFontDefinition =
                    new StyleFontDefinition(FontDefinition.FromSDFFont(regular));
                Row("regular", new Label(Ja), _window.rootVisualElement);
                for (int b = 0; b < boldRows; b++)
                {
                    Row("bold", new Label(Ja), _window.rootVisualElement)
                        .style.unityFontStyleAndWeight = FontStyle.Bold;
                }
                var label = (Label)_rows[1];
                yield return Frames(_window, 3);
                string file = id + "_last";
                Color32[] px = Capture(file);
                long ink = Ink(px, 1);
                string rp = NativePointer(regular), bp = NativePointer(bold);
                string rOld, bOld;
                seen.TryGetValue(rp, out rOld);
                seen.TryGetValue(bp, out bOld);
                if (ink == 0)
                {
                    blank++;
                    string line = "  blank #" + n + " regular ink=" + Ink(px, 0)
                        + " glyphs=" + regular.glyphTable.Count + "/" + bold.glyphTable.Count
                        + " regular ptr was " + (rOld ?? "new") + ", bold ptr was " + (bOld ?? "new");
                    File.Copy(Path.Combine(OutDir, file + ".png"),
                        Path.Combine(OutDir, id + "_blank" + n + ".png"), true);
                    MethodInfo update = typeof(FontAsset).GetMethod("UpdateWeightFallbacks",
                        Any, null, Type.EmptyTypes, null);
                    if (update != null)
                    {
                        update.Invoke(regular, null);
                        label.text = Ja + " ";
                        label.MarkDirtyRepaint();
                        yield return Frames(_window, 3);
                        line += "; after UpdateWeightFallbacks ink=" + Ink(Capture(file), 1)
                            + " bold glyphs=" + bold.glyphTable.Count;
                    }
                    Say(line);
                }
                seen[rp] = "regular";
                seen[bp] = "bold";
                _window.Close();
                _window = null;
                if (!package)
                {
                    UnityEngine.Object.DestroyImmediate(regular);
                    UnityEngine.Object.DestroyImmediate(bold);
                }
            }
            Say("  blank=" + blank + "/" + Cycles + " distinct native pointers=" + seen.Count
                + " marker missing=" + _markerMissing);
            _logs.Clear();
        }

        [UnityTest, Order(6)]
        public IEnumerator S1_UnityOnly_ManyBold() { return BoldStress("S1_unity_many", false, false, 6); }

        [UnityTest, Order(6)]
        public IEnumerator S2_UnityOnly_Prewarm() { return BoldStress("S2_unity_prewarm", false, true, 1); }

        [UnityTest, Order(6)]
        public IEnumerator S3_UnityOnly_Both() { return BoldStress("S3_unity_both", false, true, 6); }

        [UnityTest, Order(6)]
        public IEnumerator S4_Package_ManyBold() { return BoldStress("S4_package_many", true, false, 6); }

        [UnityTest, Order(6)]
        public IEnumerator S5_Package_Both() { return BoldStress("S5_package_both", true, true, 6); }

        // Never drawn: a destroyed material throws in the renderer even
        // while the element is being removed.
        [Test, Order(7)]
        public void Z_SceneLoadRaw()
        {
            Say("== Z_raw");
            FontAsset raw = FontAsset.CreateFontAsset(Family, "Regular");
            raw.hideFlags = HideFlags.HideAndDontSave;
            Prewarm(raw);
            Say("  before " + State(raw));
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Say("  loaded " + State(raw));
            bool lost = raw.material == null && raw.atlasTextures[0] == null;
            UnityEngine.Object.DestroyImmediate(raw);
            Assert.IsTrue(lost, "an unprotected asset survived: the protection may be obsolete");
        }

        [UnityTest, Order(5)]
        public IEnumerator E_LateBoldWiring()
        {
            Say("== E bold face wired after the first draw");
            FontAsset raw = FontAsset.CreateFontAsset(Family, "Regular");
            FontAsset bold = FontAsset.CreateFontAsset(Family, "Bold");
            Open(3);
            Label label = Row("bold", new Label(Ja), _window.rootVisualElement);
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromSDFFont(raw));
            yield return Frames(_window, 12);
            long faux = Ink(Capture("E_1_faux"), 0);
            raw.fontWeightTable[7].regularTypeface = bold;
            label.text = Ja + " ";
            label.MarkDirtyRepaint();
            yield return Frames(_window, 12);
            long late = Ink(Capture("E_2_late"), 0);
            Say("  ink faux=" + faux + " late=" + late + " glyphs in bold face=" + bold.glyphTable.Count);
            FlushLogs("E");
            _window.Close();
            _window = null;
            UnityEngine.Object.DestroyImmediate(raw);
            UnityEngine.Object.DestroyImmediate(bold);
        }
    }
}
