using MedReminder.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MedReminder.UI.Services;

/// <summary>Hasil ambil foto dari kamera.</summary>
public sealed class SnapResult
{
    /// <summary>Jumlah wajah; null bila pemeriksaan wajah tidak tersedia di perangkat ini.</summary>
    public int? Faces { get; set; }
    public List<double[]> FaceBoxes { get; set; } = [];
    public string Hash { get; set; } = "";
}

/// <summary>Hasil memilih file audio sebagai dering (web).</summary>
public sealed class SoundFileResult
{
    public bool Ok { get; set; }
    public string? Name { get; set; }
    public string? Error { get; set; }
}

/// <summary>Pemanggil fungsi browser di wwwroot/js/mr.js (kamera, suara, penyimpanan lokal, foto).</summary>
public sealed class Mr(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", "./_content/MedReminder.UI/js/mr.js").AsTask();

    private async ValueTask<T> Call<T>(string fn, params object?[] args) => await (await Module).InvokeAsync<T>(fn, args);
    private async ValueTask Run(string fn, params object?[] args) => await (await Module).InvokeVoidAsync(fn, args);

    // Penyimpanan lokal (localStorage) dengan isi JSON
    public async Task<T?> Get<T>(string key)
    {
        var raw = await Call<string?>("lsGet", key);
        if (string.IsNullOrEmpty(raw)) return default;
        try { return System.Text.Json.JsonSerializer.Deserialize<T>(raw, Json.Options); }
        catch (System.Text.Json.JsonException) { return default; }
    }
    public async Task<bool> Set<T>(string key, T value) => await Call<bool>("lsSet", key, System.Text.Json.JsonSerializer.Serialize(value, Json.Options));
    public async Task Del(string key) => await Run("lsDel", key);

    public async Task<string> Timezone() => await Call<string>("timezone");
    public async Task<bool> IsSecure() => await Call<bool>("isSecure");
    public async Task<bool> HeadOk(string path) => await Call<bool>("headOk", path);
    public async Task ScrollTop() => await Run("scrollTop");
    public async Task FocusFirst(string selector) => await Run("focusFirst", selector);
    public async Task<bool> IsTyping() => await Call<bool>("isTyping");
    public async Task Watch<T>(DotNetObjectReference<T> obj) where T : class => await Run("watch", obj);
    public async Task Unwatch<T>(DotNetObjectReference<T> obj) where T : class => await Run("unwatch", obj);

    public async Task<bool> AudioReady() => await Call<bool>("audioReady");
    public async Task<bool> Beep(string? preset = null, bool ramp = false) => await Call<bool>("beep", preset ?? "bip", ramp);
    public async Task StopSound() => await Run("stopSound");
    public async Task<SoundFileResult> SoundFromInput(ElementReference input) => await Call<SoundFileResult>("soundFromInput", input);
    public async Task<bool> SoundFileExists() => await Call<bool>("soundFileExists");
    public async Task SoundClear() => await Run("soundClear");
    public async Task Vibrate() => await Run("vibrate");
    public async Task Notify(string title, string body, string tag) => await Run("notify", title, body, tag);
    public async Task Download(string name, string mime, string text) => await Run("download", name, mime, text);
    public async Task OpenUrl(string url) => await Run("openUrl", url);

    public async Task Preload(string? type) => await Run("preload", type);
    public async Task<string> CamStart(ElementReference video) => await Call<string>("camStart", video);
    public async Task CamStop() => await Run("camStop");
    public async Task<SnapResult?> CamSnap() => await Call<SnapResult?>("camSnap");
    /// <summary>Isyarat pose dari foto terakhir; null bila model tidak tersedia di perangkat ini.</summary>
    public async Task<PoseSignals?> CamPose() => await Call<PoseSignals?>("camPose");
    public async Task<PhotoSignals> CamSignals(string type, List<double[]> faceBoxes) => await Call<PhotoSignals>("camSignals", type, faceBoxes);
    public async Task CamForget() => await Run("camForget");

    public async Task<bool> PhotoCommit(string key, long doseId) => await Call<bool>("photoCommit", key, doseId);
    public async Task<long[]> PhotoIds(string key) => await Call<long[]>("photoIds", key);
    public async Task PhotoClear(string key) => await Run("photoClear", key);
    public async Task<bool> PhotoShow(string key, long doseId, ElementReference img) => await Call<bool>("photoShow", key, doseId, img);

    /// <summary>Panggil tanpa peduli bila sambungan ke browser sudah putus (mis. saat halaman ditutup).</summary>
    public static async Task Quiet(Func<Task> f)
    {
        try { await f(); }
        catch (JSDisconnectedException) { }
        catch (JSException) { }
        catch (TaskCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is { IsCompletedSuccessfully: true })
        {
            try { await _module.Result.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}
