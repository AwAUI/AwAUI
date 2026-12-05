using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AwAUI.HarmonyOS;

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsGlobalizationTests
{
    /// <summary>
    /// Complete set of 108 ICU C symbols resolved by .NET 10's libSystem.Globalization.Native.a (pal_icushim.c).
    /// </summary>
    static readonly string[] DotNet10RequiredIcuSymbols =
    [
        "u_charsToUChars",
        "u_getVersion",
        "u_strcmp",
        "u_strcpy",
        "u_strlen",
        "u_strncpy",
        "u_tolower",
        "u_toupper",
        "u_uastrncpy",
        "ubrk_close",
        "ubrk_openRules",
        "ucal_add",
        "ucal_close",
        "ucal_get",
        "ucal_getAttribute",
        "ucal_getKeywordValuesForLocale",
        "ucal_getLimit",
        "ucal_getNow",
        "ucal_getTimeZoneDisplayName",
        "ucal_getTimeZoneIDForWindowsID",
        "ucal_getWindowsTimeZoneID",
        "ucal_open",
        "ucal_openTimeZoneIDEnumeration",
        "ucal_set",
        "ucal_setMillis",
        "ucol_clone",
        "ucol_close",
        "ucol_closeElements",
        "ucol_getOffset",
        "ucol_getRules",
        "ucol_getSortKey",
        "ucol_getStrength",
        "ucol_getVersion",
        "ucol_next",
        "ucol_open",
        "ucol_openElements",
        "ucol_openRules",
        "ucol_previous",
        "ucol_safeClone",
        "ucol_setAttribute",
        "ucol_setMaxVariable",
        "ucol_strcoll",
        "ucurr_forLocale",
        "ucurr_getName",
        "udat_close",
        "udat_countSymbols",
        "udat_format",
        "udat_getSymbols",
        "udat_open",
        "udat_setCalendar",
        "udat_toPattern",
        "udatpg_close",
        "udatpg_getBestPattern",
        "udatpg_open",
        "uenum_close",
        "uenum_count",
        "uenum_next",
        "uidna_close",
        "uidna_nameToASCII",
        "uidna_nameToUnicode",
        "uidna_openUTS46",
        "uldn_close",
        "uldn_keyValueDisplayName",
        "uldn_open",
        "uloc_canonicalize",
        "uloc_countAvailable",
        "uloc_getAvailable",
        "uloc_getBaseName",
        "uloc_getCharacterOrientation",
        "uloc_getCountry",
        "uloc_getDefault",
        "uloc_getDisplayCountry",
        "uloc_getDisplayLanguage",
        "uloc_getDisplayName",
        "uloc_getISO3Country",
        "uloc_getISO3Language",
        "uloc_getKeywordValue",
        "uloc_getLCID",
        "uloc_getLanguage",
        "uloc_getName",
        "uloc_getParent",
        "uloc_setKeywordValue",
        "ulocdata_getCLDRVersion",
        "ulocdata_getMeasurementSystem",
        "unorm2_getNFCInstance",
        "unorm2_getNFDInstance",
        "unorm2_getNFKCInstance",
        "unorm2_getNFKDInstance",
        "unorm2_isNormalized",
        "unorm2_normalize",
        "unum_close",
        "unum_getAttribute",
        "unum_getSymbol",
        "unum_open",
        "unum_toPattern",
        "ures_close",
        "ures_getByKey",
        "ures_getSize",
        "ures_getStringByIndex",
        "ures_open",
        "usearch_close",
        "usearch_first",
        "usearch_getBreakIterator",
        "usearch_getMatchedLength",
        "usearch_last",
        "usearch_openFromCollator",
        "usearch_setPattern",
        "usearch_setText",
    ];

    [Fact]
    public void CollectDiagnostics_verifies_non_invariant_zh_cn_formatting_and_pinyin_order()
    {
        Assert.Equal(0, (int)OhosIcuMode.Invariant);
        Assert.Equal(1, (int)OhosIcuMode.System);
        Assert.Equal(2, (int)OhosIcuMode.Trimmed);

        Assert.False(OhosGlobalization.IsInvariantGlobalization);

        OhosGlobalizationDiagnostics diag = OhosGlobalization.CollectDiagnostics();
        Assert.False(diag.IsInvariantMode);
        Assert.False(string.IsNullOrWhiteSpace(diag.CurrentCultureName));

        // 2026-12-05 in zh-CN long date format (e.g. "2026年12月5日星期六" or "2026年12月5日")
        Assert.Contains("2026", diag.SampleZhDate, StringComparison.Ordinal);
        Assert.Contains("12", diag.SampleZhDate, StringComparison.Ordinal);
        Assert.Contains("5", diag.SampleZhDate, StringComparison.Ordinal);
        Assert.Contains("年", diag.SampleZhDate, StringComparison.Ordinal);
        Assert.Contains("月", diag.SampleZhDate, StringComparison.Ordinal);
        Assert.Contains("日", diag.SampleZhDate, StringComparison.Ordinal);

        // 12345.67 in zh-CN currency format (¥12,345.67)
        Assert.Contains("12,345.67", diag.SampleZhCurrency, StringComparison.Ordinal);
        Assert.True(
            diag.SampleZhCurrency.Contains('¥') || diag.SampleZhCurrency.Contains('￥'),
            $"Expected zh-CN currency symbol (¥) in '{diag.SampleZhCurrency}'");

        // Chinese Pinyin sort ("阿" < "北" < "长" < "中") fails under raw UTF-16 ordinal order
        // and only passes when real ICU collation data is active.
        Assert.True(diag.PinyinOrderCorrect, $"Expected Pinyin collation order to pass; summary: {diag.Summary}");
        Assert.Equal(diag.Summary, diag.ToString());
        Assert.Contains("Pinyin=OK", diag.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildIcuFilterJson_generates_deterministic_valid_icu4c_filter_json()
    {
        string json1 = OhosGlobalization.BuildIcuFilterJson(["zh-CN", "en-US"]);
        string json2 = OhosGlobalization.BuildIcuFilterJson(["en-US", "zh-CN", "zh_CN"]);

        // Deterministic regardless of input order or duplicate separator forms
        Assert.Equal(json1, json2);

        using var doc = JsonDocument.Parse(json1);
        JsonElement root = doc.RootElement;

        JsonElement localeFilter = root.GetProperty("localeFilter");
        Assert.Equal("locale", localeFilter.GetProperty("filterType").GetString());

        string[] includeList = localeFilter.GetProperty("includelist")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();

        Assert.Equal("root", includeList[0]);
        Assert.Contains("zh", includeList);
        Assert.Contains("zh_CN", includeList);
        Assert.Contains("zh_Hans", includeList);
        Assert.Contains("zh_Hans_CN", includeList);
        Assert.Contains("en", includeList);
        Assert.Contains("en_US", includeList);
        Assert.Contains("en_001", includeList);
        Assert.DoesNotContain("fr", includeList);
        Assert.DoesNotContain("de", includeList);
        Assert.DoesNotContain("ja", includeList);

        JsonElement featureFilters = root.GetProperty("featureFilters");
        foreach (string tree in new[] { "locales_tree", "curr_tree", "lang_tree", "region_tree", "zone_tree", "coll_tree", "brkitr_tree" })
        {
            Assert.Equal("locale", featureFilters.GetProperty(tree).GetProperty("filterType").GetString());
        }
        Assert.Equal("exclude", featureFilters.GetProperty("conversion_mappings").GetString());
        Assert.Equal("exclude", featureFilters.GetProperty("translit").GetString());
        Assert.Equal("exclude", featureFilters.GetProperty("rbnf_tree").GetString());
    }

    [Fact]
    public void Trim_icu_data_python_script_filters_synthetic_dat_toc_with_aligned_offsets()
    {
        string root = FindRepoRoot();
        string scriptPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "build", "icu", "trim-icu-data.py");
        Assert.True(File.Exists(scriptPath), $"Missing ICU trim script: {scriptPath}");

        string tempDir = Path.Combine(Path.GetTempPath(), "awaui_icu_trim_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var syntheticEntries = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["icudt74l/root.res"] = CreatePatternBytes(0x11, 48),
                ["icudt74l/zh_CN.res"] = CreatePatternBytes(0x22, 64),
                ["icudt74l/zh_Hans_CN.res"] = CreatePatternBytes(0x23, 32),
                ["icudt74l/en_US.res"] = CreatePatternBytes(0x33, 52),
                ["icudt74l/coll/zh.res"] = CreatePatternBytes(0x44, 80),
                ["icudt74l/zoneinfo64.res"] = CreatePatternBytes(0x55, 96),
                ["icudt74l/supplementalData.res"] = CreatePatternBytes(0x66, 40),
                // Unrequested locales that must be dropped:
                ["icudt74l/fr.res"] = CreatePatternBytes(0xAA, 256),
                ["icudt74l/fr_FR.res"] = CreatePatternBytes(0xAB, 256),
                ["icudt74l/de_DE.res"] = CreatePatternBytes(0xBB, 256),
                ["icudt74l/ja_JP.res"] = CreatePatternBytes(0xCC, 256),
                ["icudt74l/curr/fr.res"] = CreatePatternBytes(0xDD, 256),
            };

            string inputDat = Path.Combine(tempDir, "icudt74l.dat");
            string outputDat = Path.Combine(tempDir, "icudt74l.trimmed.dat");
            string filterJsonPath = Path.Combine(tempDir, "awaui-icu-filter.json");

            byte[] originalBytes = BuildSyntheticIcuDat(syntheticEntries);
            File.WriteAllBytes(inputDat, originalBytes);

            var (exitCode, stdout, stderr) = RunProcess(
                "python3",
                scriptPath,
                "--locales", "zh-CN;en-US",
                "--out-filter", filterJsonPath,
                "--input-dat", inputDat,
                "--output-dat", outputDat);

            Assert.True(exitCode == 0, $"trim-icu-data.py failed ({exitCode}):\nSTDOUT: {stdout}\nSTDERR: {stderr}");
            Assert.True(File.Exists(filterJsonPath));
            Assert.True(File.Exists(outputDat));

            // Verify generated filter JSON matches C# OhosGlobalization.BuildIcuFilterJson output
            string pyFilterJson = File.ReadAllText(filterJsonPath);
            string csFilterJson = OhosGlobalization.BuildIcuFilterJson(["zh-CN", "en-US"]);
            using (var pyDoc = JsonDocument.Parse(pyFilterJson))
            using (var csDoc = JsonDocument.Parse(csFilterJson))
            {
                string[] pyLocales = pyDoc.RootElement.GetProperty("localeFilter").GetProperty("includelist")
                    .EnumerateArray().Select(e => e.GetString()!).ToArray();
                string[] csLocales = csDoc.RootElement.GetProperty("localeFilter").GetProperty("includelist")
                    .EnumerateArray().Select(e => e.GetString()!).ToArray();
                Assert.Equal(csLocales, pyLocales);
            }

            // Parse trimmed .dat and verify structure, alignment, sorting, and payload integrity
            byte[] trimmedBytes = File.ReadAllBytes(outputDat);
            Assert.True(trimmedBytes.Length < originalBytes.Length,
                $"Expected trimmed .dat ({trimmedBytes.Length}B) to be smaller than original ({originalBytes.Length}B)");

            var parsed = ParseIcuDat(trimmedBytes);
            string[] expectedKept =
            [
                "icudt74l/coll/zh.res",
                "icudt74l/en_US.res",
                "icudt74l/root.res",
                "icudt74l/supplementalData.res",
                "icudt74l/zh_CN.res",
                "icudt74l/zh_Hans_CN.res",
                "icudt74l/zoneinfo64.res",
            ];

            // Must preserve exact sorted order required by ICU TOC binary search
            Assert.Equal(expectedKept, parsed.Select(e => e.Name).ToArray());

            foreach (var entry in parsed)
            {
                Assert.Equal(0u, entry.DataOffset % 16u);
                byte[] expectedPayload = syntheticEntries[entry.Name];
                // Payload may have trailing 16-byte alignment padding from the container
                Assert.True(entry.Payload.Length >= expectedPayload.Length);
                Assert.Equal(expectedPayload, entry.Payload.AsSpan(0, expectedPayload.Length).ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Targets_and_csproj_wire_system_and_trimmed_icu_modes_cleanly()
    {
        string root = FindRepoRoot();
        string targetsPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "build", "AwAUI.HarmonyOS.targets");
        string csprojPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "AwAUI.HarmonyOS.csproj");

        var doc = XDocument.Load(targetsPath);
        Assert.NotNull(doc.Root);

        string targets = File.ReadAllText(targetsPath);
        Assert.Contains("AwAUIHarmonyOSIcuMode", targets, StringComparison.Ordinal);
        Assert.Contains("InvariantGlobalization", targets, StringComparison.Ordinal);
        Assert.Contains("AwAUIHarmonyOSLocales", targets, StringComparison.Ordinal);
        Assert.Contains("AwAUIHarmonyOSIcuDataFile", targets, StringComparison.Ordinal);
        Assert.Contains("_AwAUIHarmonyOSConfigureSystemIcuLinker", targets, StringComparison.Ordinal);
        Assert.Contains("_AwAUIHarmonyOSBuildSystemIcuShim", targets, StringComparison.Ordinal);
        Assert.Contains("_AwAUIHarmonyOSTrimIcuData", targets, StringComparison.Ordinal);
        Assert.Contains("build-ohos-icu-shim.sh", targets, StringComparison.Ordinal);
        Assert.Contains("trim-icu-data.py", targets, StringComparison.Ordinal);
        Assert.Contains("awaui-icu-filter.json", targets, StringComparison.Ordinal);
        Assert.Contains("-licu", targets, StringComparison.Ordinal);

        string csproj = File.ReadAllText(csprojPath);
        Assert.Contains("build\\**", csproj, StringComparison.Ordinal);
        Assert.Contains("build\\;buildTransitive\\", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void System_icu_shim_compiles_with_ohos_ndk_and_covers_all_108_dotnet10_symbols()
    {
        Assert.Equal(108, DotNet10RequiredIcuSymbols.Length);

        string? ndkHome = TryFindOhosNdk();
        if (ndkHome is null)
        {
            // Skip NDK compilation verification cleanly on CI hosts without OpenHarmony NDK installed
            return;
        }

        string root = FindRepoRoot();
        string buildScript = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "build", "icu", "build-ohos-icu-shim.sh");
        Assert.True(File.Exists(buildScript), $"Missing shim build script: {buildScript}");

        string llvmNm = Path.Combine(ndkHome, "llvm", "bin", "llvm-nm");
        string llvmReadelf = Path.Combine(ndkHome, "llvm", "bin", "llvm-readelf");
        Assert.True(File.Exists(llvmNm), $"Missing llvm-nm in NDK: {llvmNm}");
        Assert.True(File.Exists(llvmReadelf), $"Missing llvm-readelf in NDK: {llvmReadelf}");

        string tempRoot = Path.Combine(Path.GetTempPath(), "awaui_ohos_icu_shim_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            (string Arch, string Triple)[] targets =
            [
                ("arm64", "aarch64-linux-ohos"),
                ("x64", "x86_64-linux-ohos"),
            ];

            foreach (var (arch, triple) in targets)
            {
                string outDir = Path.Combine(tempRoot, arch);
                var (exitCode, stdout, stderr) = RunProcess("bash", buildScript, arch, outDir, ndkHome);
                Assert.True(exitCode == 0,
                    $"build-ohos-icu-shim.sh ({arch}) failed ({exitCode}):\nSTDOUT: {stdout}\nSTDERR: {stderr}");

                string libIcuUc = Path.Combine(outDir, "libicuuc.so");
                string libIcuI18n = Path.Combine(outDir, "libicui18n.so");
                string sysLibIcu = Path.Combine(ndkHome, "sysroot", "usr", "lib", triple, "libicu.so");

                Assert.True(File.Exists(libIcuUc), $"Missing {libIcuUc}");
                Assert.True(File.Exists(libIcuI18n), $"Missing {libIcuI18n}");
                Assert.True(File.Exists(sysLibIcu), $"Missing NDK system libicu.so: {sysLibIcu}");

                // Zero-data-overhead verification: each shim .so must be tiny (< 64 KB)
                Assert.True(new FileInfo(libIcuUc).Length < 65536, $"libicuuc.so ({arch}) unexpectedly large");
                Assert.True(new FileInfo(libIcuI18n).Length < 65536, $"libicui18n.so ({arch}) unexpectedly large");

                // Verify DT_NEEDED libicu.so & SONAME on both shims
                var (_, ucDyn, _) = RunProcess(llvmReadelf, "-d", libIcuUc);
                Assert.Contains("[libicu.so]", ucDyn, StringComparison.Ordinal);
                Assert.Contains("[libicuuc.so]", ucDyn, StringComparison.Ordinal);

                var (_, i18nDyn, _) = RunProcess(llvmReadelf, "-d", libIcuI18n);
                Assert.Contains("[libicu.so]", i18nDyn, StringComparison.Ordinal);
                Assert.Contains("[libicui18n.so]", i18nDyn, StringComparison.Ordinal);

                // Verify 108 / 108 .NET 10 ICU symbol coverage across libicu.so U libicuuc.so U libicui18n.so
                var exported = new HashSet<string>(StringComparer.Ordinal);
                foreach (string sym in ReadDynamicExportedSymbols(llvmNm, sysLibIcu))
                    exported.Add(sym);
                foreach (string sym in ReadDynamicExportedSymbols(llvmNm, libIcuUc))
                    exported.Add(sym);
                foreach (string sym in ReadDynamicExportedSymbols(llvmNm, libIcuI18n))
                    exported.Add(sym);

                string[] missing = DotNet10RequiredIcuSymbols.Where(s => !exported.Contains(s)).ToArray();
                Assert.True(
                    missing.Length == 0,
                    $"Missing {missing.Length} .NET 10 ICU symbols for {arch}: {string.Join(", ", missing)}");
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    static byte[] CreatePatternBytes(byte seed, int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((seed + i) & 0xFF);
        return data;
    }

    static byte[] BuildSyntheticIcuDat(Dictionary<string, byte[]> entries)
    {
        var sorted = entries.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToArray();
        const int headerSize = 32;

        // Build DataHeader (32 bytes, little-endian, magic 0xDA 0x27, format "CmnD")
        byte[] header = new byte[headerSize];
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0, 2), headerSize);
        header[2] = 0xDA;
        header[3] = 0x27;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 20); // UDataInfo.size
        header[8] = 0; // isBigEndian = false
        header[9] = 0; // charsetFamily = ASCII
        header[10] = 2; // sizeofUChar = 2
        header[12] = (byte)'C';
        header[13] = (byte)'m';
        header[14] = (byte)'n';
        header[15] = (byte)'D';
        header[16] = 1; // formatVersion 1.0.0.0

        int tocSize = 4 + sorted.Length * 8;
        using var nameTable = new MemoryStream();
        uint[] nameOffsets = new uint[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            nameOffsets[i] = (uint)(tocSize + nameTable.Length);
            byte[] utf8 = Encoding.UTF8.GetBytes(sorted[i].Key);
            nameTable.Write(utf8, 0, utf8.Length);
            nameTable.WriteByte(0);
        }

        int stringsEnd = tocSize + (int)nameTable.Length;
        int dataStart = Align16(stringsEnd);

        using var payloadStream = new MemoryStream();
        uint[] dataOffsets = new uint[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            int cur = dataStart + (int)payloadStream.Length;
            int aligned = Align16(cur);
            while (cur < aligned)
            {
                payloadStream.WriteByte(0);
                cur++;
            }
            dataOffsets[i] = (uint)aligned;
            payloadStream.Write(sorted[i].Value, 0, sorted[i].Value.Length);
        }
        while ((payloadStream.Length % 16) != 0)
            payloadStream.WriteByte(0);

        using var full = new MemoryStream();
        full.Write(header, 0, header.Length);

        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)sorted.Length);
        full.Write(u32);

        for (int i = 0; i < sorted.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(u32, nameOffsets[i]);
            full.Write(u32);
            BinaryPrimitives.WriteUInt32LittleEndian(u32, dataOffsets[i]);
            full.Write(u32);
        }

        byte[] nameBytes = nameTable.ToArray();
        full.Write(nameBytes, 0, nameBytes.Length);
        for (int p = stringsEnd; p < dataStart; p++)
            full.WriteByte(0);

        byte[] payloadBytes = payloadStream.ToArray();
        full.Write(payloadBytes, 0, payloadBytes.Length);
        return full.ToArray();
    }

    static List<(string Name, uint DataOffset, byte[] Payload)> ParseIcuDat(byte[] raw)
    {
        Assert.True(raw.Length >= 32);
        Assert.Equal(0xDA, raw[2]);
        Assert.Equal(0x27, raw[3]);
        Assert.Equal("CmnD", Encoding.ASCII.GetString(raw, 12, 4));

        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0, 2));
        Assert.True(headerSize >= 24 && headerSize < raw.Length);

        ReadOnlySpan<byte> body = raw.AsSpan(headerSize);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4));

        var rawEntries = new List<(string Name, uint DataOffset)>((int)count);
        for (int i = 0; i < (int)count; i++)
        {
            uint nameOff = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + i * 8, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8 + i * 8, 4));

            int end = (int)nameOff;
            while (end < body.Length && body[end] != 0)
                end++;
            string name = Encoding.UTF8.GetString(body.Slice((int)nameOff, end - (int)nameOff));
            rawEntries.Add((name, dataOff));
        }

        uint[] distinctOffsets = rawEntries.Select(e => e.DataOffset).Distinct().OrderBy(o => o).ToArray();
        var nextOffset = new Dictionary<uint, uint>();
        for (int i = 0; i < distinctOffsets.Length; i++)
        {
            nextOffset[distinctOffsets[i]] = i + 1 < distinctOffsets.Length
                ? distinctOffsets[i + 1]
                : (uint)body.Length;
        }

        var result = new List<(string Name, uint DataOffset, byte[] Payload)>(rawEntries.Count);
        foreach (var (name, dataOff) in rawEntries)
        {
            uint endOff = nextOffset[dataOff];
            byte[] payload = body.Slice((int)dataOff, (int)(endOff - dataOff)).ToArray();
            result.Add((name, dataOff, payload));
        }
        return result;
    }

    static int Align16(int value) => (value + 15) & ~15;

    static HashSet<string> ReadDynamicExportedSymbols(string llvmNmPath, string soPath)
    {
        var (exitCode, stdout, stderr) = RunProcess(llvmNmPath, "-D", "--defined-only", soPath);
        Assert.True(exitCode == 0, $"llvm-nm failed on {soPath} ({exitCode}): {stderr}");

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
                set.Add(parts[^1]);
        }
        return set;
    }

    static string? TryFindOhosNdk()
    {
        string? envNdk = Environment.GetEnvironmentVariable("OHOS_NDK_HOME");
        string? envDevEco = Environment.GetEnvironmentVariable("DEVECO_SDK_HOME");

        string?[] candidates =
        [
            envNdk,
            envNdk is not null ? Path.Combine(envNdk, "native") : null,
            envDevEco is not null ? Path.Combine(envDevEco, "default", "openharmony", "native") : null,
            "/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native",
        ];

        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate)
                && File.Exists(Path.Combine(candidate, "llvm", "bin", "clang")))
            {
                return candidate;
            }
        }
        return null;
    }

    static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr);
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }
}
