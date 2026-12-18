using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using RouterDemo;

return AwAppBuilder.Create().Run<RouterDemoApplication>(args);

namespace RouterDemo
{
    public sealed class RouterDemoApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "AwAUI.Router · Dual-Mode Navigation Demo",
                        Size = new Size(920, 620),
                    })
                    {
                        Content = new App(),
                    };
                    break;
                case SingleViewApplicationLifetime singleView:
                    singleView.MainView = new App();
                    break;
            }
        }
    }
}
