using System.Text.RegularExpressions;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 兩邊共用的模型（design-windows §8）：下載網址、大小、SHA-256 要跟 Mac 一樣。直接讀 Mac 的原始碼（Sources/Shiyin/Services/ModelStore.swift）比，
/// 一邊換了模型的版本、另一邊沒跟上就會紅。任何一邊新增模型時，要在這裡決定它是共用的還是那一邊專用的
/// </summary>
public sealed class ModelCatalogTests
{
    sealed record MacModel(string Url, long Size, string Sha256, string? Name);

    /// <summary>Mac 的 `static let 名稱 = ModelInfo(name:, filename:, url:, size:, sha256:)`；名稱是單純的字串才記（有插值的是 null）</summary>
    static Dictionary<string, MacModel> ReadMac()
    {
        // Windows 的 git 取出 .swift 時換行是 CRLF（.gitattributes 只把 .cs 固定成 LF），正規表示式照 LF 寫
        var swift = File.ReadAllText(Path.Combine(Golden.Root, "..", "..", "Sources", "Shiyin", "Services", "ModelStore.swift")).Replace("\r\n", "\n");
        var models = new Dictionary<string, MacModel>();
        foreach (Match m in Regex.Matches(swift,
                     @"static let (\w+) = ModelInfo\(\s*name: ([^\n]*),\n\s*filename: ""[^""]+"",\s*url: URL\(string: ""([^""]+)""\)!,\s*size: ([\d_]+),\s*sha256: ""([0-9a-f]{64})""\)"))
        {
            var name = Regex.Match(m.Groups[2].Value, @"^String\(localized: ""([^""\\]+)""\)$");
            models[m.Groups[1].Value] = new MacModel(m.Groups[3].Value, long.Parse(m.Groups[4].Value.Replace("_", "")), m.Groups[5].Value,
                name.Success ? name.Groups[1].Value : null);
        }
        // Mac 的 enum Model 列的每一個都要讀得到（寫法換了、讀不到時是這裡紅，不是悄悄少比一個）
        var cases = Regex.Match(swift, @"enum Model: String[^{]*\{\s*case ([\w, ]+)\n").Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
        Assert.Equal(cases.Order(), models.Keys.Order());
        return models;
    }

    /// <summary>Mac 的模型對到 Windows 哪個模型的第幾個檔（Mac 的 Qwen3-ASR 是兩個模型，Windows 是一個模型的前兩個檔）</summary>
    static readonly Dictionary<string, (ModelStore.Model Model, int File)> Shared = new()
    {
        ["breeze"] = (ModelStore.Model.Breeze, 0),
        ["japanese"] = (ModelStore.Model.Japanese, 0),
        ["languageDetection"] = (ModelStore.Model.LanguageDetection, 0),
        ["qwen"] = (ModelStore.Model.Qwen, 0),
        ["qwenEncoder"] = (ModelStore.Model.Qwen, 1),
    };

    /// <summary>Mac 才有的模型（ModelStore.swift 的 ModelInfo）：現在沒有。Mac 的說話者辨識由 FluidAudio 自己下載，不在這份清單</summary>
    static readonly string[] MacOnly = [];

    /// <summary>
    /// Windows 才有的：快速辨識（Mac 用系統的 SpeechAnalyzer）、說話者辨識（Mac 用 FluidAudio）、顯示卡加速的元件、
    /// llama.cpp 的執行檔（Mac 把 llama.cpp 編進 app；Windows 是 Qwen 的第三個檔和另外兩包）
    /// </summary>
    static readonly ModelStore.Model[] WindowsOnly =
    [
        ModelStore.Model.FastRecognition, ModelStore.Model.Diarization, ModelStore.Model.GpuCuda, ModelStore.Model.GpuVulkan,
        ModelStore.Model.QwenCuda, ModelStore.Model.QwenVulkan,
    ];
    static readonly (ModelStore.Model Model, int File)[] WindowsOnlyFiles = [(ModelStore.Model.Qwen, 2)];

    [Fact]
    public void SharedModelsHaveTheSameUrlSizeAndHashAsMac()
    {
        var mac = ReadMac();
        // Mac 的每個模型不是共用的就是列在 MacOnly
        Assert.Equal(mac.Keys.Order(), Shared.Keys.Concat(MacOnly).Order());
        foreach (var (name, (model, index)) in Shared)
        {
            var windows = ModelStore.Info(model).Files[index];
            Assert.True(mac[name].Url == windows.Url, $"{name} 的網址兩邊不一樣：Mac {mac[name].Url}、Windows {windows.Url}");
            Assert.True(mac[name].Sha256 == windows.Sha256, $"{name} 的 SHA-256 兩邊不一樣：Mac {mac[name].Sha256}、Windows {windows.Sha256}");
            Assert.True(mac[name].Size == windows.Size, $"{name} 的大小兩邊不一樣：Mac {mac[name].Size}、Windows {windows.Size}");
            // 設定頁顯示的名稱：Mac 是單純的字串、而且是那個模型的第一個檔時，兩邊同一個鍵（翻譯表共用）
            if (index == 0 && mac[name].Name is { } title) Assert.Equal(title, ModelStore.Info(model).Name);
        }
    }

    [Fact]
    public void EveryWindowsModelFileIsSharedOrListedAsWindowsOnly()
    {
        var shared = Shared.Values.ToHashSet();
        var accounted = new List<(ModelStore.Model, int)>();
        foreach (var model in Enum.GetValues<ModelStore.Model>())
        {
            var files = ModelStore.Info(model).Files;
            for (var i = 0; i < files.Count; i++)
            {
                var known = shared.Contains((model, i)) || WindowsOnly.Contains(model) || WindowsOnlyFiles.Contains((model, i));
                Assert.True(known, $"{model} 的第 {i + 1} 個檔（{files[i].Path}）沒有列在共用或 Windows 專用：新增模型時要決定是哪一種");
                accounted.Add((model, i));
            }
        }
        // 清單裡沒有多寫不存在的檔
        Assert.All(Shared.Values.Concat(WindowsOnlyFiles), entry => Assert.Contains(entry, accounted));
        // 共用的模型不能同時列成 Windows 專用
        Assert.Empty(WindowsOnly.Intersect(Shared.Values.Select(v => v.Model)));
    }
}
