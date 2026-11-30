using System.Windows;

namespace AstroPhotoChecker.App;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        DarkTitleBar.Register();
    }

    // 撮影中に予期しない例外でアプリが落ちると、警告を見逃す実害が大きいため、
    // メッセージを表示したうえで継続できるようにする（TimelapseChecker と同じ）。
    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        DarkMessageBox.Show($"予期しないエラーが発生しました:\n{e.Exception}", "AstroPhotoChecker", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
