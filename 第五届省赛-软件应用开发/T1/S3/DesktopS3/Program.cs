using DesktopS3.Core;
using DesktopS3.Forms;

namespace DesktopS3;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        AppConfig.Initialize();
        Theme.Initialize();

        using var login = new LoginForm();
        Application.Run(login);
    }
}
