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
