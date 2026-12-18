using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using TodoApp;

return AwAppBuilder.Create().UseDevToolsPanel().Run<TodoApplication>(args);

namespace TodoApp
{
    public sealed class TodoApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "AwAUI · TodoApp (F12 for DevTools)",
                        Size = new Size(640, 560),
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
