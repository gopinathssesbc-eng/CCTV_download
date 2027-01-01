using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace VbCctvDownloader
{
    public static class MediaProcessor
    {
        public static List<RawVideoFile> ScanRawFiles(string sourceFolder, string outputRootFolder, DateTime? filterStart, DateTime? filterEnd)
        {
            var list = new List<RawVideoFile>();
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                return list;

            var files = Directory.GetFiles(sourceFolder, "*", SearchOption.AllDirectories);
            foreach (var f in files)
            {
                string ext = Path.GetExtension(f);
                // VMT raw stream files have no extension (or occasionally .dav/.h264/.bin). Skip already converted .mp4 and temp metadata.
                if (string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".log", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase))
                    continue;

                var item = RawVideoFile.Parse(f, outputRootFolder);
                if (item.SizeBytes < 1024) continue; // skip empty/tiny stub files

                if (filterStart.HasValue && item.Timestamp.HasValue && item.Timestamp.Value < filterStart.Value)
                    continue;
                if (filterEnd.HasValue && item.Timestamp.HasValue && item.Timestamp.Value > filterEnd.Value)
                    continue;

                list.Add(item);
            }

            return list
                .OrderBy(r => r.Coach)
                .ThenBy(r => r.Camera)
                .ThenBy(r => r.Timestamp ?? DateTime.MinValue)
                .ThenBy(r => r.FileName)
                .ToList();
        }

        /// <summary>
        /// Scans a raw folder and groups detected files by camera with coach, channel, size, and time range stats.
        /// </summary>
        public static RawFolderAnalysis AnalyzeRawFolder(string sourceFolder, string outputRootFolder, DateTime? filterStart, DateTime? filterEnd)
        {
            var files = ScanRawFiles(sourceFolder, outputRootFolder, filterStart, filterEnd);
            return AnalyzeFiles(sourceFolder, files);
        }

        public static RawFolderAnalysis AnalyzeFiles(string sourceFolder, List<RawVideoFile> files)
        {
            var analysis = new RawFolderAnalysis
            {
                FolderPath = sourceFolder ?? "",
                Files = files ?? new List<RawVideoFile>()
            };

            if (analysis.Files.Count == 0)
                return analysis;

            analysis.TotalBytes = analysis.Files.Sum(f => f.SizeBytes);
            var dated = analysis.Files.Where(f => f.Timestamp.HasValue).Select(f => f.Timestamp.Value).ToList();
            if (dated.Count > 0)
            {
                analysis.OverallStart = dated.Min();
                analysis.OverallEnd = dated.Max();
            }

            analysis.Cameras = analysis.Files
                .GroupBy(f => !string.IsNullOrWhiteSpace(f.Location) ? f.Location : f.Camera, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var times = g.Where(x => x.Timestamp.HasValue).Select(x => x.Timestamp.Value).ToList();
                    var coaches = g.Select(x => x.Coach)
                        .Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, "UNKNOWN", StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c)
                        .ToList();
                    var channels = g.Select(x => x.Camera)
                        .Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, "cam00", StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c)
                        .ToList();

                    return new DetectedCameraInfo
                    {
                        CameraCode = g.Key.ToUpperInvariant(),
                        Coach = coaches.Count > 0 ? string.Join(", ", coaches) : "UNKNOWN",
                        Channel = channels.Count > 0 ? string.Join(", ", channels) : "--",
                        FileCount = g.Count(),
                        TotalBytes = g.Sum(x => x.SizeBytes),
                        StartTime = times.Count > 0 ? (DateTime?)times.Min() : null,
                        EndTime = times.Count > 0 ? (DateTime?)times.Max() : null
                    };
                })
                .OrderBy(c => c.CameraCode, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return analysis;
        }

        public static bool IsFileLocked(string path)
        {
            try
            {
                using (var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool ConvertAndOrganize(
            RawVideoFile item,
            string ffmpegPath,
            bool convertToMp4,
            bool keepRaw,
            Action<string> log,
            CancellationToken ct,
            out string errorMessage)
        {
            errorMessage = "";
            if (item == null || !File.Exists(item.FullPath))
            {
                errorMessage = "Source file not found.";
                return false;
            }

            if (IsFileLocked(item.FullPath))
            {
                errorMessage = "Skipped (file is currently locked/still downloading by VMT_M).";
                return false;
            }

            try
            {
                string targetDir = Path.GetDirectoryName(item.TargetMp4Path);
                if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                    Directory.CreateDirectory(targetDir);

                if (convertToMp4)
                {
                    if (!File.Exists(ffmpegPath))
                    {
                        errorMessage = "ffmpeg.exe not found at: " + ffmpegPath;
                        return false;
                    }

                    // If MP4 already exists in target folder with valid size, skip re-encoding
                    if (File.Exists(item.TargetMp4Path) && new FileInfo(item.TargetMp4Path).Length > 1024)
                    {
                        item.HasExistingMp4 = true;
                        item.Status = "Skipped (Exists)";
                        return true;
                    }

                    // Check if VMT already created a side-by-side .mp4 next to raw file
                    string siblingMp4 = item.FullPath + ".mp4";
                    if (File.Exists(siblingMp4) && !IsFileLocked(siblingMp4) && new FileInfo(siblingMp4).Length > 1024)
                    {
                        File.Copy(siblingMp4, item.TargetMp4Path, false);
                        item.HasExistingMp4 = true;
                        item.Status = "Copied MP4";
                        log("Copied existing MP4 -> " + item.TargetMp4Path);
                        return true;
                    }

                    string tempOut = item.TargetMp4Path + ".part";
                    if (File.Exists(tempOut)) File.Delete(tempOut);

                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = string.Format("-y -hide_banner -loglevel error -i \"{0}\" -c copy -f mp4 \"{1}\"", item.FullPath, tempOut),
                        UseShellExecute = false,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    };

                    using (var proc = Process.Start(psi))
                    {
                        var errBuf = new System.Text.StringBuilder();
                        proc.ErrorDataReceived += (s, e) => { if (e.Data != null) errBuf.AppendLine(e.Data); };
                        proc.BeginErrorReadLine();

                        while (!proc.WaitForExit(200))
                        {
                            if (ct.IsCancellationRequested)
                            {
                                try { proc.Kill(); } catch { }
                                try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                                errorMessage = "Cancelled.";
                                return false;
                            }
                        }

                        if (proc.ExitCode != 0 || !File.Exists(tempOut) || new FileInfo(tempOut).Length == 0)
                        {
                            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                            string detail = errBuf.ToString().Trim();
                            if (detail.IndexOf("Invalid data found when processing input", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                errorMessage = "Encrypted VMT raw file — export/decrypt in VMT_M first, then scan C:\\VMT\\Temp_Data.";
                            }
                            else
                            {
                                errorMessage = string.IsNullOrEmpty(detail)
                                    ? "ffmpeg failed with exit code " + proc.ExitCode
                                    : detail.Replace("\r", " ").Replace("\n", " ");
                            }
                            return false;
                        }
                    }

                    if (File.Exists(item.TargetMp4Path)) File.Delete(item.TargetMp4Path);
                    File.Move(tempOut, item.TargetMp4Path);
                    item.HasExistingMp4 = true;
                    item.Status = "Converted";
                    log("Converted -> " + item.TargetMp4Path);

                    if (!keepRaw)
                    {
                        try { File.Delete(item.FullPath); } catch { }
                    }
                    return true;
                }
                else
                {
                    // Copy raw file into organized folder
                    string targetRaw = Path.Combine(targetDir, Path.GetFileName(item.FullPath));
                    if (!File.Exists(targetRaw))
                    {
                        File.Copy(item.FullPath, targetRaw, false);
                        log("Copied raw -> " + targetRaw);
                    }
                    item.Status = "Organized (Raw)";
                    return true;
                }
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
