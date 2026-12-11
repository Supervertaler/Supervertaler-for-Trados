using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Supervertaler.Core.SuperVault;
using Supervertaler.Trados.SuperVault;

/// <summary>
/// The EverTM browser (EverTmBrowserForm) and the Export window's filters, driven as built, outside Studio:
///   browser            a scratch EverTM: the list, search, filters, sorting, Delete (applied, listed, re-searched),
///                      the tag markers, buttons inside the window at 100% and 150%; the export window's filtered count.
///   browser &lt;copy&gt;     speed on a COPY of a large EverTM (read-only: nothing is deleted): open, sort, search, scroll.
/// </summary>
static class BrowserChecks
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type FormType = typeof(SuperVaultProvider).Assembly.GetType("Supervertaler.Trados.SuperVault.EverTmBrowserForm", true);
    static readonly Type CodesDialogType = typeof(SuperVaultProvider).Assembly.GetType("Supervertaler.Trados.SuperVault.ExportCodesDialog", true);
    static System.Xml.XmlNamespaceManager Ns(System.Xml.XmlDocument d) { var m = new System.Xml.XmlNamespaceManager(d.NameTable); m.AddNamespace("xml", "http://www.w3.org/XML/1998/namespace"); return m; }
    static readonly Type ExportType = typeof(SuperVaultProvider).Assembly.GetType("Supervertaler.Trados.SuperVault.ExportChoiceDialog", true);

    static T Get<T>(object o, string name) => (T)o.GetType().GetProperty(name, Any).GetValue(o);
    static object Call(object o, string name, params object[] a) => o.GetType().GetMethod(name, Any).Invoke(o, a);

    static Form Open(VaultLibrary lib, float points = 9f)
    {
        var f = (Form)Activator.CreateInstance(FormType, Any, null, new object[] { lib }, null);
        if (Math.Abs(points - 9f) > 0.1f) f.Font = new Font("Segoe UI", points);
        f.StartPosition = FormStartPosition.Manual;
        f.Location = new Point(-10000, -10000);
        f.Show();
        return f;
    }

    static DataGridView Grid(Form f) => Get<DataGridView>(f, "Grid");
    static string Status(Form f) => Get<string>(f, "Status");

    /// <summary>Pumps messages until the list has finished searching (Status no longer "Searching..." or "Reading..."). Returns the time it took.</summary>
    static long Settle(Form f, int seconds = 60)
    {
        var sw = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(10); }
        while ((Status(f).StartsWith("Searching") || Status(f).StartsWith("Reading") || Status(f) == "") && sw.Elapsed.TotalSeconds < seconds);
        Application.DoEvents();
        return sw.ElapsedMilliseconds;
    }

    /// <summary>
    /// Calls the browser's <paramref name="method"/>, which shows a dialog modally; once a form of type
    /// <paramref name="dialogType"/> is open, runs <paramref name="act"/> in it. "ok", or what went wrong.
    /// A dialog still open after 15 s is closed so the check cannot hang.
    /// </summary>
    static string ModalThen(Form browser, string method, string dialogType, Action<Form> act)
    {
        string result = "the dialog never opened";
        var sw = Stopwatch.StartNew();
        var t = new System.Windows.Forms.Timer { Interval = 50 };
        t.Tick += (s, e) =>
        {
            var d = Application.OpenForms.Cast<Form>().FirstOrDefault(x => x.GetType().Name == dialogType && x.Visible);
            if (d == null) { if (sw.Elapsed.TotalSeconds > 15) t.Stop(); return; }
            t.Stop();
            if (d.Owner != browser) result = "owned by " + (d.Owner?.Name ?? "nothing");
            else if (d.Left > -2000) result = "on screen at " + d.Location;
            else
            {
                try { act(d); result = "ok"; }
                catch (Exception ex) { result = (ex.InnerException ?? ex).Message; }
            }
            if (!d.IsDisposed && d.Visible) d.Close();
        };
        var hook = FormType.GetField("BeforeDialogForTests", Any);
        hook.SetValue(browser, (Action<Form>)(d => { d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-10000, -10000); d.ShowInTaskbar = false; }));
        t.Start();
        try { Call(browser, method); }
        finally { t.Stop(); t.Dispose(); hook.SetValue(browser, null); }
        return result;
    }

    static void Wait(Func<bool> done, int seconds = 30)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.Elapsed.TotalSeconds < seconds) { Application.DoEvents(); Thread.Sleep(20); }
    }

    static string Cell(Form f, int row, int col)
    {
        var g = Grid(f);
        return Convert.ToString(g.Rows[row].Cells[col].FormattedValue);
    }

    public static void Run(string scratch, Action<bool, string> check)
    {
        Console.WriteLine("EverTM browser: a scratch EverTM");
        // An exception inside a window message would otherwise open WinForms' own error window, off screen, and hang.
        Exception uiError = null;
        ThreadExceptionEventHandler onUiError = (s, e) => { uiError = uiError ?? e.Exception; Console.WriteLine("  UI exception: " + e.Exception); };
        Application.ThreadException += onUiError;
        var lib = VaultLibrary.For(Path.Combine(scratch, "browser"));
        lib.Import((store, p, c) =>
        {
            using (var w = new VaultStore.Writer(store))
            {
                VaultUnitInfo I(int day, string client, string project)
                {
                    var i = new VaultUnitInfo { Created = new DateTime(2026, 3, day, 9, 0, 0, DateTimeKind.Utc), Changed = new DateTime(2026, 3, day, 9, 0, 0, DateTimeKind.Utc), ChangedBy = "tester", CreatedBy = "tester" };
                    if (client != null) i.Add(VaultFields.Client, client);
                    if (project != null) i.Add(VaultFields.Project, project);
                    return i;
                }
                w.Add("en-GB", "The pump starts.", "nl-NL", "De pomp start.", "studio", null, I(1, "Acme", "PROJ-001"));
                w.Add("nl-NL", "De klep sluit.", "en-GB", "The valve closes.", "studio", null, I(2, "Acme", "PROJ-002"));
                w.Add("en", "Press <g id=\"1\">Start</g id=\"1\"> now<x id=\"2\"/>.", "nl", "Druk nu op <g id=\"1\">Start</g id=\"1\"><x id=\"2\"/>.", "tmx:a.tmx", null, I(3, "Other", null));
                for (int n = 0; n < 500; n++) w.Add("en", "Filler sentence number " + n + ".", "nl", "Vulzin nummer " + n + ".", "workbench");
                w.Add("de", "Die Pumpe.", "nl", "De pomp.", "workbench");
                w.Commit();
                return w.Result;
            }
        }, null, CancellationToken.None);
        lib.Build(null, CancellationToken.None);


        // The browser is modeless, so the UI thread's current context is the host's. Open it under one that is not
        // WinForms' (a subclass, which WinForms does not replace): a finished search used to run on a pool thread then,
        // make a window there and break closing the browser.
        var hostContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new NotWinForms());
        var form = Open(lib);
        int uiThread = Thread.CurrentThread.ManagedThreadId, offThread = 0;
        foreach (var c in new[] { (Control)form }.Concat(AllControls(form)))
        {
            var name = c.GetType().Name + " '" + c.Text + "'";
            c.HandleCreated += (s, e) => { if (Thread.CurrentThread.ManagedThreadId != uiThread) { offThread++; Console.WriteLine("  window made off the UI thread: " + name + Environment.NewLine + Environment.StackTrace); } };
        }
        try
        {
            var f = form;
            long ms = Settle(f);
            var g = Grid(f);
            check(g.RowCount == 503, $"opens on the largest pair, en > nl: 503 rows ({g.RowCount}, {ms} ms): {Status(f)}");
            check(Cell(f, 0, 0) == "Press ‹1›Start‹/1› now‹2/›.", "newest changed first; tags as markers: " + Cell(f, 0, 0));
            check(Cell(f, 0, 1) == "Druk nu op ‹1›Start‹/1›‹2/›.", "the target's tags carry the same numbers: " + Cell(f, 0, 1));
            check(Cell(f, 1, 0) == "The valve closes." && Cell(f, 1, 1) == "De klep sluit.", "a unit stored nl > en is shown en > nl");
            check(Cell(f, 1, 3) == "Acme" && Cell(f, 1, 2) == "PROJ-002" && Cell(f, 1, 9) == "tester", "fields and Changed by in their columns");
            check(Cell(f, 1, 6) == VaultHolding.OriginText("studio"), "Where from: " + Cell(f, 1, 6));
            check(Cell(f, 400, 0).StartsWith("Filler sentence"), "rows far down are read when shown: " + Cell(f, 400, 0));

            Get<TextBox>(f, "SearchBox").Text = "pomp";
            Call(f, "RunNow"); Settle(f);
            check(Grid(f).RowCount == 1 && Cell(f, 0, 1) == "De pomp start.", "search 'pomp' (either side; the de-nl unit is another pair): " + Status(f));
            check(Status(f).StartsWith("1 of 503"), "the status says how many of how many: " + Status(f));
            check(Get<ComboBox>(f, "PairBox").Text.EndsWith(", all variants)"), "the pair says it lumps the variants together: " + Get<ComboBox>(f, "PairBox").Text);
            using (var d = (Form)Activator.CreateInstance(CodesDialogType, Any, null, new object[] { lib.StorePath, new VaultFilter { Pair = "en|nl", SourceLang = "nl", Search = "pomp" }, "nl", "en", 1L }, null))
            {
                d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-10000, -10000);
                d.Show();
                var panel = Get<object>(d, "CodesPanel");
                Wait(() => Get<string>(panel, "FoundText").Contains(" stored with:"), 10);
                var c = (VaultExportCodes)panel.GetType().GetProperty("Codes").GetValue(panel);
                check(c != null && c.Source == "nl-NL" && c.Target == "en-GB", "Export these to TMX: one pair by default, as the list shows it (nl > en, no Swap): " + c?.Source + " > " + c?.Target);
                Shot(d, "export-these");
                d.Close();
            }
            Shot(f, "browser-search");
            var matches = (System.Collections.IList)FormType.GetMethod("Matches", Any).Invoke(null, new object[] { "Pomp, POMP en pompen; Ëpomp", "pomp" });
            check(matches.Count == 4, "the search term is highlighted wherever it occurs, A to Z in any case: " + matches.Count + " of 4");
            var accent = (System.Collections.IList)FormType.GetMethod("Matches", Any).Invoke(null, new object[] { "Émile", "émile" });
            check(accent.Count == 0, "and, like the search, accented capitals are not folded");
            var tip = ((ToolTip)FormType.GetField("_tips", Any).GetValue(f)).GetToolTip((Button)FormType.GetField("_export", Any).GetValue(f));
            check(tip.Contains("not only the selected ones"), "Export these to TMX... says what it exports");
            Get<TextBox>(f, "SearchBox").Text = "";
            var filters = Get<object>(f, "Filters");
            Call(filters, "SetText", VaultFields.Client, "acm");
            Call(f, "RunNow"); Settle(f);
            check(Grid(f).RowCount == 2, "Client contains 'acm' (case ignored): 2 rows, got " + Grid(f).RowCount);
            Call(filters, "SetText", VaultFields.Project, "002");
            Call(f, "RunNow"); Settle(f);
            check(Grid(f).RowCount == 1 && Cell(f, 0, 0) == "The valve closes.", "and Project contains '002': the valve");
            Call(filters, "Clear");
            Call(f, "RunNow"); Settle(f);
            check(Grid(f).RowCount == 503, "Clear filters: all 503 again");

            Call(f, "SortForTests", 0); Settle(f);
            check(Cell(f, 0, 0) == "Filler sentence number 0.", "sort by Source, A to Z: " + Cell(f, 0, 0));
            check(Grid(f).Columns[0].HeaderCell.SortGlyphDirection == SortOrder.Ascending, "the heading shows the sort");
            Call(f, "SortForTests", 0); Settle(f);
            check(Cell(f, 0, 0) == "The valve closes.", "clicked again: Z to A: " + Cell(f, 0, 0));

            // Delete the pump: through VaultLibrary.Remove, applied in the background, then searched again.
            Get<TextBox>(f, "SearchBox").Text = "pump";
            Call(f, "RunNow"); Settle(f);
            Grid(f).ClearSelection();
            Grid(f).Rows[0].Selected = true;
            Call(f, "DeleteForTests");
            check(Status(f).StartsWith("Deleted a translation"), "Delete says what it did: " + Status(f));
            Wait(() => lib.RemovalsWaiting() == 0 && !Status(f).StartsWith("Deleted") && !Status(f).StartsWith("Searching"));
            check(Grid(f).RowCount == 0, "once applied, the list is searched again and the pump is gone: " + Status(f));
            check(lib.Removed(0, out _).Count == 1, "listed under Removed translations");
            check(lib.Lookup(VaultMarkup.Parse("The pump starts."), "en", "nl", 70, 5).Count == 0, "the index no longer offers it");

            // 213: the browser's own way to Removed translations and to the EverTM window. Both open modally over it
            // (off screen, centred on the browser); a timer acts in them and closes them, and gives up after 15 s.
            check(((Button)FormType.GetField("_removed", Any).GetValue(f)).Visible && ((Button)FormType.GetField("_settings", Any).GetValue(f)).Visible,
                  "the browser has Removed translations... and EverTM Settings...");
            var tips = (ToolTip)FormType.GetField("_tips", Any).GetValue(f);
            check(tips.GetToolTip((Button)FormType.GetField("_settings", Any).GetValue(f)).Contains("rebuild the index") &&
                  tips.GetToolTip((Button)FormType.GetField("_removed", Any).GetValue(f)).Contains("Restore"),
                  "and each says what it opens");
            string removedSeen = ModalThen(f, "ShowRemoved", "RemovedTranslationsDialog", d =>
            {
                d.GetType().GetMethod("RestoreForTests").Invoke(d, null);
                d.Close();
            });
            check(removedSeen == "ok", "Removed translations... opens over the browser; Restore there: " + removedSeen);
            Wait(() => lib.RemovalsWaiting() == 0 && Grid(f).RowCount == 1 && !Status(f).StartsWith("Searching"));
            check(Grid(f).RowCount == 1 && Cell(f, 0, 0) == "The pump starts.", "and once applied the browser searches again: the pump is back (" + Grid(f).RowCount + " rows)");
            // Deleted again: the export checks below count on 502.
            Grid(f).ClearSelection();
            if (Grid(f).RowCount == 1) { Grid(f).Rows[0].Selected = true; Call(f, "DeleteForTests"); }
            Wait(() => lib.RemovalsWaiting() == 0 && Grid(f).RowCount == 0 && !Status(f).StartsWith("Searching"));
            check(Grid(f).RowCount == 0, "deleted again");
            string evertmSeen = ModalThen(f, "ShowEverTmWindow", "SuperVaultDialog", d =>
            {
                ((Button)d.GetType().GetField("_browse", Any).GetValue(d)).PerformClick();
                // Close() on a modal dialog sets its result; the modal loop hides it once this returns.
                if (d.DialogResult == DialogResult.None) throw new Exception("its Browse... did not close it");
            });
            check(evertmSeen == "ok", "EverTM Settings... opens EverTM Settings over the browser, and its Browse... goes back to the browser: " + evertmSeen);
            check(f.Visible && !f.IsDisposed, "the browser is still open");

            // Delete refuses more than MaxDelete rows (each is its own removal).
            Get<TextBox>(f, "SearchBox").Text = "";
            Call(f, "RunNow"); Settle(f);
            check((int)FormType.GetField("MaxDelete", Any).GetValue(null) == 1000, "at most 1,000 rows deleted at once");
        }
        catch (Exception ex)
        {
            check(false, "unexpected, in the browser: " + ex);
        }
        finally
        {
            try { form.Close(); form.Dispose(); }
            catch (Exception ex) { check(false, "closing the browser: " + ex.Message); }
            SynchronizationContext.SetSynchronizationContext(hostContext);
        }
        check(offThread == 0 && uiError == null, "under a host context that is not WinForms', every window is made on the UI thread and closing is clean" +
                                                  (uiError != null ? ": " + uiError.Message : ""));
        Application.ThreadException -= onUiError;

        foreach (var (scale, points) in new[] { ("100%", 9f), ("150%", 13.5f) })
            using (var f = Open(lib, points))
            {
                Settle(f);
                var cut = AllControls(f).Where(b => (b is Button || b is ComboBox || b is TextBox || b is DateTimePicker) && b.Visible &&
                                                    !f.ClientRectangle.Contains(f.RectangleToClient(b.RectangleToScreen(b.ClientRectangle)))).Select(b => b.Text + "(" + b.GetType().Name + ")").ToList();
                check(cut.Count == 0, $"browser at {scale}: every button and box inside the window" + (cut.Count > 0 ? "; cut off: " + string.Join(", ", cut) : ""));
                Shot(f, "browser-" + scale.TrimEnd('%'));
                f.Close();
            }

        Console.WriteLine("Export TMX: the filters");
        using (var e = (Form)Activator.CreateInstance(ExportType, Any, null, new object[] { lib.StorePath }, null))
        {
            e.StartPosition = FormStartPosition.Manual; e.Location = new Point(-10000, -10000);
            e.Show();
            Wait(() => Get<int>(e, "PairChoices") > 0);
            Call(e, "ChoosePair", "en|nl");
            Call(Get<object>(e, "Filters"), "SetText", VaultFields.Client, "Other");
            Wait(() => Get<string>(e, "TotalText") == "1 translation unit to export", 10);
            check(Get<string>(e, "TotalText") == "1 translation unit to export", "a Client filter: counted in the background: " + Get<string>(e, "TotalText"));
            var filter = Get<VaultFilter>(e, "Filter");
            var tmx = Path.Combine(scratch, "other.tmx");
            var r = VaultExport.Export(lib.StorePath, tmx, filter, null, CancellationToken.None);
            check(r.Units == 1 && File.ReadAllText(tmx).Contains("Druk nu op"), "and the export takes exactly that unit");
            Call(Get<object>(e, "Filters"), "Clear");
            Wait(() => Get<string>(e, "TotalText") != "Counting..." && Get<string>(e, "TotalText") != "1 translation unit to export", 10);
            check(Get<string>(e, "TotalText") == "502 translation units to export", "filters cleared: the pair's count again: " + Get<string>(e, "TotalText"));
            // Language codes: as stored by default; one pair proposes a code with a country, from what the units carry.
            var codes = Get<object>(e, "CodesPanel");
            Wait(() => Get<string>(codes, "FoundText").Contains(" stored with:"), 10);
            check(Get<string>(codes, "FoundText") == string.Join(Environment.NewLine, "These 502 translation units are stored with:", "English: en in 501, en-GB in 1", "Dutch: nl in 501, nl-NL in 1", "Direction: 501 English > Dutch, 1 Dutch > English"),
                  "the export window says which codes and directions the units have: " + Get<string>(codes, "FoundText"));
            check(Get<VaultExportCodes>(e, "Codes") == null, "as stored by default (a backup)");
            codes.GetType().GetProperty("OnePair").SetValue(codes, true);
            var chosen = Get<VaultExportCodes>(e, "Codes");
            check(chosen != null && chosen.Source == "en-GB" && chosen.Target == "nl-NL", "one pair proposes en-GB > nl-NL (commonest with a country; en is stored first more often): " + chosen?.Source + " > " + chosen?.Target);
            codes.GetType().GetProperty("TargetCode", Any).SetValue(codes, "de-DE");
            check(!Get<bool>(e, "ExportEnabled") && Get<string>(codes, "FoundText").Contains("not the two languages"), "a code of another language: Export... is off, and it says why: " + Get<string>(codes, "FoundText"));
            codes.GetType().GetProperty("TargetCode", Any).SetValue(codes, "nl-BE");
            check(Get<bool>(e, "ExportEnabled") && Get<string>(codes, "FoundText").Contains(" stored with:"), "put right: on again");
            var be = Path.Combine(scratch, "en-nl-be.tmx");
            VaultExport.Export(lib.StorePath, be, Get<VaultFilter>(e, "Filter"), null, CancellationToken.None, Get<VaultExportCodes>(e, "Codes"));
            var beDoc = new System.Xml.XmlDocument(); beDoc.Load(be);
            check(beDoc.SelectNodes("//tu[@srclang='en-GB']").Count == 502 && beDoc.SelectNodes("//tuv[@xml:lang='nl-BE']", Ns(beDoc)).Count == 502 &&
                  beDoc.SelectSingleNode("//tu[tuv[1]/seg='The valve closes.']") != null, "the file: all 502 en-GB > nl-BE, the unit stored nl > en turned round");
            Call(codes, "SwapForTests");
            check(Get<VaultExportCodes>(e, "Codes").Source == "nl-BE", "Swap puts Dutch first");
            Call(e, "ChoosePair", (string)null);
            check(!(bool)codes.GetType().GetProperty("OnePairPossible", Any).GetValue(codes) && Get<VaultExportCodes>(e, "Codes") == null, "all language pairs: only as stored");
            Call(e, "ChoosePair", "en|nl");
            var cut = AllControls(e).Where(b => (b is Button || b is ComboBox || b is DateTimePicker) && b.Visible && !e.ClientRectangle.Contains(e.RectangleToClient(b.RectangleToScreen(b.ClientRectangle)))).Select(b => b.Text).ToList();
            check(cut.Count == 0, "export window: every button and box inside it" + (cut.Count > 0 ? "; cut off: " + string.Join(", ", cut) : ""));
            Shot(e, "export-filters");
            e.Close();
        }
    }

    /// <summary>Speed on a COPY of a large EverTM: nothing is changed (no Delete, no Edit).</summary>
    public static int Scale(string copy)
    {
        if (!File.Exists(copy)) { Console.WriteLine("No such file: " + copy); return 2; }
        if (Path.GetFullPath(copy).IndexOf(@"\SynologyDrive\", StringComparison.OrdinalIgnoreCase) >= 0) { Console.WriteLine("Refusing: pass a copy, not the synced EverTM."); return 2; }
        var folder = Path.GetDirectoryName(Path.GetFullPath(copy));
        var lib = VaultLibrary.For(folder);
        if (!string.Equals(Path.GetFullPath(lib.StorePath), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("The copy must be named evertm.db, in a folder of its own: " + lib.StorePath);
            return 2;
        }
        long before = GC.GetTotalMemory(true);
        var sw = Stopwatch.StartNew();
        using (var f = Open(lib))
        {
            Settle(f, 300);
            var g = Grid(f);
            Console.WriteLine($"open, newest first:      {g.RowCount,12:N0} rows in {sw.ElapsedMilliseconds,6} ms   {Status(f)}");
            void Time(string what, Action a)
            {
                var t = Stopwatch.StartNew();
                a();
                Settle(f, 300);
                using (var bmp = new Bitmap(f.Width, f.Height)) f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                Console.WriteLine($"{what,-24} {Grid(f).RowCount,12:N0} rows in {t.ElapsedMilliseconds,6} ms");
            }
            int rows = g.RowCount;
            var rc = Stopwatch.StartNew();
            g.RowCount = 0; g.RowCount = rows;
            Console.WriteLine($"{"the grid's RowCount alone:",-24} {rows,12:N0} rows in {rc.ElapsedMilliseconds,6} ms");
            Time("scroll to the middle:", () => g.FirstDisplayedScrollingRowIndex = g.RowCount / 2);
            Time("scroll to the end:", () => g.FirstDisplayedScrollingRowIndex = g.RowCount - 1);
            Time("sort by Source:", () => Call(f, "SortForTests", 0));
            Time("sort by Client:", () => Call(f, "SortForTests", 3));
            Time("search 'zwenkwiel':", () => { Get<TextBox>(f, "SearchBox").Text = "zwenkwiel"; Call(f, "RunNow"); });
            Time("search cleared:", () => { Get<TextBox>(f, "SearchBox").Text = ""; Call(f, "RunNow"); });
            var t2 = Stopwatch.StartNew();
            Get<TextBox>(f, "SearchBox").Text = "the"; Call(f, "RunNow");
            Thread.Sleep(200); Application.DoEvents();
            Get<TextBox>(f, "SearchBox").Text = "zwenkwiel"; Call(f, "RunNow");
            Settle(f, 300);
            Console.WriteLine($"{"typing over a search:",-24} {Grid(f).RowCount,12:N0} rows in {t2.ElapsedMilliseconds,6} ms (the first search stopped)");
            Console.WriteLine($"managed memory while open: {(GC.GetTotalMemory(true) - before) / 1048576.0:N0} MB; process private bytes {Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0:N0} MB");
            f.Close();
        }
        return 0;
    }

    static void Shot(Form f, string name)
    {
        var shots = Environment.GetEnvironmentVariable("SVCHECK_SHOTS");
        if (string.IsNullOrEmpty(shots)) return;
        using (var bmp = new Bitmap(f.Width, f.Height))
        {
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(Path.Combine(shots, name + ".png"));
        }
    }

    sealed class NotWinForms : SynchronizationContext { }

    static IEnumerable<Control> AllControls(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(AllControls(x)));
}
