using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Supervertaler.Core.SuperVault;

namespace Supervertaler.Trados.SuperVault
{
    /// <summary>
    /// "Language codes in the file", shared by the Export EverTM to TMX window and the EverTM browser's export:
    ///  - As stored: each unit keeps its own codes (nl, nl-NL, nl-BE...) and the direction it was stored in;
    ///  - One language pair: every unit written source &gt; target with one code per language (VaultExportCodes),
    ///    proposed from the codes the units carry (the commonest with a country, e.g. nl-NL) and editable.
    /// Under it, which codes and directions the chosen units have, read in the background (one GROUP BY, as long as a
    /// count), so the user sees what "nl &gt; en" lumps together before choosing. Sizes are 96-DPI pixels: the window it
    /// is in scales them (DialogScale).
    /// </summary>
    internal sealed class EverTmCodesPanel : TableLayoutPanel
    {
        readonly RadioButton _stored = new RadioButton
        {
            Text = "As stored: each translation unit keeps its own codes and direction (for a backup, or for another EverTM)",
            AutoSize = true, Margin = new Padding(0, 2, 0, 2),
        };
        readonly RadioButton _onePair = new RadioButton { Text = "One language pair:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 6, 2) };
        readonly ComboBox _source = Code(), _target = Code();
        readonly Label _arrow = new Label { Text = ">", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 0) };
        readonly Button _swap = new Button { Text = "Swap", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 1, 0, 1) };
        readonly Label _found = new Label { AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(0, 4, 0, 2) };
        readonly SynchronizationContext _ui;
        CancellationTokenSource _reading;
        VaultCodeCounts _counts;
        string _sourceLang, _targetLang;
        bool _sourceTyped, _targetTyped, _quiet;
        readonly bool _canSwap;
        // With Swap: the language the units were stored first with most often goes first, once per pair, until the user swaps.
        bool _directionSettled;

        /// <summary>The choice, the codes or what the units hold changed.</summary>
        public event EventHandler Changed;

        public EverTmCodesPanel(bool canSwap)
        {
            _canSwap = canSwap;
            _ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ColumnCount = 2;
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(new Label { Text = "Language codes in the file:", AutoSize = true, Margin = new Padding(0, 8, 0, 2) }, 0, 0);
            SetColumnSpan(GetControlFromPosition(0, 0), 2);
            Controls.Add(_stored, 0, 1);
            SetColumnSpan(_stored, 2);
            Controls.Add(_onePair, 0, 2);
            var codes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            codes.Controls.AddRange(new Control[] { _source, _arrow, _target });
            if (canSwap) codes.Controls.Add(_swap);
            Controls.Add(codes, 1, 2);
            Controls.Add(_found, 0, 3);
            SetColumnSpan(_found, 2);

            _stored.Checked = true;
            _stored.CheckedChanged += (s, e) => Raise();
            _onePair.CheckedChanged += (s, e) => { _source.Enabled = _target.Enabled = _swap.Enabled = _onePair.Checked; Raise(); };
            _source.Enabled = _target.Enabled = _swap.Enabled = false;
            _source.TextChanged += (s, e) => { if (!_quiet) { _sourceTyped = true; Raise(); } };
            _target.TextChanged += (s, e) => { if (!_quiet) { _targetTyped = true; Raise(); } };
            _swap.Click += (s, e) => Swap();
            Resize += (s, e) => FitFound();
            Disposed += (s, e) => { try { _reading?.Cancel(); } catch { } };
            Show(null);
        }

