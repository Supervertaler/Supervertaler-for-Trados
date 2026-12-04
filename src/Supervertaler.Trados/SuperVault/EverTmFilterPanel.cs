using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Supervertaler.Core.SuperVault;

namespace Supervertaler.Trados.SuperVault
{
    /// <summary>
    /// The metadata filters the EverTM browser and the Export EverTM to TMX window share: a box per field (Project,
    /// Client, End client, Subject, Document, User) that a unit's value must contain, and created/changed dates. Each
    /// box lists the values EverTM holds when opened (at most 500, narrowed by what is typed: a field can have
    /// 100,000 values). Typing raises <see cref="FilterChanged"/>; the window decides when to run it.
    /// Sizes are 96-DPI pixels: the window it is in scales them (DialogScale).
    /// </summary>
    internal sealed class EverTmFilterPanel : TableLayoutPanel
    {
        /// <summary>The boxes, in screen order: the field, and its label.</summary>
        static readonly (string Field, string Label)[] Boxes =
        {
            (VaultFields.Project, "Project"), (VaultFields.Client, "Client"), (VaultFields.EndClient, "End client"),
            (VaultFields.Subject, "Subject"), (VaultFields.Document, "Document"), ("@user", "User"),
        };

        readonly string _store;
        readonly Dictionary<string, ComboBox> _boxes = new Dictionary<string, ComboBox>(StringComparer.Ordinal);
        readonly DateFilter _createdFrom = new DateFilter("Created from"), _createdTo = new DateFilter("to"),
                            _changedFrom = new DateFilter("Changed from"), _changedTo = new DateFilter("to");
        bool _quiet;

        public event EventHandler FilterChanged;

        public EverTmFilterPanel(string store)
        {
            _store = store;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Dock = DockStyle.Top;
            ColumnCount = 6;
            for (int i = 0; i < 3; i++)
            {
                ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            }
            int n = 0;
            foreach (var (field, label) in Boxes)
            {
                var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, MinimumSize = new Size(90, 0), Margin = new Padding(0, 2, 12, 2), Tag = field };
                box.DropDown += (s, e) => FillValues(box);
                box.TextChanged += (s, e) => Changed();
                _boxes[field] = box;
                Controls.Add(Caption(label), (n % 3) * 2, n / 3);
                Controls.Add(box, (n % 3) * 2 + 1, n / 3);
                n++;
            }
            AddDates(2, _createdFrom, _createdTo);
            AddDates(3, _changedFrom, _changedTo);
            foreach (var d in Dates)
            {
                d.Picker.ValueChanged += (s, e) => { if (d.Checked) Changed(); };
                d.Check.CheckedChanged += (s, e) => { d.Picker.Enabled = d.Checked; Changed(); };
            }
        }

        static Label Caption(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 6, 2) };

        DateFilter[] Dates => new[] { _createdFrom, _createdTo, _changedFrom, _changedTo };

        /// <summary>
        /// A date that applies when its check box is ticked. An ordinary CheckBox as the caption, not the picker's own
        /// ShowCheckBox: Windows draws that one as a small bitmap and stretches it, so it was blurred at 125% and above.
        /// </summary>
        sealed class DateFilter
        {
            public readonly CheckBox Check;
            public readonly DateTimePicker Picker = new DateTimePicker
            {
                Format = DateTimePickerFormat.Short, Width = 130, Enabled = false, Margin = new Padding(0, 2, 12, 2), Anchor = AnchorStyles.Left,
            };
            public DateFilter(string label)
            {
                Check = new CheckBox { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 6, 2) };
                Picker.AccessibleName = label;
            }
            public bool Checked { get => Check.Checked; set => Check.Checked = value; }
            public DateTime Value { get => Picker.Value; set => Picker.Value = value; }
        }

        void AddDates(int row, DateFilter from, DateFilter to)
        {
            Controls.Add(from.Check, 0, row);
            Controls.Add(from.Picker, 1, row);
            Controls.Add(to.Check, 2, row);
            Controls.Add(to.Picker, 3, row);
        }

        void Changed() { if (!_quiet) FilterChanged?.Invoke(this, EventArgs.Empty); }

        /// <summary>The values EverTM holds for the box's field, narrowed by what is typed. A small query (milliseconds).</summary>
        void FillValues(ComboBox box)
        {
            try
            {
                var typed = box.Text;
                var values = VaultBrowser.Values(_store, (string)box.Tag, string.IsNullOrWhiteSpace(typed) ? null : typed.Trim(), 500);
                _quiet = true;
                box.BeginUpdate();
                box.Items.Clear();
                box.Items.AddRange(values.Cast<object>().ToArray());
                box.EndUpdate();
                box.Text = typed;
            }
            catch (Exception ex) { Supervertaler.Trados.Core.DiagnosticLog.WriteAlways("EverTM", "Filter values: " + ex.Message); }
            finally { _quiet = false; }
        }

        /// <summary>Nothing typed, no date ticked.</summary>
        public bool IsEmpty => _boxes.Values.All(b => string.IsNullOrWhiteSpace(b.Text)) &&
                               !_createdFrom.Checked && !_createdTo.Checked && !_changedFrom.Checked && !_changedTo.Checked;

        /// <summary>Puts this panel's filters into <paramref name="f"/>: fields and user as "contains", dates as whole local days.</summary>
        public void ApplyTo(VaultFilter f)
        {
            foreach (var kv in _boxes)
            {
                var text = kv.Value.Text?.Trim();
                if (string.IsNullOrEmpty(text)) continue;
                if (kv.Key == "@user") f.User = text; else f.FieldsContaining[kv.Key] = text;
            }
            // A day is the user's own day: from its local midnight up to the next one, in UTC.
            DateTime? Start(DateFilter d) => d.Checked ? d.Value.Date.ToUniversalTime() : (DateTime?)null;
            DateTime? End(DateFilter d) => d.Checked ? d.Value.Date.AddDays(1).ToUniversalTime() : (DateTime?)null;
            f.CreatedFrom = Start(_createdFrom); f.CreatedTo = End(_createdTo);
            f.ChangedFrom = Start(_changedFrom); f.ChangedTo = End(_changedTo);
        }

        public void Clear()
        {
            _quiet = true;
            try
            {
                foreach (var b in _boxes.Values) b.Text = "";
                foreach (var d in Dates) d.Checked = false;
            }
            finally { _quiet = false; }
            Changed();
        }

        // Tests
        internal void SetText(string field, string text) => _boxes[field].Text = text;
        internal void SetChangedFrom(DateTime local) { _changedFrom.Value = local; _changedFrom.Checked = true; }
    }
}
