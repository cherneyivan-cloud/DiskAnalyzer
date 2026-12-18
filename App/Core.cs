// DiskAnalyzer GUI — ядро: модели данных, сканер, кандидаты на очистку, удаление.
// Компилируется компилятором C# 5 (csc.exe из .NET Framework 4.x), поэтому
// используется синтаксис C# 5 (без string interpolation, ?. и т.п.).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualBasic.FileIO;

namespace DiskAnalyzerGui
{
    public static class Fmt
    {
        private static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };

        public static string Bytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
            if (i == 0) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + " " + Units[i];
            string fmt = v >= 100 ? "0" : (v >= 10 ? "0.0" : "0.00");
            return v.ToString(fmt, CultureInfo.InvariantCulture) + " " + Units[i];
        }

        public static string Num(long value)
        {
            bool neg = value < 0;
            string s = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\B(?=(\d{3})+(?!\d))", " ");
            return neg ? "-" + s : s;
        }

        public static string Ext(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return "(без расширения)";
            return ext;
        }

        public static string Date(DateTime dt)
        {
            if (dt.Year < 1900) return "—";
            return dt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        public static string CleanMessage(Exception ex)
        {
            if (ex == null) return "";
            string m = ex.Message ?? ex.GetType().Name;
            m = m.Replace("\r", " ").Replace("\n", " ");
            while (m.IndexOf("  ", StringComparison.Ordinal) >= 0) m = m.Replace("  ", " ");
            return m.Trim();
        }
    }

    public class DirNode
    {
        public string Name;
        public string FullPath;
        public DirNode Parent;
        public List<DirNode> Children = new List<DirNode>();
        public long Size;
        public long FileCount;
        public long DirCount;
        public DateTime LastWrite = DateTime.MinValue;
        public int Depth;
        public bool Checked;

        public DirNode(string name, string fullPath, DirNode parent, int depth)
        {
            Name = name;
            FullPath = fullPath;
            Parent = parent;
            Depth = depth;
        }
    }

    public class FileEntry
    {
        public string Path;
        public string DirectoryPath;
        public string Name;
        public long Size;
        public DateTime LastWrite;
    }

    public class ExtStat
    {
        public string Extension;
        public long Size;
        public long Count;
    }

    public class VolumeInfo
    {
        public string Name;
        public string Root;
        public string Format;
        public long TotalBytes;
        public long UsedBytes;
        public long FreeBytes;
        public double FreePercent;
    }

    public class ScanProgressInfo
    {
        public long Files;
        public long Dirs;
        public long Bytes;
        public string CurrentPath;
    }

    public class CancelFlag
    {
        private volatile bool value;
        public bool Value { get { return value; } set { this.value = value; } }
    }

    public class ScanResult
    {
        public static readonly string[] AgeLabels = { "до 30 дней", "30-180 дней", "180 дней - 1 год", "1-3 года", "старше 3 лет" };

        public string RootPath;
        public DirNode Root;
        public long TotalSize;
        public long TotalFiles;
        public long TotalDirs;
        public int ReparseSkipped;
        public int Errors;
        public List<string> ErrorSamples = new List<string>();
        public double DurationSeconds;
        public DateTime FinishedAt;
        public bool Cancelled;
        public List<FileEntry> TopFiles = new List<FileEntry>();
        public List<ExtStat> Extensions = new List<ExtStat>();
        public long[] AgeSize = new long[5];
        public long[] AgeCount = new long[5];
        public List<DirNode> AllDirs = new List<DirNode>();
        public List<VolumeInfo> Volumes = new List<VolumeInfo>();
    }

    public static class ScanEngine
    {
        private class Frame
        {
            public DirNode Node;
            public bool Enumerated;
            public int NextChild;
            public Frame(DirNode node) { Node = node; }
        }

        private class TopFileHeap
        {
            private readonly List<FileEntry> items = new List<FileEntry>();
            private readonly int capacity;

            public TopFileHeap(int capacity) { this.capacity = capacity; }

            public void Consider(FileInfo fi)
            {
                if (capacity <= 0) return;
                long len = fi.Length;
                if (items.Count >= capacity && len <= items[0].Size) return;
                FileEntry entry = new FileEntry();
                entry.Path = fi.FullName;
                entry.DirectoryPath = fi.DirectoryName;
                entry.Name = fi.Name;
                entry.Size = len;
                entry.LastWrite = fi.LastWriteTime;
                if (items.Count < capacity)
                {
                    items.Add(entry);
                    SiftUp(items.Count - 1);
                }
                else
                {
                    items[0] = entry;
                    SiftDown(0);
                }
            }

            private void SiftUp(int index)
            {
                while (index > 0)
                {
                    int parent = (index - 1) / 2;
                    if (items[parent].Size <= items[index].Size) break;
                    FileEntry tmp = items[parent]; items[parent] = items[index]; items[index] = tmp;
                    index = parent;
                }
            }

            private void SiftDown(int index)
            {
                int last = items.Count - 1;
                while (true)
                {
                    int left = index * 2 + 1;
                    int right = left + 1;
                    int smallest = index;
                    if (left <= last && items[left].Size < items[smallest].Size) smallest = left;
                    if (right <= last && items[right].Size < items[smallest].Size) smallest = right;
                    if (smallest == index) break;
                    FileEntry tmp = items[index]; items[index] = items[smallest]; items[smallest] = tmp;
                    index = smallest;
                }
            }

            public List<FileEntry> GetSorted()
            {
                List<FileEntry> copy = new List<FileEntry>(items);
                copy.Sort(delegate(FileEntry a, FileEntry b)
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
            if (path == null) return "";
            string p = path.Trim().Trim('"');
            if (p.Length == 0) return p;
            if (p.Length == 2 && p[1] == ':') p = p + "\\";
            p = Path.GetFullPath(p);
            if (p.Length > 3) p = p.TrimEnd('\\');
            return p;
        }

        public static List<VolumeInfo> GetVolumes()
        {
            List<VolumeInfo> list = new List<VolumeInfo>();
            DriveInfo[] drives = DriveInfo.GetDrives();
            for (int i = 0; i < drives.Length; i++)
            {
                try
                {
                    DriveInfo d = drives[i];
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    VolumeInfo v = new VolumeInfo();
                    v.Name = d.Name.TrimEnd('\\');
                    v.Root = d.RootDirectory.FullName;
                    v.Format = d.DriveFormat;
                    v.TotalBytes = d.TotalSize;
                    v.FreeBytes = d.AvailableFreeSpace;
                    v.UsedBytes = v.TotalBytes - v.FreeBytes;
                    v.FreePercent = v.TotalBytes > 0 ? Math.Round(100.0 * v.FreeBytes / v.TotalBytes, 1) : 0.0;
                    list.Add(v);
                }
                catch { }
            }
            list.Sort(delegate(VolumeInfo a, VolumeInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        public static ScanResult Scan(string root, int topFilesCap, Action<ScanProgressInfo> progress, CancelFlag cancel)
        {
            ScanResult result = new ScanResult();
            string normalized = NormalizePath(root);
            result.RootPath = normalized;
            if (normalized.Length == 0 || !Directory.Exists(normalized))
            {
                result.Errors = 1;
                result.ErrorSamples.Add("Каталог не найден: " + normalized);
                result.FinishedAt = DateTime.Now;
                return result;
            }

            DateTime scanStart = DateTime.Now;
            DateTime t30 = scanStart.AddDays(-30);
            DateTime t180 = scanStart.AddDays(-180);
            DateTime t365 = scanStart.AddDays(-365);
            DateTime t1095 = scanStart.AddDays(-1095);
            Stopwatch sw = Stopwatch.StartNew();
            Stopwatch progressWatch = Stopwatch.StartNew();

            Dictionary<string, long> extSize = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, long> extCount = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            TopFileHeap topHeap = new TopFileHeap(topFilesCap);

            DirNode rootNode = new DirNode(normalized, normalized, null, 0);
            result.Root = rootNode;
            result.AllDirs = new List<DirNode>();

            long filesSoFar = 0;
            long bytesSoFar = 0;
            long dirsDone = 0;

            Stack<Frame> stack = new Stack<Frame>();
            stack.Push(new Frame(rootNode));

            while (stack.Count > 0)
            {
                if (cancel != null && cancel.Value) { result.Cancelled = true; break; }
                Frame frame = stack.Peek();
                DirNode node = frame.Node;

                if (!frame.Enumerated)
                {
                    frame.Enumerated = true;
                    FileSystemInfo[] entries = null;
                    try
                    {
                        entries = new DirectoryInfo(node.FullPath).GetFileSystemInfos();
                    }
                    catch (Exception ex)
                    {
                        result.Errors++;
                        if (result.ErrorSamples.Count < 30) result.ErrorSamples.Add(node.FullPath + " — " + Fmt.CleanMessage(ex));
                    }
                    if (entries != null)
                    {
                        for (int i = 0; i < entries.Length; i++)
                        {
                            FileSystemInfo e = entries[i];
                            string entryPath = null;
                            try
                            {
                                entryPath = e.FullName;
                                FileAttributes attr = e.Attributes;
                                if ((attr & FileAttributes.ReparsePoint) != 0) { result.ReparseSkipped++; continue; }
                                DirectoryInfo di = e as DirectoryInfo;
                                if (di != null)
                                {
                                    DirNode child = new DirNode(di.Name, di.FullName, node, node.Depth + 1);
                                    try { child.LastWrite = di.LastWriteTime; } catch { }
                                    node.Children.Add(child);
                                    result.AllDirs.Add(child);
                                    continue;
                                }
                                FileInfo fi = (FileInfo)e;
                                long len = fi.Length;
                                DateTime lw = fi.LastWriteTime;
                                filesSoFar++;
                                bytesSoFar += len;
                                node.Size += len;
                                node.FileCount++;
                                if (lw > node.LastWrite) node.LastWrite = lw;

                                string ext = fi.Extension;
                                if (ext == null) ext = string.Empty;
                                ext = ext.ToLowerInvariant();
                                long oldSize;
                                if (extSize.TryGetValue(ext, out oldSize)) extSize[ext] = oldSize + len; else extSize[ext] = len;
                                long oldCount;
                                if (extCount.TryGetValue(ext, out oldCount)) extCount[ext] = oldCount + 1; else extCount[ext] = 1;

                                int bucket;
                                if (lw >= t30) bucket = 0;
                                else if (lw >= t180) bucket = 1;
                                else if (lw >= t365) bucket = 2;
                                else if (lw >= t1095) bucket = 3;
                                else bucket = 4;
                                result.AgeSize[bucket] += len;
                                result.AgeCount[bucket]++;

                                topHeap.Consider(fi);
                            }
                            catch (Exception ex)
                            {
                                result.Errors++;
                                if (result.ErrorSamples.Count < 30) result.ErrorSamples.Add((entryPath ?? node.FullPath) + " — " + Fmt.CleanMessage(ex));
                            }
                        }
                    }
                }

                if (frame.NextChild < node.Children.Count)
                {
                    DirNode child = node.Children[frame.NextChild];
                    frame.NextChild++;
                    stack.Push(new Frame(child));
                }
                else
                {
                    stack.Pop();
                    dirsDone++;
                    if (stack.Count > 0)
                    {
                        DirNode parent = stack.Peek().Node;
                        parent.Size += node.Size;
                        parent.FileCount += node.FileCount;
                        parent.DirCount += node.DirCount + 1;
                        if (node.LastWrite > parent.LastWrite) parent.LastWrite = node.LastWrite;
                    }
                    if (progress != null && progressWatch.ElapsedMilliseconds >= 150)
                    {
                        progressWatch.Restart();
                        ScanProgressInfo p = new ScanProgressInfo();
                        p.Files = filesSoFar;
                        p.Dirs = dirsDone;
                        p.Bytes = bytesSoFar;
                        p.CurrentPath = stack.Count > 0 ? stack.Peek().Node.FullPath : node.FullPath;
                        try { progress(p); } catch { }
                    }
                }
            }

            sw.Stop();
            result.DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2);
            result.FinishedAt = DateTime.Now;
            if (result.Cancelled) return result;

            result.TotalSize = rootNode.Size;
            result.TotalFiles = rootNode.FileCount;
            result.TotalDirs = rootNode.DirCount;
            result.TopFiles = topHeap.GetSorted();

            List<KeyValuePair<string, long>> extList = new List<KeyValuePair<string, long>>(extSize);
            extList.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
            {
                int c = b.Value.CompareTo(a.Value);
                if (c != 0) return c;
                return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < extList.Count; i++)
            {
                ExtStat es = new ExtStat();
                es.Extension = extList[i].Key;
                es.Size = extList[i].Value;
                long cnt;
                extCount.TryGetValue(extList[i].Key, out cnt);
                es.Count = cnt;
                result.Extensions.Add(es);
            }
            result.Volumes = GetVolumes();
            return result;
        }

        // Пересчёт размеров папки на диске (после частичного удаления/очистки).
        // Возвращает false, если папки больше нет.
        public static bool MeasureFolder(string path, out long size, out long files, out long dirs, out DateTime lastWrite)
        {
            size = 0; files = 0; dirs = 0; lastWrite = DateTime.MinValue;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return false;
            Stack<string> stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                FileSystemInfo[] entries = null;
                try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
                catch { continue; }
                for (int i = 0; i < entries.Length; i++)
                {
                    try
                    {
                        FileSystemInfo e = entries[i];
                        FileAttributes attr = e.Attributes;
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        DirectoryInfo di = e as DirectoryInfo;
                        if (di != null) { dirs++; stack.Push(di.FullName); continue; }
                        FileInfo fi = (FileInfo)e;
                        long len = fi.Length;
                        size += len;
                        files++;
                        DateTime lw = fi.LastWriteTime;
                        if (lw > lastWrite) lastWrite = lw;
                    }
                    catch { }
                }
            }
            return true;
        }

        // Перестраивает плоский список всех каталогов (кроме корневого) по дереву.
        public static List<DirNode> RebuildAllDirs(DirNode root)
        {
            List<DirNode> list = new List<DirNode>();
            if (root == null) return list;
            Stack<DirNode> stack = new Stack<DirNode>();
            for (int i = root.Children.Count - 1; i >= 0; i--) stack.Push(root.Children[i]);
            while (stack.Count > 0)
            {
                DirNode n = stack.Pop();
                list.Add(n);
                for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
            }
            return list;
        }

        public static bool IsAttached(DirNode node, DirNode root)
        {
            DirNode cur = node;
            while (cur != null)
            {
                if (object.ReferenceEquals(cur, root)) return true;
                cur = cur.Parent;
            }
            return false;
        }

        public static DirNode FindByPath(string fullPath, DirNode root, List<DirNode> allDirs)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            string p = fullPath.TrimEnd('\\');
            for (int i = 0; i < allDirs.Count; i++)
            {
                if (string.Equals(allDirs[i].FullPath.TrimEnd('\\'), p, StringComparison.OrdinalIgnoreCase)) return allDirs[i];
            }
            if (root != null && string.Equals(root.FullPath.TrimEnd('\\'), p, StringComparison.OrdinalIgnoreCase)) return root;
            return null;
        }
    }

    public class CleanupCandidate
    {
        public string RuleId;
        public string Title;
        public string Category;      // "Safe" / "Caution"
        public string Path;
        public string Note;
        public bool NeedsAdmin;
        public long Size;
        public long Files;
        public DateTime LastWrite = DateTime.MinValue;
        public bool Checked;
        public bool Exists = true;
    }

    public static class CleanupEngine
    {
        private static void AddDir(List<CleanupCandidate> list, HashSet<string> seen, string ruleId, string title, string category, string path, string note, bool needsAdmin)
        {
            if (string.IsNullOrEmpty(path)) return;
            string full;
            try { full = ScanEngine.NormalizePath(path); }
            catch { return; }
            if (!Directory.Exists(full)) return;
            string key = full.TrimEnd('\\');
            if (!seen.Add(key)) return;
            CleanupCandidate c = new CleanupCandidate();
            c.RuleId = ruleId;
            c.Title = title;
            c.Category = category;
            c.Path = full;
            c.Note = note;
            c.NeedsAdmin = needsAdmin;
            list.Add(c);
        }

        private static void AddPatternChildren(List<CleanupCandidate> list, HashSet<string> seen, string ruleId, string title, string category, string baseDir, string[] cacheNames, string note)
        {
            if (!Directory.Exists(baseDir)) return;
            string[] profiles;
            try { profiles = Directory.GetDirectories(baseDir); } catch { profiles = new string[0]; }
            for (int p = 0; p < profiles.Length; p++)
            {
                for (int n = 0; n < cacheNames.Length; n++)
                {
                    string dir = Path.Combine(profiles[p], cacheNames[n]);
                    AddDir(list, seen, ruleId, title, category, dir, note, false);
                }
                AddDir(list, seen, ruleId, title, category, Path.Combine(Path.Combine(profiles[p], "Service Worker"), "CacheStorage"), note, false);
                AddDir(list, seen, ruleId, title, category, Path.Combine(Path.Combine(profiles[p], "Service Worker"), "ScriptCache"), note, false);
            }
            for (int n = 0; n < cacheNames.Length; n++) AddDir(list, seen, ruleId, title, category, Path.Combine(baseDir, cacheNames[n]), note, false);
        }

        // Список кандидатов на очистку (папки кэшей и временных файлов). Размеры = 0,
        // их заполняет Measure().
        public static List<CleanupCandidate> BuildCandidates()
        {
            List<CleanupCandidate> list = new List<CleanupCandidate>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string winDir = Environment.GetEnvironmentVariable("SystemRoot");
            if (string.IsNullOrEmpty(winDir)) winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            string tempPath = null;
            try { tempPath = Path.GetTempPath(); } catch { }
            AddDir(list, seen, "user-temp", "Временные файлы пользователя (%TEMP%)", "Safe", tempPath,
                "Содержимое папки временных файлов. Занятые файлы пропускаются; сама папка сохраняется.", false);
            AddDir(list, seen, "windows-temp", "Временные файлы Windows (%SystemRoot%\\Temp)", "Safe", Path.Combine(winDir, "Temp"),
                "Содержимое временной папки Windows. Сама папка сохраняется; часть файлов может требовать прав администратора.", false);

            string[] werDirs = new string[] {
                Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(progData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(progData, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(winDir, "Minidump"),
                Path.Combine(winDir, "LiveKernelReports"),
                Path.Combine(local, "CrashDumps")
            };
            for (int i = 0; i < werDirs.Length; i++)
                AddDir(list, seen, "crash-dumps", "Дампы и отчёты об ошибках (WER, CrashDumps)", "Safe", werDirs[i],
                    "Дампы падений и очереди отчётов об ошибках; часть системных папок требует прав администратора.", false);

            string[] cacheNames = new string[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "GraphiteDawnCache", "Media Cache" };
            string browserNote = "Кэш браузера. Пароли, история и закладки не затрагиваются; перед очисткой закройте браузер. Папка сохраняется.";
            AddPatternChildren(list, seen, "browser-cache", "Кэш Google Chrome", "Safe", Path.Combine(local, @"Google\Chrome\User Data"), cacheNames, browserNote);
            AddPatternChildren(list, seen, "browser-cache", "Кэш Microsoft Edge", "Safe", Path.Combine(local, @"Microsoft\Edge\User Data"), cacheNames, browserNote);
            AddPatternChildren(list, seen, "browser-cache", "Кэш Brave", "Safe", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), cacheNames, browserNote);
            AddPatternChildren(list, seen, "browser-cache", "Кэш Яндекс Браузера", "Safe", Path.Combine(local, @"Yandex\YandexBrowser\User Data"), cacheNames, browserNote);
            AddPatternChildren(list, seen, "browser-cache", "Кэш Vivaldi", "Safe", Path.Combine(local, @"Vivaldi\User Data"), cacheNames, browserNote);
            AddPatternChildren(list, seen, "browser-cache", "Кэш Chromium", "Safe", Path.Combine(local, @"Chromium\User Data"), cacheNames, browserNote);

            string[] operaCaches = new string[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "Media Cache", "System Cache" };
            string[] operas = new string[] { "Opera Stable", "Opera GX Stable" };
            for (int o = 0; o < operas.Length; o++)
            {
                string opBase = Path.Combine(local, @"Opera Software\" + operas[o]);
                for (int n = 0; n < operaCaches.Length; n++)
                    AddDir(list, seen, "browser-cache", "Кэш " + operas[o], "Safe", Path.Combine(opBase, operaCaches[n]), browserNote, false);
            }

            string ffProfiles = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ffProfiles))
            {
                string[] ffNames = new string[] { "cache2", "startupCache", "thumbnails", "shader-cache", "jumpListCache" };
                string[] profiles;
                try { profiles = Directory.GetDirectories(ffProfiles); } catch { profiles = new string[0]; }
                for (int p = 0; p < profiles.Length; p++)
                    for (int n = 0; n < ffNames.Length; n++)
                        AddDir(list, seen, "browser-cache", "Кэш Mozilla Firefox", "Safe", Path.Combine(profiles[p], ffNames[n]), browserNote, false);
            }

            AddDir(list, seen, "gpu-caches", "Кэш шейдеров DirectX (D3DSCache)", "Safe", Path.Combine(local, "D3DSCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров NVIDIA", "Safe", Path.Combine(local, @"NVIDIA\DXCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров NVIDIA", "Safe", Path.Combine(local, @"NVIDIA\GLCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров NVIDIA", "Safe", Path.Combine(local, @"NVIDIA\ComputeCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров AMD", "Safe", Path.Combine(local, @"AMD\DxCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров AMD", "Safe", Path.Combine(local, @"AMD\GLCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров AMD", "Safe", Path.Combine(local, @"AMD\DxcCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);
            AddDir(list, seen, "gpu-caches", "Кэш шейдеров Intel", "Safe", Path.Combine(local, @"Intel\ShaderCache"), "Кэш шейдеров; пересоздаётся автоматически.", false);

            AddDir(list, seen, "dev-caches", "Кэш npm", "Safe", Path.Combine(local, "npm-cache"), "Кэш пакетного менеджера npm; пакеты скачаются заново при следующей установке.", false);
            AddDir(list, seen, "dev-caches", "Кэш pip", "Safe", Path.Combine(local, @"pip\Cache"), "Кэш пакетного менеджера pip; пакеты скачаются заново при следующей установке.", false);
            AddDir(list, seen, "dev-caches", "Кэш Yarn", "Safe", Path.Combine(local, @"Yarn\Cache"), "Кэш пакетного менеджера Yarn; пакеты скачаются заново при следующей установке.", false);

            AddDir(list, seen, "inetcache", "Кэш WinINet / Internet Explorer (INetCache)", "Safe", Path.Combine(local, @"Microsoft\Windows\INetCache"), "Кэш WinINet. Занятые файлы пропускаются; папка сохраняется.", false);

            AddDir(list, seen, "windows-update-cache", "Кэш загруженных обновлений Windows", "Caution", Path.Combine(winDir, @"SoftwareDistribution\Download"),
                "Кэш скачанных обновлений Windows. Нужны права администратора; занятые службой файлы пропускаются.", true);

            return list;
        }

        public static void Measure(CleanupCandidate c)
        {
            long size, files, dirs;
            DateTime lw;
            bool exists = ScanEngine.MeasureFolder(c.Path, out size, out files, out dirs, out lw);
            c.Exists = exists;
            c.Size = exists ? size : 0;
            c.Files = exists ? files : 0;
            c.LastWrite = exists ? lw : DateTime.MinValue;
        }
    }

    public class DeleteItem
    {
        public string Path;
        public long Size;
        public DeleteItem(string path, long size) { Path = path; Size = size; }
    }

    public class DeleteError
    {
        public string Path;
        public string Message;
        public DeleteError(string path, string message) { Path = path; Message = message; }
    }

    public class DeleteOutcome
    {
        public long FilesDeleted;
        public long DirsDeleted;
        public long BytesDeleted;
        public int Errors;
        public List<DeleteError> ErrorList = new List<DeleteError>();
        public bool Cancelled;
        public int ItemsProcessed;

        public void AddError(string path, string message)
        {
            Errors++;
            if (ErrorList.Count < 500) ErrorList.Add(new DeleteError(path, message));
        }
    }

    public enum DeleteMode
    {
        Cancel,
        RecycleBin,
        Permanent
    }

    public static class DeleteEngine
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool RemoveDirectory(string lpPathName);

        // Удаляет только саму ссылку/точку монтирования (junction/symlink каталога),
        // не заходя в целевую папку.
        private static bool RemoveDirectoryLink(string path, out string error)
        {
            error = null;
            try
            {
                if (RemoveDirectory(path)) return true;
                int code = Marshal.GetLastWin32Error();
                error = new System.ComponentModel.Win32Exception(code).Message + " (код " + code + ")";
                return false;
            }
            catch (Exception ex) { error = Fmt.CleanMessage(ex); return false; }
        }

        private static void DeleteEntryPermanent(FileSystemInfo entry, DeleteOutcome outcome, Func<bool> cancel, Action<string> onStatus)
        {
            string path = null;
            try
            {
                path = entry.FullName;
                FileAttributes attr = entry.Attributes;
                DirectoryInfo di = entry as DirectoryInfo;
                if (di != null)
                {
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        string linkErr;
                        if (RemoveDirectoryLink(path, out linkErr)) outcome.DirsDeleted++;
                        else outcome.AddError(path, linkErr);
                    }
                    else
                    {
                        DeleteTree(path, true, outcome, cancel, onStatus);
                    }
                    return;
                }
                long len = 0;
                try { len = ((FileInfo)entry).Length; } catch { }
                if (onStatus != null) onStatus(path);
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                File.Delete(path);
                outcome.FilesDeleted++;
                outcome.BytesDeleted += len;
            }
            catch (Exception ex)
            {
                outcome.AddError(path ?? "(неизвестный путь)", Fmt.CleanMessage(ex));
            }
        }

        // Возвращает true, если папка удалена (или её уже нет).
        private static bool DeleteTree(string dir, bool deleteSelf, DeleteOutcome outcome, Func<bool> cancel, Action<string> onStatus)
        {
            if (cancel != null && cancel()) { outcome.Cancelled = true; return !Directory.Exists(dir); }
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(dir).GetFileSystemInfos();
            }
            catch (Exception ex)
            {
                outcome.AddError(dir, Fmt.CleanMessage(ex));
                return false;
            }
            for (int i = 0; i < entries.Length; i++)
            {
                if (cancel != null && cancel()) { outcome.Cancelled = true; return !Directory.Exists(dir); }
                DeleteEntryPermanent(entries[i], outcome, cancel, onStatus);
            }
            if (!deleteSelf) return false;
            try
            {
                if (Directory.GetFileSystemEntries(dir).Length == 0)
                {
                    Directory.Delete(dir, false);
                    outcome.DirsDeleted++;
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                outcome.AddError(dir, Fmt.CleanMessage(ex));
                return false;
            }
        }

        public static DeleteOutcome DeleteDirectoriesPermanent(IList<string> paths, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < paths.Count; i++)
            {
                if (cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, paths.Count);
                string path = paths[i];
                if (!Directory.Exists(path)) { outcome.ItemsProcessed++; continue; }
                DeleteTree(path, true, outcome, cancel, onStatus);
                outcome.ItemsProcessed++;
            }
            return outcome;
        }

        public static DeleteOutcome RecycleDirectories(IList<string> paths, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < paths.Count; i++)
            {
                if (cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, paths.Count);
                string path = paths[i];
                if (!Directory.Exists(path)) { outcome.ItemsProcessed++; continue; }
                if (onStatus != null) onStatus(path);
                try
                {
                    FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                }
                catch (Exception ex)
                {
                    outcome.AddError(path, Fmt.CleanMessage(ex));
                }
                if (Directory.Exists(path))
                {
                    outcome.AddError(path, "не удалось полностью переместить папку в корзину (файлы заняты или нет прав)");
                }
                else
                {
                    outcome.DirsDeleted++;
                }
                outcome.ItemsProcessed++;
            }
            return outcome;
        }

        // Очистка содержимого папок: сами папки (roots) остаются на месте.
        public static DeleteOutcome ClearContentsPermanent(IList<string> roots, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < roots.Count; i++)
            {
                if (cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, roots.Count);
                string root = roots[i];
                FileSystemInfo[] entries;
                try
                {
                    if (!Directory.Exists(root)) { outcome.ItemsProcessed++; continue; }
                    entries = new DirectoryInfo(root).GetFileSystemInfos();
                }
                catch (Exception ex)
                {
                    outcome.AddError(root, Fmt.CleanMessage(ex));
                    outcome.ItemsProcessed++;
                    continue;
                }
                for (int e = 0; e < entries.Length; e++)
                {
                    if (cancel()) { outcome.Cancelled = true; break; }
                    DeleteEntryPermanent(entries[e], outcome, cancel, onStatus);
                }
                outcome.ItemsProcessed++;
            }
            return outcome;
        }

        public static DeleteOutcome ClearContentsRecycle(IList<string> roots, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < roots.Count; i++)
            {
                if (cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, roots.Count);
                string root = roots[i];
                string[] entries;
                try
                {
                    if (!Directory.Exists(root)) { outcome.ItemsProcessed++; continue; }
                    entries = Directory.GetFileSystemEntries(root);
                }
                catch (Exception ex)
                {
                    outcome.AddError(root, Fmt.CleanMessage(ex));
                    outcome.ItemsProcessed++;
                    continue;
                }
                for (int e = 0; e < entries.Length; e++)
                {
                    if (cancel()) { outcome.Cancelled = true; break; }
                    string p = entries[e];
                    if (onStatus != null) onStatus(p);
                    try
                    {
                        if (Directory.Exists(p))
                            FileSystem.DeleteDirectory(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                        else if (File.Exists(p))
                            FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                    }
                    catch (Exception ex)
                    {
                        outcome.AddError(p, Fmt.CleanMessage(ex));
                    }
                    if (Directory.Exists(p) || File.Exists(p))
                    {
                        outcome.AddError(p, "не удалось переместить в корзину (объект занят или нет прав)");
                    }
                }
                outcome.ItemsProcessed++;
            }
            return outcome;
        }

        // Удаление отдельных файлов (безвозвратно).
        public static DeleteOutcome DeleteFilesPermanent(IList<string> paths, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < paths.Count; i++)
            {
                if (cancel != null && cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, paths.Count);
                string path = paths[i];
                if (!File.Exists(path)) { outcome.ItemsProcessed++; continue; }
                if (onStatus != null) onStatus(path);
                try
                {
                    FileAttributes attr = File.GetAttributes(path);
                    long len = 0;
                    try { len = new FileInfo(path).Length; } catch { }
                    if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                    File.Delete(path);
                    outcome.FilesDeleted++;
                    outcome.BytesDeleted += len;
                }
                catch (Exception ex)
                {
                    outcome.AddError(path, Fmt.CleanMessage(ex));
                }
                outcome.ItemsProcessed++;
            }
            return outcome;
        }

        // Удаление отдельных файлов в корзину.
        public static DeleteOutcome RecycleFiles(IList<string> paths, Func<bool> cancel, Action<int, int> onItem, Action<string> onStatus)
        {
            DeleteOutcome outcome = new DeleteOutcome();
            for (int i = 0; i < paths.Count; i++)
            {
                if (cancel != null && cancel()) { outcome.Cancelled = true; break; }
                if (onItem != null) onItem(i + 1, paths.Count);
                string path = paths[i];
                if (!File.Exists(path)) { outcome.ItemsProcessed++; continue; }
                if (onStatus != null) onStatus(path);
                try
                {
                    FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                }
                catch (Exception ex)
                {
                    outcome.AddError(path, Fmt.CleanMessage(ex));
                }
                if (File.Exists(path))
                {
                    outcome.AddError(path, "не удалось переместить файл в корзину (файл занят или нет прав)");
                }
                else
                {
                    outcome.FilesDeleted++;
                }
                outcome.ItemsProcessed++;
            }
            return outcome;
        }
    }

    // =========================================================================
    // Поиск дубликатов файлов: размер -> CRC32 -> (опционально) побайтовая сверка
    // =========================================================================

    public class DuplicateFile
    {
        public string Path;
        public string Name;
        public string DirectoryPath;
        public long Size;
        public DateTime LastWrite;
        public uint Crc32;
        public int SuffixNumber = -1; // -1 — без суффикса (n); иначе число из «(n)»
        public bool IsOriginal;
        public bool Checked;
        public int GroupId;
    }

    public class DuplicateGroup
    {
        public int Id;
        public long Size;
        public uint Crc32;
        public long WastedBytes;
        public bool ExactVerified;
        public List<DuplicateFile> Files = new List<DuplicateFile>(); // [0] — оригинал (первый файл)
    }

    public class DuplicateScanProgress
    {
        public string Phase;        // "files" | "hash" | "verify"
        public string CurrentPath;
        public long TotalFiles;
        public long TotalBytes;
        public int CandidateFiles;
        public int ProcessedFiles;
        public long BytesRead;
    }

    public class DuplicateScanOutcome
    {
        public List<DuplicateGroup> Groups = new List<DuplicateGroup>();
        public long TotalFiles;
        public long TotalBytes;
        public int CandidateFiles;
        public int ErrorCount;
        public List<string> ErrorSamples = new List<string>();
        public bool Cancelled;
        public double DurationSeconds;
    }

    public static class DuplicateFinder
    {
        private class FileCandidate
        {
            public string Path;
            public string Name;
            public string DirectoryPath;
            public long Size;
            public DateTime LastWrite;
            public uint Crc;
            public bool Bad;
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        // Суффикс вида «(1)», «(2)» (с пробелом или без) в конце имени перед расширением.
        public static bool TryParseSuffix(string fileName, out int suffixNumber)
        {
            suffixNumber = -1;
            if (string.IsNullOrEmpty(fileName)) return false;
            string ext = Path.GetExtension(fileName);
            string stem = string.IsNullOrEmpty(ext) ? fileName : fileName.Substring(0, fileName.Length - ext.Length);
            int close = stem.Length - 1;
            if (close < 3 || stem[close] != ')') return false;
            int open = stem.LastIndexOf('(', close - 1);
            if (open < 1) return false;
            for (int i = open + 1; i < close; i++)
            {
                if (stem[i] < '0' || stem[i] > '9') return false;
            }
            string digits = stem.Substring(open + 1, close - open - 1);
            int num;
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out num)) return false;
            string before = stem.Substring(0, open).TrimEnd();
            if (before.Length == 0) return false;
            suffixNumber = num;
            return true;
        }

        // Сортировка файлов внутри группы дубликатов: первым идёт «оригинал».
        // 1) имя без суффикса (n) важнее имени с суффиксом; 2) меньший номер (n);
        // 3) более старая дата изменения; 4) путь по алфавиту.
        public static int CompareForOriginal(DuplicateFile a, DuplicateFile b)
        {
            int sa = a.SuffixNumber < 0 ? 0 : 1;
            int sb = b.SuffixNumber < 0 ? 0 : 1;
            if (sa != sb) return sa.CompareTo(sb);
            if (sa == 1)
            {
                int n = a.SuffixNumber.CompareTo(b.SuffixNumber);
                if (n != 0) return n;
            }
            int t = a.LastWrite.CompareTo(b.LastWrite);
            if (t != 0) return t;
            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        }

        public static string FormatCrc(uint crc)
        {
            return crc.ToString("X8", CultureInfo.InvariantCulture);
        }

        // CRC32 одного файла (потоково, стандартный IEEE 802.3). error = null при успехе.
        public static uint ComputeCrc32File(string path, out string error)
        {
            byte[] buffer = new byte[262144];
            long bytesRead;
            return ComputeCrcCore(path, buffer, null, out bytesRead, out error);
        }

        private static uint ComputeCrcCore(string path, byte[] buffer, CancelFlag cancel, out long bytesRead, out string error)
        {
            bytesRead = 0;
            error = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
                {
                    uint crc = 0xFFFFFFFFu;
                    int n;
                    while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (cancel != null && cancel.Value) return 0;
                        for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
                        bytesRead += n;
                    }
                    return ~crc;
                }
            }
            catch (Exception ex)
            {
                error = Fmt.CleanMessage(ex);
                return 0;
            }
        }

        private static int ReadFull(Stream s, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        // Точное побайтовое сравнение двух файлов (потоково, блоками).
        private static bool FilesEqualCore(string pathA, string pathB, byte[] bufA, byte[] bufB, CancelFlag cancel, out long bytesRead, out bool cancelled, out string error)
        {
            bytesRead = 0;
            cancelled = false;
            error = null;
            try
            {
                using (FileStream fa = new FileStream(pathA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
                using (FileStream fb = new FileStream(pathB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
                {
                    int size = bufA.Length;
                    while (true)
                    {
                        if (cancel != null && cancel.Value) { cancelled = true; return false; }
                        int na = ReadFull(fa, bufA, size);
                        int nb = ReadFull(fb, bufB, size);
                        if (na != nb) return false;
                        if (na == 0) return true;
                        bytesRead += na + nb;
                        for (int i = 0; i < na; i++) if (bufA[i] != bufB[i]) return false;
                    }
                }
            }
            catch (Exception ex)
            {
                error = Fmt.CleanMessage(ex);
                return false;
            }
        }

        private static void AddCluster(List<DuplicateGroup> groups, List<FileCandidate> files, uint crc)
        {
            if (files.Count < 2) return;
            DuplicateGroup g = new DuplicateGroup();
            g.Size = files[0].Size;
            g.Crc32 = crc;
            for (int i = 0; i < files.Count; i++)
            {
                FileCandidate fc = files[i];
                DuplicateFile df = new DuplicateFile();
                df.Path = fc.Path;
                df.Name = fc.Name;
                df.DirectoryPath = fc.DirectoryPath;
                df.Size = fc.Size;
                df.LastWrite = fc.LastWrite;
                df.Crc32 = crc;
                int sn;
                df.SuffixNumber = TryParseSuffix(fc.Name, out sn) ? sn : -1;
                g.Files.Add(df);
            }
            g.Files.Sort(CompareForOriginal);
            g.WastedBytes = 0;
            for (int i = 0; i < g.Files.Count; i++)
            {
                g.Files[i].IsOriginal = (i == 0);
                g.Files[i].Checked = (i != 0);
                if (i > 0) g.WastedBytes += g.Files[i].Size;
            }
            groups.Add(g);
        }

        public static DuplicateScanOutcome FindDuplicates(IList<string> roots, bool exactVerify, Action<DuplicateScanProgress> progress, CancelFlag cancel)
        {
            DuplicateScanOutcome outcome = new DuplicateScanOutcome();
            Stopwatch totalWatch = Stopwatch.StartNew();
            Stopwatch progressWatch = Stopwatch.StartNew();

            // Нормализуем корни и убираем вложенные в другие выбранные корни.
            List<string> norm = new List<string>();
            HashSet<string> seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < roots.Count; i++)
            {
                string r;
                try { r = ScanEngine.NormalizePath(roots[i]); } catch { continue; }
                if (r.Length == 0 || !Directory.Exists(r)) continue;
                if (seenRoots.Add(r.TrimEnd('\\'))) norm.Add(r);
            }
            List<string> finalRoots = new List<string>();
            for (int i = 0; i < norm.Count; i++)
            {
                bool nested = false;
                string bi = norm[i].TrimEnd('\\') + "\\";
                for (int j = 0; j < norm.Count; j++)
                {
                    if (i == j) continue;
                    string aj = norm[j].TrimEnd('\\') + "\\";
                    if (aj.Length < bi.Length && bi.StartsWith(aj, StringComparison.OrdinalIgnoreCase)) { nested = true; break; }
                }
                if (!nested) finalRoots.Add(norm[i]);
            }

            int errorCount = 0;
            List<string> errorSamples = new List<string>();
            List<FileCandidate> all = new List<FileCandidate>();
            HashSet<string> seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Этап 1: обход папок и сбор файлов.
            bool cancelled = false;
            for (int r = 0; r < finalRoots.Count && !cancelled; r++)
            {
                Stack<string> stack = new Stack<string>();
                stack.Push(finalRoots[r]);
                while (stack.Count > 0 && !cancelled)
                {
                    if (cancel != null && cancel.Value) { cancelled = true; break; }
                    string dir = stack.Pop();
                    FileSystemInfo[] entries = null;
                    try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
                    catch (Exception ex)
                    {
                        errorCount++;
                        if (errorSamples.Count < 30) errorSamples.Add(dir + " — " + Fmt.CleanMessage(ex));
                        continue;
                    }
                    for (int i = 0; i < entries.Length; i++)
                    {
                        FileSystemInfo e = entries[i];
                        string entryPath = null;
                        try
                        {
                            entryPath = e.FullName;
                            FileAttributes attr = e.Attributes;
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                            DirectoryInfo di = e as DirectoryInfo;
                            if (di != null) { stack.Push(di.FullName); continue; }
                            FileInfo fi = (FileInfo)e;
                            long len = fi.Length;
                            if (len <= 0) continue; // пустые файлы не считаем дубликатами
                            string name = fi.Name;
                            if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase)) continue;
                            if ((attr & FileAttributes.System) != 0) continue;
                            string full = fi.FullName;
                            if (!seenFiles.Add(full)) continue;
                            FileCandidate fc = new FileCandidate();
                            fc.Path = full;
                            fc.Name = name;
                            fc.Size = len;
                            fc.LastWrite = fi.LastWriteTime;
                            fc.DirectoryPath = fi.DirectoryName;
                            all.Add(fc);
                            outcome.TotalFiles++;
                            outcome.TotalBytes += len;
                            if (progress != null && progressWatch.ElapsedMilliseconds >= 120)
                            {
                                progressWatch.Restart();
                                DuplicateScanProgress p = new DuplicateScanProgress();
                                p.Phase = "files";
                                p.CurrentPath = full;
                                p.TotalFiles = outcome.TotalFiles;
                                p.TotalBytes = outcome.TotalBytes;
                                try { progress(p); } catch { }
                            }
                        }
                        catch (Exception ex)
                        {
                            errorCount++;
                            if (errorSamples.Count < 30) errorSamples.Add((entryPath ?? dir) + " — " + Fmt.CleanMessage(ex));
                        }
                    }
                }
            }

            // Этап 2: группы по размеру (уникальные размеры отбрасываем).
            List<List<FileCandidate>> sizeGroups = new List<List<FileCandidate>>();
            int candidateCount = 0;
            if (!cancelled)
            {
                Dictionary<long, List<FileCandidate>> bySize = new Dictionary<long, List<FileCandidate>>();
                for (int i = 0; i < all.Count; i++)
                {
                    FileCandidate fc = all[i];
                    List<FileCandidate> l;
                    if (!bySize.TryGetValue(fc.Size, out l)) { l = new List<FileCandidate>(); bySize[fc.Size] = l; }
                    l.Add(fc);
                }
                foreach (KeyValuePair<long, List<FileCandidate>> kv in bySize)
                {
                    if (kv.Value.Count >= 2) { sizeGroups.Add(kv.Value); candidateCount += kv.Value.Count; }
                }
                sizeGroups.Sort(delegate(List<FileCandidate> a, List<FileCandidate> b) { return b.Count.CompareTo(a.Count); });
            }
            outcome.CandidateFiles = candidateCount;

            // Этап 3: CRC32 для файлов-кандидатов, группировка по (размер, CRC32).
            List<DuplicateGroup> groups = new List<DuplicateGroup>();
            byte[] crcBuf = new byte[262144];
            byte[] cmpA = new byte[262144];
            byte[] cmpB = new byte[262144];
            int processed = 0;
            long bytesRead = 0;

            if (!cancelled)
            {
                for (int sg = 0; sg < sizeGroups.Count && !cancelled; sg++)
                {
                    List<FileCandidate> sizeGroup = sizeGroups[sg];
                    Dictionary<uint, List<FileCandidate>> byCrc = new Dictionary<uint, List<FileCandidate>>();
                    for (int i = 0; i < sizeGroup.Count; i++)
                    {
                        if (cancel != null && cancel.Value) { cancelled = true; break; }
                        FileCandidate fc = sizeGroup[i];
                        long fileRead = 0;
                        string err = null;
                        uint crc = ComputeCrcCore(fc.Path, crcBuf, cancel, out fileRead, out err);
                        bytesRead += fileRead;
                        processed++;
                        if (cancel != null && cancel.Value) { cancelled = true; break; }
                        if (err != null)
                        {
                            errorCount++;
                            if (errorSamples.Count < 30) errorSamples.Add(fc.Path + " — " + err);
                            continue;
                        }
                        fc.Crc = crc;
                        List<FileCandidate> l;
                        if (!byCrc.TryGetValue(crc, out l)) { l = new List<FileCandidate>(); byCrc[crc] = l; }
                        l.Add(fc);
                        if (progress != null && progressWatch.ElapsedMilliseconds >= 120)
                        {
                            progressWatch.Restart();
                            DuplicateScanProgress p = new DuplicateScanProgress();
                            p.Phase = "hash";
                            p.CurrentPath = fc.Path;
                            p.TotalFiles = outcome.TotalFiles;
                            p.TotalBytes = outcome.TotalBytes;
                            p.CandidateFiles = candidateCount;
                            p.ProcessedFiles = processed;
                            p.BytesRead = bytesRead;
                            try { progress(p); } catch { }
                        }
                    }
                    if (cancelled) break;

                    // Этап 4: внутри совпавших (размер, CRC32) — точная побайтовая проверка.
                    foreach (KeyValuePair<uint, List<FileCandidate>> kv in byCrc)
                    {
                        if (kv.Value.Count < 2) continue;
                        if (cancel != null && cancel.Value) { cancelled = true; break; }
                        if (!exactVerify)
                        {
                            AddCluster(groups, kv.Value, kv.Key);
                            continue;
                        }
                        List<List<FileCandidate>> clusters = new List<List<FileCandidate>>();
                        for (int i = 0; i < kv.Value.Count; i++)
                        {
                            if (cancel != null && cancel.Value) { cancelled = true; break; }
                            FileCandidate fc = kv.Value[i];
                            bool added = false;
                            for (int c = 0; c < clusters.Count; c++)
                            {
                                long cmpRead = 0;
                                bool cmpCancelled = false;
                                string err = null;
                                bool equal = FilesEqualCore(clusters[c][0].Path, fc.Path, cmpA, cmpB, cancel, out cmpRead, out cmpCancelled, out err);
                                bytesRead += cmpRead;
                                if (cmpCancelled || (cancel != null && cancel.Value)) { cancelled = true; break; }
                                if (err != null)
                                {
                                    fc.Bad = true;
                                    errorCount++;
                                    if (errorSamples.Count < 30) errorSamples.Add(fc.Path + " — " + err);
                                    break;
                                }
                                if (equal) { clusters[c].Add(fc); added = true; break; }
                            }
                            if (cancelled) break;
                            if (!added && !fc.Bad)
                            {
                                List<FileCandidate> cl = new List<FileCandidate>();
                                cl.Add(fc);
                                clusters.Add(cl);
                            }
                            if (progress != null && progressWatch.ElapsedMilliseconds >= 120)
                            {
                                progressWatch.Restart();
                                DuplicateScanProgress p = new DuplicateScanProgress();
                                p.Phase = "verify";
                                p.CurrentPath = fc.Path;
                                p.TotalFiles = outcome.TotalFiles;
                                p.TotalBytes = outcome.TotalBytes;
                                p.CandidateFiles = candidateCount;
                                p.ProcessedFiles = processed;
                                p.BytesRead = bytesRead;
                                try { progress(p); } catch { }
                            }
                        }
                        if (cancelled) break;
                        for (int c = 0; c < clusters.Count; c++)
                        {
                            if (clusters[c].Count >= 2) AddCluster(groups, clusters[c], kv.Key);
                        }
                    }
                }
            }

            totalWatch.Stop();
            outcome.DurationSeconds = Math.Round(totalWatch.Elapsed.TotalSeconds, 2);
            outcome.ErrorCount = errorCount;
            outcome.ErrorSamples = errorSamples;
            outcome.Cancelled = cancelled;
            if (cancelled)
            {
                outcome.Groups = new List<DuplicateGroup>();
                return outcome;
            }

            // Сортировка групп: сначала самые «тяжёлые» по потенциальной экономии.
            groups.Sort(delegate(DuplicateGroup a, DuplicateGroup b)
            {
                int c = b.WastedBytes.CompareTo(a.WastedBytes);
                if (c != 0) return c;
                return string.Compare(a.Files[0].Name, b.Files[0].Name, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < groups.Count; i++)
            {
                groups[i].Id = i;
                groups[i].ExactVerified = exactVerify;
                for (int f = 0; f < groups[i].Files.Count; f++) groups[i].Files[f].GroupId = i;
            }
            outcome.Groups = groups;
            return outcome;
        }
    }

    public static class ExplorerHelper
    {
        public static void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (Directory.Exists(path))
            {
                Process.Start("explorer.exe", "\"" + path + "\"");
                return;
            }
            // Папка уже удалена — открываем ближайший существующий родительский каталог.
            string parent = path;
            while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            {
                string next = Path.GetDirectoryName(parent);
                if (string.IsNullOrEmpty(next) || next == parent) { parent = null; break; }
                parent = next;
            }
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) Process.Start("explorer.exe", "\"" + parent + "\"");
        }

        public static void SelectFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            if (File.Exists(filePath))
            {
                Process.Start("explorer.exe", "/select,\"" + filePath + "\"");
                return;
            }
            OpenFolder(Path.GetDirectoryName(filePath));
        }
    }
}
