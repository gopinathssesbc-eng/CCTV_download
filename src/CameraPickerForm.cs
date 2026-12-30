using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VbCctvDownloader
{
    public class CameraPickerForm : Form
    {
        private readonly NvrPair _pair;
        private CheckedListBox _clbNvr;
        private CheckedListBox _clbMc;
        private NumericUpDown _numNvr;
        private NumericUpDown _numMc;
        private CheckBox _chkIncludeMc;

        public CameraPickerForm(NvrPair pair)
        {
            _pair = pair;
            _pair.EnsureValidSelection();
            InitializeUi();
            PopulateLists();
        }

        private void InitializeUi()
        {
            Text = "Select Cameras - " + _pair.UnitName + " " + _pair.NvrCoachType;
            Size = new Size(560, 480);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = new Font("Segoe UI", 9.5f);

            var lblHeader = new Label
            {
                Text = string.Format("Configure cameras for {0} ({1}) — IP: {2}",
                    _pair.UnitName, _pair.NvrCoachType, string.IsNullOrEmpty(_pair.IpAddress) ? "Not set" : _pair.IpAddress),
                Location = new Point(16, 14),
                Size = new Size(510, 24),
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 58, 108)
            };

            var lblNvrCount = new Label { Text = _pair.NvrCoachType + " cameras:", Location = new Point(16, 48), AutoSize = true };
            _numNvr = new NumericUpDown { Location = new Point(125, 45), Width = 60, Minimum = 1, Maximum = 32, Value = _pair.NvrCameraCount };
            _numNvr.ValueChanged += (s, e) => PopulateLists();

            _chkIncludeMc = new CheckBox { Text = "Include paired MC", Location = new Point(220, 46), AutoSize = true, Checked = _pair.IncludeMc };
            _chkIncludeMc.CheckedChanged += (s, e) => { _numMc.Enabled = _chkIncludeMc.Checked; _clbMc.Enabled = _chkIncludeMc.Checked; PopulateLists(); };

            var lblMcCount = new Label { Text = "MC cameras:", Location = new Point(365, 48), AutoSize = true };
            _numMc = new NumericUpDown { Location = new Point(455, 45), Width = 60, Minimum = 1, Maximum = 32, Value = _pair.McCameraCount, Enabled = _pair.IncludeMc };
            _numMc.ValueChanged += (s, e) => PopulateLists();

            var grpNvr = new GroupBox
            {
                Text = _pair.NvrCoachType + " Coach Cameras (NVR Host)",
                Location = new Point(16, 80),
                Size = new Size(250, 285)
            };
            _clbNvr = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BorderStyle = BorderStyle.None };
            grpNvr.Controls.Add(_clbNvr);

            var grpMc = new GroupBox
            {
                Text = "Paired MC Coach Cameras",
                Location = new Point(278, 80),
                Size = new Size(250, 285)
            };
            _clbMc = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BorderStyle = BorderStyle.None, Enabled = _pair.IncludeMc };
            grpMc.Controls.Add(_clbMc);

            var btnAll = new Button { Text = "Select All", Location = new Point(16, 376), Size = new Size(92, 28) };
            btnAll.Click += (s, e) => SetChecks(_clbNvr, true);
            btnAll.Click += (s, e) => { if (_chkIncludeMc.Checked) SetChecks(_clbMc, true); };

            var btnNvrOnly = new Button { Text = _pair.NvrCoachType + " Only", Location = new Point(114, 376), Size = new Size(92, 28) };
            btnNvrOnly.Click += (s, e) => { SetChecks(_clbNvr, true); SetChecks(_clbMc, false); };

            var btnMcOnly = new Button { Text = "MC Only", Location = new Point(212, 376), Size = new Size(86, 28) };
            btnMcOnly.Click += (s, e) => { SetChecks(_clbNvr, false); if (_chkIncludeMc.Checked) SetChecks(_clbMc, true); };

            var btnNone = new Button { Text = "Clear", Location = new Point(304, 376), Size = new Size(70, 28) };
            btnNone.Click += (s, e) => { SetChecks(_clbNvr, false); SetChecks(_clbMc, false); };

            var btnOk = new Button
            {
                Text = "Apply",
                Location = new Point(358, 412),
                Size = new Size(84, 30),
                DialogResult = DialogResult.OK,
                BackColor = Color.FromArgb(24, 90, 175),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnOk.Click += BtnOk_Click;

            var btnCancel = new Button { Text = "Cancel", Location = new Point(448, 412), Size = new Size(80, 30), DialogResult = DialogResult.Cancel };

            Controls.AddRange(new Control[] { lblHeader, lblNvrCount, _numNvr, _chkIncludeMc, lblMcCount, _numMc, grpNvr, grpMc, btnAll, btnNvrOnly, btnMcOnly, btnNone, btnOk, btnCancel });
            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void PopulateLists()
        {
            var prevSelected = new HashSet<int>(_pair.SelectedCameras ?? new List<int>());
            int nvrCount = (int)_numNvr.Value;
            int mcCount = (int)_numMc.Value;

            _clbNvr.Items.Clear();
            for (int i = 1; i <= nvrCount; i++)
            {
                string label = string.Format("cam{0:D2}  ({1} Cam {2})", i, _pair.NvrCoachType, i);
                _clbNvr.Items.Add(label, prevSelected.Contains(i) || prevSelected.Count == 0);
            }

            _clbMc.Items.Clear();
            for (int j = 1; j <= mcCount; j++)
            {
                int globalCam = nvrCount + j;
                string label = string.Format("cam{0:D2}  (MC Cam {1})", globalCam, j);
                _clbMc.Items.Add(label, prevSelected.Contains(globalCam) || prevSelected.Count == 0);
            }
        }

        private void SetChecks(CheckedListBox clb, bool value)
        {
            for (int i = 0; i < clb.Items.Count; i++)
                clb.SetItemChecked(i, value);
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            _pair.NvrCameraCount = (int)_numNvr.Value;
            _pair.McCameraCount = (int)_numMc.Value;
            _pair.IncludeMc = _chkIncludeMc.Checked;

            var chosen = new List<int>();
            for (int i = 0; i < _clbNvr.Items.Count; i++)
                if (_clbNvr.GetItemChecked(i)) chosen.Add(i + 1);

            if (_pair.IncludeMc)
            {
                for (int j = 0; j < _clbMc.Items.Count; j++)
                    if (_clbMc.GetItemChecked(j)) chosen.Add(_pair.NvrCameraCount + j + 1);
            }

            _pair.SelectedCameras = chosen;
        }
    }
}
