using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace VbCctvDownloader
{
    public static class CameraCatalog
    {
        public static readonly string[] AllOptions = new[]
        {
            "ALL (All Cameras)",
            "DWC01",
            "DWC02",
            "DWC03",
            "DWC04",
            "GWC01",
            "GWC02",
            "PAC01",
            "PAC02",
            "CC01",
            "CC02",
            "FCAM",
            "LPFCAM",
            "RPFCAM"
        };

        public static readonly string[] IndividualCameras = new[]
        {
            "DWC01",
            "DWC02",
            "DWC03",
            "DWC04",
            "GWC01",
            "GWC02",
            "PAC01",
            "PAC02",
            "CC01",
            "CC02",
            "FCAM",
            "LPFCAM",
            "RPFCAM"
        };

        public static bool IsAll(string selected)
        {
            return string.IsNullOrWhiteSpace(selected) ||
                   selected.Trim().StartsWith("ALL", StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> ParseList(string selected)
        {
            if (IsAll(selected)) return new List<string>();
            return selected.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .ToList();
        }

        public static string FormatSummary(IEnumerable<string> selected)
        {
            var list = (selected ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            if (list.Count == 0 || list.Count >= IndividualCameras.Length)
                return "ALL (All Cameras)";
            return string.Join(", ", list);
        }

        public static bool MatchesAnyCamera(string itemName, string selectedCsv)
        {
            var targets = ParseList(selectedCsv);
            if (targets.Count == 0) return true;
            return targets.Any(t => MatchesCameraName(itemName, t));
        }

        // Matches coach group ("DTC/TC/NDTC" or "MC") against VMT labels like
        // "DWC01-BU4MC2-235291-cam09" or "FCAM-BU4DTC-235291-cam17" or Player tree "BU4MC2-235291".
        public static bool MatchesCoachGroup(string itemName, string coachGroup)
        {
            if (string.IsNullOrWhiteSpace(coachGroup)) return true;
            string group = coachGroup.Trim().ToUpperInvariant();
            string upper = (itemName ?? "").ToUpperInvariant();

            if (group == "MC")
                return Regex.IsMatch(upper, @"(?:^|[-_\s])(?:BU\d+)?MC\d*(?:$|[-_\s])");

            if (group.Contains("DTC") || group.Contains("TC"))
            {
                bool hasMc = Regex.IsMatch(upper, @"(?:^|[-_\s])(?:BU\d+)?MC\d*(?:$|[-_\s])");
                if (hasMc) return false;
                return Regex.IsMatch(upper, @"(?:^|[-_\s])(?:BU\d+)?(?:NDTC|DTC|TC)\d*(?:$|[-_\s])");
            }
            return true;
        }

        public static bool MatchesCoachAndCamera(string itemName, string coachGroup, string selectedCsv)
        {
            return MatchesCoachGroup(itemName, coachGroup) && MatchesAnyCamera(itemName, selectedCsv);
        }

        // Exact token match so "FCAM" never falsely matches "LPFCAM" or "RPFCAM".
        // Works on both NVR list items ("FCAM-BU4DTC-235291-cam17") and Player tree leaves ("GWC01").
        public static bool MatchesCameraName(string itemName, string targetCamera)
        {
            if (IsAll(targetCamera)) return true;
            if (string.IsNullOrWhiteSpace(itemName)) return false;

            string raw = itemName.Trim().ToUpperInvariant();
            string target = targetCamera.Trim().ToUpperInvariant();

            // First token before '-' or whitespace
            string prefix = raw.Split(new[] { '-', ' ', '_' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? raw;
            if (prefix == target) return true;

            // Also tolerate "DWC 1" vs "DWC01"
            string normalizedRaw = NormalizeCameraCode(prefix);
            string normalizedTarget = NormalizeCameraCode(target);
            return normalizedRaw == normalizedTarget;
        }

        public static string NormalizeCameraCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "";
            string c = code.Trim().ToUpperInvariant().Replace(" ", "");
            var m = Regex.Match(c, @"^([A-Z]+)(\d+)$");
            if (m.Success)
            {
                int num;
                if (int.TryParse(m.Groups[2].Value, out num))
                    return m.Groups[1].Value + num.ToString("D2");
            }
            return c;
        }
    }

    public class NvrPair
    {
        public bool Selected { get; set; }
        public string UnitName { get; set; }        // e.g. "BU1", "BU2", "BU5", "BU6"
        public string NvrCoachType { get; set; }    // "DTC", "NDTC", or "TC"
        public string IpAddress { get; set; }       // Active resolved IP (auto-computed from ConnectedBu)
        public string SameBuIp { get; set; }        // IP when accessing from the same BU
        public string DifferentBuIp { get; set; }   // IP when accessing from a different BU
        public string AccessMode { get; set; }      // "Same BU" or "Diff BU"
        public int NvrCameraCount { get; set; }     // DTC=13, NDTC=10, TC=8
        public int McCameraCount { get; set; }      // 8
        public bool IncludeMc { get; set; }
        public List<int> SelectedCameras { get; set; } // 1-based global camera numbers (1..Nvr+Mc)
        public string Status { get; set; }
        public string PingStatus { get; set; }

        public NvrPair()
        {
            Selected = true;
            IncludeMc = true;
            NvrCameraCount = 8;
            McCameraCount = 8;
            SameBuIp = "";
            DifferentBuIp = "";
            AccessMode = "Diff BU";
            SelectedCameras = new List<int>();
            Status = "Ready";
            PingStatus = "Not checked";
        }

        public string ResolveIp(string connectedBu)
        {
            bool isSameBu = !string.IsNullOrWhiteSpace(connectedBu) &&
                            string.Equals(connectedBu.Trim(), (UnitName ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

            AccessMode = isSameBu ? "Same BU" : "Diff BU";
            if (isSameBu && !string.IsNullOrWhiteSpace(SameBuIp))
                IpAddress = SameBuIp.Trim();
            else if (!isSameBu && !string.IsNullOrWhiteSpace(DifferentBuIp))
                IpAddress = DifferentBuIp.Trim();
            else if (!string.IsNullOrWhiteSpace(IpAddress))
                IpAddress = IpAddress.Trim();
            else if (!string.IsNullOrWhiteSpace(SameBuIp))
                IpAddress = SameBuIp.Trim();
            else
                IpAddress = (DifferentBuIp ?? "").Trim();

            return IpAddress;
        }

        public int TotalCameras
        {
            get { return NvrCameraCount + (IncludeMc ? McCameraCount : 0); }
        }

        public string PairLabel
        {
            get
            {
                if (IncludeMc)
                    return string.Format("{0}: {1} ({2}) + MC ({3})", UnitName, NvrCoachType, NvrCameraCount, McCameraCount);
                return string.Format("{0}: {1} ({2})", UnitName, NvrCoachType, NvrCameraCount);
            }
        }

        public void EnsureValidSelection()
        {
            if (SelectedCameras == null || SelectedCameras.Count == 0)
            {
                SelectedCameras = Enumerable.Range(1, TotalCameras).ToList();
            }
            else
            {
                SelectedCameras = SelectedCameras
                    .Where(c => c >= 1 && c <= TotalCameras)
                    .Distinct()
                    .OrderBy(c => c)
                    .ToList();
            }
        }

        public string CameraSummary()
        {
            EnsureValidSelection();
            if (SelectedCameras.Count == TotalCameras)
                return string.Format("All ({0})", TotalCameras);
            if (SelectedCameras.Count == 0)
                return "None";
            return string.Format("{0} / {1} cams", SelectedCameras.Count, TotalCameras);
        }

        public static int DefaultCameraCount(string coachType)
        {
            string t = (coachType ?? "").Trim().ToUpperInvariant();
            if (t == "DTC") return 13;
            if (t == "NDTC") return 10;
            return 8;
        }
    }

    public class RakeProfile
    {
        public string Name { get; set; }
        public List<NvrPair> Nvrs { get; set; }

        public RakeProfile()
        {
            Name = "Default 16-Coach Rake";
            Nvrs = new List<NvrPair>();
        }

        public static RakeProfile CreateDefault16Coach(bool loadDefaultIpsFromVmt)
        {
            var profile = new RakeProfile { Name = "16-Coach VB Rake (BU1/BU2/BU5/BU6)" };
            var defs = new[]
            {
                new { Unit = "BU1", Type = "DTC",  DiffIp = "10.160.65.22",  SameIp = "10.32.1.22" },
                new { Unit = "BU1", Type = "TC",   DiffIp = "10.160.67.22",  SameIp = "10.32.3.22" },
                new { Unit = "BU2", Type = "TC",   DiffIp = "10.160.131.22", SameIp = "10.32.3.22" },
                new { Unit = "BU2", Type = "NDTC", DiffIp = "10.160.130.22", SameIp = "10.32.2.22" },
                new { Unit = "BU5", Type = "NDTC", DiffIp = "10.160.194.22", SameIp = "10.32.2.23" },
                new { Unit = "BU5", Type = "TC",   DiffIp = "10.160.195.22", SameIp = "10.32.3.22" },
                new { Unit = "BU6", Type = "TC",   DiffIp = "10.161.3.22",   SameIp = "10.32.3.22" },
                new { Unit = "BU6", Type = "DTC",  DiffIp = "10.161.1.22",   SameIp = "10.32.1.22" }
            };

            foreach (var d in defs)
            {
                int nvrCams = NvrPair.DefaultCameraCount(d.Type);
                int mcCams = 8;
                var pair = new NvrPair
                {
                    Selected = true,
                    UnitName = d.Unit,
                    NvrCoachType = d.Type,
                    SameBuIp = d.SameIp,
                    DifferentBuIp = d.DiffIp,
                    IpAddress = d.DiffIp,
                    AccessMode = "Diff BU",
                    NvrCameraCount = nvrCams,
                    McCameraCount = mcCams,
                    IncludeMc = true,
                    SelectedCameras = Enumerable.Range(1, nvrCams + mcCams).ToList(),
                    Status = "Ready",
                    PingStatus = "Not checked"
                };
                profile.Nvrs.Add(pair);
            }

            if (loadDefaultIpsFromVmt)
            {
                TryImportNvrsInfoXml(@"C:\VMT\NVRs_Info.xml", profile);
            }

            return profile;
        }

        public void ApplyConnectedBu(string connectedBu)
        {
            foreach (var n in Nvrs)
            {
                n.ResolveIp(connectedBu);
            }
        }

        public static int TryImportNvrsInfoXml(string xmlPath, RakeProfile profile)
        {
            if (profile == null || !File.Exists(xmlPath))
                return 0;

            int updated = 0;
            try
            {
                var doc = new XmlDocument();
                doc.Load(xmlPath);
                if (doc.DocumentElement == null)
                    return 0;

                var parsed = new List<Tuple<string, string, string>>();
                foreach (XmlNode node in doc.DocumentElement.ChildNodes)
                {
                    if (node.NodeType != XmlNodeType.Element) continue;
                    string val = (node.InnerText ?? "").Trim();
                    // Expected format e.g. BU1-DTC_10.32.1.22
                    var m = Regex.Match(val, @"^(BU\d+)-([A-Za-z0-9]+)_(\d{1,3}(?:\.\d{1,3}){3})$");
                    if (m.Success)
                    {
                        parsed.Add(Tuple.Create(
                            m.Groups[1].Value.ToUpperInvariant(),
                            m.Groups[2].Value.ToUpperInvariant(),
                            m.Groups[3].Value));
                    }
                }

                for (int i = 0; i < parsed.Count; i++)
                {
                    var item = parsed[i];
                    var existing = profile.Nvrs.FirstOrDefault(n =>
                        string.Equals(n.UnitName, item.Item1, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(n.NvrCoachType, item.Item2, StringComparison.OrdinalIgnoreCase));

                    if (existing != null)
                    {
                        existing.IpAddress = item.Item3;
                        updated++;
                    }
                    else if (i < profile.Nvrs.Count)
                    {
                        profile.Nvrs[i].UnitName = item.Item1;
                        profile.Nvrs[i].NvrCoachType = item.Item2;
                        profile.Nvrs[i].NvrCameraCount = NvrPair.DefaultCameraCount(item.Item2);
                        profile.Nvrs[i].IpAddress = item.Item3;
                        profile.Nvrs[i].EnsureValidSelection();
                        updated++;
                    }
                }
            }
            catch
            {
                // Ignore malformed XML and let caller handle 0 count
            }
            return updated;
        }
    }

    public class AppSettings
    {
        public string VmtExePath { get; set; }
        public string VmtShortcutPath { get; set; }
        public string FfmpegPath { get; set; }
        public string RawSourceFolder { get; set; }
        public string OutputRootFolder { get; set; }
        public string Mp4ExportFolder { get; set; }
        public bool AutoExportViaVmt { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public bool RememberCredentials { get; set; }
        public bool AutoConvertMp4 { get; set; }
        public bool KeepRawAfterConvert { get; set; }
        public bool WatchTempFolderDuringBatch { get; set; }
        public bool GuidedFallbackOnUnmatchedUi { get; set; }
        public string ActiveProfileName { get; set; }
        public string ConnectedBu { get; set; }   // "BU1", "BU2", "BU5", "BU6", or "NONE"
        public string TargetBu { get; set; }      // "BU1", "BU2", "BU5", "BU6"
        public string TargetCoachType { get; set; } // "DTC", "NDTC", "TC"
        public string SelectedCamera { get; set; } // "ALL (All Cameras)", "DWC01", ..., "RPFCAM"
        public string VmtVersionMode { get; set; } // "Auto", "0C", or "Standard"
        public int ActionDelayMs { get; set; }
        public int LoginTimeoutSeconds { get; set; }

        public AppSettings()
        {
            VmtExePath = @"C:\VMT\Vmt.exe";
            VmtShortcutPath = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\VMT\Video Management Tool - VMT_M.lnk";
            FfmpegPath = @"C:\VMT\ffmpeg.exe";
            RawSourceFolder = @"C:\VMT\Temp_Data";
            OutputRootFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "VB_CCTV_Downloads");
            Mp4ExportFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "VB_CCTV_Downloads", "MP4_Exports");
            AutoExportViaVmt = false;
            Username = "admin";
            Password = "admin";
            RememberCredentials = true;
            AutoConvertMp4 = true;
            KeepRawAfterConvert = true;
            WatchTempFolderDuringBatch = false;
            GuidedFallbackOnUnmatchedUi = true;
            ActiveProfileName = "16-Coach VB Rake (BU1/BU2/BU5/BU6)";
            ConnectedBu = "";
            TargetBu = "BU1";
            TargetCoachType = "DTC";
            SelectedCamera = "ALL (All Cameras)";
            VmtVersionMode = "0C";
            ActionDelayMs = 400;
            LoginTimeoutSeconds = 30;
        }
    }

    public class ControlSelector
    {
        public string[] AutomationIds { get; set; }
        public string[] NameContains { get; set; }
        public string ControlType { get; set; } // "Edit", "Button", "CheckBox", "ComboBox", "Text", "Window"

        public ControlSelector()
        {
            AutomationIds = new string[0];
            NameContains = new string[0];
            ControlType = "";
        }
    }

    public class AutomationMap
    {
        public string LoginWindowTitleContains { get; set; }
        public ControlSelector UsernameBox { get; set; }
        public ControlSelector PasswordBox { get; set; }
        public ControlSelector LoginButton { get; set; }

        public string NvrWindowTitleContains { get; set; }
        public ControlSelector NvrIpBox { get; set; }
        public ControlSelector NvrConnectButton { get; set; }
        public ControlSelector VideoDownloadButton { get; set; }

        public AutomationMap()
        {
            LoginWindowTitleContains = "Login";
            UsernameBox = new ControlSelector
            {
                AutomationIds = new[] { "tbName", "txtUser", "txtUsername", "tbUser", "UserName", "Username" },
                NameContains = new[] { "name", "user", "login" },
                ControlType = "Edit"
            };
            PasswordBox = new ControlSelector
            {
                AutomationIds = new[] { "txtPassword", "txtPass", "pbPassword", "PasswordBox", "Password" },
                NameContains = new[] { "pass" },
                ControlType = "Edit"
            };
            LoginButton = new ControlSelector
            {
                AutomationIds = new[] { "btnLogin", "btnOk", "btnAccept", "btnEnter", "btnSignIn" },
                NameContains = new[] { "login", "sign in", "accept", "ok", "enter" },
                ControlType = "Button"
            };

            NvrWindowTitleContains = "NVR Connection Settings";
            NvrIpBox = new ControlSelector
            {
                AutomationIds = new[] { "txtIP", "txtIpAddress", "txtAddress", "IpAddress" },
                NameContains = new[] { "ip", "address" },
                ControlType = "Edit"
            };
            NvrConnectButton = new ControlSelector
            {
                AutomationIds = new[] { "btnConnect", "btnAccept", "btnOk" },
                NameContains = new[] { "connect", "accept", "ok" },
                ControlType = "Button"
            };
            VideoDownloadButton = new ControlSelector
            {
                AutomationIds = new[] { "btnDownload", "btnVideoDownload", "btnExport" },
                NameContains = new[] { "video download", "download", "export" },
                ControlType = "Button"
            };
        }
    }

    public class RawVideoFile
    {
        public string FullPath { get; set; }
        public string FileName { get; set; }
        public string Location { get; set; }
        public string Coach { get; set; }
        public string CoachNumber { get; set; }
        public string Camera { get; set; }      // e.g. "cam12"
        public int CameraNumber { get; set; }
        public DateTime? Timestamp { get; set; }
        public long SizeBytes { get; set; }
        public bool HasExistingMp4 { get; set; }
        public string TargetMp4Path { get; set; }
        public string Status { get; set; }

        public string SizeDisplay
        {
            get { return FormatSize(SizeBytes); }
        }

        public static string FormatSize(long bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 1024.0) return string.Format("{0:0.00} GB", mb / 1024.0);
            return string.Format("{0:0.0} MB", mb);
        }

        public string DateDisplay
        {
            get { return Timestamp.HasValue ? Timestamp.Value.ToString("yyyy-MM-dd") : "Unknown"; }
        }

        public string TimeDisplay
        {
            get { return Timestamp.HasValue ? Timestamp.Value.ToString("HH:mm") : "--:--"; }
        }

        // Pattern observed in C:\VMT\Temp_Data and C:\VMT\LogFile.txt:
        // CC02-BU1DTC-235291-cam12-20261229-2300-1798565400alarm00000000_0
        // GWC02-BU1MC1-235363-cam19-20261027-1000-1793075400alarm00000000_0
        private static readonly Regex FilePattern = new Regex(
            @"^(?<loc>[^-]+)-(?<coach>[^-]+)-(?<num>\d+)-cam(?<cam>\d+)-(?<date>\d{8})-(?<time>\d{4})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FolderPattern = new Regex(
            @"^(?<loc>[^-]+)-(?<coach>[^-]+)-(?<num>\d+)-cam(?<cam>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static RawVideoFile Parse(string fullPath, string outputRootFolder)
        {
            var fi = new FileInfo(fullPath);
            var item = new RawVideoFile
            {
                FullPath = fi.FullName,
                FileName = fi.Name,
                SizeBytes = fi.Exists ? fi.Length : 0,
                Location = "",
                Coach = "UNKNOWN",
                CoachNumber = "",
                Camera = "cam00",
                CameraNumber = 0,
                Status = "Pending"
            };

            var m = FilePattern.Match(fi.Name);
            if (m.Success)
            {
                item.Location = m.Groups["loc"].Value.ToUpperInvariant();
                item.Coach = m.Groups["coach"].Value.ToUpperInvariant();
                item.CoachNumber = m.Groups["num"].Value;
                int camNum;
                if (int.TryParse(m.Groups["cam"].Value, out camNum))
                {
                    item.CameraNumber = camNum;
                    item.Camera = "cam" + camNum.ToString("D2");
                }
                DateTime dt;
                if (DateTime.TryParseExact(
                    m.Groups["date"].Value + m.Groups["time"].Value,
                    "yyyyMMddHHmm",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out dt))
                {
                    item.Timestamp = dt;
                }
            }
            else
            {
                // Fallback from parent folder name if filename omits camera/coach prefix
                string parentName = fi.Directory != null ? fi.Directory.Name : "";
                var fm = FolderPattern.Match(parentName);
                if (fm.Success)
                {
                    item.Location = fm.Groups["loc"].Value.ToUpperInvariant();
                    item.Coach = fm.Groups["coach"].Value.ToUpperInvariant();
                    item.CoachNumber = fm.Groups["num"].Value;
                    int camNum;
                    if (int.TryParse(fm.Groups["cam"].Value, out camNum))
                    {
                        item.CameraNumber = camNum;
                        item.Camera = "cam" + camNum.ToString("D2");
                    }
                }
                if (fi.Exists)
                    item.Timestamp = fi.LastWriteTime;
            }

            string dateFolder = item.Timestamp.HasValue ? item.Timestamp.Value.ToString("yyyy-MM-dd") : "Undated";
            string targetDir = Path.Combine(outputRootFolder ?? "", item.Coach, dateFolder, item.Camera);
            string baseName = fi.Name;
            if (baseName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                baseName = baseName.Substring(0, baseName.Length - 4);
            item.TargetMp4Path = Path.Combine(targetDir, baseName + ".mp4");
            item.HasExistingMp4 = File.Exists(item.TargetMp4Path) || File.Exists(fullPath + ".mp4");
            if (item.HasExistingMp4)
                item.Status = "MP4 Exists";

            return item;
        }
    }

    public class DetectedCameraInfo
    {
        public string CameraCode { get; set; }
        public string Coach { get; set; }
        public string Channel { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }

        public string SizeDisplay
        {
            get { return RawVideoFile.FormatSize(TotalBytes); }
        }

        public string TimeRangeDisplay
        {
            get
            {
                if (!StartTime.HasValue) return "Unknown";
                if (!EndTime.HasValue || EndTime.Value == StartTime.Value)
                    return StartTime.Value.ToString("dd-MM-yyyy HH:mm");
                if (StartTime.Value.Date == EndTime.Value.Date)
                    return string.Format("{0:dd-MM-yyyy HH:mm} - {1:HH:mm}", StartTime.Value, EndTime.Value);
                return string.Format("{0:dd-MM-yyyy HH:mm} - {1:dd-MM-yyyy HH:mm}", StartTime.Value, EndTime.Value);
            }
        }
    }

    public class RawFolderAnalysis
    {
        public string FolderPath { get; set; }
        public List<RawVideoFile> Files { get; set; }
        public List<DetectedCameraInfo> Cameras { get; set; }
        public long TotalBytes { get; set; }
        public DateTime? OverallStart { get; set; }
        public DateTime? OverallEnd { get; set; }

        public RawFolderAnalysis()
        {
            Files = new List<RawVideoFile>();
            Cameras = new List<DetectedCameraInfo>();
        }
    }

    public class DownloadQueueRow
    {
        public bool Enabled { get; set; }
        public string IpAddress { get; set; }
        public string CoachGroup { get; set; }  // "DTC/TC/NDTC" or "MC"
        public string CamerasCsv { get; set; }  // "ALL (All Cameras)" or "GWC01, DWC02, FCAM"
        public string FromHour { get; set; }    // 24-hour "HH:00"
        public string ToHour { get; set; }      // 24-hour "HH:00"
        public string DateText { get; set; }    // "dd-MM-yyyy"
        public string PingStatus { get; set; }
        public string Status { get; set; }

        public DownloadQueueRow()
        {
            Enabled = true;
            IpAddress = "";
            CoachGroup = "DTC/TC/NDTC";
            CamerasCsv = "ALL (All Cameras)";
            FromHour = "08:00";
            ToHour = "09:00";
            DateText = DateTime.Today.ToString("dd-MM-yyyy");
            PingStatus = "Not checked";
            Status = "Ready";
        }
    }

    public class ExportQueueRow
    {
        public bool Enabled { get; set; }
        public string RawFolder { get; set; }
        public string ExportFolder { get; set; }
        public string CamerasCsv { get; set; }
        public string Status { get; set; }

        public ExportQueueRow()
        {
            Enabled = true;
            RawFolder = "";
            ExportFolder = "";
            CamerasCsv = "ALL (All Cameras)";
            Status = "Ready";
        }
    }

    public static class Storage
    {
        public static string AppDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static string SettingsPath { get { return Path.Combine(AppDir, "settings.json"); } }
        public static string ProfilesPath { get { return Path.Combine(AppDir, "profiles.json"); } }
        public static string QueuePath { get { return Path.Combine(AppDir, "download_queue.json"); } }
        public static string ExportQueuePath { get { return Path.Combine(AppDir, "export_queue.json"); } }
        public static string AutomationMapPath { get { return Path.Combine(AppDir, "automation_map.json"); } }
        public static string LogPath { get { return Path.Combine(AppDir, "vb_cctv_downloader.log"); } }
        public static string UiDumpPath { get { return Path.Combine(AppDir, "vmt_ui_dump.txt"); } }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 10 * 1024 * 1024 };
        }

        public static T LoadJson<T>(string path, Func<T> defaultFactory)
        {
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var obj = CreateSerializer().Deserialize<T>(json);
                    if (obj != null) return obj;
                }
            }
            catch
            {
                // Fall back to defaults on corrupt config
            }
            return defaultFactory();
        }

        public static void SaveJson<T>(string path, T data)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            string json = PrettyPrintJson(CreateSerializer().Serialize(data));
            File.WriteAllText(path, json);
        }

        public static List<RakeProfile> LoadProfiles()
        {
            var list = LoadJson(ProfilesPath, () => new List<RakeProfile>());
            if (list.Count == 0)
            {
                list.Add(RakeProfile.CreateDefault16Coach(false));
                SaveJson(ProfilesPath, list);
            }
            bool migrated = false;
            foreach (var p in list)
            {
                if (p.Nvrs == null) p.Nvrs = new List<NvrPair>();
                // Migrate legacy template (no SameBuIp / DifferentBuIp yet) to the exact BU1/BU2/BU5/BU6 table
                if (p.Name == "16-Coach VB Rake (Template)" && p.Nvrs.All(n => string.IsNullOrEmpty(n.SameBuIp) && string.IsNullOrEmpty(n.DifferentBuIp)))
                {
                    var updated = RakeProfile.CreateDefault16Coach(false);
                    p.Name = updated.Name;
                    p.Nvrs = updated.Nvrs;
                    migrated = true;
                }
                foreach (var n in p.Nvrs)
                {
                    if (n.SameBuIp == null) n.SameBuIp = "";
                    if (n.DifferentBuIp == null) n.DifferentBuIp = "";
                    n.EnsureValidSelection();
                }
            }
            if (migrated)
                SaveJson(ProfilesPath, list);
            return list;
        }

        public static List<DownloadQueueRow> LoadQueue()
        {
            var list = LoadJson(QueuePath, () => new List<DownloadQueueRow>());
            if (list == null) list = new List<DownloadQueueRow>();
            foreach (var r in list)
            {
                if (string.IsNullOrWhiteSpace(r.CoachGroup)) r.CoachGroup = "DTC/TC/NDTC";
                if (string.IsNullOrWhiteSpace(r.CamerasCsv)) r.CamerasCsv = "ALL (All Cameras)";
                if (string.IsNullOrWhiteSpace(r.FromHour)) r.FromHour = "08:00";
                if (string.IsNullOrWhiteSpace(r.ToHour)) r.ToHour = "09:00";
                if (string.IsNullOrWhiteSpace(r.DateText)) r.DateText = DateTime.Today.ToString("dd-MM-yyyy");
                if (string.IsNullOrWhiteSpace(r.Status)) r.Status = "Ready";
                if (string.IsNullOrWhiteSpace(r.PingStatus)) r.PingStatus = "Not checked";
            }
            return list;
        }

        public static void SaveQueue(List<DownloadQueueRow> rows)
        {
            SaveJson(QueuePath, rows ?? new List<DownloadQueueRow>());
        }

        public static List<ExportQueueRow> LoadExportQueue()
        {
            var list = LoadJson(ExportQueuePath, () => new List<ExportQueueRow>());
            if (list == null) list = new List<ExportQueueRow>();
            foreach (var r in list)
            {
                if (r.RawFolder == null) r.RawFolder = "";
                if (r.ExportFolder == null) r.ExportFolder = "";
                if (string.IsNullOrWhiteSpace(r.CamerasCsv)) r.CamerasCsv = "ALL (All Cameras)";
                if (string.IsNullOrWhiteSpace(r.Status)) r.Status = "Ready";
            }
            return list;
        }

        public static void SaveExportQueue(List<ExportQueueRow> rows)
        {
            SaveJson(ExportQueuePath, rows ?? new List<ExportQueueRow>());
        }

        public static AppSettings LoadSettings()
        {
            return LoadJson(SettingsPath, () => new AppSettings());
        }

        public static AutomationMap LoadAutomationMap()
        {
            var map = LoadJson(AutomationMapPath, () => new AutomationMap());
            if (!File.Exists(AutomationMapPath))
                SaveJson(AutomationMapPath, map);
            return map;
        }

        public static void AppendLog(string message)
        {
            try
            {
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}{2}", DateTime.Now, message, Environment.NewLine);
                File.AppendAllText(LogPath, line);
            }
            catch
            {
                // Never crash on logging
            }
        }

        private static string PrettyPrintJson(string json)
        {
            var sb = new System.Text.StringBuilder();
            bool inQuotes = false;
            bool escaped = false;
            int indent = 0;

            foreach (char ch in json)
            {
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }
                if (ch == '\\' && inQuotes)
                {
                    sb.Append(ch);
                    escaped = true;
                    continue;
                }
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }
                if (inQuotes)
                {
                    sb.Append(ch);
                    continue;
                }
                switch (ch)
                {
                    case '{':
                    case '[':
                        sb.Append(ch);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                        break;
                    case '}':
                    case ']':
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch))
                            sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
