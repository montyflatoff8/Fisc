using Foundation;

namespace FiscApp
{
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        protected override MauiApp CreateMauiApp()
        {
            MauiApp app = MauiProgram.CreateMauiApp();

            return app;
        }
    }
}
