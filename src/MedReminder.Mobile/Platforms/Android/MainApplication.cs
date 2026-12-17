using Android.App;
using Android.Runtime;

namespace MedReminder.Mobile;

[Application(NetworkSecurityConfig = "@xml/network_security_config", AllowBackup = false)]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
