using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Studio's own panes in the Editor view: which are in view, bringing one forward, and putting the keyboard back in
    /// the document. For Alt+A (<see cref="AiAssistantViewPart.ToggleFocus"/>), Esc in the TermPicker pane and inserting
    /// from the EverTM Matches pane.
    ///
    /// <para><b>Why not <c>EditorController.Activate()</c></b>: it only sets Studio's active VIEW, and does nothing when
    /// the Editor view is already the active one - which it always is when the keyboard is in one of our panes (read
    /// from Studio 2022 and 2026; seen 25 Dec 2026, when the second Alt+A did nothing). An open document is a view part
    /// like any pane, with the document's id, so making it the ACTIVE view part is what gives it the keyboard. Studio
    /// does the same in <c>EditorView.OnFocusActiveDocument</c>.</para>
    ///
    /// <para>By reflection, as Studio's docking view is not public. The view comes from
    /// <see cref="TranslationResultsGuard.ViewOf"/>. Anything that can't be read gives null, false or an empty list,
    /// and nothing happens.</para>
    /// </summary>
    internal static class StudioPanes
    {
        /// <summary>The panes (and documents) now in view. A few dozen at most.</summary>
        internal static List<object> InView(object view)
        {
            var list = new List<object>();
            if (Read(view, "ViewParts") is IEnumerable parts)
                foreach (var p in parts)
                    if (IsInView(p)) list.Add(p);
            return list;
        }

        internal static bool IsInView(object part)
        {
            try { return Read(Content(part), "IsInView") as bool? == true; } catch { return false; }
        }

        /// <summary>Brings a pane to the front of its group, without giving it the keyboard.</summary>
        internal static bool Show(object view, object part)
        {
            if (view == null || part == null) return false;
            foreach (var m in view.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                // ShowViewPart(part, selectTab): Studio itself passes true.
                if (m.Name != "ShowViewPart" || m.GetParameters().Length != 2) continue;
                m.Invoke(view, new[] { part, true });
                return true;
            }
            return false;
        }

        /// <summary>Puts the keyboard in <paramref name="document"/> (EditorController.ActiveDocument), at the segment
        /// it was in. False when there is no document or its pane isn't found.</summary>
        internal static bool FocusDocument(object view, object document)
        {
            var inner = Read(document, "InternalDocument");
            if (view == null || inner == null) return false;
            if (!(Read(view, "ViewParts") is IEnumerable parts)) return false;
            foreach (var p in parts)
            {
                if (!ReferenceEquals(Read(Content(p), "Document"), inner)) continue;
                var active = Find(view.GetType(), "ActiveViewPart");
                if (active == null || !active.CanWrite) return false;
                active.SetValue(view, p);
                return true;
            }
            return false;
        }

        /// <summary>
        /// The pane itself. Studio 2024 and 2026 list the panes; Studio 2022 lists references to them, and a pane that
        /// was never opened has none yet (null here: asking the reference for it would create it).
        /// </summary>
        static object Content(object part)
        {
            if (part == null || Find(part.GetType(), "IsInView") != null) return part;
            return Read(part, "IsInitialized") as bool? == true ? Read(part, "ViewPart") : null;
        }

        /// <summary>
        /// Puts the keyboard back in the segment, from whichever pane has it. False, with a line in the log, when that
        /// can't be done. The Assistant's pane is only the way to the Editor view: it is always loaded, open or not.
        /// </summary>
        internal static bool ReturnToSegment()
        {
            try
            {
                var pane = StudioEditor.Pane<AiAssistantViewPart>();
                if (pane != null && FocusDocument(TranslationResultsGuard.ViewOf(pane), StudioEditor.Controller?.ActiveDocument)) return true;
                DiagnosticLog.WriteAlways("Panes", "no document to put the keyboard back in");
            }
            catch (Exception ex)
            {
                try { DiagnosticLog.WriteAlways("Panes", "keyboard not put back in the document: " + ex.GetType().Name + ": " + ex.Message); } catch { }
            }
            return false;
        }

        static object Read(object o, string name) => o == null ? null : Find(o.GetType(), name)?.GetValue(o);

        /// <summary>Nearest declaration first: Studio's documents redeclare properties with a narrower type, which a
        /// plain GetProperty calls ambiguous. Then the interfaces, for explicit implementations.</summary>
        static PropertyInfo Find(Type type, string name)
        {
            const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var t = type; t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, Own, null, null, Type.EmptyTypes, null);
                if (p != null) return p;
            }
            foreach (var i in type.GetInterfaces())
            {
                var p = i.GetProperty(name);
                if (p != null) return p;
            }
            return null;
        }
    }
}
