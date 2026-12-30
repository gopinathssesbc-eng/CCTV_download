using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VbCctvDownloader
{
    public class ConnectionSetupForm : Form
    {
        private readonly RakeProfile _profile;
        private readonly Dictionary<string, RadioButton> _buRadios = new Dictionary<string, RadioButton>();
        private CheckedListBox _clbCoaches;
        private Label _lblSummary;
        private bool _updating;

        public string SelectedBu { get; private set; }

        public ConnectionSetupForm(RakeProfile profile, string currentBu)
        {
            _profile = profile;
            SelectedBu = string.IsNullOrWhiteSpace(currentBu) ? "BU1" : currentBu.Trim().ToUpperInvariant();
            InitializeUi();
            ApplyBuSelection();
        }

        private void InitializeUi()
        {
            Text = "Download Setup — Select Your BU & Coach(es)";
            Size = new Size(590, 500);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.FromArgb(245, 247, 250);

            var lblTitle = new Label
            {
                Text = "Quick Download Setup",
                Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 54, 99),
                Location = new Point(16, 12),
                AutoSize = true
            };

            // Step 1: Where are you downloading from?
            var grpBu = new GroupBox
            {
                Text = "1. Where are you downloading from? (Your connected BU)",
                Location = new Point(16, 44),
                Size = new Size(542, 74),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };

            var buOptions = new[]
            {
                new { Key = "BU1",  Text = "BU1" },
                new { Key = "BU2",  Text = "BU2" },
                new { Key = "BU5",  Text = "BU5" },
                new { Key = "BU6",  Text = "BU6" },
                new { Key = "NONE", Text = "Other / Remote" }
            };

            int x = 16;
            foreach (var opt in buOptions)
            {
                var rb = new RadioButton
                {
                    Text = opt.Text,
                    Location = new Point(x, 30),
                    AutoSize = true,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                    Checked = string.Equals(SelectedBu, opt.Key, StringComparison.OrdinalIgnoreCase),
                    Tag = opt.Key
                };
                rb.CheckedChanged += (s, e) =>
                {
                    if (rb.Checked)
                    {
                        SelectedBu = (string)rb.Tag;
                        ApplyBuSelection();
                    }
                };
                _buRadios[opt.Key] = rb;
                grpBu.Controls.Add(rb);
                x += (opt.Key == "NONE" ? 130 : 88);
            }

            // Step 2: Which coach(es) do you want to download?
            var grpCoach = new GroupBox
            {
                Text = "2. Which coach(es) do you want to download? (Auto-resolves IP)",
                Location = new Point(16, 128),
                Size = new Size(542, 270),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };

            var pnlQuick = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6, 4, 6, 2) };
            pnlQuick.Controls.Add(MakeBtn("All Coaches", () => SetChecks(n => true)));
            pnlQuick.Controls.Add(MakeBtn("Only My BU", () => SetChecks(n => string.Equals(n.UnitName, SelectedBu, StringComparison.OrdinalIgnoreCase))));
            pnlQuick.Controls.Add(MakeBtn("DTC + MC", () => SetChecks(n => n.NvrCoachType.Equals("DTC", StringComparison.OrdinalIgnoreCase))));
            pnlQuick.Controls.Add(MakeBtn("NDTC + MC", () => SetChecks(n => n.NvrCoachType.Equals("NDTC", StringComparison.OrdinalIgnoreCase))));
            pnlQuick.Controls.Add(MakeBtn("TC + MC", () => SetChecks(n => n.NvrCoachType.Equals("TC", StringComparison.OrdinalIgnoreCase))));
            pnlQuick.Controls.Add(MakeBtn("Clear", () => SetChecks(n => false)));

            _clbCoaches = new CheckedListBox
            {
                Dock = DockStyle.Fill,
                CheckOnClick = true,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f)
            };
            _clbCoaches.ItemCheck += (s, e) =>
            {
                if (_updating) return;
                BeginInvoke(new Action(UpdateSummary));
            };

            grpCoach.Controls.Add(_clbCoaches);
            grpCoach.Controls.Add(pnlQuick);

            _lblSummary = new Label
            {
                Location = new Point(18, 408),
                Size = new Size(340, 32),
                ForeColor = Color.FromArgb(40, 70, 110),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };

            var btnApply = new Button
            {
                Text = "Apply Selection",
                Location = new Point(342, 412),
                Size = new Size(126, 34),
                DialogResult = DialogResult.OK,
                BackColor = Color.FromArgb(24, 90, 175),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            btnApply.Click += BtnApply_Click;

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(476, 412),
                Size = new Size(82, 34),
                DialogResult = DialogResult.Cancel
            };

            Controls.AddRange(new Control[] { lblTitle, grpBu, grpCoach, _lblSummary, btnApply, btnCancel });
            AcceptButton = btnApply;
            CancelButton = btnCancel;
        }

        private Button MakeBtn(string text, Action onClick)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Padding = new Padding(4, 1, 4, 1),
                Margin = new Padding(2)
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private void ApplyBuSelection()
        {
            var prev = new HashSet<int>();
            if (_clbCoaches.Items.Count == _profile.Nvrs.Count)
            {
                for (int i = 0; i < _clbCoaches.Items.Count; i++)
                    if (_clbCoaches.GetItemChecked(i)) prev.Add(i);
            }
            else
            {
                for (int i = 0; i < _profile.Nvrs.Count; i++)
                    if (_profile.Nvrs[i].Selected) prev.Add(i);
            }

            _updating = true;
            _clbCoaches.Items.Clear();
            for (int i = 0; i < _profile.Nvrs.Count; i++)
            {
                var n = _profile.Nvrs[i];
                bool isSame = string.Equals(n.UnitName, SelectedBu, StringComparison.OrdinalIgnoreCase);
                string ip = isSame && !string.IsNullOrWhiteSpace(n.SameBuIp)
                    ? n.SameBuIp
                    : (!string.IsNullOrWhiteSpace(n.DifferentBuIp) ? n.DifferentBuIp : n.IpAddress);
                string mode = isSame ? "SAME BU" : "DIFF BU";
                string text = string.Format("{0,-4} {1,-5} (+MC)   {2,-15}  [{3}]", n.UnitName, n.NvrCoachType, ip, mode);
                _clbCoaches.Items.Add(text, prev.Contains(i));
            }
            _updating = false;
            UpdateSummary();
        }

        private void SetChecks(Func<NvrPair, bool> predicate)
        {
            _updating = true;
            for (int i = 0; i < _profile.Nvrs.Count && i < _clbCoaches.Items.Count; i++)
                _clbCoaches.SetItemChecked(i, predicate(_profile.Nvrs[i]));
            _updating = false;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int count = _clbCoaches.CheckedItems.Count;
            string buLabel = SelectedBu == "NONE" ? "Other / Remote" : SelectedBu;
            _lblSummary.Text = string.Format("From: {0}  |  Selected: {1} NVR pair(s)", buLabel, count);
        }

        private void BtnApply_Click(object sender, EventArgs e)
        {
            for (int i = 0; i < _profile.Nvrs.Count && i < _clbCoaches.Items.Count; i++)
            {
                _profile.Nvrs[i].Selected = _clbCoaches.GetItemChecked(i);
            }
            _profile.ApplyConnectedBu(SelectedBu);
        }
    }
}
