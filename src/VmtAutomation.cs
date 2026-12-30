using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace VbCctvDownloader
{
    public class UiStepResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public bool NeedsManualGuidance { get; set; }
        public bool ConnectionFailed { get; set; }

        public static UiStepResult Ok(string msg) { return new UiStepResult { Success = true, Message = msg }; }
        public static UiStepResult ConnErr(string msg) { return new UiStepResult { Success = false, ConnectionFailed = true, Message = msg }; }
        public static UiStepResult Manual(string msg) { return new UiStepResult { Success = false, NeedsManualGuidance = true, Message = msg }; }
        public static UiStepResult Fail(string msg) { return new UiStepResult { Success = false, Message = msg }; }
    }

    public static class VmtAutomation
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;

        public static bool IsRunAsAdministrator()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool RestartAsAdministrator()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static Process FindVmtProcess()
        {
            return Process.GetProcesses()
                .FirstOrDefault(p => string.Equals(p.ProcessName, "Vmt", StringComparison.OrdinalIgnoreCase));
        }

        public static Process EnsureVmtRunning(AppSettings settings, Action<string> log)
        {
            var proc = FindVmtProcess();
            if (proc != null)
            {
                log("VMT_M is already running (PID " + proc.Id + ").");
                return proc;
            }

            string target = settings.VmtExePath;
            string workDir = @"C:\VMT";
            if (!File.Exists(target) && File.Exists(settings.VmtShortcutPath))
            {
                target = settings.VmtShortcutPath;
                workDir = Path.GetDirectoryName(settings.VmtShortcutPath) ?? "";
            }
            else if (File.Exists(target))
            {
                workDir = Path.GetDirectoryName(target) ?? @"C:\VMT";
            }

            if (!File.Exists(target))
                throw new FileNotFoundException("VMT_M executable/shortcut not found at: " + target);

            log("Launching VMT_M: " + target);
            var psi = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = workDir,
                UseShellExecute = true
            };
            Process.Start(psi);

            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(10, settings.LoginTimeoutSeconds));
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(500);
                proc = FindVmtProcess();
                if (proc != null)
                {
                    log("VMT_M process started (PID " + proc.Id + ").");
                    Thread.Sleep(1500);
                    return proc;
                }
            }
            throw new TimeoutException("VMT_M did not start within " + settings.LoginTimeoutSeconds + " seconds.");
        }

        public static List<AutomationElement> GetTopWindows(int processId)
        {
            var result = new List<AutomationElement>();
            try
            {
                var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, processId);
                var coll = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
                foreach (AutomationElement el in coll)
                {
                    result.Add(el);
                }
            }
            catch
            {
                // Ignore UIA transient error
            }
            return result;
        }

        public static string DumpAllControls(Process proc)
        {
            var sb = new StringBuilder();
            sb.AppendLine("VB CCTV Downloader - VMT_M UI Automation Dump");
            sb.AppendLine("Timestamp       : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Caller Elevated : " + IsRunAsAdministrator());
            sb.AppendLine("VMT Process ID  : " + (proc != null ? proc.Id.ToString() : "Not running"));
            sb.AppendLine(new string('=', 78));

            if (proc == null)
            {
                sb.AppendLine("Vmt.exe is not running. Launch VMT_M first and try again.");
                return sb.ToString();
            }

            var windows = GetTopWindows(proc.Id);
            sb.AppendLine("Top-level windows found: " + windows.Count);
            if (!IsRunAsAdministrator())
            {
                sb.AppendLine("NOTE: This app is NOT running as Administrator. If VMT_M is elevated, Windows UIPI");
                sb.AppendLine("      hides child controls. Click 'Restart as Admin' and dump again.");
            }
            sb.AppendLine();

            int totalChildCount = 0;
            foreach (var win in windows)
            {
                try
                {
                    sb.AppendLine(string.Format("WINDOW: Name='{0}' | Class='{1}' | AutomationId='{2}' | Rect={3}",
                        SafeName(win), SafeClass(win), SafeId(win), SafeRect(win)));
                    var descendants = win.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                    sb.AppendLine("  Total descendants: " + descendants.Count);
                    totalChildCount += descendants.Count;

                    int printed = 0;
                    foreach (AutomationElement el in descendants)
                    {
                        try
                        {
                            var c = el.Current;
                            string type = c.ControlType != null ? c.ControlType.ProgrammaticName : "";
                            string id = c.AutomationId ?? "";
                            string name = (c.Name ?? "").Replace("\r", " ").Replace("\n", " ");
                            bool isInteresting =
                                !string.IsNullOrEmpty(id) ||
                                !string.IsNullOrEmpty(name) ||
                                type.Contains("Button") ||
                                type.Contains("Edit") ||
                                type.Contains("ComboBox") ||
                                type.Contains("CheckBox") ||
                                type.Contains("RadioButton") ||
                                type.Contains("TabItem") ||
                                type.Contains("MenuItem") ||
                                type.Contains("ListItem") ||
                                type.Contains("TreeItem") ||
                                type.Contains("DataGrid") ||
                                type.Contains("Date");

                            if (!isInteresting) continue;

                            var patterns = string.Join(",", el.GetSupportedPatterns()
                                .Select(p => p.ProgrammaticName.Replace("Identifiers.Pattern", "").Replace("Pattern", "")));

                            sb.AppendLine(string.Format("  [{0}] Id='{1}' Name='{2}' Class='{3}' Enabled={4} Patterns=[{5}] Rect={6}",
                                type.Replace("ControlType.", ""), id, name, c.ClassName, c.IsEnabled, patterns, c.BoundingRectangle));
                            printed++;
                            if (printed >= 350)
                            {
                                sb.AppendLine("  ... (truncated at 350 controls for this window)");
                                break;
                            }
                        }
                        catch { }
                    }
                    sb.AppendLine();
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  Error reading window: " + ex.Message);
                }
            }

            if (totalChildCount <= windows.Count * 4 && !IsRunAsAdministrator())
            {
                sb.AppendLine("TIP: Only GlowWindow chrome nodes were visible. That confirms UIPI is blocking access");
                sb.AppendLine("     because VMT_M is running elevated. Restart this tool as Administrator to see real controls.");
            }

            return sb.ToString();
        }

        // =========================================================================
        // SCREEN 1: USER LOGIN  (Name:, Password:, Login, Cancel)
        // =========================================================================
        public static UiStepResult TryAutoLogin(Process proc, AppSettings settings, AutomationMap map, Action<string> log, CancellationToken ct)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M process is not running.");
            if (!IsRunAsAdministrator())
            {
                return UiStepResult.Manual(
                    "Not running as Administrator — Windows UIPI blocks clicking inside elevated VMT_M. " +
                    "Click 'Restart as Admin' at the top, or log in manually and click Continue.");
            }

            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(10, settings.LoginTimeoutSeconds));
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                // Already logged in if main window is visible and no login window exists
                var loginWin = FindWindowByTitle(proc.Id, "User login") ?? FindWindowByTitle(proc.Id, map.LoginWindowTitleContains);
                var mainWin = FindMainWindow(proc.Id);

                if (mainWin != null && loginWin == null)
                {
                    return UiStepResult.Ok("VMT_M is already logged in.");
                }

                if (loginWin != null)
                {
                    log("Found 'USER LOGIN' window. Entering credentials...");
                    FocusWindow(loginWin);
                    Thread.Sleep(250);

                    var edits = FindDescendantsByType(loginWin, ControlType.Edit).Where(IsEnabledSafe).ToList();
                    var userEl = FindElement(loginWin, map.UsernameBox, false) ?? edits.FirstOrDefault(e => !IsPasswordSafe(e));
                    var passEl = FindElement(loginWin, map.PasswordBox, true) ?? edits.FirstOrDefault(IsPasswordSafe);
                    var loginBtn = FindElementByExactName(loginWin, ControlType.Button, "Login")
                                   ?? FindElement(loginWin, map.LoginButton, false);

                    if (userEl != null && passEl != null)
                    {
                        SetElementText(userEl, settings.Username ?? "admin");
                        Thread.Sleep(Math.Max(150, settings.ActionDelayMs));
                        SetElementText(passEl, settings.Password ?? "");
                        Thread.Sleep(Math.Max(150, settings.ActionDelayMs));

                        if (loginBtn != null && ClickOrInvoke(loginBtn))
                            log("Clicked 'Login' button.");
                        else
                        {
                            try { passEl.SetFocus(); } catch { }
                            System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                            log("Submitted login via Enter key.");
                        }

                        // Wait for main window to appear
                        var waitMain = DateTime.UtcNow.AddSeconds(15);
                        while (DateTime.UtcNow < waitMain && !ct.IsCancellationRequested)
                        {
                            if (FindMainWindow(proc.Id) != null)
                                return UiStepResult.Ok("Auto-login succeeded.");
                            Thread.Sleep(400);
                        }
                        return UiStepResult.Manual("Login submitted — please check VMT_M for any error message, then click Continue.");
                    }

                    // Fallback keyboard sequence (Name box is auto-focused on open!)
                    try
                    {
                        FocusWindow(loginWin);
                        Thread.Sleep(200);
                        System.Windows.Forms.SendKeys.SendWait("^a" + EscapeSendKeys(settings.Username ?? "admin"));
                        Thread.Sleep(150);
                        System.Windows.Forms.SendKeys.SendWait("{TAB}");
                        Thread.Sleep(150);
                        System.Windows.Forms.SendKeys.SendWait(EscapeSendKeys(settings.Password ?? ""));
                        Thread.Sleep(150);
                        System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                        log("Entered login via keyboard fallback (Name -> TAB -> Password -> ENTER).");
                        Thread.Sleep(2000);
                        if (FindMainWindow(proc.Id) != null)
                            return UiStepResult.Ok("Auto-login succeeded.");
                    }
                    catch (Exception ex)
                    {
                        log("Keyboard login fallback error: " + ex.Message);
                    }
                }

                Thread.Sleep(500);
            }

            return UiStepResult.Manual("Could not detect VMT_M login window automatically. Please log in manually, then click Continue.");
        }

        // =========================================================================
        // SCREEN 2: NVR -> Connection Settings -> Manual -> Name/IP -> Test -> Accept
        // =========================================================================
        public static UiStepResult ConnectAndTestNvr(Process proc, string ipAddress, AppSettings settings, Action<string> log, CancellationToken ct)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M process is not running.");
            if (string.IsNullOrWhiteSpace(ipAddress))
                return UiStepResult.Manual("IP address is empty. Enter an IP or select a BU first.");
            if (!IsRunAsAdministrator())
                return UiStepResult.Manual("Not running as Administrator — cannot click inside elevated VMT_M.");

            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null)
                return UiStepResult.Manual("Main VMT_M window ('Video Management Tool for Maintenance') not found.");

            // Check if NVR Connection Settings popup is already open
            var nvrWin = FindWindowByTitle(proc.Id, "NVR Connection Settings");
            if (nvrWin == null)
            {
                FocusWindow(mainWin);
                Thread.Sleep(250);

                var connBtn = FindBestClickableByText(mainWin, "Connection Settings");
                if (connBtn == null)
                {
                    var nvrMenu = FindBestClickableByText(mainWin, "NVR", true);
                    if (nvrMenu != null)
                    {
                        ClickElementReliable(nvrMenu, mainWin);
                        Thread.Sleep(400);
                    }
                    connBtn = FindBestClickableByText(mainWin, "Connection Settings");
                }

                if (connBtn != null)
                {
                    log("Clicked 'Connection Settings': " + DescribeElement(connBtn));
                    ClickElementReliable(connBtn, mainWin);
                }
                else
                {
                    return UiStepResult.Manual("Could not find 'Connection Settings' button. Open it manually in VMT_M, then click Continue.");
                }

                nvrWin = WaitForWindow(proc.Id, "NVR Connection Settings", 6, ct);
                if (nvrWin == null && connBtn != null)
                {
                    MouseClickCenter(connBtn, mainWin);
                    nvrWin = WaitForWindow(proc.Id, "NVR Connection Settings", 5, ct);
                }
                if (nvrWin == null)
                    return UiStepResult.Manual("'NVR Connection Settings' popup did not open. Please open it manually.");
            }

            FocusWindow(nvrWin);
            Thread.Sleep(250);

            // Select "Manual" radio button
            var manualRadio = FindElementByExactName(nvrWin, ControlType.RadioButton, "Manual")
                              ?? FindElementByNameContains(nvrWin, ControlType.RadioButton, "Manual", false);
            if (manualRadio != null)
            {
                SelectOrClick(manualRadio);
                Thread.Sleep(200);
            }

            // Fill "Name / IP:" edit box
            var ipBox = FindDescendantsByType(nvrWin, ControlType.Edit).FirstOrDefault(IsEnabledSafe);
            if (ipBox == null)
                return UiStepResult.Manual("Could not find 'Name / IP:' box inside 'NVR Connection Settings'.");

            SetElementText(ipBox, ipAddress.Trim());
            log("Entered IP '" + ipAddress.Trim() + "' in 'Name / IP:'.");
            Thread.Sleep(Math.Max(200, settings.ActionDelayMs));

            // Click "Test"
            var testBtn = FindElementByExactName(nvrWin, ControlType.Button, "Test")
                          ?? FindElementByNameContains(nvrWin, ControlType.Button, "Test", false);
            if (testBtn == null)
                return UiStepResult.Manual("Could not find 'Test' button inside 'NVR Connection Settings'.");

            ClickOrInvoke(testBtn);
            log("Clicked 'Test' — waiting for 'NVR connection OK' or error...");

            // Wait up to 20s for result popup or inline status
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                Thread.Sleep(400);
                var wins = GetTopWindows(proc.Id);
                foreach (var w in wins)
                {
                    if (w.Equals(mainWin) || w.Equals(nvrWin)) continue;
                    string allText = CollectAllText(w);
                    if (allText.IndexOf("NVR connection OK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (allText.IndexOf("connection", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         allText.IndexOf("OK", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        log("Result popup: NVR connection OK!");
                        DismissDialog(w);
                        Thread.Sleep(300);

                        var acceptBtn = FindElementByExactName(nvrWin, ControlType.Button, "Accept")
                                        ?? FindElementByNameContains(nvrWin, ControlType.Button, "Accept", false);
                        if (acceptBtn != null)
                        {
                            ClickOrInvoke(acceptBtn);
                            log("Clicked 'Accept'. Waiting for 'NVR Connection Settings' to close...");
                            WaitForWindowToClose(proc.Id, "NVR Connection Settings", 8, ct);
                            return UiStepResult.Ok("Connected to NVR " + ipAddress + " (OK).");
                        }
                        return UiStepResult.Manual("NVR connection OK, but could not click 'Accept'. Click Accept and then Continue.");
                    }

                    if (allText.IndexOf("connection error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        allText.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        allText.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        log("Result popup: NVR connection error for " + ipAddress);
                        DismissDialog(w);
                        Thread.Sleep(300);
                        var cancelBtn = FindElementByExactName(nvrWin, ControlType.Button, "Cancel");
                        if (cancelBtn != null) ClickOrInvoke(cancelBtn);
                        return UiStepResult.ConnErr("NVR connection error for " + ipAddress + ".");
                    }
                }
            }

            return UiStepResult.Manual("Timed out waiting for 'NVR connection OK' popup for " + ipAddress + ". Check VMT_M.");
        }

        // =========================================================================
        // SCREENS 3, 4, 5: Video and Audio List Download -> Select an hour ->
        //   Wait dates -> Pick day & HH:00 -> Search cameras -> Pick camNN ->
        //   Fast download -> Open downloaded files (path + Accept) ->
        //   Files download (wait + Close)
        // =========================================================================
        public static UiStepResult DownloadHourForPair(
            Process proc,
            NvrPair pair,
            DateTime hourSlot,
            string outputFolder,
            string coachGroup,
            string cameraFilter,
            AppSettings settings,
            Action<string> log,
            CancellationToken ct)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M process is not running.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null)
                return UiStepResult.Manual("Main VMT_M window not found.");

            // Open "Video and Audio List Download"
            var dlNav = FindElementByNameContains(mainWin, ControlType.Button, "Video and Audio List Download", false)
                        ?? FindElementByNameContains(mainWin, ControlType.ListItem, "Video and Audio List Download", false)
                        ?? FindElementByNameContains(mainWin, ControlType.Text, "Video and Audio List Download", false)
                        ?? FindElementByNameContains(mainWin, null, "Video and Audio List Download", false);
            if (dlNav != null)
            {
                ClickOrInvoke(dlNav);
                Thread.Sleep(Math.Max(300, settings.ActionDelayMs));
            }

            // Click "Select an hour" radio button
            var hourRadio = FindElementByNameContains(mainWin, ControlType.RadioButton, "Select an hour", false);
            if (hourRadio == null)
                return UiStepResult.Manual("Could not find 'Select an hour' radio button.");

            SelectOrClick(hourRadio);
            log("Selected 'Select an hour'. Waiting for dates to load ('Getting dates...')...");

            // Wait until "Getting dates..." disappears (up to 45s)
            var waitDatesDeadline = DateTime.UtcNow.AddSeconds(45);
            Thread.Sleep(800);
            while (DateTime.UtcNow < waitDatesDeadline && !ct.IsCancellationRequested)
            {
                bool stillLoading = HasTextContaining(mainWin, "Getting dates");
                var treeItems = FindDescendantsByType(mainWin, ControlType.TreeItem)
                    .Concat(FindDescendantsByType(mainWin, ControlType.ListItem))
                    .Where(e => IsDayNumber(SafeName(e)))
                    .ToList();

                if (!stillLoading && treeItems.Count > 0)
                {
                    log("Dates loaded (" + treeItems.Count + " day item(s) visible).");
                    break;
                }
                Thread.Sleep(600);
            }

            // Select Day in Tree (e.g. "30")
            string dayStr = hourSlot.Day.ToString();
            string dayStrPad = hourSlot.Day.ToString("D2");
            var dayEl = FindDescendantsByType(mainWin, ControlType.TreeItem)
                .Concat(FindDescendantsByType(mainWin, ControlType.ListItem))
                .FirstOrDefault(e =>
                {
                    string n = SafeName(e).Trim();
                    return n == dayStr || n == dayStrPad;
                });

            if (dayEl != null)
            {
                SelectOrClick(dayEl);
                log("Selected day: " + dayStr);
                Thread.Sleep(300);
            }
            else
            {
                return UiStepResult.Manual(string.Format("Day '{0}' was not found in the Tree list (check if NVR has recordings for {1:dd-MM-yyyy}).", dayStr, hourSlot));
            }

            // Select Start time dropdown item matching "HH:00" (e.g. "15:00 (GMT+05:30)")
            string hourPrefix = hourSlot.Hour.ToString("D2") + ":00";
            var combo = FindDescendantsByType(mainWin, ControlType.ComboBox)
                .FirstOrDefault(e => IsEnabledSafe(e));
            if (combo != null)
            {
                bool hourSet = SelectComboBoxItemByPrefix(proc.Id, mainWin, combo, hourPrefix, log);
                if (hourSet)
                    log("Selected start time: " + hourPrefix);
                else
                    log("[WARN] Could not match hour '" + hourPrefix + "' in dropdown — continuing with current selection.");
                Thread.Sleep(250);
            }

            // Click "Search cameras"
            var searchCamBtn = FindElementByExactName(mainWin, ControlType.Button, "Search cameras")
                               ?? FindElementByNameContains(mainWin, ControlType.Button, "Search cameras", false);
            if (searchCamBtn == null)
                return UiStepResult.Manual("Could not find 'Search cameras' button.");

            ClickOrInvoke(searchCamBtn);
            log("Clicked 'Search cameras'. Waiting for camera list...");

            // Wait for camera ListItems matching "-cam"
            List<AutomationElement> camItems = new List<AutomationElement>();
            var waitCamsDeadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < waitCamsDeadline && !ct.IsCancellationRequested)
            {
                Thread.Sleep(500);
                camItems = FindDescendantsByType(mainWin, ControlType.ListItem)
                    .Where(e => Regex.IsMatch(SafeName(e), @"-cam\d+", RegexOptions.IgnoreCase))
                    .ToList();
                if (camItems.Count > 0) break;
            }

            if (camItems.Count == 0)
                return UiStepResult.Manual("No cameras loaded for " + hourSlot.ToString("dd-MM-yyyy HH:00") + ". Check VMT_M or click Skip.");

            log("Loaded " + camItems.Count + " camera(s) for " + hourSlot.ToString("dd-MM-yyyy HH:00") + ".");

            // Select cameras filtered by Coach Group ("DTC/TC/NDTC" or "MC") AND Camera dropdown
            if (!string.IsNullOrWhiteSpace(coachGroup) || !CameraCatalog.IsAll(cameraFilter))
            {
                var deselectAllBtn = FindElementByExactName(mainWin, ControlType.Button, "Deselect all");
                if (deselectAllBtn != null) ClickOrInvoke(deselectAllBtn);
                Thread.Sleep(250);

                int matchedByName = 0;
                foreach (var item in camItems)
                {
                    if (CameraCatalog.MatchesCoachAndCamera(SafeName(item), coachGroup, cameraFilter))
                    {
                        AddItemToSelection(item);
                        matchedByName++;
                        log("  Matched camera: " + SafeName(item));
                    }
                }
                if (matchedByName == 0)
                    return UiStepResult.Manual(string.Format("No cameras matched Coach='{0}' & Camera(s)='{1}'.", coachGroup, cameraFilter));
            }
            else
            {
                pair.EnsureValidSelection();
                bool selectAll = pair.SelectedCameras.Count >= pair.TotalCameras;
                if (selectAll)
                {
                    var selectAllBtn = FindElementByExactName(mainWin, ControlType.Button, "Select all");
                    if (selectAllBtn != null) ClickOrInvoke(selectAllBtn);
                    log("Selected all " + camItems.Count + " camera(s).");
                }
                else
                {
                    var deselectAllBtn = FindElementByExactName(mainWin, ControlType.Button, "Deselect all");
                    if (deselectAllBtn != null) ClickOrInvoke(deselectAllBtn);
                    Thread.Sleep(250);

                    var wanted = new HashSet<int>(pair.SelectedCameras);
                    int matched = 0;
                    foreach (var item in camItems)
                    {
                        var m = Regex.Match(SafeName(item), @"-cam(\d+)", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        int camNum;
                        if (!int.TryParse(m.Groups[1].Value, out camNum)) continue;
                        if (!wanted.Contains(camNum)) continue;

                        AddItemToSelection(item);
                        matched++;
                    }
                    log("Selected " + matched + " matching camera(s) from your selection.");
                    if (matched == 0)
                        return UiStepResult.Manual("None of your selected cameras matched the loaded NVR camera list.");
                }
            }

            Thread.Sleep(300);

            // Click "Fast download"
            var fastDlBtn = FindElementByExactName(mainWin, ControlType.Button, "Fast download")
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "Fast download", false);
            if (fastDlBtn == null)
                return UiStepResult.Manual("Could not find 'Fast download' button.");

            ClickOrInvoke(fastDlBtn);
            log("Clicked 'Fast download'. Waiting for 'OPEN DOWNLOADED FILES' window...");

            // Screen 4: OPEN DOWNLOADED FILES
            var pathWin = WaitForWindow(proc.Id, "Open downloaded files", 12, ct);
            if (pathWin == null)
                return UiStepResult.Manual("'Open downloaded files' dialog did not appear.");

            if (!Directory.Exists(outputFolder))
                Directory.CreateDirectory(outputFolder);

            bool pathSet = SetDownloadPathInDialog(pathWin, outputFolder, log, ct);
            if (!pathSet)
                return UiStepResult.Manual("Could not set download path '" + outputFolder + "'. Select it manually and click Accept.");

            Thread.Sleep(300);
            var pathAcceptBtn = FindElementByExactName(pathWin, ControlType.Button, "Accept")
                                ?? FindElementByNameContains(pathWin, ControlType.Button, "Accept", false);
            if (pathAcceptBtn == null)
                return UiStepResult.Manual("Could not find 'Accept' on 'Open downloaded files' dialog.");

            ClickOrInvoke(pathAcceptBtn);
            log("Clicked 'Accept'. Waiting for 'FILES DOWNLOAD' progress window...");

            // Screen 5: FILES DOWNLOAD
            var dlWin = WaitForWindow(proc.Id, "Files download", 12, ct);
            if (dlWin == null)
            {
                log("Note: 'Files download' window closed quickly or did not appear.");
                return UiStepResult.Ok("Fast download triggered for " + hourSlot.ToString("dd-MM-yyyy HH:00") + ".");
            }

            string lastProgress = "";
            while (!ct.IsCancellationRequested)
            {
                // Re-check if window closed automatically
                var liveDl = FindWindowByTitle(proc.Id, "Files download");
                if (liveDl == null)
                {
                    log("Download window closed.");
                    return UiStepResult.Ok("Downloaded " + hourSlot.ToString("dd-MM-yyyy HH:00") + ".");
                }

                // Log progress line changes
                string txt = CollectAllText(liveDl);
                var mProg = Regex.Match(txt, @"Downloading file\s+\d+\s+of\s+\d+", RegexOptions.IgnoreCase);
                if (mProg.Success && mProg.Value != lastProgress)
                {
                    lastProgress = mProg.Value;
                    var mRem = Regex.Match(txt, @"Remaining time:\s*[\d:]+", RegexOptions.IgnoreCase);
                    log("  " + lastProgress + (mRem.Success ? " | " + mRem.Value : ""));
                }

                // Check if "Close" button appeared (download finished!)
                var closeBtn = FindElementByExactName(liveDl, ControlType.Button, "Close");
                if (closeBtn != null && IsEnabledSafe(closeBtn))
                {
                    log("Download complete! Clicking 'Close'...");
                    ClickOrInvoke(closeBtn);
                    Thread.Sleep(500);
                    return UiStepResult.Ok("Downloaded " + hourSlot.ToString("dd-MM-yyyy HH:00") + ".");
                }

                Thread.Sleep(900);
            }

            // Cancelled by user -> click Cancel in Files download if still open
            var cancelWin = FindWindowByTitle(proc.Id, "Files download");
            if (cancelWin != null)
            {
                var cancelBtn = FindElementByExactName(cancelWin, ControlType.Button, "Cancel");
                if (cancelBtn != null) ClickOrInvoke(cancelBtn);
            }
            return UiStepResult.Fail("Cancelled by user.");
        }

        private static bool SetDownloadPathInDialog(AutomationElement pathWin, string outputFolder, Action<string> log, CancellationToken ct)
        {
            FocusWindow(pathWin);
            Thread.Sleep(200);

            // Try direct Edit box first
            var edits = FindDescendantsByType(pathWin, ControlType.Edit).Where(IsEnabledSafe).ToList();
            if (edits.Count > 0)
            {
                if (SetElementText(edits[0], outputFolder))
                {
                    log("Set download folder directly: " + outputFolder);
                    return true;
                }
            }

            // Otherwise click first enabled "Select" button to open Browse For Folder / folder browser
            var selectBtns = FindDescendantsByType(pathWin, ControlType.Button)
                .Where(b => IsEnabledSafe(b) && string.Equals(SafeName(b).Trim(), "Select", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (selectBtns.Count > 0)
            {
                ClickOrInvoke(selectBtns[0]);
                log("Opened folder picker via 'Select'...");
                Thread.Sleep(800);
                if (SelectFolderInDialog(outputFolder, log, ct))
                    return true;
            }
            return false;
        }

        // Handles BOTH classic Win32 "Browse For Folder" (TreeView) AND modern Common Item Dialog (Edit box)
        private static bool SelectFolderInDialog(string targetFolder, Action<string> log, CancellationToken ct)
        {
            string fullPath = Path.GetFullPath(targetFolder).TrimEnd('\\');
            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                try
                {
                    var dlgs = AutomationElement.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"));
                    foreach (AutomationElement d in dlgs)
                    {
                        string title = SafeName(d);
                        if (title.IndexOf("Browse For Folder", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (NavigateBrowseForFolderTree(d, fullPath, log, ct))
                            {
                                var okBtn = FindElementByExactName(d, ControlType.Button, "OK");
                                if (okBtn != null) ClickOrInvoke(okBtn);
                                else System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                                log("Selected folder via Browse For Folder: " + fullPath);
                                Thread.Sleep(400);
                                return true;
                            }
                            return false;
                        }

                        if (title.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            title.IndexOf("Browse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            title.IndexOf("Select", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var folderEdit = FindElementByNameContains(d, ControlType.Edit, "Folder", false)
                                             ?? FindDescendantsByType(d, ControlType.Edit).LastOrDefault(IsEnabledSafe);
                            if (folderEdit != null)
                            {
                                SetElementText(folderEdit, fullPath);
                                Thread.Sleep(250);
                                var okBtn = FindElementByNameContains(d, ControlType.Button, "Select Folder", false)
                                            ?? FindElementByExactName(d, ControlType.Button, "OK");
                                if (okBtn != null) ClickOrInvoke(okBtn);
                                else System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                                log("Selected folder via dialog: " + fullPath);
                                Thread.Sleep(400);
                                return true;
                            }
                        }
                    }
                }
                catch { }
                Thread.Sleep(400);
            }
            return false;
        }

        private static bool NavigateBrowseForFolderTree(AutomationElement dlg, string fullPath, Action<string> log, CancellationToken ct)
        {
            var tree = FindDescendantsByType(dlg, ControlType.Tree).FirstOrDefault();
            if (tree == null) return false;

            string root = Path.GetPathRoot(fullPath) ?? "";
            string driveLetter = root.TrimEnd('\\'); // e.g. "F:"
            string rest = fullPath.Length > root.Length ? fullPath.Substring(root.Length) : "";
            var segments = rest.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);

            // Expand "This PC" / "Desktop" if drive is not yet visible
            AutomationElement current = FindDriveNode(tree, driveLetter);
            if (current == null)
            {
                var thisPc = FindDescendantsByType(tree, ControlType.TreeItem)
                    .FirstOrDefault(t => SafeName(t).IndexOf("This PC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         SafeName(t).IndexOf("Computer", StringComparison.OrdinalIgnoreCase) >= 0);
                if (thisPc != null)
                {
                    ExpandNode(thisPc);
                    Thread.Sleep(500);
                    current = FindDriveNode(tree, driveLetter);
                }
            }

            if (current == null)
            {
                log("[WARN] Could not locate drive '" + driveLetter + "' in Browse For Folder tree.");
                return false;
            }

            SelectOrClick(current);
            foreach (var seg in segments)
            {
                if (ct.IsCancellationRequested) return false;
                ExpandNode(current);
                Thread.Sleep(350);

                AutomationElement next = null;
                var waitChild = DateTime.UtcNow.AddSeconds(4);
                while (DateTime.UtcNow < waitChild && !ct.IsCancellationRequested)
                {
                    try
                    {
                        var children = current.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem));
                        foreach (AutomationElement ch in children)
                        {
                            if (string.Equals(SafeName(ch).Trim(), seg, StringComparison.OrdinalIgnoreCase))
                            {
                                next = ch;
                                break;
                            }
                        }
                    }
                    catch { }
                    if (next != null) break;
                    Thread.Sleep(250);
                }

                if (next == null)
                {
                    log("[WARN] Folder '" + seg + "' not found in Browse For Folder tree.");
                    return false;
                }
                current = next;
                SelectOrClick(current);
            }

            Thread.Sleep(200);
            return true;
        }

        private static AutomationElement FindDriveNode(AutomationElement tree, string driveLetter)
        {
            if (string.IsNullOrEmpty(driveLetter)) return null;
            string pattern = "(" + driveLetter + ")";
            return FindDescendantsByType(tree, ControlType.TreeItem)
                .FirstOrDefault(t => SafeName(t).IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     SafeName(t).Trim().StartsWith(driveLetter, StringComparison.OrdinalIgnoreCase));
        }

        private static void ExpandNode(AutomationElement node)
        {
            try
            {
                object ecObj;
                if (node.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out ecObj))
                {
                    var ec = (ExpandCollapsePattern)ecObj;
                    if (ec.Current.ExpandCollapseState != ExpandCollapseState.Expanded)
                        ec.Expand();
                }
            }
            catch { }
        }

        // =========================================================================
        // SCREENS 6, 7, 8, 9, 10: Player -> Video Downloaded -> Video path -> Open ->
        //   Camera tree -> EXPORT -> Export Video (dates/times + Accept) ->
        //   Save As (full MP4 path + Save) -> FILES EXPORT (wait + verify MP4!)
        // =========================================================================
        public static UiStepResult ExportRawFolderViaVmt(
            Process proc,
            string rawFolderPath,
            string mp4ExportFolder,
            string cameraFilter,
            DateTime? customStart,
            DateTime? customEnd,
            AppSettings settings,
            Action<string> log,
            CancellationToken ct)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M process is not running.");
            if (!IsRunAsAdministrator())
                return UiStepResult.Manual("Not running as Administrator — click 'Restart as Admin' so we can control VMT_M.");
            if (string.IsNullOrWhiteSpace(rawFolderPath) || !Directory.Exists(rawFolderPath))
                return UiStepResult.Fail("Raw folder does not exist: " + rawFolderPath);
            if (string.IsNullOrWhiteSpace(mp4ExportFolder))
                return UiStepResult.Fail("MP4 export folder is empty.");
            if (!Directory.Exists(mp4ExportFolder))
                Directory.CreateDirectory(mp4ExportFolder);

            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null)
                return UiStepResult.Manual("Main VMT_M window ('Video Management Tool for Maintenance') not found.");

            FocusWindow(mainWin);
            Thread.Sleep(250);

            // Screen 6: Click "Player" dropdown -> "Video Downloaded"
            var playerMenu = FindBestClickableByText(mainWin, "Player", true)
                             ?? FindElementByNameContains(mainWin, null, "Player", false);
            if (playerMenu == null)
                return UiStepResult.Manual("Could not find 'Player' menu in VMT_M top bar.");

            var videoDlItem = TryOpenPlayerAndFindDownloadedItem(proc.Id, mainWin, playerMenu, log);
            if (videoDlItem == null)
                return UiStepResult.Manual("Could not find 'Video Downloaded' under Player menu.");

            ClickElementReliable(videoDlItem, mainWin);
            log("Opened 'Player -> Video Downloaded'.");
            Thread.Sleep(600);

            // Use exact AutomationId discovered in vmt_ui_dump.txt ("txtVideoPath" / "btnSelectVideo")
            bool setOk = false;
            var txtVideo = FindElementByAutomationId(mainWin, "txtVideoPath");
            if (txtVideo != null && IsEnabledSafe(txtVideo) && SetElementText(txtVideo, rawFolderPath))
            {
                setOk = true;
                log("Set 'txtVideoPath' directly: " + rawFolderPath);
            }
            else
            {
                var edits = FindDescendantsByType(mainWin, ControlType.Edit).Where(IsEnabledSafe).ToList();
                if (edits.Count > 0 && SetElementText(edits[0], rawFolderPath))
                {
                    setOk = true;
                    log("Set Video path directly: " + rawFolderPath);
                }
                else
                {
                    var btnSel = FindElementByAutomationId(mainWin, "btnSelectVideo")
                                 ?? FindDescendantsByType(mainWin, ControlType.Button)
                                     .FirstOrDefault(b => IsEnabledSafe(b) && string.Equals(SafeName(b).Trim(), "Select", StringComparison.OrdinalIgnoreCase));
                    if (btnSel != null)
                    {
                        ClickElementReliable(btnSel, mainWin);
                        Thread.Sleep(600);
                        setOk = SelectFolderInDialog(rawFolderPath, log, ct);
                    }
                }
            }

            if (!setOk)
                return UiStepResult.Manual("Could not select raw folder '" + rawFolderPath + "'. Pick it in VMT_M and click Open.");

            Thread.Sleep(300);

            // Click "Open" (exact AutomationId: btnAccept)
            var openBtn = FindElementByAutomationId(mainWin, "btnAccept")
                          ?? FindElementByExactName(mainWin, ControlType.Button, "Open")
                          ?? FindElementByNameContains(mainWin, ControlType.Button, "Open", false);
            if (openBtn == null)
                return UiStepResult.Manual("Could not find 'Open' button in 'Open downloaded files'.");

            ClickElementReliable(openBtn, mainWin);
            log("Clicked 'Open' (btnAccept). Waiting for cameras to populate in the left tree...");

            // Screen 7: Wait for "EXPORT" button and camera tree items
            var waitLoad = DateTime.UtcNow.AddSeconds(30);
            AutomationElement exportBtn = null;
            List<AutomationElement> cameraLeaves = new List<AutomationElement>();
            while (DateTime.UtcNow < waitLoad && !ct.IsCancellationRequested)
            {
                Thread.Sleep(600);
                exportBtn = FindElementByExactName(mainWin, ControlType.Button, "EXPORT")
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "EXPORT", false);

                cameraLeaves = GetCameraLeafNodes(mainWin);
                if (exportBtn != null && cameraLeaves.Count > 0)
                    break;
            }

            if (exportBtn == null)
                return UiStepResult.Manual("Timed out waiting for 'EXPORT' button after opening folder.");

            if (cameraLeaves.Count == 0)
                return UiStepResult.Manual("No camera entries loaded from '" + rawFolderPath + "'.");

            // Filter by selected Camera dropdown if specified
            if (!CameraCatalog.IsAll(cameraFilter))
            {
                var filtered = cameraLeaves
                    .Where(c => CameraCatalog.MatchesAnyCamera(SafeName(c), cameraFilter))
                    .ToList();
                if (filtered.Count == 0)
                {
                    string available = string.Join(", ", cameraLeaves.Select(SafeName));
                    return UiStepResult.Manual(string.Format("Camera '{0}' not found in folder. Available: {1}", cameraFilter, available));
                }
                cameraLeaves = filtered;
                log(string.Format("Filtered to {0} matching camera(s) for '{1}'.", cameraLeaves.Count, cameraFilter));
            }

            log("Found " + cameraLeaves.Count + " camera(s) ready to export.");

            int exportedCount = 0;
            for (int i = 0; i < cameraLeaves.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                var camNode = cameraLeaves[i];
                string camName = SanitizeFileName(SafeName(camNode));
                if (string.IsNullOrWhiteSpace(camName)) camName = "cam" + (i + 1);

                log(string.Format("  [{0}/{1}] Selecting camera '{2}'...", i + 1, cameraLeaves.Count, camName));
                SelectOrClick(camNode);
                Thread.Sleep(500);

                // Click EXPORT
                exportBtn = FindElementByExactName(mainWin, ControlType.Button, "EXPORT")
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "EXPORT", false);
                if (exportBtn == null)
                    return UiStepResult.Manual("Could not find 'EXPORT' button for camera '" + camName + "'.");

                ClickOrInvoke(exportBtn);

                // Screen 8: "Export Video" dialog
                var expWin = WaitForWindow(proc.Id, "Export Video", 10, ct);
                if (expWin == null)
                    return UiStepResult.Manual("'Export Video' window did not open for '" + camName + "'.");

                FocusWindow(expWin);
                Thread.Sleep(300);

                // Optionally override Start/End Date & Time
                if (customStart.HasValue && customEnd.HasValue)
                {
                    var expEdits = FindDescendantsByType(expWin, ControlType.Edit).Where(IsEnabledSafe).ToList();
                    if (expEdits.Count >= 4)
                    {
                        SetElementText(expEdits[0], customStart.Value.ToString("dd-MM-yyyy"));
                        SetElementText(expEdits[1], customStart.Value.ToString("HH:mm:ss"));
                        SetElementText(expEdits[2], customEnd.Value.ToString("dd-MM-yyyy"));
                        SetElementText(expEdits[3], customEnd.Value.ToString("HH:mm:ss"));
                        log(string.Format("    Set export range: {0:dd-MM-yyyy HH:mm:ss} -> {1:dd-MM-yyyy HH:mm:ss}",
                            customStart.Value, customEnd.Value));
                    }
                }

                // Click Accept
                var accBtn = FindElementByExactName(expWin, ControlType.Button, "Accept")
                             ?? FindElementByNameContains(expWin, ControlType.Button, "Accept", false);
                if (accBtn == null)
                    return UiStepResult.Manual("Could not find 'Accept' button inside 'Export Video'.");

                ClickOrInvoke(accBtn);

                // Screen 9: "Save As" dialog
                string stamp = (customStart ?? DateTime.Now).ToString("dd-MM-yyyy_HH-mm");
                string outMp4 = Path.Combine(mp4ExportFolder, string.Format("{0}_{1}.mp4", camName, stamp));
                if (File.Exists(outMp4))
                    outMp4 = Path.Combine(mp4ExportFolder, string.Format("{0}_{1}_{2}.mp4", camName, stamp, i + 1));

                bool saved = FillSaveAsDialog(outMp4, log, ct);
                if (!saved)
                    return UiStepResult.Manual("Could not fill 'Save As' dialog for: " + outMp4);

                // Screen 10: Wait for "FILES EXPORT" progress & verify completion
                var waitExpStart = WaitForWindow(proc.Id, "Files export", 12, ct);
                if (waitExpStart != null)
                {
                    log("    Exporting started ('FILES EXPORT' dialog active)...");
                    string lastProg = "";
                    while (!ct.IsCancellationRequested)
                    {
                        var live = FindWindowByTitle(proc.Id, "Files export");
                        if (live == null) break;

                        string txt = CollectAllText(live);
                        var mProg = Regex.Match(txt, @"Downloading file\s+\d+\s+of\s+\d+", RegexOptions.IgnoreCase);
                        if (mProg.Success && mProg.Value != lastProg)
                        {
                            lastProg = mProg.Value;
                            var mRem = Regex.Match(txt, @"Remaining time:\s*[\d:]+", RegexOptions.IgnoreCase);
                            log("    " + lastProg + (mRem.Success ? " | " + mRem.Value : ""));
                        }

                        var closeBtn = FindElementByExactName(live, ControlType.Button, "Close")
                                       ?? FindElementByExactName(live, ControlType.Button, "OK");
                        if (closeBtn != null && IsEnabledSafe(closeBtn))
                        {
                            ClickOrInvoke(closeBtn);
                            Thread.Sleep(500);
                            break;
                        }
                        Thread.Sleep(900);
                    }
                }
                else
                {
                    Thread.Sleep(1500);
                }

                // Wait for Export Video window to close
                WaitForWindowToClose(proc.Id, "Export Video", 15, ct);

                // Verify exported MP4 exists and has size > 0
                if (File.Exists(outMp4) && new FileInfo(outMp4).Length > 0)
                {
                    double mb = new FileInfo(outMp4).Length / (1024.0 * 1024.0);
                    log(string.Format("    Verified MP4: {0} ({1:0.0} MB)", outMp4, mb));
                    exportedCount++;
                }
                else
                {
                    // Check if any new .mp4 was created in mp4ExportFolder
                    var anyNew = Directory.GetFiles(mp4ExportFolder, "*.mp4")
                        .Select(f => new FileInfo(f))
                        .Where(fi => fi.LastWriteTime >= DateTime.Now.AddMinutes(-5) && fi.Length > 0)
                        .OrderByDescending(fi => fi.LastWriteTime)
                        .FirstOrDefault();
                    if (anyNew != null)
                    {
                        log(string.Format("    Verified MP4: {0} ({1:0.0} MB)", anyNew.FullName, anyNew.Length / (1024.0 * 1024.0)));
                        exportedCount++;
                    }
                    else
                    {
                        log("    [WARN] Export finished, but MP4 file was not found yet in: " + mp4ExportFolder);
                    }
                }
            }

            return UiStepResult.Ok(string.Format("Export complete: {0}/{1} camera(s) verified as MP4 in {2}",
                exportedCount, cameraLeaves.Count, mp4ExportFolder));
        }

        private static bool FillSaveAsDialog(string fullMp4Path, Action<string> log, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                try
                {
                    var dlgs = AutomationElement.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"));
                    foreach (AutomationElement d in dlgs)
                    {
                        string title = SafeName(d);
                        if (title.IndexOf("Save As", StringComparison.OrdinalIgnoreCase) < 0 &&
                            title.IndexOf("Save", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        var fileEdit = FindElementByNameContains(d, ControlType.Edit, "File name", false)
                                       ?? FindDescendantsByType(d, ControlType.Edit).FirstOrDefault(IsEnabledSafe);
                        if (fileEdit != null)
                        {
                            SetElementText(fileEdit, fullMp4Path);
                            Thread.Sleep(250);
                            var saveBtn = FindElementByExactName(d, ControlType.Button, "Save");
                            if (saveBtn != null) ClickOrInvoke(saveBtn);
                            else System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                            log("    Saving MP4 to: " + fullMp4Path);
                            Thread.Sleep(400);
                            return true;
                        }
                    }
                }
                catch { }
                Thread.Sleep(350);
            }
            return false;
        }

        private static List<AutomationElement> GetCameraLeafNodes(AutomationElement mainWin)
        {
            var leaves = new List<AutomationElement>();
            try
            {
                var items = FindDescendantsByType(mainWin, ControlType.TreeItem);
                foreach (var t in items)
                {
                    string name = SafeName(t).Trim();
                    if (string.IsNullOrEmpty(name)) continue;
                    // Coach parent nodes contain "-235" / "BU" with children; camera leaves have no TreeItem children
                    var sub = t.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem));
                    if (sub.Count == 0)
                    {
                        leaves.Add(t);
                    }
                }
            }
            catch { }
            return leaves;
        }

        private static AutomationElement FindPopupMenuItemByName(string token)
        {
            try
            {
                var types = new[] { ControlType.MenuItem, ControlType.ListItem, ControlType.Button, ControlType.Text };
                foreach (var t in types)
                {
                    var items = AutomationElement.RootElement.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, t));
                    foreach (AutomationElement el in items)
                    {
                        if (SafeName(el).IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                            return el;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }

        public static List<DateTime> BuildHourSlots(DateTime start, DateTime end)
        {
            var list = new List<DateTime>();
            var cur = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0);
            var endSlot = new DateTime(end.Year, end.Month, end.Day, end.Hour, 0, 0);
            while (cur <= endSlot)
            {
                list.Add(cur);
                cur = cur.AddHours(1);
                if (list.Count > 240) break; // safety guard: 10 days max
            }
            return list;
        }

        // =========================================================================
        // INDIVIDUAL TEST SNIPPETS (Tab 3: "3. Test Actions")
        // =========================================================================
        public static UiStepResult TestOpenConnectionSettings(Process proc, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found (log in first).");

            FocusWindow(mainWin);
            Thread.Sleep(250);

            // Only click "NVR" if "Connection Settings" isn't already visible!
            var connBtn = FindBestClickableByText(mainWin, "Connection Settings");
            if (connBtn == null)
            {
                var nvrMenu = FindElementByAutomationId(mainWin, "mniNVR")
                              ?? FindBestClickableByText(mainWin, "NVR", true);
                if (nvrMenu != null)
                {
                    log("Clicking 'NVR': " + DescribeElement(nvrMenu));
                    ClickElementReliable(nvrMenu, mainWin);
                    Thread.Sleep(400);
                }
                connBtn = FindBestClickableByText(mainWin, "Connection Settings");
            }

            if (connBtn == null)
                return UiStepResult.Fail("Could not locate 'Connection Settings' button. Click button #12 (Dump Active VMT_M Controls) and share vmt_ui_dump.txt.");

            log("Clicking 'Connection Settings': " + DescribeElement(connBtn));
            ClickElementReliable(connBtn, mainWin);

            var win = WaitForWindow(proc.Id, "NVR Connection Settings", 6, CancellationToken.None);
            if (win != null)
                return UiStepResult.Ok("PASS: Opened 'NVR Connection Settings'.");

            // Second attempt: direct physical mouse click on BoundingRectangle center
            if (MouseClickCenter(connBtn, mainWin))
            {
                log("Retried 'Connection Settings' with real mouse click at center...");
                win = WaitForWindow(proc.Id, "NVR Connection Settings", 5, CancellationToken.None);
                if (win != null)
                    return UiStepResult.Ok("PASS: Opened 'NVR Connection Settings' (via mouse click).");
            }

            return UiStepResult.Fail("Clicked 'Connection Settings' (" + DescribeElement(connBtn) + "), but popup did not appear. Click button #12 to dump controls.");
        }

        public static UiStepResult TestOpenDownloadAndSelectHour(Process proc, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            FocusWindow(mainWin);
            Thread.Sleep(200);

            var dlNav = FindBestClickableByText(mainWin, "Video and Audio List Download");
            if (dlNav != null)
            {
                log("Clicking nav: " + DescribeElement(dlNav));
                ClickElementReliable(dlNav, mainWin);
                Thread.Sleep(450);
            }

            var hourRadio = FindElementByNameContains(mainWin, ControlType.RadioButton, "Select an hour", false);
            if (hourRadio == null && dlNav != null)
            {
                MouseClickCenter(dlNav, mainWin);
                Thread.Sleep(500);
                hourRadio = FindElementByNameContains(mainWin, ControlType.RadioButton, "Select an hour", false);
            }
            if (hourRadio == null) return UiStepResult.Fail("Could not locate 'Select an hour' radio button.");

            SelectOrClick(hourRadio);
            log("Clicked 'Select an hour': " + DescribeElement(hourRadio));
            return UiStepResult.Ok("PASS: Opened Video & Audio List Download and selected 'Select an hour'.");
        }

        public static UiStepResult TestSelectDateAndHour(Process proc, DateTime targetSlot, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            string dayStr = targetSlot.Day.ToString();
            string dayStrPad = targetSlot.Day.ToString("D2");
            var dayEl = FindDescendantsByType(mainWin, ControlType.TreeItem)
                .Concat(FindDescendantsByType(mainWin, ControlType.ListItem))
                .FirstOrDefault(e => { string n = SafeName(e).Trim(); return n == dayStr || n == dayStrPad; });

            if (dayEl == null) return UiStepResult.Fail("Day '" + dayStr + "' not found in Tree list (wait for dates to load first).");
            SelectOrClick(dayEl);
            Thread.Sleep(250);

            string hourPrefix = targetSlot.Hour.ToString("D2") + ":00";
            var combos = FindDescendantsByType(mainWin, ControlType.ComboBox).Where(IsEnabledSafe).ToList();
            if (combos.Count == 0)
                return UiStepResult.Fail("Selected day " + dayStr + ", but no enabled hour ComboBox was found.");

            bool hourOk = false;
            foreach (var combo in combos)
            {
                log("Trying hour ComboBox: " + DescribeElement(combo));
                if (SelectComboBoxItemByPrefix(proc.Id, mainWin, combo, hourPrefix, log))
                {
                    hourOk = true;
                    break;
                }
            }
            return hourOk
                ? UiStepResult.Ok("PASS: Selected day " + dayStr + " and hour " + hourPrefix + ".")
                : UiStepResult.Fail("Selected day " + dayStr + ", but could not select hour '" + hourPrefix + "'.");
        }

        public static UiStepResult TestSearchAndMatchCamera(Process proc, string coachGroup, string cameraFilter, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            var searchBtn = FindBestClickableByText(mainWin, "Search cameras", true)
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "Search cameras", false);
            if (searchBtn == null) return UiStepResult.Fail("Could not locate 'Search cameras' button.");

            ClickElementReliable(searchBtn, mainWin);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            var cams = new List<AutomationElement>();
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(500);
                cams = FindDescendantsByType(mainWin, ControlType.ListItem)
                    .Where(e => Regex.IsMatch(SafeName(e), @"-cam\d+", RegexOptions.IgnoreCase))
                    .ToList();
                if (cams.Count > 0) break;
            }
            if (cams.Count == 0) return UiStepResult.Fail("No cameras loaded after clicking 'Search cameras'.");

            var deselectBtn = FindElementByExactName(mainWin, ControlType.Button, "Deselect all");
            if (deselectBtn != null) ClickOrInvoke(deselectBtn);
            Thread.Sleep(200);

            var matches = cams.Where(c => CameraCatalog.MatchesCoachAndCamera(SafeName(c), coachGroup, cameraFilter)).ToList();
            foreach (var m in matches) AddItemToSelection(m);
            if (matches.Count == 0)
                return UiStepResult.Fail(string.Format("Loaded {0} camera(s), none matched Coach='{1}' & Cameras='{2}'.", cams.Count, coachGroup, cameraFilter));

            return UiStepResult.Ok(string.Format("PASS: Matched {0} camera(s) for {1}: {2}", matches.Count, coachGroup, string.Join(", ", matches.Select(SafeName))));
        }

        public static UiStepResult TestOpenPlayerVideoDownloaded(Process proc, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            FocusWindow(mainWin);
            Thread.Sleep(250);

            // Find "Player" menu/dropdown in top bar (exact AutomationId: mniPlayer)
            var playerMenu = FindElementByAutomationId(mainWin, "mniPlayer")
                             ?? FindBestClickableByText(mainWin, "Player", true)
                             ?? FindElementByNameContains(mainWin, null, "Player", false);
            if (playerMenu == null) return UiStepResult.Fail("Could not locate 'Player' menu in top bar. Click #15 to dump controls.");

            log("Opening 'Player': " + DescribeElement(playerMenu));

            // Try ExpandCollapsePattern -> ClickElementReliable -> physical mouse click until popup shows
            AutomationElement item = TryOpenPlayerAndFindDownloadedItem(proc.Id, mainWin, playerMenu, log);
            if (item == null)
                return UiStepResult.Fail("Opened 'Player' (" + DescribeElement(playerMenu) + "), but could not locate 'Video Downloaded' dropdown item.");

            log("Clicking 'Video Downloaded': " + DescribeElement(item));
            ClickElementReliable(item, mainWin);
            Thread.Sleep(600);

            var openBtn = FindElementByAutomationId(mainWin, "btnAccept")
                          ?? FindBestClickableByText(mainWin, "Open", true);
            if (openBtn == null)
            {
                MouseClickCenter(item, mainWin);
                Thread.Sleep(600);
                openBtn = FindElementByAutomationId(mainWin, "btnAccept")
                          ?? FindBestClickableByText(mainWin, "Open", true);
            }

            return openBtn != null
                ? UiStepResult.Ok("PASS: Opened 'Player -> Video Downloaded' screen.")
                : UiStepResult.Fail("Clicked 'Video Downloaded', but 'Open' button was not found.");
        }

        public static UiStepResult TestClickOpenAndListCameras(Process proc, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            var openBtn = FindElementByAutomationId(mainWin, "btnAccept")
                          ?? FindBestClickableByText(mainWin, "Open", true);
            if (openBtn == null) return UiStepResult.Fail("Could not find 'Open' (btnAccept). Open 'Player -> Video Downloaded' (#10) first.");

            log("Clicking 'Open': " + DescribeElement(openBtn));
            ClickElementReliable(openBtn, mainWin);

            var deadline = DateTime.UtcNow.AddSeconds(30);
            List<AutomationElement> leaves = new List<AutomationElement>();
            AutomationElement exportBtn = null;
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(600);
                exportBtn = FindElementByExactName(mainWin, ControlType.Button, "EXPORT")
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "EXPORT", false);
                leaves = GetCameraLeafNodes(mainWin);
                if (exportBtn != null && leaves.Count > 0) break;
            }

            if (leaves.Count == 0)
                return UiStepResult.Fail("Clicked 'Open', but no camera entries loaded in the left tree (check if raw folder has recordings).");

            string names = string.Join(", ", leaves.Select(SafeName).Where(s => !string.IsNullOrEmpty(s)));
            return UiStepResult.Ok(string.Format("PASS: Loaded {0} camera(s): {1} | EXPORT button ready={2}",
                leaves.Count, names, exportBtn != null));
        }

        public static UiStepResult TestSelectCameraAndClickExport(Process proc, string coachGroup, string cameraFilter, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            var leaves = GetCameraLeafNodes(mainWin);
            if (leaves.Count == 0)
                return UiStepResult.Fail("No cameras in tree yet. Click #12 ('Click Open & List Cameras') first.");

            AutomationElement target = leaves[0];
            if (!CameraCatalog.IsAll(cameraFilter))
            {
                var found = leaves.FirstOrDefault(l => CameraCatalog.MatchesAnyCamera(SafeName(l), cameraFilter));
                if (found != null) target = found;
                else log("[WARN] '" + cameraFilter + "' not found in leaf names; using first camera '" + SafeName(target) + "'.");
            }

            log("Selecting camera node: " + DescribeElement(target));
            SelectOrClick(target);
            Thread.Sleep(500);

            var exportBtn = FindElementByExactName(mainWin, ControlType.Button, "EXPORT")
                            ?? FindElementByNameContains(mainWin, ControlType.Button, "EXPORT", false);
            if (exportBtn == null)
                return UiStepResult.Fail("Could not find 'EXPORT' button.");

            log("Clicking 'EXPORT': " + DescribeElement(exportBtn));
            ClickElementReliable(exportBtn, mainWin);

            var expWin = WaitForWindow(proc.Id, "Export Video", 8, CancellationToken.None);
            if (expWin == null)
            {
                MouseClickCenter(exportBtn, mainWin);
                expWin = WaitForWindow(proc.Id, "Export Video", 5, CancellationToken.None);
            }

            return expWin != null
                ? UiStepResult.Ok("PASS: Selected '" + SafeName(target) + "' and opened 'Export Video' dialog.")
                : UiStepResult.Fail("Clicked 'EXPORT', but 'Export Video' window did not appear.");
        }

        private static AutomationElement TryOpenPlayerAndFindDownloadedItem(int procId, AutomationElement mainWin, AutomationElement playerMenu, Action<string> log)
        {
            // Attempt 1: ExpandCollapsePattern
            try
            {
                object ecObj;
                if (playerMenu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out ecObj))
                {
                    ((ExpandCollapsePattern)ecObj).Expand();
                    var found = WaitForAnyPopupItem(procId, "Video Downloaded", 1800);
                    if (found != null) return found;
                }
            }
            catch { }

            // Attempt 2: ClickElementReliable
            ClickElementReliable(playerMenu, mainWin);
            var found2 = WaitForAnyPopupItem(procId, "Video Downloaded", 1800);
            if (found2 != null) return found2;

            // Attempt 3: Physical mouse click at center of Player button (and slightly right on the dropdown chevron if wide)
            if (MouseClickCenter(playerMenu, mainWin))
            {
                var found3 = WaitForAnyPopupItem(procId, "Video Downloaded", 1800);
                if (found3 != null) return found3;
            }
            try
            {
                var r = playerMenu.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 30)
                {
                    FocusWindow(mainWin);
                    SetCursorPos((int)(r.Right - 14), (int)(r.Top + r.Height / 2.0));
                    Thread.Sleep(60);
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(50);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    log("Retried clicking Player dropdown arrow (chevron).");
                    return WaitForAnyPopupItem(procId, "Video Downloaded", 2000);
                }
            }
            catch { }

            return null;
        }

        private static AutomationElement WaitForAnyPopupItem(int procId, string token, int timeoutMs)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                // 1. Search all top-level windows belonging to Vmt.exe (WPF Popup creates PopupRoot window)
                foreach (var w in GetTopWindows(procId))
                {
                    if (token.IndexOf("Video Downloaded", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var exactId = FindElementByAutomationId(w, "mniDownloadPlayer");
                        if (exactId != null) return exactId;
                    }
                    var el = FindBestClickableByText(w, token);
                    if (el != null) return el;
                }
                // 2. Search RootElement descendants (MenuItem / ListItem / Text / Button)
                var pop = FindPopupMenuItemByName(token);
                if (pop != null) return pop;
                Thread.Sleep(200);
            }
            return null;
        }

        public static UiStepResult TestSetPlayerRawPath(Process proc, string rawFolderPath, Action<string> log)
        {
            if (proc == null) return UiStepResult.Fail("VMT_M is not running.");
            if (!IsRunAsAdministrator()) return UiStepResult.Fail("Restart as Admin first.");
            if (string.IsNullOrWhiteSpace(rawFolderPath) || !Directory.Exists(rawFolderPath))
                return UiStepResult.Fail("Raw folder does not exist: " + rawFolderPath);

            var mainWin = FindMainWindow(proc.Id);
            if (mainWin == null) return UiStepResult.Fail("Main VMT_M window not found.");

            var edits = FindDescendantsByType(mainWin, ControlType.Edit).Where(IsEnabledSafe).ToList();
            if (edits.Count > 0 && SetElementText(edits[0], rawFolderPath))
                return UiStepResult.Ok("PASS: Set Video path directly to " + rawFolderPath);

            var selectBtns = FindDescendantsByType(mainWin, ControlType.Button)
                .Where(b => IsEnabledSafe(b) && string.Equals(SafeName(b).Trim(), "Select", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (selectBtns.Count == 0) return UiStepResult.Fail("Neither Video path textbox nor 'Select' button found.");

            ClickOrInvoke(selectBtns[0]);
            Thread.Sleep(600);
            bool ok = SelectFolderInDialog(rawFolderPath, log, CancellationToken.None);
            return ok
                ? UiStepResult.Ok("PASS: Selected folder via Browse For Folder: " + rawFolderPath)
                : UiStepResult.Fail("Could not navigate Browse For Folder to: " + rawFolderPath);
        }

        // =========================================================================
        // UI Automation Helpers
        // =========================================================================
        private static AutomationElement FindMainWindow(int processId)
        {
            return FindWindowByTitle(processId, "Video Management Tool for Maintenance");
        }

        private static AutomationElement FindWindowByTitle(int processId, string titleContains)
        {
            if (string.IsNullOrWhiteSpace(titleContains)) return null;
            var topWins = GetTopWindows(processId);
            foreach (var w in topWins)
            {
                string n = SafeName(w);
                if (n.IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return w;
            }
            // Also check WPF child/owned ControlType.Window elements inside top-level windows
            foreach (var w in topWins)
            {
                try
                {
                    var children = w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
                    foreach (AutomationElement ch in children)
                    {
                        string cn = SafeName(ch);
                        if (cn.IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0)
                            return ch;
                    }
                }
                catch { }
            }
            return null;
        }

        private static AutomationElement FindBestClickableByText(AutomationElement root, string text, bool exactOnly = false)
        {
            try
            {
                var prefTypes = new[] { ControlType.Button, ControlType.MenuItem, ControlType.TabItem, ControlType.ListItem, ControlType.TreeItem };
                foreach (var t in prefTypes)
                {
                    var el = exactOnly
                        ? FindElementByExactName(root, t, text)
                        : FindElementByNameContains(root, t, text, false);
                    if (el != null && IsEnabledSafe(el)) return el;
                }

                // Fallback: find TextBlock and walk up to its clickable parent!
                var txt = exactOnly
                    ? FindElementByExactName(root, ControlType.Text, text)
                    : FindElementByNameContains(root, ControlType.Text, text, false);
                if (txt != null)
                {
                    var parent = TreeWalker.ControlViewWalker.GetParent(txt);
                    int depth = 0;
                    while (parent != null && depth < 3)
                    {
                        var pt = parent.Current.ControlType;
                        if (pt == ControlType.Button || pt == ControlType.MenuItem || pt == ControlType.ListItem || pt == ControlType.TabItem)
                            return parent;
                        parent = TreeWalker.ControlViewWalker.GetParent(parent);
                        depth++;
                    }
                    return txt;
                }
            }
            catch { }
            return null;
        }

        private static bool ClickElementReliable(AutomationElement el, AutomationElement parentWindow)
        {
            if (el == null) return false;

            // 1. Try InvokePattern / SelectionItemPattern on element or clickable parent
            try
            {
                object invObj;
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                {
                    ((InvokePattern)invObj).Invoke();
                    return true;
                }
            }
            catch { }

            try
            {
                var parent = TreeWalker.ControlViewWalker.GetParent(el);
                if (parent != null)
                {
                    object invObj;
                    if (parent.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                    {
                        ((InvokePattern)invObj).Invoke();
                        return true;
                    }
                }
            }
            catch { }

            try
            {
                object selObj;
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selObj))
                {
                    ((SelectionItemPattern)selObj).Select();
                    return true;
                }
            }
            catch { }

            // 2. Fallback: physical left mouse click at center of BoundingRectangle
            return MouseClickCenter(el, parentWindow);
        }

        private static bool MouseClickCenter(AutomationElement el, AutomationElement parentWindow)
        {
            try
            {
                if (parentWindow != null) FocusWindow(parentWindow);
                Thread.Sleep(150);
                var rect = el.Current.BoundingRectangle;
                if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return false;
                int cx = (int)(rect.Left + rect.Width / 2.0);
                int cy = (int)(rect.Top + rect.Height / 2.0);
                SetCursorPos(cx, cy);
                Thread.Sleep(60);
                mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(50);
                mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                return true;
            }
            catch { return false; }
        }

        private static string DescribeElement(AutomationElement el)
        {
            try
            {
                var c = el.Current;
                return string.Format("[{0}] Name='{1}' Id='{2}' Rect={3:0},{4:0} {5:0}x{6:0}",
                    c.ControlType != null ? c.ControlType.ProgrammaticName.Replace("ControlType.", "") : "?",
                    c.Name, c.AutomationId,
                    c.BoundingRectangle.Left, c.BoundingRectangle.Top,
                    c.BoundingRectangle.Width, c.BoundingRectangle.Height);
            }
            catch { return "[stale]"; }
        }

        private static AutomationElement WaitForWindow(int processId, string titleContains, int timeoutSec, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                var w = FindWindowByTitle(processId, titleContains);
                if (w != null) return w;
                Thread.Sleep(350);
            }
            return null;
        }

        private static void WaitForWindowToClose(int processId, string titleContains, int timeoutSec, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (FindWindowByTitle(processId, titleContains) == null) return;
                Thread.Sleep(300);
            }
        }

        private static void DismissDialog(AutomationElement dlg)
        {
            var btn = FindElementByExactName(dlg, ControlType.Button, "OK")
                      ?? FindElementByExactName(dlg, ControlType.Button, "Accept")
                      ?? FindElementByExactName(dlg, ControlType.Button, "Close")
                      ?? FindDescendantsByType(dlg, ControlType.Button).FirstOrDefault(IsEnabledSafe);
            if (btn != null && ClickOrInvoke(btn)) return;
            try
            {
                FocusWindow(dlg);
                System.Windows.Forms.SendKeys.SendWait("{ENTER}");
            }
            catch { }
        }

        private static List<AutomationElement> FindDescendantsByType(AutomationElement parent, ControlType type)
        {
            var list = new List<AutomationElement>();
            try
            {
                var coll = parent.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type));
                foreach (AutomationElement el in coll) list.Add(el);
            }
            catch { }
            return list;
        }

        private static AutomationElement FindElementByAutomationId(AutomationElement parent, string automationId)
        {
            if (parent == null || string.IsNullOrEmpty(automationId)) return null;
            try
            {
                return parent.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
            }
            catch { return null; }
        }

        private static AutomationElement FindElementByExactName(AutomationElement parent, ControlType type, string exactName)
        {
            try
            {
                var cond = type != null
                    ? (Condition)new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                        new PropertyCondition(AutomationElement.NameProperty, exactName, PropertyConditionFlags.IgnoreCase))
                    : new PropertyCondition(AutomationElement.NameProperty, exactName, PropertyConditionFlags.IgnoreCase);
                return parent.FindFirst(TreeScope.Descendants, cond);
            }
            catch { return null; }
        }

        private static AutomationElement FindElementByNameContains(AutomationElement parent, ControlType type, string token, bool exactFallback)
        {
            try
            {
                var coll = type != null
                    ? parent.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
                    : parent.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement el in coll)
                {
                    string n = SafeName(el);
                    if (string.IsNullOrEmpty(n)) continue;
                    if (exactFallback && string.Equals(n.Trim(), token, StringComparison.OrdinalIgnoreCase)) return el;
                    if (!exactFallback && n.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return el;
                }
            }
            catch { }
            return null;
        }

        private static AutomationElement FindElement(AutomationElement window, ControlSelector selector, bool allowPassword)
        {
            if (window == null || selector == null) return null;
            AutomationElementCollection all;
            try { all = window.FindAll(TreeScope.Descendants, Condition.TrueCondition); }
            catch { return null; }

            if (selector.AutomationIds != null)
            {
                foreach (var targetId in selector.AutomationIds)
                {
                    foreach (AutomationElement el in all)
                    {
                        try
                        {
                            var c = el.Current;
                            if (string.Equals(c.AutomationId, targetId, StringComparison.OrdinalIgnoreCase) &&
                                TypeMatches(c, selector.ControlType, allowPassword))
                                return el;
                        }
                        catch { }
                    }
                }
            }

            if (allowPassword)
            {
                foreach (AutomationElement el in all)
                {
                    try { var c = el.Current; if (c.IsPassword && c.IsEnabled) return el; }
                    catch { }
                }
            }

            if (selector.NameContains != null)
            {
                foreach (var token in selector.NameContains)
                {
                    foreach (AutomationElement el in all)
                    {
                        try
                        {
                            var c = el.Current;
                            if (!string.IsNullOrEmpty(c.Name) &&
                                c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 &&
                                TypeMatches(c, selector.ControlType, allowPassword) &&
                                c.IsEnabled)
                                return el;
                        }
                        catch { }
                    }
                }
            }

            return null;
        }

        private static bool TypeMatches(AutomationElement.AutomationElementInformation c, string expectedType, bool allowPassword)
        {
            if (string.IsNullOrEmpty(expectedType)) return true;
            string actual = c.ControlType != null ? c.ControlType.ProgrammaticName : "";
            if (actual.IndexOf(expectedType, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (allowPassword && c.IsPassword) return true;
            return false;
        }

        private static bool SelectComboBoxItemByPrefix(int procId, AutomationElement mainWin, AutomationElement combo, string prefix, Action<string> log)
        {
            object ecObj = null;
            try
            {
                // 1. Expand ComboBox (ExpandCollapsePattern -> fallback physical mouse click)
                if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out ecObj))
                {
                    ((ExpandCollapsePattern)ecObj).Expand();
                    Thread.Sleep(350);
                }
                else
                {
                    MouseClickCenter(combo, mainWin);
                    Thread.Sleep(350);
                }

                // 2. Collect candidate ListItems across combo, mainWin, and PopupRoot windows
                var candidates = new List<AutomationElement>();
                candidates.AddRange(FindDescendantsByType(combo, ControlType.ListItem));
                if (candidates.Count == 0)
                {
                    foreach (var w in GetTopWindows(procId))
                        candidates.AddRange(FindDescendantsByType(w, ControlType.ListItem));
                }
                if (candidates.Count == 0)
                    candidates.AddRange(FindDescendantsByType(AutomationElement.RootElement, ControlType.ListItem));

                AutomationElement match = null;
                var seenSamples = new List<string>();
                foreach (var item in candidates)
                {
                    string text = SafeName(item).Trim();
                    if (string.IsNullOrEmpty(text))
                    {
                        // WPF ComboBoxItem often puts display string inside child TextBlock!
                        var childTxt = FindDescendantsByType(item, ControlType.Text)
                            .Select(SafeName)
                            .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                        if (!string.IsNullOrEmpty(childTxt)) text = childTxt.Trim();
                    }

                    if (!string.IsNullOrEmpty(text) && seenSamples.Count < 8)
                        seenSamples.Add(text);

                    if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                        text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        match = item;
                        break;
                    }
                }

                if (match != null)
                {
                    SelectOrClick(match);
                    Thread.Sleep(150);
                    if (ecObj != null)
                    {
                        try { ((ExpandCollapsePattern)ecObj).Collapse(); } catch { }
                    }
                    log("Matched hour dropdown item: " + (string.IsNullOrEmpty(SafeName(match)) ? prefix : SafeName(match)));
                    return true;
                }

                if (seenSamples.Count > 0)
                    log("Dropdown items seen (no match for '" + prefix + "'): " + string.Join(" | ", seenSamples));
                else
                    log("No ListItem entries found in opened hour dropdown.");

                if (ecObj != null)
                {
                    try { ((ExpandCollapsePattern)ecObj).Collapse(); } catch { }
                }
            }
            catch (Exception ex)
            {
                log("Hour dropdown error: " + ex.Message);
            }
            return false;
        }

        private static bool SetElementText(AutomationElement el, string text)
        {
            try
            {
                object vpObj;
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                {
                    var vp = (ValuePattern)vpObj;
                    if (!vp.Current.IsReadOnly)
                    {
                        vp.SetValue(text);
                        return true;
                    }
                }
            }
            catch { }

            try
            {
                el.SetFocus();
                Thread.Sleep(100);
                System.Windows.Forms.SendKeys.SendWait("^a");
                Thread.Sleep(60);
                System.Windows.Forms.SendKeys.SendWait(EscapeSendKeys(text));
                return true;
            }
            catch { return false; }
        }

        private static bool ClickOrInvoke(AutomationElement el)
        {
            try
            {
                object invObj;
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                {
                    ((InvokePattern)invObj).Invoke();
                    return true;
                }
            }
            catch { }

            try
            {
                object selObj;
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selObj))
                {
                    ((SelectionItemPattern)selObj).Select();
                    return true;
                }
            }
            catch { }

            try
            {
                el.SetFocus();
                System.Windows.Forms.SendKeys.SendWait(" ");
                return true;
            }
            catch { return false; }
        }

        private static bool SelectOrClick(AutomationElement el)
        {
            try
            {
                object selObj;
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selObj))
                {
                    ((SelectionItemPattern)selObj).Select();
                    return true;
                }
            }
            catch { }
            return ClickOrInvoke(el);
        }

        private static void AddItemToSelection(AutomationElement el)
        {
            try
            {
                object selObj;
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selObj))
                {
                    ((SelectionItemPattern)selObj).AddToSelection();
                    return;
                }
            }
            catch { }
            ClickOrInvoke(el);
        }

        private static string CollectAllText(AutomationElement win)
        {
            var sb = new StringBuilder();
            try
            {
                sb.AppendLine(SafeName(win));
                var texts = FindDescendantsByType(win, ControlType.Text);
                foreach (var t in texts)
                {
                    string n = SafeName(t);
                    if (!string.IsNullOrWhiteSpace(n)) sb.AppendLine(n);
                }
            }
            catch { }
            return sb.ToString();
        }

        private static bool HasTextContaining(AutomationElement win, string token)
        {
            try
            {
                foreach (var t in FindDescendantsByType(win, ControlType.Text))
                {
                    if (SafeName(t).IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsDayNumber(string s)
        {
            int d;
            return int.TryParse((s ?? "").Trim(), out d) && d >= 1 && d <= 31;
        }

        private static void FocusWindow(AutomationElement el)
        {
            try
            {
                int hwnd = el.Current.NativeWindowHandle;
                if (hwnd != 0) SetForegroundWindow(new IntPtr(hwnd));
                else el.SetFocus();
            }
            catch { }
        }

        private static string EscapeSendKeys(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s ?? "")
            {
                if ("+^%~(){}[]".IndexOf(ch) >= 0)
                    sb.Append("{").Append(ch).Append("}");
                else
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        private static bool IsEnabledSafe(AutomationElement el)
        {
            try { return el.Current.IsEnabled; } catch { return false; }
        }

        private static bool IsPasswordSafe(AutomationElement el)
        {
            try { return el.Current.IsPassword; } catch { return false; }
        }

        private static string SafeName(AutomationElement el)
        {
            try { return el.Current.Name ?? ""; } catch { return ""; }
        }

        private static string SafeClass(AutomationElement el)
        {
            try { return el.Current.ClassName ?? ""; } catch { return ""; }
        }

        private static string SafeId(AutomationElement el)
        {
            try { return el.Current.AutomationId ?? ""; } catch { return ""; }
        }

        private static string SafeRect(AutomationElement el)
        {
            try { return el.Current.BoundingRectangle.ToString(); } catch { return ""; }
        }
    }
}
