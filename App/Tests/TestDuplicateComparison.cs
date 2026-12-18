// Тесты сравнения файлов по размеру и CRC32 для DiskAnalyzer (DuplicateFinder).
// Запуск: Tests\run-tests.cmd  (компилирует Core.cs + этот файл во временный exe и запускает).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DiskAnalyzerGui;

class TestDuplicateComparison
{
    private static int passed = 0;
    private static int failed = 0;
    private static string baseDir;

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine("== " + title + " ==");
    }

    private static void Check(bool cond, string name, string details = "")
    {
        string suffix = string.IsNullOrEmpty(details) ? "" : "  [" + details + "]";
        if (cond) { passed++; Console.WriteLine("  PASS  " + name + suffix); }
        else { failed++; Console.WriteLine("  FAIL  " + name + suffix); }
    }

    private static string Hex(uint v)
    {
        return "0x" + v.ToString("X8");
    }

    // Независимая эталонная CRC32: побитовый алгоритм (без таблицы), IEEE 802.3.
    private static uint RefCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
            {
                if ((crc & 1u) != 0) crc = (crc >> 1) ^ 0xEDB88320u;
                else crc >>= 1;
            }
        }
        return ~crc;
    }

    // Детерминированные псевдослучайные данные (xorshift32).
    private static byte[] MakeData(int size, uint seed)
    {
        byte[] data = new byte[size];
        uint x = seed == 0 ? 1u : seed;
        for (int i = 0; i < size; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            data[i] = (byte)(x & 0xFF);
        }
        return data;
    }

    private static string WriteRel(string relPath, byte[] data, double daysOld)
    {
        string full = Path.Combine(baseDir, relPath);
        string dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(full, data);
        File.SetLastWriteTime(full, DateTime.Now.AddDays(-daysOld));
        return full;
    }

    private static DuplicateScanOutcome RunScan(string[] roots, bool exact)
    {
        List<string> r = new List<string>(roots);
        return DuplicateFinder.FindDuplicates(r, exact, null, new CancelFlag());
    }

    private static DuplicateGroup FindGroup(DuplicateScanOutcome o, string originalName)
    {
        for (int i = 0; i < o.Groups.Count; i++)
        {
            DuplicateGroup g = o.Groups[i];
            if (g.Files.Count > 0 && g.Files[0].Name == originalName) return g;
        }
        return null;
    }

    // Подбирает 4 байта-патча так, чтобы CRC32(prefix || patch) == target.
    // Используется линейность CRC32 над GF(2): решение системы 32x32 методом Гаусса.
    private static byte[] FindCrcPatch(byte[] prefix, uint target, out bool ok)
    {
        ok = false;
        int n = prefix.Length;
        byte[] withZeros = new byte[n + 4];
        Array.Copy(prefix, withZeros, n);
        uint zeroCrc = RefCrc32(withZeros);

        uint[] col = new uint[32];
        for (int b = 0; b < 32; b++)
        {
            byte[] tmp = new byte[n + 4];
            Array.Copy(prefix, tmp, n);
            tmp[n + (b / 8)] = (byte)(1 << (b % 8));
            col[b] = RefCrc32(tmp) ^ zeroCrc;
        }

        uint want = target ^ zeroCrc;
        ulong[] rows = new ulong[32];
        for (int r = 0; r < 32; r++)
        {
            ulong row = 0;
            for (int b = 0; b < 32; b++)
            {
                if (((col[b] >> r) & 1u) != 0) row |= 1UL << b;
            }
            if (((want >> r) & 1u) != 0) row |= 1UL << 32;
            rows[r] = row;
        }

        int pivotRow = 0;
        int[] where = new int[32];
        for (int b = 0; b < 32; b++) where[b] = -1;
        for (int b = 0; b < 32 && pivotRow < 32; b++)
        {
            int sel = -1;
            for (int r = pivotRow; r < 32; r++)
            {
                if (((rows[r] >> b) & 1UL) != 0) { sel = r; break; }
            }
            if (sel < 0) continue;
            ulong tmp = rows[sel]; rows[sel] = rows[pivotRow]; rows[pivotRow] = tmp;
            for (int r = 0; r < 32; r++)
            {
                if (r != pivotRow && ((rows[r] >> b) & 1UL) != 0) rows[r] ^= rows[pivotRow];
            }
            where[b] = pivotRow;
            pivotRow++;
        }
        for (int r = pivotRow; r < 32; r++)
        {
            ulong coef = rows[r] & 0xFFFFFFFFUL;
            bool rhs = ((rows[r] >> 32) & 1UL) != 0;
            if (coef == 0 && rhs) return new byte[4];
        }
        uint solution = 0;
        for (int b = 0; b < 32; b++)
        {
            if (where[b] >= 0 && ((rows[where[b]] >> 32) & 1UL) != 0) solution |= 1u << b;
        }
        byte[] patch = new byte[4];
        for (int b = 0; b < 32; b++)
        {
            if (((solution >> b) & 1u) != 0) patch[b / 8] |= (byte)(1 << (b % 8));
        }
        byte[] check = new byte[n + 4];
        Array.Copy(prefix, check, n);
        Array.Copy(patch, 0, check, n, 4);
        ok = (RefCrc32(check) == target);
        return patch;
    }

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        baseDir = Path.Combine(Path.GetTempPath(), "DiskAnalyzerCrcTests-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
        Directory.CreateDirectory(baseDir);
        Console.WriteLine("Песочница: " + baseDir);
        try
        {
            TestKnownVectors();
            TestRandomAgainstReference();
            TestSameSizeSameContent();
            TestSameSizeDifferentContent();
            TestPartialGroup();
            TestCrc32Collision();
            TestDifferentSizeSameCrc();
            TestBufferBoundaries();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("  FAIL  Исключение в тестах: " + ex);
        }
        finally
        {
            try { Directory.Delete(baseDir, true); } catch { }
        }
        Console.WriteLine();
        Console.WriteLine("ИТОГ: PASS=" + passed + "  FAIL=" + failed);
        Console.WriteLine(failed == 0 ? "ALL CRC32/SIZE TESTS PASSED" : "TESTS FAILED");
        return failed == 0 ? 0 : 1;
    }

    // 1. Контрольные векторы CRC32 (значения сверены с zlib.crc32 / Python).
    private static void TestKnownVectors()
    {
        Section("1. CRC32: контрольные векторы (сверка с zlib.crc32)");
        string[] names = { "empty", "check_123456789", "a", "abc", "hello", "fox", "bytes_0_255", "plumless", "buckeroo" };
        byte[] seq = new byte[256];
        for (int i = 0; i < 256; i++) seq[i] = (byte)i;
        byte[][] datas = new byte[][]
        {
            new byte[0],
            Encoding.ASCII.GetBytes("123456789"),
            Encoding.ASCII.GetBytes("a"),
            Encoding.ASCII.GetBytes("abc"),
            Encoding.ASCII.GetBytes("hello"),
            Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog"),
            seq,
            Encoding.ASCII.GetBytes("plumless"),
            Encoding.ASCII.GetBytes("buckeroo")
        };
        uint[] expected = { 0x00000000u, 0xCBF43926u, 0xE8B7BE43u, 0x352441C2u, 0x3610A686u, 0x414FA339u, 0x29058C73u, 0x4DDB0C25u, 0x4DDB0C25u };

        bool refOk = true;
        bool fileOk = true;
        for (int i = 0; i < names.Length; i++)
        {
            if (RefCrc32(datas[i]) != expected[i]) refOk = false;
            string p = WriteRel(@"vectors\" + names[i] + ".bin", datas[i], 1);
            string err;
            uint got = DuplicateFinder.ComputeCrc32File(p, out err);
            if (err != null || got != expected[i])
            {
                fileOk = false;
                Console.WriteLine("     " + names[i] + ": получено " + Hex(got) + ", ожидалось " + Hex(expected[i]) + ", ошибка=" + err);
            }
        }
        Check(refOk, "эталонная побитовая CRC32 совпадает с zlib.crc32 на 9 векторах", "");
        Check(fileOk, "ComputeCrc32File: 9 контрольных векторов (пустой файл, 123456789 -> 0xCBF43926, plumless/buckeroo -> 0x4DDB0C25)", "");

        string e2;
        DuplicateFinder.ComputeCrc32File(Path.Combine(baseDir, @"vectors\no-such-file.bin"), out e2);
        Check(e2 != null, "ComputeCrc32File для несуществующего файла возвращает ошибку", e2 ?? "null");
    }

    // 2. Потоковый расчёт по файлу против независимой побитовой реализации на разных размерах.
    private static void TestRandomAgainstReference()
    {
        Section("2. CRC32: независимая побитовая реализация vs потоковый расчёт по файлу (разные размеры)");
        int[] sizes = { 1, 2, 3, 7, 15, 255, 256, 257, 1000, 65535, 65536, 65537, 262143, 262144, 262145, 524291 };
        bool all = true;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte[] data = MakeData(sizes[i], (uint)(1000 + i));
            string p = WriteRel(@"random\f" + i + ".bin", data, 1);
            string err;
            uint got = DuplicateFinder.ComputeCrc32File(p, out err);
            uint exp = RefCrc32(data);
            if (err != null || got != exp)
            {
                all = false;
                Console.WriteLine("     размер=" + sizes[i] + ": получено " + Hex(got) + ", ожидалось " + Hex(exp) + ", ошибка=" + err);
            }
        }
        Check(all, "16 размеров (1 Б … 512 КБ+3): CRC32 файла = побитовой эталонной CRC32", "1, 2, 3, 7, 15, 255, 256, 257, 1000, 65535, 65536, 65537, 262143, 262144, 262145, 524291");
    }

    // 3. Одинаковый размер + одинаковое содержимое -> одна группа дубликатов.
    private static void TestSameSizeSameContent()
    {
        Section("3. Одинаковый размер + одинаковое содержимое => дубликаты");
        byte[] content = MakeData(4096, 11);
        uint expCrc = RefCrc32(content);
        WriteRel(@"same_content\документ.txt", content, 10);
        WriteRel(@"same_content\документ(1).txt", content, 9);
        WriteRel(@"same_content\документ (2).txt", content, 8);
        WriteRel(@"same_content\копия.txt", content, 5);

        DuplicateScanOutcome o = RunScan(new string[] { Path.Combine(baseDir, "same_content") }, true);
        Check(o.Groups.Count == 1 && o.CandidateFiles == 4 && o.TotalFiles == 4 && o.ErrorCount == 0,
            "1 группа, 4 файла-кандидата, ошибок нет",
            "groups=" + o.Groups.Count + " candidates=" + o.CandidateFiles + " errors=" + o.ErrorCount);
        if (o.Groups.Count == 1)
        {
            DuplicateGroup g = o.Groups[0];
            Check(g.Size == 4096 && g.Files.Count == 4, "группа: размер 4096 Б, 4 файла", "size=" + g.Size + " files=" + g.Files.Count);
            Check(g.Crc32 == expCrc && g.ExactVerified, "CRC32 группы = " + Hex(expCrc) + " (совпадает с эталоном), побайтовая проверка пройдена", Hex(g.Crc32));
            Check(g.Files[0].IsOriginal && !g.Files[0].Checked && g.Files[0].Name == "документ.txt" && g.Files[0].SuffixNumber == -1,
                "оригинал: документ.txt (без суффикса, самый старый), флажок снят");
            Check(!g.Files[1].IsOriginal && g.Files[1].Checked && g.Files[1].Name == "копия.txt",
                "копия.txt — дубликат (отмечен)");
            Check(!g.Files[2].IsOriginal && g.Files[2].Checked && g.Files[2].SuffixNumber == 1 &&
                  !g.Files[3].IsOriginal && g.Files[3].Checked && g.Files[3].SuffixNumber == 2,
                "документ(1).txt и документ (2).txt — дубликаты (отмечены)");
            Check(g.WastedBytes == 3L * 4096, "к освобождению 12 288 Б (3 копии)", g.WastedBytes.ToString());
        }
        DuplicateScanOutcome oCrcOnly = RunScan(new string[] { Path.Combine(baseDir, "same_content") }, false);
        Check(oCrcOnly.Groups.Count == 1 && oCrcOnly.Groups[0].Files.Count == 4 && !oCrcOnly.Groups[0].ExactVerified,
            "режим без побайтовой проверки (CRC32): та же группа из 4 файлов");
    }

    // 4. Одинаковый размер, разное содержимое -> не дубликаты, даже если имена с «(1)», «(2)».
    private static void TestSameSizeDifferentContent()
    {
        Section("4. Одинаковый размер, разное содержимое (имена с «(1)», «(2)») => НЕ дубликаты");
        byte[] a = MakeData(100000, 21);
        byte[] b = (byte[])a.Clone(); b[50000] ^= 0x01;
        byte[] c = (byte[])a.Clone(); c[99999] ^= 0x80;
        string fa = WriteRel(@"same_size_diff\файл.bin", a, 3);
        string fb = WriteRel(@"same_size_diff\файл(1).bin", b, 2);
        string fc = WriteRel(@"same_size_diff\файл (2).bin", c, 1);
        string errA, errB, errC;
        uint ca = DuplicateFinder.ComputeCrc32File(fa, out errA);
        uint cb = DuplicateFinder.ComputeCrc32File(fb, out errB);
        uint cc = DuplicateFinder.ComputeCrc32File(fc, out errC);
        Check(new FileInfo(fa).Length == 100000 && new FileInfo(fb).Length == 100000 && new FileInfo(fc).Length == 100000,
            "все 3 файла одного размера 100 000 Б");
        Check(ca == RefCrc32(a) && cb == RefCrc32(b) && cc == RefCrc32(c) && ca != cb && ca != cc && cb != cc,
            "CRC32 всех трёх различаются и совпадают с эталоном", Hex(ca) + ", " + Hex(cb) + ", " + Hex(cc));
        DuplicateScanOutcome o = RunScan(new string[] { Path.Combine(baseDir, "same_size_diff") }, true);
        Check(o.CandidateFiles == 3 && o.Groups.Count == 0 && o.ErrorCount == 0,
            "с побайтовой проверкой: 3 кандидата одинакового размера проверены, дубликатов нет",
            "candidates=" + o.CandidateFiles + " groups=" + o.Groups.Count);
        DuplicateScanOutcome o2 = RunScan(new string[] { Path.Combine(baseDir, "same_size_diff") }, false);
        Check(o2.CandidateFiles == 3 && o2.Groups.Count == 0,
            "режим CRC32 без побайтовой проверки: тоже 0 дубликатов (CRC32 различаются)",
            "candidates=" + o2.CandidateFiles + " groups=" + o2.Groups.Count);
    }

    // 5. Три файла одного размера: два одинаковых + один с изменённым последним байтом.
    private static void TestPartialGroup()
    {
        Section("5. Одинаковый размер: 2 одинаковых + 1 отличающийся (последний байт, размер > буфера 256 КБ)");
        byte[] p = MakeData(300000, 31);
        byte[] p2 = (byte[])p.Clone(); p2[299999] ^= 0x01;
        WriteRel(@"partial\оригинал.dat", p, 5);
        WriteRel(@"partial\оригинал(1).dat", p, 4);
        WriteRel(@"partial\другой.dat", p2, 3);
        DuplicateScanOutcome o = RunScan(new string[] { Path.Combine(baseDir, "partial") }, true);
        Check(o.CandidateFiles == 3 && o.Groups.Count == 1,
            "3 кандидата одинакового размера, 1 группа дубликатов",
            "candidates=" + o.CandidateFiles + " groups=" + o.Groups.Count);
        if (o.Groups.Count == 1)
        {
            DuplicateGroup g = o.Groups[0];
            Check(g.Files.Count == 2 && g.Files[0].Name == "оригинал.dat" && g.Files[1].Name == "оригинал(1).dat" &&
                  !g.Files[0].Checked && g.Files[1].Checked,
                "в группе только 2 совпадающих файла; оригинал не отмечен, копия отмечена; другой.dat не включён");
            bool hasOther = false;
            for (int i = 0; i < g.Files.Count; i++) if (g.Files[i].Name == "другой.dat") hasOther = true;
            Check(!hasOther && g.WastedBytes == 300000, "другой.dat отсутствует в группе; к освобождению 300 000 Б");
            Check(g.Crc32 == RefCrc32(p) && g.Crc32 != RefCrc32(p2) && g.ExactVerified,
                "CRC32 группы = " + Hex(RefCrc32(p)) + ", CRC32 другого.dat = " + Hex(RefCrc32(p2)) + " (различаются)");
        }
    }

    // 6. Коллизия CRC32: одинаковый размер и одинаковая CRC32, но разные байты.
    private static void TestCrc32Collision()
    {
        Section("6. Коллизия CRC32: одинаковый размер (8 Б) и одинаковая CRC32, но разные байты");
        byte[] plum = Encoding.ASCII.GetBytes("plumless");
        byte[] buck = Encoding.ASCII.GetBytes("buckeroo");
        uint collCrc = 0x4DDB0C25u;
        string fPlum = WriteRel(@"collision\plumless.txt", plum, 10);
        string fBuck = WriteRel(@"collision\buckeroo.txt", buck, 9);
        string fPlum1 = WriteRel(@"collision\plumless(1).txt", plum, 8);
        string e1, e2, e3;
        uint cp = DuplicateFinder.ComputeCrc32File(fPlum, out e1);
        uint cbk = DuplicateFinder.ComputeCrc32File(fBuck, out e2);
        uint cp1 = DuplicateFinder.ComputeCrc32File(fPlum1, out e3);
        Check(cp == collCrc && cbk == collCrc && cp1 == collCrc,
            "plumless и buckeroo: размер 8 Б, CRC32 обоих = " + Hex(collCrc) + " (подтверждено)",
            "plumless=" + Hex(cp) + " buckeroo=" + Hex(cbk));
        bool bytesDiffer = false;
        for (int i = 0; i < 8; i++) if (plum[i] != buck[i]) bytesDiffer = true;
        Check(bytesDiffer && RefCrc32(plum) == RefCrc32(buck),
            "содержимое plumless и buckeroo различается, CRC32 совпадает (эталонная реализация)");

        DuplicateScanOutcome oExact = RunScan(new string[] { Path.Combine(baseDir, "collision") }, true);
        Check(oExact.CandidateFiles == 3 && oExact.Groups.Count == 1,
            "с побайтовой проверкой: 3 кандидата (размер+CRC32), но группа только из настоящих копий",
            "candidates=" + oExact.CandidateFiles + " groups=" + oExact.Groups.Count);
        if (oExact.Groups.Count == 1)
        {
            DuplicateGroup g = oExact.Groups[0];
            bool hasBuck = false;
            for (int i = 0; i < g.Files.Count; i++) if (g.Files[i].Name == "buckeroo.txt") hasBuck = true;
            Check(g.Files.Count == 2 && g.Files[0].Name == "plumless.txt" && g.Files[1].Name == "plumless(1).txt" &&
                  !g.Files[0].Checked && g.Files[1].Checked,
                "группа: plumless.txt (оригинал) + plumless(1).txt (дубликат); buckeroo.txt исключён побайтовой проверкой");
            Check(!hasBuck && g.WastedBytes == 8 && g.ExactVerified && g.Crc32 == collCrc,
                "buckeroo.txt (ложное совпадение CRC32) НЕ отмечен к удалению; к освобождению 8 Б");
        }

        DuplicateScanOutcome oCrc = RunScan(new string[] { Path.Combine(baseDir, "collision") }, false);
        Check(oCrc.Groups.Count == 1 && oCrc.Groups[0].Files.Count == 3,
            "без побайтовой проверки (только размер+CRC32): все 3 файла в одной группе — ожидаемое ограничение CRC32",
            "files=" + (oCrc.Groups.Count == 1 ? oCrc.Groups[0].Files.Count.ToString() : "0"));
    }

    // 7. Одинаковая CRC32 при разном размере: фильтр по размеру должен отсечь до хеширования.
    private static void TestDifferentSizeSameCrc()
    {
        Section("7. Одинаковая CRC32, но разный размер => НЕ дубликаты (фильтр по размеру)");
        byte[] prefix = MakeData(500, 42);
        uint target = RefCrc32(prefix);
        bool patchOk;
        byte[] patch = FindCrcPatch(prefix, target, out patchOk);
        byte[] patched = new byte[prefix.Length + 4];
        Array.Copy(prefix, patched, prefix.Length);
        Array.Copy(patch, 0, patched, prefix.Length, 4);
        Check(patchOk && RefCrc32(patched) == target,
            "построен 4-байтовый патч: CRC32(prefix+патч) = CRC32(prefix) = " + Hex(target) + " при размерах 500 и 504 Б");

        string s1 = WriteRel(@"crc_size\short.bin", prefix, 2);
        string s2 = WriteRel(@"crc_size\long.bin", patched, 1);
        string eShort, eLong;
        uint cShort = DuplicateFinder.ComputeCrc32File(s1, out eShort);
        uint cLong = DuplicateFinder.ComputeCrc32File(s2, out eLong);
        Check(cShort == target && cLong == target && new FileInfo(s1).Length == 500 && new FileInfo(s2).Length == 504,
            "CRC32 файлов равны (" + Hex(target) + "), размеры различаются: 500 и 504 Б",
            "crcShort=" + Hex(cShort) + " crcLong=" + Hex(cLong));

        DuplicateScanOutcome o = RunScan(new string[] { Path.Combine(baseDir, "crc_size") }, true);
        Check(o.TotalFiles == 2 && o.CandidateFiles == 0 && o.Groups.Count == 0,
            "поиск: оба файла отсеяны уже на шаге размера (кандидатов 0), дубликатов нет",
            "files=" + o.TotalFiles + " candidates=" + o.CandidateFiles + " groups=" + o.Groups.Count);
        DuplicateScanOutcome o2 = RunScan(new string[] { Path.Combine(baseDir, "crc_size") }, false);
        Check(o2.CandidateFiles == 0 && o2.Groups.Count == 0,
            "режим CRC32 без побайтовой проверки: тоже 0 кандидатов и 0 групп (сначала сравнение размера)");
    }

    // 8. Границы буферов чтения (256 КБ) и большие файлы.
    private static void TestBufferBoundaries()
    {
        Section("8. Границы буферов чтения (256 КБ) и большие файлы: одинаковое содержимое => дубликаты");
        int[] sizes = { 1, 255, 262143, 262144, 262145, 1048579 };
        uint[] crc = new uint[sizes.Length];
        for (int i = 0; i < sizes.Length; i++)
        {
            byte[] data = MakeData(sizes[i], (uint)(500 + i));
            crc[i] = RefCrc32(data);
            WriteRel(@"boundaries\s" + sizes[i] + "_a.bin", data, 2);
            WriteRel(@"boundaries\s" + sizes[i] + "_b.bin", data, 1);
        }
        DuplicateScanOutcome o = RunScan(new string[] { Path.Combine(baseDir, "boundaries") }, true);
        Check(o.TotalFiles == 12 && o.CandidateFiles == 12 && o.Groups.Count == sizes.Length && o.ErrorCount == 0,
            "6 групп по 2 файла; 12 кандидатов; ошибок нет",
            "groups=" + o.Groups.Count + " candidates=" + o.CandidateFiles + " errors=" + o.ErrorCount);
        for (int i = 0; i < sizes.Length; i++)
        {
            int size = sizes[i];
            DuplicateGroup g = FindGroup(o, "s" + size + "_a.bin");
            bool ok = g != null && g.Files.Count == 2 &&
                      g.Files[0].Name == "s" + size + "_a.bin" && g.Files[0].IsOriginal && !g.Files[0].Checked &&
                      g.Files[1].Name == "s" + size + "_b.bin" && !g.Files[1].IsOriginal && g.Files[1].Checked &&
                      g.Size == size && g.Crc32 == crc[i] && g.ExactVerified && g.WastedBytes == size;
            Check(ok, "размер " + size + " Б: оригинал _a, дубликат _b отмечен, CRC32 " + Hex(crc[i]) + ", к освобождению " + size + " Б",
                g != null ? Hex(g.Crc32) : "нет группы");
        }
    }
}