        static ComboBox Code() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 110, Margin = new Padding(0, 2, 6, 2) };

        /// <summary>One language pair chosen? When it is: every unit gets these codes, in this direction.</summary>
        public bool OnePair
        {
            get => _onePair.Checked && _sourceLang != null;
            set { if (value) _onePair.Checked = true; else _stored.Checked = true; }
        }

        /// <summary>The codes to write (VaultExport), or null for "as stored".</summary>
        public VaultExportCodes Codes => OnePair ? new VaultExportCodes { Source = _source.Text.Trim(), Target = _target.Text.Trim() } : null;

        /// <summary>What stops an export with this choice (the codes do not fit the pair), or null.</summary>
        public string Problem => Codes?.Problem(_sourceLang == null ? null : VaultIndex.PairKey(_sourceLang, _targetLang));

        /// <summary>
        /// Still reading the codes, with one pair chosen: the proposed codes are not in yet (10 s at 7 million units), so
        /// the window should not export yet. False again when the read ends, also when it fails.
        /// </summary>
        public bool Busy => OnePair && _busy;
        bool _busy;

        /// <summary>The units' codes as last read (null while reading or with all pairs).</summary>
        public VaultCodeCounts Counts => _counts;

        /// <summary>
        /// The pair the export is of, its source first (base languages, "nl", "en"); null for all language pairs, when
        /// only "as stored" is possible. Codes typed for another pair are replaced.
        /// </summary>
        public void SetPair(string sourceLang, string targetLang)
        {
            bool same = sourceLang != null && VaultIndex.PairKey(sourceLang, targetLang) == (_sourceLang == null ? null : VaultIndex.PairKey(_sourceLang, _targetLang));
            _sourceLang = sourceLang;
            _targetLang = targetLang;
            _onePair.Enabled = sourceLang != null;
            if (sourceLang == null) _stored.Checked = true;
            if (!same) { _sourceTyped = _targetTyped = _directionSettled = false; _counts = null; SetCodes(sourceLang ?? "", targetLang ?? ""); }
            Show(null);
            Raise();
        }

        /// <summary>Reads which codes the units <paramref name="filter"/> takes carry, in the background; a newer read stops this one.</summary>
        public void Read(string store, VaultFilter filter)
        {
            try { _reading?.Cancel(); } catch { }
            _counts = null;
            _busy = false;
            if (_sourceLang == null || store == null) { Show(null); Raise(); return; }
            var cts = new CancellationTokenSource();
            _reading = cts;
            _found.Text = "Reading the language codes of these translation units...";
            _busy = true;
            FitFound();
            Changed?.Invoke(this, EventArgs.Empty);
            filter = filter.Copy();
            Task.Run(() => filter.Codes(store, cts.Token)).ContinueWith(t => _ui.Post(_ =>
            {
                if (IsDisposed || cts.IsCancellationRequested) return;
                _busy = false;
                if (t.IsFaulted) { Changed?.Invoke(this, EventArgs.Empty); _found.Text = "Could not read the language codes: " + t.Exception?.GetBaseException().Message; FitFound(); return; }
                if (t.IsCanceled) { Raise(); return; }
                _counts = t.Result;
                if (_canSwap && !_directionSettled)
                {
                    _directionSettled = true;
                    _counts.BySource.TryGetValue(_sourceLang, out var s);
                    _counts.BySource.TryGetValue(_targetLang, out var o);
                    if (o > s) { Swap(); return; }
                }
                Show(_counts);
                Raise();
            }, null), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        void Show(VaultCodeCounts counts)
        {
            if (counts != null)
            {
                // Fill the boxes with the codes the units have; propose one unless the user typed their own.
                _quiet = true;
                try
                {
                    Fill(_source, counts, _sourceLang, !_sourceTyped);
                    Fill(_target, counts, _targetLang, !_targetTyped);
                }
                finally { _quiet = false; }
            }
            if (_sourceLang == null) _found.Text = "Choose one language pair to give the file one code per language.";
            else if (counts == null) { if (_reading == null || _reading.IsCancellationRequested) _found.Text = ""; }
            else if (counts.Units == 0) _found.Text = "";
            else
            {
                _found.Text = Summary(counts, _sourceLang, _targetLang, CultureInfo.CurrentCulture);
            }
            ShowProblem();
        }

        /// <summary>
        /// What the units hold, one fact per line:
        ///   These 6,630 translation units are stored with:
        ///   Dutch: nl-NL in all of them
        ///   English: en-GB in 5,784, en-US in 846
        ///   Direction: 2,105 Dutch &gt; English, 4,525 English &gt; Dutch
        /// </summary>
        internal static string Summary(VaultCodeCounts counts, string sourceLang, string targetLang, CultureInfo f)
        {
            string Codes(string lang)
            {
                var codes = counts.CodesOf(lang);
                if (codes.Count == 1) return codes[0].Code + (counts.Units == 1 ? "" : " in all of them");
                return string.Join(", ", codes.Select(c => c.Code + " in " + c.Units.ToString("N0", f)));
            }
            string s = LanguageName(sourceLang), t = LanguageName(targetLang);
            counts.BySource.TryGetValue(sourceLang, out var sourceFirst);
            counts.BySource.TryGetValue(targetLang, out var targetFirst);
            var directions = new System.Collections.Generic.List<string>();
            if (sourceFirst > 0) directions.Add(sourceFirst.ToString("N0", f) + " " + s + " > " + t);
            if (targetFirst > 0) directions.Add(targetFirst.ToString("N0", f) + " " + t + " > " + s);
            var nl = Environment.NewLine;
            return (counts.Units == 1 ? "This translation unit is" : "These " + VaultLibrary.Units(counts.Units, f) + " are") + " stored with:" + nl +
                   s + ": " + Codes(sourceLang) + nl +
                   t + ": " + Codes(targetLang) + nl +
                   "Direction: " + string.Join(", ", directions);
        }

        // "nl" -> "Dutch"; the code itself when Windows does not know it.
        static string LanguageName(string lang)
        {
            try { var c = CultureInfo.GetCultureInfo(lang); if (!string.IsNullOrEmpty(c.EnglishName) && !c.EnglishName.StartsWith("Unknown", StringComparison.Ordinal)) return c.EnglishName; }
            catch (CultureNotFoundException) { }
            return lang;
        }

        void Fill(ComboBox box, VaultCodeCounts counts, string lang, bool propose)
        {
            var typed = box.Text;
            box.Items.Clear();
            box.Items.AddRange(counts.CodesOf(lang).Select(c => (object)c.Code).ToArray());
            box.Text = propose ? counts.DefaultCode(lang) : typed;
        }

        void SetCodes(string source, string target)
        {
            _quiet = true;
            try { _source.Items.Clear(); _target.Items.Clear(); _source.Text = source; _target.Text = target; }
            finally { _quiet = false; }
        }

        void Swap()
        {
            if (_sourceLang == null) return;
            _directionSettled = true;
            string s = _source.Text, t = _target.Text;
            bool st = _sourceTyped, tt = _targetTyped;
            (_sourceLang, _targetLang) = (_targetLang, _sourceLang);
            _quiet = true;
            try
            {
                var items = _source.Items.Cast<object>().ToArray();
                _source.Items.Clear(); _source.Items.AddRange(_target.Items.Cast<object>().ToArray());
                _target.Items.Clear(); _target.Items.AddRange(items);
                _source.Text = t; _target.Text = s;
            }
            finally { _quiet = false; }
            (_sourceTyped, _targetTyped) = (tt, st);
            Show(_counts);
            Raise();
        }

        // A problem with the codes replaces the line about what is stored, in red, until it is put right.
        void ShowProblem()
        {
            var problem = Problem;
            _found.ForeColor = problem != null ? Color.Firebrick : Color.FromArgb(90, 90, 90);
            if (problem != null) _found.Text = problem;
            FitFound();
        }

        void Raise()
        {
            if (_found.ForeColor == Color.Firebrick && Problem == null) Show(_counts); else ShowProblem();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        void FitFound()
        {
            if (Width > 20) _found.MaximumSize = new Size(Width - 4, 0);
        }

        // Tests
        internal string SourceCode { get => _source.Text; set => _source.Text = value; }
        internal string TargetCode { get => _target.Text; set => _target.Text = value; }
        internal string FoundText => _found.Text;
        internal bool OnePairPossible => _onePair.Enabled;
        internal void SwapForTests() => Swap();
    }
}
