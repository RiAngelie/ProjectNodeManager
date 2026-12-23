using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;

namespace ProjectNodeManager;

public partial class App : Application
{
    // Local\ 前缀保证同一登录会话内只允许一个实例，避免并发写同一个 .archive.json。
    private const string SingleInstanceMutexName = @"Local\ProjectNodeManager.SingleInstance";
    private Mutex? _instanceMutex;
    private Window? _window;

    public App()
    {
        InitializeComponent();
        RegisterGlobalExceptionHandlers();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBoxW(IntPtr.Zero,
                "案卷已经在运行，请勿同时打开多个实例，以免互相覆盖项目归档。",
                "案卷", 0x00000040);
            Exit();
            return;
        }

        AppLog.Info("应用启动");

        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("创建主窗口失败", ex);
            MessageBoxW(IntPtr.Zero,
                $"启动失败：{ex.Message}\n\n详细信息已记录到：\n{AppLog.LogFilePath}",
                "案卷 · 启动失败", 0x00000010);
            Exit();
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        UnhandledException += (_, e) =>
        {
            AppLog.Error("界面线程未处理异常", e.Exception);
            e.Handled = true;
            MessageBoxW(IntPtr.Zero,
                $"程序遇到未处理的异常，已记录到日志：\n{AppLog.LogFilePath}\n\n{e.Exception.Message}",
                "案卷 · 异常", 0x00000010);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
                AppLog.Error("后台线程未处理异常", exception);
            else
                AppLog.Error($"后台线程未处理异常：{e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("未观察到的任务异常", e.Exception);
            e.SetObserved();
        };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
