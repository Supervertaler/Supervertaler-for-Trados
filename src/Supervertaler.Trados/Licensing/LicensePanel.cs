using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Supervertaler.Trados.Licensing
{
    /// <summary>
    /// License management panel, shown as a tab in the Settings dialog.
    /// Handles activation, deactivation, and status display.
    /// </summary>
    public class LicensePanel : UserControl
    {
        // Both are pages on supervertaler.com that forward to whichever company
        // takes the payments, so a released plugin never holds that company's
        // address (Lemon Squeezy closes on 31 March 2027). The pages are
        // buy/index.html and manage/index.html in the Supervertaler-Website repo.
        private const string PurchaseUrl = "https://supervertaler.com/buy";
        private const string ManageUrl = "https://supervertaler.com/manage";
        internal const string TermsText = "By activating a licence, you agree to the Terms of Use.";

        private const int LeftPad = 16;
        private const int ContentWidth = 480;

        /// <summary>A distance at 96 DPI, scaled to the screen.</summary>
        private static int S(int at96) => Supervertaler.Trados.Core.DialogScale.Pixels(at96);
        private static Padding P(int l, int t, int r, int b) => new Padding(S(l), S(t), S(r), S(b));

        private Label _lblStatus;
        private Panel _statusBanner;
        private Label _statusText;

        // Trial / no-key state
        private Panel _activationPanel;
        private Label _lblForeignNote;
        private TextBox _txtLicenseKey;
        private Button _btnActivate;
        private LinkLabel _lnkBuy;

        // Licensed state
        private Panel _licensedPanel;
        private Label _lblKeyLabel;
        private Label _lblKeyValue;
        private Label _lblTierLabel;
        private Label _lblTierValue;
        private Label _lblStatusLabel;
        private Label _lblStatusValue;
        private Label _lblValidatedLabel;
        private Label _lblValidatedValue;
        private Button _btnDeactivate;
        private Button _btnRefresh;
        private LinkLabel _lnkManage;
            private bool _isProcessing;

        public LicensePanel()
        {
            BackColor = Color.White;
            Dock = DockStyle.Fill;

            // The width the controls are laid out for, set before any is added.
            // A control anchored to the right keeps the distance to the right
            // edge it had when it was added; built on the default 150 x 150 the
            // status banner kept a negative one and ran 346 px past the edge.
            Size = new Size(S(2 * LeftPad + ContentWidth), S(400));
            BuildUI();
            RefreshDisplay();

            // Unsubscribed in Dispose: the manager is a singleton, so without it
            // every Settings dialog ever opened stayed subscribed for the rest of
            // the session and was "refreshed" long after it had closed.
            LicenseManager.Instance.LicenseStateChanged += OnLicenseStateChanged;
            HandleCreated += (s, e) => RefreshDisplay();
        }

        // Raised on whichever thread changed the licence. Without a window there
        // is nothing to marshal to, and HandleCreated refreshes it when shown.
        private void OnLicenseStateChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
                BeginInvoke(new Action(RefreshDisplay));
            else
                RefreshDisplay();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                LicenseManager.Instance.LicenseStateChanged -= OnLicenseStateChanged;
            base.Dispose(disposing);
        }

        private void BuildUI()
        {
            // Every pixel number goes through S()/P(): AutoScaleMode.Dpi, which
            // this set before, scaled nothing, so at 250% the panel kept its
            // 480 px width - the plan wrapped onto three lines and Verify Now /
            // Deactivate were cut off (212). Fonts are in points and scale
            // by themselves.
            AutoScaleMode = AutoScaleMode.None;
            var font = new Font("Segoe UI", 9f);
            var headingFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            var smallFont = new Font("Segoe UI", 8.5f);
            var labelColor = Color.FromArgb(80, 80, 80);
            var valueColor = Color.FromArgb(40, 40, 40);

            int y = S(16);
            int leftPad = S(LeftPad);
            int contentWidth = S(ContentWidth);

            // ─── Status banner ──────────────────────────────────────
            _statusBanner = new Panel
            {
                Location = new Point(leftPad, y),
                // Taller so the bold "Licence active" text isn't clipped at the
                // bottom under high DPI + Windows text scaling.
                Size = new Size(contentWidth, S(48)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.FromArgb(230, 245, 230)
            };
            _statusBanner.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(200, 220, 200)))
                    e.Graphics.DrawRectangle(pen, 0, 0, _statusBanner.Width - 1, _statusBanner.Height - 1);
            };

            _statusText = new Label
            {
                Location = new Point(S(12), S(8)),
                AutoSize = true,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(40, 120, 40),
                BackColor = Color.Transparent
            };
            _statusBanner.Controls.Add(_statusText);
            Controls.Add(_statusBanner);
            y += S(50);

            // ─── Activation panel (shown during trial / expired) ────
            _activationPanel = new Panel
            {
                Location = new Point(leftPad, y),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(contentWidth, 0),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Visible = false
            };

            // Auto-sized rows, like the licensed panel below: the note takes
            // room only when it is shown, and nothing is placed by pixel.
            var activationGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Margin = Padding.Empty
            };
            activationGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _lblForeignNote = new Label
            {
                Text = LicenseManager.ForeignActivationNote,
                AutoSize = true,
                MaximumSize = new Size(contentWidth, 0),
                Font = font,
                ForeColor = Color.FromArgb(140, 100, 0),
                Margin = P(0, 0, 0, 12),
                Visible = false
            };

            var lblEnterKey = new Label
            {
                Text = "Licence key",
                AutoSize = true,
                Font = headingFont,
                ForeColor = Color.FromArgb(50, 50, 50),
                Margin = P(0, 0, 0, 6)
            };

            _txtLicenseKey = new TextBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Consolas", 9.5f),
                Margin = P(0, 0, 0, 8)
            };
            _txtLicenseKey.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !_isProcessing)
                {
                    e.SuppressKeyPress = true;
                    _ = ActivateAsync();
                }
            };

            _btnActivate = new Button
            {
                Text = "Activate",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = P(12, 4, 12, 4),
                Anchor = AnchorStyles.Left,
                Margin = P(0, 0, 16, 0),
                FlatStyle = FlatStyle.System
            };
            _btnActivate.Click += async (s, e) => await ActivateAsync();

            _lnkBuy = new LinkLabel
            {
                Text = "Buy a licence \u2192",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = Padding.Empty,
                Font = font,
                LinkColor = Color.FromArgb(40, 100, 180),
                ActiveLinkColor = Color.FromArgb(30, 80, 160)
            };

            // Two auto-sized cells, so the link sits centred beside the button
            // at any scaling.
            var activateRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty
            };
            activateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            activateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            activateRow.Controls.Add(_btnActivate, 0, 0);
            activateRow.Controls.Add(_lnkBuy, 1, 0);
            _lnkBuy.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(PurchaseUrl) { UseShellExecute = true }); }
                catch { }
            };

            // Said where activating happens: the licence is granted under the
            // terms of use.
            var lnkTerms = new LinkLabel
            {
                Text = TermsText,
                MaximumSize = new Size(contentWidth, 0),
                Margin = P(0, 10, 0, 0),
                AutoSize = true,
                Font = font,
                LinkColor = Color.FromArgb(40, 100, 180),
                ActiveLinkColor = Color.FromArgb(30, 80, 160)
            };
            lnkTerms.LinkArea = new LinkArea(
                TermsText.IndexOf("Terms of Use", StringComparison.Ordinal), "Terms of Use".Length);
            lnkTerms.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(LicenseManager.TermsOfUseUrl) { UseShellExecute = true }); }
                catch { }
            };

            // The open door: nobody should feel they have to crack the trial.
            var lnkHardship = new LinkLabel
            {
                Text = "Cost shouldn’t be a barrier – if the price is a problem for you, get in touch and we’ll work something out.",
                MaximumSize = new Size(contentWidth, 0),
                Margin = P(0, 14, 0, 0),
                AutoSize = true,
                Font = font,
                LinkColor = Color.FromArgb(40, 100, 180),
                ActiveLinkColor = Color.FromArgb(30, 80, 160)
            };
            lnkHardship.LinkArea = new LinkArea(
                lnkHardship.Text.IndexOf("get in touch", StringComparison.Ordinal), "get in touch".Length);
            lnkHardship.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo("https://beijer.uk/contact") { UseShellExecute = true }); }
                catch { }
            };

            activationGrid.Controls.Add(_lblForeignNote, 0, 0);
            activationGrid.Controls.Add(lblEnterKey, 0, 1);
            activationGrid.Controls.Add(_txtLicenseKey, 0, 2);
            activationGrid.Controls.Add(activateRow, 0, 3);
            activationGrid.Controls.Add(lnkTerms, 0, 4);
            activationGrid.Controls.Add(lnkHardship, 0, 5);
            _activationPanel.Controls.Add(activationGrid);
            Controls.Add(_activationPanel);

            // ─── Licensed panel (shown when key is active) ──────────
            _licensedPanel = new Panel
            {
                Location = new Point(leftPad, y),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(contentWidth, 0),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Visible = false
            };

            // AutoSize TableLayoutPanel: rows can't overlap and values can't clip
            // at high DPI (the old absolute ly increments + fixed valueX=110 did
            // both, especially with Windows text scaling on top).
            var licensedGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Margin = Padding.Empty
            };
            licensedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            licensedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label LicLabel(string text, Font f) => new Label
            {
                Text = text, AutoSize = true, Font = f, ForeColor = labelColor,
                Anchor = AnchorStyles.Left, Margin = P(0, 4, 14, 4)
            };
            Label LicValue(Font f, Color c) => new Label
            {
                AutoSize = true, Font = f, ForeColor = c,
                Anchor = AnchorStyles.Left, Margin = P(0, 4, 0, 4)
            };

            _lblTierLabel = LicLabel("Plan:", headingFont);
            _lblTierValue = LicValue(headingFont, valueColor);
            licensedGrid.Controls.Add(_lblTierLabel, 0, 0);
            licensedGrid.Controls.Add(_lblTierValue, 1, 0);

            _lblKeyLabel = LicLabel("Licence key:", smallFont);
            _lblKeyValue = LicValue(new Font("Consolas", 8.5f), valueColor);
            licensedGrid.Controls.Add(_lblKeyLabel, 0, 1);
            licensedGrid.Controls.Add(_lblKeyValue, 1, 1);

            _lblStatusLabel = LicLabel("Status:", smallFont);
            _lblStatusValue = LicValue(smallFont, valueColor);
            licensedGrid.Controls.Add(_lblStatusLabel, 0, 2);
            licensedGrid.Controls.Add(_lblStatusValue, 1, 2);

            _lblValidatedLabel = LicLabel("Last verified:", smallFont);
            _lblValidatedValue = LicValue(smallFont, labelColor);
            licensedGrid.Controls.Add(_lblValidatedLabel, 0, 3);
            licensedGrid.Controls.Add(_lblValidatedValue, 1, 3);

            _btnRefresh = new Button
            {
                Text = "Verify Now",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = P(12, 4, 12, 4),
                Margin = P(0, 10, 8, 0),
                FlatStyle = FlatStyle.System
            };
            _btnRefresh.Click += async (s, e) => await RefreshAsync();

            _btnDeactivate = new Button
            {
                Text = "Deactivate",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = P(12, 4, 12, 4),
                Margin = P(0, 10, 0, 0),
                FlatStyle = FlatStyle.System
            };
            _btnDeactivate.Click += async (s, e) => await DeactivateAsync();

            var licenseButtonFlow = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = Padding.Empty
            };
            licenseButtonFlow.Controls.Add(_btnRefresh);
            licenseButtonFlow.Controls.Add(_btnDeactivate);
            licensedGrid.Controls.Add(licenseButtonFlow, 0, 4);
            licensedGrid.SetColumnSpan(licenseButtonFlow, 2);

            _lnkManage = new LinkLabel
            {
                Text = "Manage subscription \u2192",
                AutoSize = true,
                Font = font,
                LinkColor = Color.FromArgb(40, 100, 180),
                ActiveLinkColor = Color.FromArgb(30, 80, 160),
                Margin = P(0, 12, 0, 0)
            };
            _lnkManage.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(ManageUrl) { UseShellExecute = true }); }
                catch { }
            };
            licensedGrid.Controls.Add(_lnkManage, 0, 5);
            licensedGrid.SetColumnSpan(_lnkManage, 2);

            _licensedPanel.Controls.Add(licensedGrid);
            Controls.Add(_licensedPanel);
        }

        // ─── Display Refresh ────────────────────────────────────────

        private void RefreshDisplay()
        {
            var mgr = LicenseManager.Instance;
            var tier = mgr.CurrentTier;

            // Shown with the key box in every state that has one.
            _lblForeignNote.Visible = mgr.ForeignActivationFound;

            switch (tier)
            {
                case LicenseTier.Trial:
                    ShowTrialState(mgr.TrialDaysRemaining);
                    break;

                case LicenseTier.Licensed:
                    ShowLicensedState(mgr);
                    break;

                case LicenseTier.Unknown:
                    ShowUnknownState(mgr.ForeignActivationFound);
                    break;

                case LicenseTier.None:
                default:
                    if (mgr.HasLicenseKey)
                        ShowExpiredState();
                    else
                        ShowExpiredTrialState();
                    break;
            }
        }

        private void ShowTrialState(int daysRemaining)
        {
            _statusBanner.BackColor = Color.FromArgb(220, 235, 255);
            _statusBanner.Invalidate();
            _statusText.Text = $"\u23f3  Trial: {daysRemaining} day{(daysRemaining == 1 ? "" : "s")} remaining";
            _statusText.ForeColor = Color.FromArgb(30, 80, 160);

            _activationPanel.Visible = true;
            _licensedPanel.Visible = false;
        }

        private void ShowLicensedState(LicenseManager mgr)
        {
            _statusBanner.BackColor = Color.FromArgb(230, 245, 230);
            _statusBanner.Invalidate();
            _statusText.Text = "\u2705  Licence active";
            _statusText.ForeColor = Color.FromArgb(40, 120, 40);

            // Show the Lemon Squeezy variant name if available, otherwise generic label
            var displayName = !string.IsNullOrWhiteSpace(mgr.VariantName)
                ? mgr.VariantName
                : "Supervertaler for Trados";
            _lblTierValue.Text = displayName;
            _lblKeyValue.Text = mgr.MaskedLicenseKey;
            _lblStatusValue.Text = "Active";
            _lblStatusValue.ForeColor = Color.FromArgb(40, 120, 40);

            var lastValidated = mgr.LastValidatedAt;
            if (lastValidated != DateTime.MinValue)
            {
                var ago = DateTime.UtcNow - lastValidated;
                if (ago.TotalMinutes < 2)
                    _lblValidatedValue.Text = "Just now";
                else if (ago.TotalHours < 1)
                    _lblValidatedValue.Text = $"{(int)ago.TotalMinutes} minutes ago";
                else if (ago.TotalDays < 1)
                    _lblValidatedValue.Text = $"{(int)ago.TotalHours} hours ago";
                else
                    _lblValidatedValue.Text = $"{(int)ago.TotalDays} days ago";
            }
            else
            {
                _lblValidatedValue.Text = "Never";
            }

            _activationPanel.Visible = false;
            _licensedPanel.Visible = true;
        }

        private void ShowExpiredState()
        {
            _statusBanner.BackColor = Color.FromArgb(255, 230, 230);
            _statusBanner.Invalidate();
            _statusText.Text = "\u274c  Licence expired";
            _statusText.ForeColor = Color.FromArgb(180, 40, 40);

            _activationPanel.Visible = true;
            _licensedPanel.Visible = false;
        }

        // The licence file could not be read, or this is the first session to
        // find another account's activation in it. Everything stays available;
        // the activation panel is shown so a key can be (re-)entered.
        private void ShowUnknownState(bool foreignActivation)
        {
            _statusBanner.BackColor = Color.FromArgb(255, 245, 215);
            _statusBanner.Invalidate();
            _statusText.Text = foreignActivation
                ? "⚠  Licence activated for another computer or account"
                : "⚠  Licence could not be read";
            _statusText.ForeColor = Color.FromArgb(140, 100, 0);

            _activationPanel.Visible = true;
            _licensedPanel.Visible = false;
        }

        private void ShowExpiredTrialState()
        {
            _statusBanner.BackColor = Color.FromArgb(255, 240, 220);
            _statusBanner.Invalidate();
            _statusText.Text = "\u23f3  Trial expired";
            _statusText.ForeColor = Color.FromArgb(160, 100, 20);

            _activationPanel.Visible = true;
            _licensedPanel.Visible = false;
        }

        // ─── Actions ────────────────────────────────────────────────

        private async Task ActivateAsync()
        {
            if (_isProcessing) return;
            _isProcessing = true;
            _btnActivate.Enabled = false;
            _btnActivate.Text = "...";

            try
            {
                var (success, message) = await LicenseManager.Instance.ActivateAsync(_txtLicenseKey.Text);

                if (success)
                {
                    _txtLicenseKey.Text = "";
                    RefreshDisplay();
                }

                MessageBox.Show(message, success ? "Activation Successful" : "Activation Failed",
                    MessageBoxButtons.OK,
                    success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            finally
            {
                _isProcessing = false;
                _btnActivate.Enabled = true;
                _btnActivate.Text = "Activate";
            }
        }

        private async Task DeactivateAsync()
        {
            if (_isProcessing) return;

            var confirm = MessageBox.Show(
                "Are you sure you want to deactivate this licence?\n\n" +
                "This will free up one of your activation slots.",
                "Deactivate Licence",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            _isProcessing = true;
            _btnDeactivate.Enabled = false;

            try
            {
                var (success, message) = await LicenseManager.Instance.DeactivateAsync();
                RefreshDisplay();
                MessageBox.Show(message, "Deactivation", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                _isProcessing = false;
                _btnDeactivate.Enabled = true;
            }
        }

        private async Task RefreshAsync()
        {
            if (_isProcessing) return;
            _isProcessing = true;
            _btnRefresh.Enabled = false;
            _btnRefresh.Text = "...";

            try
            {
                var (success, message) = await LicenseManager.Instance.ValidateOnlineAsync();
                RefreshDisplay();

                if (!success)
                    MessageBox.Show(message, "Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _isProcessing = false;
                _btnRefresh.Enabled = true;
                _btnRefresh.Text = "Verify Now";
            }
        }
    }
}
