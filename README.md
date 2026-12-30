# VB CCTV Downloader (VMT_M Assistant)

A lightweight, standalone Windows desktop app (zero extra installs required) for downloading, testing, and exporting CCTV footage from **16-coach Vande Bharat (VB)** rakes using **Video Management Tool - VMT_M** (`C:\VMT\Vmt.exe`).

## Features

### 1. `1. Download (On Train)` — Requires NVR Connection
- Manual **Download Queue Table** (`download_queue.json`) — click **`+ Add New Row`** to queue as many NVR IPs as you want:
  - **`Run`** checkbox
  - **`IP Address`** (manual entry; **`IP Reference (BU1/2/5/6)`** popup shows Same-BU vs Different-BU IPs)
  - **`Coach`** dropdown (`DTC/TC/NDTC` or `MC`) so camera matching separates NVR coach cameras from paired MC cameras
  - **`Selected Cameras` + `Tick Cams...`** multi-select checklist (`DWC01–04`, `GWC01–02`, `PAC01–02`, `CC01–02`, `FCAM`, `LPFCAM`, `RPFCAM` with quick group buttons `All`, `DWC`, `GWC`, `PAC`, `CC`, `Cab`, `Clear`)
  - **`From (24h)`** / **`To (24h)`** dropdowns (`00:00`–`23:00`)
  - **`Date (dd-MM-yyyy)`**
  - Live **`Ping`** and **`Status`** columns
- Click **`Download (One by One)`** to run all checked rows sequentially through VMT_M (`USER LOGIN` → `NVR` → `Connection Settings` → `Manual` → `Test` → `Accept` → `Video and Audio List Download` → `Select an hour` → `Search cameras` → `Fast download` → `OPEN DOWNLOADED FILES` → `FILES DOWNLOAD` → `Close`).

### 2. `2. Export to MP4 (Office)` — Works Offline
- No NVR connection needed — run sitting in the office against downloaded raw folders (e.g. `F:\...`):
  - **`Export Raw Folder via VMT_M -> MP4`**: drives `Player` (`mniPlayer`) → `Video Downloaded` (`mniDownloadPlayer`) → `Video path` (`txtVideoPath`) / `Browse For Folder` → `Open` (`btnAccept`) → camera tree → `EXPORT` → `Export Video` → `Accept` → `Save As` → waits for `Exportiing Video Completed.` → `Close`, and verifies the output `.mp4` exists.
  - **`Convert Temp_Data (ffmpeg)`**: fast lossless (`-c copy -f mp4`) conversion and folder organization for already-decrypted raw files in `C:\VMT\Temp_Data`.

### 3. `3. Test Actions` — 15 Individual Verification Snippets
Test every single download & export trigger individually with `[PASS]` / `[FAIL]` output:
1. Launch / Attach VMT_M
2. Auto-Login (`USER LOGIN`)
3. Ping Selected Row IP
4. Open `NVR` → `Connection Settings`
5. Fill IP + Test (`NVR connection OK` / error)
6. Check `ffmpeg.exe`
7. Open Download + `Select an hour`
8. Select Day + From Hour (Tree / Dropdown)
9. Search Cameras & Match Ticked
10. Open `Player` → `Video Downloaded`
11. Set Video Path (`txtVideoPath`)
12. Click `Open` & List Cameras
13. Select Camera & Click `EXPORT`
14. Full Export → MP4 (Verify)
15. Dump Active VMT_M Controls (`vmt_ui_dump.txt`)

### 4. `Inspector & Map` and `Logs & Info`
- Live WPF UI Automation tree dump and editable `automation_map.json`.
- Environment checks and recent `C:\VMT\LogFile.txt` tail.

## Build from Source

No Visual Studio, NuGet, or Python required — uses Windows' built-in .NET Framework 4.x compiler (`csc.exe`):

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\build.ps1
```

## Notes
- **Run as Administrator**: `Vmt.exe` runs elevated, so Windows UIPI requires clicking **Restart as Admin** in the top banner for UI Automation to interact with VMT_M.
- Local runtime files (`settings.json`, `download_queue.json`, `profiles.json`, `*.log`, `vmt_ui_dump.txt`, `*.exe`) are excluded via `.gitignore` so credentials and logs are never committed.
