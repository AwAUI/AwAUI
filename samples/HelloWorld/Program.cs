using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using HelloWorld;

return AwAppBuilder.Create().Run<HelloApplication>(args);

namespace HelloWorld
{
    public sealed class HelloApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "Hello, AwAUI",
                        Size = new Size(460, 300),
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
