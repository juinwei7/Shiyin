global using static Shiyin.Tests.TestSupport;
using System.Runtime.CompilerServices;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>測試共用的小工具：等條件成立、不連網路的模型清單</summary>
static class TestSupport
{
    /// <summary>
    /// 等條件成立（每 20 毫秒看一次）；超過 seconds 秒還沒成立就失敗，訊息寫出等的是什麼。背景在做的事（工作佇列、錄音、下載）都用這個等，
    /// 不要自己寫迴圈：逾時就是這個測試失敗，不會一直等下去
    /// </summary>
    public static async Task Eventually(Func<bool> condition, double seconds = 20, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (started.Elapsed.TotalSeconds > seconds) Assert.Fail($"等了 {seconds} 秒還沒成立：{what}");
            await Task.Delay(20);
        }
    }

    /// <summary>沒有人在聽的埠（discard）：連線馬上被拒，不會真的連出去</summary>
    public const string NowhereUrl = "http://127.0.0.1:9/";

    /// <summary>
    /// 測試用的模型清單：每個模型都在（檔名、大小照正式的），網址換成連不上的，測試不會真的去下載。
    /// ModelStore 的清單裡沒有的模型會用正式的網址（huggingface.co、GitHub）：給空的清單、只給幾個模型的測試，
    /// 一碰到自動下載（改在這台電腦轉錄、等模型）就真的連出去下載幾 GB。own 是這個測試自己要換掉的模型
    /// </summary>
    public static Dictionary<ModelStore.Model, ModelStore.ModelInfo> OfflineModels(IReadOnlyDictionary<ModelStore.Model, ModelStore.ModelInfo>? own = null) =>
        Enum.GetValues<ModelStore.Model>().ToDictionary(m => m, m => own?.GetValueOrDefault(m) ?? Offline(ModelStore.Info(m)));

    static ModelStore.ModelInfo Offline(ModelStore.ModelInfo info) =>
        info with { Files = [.. info.Files.Select(f => f with { Url = NowhereUrl + f.Path })] };
}
