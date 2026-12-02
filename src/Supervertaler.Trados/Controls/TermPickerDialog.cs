using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Supervertaler.Trados.Core;
using Supervertaler.Trados.Models;
using Supervertaler.Trados.Settings;

namespace Supervertaler.Trados.Controls
{
    /// <summary>
    /// The Alt+P TermPicker popup: a modal shell around <see cref="TermPickerControl"/>,
    /// which owns the list, the synonym expansion and the whole keyboard grammar.
    /// The same control is hosted by <see cref="TermPickerViewPart"/> as a dockable
    /// pane, so popup and pane can't drift apart.
    ///
    /// Rows with multiple target synonyms open expanded (Left collapses them) and
    /// show ▾/▸ in the # column. Enter, double-click or a term number inserts.
    /// </summary>
    public class TermPickerDialog : Form
    {
        private readonly TermPickerControl _picker;
        /// <summary>The shared settings instance, not a copy handed in.
        /// See <c>docs/design/settings-single-source-of-truth.md</c>.</summary>
        private TermLensSettings _settings => SettingsService.Current;

        /// <summary>The dialog currently on screen, if any - the global Escape
        /// hook closes it through this, because (measured in Studio 2026) the
        /// Escape key never reaches this form's ProcessCmdKey at all.</summary>
        internal static TermPickerDialog OpenInstance { get; private set; }

        /// <summary>The target term the user chose, or null if cancelled.</summary>
        public string SelectedTargetTerm { get; private set; }

        // Set when the user pressed 'e'; the editor is opened after this form
        // has closed (see OnFormClosed).
        private TermPickerEditEventArgs _pendingEdit;

        public TermPickerDialog(List<TermPickerMatch> matches)
        {
            Icon = IconHelper.AppIcon;
            // Sizes in 96-DPI pixels go through DialogScale.Pixels: AutoScaleMode.Dpi,
            // which this set before, scaled nothing. Not DialogScale.Apply: the
            // picker control is shared with the docked pane and scales itself,
            // and the saved size and column widths are already screen pixels.
            AutoScaleMode = AutoScaleMode.None;

            Text = "TermPicker";
            Size = new Size(DialogScale.Pixels(580), DialogScale.Pixels(400));
            MinimumSize = new Size(DialogScale.Pixels(400), DialogScale.Pixels(250));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            if (_settings.TermPickerWidth > 0 && _settings.TermPickerHeight > 0)
                Size = new Size(_settings.TermPickerWidth, _settings.TermPickerHeight);

            _picker = new TermPickerControl
            {
                Dock = DockStyle.Fill,
                ShowHint = false   // the dialog shows its own hint next to the buttons
            };
            _picker.InsertRequested += (s, e) =>
            {
                SelectedTargetTerm = e.TargetTerm;
                DialogResult = DialogResult.OK;
                Close();
            };
            // 'e' must close this modal popup BEFORE the term editor opens –
            // otherwise the editor appears behind it and looks frozen.
            _picker.EditRequested += (s2, e2) =>
            {
                _pendingEdit = e2;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            _picker.LoadMatches(matches);
            _picker.ApplyColumnWidths(_settings.TermPickerColumnWidths);

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = DialogScale.Pixels(44),
                Padding = new Padding(DialogScale.Pixels(8), DialogScale.Pixels(6), DialogScale.Pixels(8), DialogScale.Pixels(6))
            };

            var hintLabel = new Label
            {
                Text = "Enter inserts • ←/→ synonyms • I info (●) • E edit • Esc closes",
                Dock = DockStyle.Left,
                AutoSize = true,
                ForeColor = Color.FromArgb(120, 120, 120),
                Font = new Font("Segoe UI", 8.5f),
                TextAlign = ContentAlignment.MiddleLeft
            };

            var btnCancel = new Button
            {
                Text = "Cancel",
                Dock = DockStyle.Right,
                Width = DialogScale.Pixels(80),
                DialogResult = DialogResult.Cancel
            };

            var btnInsert = new Button
            {
                Text = "Insert",
                Dock = DockStyle.Right,
                Width = DialogScale.Pixels(80)
            };
            btnInsert.Click += (s, e) =>
            {
                var text = _picker.SelectedTargetTerm;
                if (string.IsNullOrEmpty(text)) return;
                SelectedTargetTerm = text;
                DialogResult = DialogResult.OK;
                Close();
            };

            bottomPanel.Controls.Add(hintLabel);
            bottomPanel.Controls.Add(btnCancel);
            bottomPanel.Controls.Add(btnInsert);

            Controls.Add(_picker);
            Controls.Add(bottomPanel);

            AcceptButton = null;
            CancelButton = btnCancel;
            DialogScale.FitToScreen(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            OpenInstance = this;
            _picker.FocusList();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            {
                _settings.TermPickerWidth = Width;
                _settings.TermPickerHeight = Height;
                _settings.TermPickerColumnWidths = _picker.GetColumnWidths();
                SettingsService.Save();
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (ReferenceEquals(OpenInstance, this)) OpenInstance = null;
            base.OnFormClosed(e);
            var edit = _pendingEdit;
            _pendingEdit = null;
            if (edit?.Entry != null)
                TermLensEditorViewPart.HandleEditCurrentTerm(edit.Entry, edit.AllEntries);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Escape closes the popup. The ListView swallows it before the
            // form's CancelButton mechanism gets a look-in, so handle it here.
            if (keyData == Keys.Escape)
            {
                // First Escape dismisses the details popup if it is showing;
                // only the next one closes this window.
                if (TermPickerControl.TryHideInfoPopup()) return true;
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            if (keyData == Keys.F1)
            {
                HelpSystem.OpenHelp(HelpSystem.Topics.TermPickerDialog);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
