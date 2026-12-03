using MedReminder.UI.Services;

namespace MedReminder.Mobile;

/// <summary>
/// Alamat server MedReminder yang dipakai aplikasi. Diisi pasien lewat tombol "Isi alamat" dan disimpan di HP.
/// Isi DefaultServer dengan alamat hosting (mis. "medreminder.contoh.com") supaya pasien tidak perlu mengetiknya.
/// </summary>
public sealed class MobileApiEndpoint : IApiEndpoint
{
    public const string DefaultServer = "";
    private const string Key = "mr_server";
    private Uri? _base;

    public MobileApiEndpoint()
    {
        _base = IApiEndpoint.Normalize(Preferences.Default.Get(Key, DefaultServer));
    }

    public Uri? BaseUri => _base;
    public bool Configurable => true;
    public string DisplayAddress => _base is null ? "" : _base.GetLeftPart(UriPartial.Authority);

    public Uri? SetAddress(string input)
    {
        var u = IApiEndpoint.Normalize(input);
        if (u is null) return null;
        _base = u;
        Preferences.Default.Set(Key, DisplayAddress);
        return u;
    }

    public void Prepare(HttpRequestMessage request) { }
}
