#requires -Version 5.1
<#
    DiskAnalyzerToolkit.ps1 — общие функции для скриптов DiskAnalyzer:
    быстрый обход каталогов (C#), правила очистки, построение плана,
    удаление/карантин и вспомогательные функции.

    Подключается через dot-source: . "$PSScriptRoot\DiskAnalyzerToolkit.ps1"
#>

$script:DiskAnalyzerHome = $PSScriptRoot

if (-not ('DiskScanNative' -as [type])) {
    $nativeCode = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

public class DiskFileEntry
{
    public string Path { get; set; }
    public long Size { get; set; }
    public DateTime LastWrite { get; set; }
    public DiskFileEntry() { }
    public DiskFileEntry(string path, long size, DateTime lastWrite) { Path = path; Size = size; LastWrite = lastWrite; }
}

public class DiskDirEntry
{
    public string Path { get; set; }
    public int Depth { get; set; }
    public long Size { get; set; }
    public long FileCount { get; set; }
    public long DirCount { get; set; }
    public DateTime LastWrite { get; set; }
    public DiskDirEntry() { }
    public DiskDirEntry(string path, int depth, long size, long files, long dirs, DateTime lastWrite)
    { Path = path; Depth = depth; Size = size; FileCount = files; DirCount = dirs; LastWrite = lastWrite; }
}

public class DiskExtEntry
{
    public string Extension { get; set; }
    public long Size { get; set; }
    public long Count { get; set; }
}

public class DiskAgeBucket
{
    public int Index { get; set; }
    public long Size { get; set; }
    public long Count { get; set; }
}

public class DiskScanResult
{
    public string Root { get; set; }
    public long TotalSize { get; set; }
    public long TotalFiles { get; set; }
    public long TotalDirs { get; set; }
    public int ReparseSkipped { get; set; }
    public int Errors { get; set; }
    public List<string> ErrorSamples { get; set; }
    public double DurationSeconds { get; set; }
    public List<DiskDirEntry> Directories { get; set; }
    public List<DiskFileEntry> TopFiles { get; set; }
    public List<DiskExtEntry> Extensions { get; set; }
    public List<DiskAgeBucket> AgeBuckets { get; set; }
    public DiskScanResult()
    {
        ErrorSamples = new List<string>();
        Directories = new List<DiskDirEntry>();
        TopFiles = new List<DiskFileEntry>();
        Extensions = new List<DiskExtEntry>();
        AgeBuckets = new List<DiskAgeBucket>();
    }
}

public class DiskMatchResult
{
    public bool RootExists { get; set; }
    public List<DiskFileEntry> Files { get; set; }
    public int Errors { get; set; }
    public List<string> ErrorSamples { get; set; }
    public DiskMatchResult() { Files = new List<DiskFileEntry>(); ErrorSamples = new List<string>(); }
}

public class DiskLevelSummary
{
    public int Level { get; set; }
    public int DirectoryCount { get; set; }
    public long TotalBytes { get; set; }
    public List<DiskDirEntry> Top { get; set; }
    public int RestCount { get; set; }
    public long RestBytes { get; set; }
    public DiskLevelSummary() { Top = new List<DiskDirEntry>(); }
}

public static class DiskScanNative
{
    private class Frame
    {
        public string Path;
        public int Depth;
        public bool Enumerated;
        public List<string> SubDirs = new List<string>();
        public int NextSub;
        public long Size;
        public long FileCount;
        public long DirCount;
        public DateTime LastWrite = DateTime.MinValue;
    }

    private class TopFileHeap
    {
        private readonly List<DiskFileEntry> _items = new List<DiskFileEntry>();
        private readonly int _capacity;
        public TopFileHeap(int capacity) { _capacity = capacity; }

        public void Add(DiskFileEntry entry)
        {
            if (_capacity <= 0) return;
            if (_items.Count < _capacity)
            {
                _items.Add(entry);
                SiftUp(_items.Count - 1);
            }
            else if (entry.Size > _items[0].Size)
            {
                _items[0] = entry;
                SiftDown(0);
            }
        }
        private void SiftUp(int index)
        {
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (_items[parent].Size <= _items[index].Size) break;
                DiskFileEntry tmp = _items[parent]; _items[parent] = _items[index]; _items[index] = tmp;
                index = parent;
            }
        }
        private void SiftDown(int index)
        {
            int last = _items.Count - 1;
            while (true)
            {
                int left = index * 2 + 1;
                int right = left + 1;
                int smallest = index;
                if (left <= last && _items[left].Size < _items[smallest].Size) smallest = left;
                if (right <= last && _items[right].Size < _items[smallest].Size) smallest = right;
                if (smallest == index) break;
                DiskFileEntry tmp = _items[index]; _items[index] = _items[smallest]; _items[smallest] = tmp;
                index = smallest;
            }
        }
        public List<DiskFileEntry> GetSorted()
        {
            List<DiskFileEntry> copy = new List<DiskFileEntry>(_items);
            copy.Sort(delegate(DiskFileEntry a, DiskFileEntry b)
            {
                int c = b.Size.CompareTo(a.Size);
                if (c != 0) return c;
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
            return copy;
        }
    }

    public static string NormalizePath(string path)
    {
        if (path == null) return string.Empty;
        string p = path.Trim();
        if (p.Length == 0) return p;
        p = Path.GetFullPath(p);
        if (p.Length > 3 && p.EndsWith("\\")) p = p.TrimEnd('\\');
        else if (p.Length == 2 && p[1] == ':') p = p + "\\";
        return p;
    }

    public static DiskScanResult Scan(string root, int topFiles)
    {
        return Scan(root, topFiles, null);
    }

    public static DiskScanResult Scan(string root, int topFiles, Action<long, long, string> progress)
    {
        DiskScanResult result = new DiskScanResult();
        result.Root = NormalizePath(root);
        if (!Directory.Exists(result.Root))
        {
            result.Errors = 1;
            result.ErrorSamples.Add("Каталог не найден: " + result.Root);
            return result;
        }
        DateTime scanStart = DateTime.Now;
        DateTime t30 = scanStart.AddDays(-30);
        DateTime t180 = scanStart.AddDays(-180);
        DateTime t365 = scanStart.AddDays(-365);
        DateTime t1095 = scanStart.AddDays(-1095);
        Stopwatch sw = Stopwatch.StartNew();

        Dictionary<string, long> extSize = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, long> extCount = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long[] ageSize = new long[5];
        long[] ageCount = new long[5];
        TopFileHeap topHeap = new TopFileHeap(topFiles);

        Stack<Frame> stack = new Stack<Frame>();
        stack.Push(new Frame { Path = result.Root, Depth = 0 });
        Stopwatch progressWatch = Stopwatch.StartNew();
        long filesSoFar = 0;
        long dirsDone = 0;

        while (stack.Count > 0)
        {
            Frame frame = stack.Peek();
            if (progress != null && progressWatch.ElapsedMilliseconds >= 250)
            {
                progressWatch.Restart();
                try { progress(filesSoFar, dirsDone, frame.Path); } catch { }
            }
            if (!frame.Enumerated)
            {
                frame.Enumerated = true;
                FileSystemInfo[] entries = null;
                try
                {
                    entries = new DirectoryInfo(frame.Path).GetFileSystemInfos();
                }
                catch (Exception ex)
                {
                    result.Errors++;
                    if (result.ErrorSamples.Count < 20) result.ErrorSamples.Add(frame.Path + " — " + ex.Message);
                }
                if (entries != null)
                {
                    for (int i = 0; i < entries.Length; i++)
                    {
                        FileSystemInfo entry = entries[i];
                        try
                        {
                            FileAttributes attributes = entry.Attributes;
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                result.ReparseSkipped++;
                                continue;
                            }
                            DirectoryInfo di = entry as DirectoryInfo;
                            if (di != null)
                            {
                                frame.SubDirs.Add(di.FullName);
                                continue;
                            }
                            FileInfo fi = (FileInfo)entry;
                            long length = fi.Length;
                            DateTime lastWrite = fi.LastWriteTime;
                            filesSoFar++;
                            frame.Size += length;
                            frame.FileCount++;
                            if (lastWrite > frame.LastWrite) frame.LastWrite = lastWrite;

                            string ext = fi.Extension;
                            if (ext == null) ext = string.Empty;
                            ext = ext.ToLowerInvariant();
                            long oldSize;
                            if (extSize.TryGetValue(ext, out oldSize)) extSize[ext] = oldSize + length; else extSize[ext] = length;
                            long oldCount;
                            if (extCount.TryGetValue(ext, out oldCount)) extCount[ext] = oldCount + 1; else extCount[ext] = 1;

                            int bucket;
                            if (lastWrite >= t30) bucket = 0;
                            else if (lastWrite >= t180) bucket = 1;
                            else if (lastWrite >= t365) bucket = 2;
                            else if (lastWrite >= t1095) bucket = 3;
                            else bucket = 4;
                            ageSize[bucket] += length;
                            ageCount[bucket]++;

                            topHeap.Add(new DiskFileEntry(fi.FullName, length, lastWrite));
                        }
                        catch (Exception ex)
                        {
                            result.Errors++;
                            if (result.ErrorSamples.Count < 20) result.ErrorSamples.Add(entry.FullName + " — " + ex.Message);
                        }
                    }
                }
            }

            if (frame.NextSub < frame.SubDirs.Count)
            {
                string sub = frame.SubDirs[frame.NextSub];
                frame.NextSub++;
                stack.Push(new Frame { Path = sub, Depth = frame.Depth + 1 });
            }
            else
            {
                stack.Pop();
                dirsDone++;
                result.Directories.Add(new DiskDirEntry(frame.Path, frame.Depth, frame.Size, frame.FileCount, frame.DirCount, frame.LastWrite));
                if (stack.Count > 0)
                {
                    Frame parent = stack.Peek();
                    parent.Size += frame.Size;
                    parent.FileCount += frame.FileCount;
                    parent.DirCount += frame.DirCount + 1;
                    if (frame.LastWrite > parent.LastWrite) parent.LastWrite = frame.LastWrite;
                }
                else
                {
                    result.TotalSize = frame.Size;
                    result.TotalFiles = frame.FileCount;
                    result.TotalDirs = frame.DirCount;
                }
            }
        }

        sw.Stop();
        result.DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2);

        List<KeyValuePair<string, long>> extList = new List<KeyValuePair<string, long>>(extSize);
        extList.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
        {
            int c = b.Value.CompareTo(a.Value);
            if (c != 0) return c;
            return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
        });
        for (int i = 0; i < extList.Count; i++)
        {
            result.Extensions.Add(new DiskExtEntry { Extension = extList[i].Key, Size = extList[i].Value, Count = extCount[extList[i].Key] });
        }
        for (int i = 0; i < 5; i++) result.AgeBuckets.Add(new DiskAgeBucket { Index = i, Size = ageSize[i], Count = ageCount[i] });
        result.TopFiles = topHeap.GetSorted();
        return result;
    }

    private static List<Regex> BuildPatterns(string[] patterns)
    {
        List<Regex> list = new List<Regex>();
        if (patterns == null || patterns.Length == 0)
        {
            list.Add(new Regex("^.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            return list;
        }
        for (int i = 0; i < patterns.Length; i++)
        {
            string p = patterns[i];
            if (string.IsNullOrEmpty(p) || p == "*" || p == "*.*")
            {
                list.Add(new Regex("^.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                continue;
            }
            string rx = Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".");
            list.Add(new Regex("^" + rx + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }
        return list;
    }

    private static bool MatchAny(string name, List<Regex> patterns)
    {
        for (int i = 0; i < patterns.Count; i++) if (patterns[i].IsMatch(name)) return true;
        return false;
    }

    public static DiskMatchResult FindFiles(string root, string[] patterns, bool recursive, int minAgeDays, bool singleFile, DateTime now)
    {
        DiskMatchResult result = new DiskMatchResult();
        if (string.IsNullOrEmpty(root)) return result;
        DateTime cutoff = minAgeDays > 0 ? now.AddDays(-minAgeDays) : DateTime.MaxValue;

        if (singleFile)
        {
            if (!File.Exists(root)) { result.RootExists = false; return result; }
            result.RootExists = true;
            try
            {
                FileInfo fi = new FileInfo(root);
                if (minAgeDays > 0 && fi.LastWriteTime > cutoff) return result;
                result.Files.Add(new DiskFileEntry(fi.FullName, fi.Length, fi.LastWriteTime));
            }
            catch (Exception ex)
            {
                result.Errors++;
                if (result.ErrorSamples.Count < 5) result.ErrorSamples.Add(root + " — " + ex.Message);
            }
            return result;
        }

        if (!Directory.Exists(root)) { result.RootExists = false; return result; }
        result.RootExists = true;
        List<Regex> regexes = BuildPatterns(patterns);
        Stack<string> stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(dir).GetFileSystemInfos();
            }
            catch (Exception ex)
            {
                result.Errors++;
                if (result.ErrorSamples.Count < 5) result.ErrorSamples.Add(dir + " — " + ex.Message);
                continue;
            }
            for (int i = 0; i < entries.Length; i++)
            {
                FileSystemInfo entry = entries[i];
                try
                {
                    FileAttributes attributes = entry.Attributes;
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    DirectoryInfo di = entry as DirectoryInfo;
                    if (di != null)
                    {
                        if (recursive) stack.Push(di.FullName);
                        continue;
                    }
                    if (!MatchAny(entry.Name, regexes)) continue;
                    DateTime lastWrite = entry.LastWriteTime;
                    if (minAgeDays > 0 && lastWrite > cutoff) continue;
                    result.Files.Add(new DiskFileEntry(entry.FullName, ((FileInfo)entry).Length, lastWrite));
                }
                catch (Exception ex)
                {
                    result.Errors++;
                    if (result.ErrorSamples.Count < 5) result.ErrorSamples.Add(entry.FullName + " — " + ex.Message);
                }
            }
        }
        return result;
    }

    private static bool PruneRecursive(string dir, ref int removed, int depth)
    {
        if (depth > 200) return false;
        bool hasEntries = false;
        string[] files = null;
        try { files = Directory.GetFiles(dir); } catch { return false; }
        if (files.Length > 0) hasEntries = true;
        string[] subDirs = null;
        try { subDirs = Directory.GetDirectories(dir); } catch { return false; }
        for (int i = 0; i < subDirs.Length; i++)
        {
            string sub = subDirs[i];
            try
            {
                FileAttributes attr = File.GetAttributes(sub);
                if ((attr & FileAttributes.ReparsePoint) != 0) { hasEntries = true; continue; }
                bool emptied = PruneRecursive(sub, ref removed, depth + 1);
                if (emptied)
                {
                    try { Directory.Delete(sub, false); removed++; } catch { hasEntries = true; }
                }
                else hasEntries = true;
            }
            catch { hasEntries = true; }
        }
        return !hasEntries;
    }

    public static int PruneEmptyDirectories(string root)
    {
        int removed = 0;
        try { PruneRecursive(root, ref removed, 0); } catch { }
        return removed;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        if (i == 0) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + " " + units[i];
        string fmt = v >= 100 ? "0" : (v >= 10 ? "0.0" : "0.00");
        return v.ToString(fmt, CultureInfo.InvariantCulture) + " " + units[i];
    }

    private static string CsvField(string value)
    {
        if (value == null) return "";
        if (value.IndexOfAny(new char[] { ',', '"', '\r', '\n' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static DiskLevelSummary GetLevelSummary(DiskScanResult scan, int level, int top)
    {
        DiskLevelSummary summary = new DiskLevelSummary();
        summary.Level = level;
        List<DiskDirEntry> items = new List<DiskDirEntry>();
        for (int i = 0; i < scan.Directories.Count; i++)
        {
            DiskDirEntry d = scan.Directories[i];
            if (d.Depth == level) { items.Add(d); summary.TotalBytes += d.Size; }
        }
        summary.DirectoryCount = items.Count;
        items.Sort(delegate(DiskDirEntry a, DiskDirEntry b)
        {
            int c = b.Size.CompareTo(a.Size);
            if (c != 0) return c;
            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });
        int n = Math.Min(Math.Max(top, 0), items.Count);
        for (int i = 0; i < n; i++) summary.Top.Add(items[i]);
        for (int i = n; i < items.Count; i++) { summary.RestCount++; summary.RestBytes += items[i].Size; }
        return summary;
    }

    public static void WriteDirectoriesCsv(DiskScanResult scan, string path, bool append)
    {
        List<DiskDirEntry> items = new List<DiskDirEntry>(scan.Directories);
        items.Sort(delegate(DiskDirEntry a, DiskDirEntry b)
        {
            int c = b.Size.CompareTo(a.Size);
            if (c != 0) return c;
            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        using (StreamWriter sw = new StreamWriter(path, append, new UTF8Encoding(true)))
        {
            if (!append) sw.Write("Root,Depth,Path,SizeBytes,Size,Files,Subdirs,PercentOfRoot,LastWrite\r\n");
            long rootBytes = scan.TotalSize;
            for (int i = 0; i < items.Count; i++)
            {
                DiskDirEntry d = items[i];
                double pct = rootBytes > 0 ? Math.Round(100.0 * d.Size / rootBytes, 2) : 0.0;
                sw.Write(CsvField(scan.Root)); sw.Write(',');
                sw.Write(d.Depth.ToString(CultureInfo.InvariantCulture)); sw.Write(',');
                sw.Write(CsvField(d.Path)); sw.Write(',');
                sw.Write(d.Size.ToString(CultureInfo.InvariantCulture)); sw.Write(',');
                sw.Write(CsvField(FormatSize(d.Size))); sw.Write(',');
                sw.Write(d.FileCount.ToString(CultureInfo.InvariantCulture)); sw.Write(',');
                sw.Write(d.DirCount.ToString(CultureInfo.InvariantCulture)); sw.Write(',');
                sw.Write(pct.ToString("0.##", CultureInfo.InvariantCulture)); sw.Write(',');
                if (d.LastWrite > new DateTime(1900, 1, 1)) sw.Write(d.LastWrite.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                sw.Write("\r\n");
            }
        }
    }

    public static string DeleteFileForce(string path)
    {
        try
        {
            FileAttributes attr = File.GetAttributes(path);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public static string MoveFileSafe(string source, string dest)
    {
        try
        {
            string destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            string srcRoot = Path.GetPathRoot(Path.GetFullPath(source));
            string dstRoot = Path.GetPathRoot(Path.GetFullPath(dest));
            if (string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(source, dest);
            }
            else
            {
                FileAttributes attr = File.GetAttributes(source);
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(source, attr & ~FileAttributes.ReadOnly);
                File.Copy(source, dest, false);
                try { File.Delete(source); }
                catch
                {
                    try { File.Delete(dest); } catch { }
                    throw;
                }
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
'@
    Add-Type -TypeDefinition $nativeCode -Language CSharp -ErrorAction Stop
}

# ---------------------------------------------------------------------------
# Форматирование и общие помощники
# ---------------------------------------------------------------------------

function Format-ByteSize {
    param([double]$Bytes, [int]$Decimals = -1)
    if ($Bytes -lt 0 -or [double]::IsNaN($Bytes)) { $Bytes = 0 }
    $units = @('Б', 'КБ', 'МБ', 'ГБ', 'ТБ', 'ПБ')
    $v = [double]$Bytes
    $i = 0
    while ($v -ge 1024 -and $i -lt ($units.Count - 1)) { $v /= 1024; $i++ }
    if ($i -eq 0) { return ('{0} {1}' -f ([long][math]::Round($v)), $units[$i]) }
    $fmt = '0.00'
    if ($Decimals -ge 0) { $fmt = if ($Decimals -eq 0) { '0' } else { '0.' + ('0' * $Decimals) } }
    elseif ($v -ge 100) { $fmt = '0' }
    elseif ($v -ge 10) { $fmt = '0.0' }
    $s = $v.ToString($fmt, [System.Globalization.CultureInfo]::InvariantCulture)
    return ('{0} {1}' -f $s, $units[$i])
}

function Format-Number {
    param([double]$Value)
    $n = [long][math]::Round($Value)
    $neg = $n -lt 0
    $s = [math]::Abs($n).ToString([System.Globalization.CultureInfo]::InvariantCulture)
    $s = [regex]::Replace($s, '\B(?=(\d{3})+(?!\d))', ' ')
    if ($neg) { return '-' + $s }
    return $s
}

function Get-ExtensionDisplayName {
    param([string]$Extension)
    if ([string]::IsNullOrEmpty($Extension)) { return '(без расширения)' }
    return $Extension
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object Security.Principal.WindowsPrincipal($id)
    return $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Write-TextFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [AllowEmptyString()][string]$Text = '',
        [switch]$Bom
    )
    $dir = Split-Path -Parent $Path
    if ($dir -and -not [System.IO.Directory]::Exists($dir)) { [void][System.IO.Directory]::CreateDirectory($dir) }
    $enc = New-Object System.Text.UTF8Encoding($Bom.IsPresent)
    [System.IO.File]::WriteAllText($Path, $Text, $enc)
}

function Read-JsonFile {
    param([Parameter(Mandatory)][string]$Path)
    $text = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    return ($text | ConvertFrom-Json)
}

function Write-JsonFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)]$Object,
        [int]$Depth = 12
    )
    $json = ConvertTo-Json -InputObject $Object -Depth $Depth
    Write-TextFile -Path $Path -Text $json
}

function Get-LocalFixedDrives {
    $list = New-Object System.Collections.Generic.List[object]
    foreach ($d in [System.IO.DriveInfo]::GetDrives()) {
        try {
            if ($d.DriveType -eq [System.IO.DriveType]::Fixed -and $d.IsReady) { $list.Add($d) }
        } catch { }
    }
    return @($list.ToArray() | Sort-Object Name)
}

function Get-DriveSpaceInfo {
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($d in [System.IO.DriveInfo]::GetDrives()) {
        try {
            if ($d.DriveType -ne [System.IO.DriveType]::Fixed -or -not $d.IsReady) { continue }
            $total = [long]$d.TotalSize
            $free = [long]$d.AvailableFreeSpace
            $used = $total - $free
            $freePct = if ($total -gt 0) { [math]::Round(100.0 * $free / $total, 1) } else { 0.0 }
            $out.Add([pscustomobject]@{
                Name        = $d.Name.TrimEnd('\')
                Root        = $d.RootDirectory.FullName
                Format      = $d.DriveFormat
                TotalBytes  = $total
                UsedBytes   = $used
                FreeBytes   = $free
                FreePercent = $freePct
            })
        } catch { }
    }
    return $out.ToArray()
}

function Resolve-ScanRoot {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'Пустой путь.' }
    $p = $Path.Trim().Trim('"')
    if ($p -match '^[A-Za-z]:$') { $p = $p + '\' }
    try { $full = [System.IO.Path]::GetFullPath($p) } catch { throw "Некорректный путь: $Path" }
    if (-not [System.IO.Directory]::Exists($full)) { throw "Каталог не найден: $full" }
    if ($full.Length -gt 3) { $full = $full.TrimEnd('\') }
    return $full
}

# ---------------------------------------------------------------------------
# Правила очистки
# ---------------------------------------------------------------------------

function New-CleanupTarget {
    param(
        [Parameter(Mandatory)][string]$Path,
        [string[]]$Pattern = @('*'),
        [switch]$Recursive,
        [int]$MinAgeDays = 0,
        [switch]$PruneEmptyDirs,
        [switch]$SingleFile,
        [switch]$PresenceOnly
    )
    [pscustomobject]@{
        Path           = $Path
        Pattern        = @($Pattern)
        Recursive      = [bool]$Recursive
        MinAgeDays     = $MinAgeDays
        PruneEmptyDirs = [bool]$PruneEmptyDirs
        SingleFile     = [bool]$SingleFile
        PresenceOnly   = [bool]$PresenceOnly
    }
}

function New-CleanupRule {
    param(
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][string]$Title,
        [Parameter(Mandatory)][ValidateSet('Safe', 'Caution', 'Manual')][string]$Category,
        [Parameter(Mandatory)][ValidateSet('Delete', 'Quarantine', 'Manual')][string]$Action,
        [object[]]$Targets = @(),
        [string]$Notes = '',
        [switch]$NeedsAdmin
    )
    [pscustomobject]@{
        Id         = $Id
        Title      = $Title
        Category   = $Category
        Action     = $Action
        Targets    = @($Targets)
        Notes      = $Notes
        NeedsAdmin = [bool]$NeedsAdmin
    }
}

function Get-DirectoryTargets {
    param(
        [string[]]$PathPatterns,
        [string[]]$Pattern = @('*'),
        [switch]$Recursive,
        [int]$MinAgeDays = 0,
        [switch]$PruneEmptyDirs,
        [switch]$PresenceOnly
    )
    $targets = New-Object System.Collections.Generic.List[object]
    foreach ($patternPath in $PathPatterns) {
        $found = @()
        try {
            if ([System.Management.Automation.WildcardPattern]::ContainsWildcardCharacters($patternPath)) {
                $found = @(Get-ChildItem -Path $patternPath -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
            } elseif ([System.IO.Directory]::Exists($patternPath)) {
                $found = @($patternPath)
            }
        } catch { }
        foreach ($f in @($found | Select-Object -Unique)) {
            $targets.Add((New-CleanupTarget -Path $f -Pattern $Pattern -Recursive:$Recursive -MinAgeDays $MinAgeDays -PruneEmptyDirs:$PruneEmptyDirs -PresenceOnly:$PresenceOnly))
        }
    }
    return $targets.ToArray()
}

function Get-BrowserCacheDirectories {
    $local = $env:LOCALAPPDATA
    $dirs = New-Object System.Collections.Generic.List[string]
    $addPatterns = {
        param([string[]]$Patterns)
        foreach ($pat in $Patterns) {
            try {
                foreach ($d in @(Get-ChildItem -Path $pat -Directory -Force -ErrorAction SilentlyContinue)) { $dirs.Add($d.FullName) }
            } catch { }
        }
    }
    $profileCacheNames = @('Cache', 'Code Cache', 'GPUCache', 'DawnCache', 'DawnGraphiteCache', 'DawnWebGPUCache', 'GrShaderCache', 'ShaderCache', 'GraphiteDawnCache', 'Media Cache')
    $chromiumBases = @(
        (Join-Path $local 'Google\Chrome\User Data'),
        (Join-Path $local 'Microsoft\Edge\User Data'),
        (Join-Path $local 'BraveSoftware\Brave-Browser\User Data'),
        (Join-Path $local 'Yandex\YandexBrowser\User Data'),
        (Join-Path $local 'Vivaldi\User Data'),
        (Join-Path $local 'Chromium\User Data')
    )
    foreach ($base in $chromiumBases) {
        if (-not [System.IO.Directory]::Exists($base)) { continue }
        $patterns = New-Object System.Collections.Generic.List[string]
        foreach ($n in $profileCacheNames) {
            $patterns.Add((Join-Path $base ('*\' + $n)))
            $patterns.Add((Join-Path $base $n))
        }
        $patterns.Add((Join-Path $base '*\Service Worker\CacheStorage'))
        $patterns.Add((Join-Path $base '*\Service Worker\ScriptCache'))
        & $addPatterns @($patterns)
    }
    foreach ($op in @('Opera Stable', 'Opera GX Stable')) {
        $base = Join-Path $local ('Opera Software\' + $op)
        if (-not [System.IO.Directory]::Exists($base)) { continue }
        $patterns = @()
        foreach ($n in ($profileCacheNames + @('System Cache'))) { $patterns += (Join-Path $base $n) }
        & $addPatterns $patterns
    }
    $ffBase = Join-Path $local 'Mozilla\Firefox\Profiles'
    if ([System.IO.Directory]::Exists($ffBase)) {
        $patterns = @()
        foreach ($n in @('cache2', 'startupCache', 'thumbnails', 'shader-cache', 'jumpListCache')) { $patterns += (Join-Path $ffBase ('*\' + $n)) }
        & $addPatterns $patterns
    }
    return @($dirs.ToArray() | Select-Object -Unique)
}

function Get-DefaultCleanupRules {
    param(
        [int]$TempAgeDays = 1,
        [int]$DownloadsAgeDays = 30,
        [int]$LogAgeDays = 30,
        [int]$InetCacheAgeDays = 1
    )
    $local = $env:LOCALAPPDATA
    $programData = $env:ProgramData
    $profileDir = $env:USERPROFILE
    $winDir = $env:SystemRoot
    $sysDrive = $env:SystemDrive
    $rules = New-Object System.Collections.Generic.List[object]

    # --- Безопасные правила ---
    $rules.Add((New-CleanupRule -Id 'user-temp' -Title 'Временные файлы пользователя (%TEMP%)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $local 'Temp')) -Recursive -MinAgeDays $TempAgeDays -PruneEmptyDirs) `
        -Notes ("Файлы старше {0} дн. в %LOCALAPPDATA%\Temp; занятые файлы пропускаются." -f $TempAgeDays)))

    $rules.Add((New-CleanupRule -Id 'windows-temp' -Title 'Временные файлы Windows (%SystemRoot%\Temp)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $winDir 'Temp')) -Recursive -MinAgeDays $TempAgeDays -PruneEmptyDirs) `
        -Notes ("Файлы старше {0} дн. в %SystemRoot%\Temp; часть файлов может требовать прав администратора." -f $TempAgeDays)))

    $crashTargets = @()
    $crashTargets += @(Get-DirectoryTargets -PathPatterns @(
            (Join-Path $local 'CrashDumps'),
            (Join-Path $local 'Microsoft\Windows\WER\ReportArchive'),
            (Join-Path $local 'Microsoft\Windows\WER\ReportQueue'),
            (Join-Path $programData 'Microsoft\Windows\WER\ReportArchive'),
            (Join-Path $programData 'Microsoft\Windows\WER\ReportQueue'),
            (Join-Path $winDir 'Minidump'),
            (Join-Path $winDir 'LiveKernelReports')
        ) -Recursive -PruneEmptyDirs)
    $memDump = Join-Path $winDir 'MEMORY.DMP'
    if ([System.IO.File]::Exists($memDump)) { $crashTargets += New-CleanupTarget -Path $memDump -SingleFile }
    $rules.Add((New-CleanupRule -Id 'crash-dumps' -Title 'Дампы и отчёты об ошибках (WER, CrashDumps)' -Category 'Safe' -Action 'Delete' `
        -Targets $crashTargets `
        -Notes 'Дампы падений и очереди отчётов об ошибках. Системные дампы (Windows\Minidump, MEMORY.DMP) удаляются только с правами администратора.'))

    $rules.Add((New-CleanupRule -Id 'thumbnails' -Title 'Кэш миниатюр и значков Проводника' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $local 'Microsoft\Windows\Explorer')) -Pattern @('thumbcache_*.db', 'iconcache_*.db')) `
        -Notes 'Файлы thumbcache_*.db и iconcache_*.db; занятые Проводником файлы пропускаются.'))

    $browserTargets = @()
    foreach ($d in (Get-BrowserCacheDirectories)) { $browserTargets += New-CleanupTarget -Path $d -Recursive -PruneEmptyDirs }
    $rules.Add((New-CleanupRule -Id 'browser-cache' -Title 'Кэш браузеров (Chrome, Edge, Firefox, Яндекс, Brave, Opera)' -Category 'Safe' -Action 'Delete' `
        -Targets $browserTargets `
        -Notes 'Перед очисткой закройте браузеры; занятые файлы будут пропущены. Пароли, история и закладки не затрагиваются.'))

    $gpuDirs = @('D3DSCache', 'NVIDIA\DXCache', 'NVIDIA\GLCache', 'NVIDIA\ComputeCache', 'AMD\DxCache', 'AMD\GLCache', 'AMD\DxcCache', 'Intel\ShaderCache') | ForEach-Object { Join-Path $local $_ }
    $rules.Add((New-CleanupRule -Id 'gpu-caches' -Title 'Кэши шейдеров GPU (DirectX, NVIDIA, AMD, Intel)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns $gpuDirs -Recursive -PruneEmptyDirs) `
        -Notes 'Кэш шейдеров graphics-драйверов; пересоздаётся автоматически.'))

    $devDirs = @('npm-cache', 'pip\Cache', 'Yarn\Cache') | ForEach-Object { Join-Path $local $_ }
    $rules.Add((New-CleanupRule -Id 'dev-caches' -Title 'Кэши пакетных менеджеров (npm, pip, Yarn)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns $devDirs -Recursive -PruneEmptyDirs) `
        -Notes 'Кэш npm, pip и Yarn; при следующей установке пакеты скачиваются заново.'))

    $rules.Add((New-CleanupRule -Id 'windows-logs' -Title 'Старые журналы Windows (CBS, DISM и др.)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $winDir 'Logs')) -Pattern @('*.log', '*.etl') -Recursive -MinAgeDays $LogAgeDays) `
        -Notes ("Файлы *.log и *.etl старше {0} дн. в %SystemRoot%\Logs; часть журналов требует прав администратора." -f $LogAgeDays)))

    $rules.Add((New-CleanupRule -Id 'inetcache' -Title 'Кэш WinINet / Internet Explorer (INetCache)' -Category 'Safe' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $local 'Microsoft\Windows\INetCache')) -Recursive -MinAgeDays $InetCacheAgeDays -PruneEmptyDirs) `
        -Notes ("Кэш WinINet старше {0} дн.; занятые файлы пропускаются." -f $InetCacheAgeDays)))

    # --- Осторожные правила ---
    $rules.Add((New-CleanupRule -Id 'downloads-old' -Title 'Файлы в «Загрузки» старше срока' -Category 'Caution' -Action 'Quarantine' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $profileDir 'Downloads')) -MinAgeDays $DownloadsAgeDays) `
        -Notes ("Файлы верхнего уровня в «Загрузки» старше {0} дн. (вложенные папки не обходятся); перемещаются в карантин с возможностью восстановления." -f $DownloadsAgeDays)))

    $rules.Add((New-CleanupRule -Id 'windows-update-cache' -Title 'Кэш загруженных обновлений Windows' -Category 'Caution' -Action 'Delete' `
        -Targets @(Get-DirectoryTargets -PathPatterns @((Join-Path $winDir 'SoftwareDistribution\Download')) -Recursive -PruneEmptyDirs) `
        -Notes 'Содержимое %SystemRoot%\SoftwareDistribution\Download; нужны права администратора. Занятые службой Windows Update файлы пропускаются.' -NeedsAdmin))

    # --- Только вручную ---
    $recyclePath = "$sysDrive\`$Recycle.Bin"
    $rules.Add((New-CleanupRule -Id 'recycle-bin' -Title 'Корзина' -Category 'Manual' -Action 'Manual' `
        -Targets @(Get-DirectoryTargets -PathPatterns @($recyclePath) -Recursive) `
        -Notes 'Очистите вручную: правый щелчок по «Корзине» -> «Очистить корзину». Программа корзину не очищает.'))

    $oldPath = "$sysDrive\Windows.old"
    $rules.Add((New-CleanupRule -Id 'windows-old' -Title 'Предыдущая установка Windows (Windows.old)' -Category 'Manual' -Action 'Manual' `
        -Targets @(Get-DirectoryTargets -PathPatterns @($oldPath) -PresenceOnly) `
        -Notes 'Обнаружена папка предыдущей установки Windows. Размер не оценивается (обход может быть долгим); удаляется через «Параметры -> Система -> Память -> Временные файлы» или «Очистка диска».'))

    $hib = "$sysDrive\hiberfil.sys"
    $hibTargets = @()
    if ([System.IO.File]::Exists($hib)) { $hibTargets += New-CleanupTarget -Path $hib -SingleFile }
    $rules.Add((New-CleanupRule -Id 'hiberfil' -Title 'Файл гибернации (hiberfil.sys)' -Category 'Manual' -Action 'Manual' `
        -Targets $hibTargets `
        -Notes 'Отключается командой "powercfg /h off" в командной строке от имени администратора.'))

    $sysTargets = @()
    foreach ($f in @("$sysDrive\pagefile.sys", "$sysDrive\swapfile.sys")) {
        if ([System.IO.File]::Exists($f)) { $sysTargets += New-CleanupTarget -Path $f -SingleFile }
    }
    $rules.Add((New-CleanupRule -Id 'pagefile' -Title 'Файл подкачки (pagefile.sys, swapfile.sys)' -Category 'Manual' -Action 'Manual' `
        -Targets $sysTargets `
        -Notes 'Управляются системой; вручную не удаляйте.'))

    return $rules.ToArray()
}

# ---------------------------------------------------------------------------
# Построение плана очистки
# ---------------------------------------------------------------------------

function Get-CleanupPlan {
    param(
        [object[]]$Rules = @(),
        [switch]$CollectItems,
        [int]$SampleSize = 10,
        [datetime]$Now = (Get-Date)
    )
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $groups = New-Object System.Collections.Generic.List[object]
    $totals = @{
        Safe    = @{ Bytes = [long]0; Files = [long]0 }
        Caution = @{ Bytes = [long]0; Files = [long]0 }
        Manual  = @{ Bytes = [long]0; Files = [long]0 }
    }
    # Стабильный порядок: сначала Safe, затем Caution, Manual; внутри категории —
    # в порядке объявления правил (важно для приоритета при дедупликации).
    $ordered = New-Object System.Collections.Generic.List[object]
    foreach ($cat in @('Safe', 'Caution', 'Manual')) {
        foreach ($r in @($Rules)) {
            if ($r.Category -eq $cat) { $ordered.Add($r) }
        }
    }

    foreach ($rule in $ordered) {
        $group = [pscustomobject]@{
            Rule              = $rule
            Id                = $rule.Id
            Title             = $rule.Title
            Category          = $rule.Category
            Action            = $rule.Action
            Notes             = $rule.Notes
            NeedsAdmin        = [bool]$rule.NeedsAdmin
            FileCount         = [long]0
            TotalBytes        = [long]0
            Items             = (New-Object System.Collections.Generic.List[object])
            TopItems          = (New-Object System.Collections.Generic.List[object])
            AccessDenied      = 0
            ErrorSamples      = @()
            TargetCount       = @($rule.Targets).Count
            SkippedDuplicates = 0
            PresenceOnly      = $false
        }
        $errSamples = New-Object System.Collections.Generic.List[string]

        foreach ($target in @($rule.Targets)) {
            if ($target.PresenceOnly) {
                $exists = $false
                if ($target.SingleFile) { $exists = [System.IO.File]::Exists($target.Path) } else { $exists = [System.IO.Directory]::Exists($target.Path) }
                if ($exists) { $group.PresenceOnly = $true }
                continue
            }
            $patterns = @($target.Pattern)
            if ($patterns.Count -eq 0) { $patterns = @('*') }
            $match = [DiskScanNative]::FindFiles($target.Path, [string[]]$patterns, [bool]$target.Recursive, [int]$target.MinAgeDays, [bool]$target.SingleFile, $Now)
            if (-not $match.RootExists) { continue }
            if ($match.Errors -gt 0) { $group.AccessDenied += $match.Errors }
            foreach ($es in $match.ErrorSamples) { if ($errSamples.Count -lt 5) { $errSamples.Add($es) } }
            foreach ($f in $match.Files) {
                if (-not $seen.Add($f.Path)) { $group.SkippedDuplicates++; continue }
                $group.FileCount++
                $group.TotalBytes += [long]$f.Size
                $item = [pscustomobject]@{ Path = $f.Path; SizeBytes = [long]$f.Size; LastWriteTime = $f.LastWrite }
                if ($CollectItems) {
                    $group.Items.Add($item)
                    $group.TopItems.Add($item)
                } else {
                    $group.TopItems.Add($item)
                    if ($group.TopItems.Count -ge ($SampleSize * 4)) {
                        $sorted = @($group.TopItems | Sort-Object SizeBytes -Descending | Select-Object -First $SampleSize)
                        $group.TopItems.Clear()
                        foreach ($s in $sorted) { $group.TopItems.Add($s) }
                    }
                }
            }
        }
        $group.ErrorSamples = $errSamples.ToArray()
        $sortedTop = @($group.TopItems | Sort-Object SizeBytes -Descending | Select-Object -First $SampleSize)
        $group.TopItems.Clear()
        foreach ($s in $sortedTop) { $group.TopItems.Add($s) }

        $bucket = $totals[$rule.Category]
        $bucket.Bytes = [long]$bucket.Bytes + $group.TotalBytes
        $bucket.Files = [long]$bucket.Files + $group.FileCount
        $groups.Add($group)
    }

    return [pscustomobject]@{
        CreatedAt = $Now
        IsAdmin   = (Test-IsAdmin)
        Groups    = $groups.ToArray()
        Totals    = $totals
    }
}

function Format-CleanupPlanLines {
    param(
        [Parameter(Mandatory)]$Plan,
        [int]$TopItems = 5,
        [switch]$Detailed,
        [switch]$HideItems
    )
    $lines = New-Object System.Collections.Generic.List[string]
    $groups = @($Plan.Groups)
    $meta = @{
        Safe    = @{ Header = 'Безопасно — временные файлы и кэш (удаляются без восстановления)'; TotalLabel = 'Итого безопасно' }
        Caution = @{ Header = 'Осторожно — включаются флагом -IncludeCaution или явным выбором правила'; TotalLabel = 'Итого осторожно' }
        Manual  = @{ Header = 'Только вручную — программа эти файлы не трогает'; TotalLabel = 'Итого вручную' }
    }
    foreach ($cat in @('Safe', 'Caution', 'Manual')) {
        $cg = @($groups | Where-Object { $_.Category -eq $cat -and ($_.FileCount -gt 0 -or $_.TotalBytes -gt 0 -or $_.AccessDenied -gt 0 -or $_.PresenceOnly) })
        if ($cg.Count -eq 0) { continue }
        $sumBytes = [long]0
        $sumFiles = [long]0
        foreach ($g in $cg) { $sumBytes += [long]$g.TotalBytes; $sumFiles += [long]$g.FileCount }
        $lines.Add('')
        $lines.Add((' {0}:' -f $meta[$cat].Header))
        if ($Detailed) { $lines.Add(' ' + ('-' * 78)) }
        foreach ($g in $cg) {
            $presenceOnly = [bool]$g.PresenceOnly -and $g.FileCount -eq 0 -and $g.TotalBytes -eq 0
            $flags = @()
            if ($presenceOnly) { $flags += 'обнаружено, размер не оценивался' }
            if ($g.Action -eq 'Quarantine') { $flags += 'в карантин' }
            if ($g.Action -eq 'Delete' -and $g.Category -eq 'Safe') { $flags += 'удалить' }
            if ($g.NeedsAdmin) { $flags += 'нужны права администратора' }
            if ($g.AccessDenied -gt 0) { $flags += 'часть путей недоступна' }
            $flagText = if ($flags.Count -gt 0) { ' [' + ($flags -join '; ') + ']' } else { '' }
            if ($Detailed) {
                $lines.Add('')
                $lines.Add(('   [{0}] {1}' -f $g.Id, $g.Title))
                if ($presenceOnly) {
                    foreach ($target in @($g.Rule.Targets)) { $lines.Add(('      Обнаружено: {0}' -f $target.Path)) }
                } else {
                    $lines.Add(('      Размер: {0}; файлов: {1}{2}' -f (Format-ByteSize $g.TotalBytes), (Format-Number $g.FileCount), $flagText))
                }
                if ($g.Action -eq 'Delete') { $lines.Add('      Действие: удалить без возможности восстановления') }
                elseif ($g.Action -eq 'Quarantine') { $lines.Add('      Действие: переместить в карантин (восстановление: Restore-DiskCleanup.ps1)') }
                else { $lines.Add('      Действие: только отчёт, программа не удаляет') }
                if ($g.Notes) { $lines.Add('      Примечание: ' + $g.Notes) }
                if (-not $HideItems -and $TopItems -gt 0 -and $g.TopItems.Count -gt 0) {
                    $lines.Add('      Крупнейшие файлы:')
                    $n = 0
                    foreach ($it in $g.TopItems) {
                        if ($n -ge $TopItems) { break }
                        $lines.Add(('        {0,10}  {1}' -f (Format-ByteSize $it.SizeBytes), $it.Path))
                        $n++
                    }
                    if ($g.FileCount -gt $n) { $lines.Add(('        ... ещё {0} файлов' -f (Format-Number ($g.FileCount - $n)))) }
                }
            } else {
                if ($presenceOnly) {
                    $lines.Add(('    {0,-22} {1,10} {2,11}  {3}{4}' -f $g.Id, '-', '-', $g.Title, $flagText))
                } else {
                    $lines.Add(('    {0,-22} {1,10} {2,11}  {3}{4}' -f $g.Id, (Format-ByteSize $g.TotalBytes), ((Format-Number $g.FileCount) + ' ф.'), $g.Title, $flagText))
                }
            }
        }
        $lines.Add('')
        if ($presenceOnly -and $sumBytes -eq 0 -and $sumFiles -eq 0) {
            $lines.Add(('   {0}: размер не оценивался (только обнаружение)' -f $meta[$cat].TotalLabel))
        } else {
            $lines.Add(('   {0}: {1}, файлов: {2}' -f $meta[$cat].TotalLabel, (Format-ByteSize $sumBytes), (Format-Number $sumFiles)))
        }
    }
    if ($lines.Count -eq 0) { $lines.Add(' Кандидатов на очистку не найдено.') }
    return $lines.ToArray()
}

# ---------------------------------------------------------------------------
# Очистка и карантин
# ---------------------------------------------------------------------------

function Get-QuarantineRelativePath {
    param([Parameter(Mandatory)][string]$FullPath)
    $p = $FullPath
    if ($p.Length -ge 2 -and $p[1] -eq ':') { return $p.Substring(0, 1).ToUpperInvariant() + $p.Substring(2) }
    if ($p.StartsWith('\\')) { return 'UNC' + $p.Substring(1) }
    return $p.TrimStart('\')
}

function Get-UniqueDestinationPath {
    param([Parameter(Mandatory)][string]$Path)
    if (-not [System.IO.File]::Exists($Path) -and -not [System.IO.Directory]::Exists($Path)) { return $Path }
    $dir = [System.IO.Path]::GetDirectoryName($Path)
    $name = [System.IO.Path]::GetFileNameWithoutExtension($Path)
    $ext = [System.IO.Path]::GetExtension($Path)
    for ($i = 1; $i -lt 10000; $i++) {
        $candidate = Join-Path $dir ('{0}_{1}{2}' -f $name, $i, $ext)
        if (-not [System.IO.File]::Exists($candidate) -and -not [System.IO.Directory]::Exists($candidate)) { return $candidate }
    }
    throw "Не удалось подобрать свободное имя для $Path"
}

function Get-SafeDirectoryName {
    param([Parameter(Mandatory)][string]$BaseDir, [Parameter(Mandatory)][string]$Prefix)
    $candidate = Join-Path $BaseDir $Prefix
    $n = 2
    while ([System.IO.Directory]::Exists($candidate)) {
        $candidate = Join-Path $BaseDir ('{0}-{1}' -f $Prefix, $n)
        $n++
    }
    return $candidate
}

function Invoke-CleanupApply {
    param(
        [Parameter(Mandatory)]$Plan,
        [string]$BackupRoot = '',
        [string]$LogDir = ''
    )
    if (-not $BackupRoot) { $BackupRoot = Join-Path $script:DiskAnalyzerHome 'Backups' }
    if (-not $LogDir) { $LogDir = Join-Path $script:DiskAnalyzerHome 'Logs' }
    $started = Get-Date
    $stamp = $started.ToString('yyyyMMdd-HHmmss')
    $isAdmin = Test-IsAdmin
    $deletedBytes = [long]0
    $deletedFiles = [long]0
    $quarantineBytes = [long]0
    $quarantineFiles = [long]0
    $skippedFiles = [long]0
    $skippedBytes = [long]0
    $skipped = New-Object System.Collections.Generic.List[object]
    $logRows = New-Object System.Collections.Generic.List[object]
    $ruleResults = New-Object System.Collections.Generic.List[object]
    $quarantineItems = New-Object System.Collections.Generic.List[object]
    $quarantineDir = ''
    $prunedTotal = 0
    $maxSkippedDetail = 500

    $groups = @($Plan.Groups | Where-Object { $_.Category -ne 'Manual' -and $_.FileCount -gt 0 })

    foreach ($group in $groups) {
        $gDeleted = [long]0; $gDeletedBytes = [long]0
        $gQuar = [long]0; $gQuarBytes = [long]0
        $gSkip = [long]0; $gSkipBytes = [long]0
        $gPruned = 0

        if ($group.NeedsAdmin -and -not $isAdmin) {
            $gSkip = [long]$group.FileCount
            $gSkipBytes = [long]$group.TotalBytes
            $skippedFiles += $gSkip
            $skippedBytes += $gSkipBytes
            $reason = 'нужны права администратора'
            if ($skipped.Count -lt $maxSkippedDetail) { $skipped.Add([pscustomobject]@{ Path = ('[правило {0}]' -f $group.Id); Reason = $reason; SizeBytes = $gSkipBytes }) }
            $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = 'SkipRule'; RuleId = $group.Id; Path = ('[правило {0}]' -f $group.Id); SizeBytes = $gSkipBytes; Status = 'Skipped'; Message = $reason })
            $ruleResults.Add([pscustomobject]@{ Id = $group.Id; Title = $group.Title; Category = $group.Category; Action = $group.Action; DeletedFiles = [long]0; DeletedBytes = [long]0; QuarantineFiles = [long]0; QuarantineBytes = [long]0; SkippedFiles = $gSkip; SkippedBytes = $gSkipBytes; PrunedDirs = 0; Note = $reason })
            continue
        }

        $isQuarantine = ($group.Action -eq 'Quarantine')
        if ($isQuarantine -and -not $quarantineDir) {
            if (-not [System.IO.Directory]::Exists($BackupRoot)) { [void][System.IO.Directory]::CreateDirectory($BackupRoot) }
            $quarantineDir = Get-SafeDirectoryName -BaseDir $BackupRoot -Prefix ('quarantine-' + $stamp)
            [void][System.IO.Directory]::CreateDirectory($quarantineDir)
        }

        foreach ($item in $group.Items) {
            $path = [string]$item.Path
            $size = [long]$item.SizeBytes
            if ($isQuarantine) {
                $rel = Get-QuarantineRelativePath -FullPath $path
                $dest = Join-Path $quarantineDir $rel
                $dest = Get-UniqueDestinationPath -Path $dest
                $errMsg = [DiskScanNative]::MoveFileSafe($path, $dest)
                if ($null -eq $errMsg) {
                    $gQuar++; $gQuarBytes += $size
                    $quarantineItems.Add([pscustomobject]@{ OriginalPath = $path; QuarantinePath = $dest; SizeBytes = $size; RuleId = $group.Id })
                    $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = 'Quarantine'; RuleId = $group.Id; Path = $path; SizeBytes = $size; Status = 'Ok'; Message = ('-> ' + $dest) })
                } else {
                    $gSkip++; $gSkipBytes += $size
                    if ($skipped.Count -lt $maxSkippedDetail) { $skipped.Add([pscustomobject]@{ Path = $path; Reason = $errMsg; SizeBytes = $size }) }
                    $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = 'Skip'; RuleId = $group.Id; Path = $path; SizeBytes = $size; Status = 'Skipped'; Message = $errMsg })
                }
            } else {
                $errMsg = [DiskScanNative]::DeleteFileForce($path)
                if ($null -eq $errMsg) {
                    $gDeleted++; $gDeletedBytes += $size
                    $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = 'Delete'; RuleId = $group.Id; Path = $path; SizeBytes = $size; Status = 'Ok'; Message = '' })
                } else {
                    $gSkip++; $gSkipBytes += $size
                    if ($skipped.Count -lt $maxSkippedDetail) { $skipped.Add([pscustomobject]@{ Path = $path; Reason = $errMsg; SizeBytes = $size }) }
                    $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = 'Skip'; RuleId = $group.Id; Path = $path; SizeBytes = $size; Status = 'Skipped'; Message = $errMsg })
                }
            }
        }

        if (-not $isQuarantine -and $gDeleted -gt 0) {
            foreach ($target in @($group.Rule.Targets)) {
                if ($target.PruneEmptyDirs -and -not $target.SingleFile) {
                    try { $gPruned += [DiskScanNative]::PruneEmptyDirectories($target.Path) } catch { }
                }
            }
            $prunedTotal += $gPruned
        }

        $deletedFiles += $gDeleted; $deletedBytes += $gDeletedBytes
        $quarantineFiles += $gQuar; $quarantineBytes += $gQuarBytes
        $skippedFiles += $gSkip; $skippedBytes += $gSkipBytes
        $ruleResults.Add([pscustomobject]@{ Id = $group.Id; Title = $group.Title; Category = $group.Category; Action = $group.Action; DeletedFiles = $gDeleted; DeletedBytes = $gDeletedBytes; QuarantineFiles = $gQuar; QuarantineBytes = $gQuarBytes; SkippedFiles = $gSkip; SkippedBytes = $gSkipBytes; PrunedDirs = $gPruned; Note = '' })
    }

    $manifestPath = ''
    if ($quarantineItems.Count -gt 0) {
        $manifestPath = Join-Path $quarantineDir 'manifest.json'
        $manifest = [pscustomobject]@{
            Version      = 1
            CreatedAt    = $started.ToString('yyyy-MM-dd HH:mm:ss')
            Computer     = $env:COMPUTERNAME
            User         = $env:USERNAME
            Count        = $quarantineItems.Count
            TotalBytes   = [long]$quarantineBytes
            Items        = $quarantineItems.ToArray()
            LastRestoreAt = $null
        }
        Write-JsonFile -Path $manifestPath -Object $manifest -Depth 8
    } elseif ($quarantineDir -and [System.IO.Directory]::Exists($quarantineDir)) {
        try {
            if (@([System.IO.Directory]::GetFileSystemEntries($quarantineDir)).Count -eq 0) { [System.IO.Directory]::Delete($quarantineDir, $false) }
        } catch { }
        $quarantineDir = ''
    }

    $logCsv = ''
    if ($logRows.Count -gt 0) {
        if (-not [System.IO.Directory]::Exists($LogDir)) { [void][System.IO.Directory]::CreateDirectory($LogDir) }
        $logCsv = Join-Path $LogDir ('cleanup-{0}.csv' -f $stamp)
        $logRows | Export-Csv -Path $logCsv -NoTypeInformation -Encoding UTF8
    }
    $ended = Get-Date

    return [pscustomobject]@{
        Stamp           = $stamp
        StartedAt       = $started
        FinishedAt      = $ended
        IsAdmin         = $isAdmin
        DeletedFiles    = $deletedFiles
        DeletedBytes    = $deletedBytes
        QuarantineFiles = $quarantineFiles
        QuarantineBytes = $quarantineBytes
        SkippedFiles    = $skippedFiles
        SkippedBytes    = $skippedBytes
        Skipped         = $skipped.ToArray()
        PrunedDirs      = $prunedTotal
        QuarantineDir   = $quarantineDir
        ManifestPath    = $manifestPath
        RuleResults     = $ruleResults.ToArray()
        LogCsv          = $logCsv
    }
}
